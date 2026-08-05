from __future__ import annotations

import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from pydantic import ValidationError

from gateway.models import BinaryPayload, JobStage, JobState, JobStatusResponse, StructureOptions
from gateway.model_manifest import create_manifest, validate_manifest
from gateway.pipelines import (
    PROCESSOR_OCR,
    PROCESSOR_STRUCTURE,
    PROCESSOR_VL,
    PaddlePipeline,
    _page_dimensions,
    _safe_resource_name,
    parse_options,
)


class GatewayModelTests(unittest.TestCase):
    def test_options_are_processor_specific_and_reject_unknown_fields(self) -> None:
        ocr = parse_options(PROCESSOR_OCR, {"minimumConfidence": 0.72})
        structure = parse_options(PROCESSOR_STRUCTURE, {"useTableRecognition": False})
        vl = parse_options(PROCESSOR_VL, {"temperature": 0.2, "maxNewTokens": 512})

        self.assertEqual(0.72, ocr.minimum_confidence)
        self.assertFalse(structure.use_table_recognition)
        self.assertEqual(512, vl.max_new_tokens)
        with self.assertRaises(ValidationError):
            parse_options(PROCESSOR_OCR, {"useTableRecognition": True})

    def test_status_serializes_public_protocol_as_camel_case(self) -> None:
        status = JobStatusResponse(
            id="abc",
            processor_id=PROCESSOR_OCR,
            state=JobState.RUNNING,
            stage=JobStage.ANALYZING,
            completed_pages=1,
            total_pages=3,
            created_at="2026-08-04T00:00:00Z",
        )

        payload = status.model_dump(mode="json", by_alias=True)

        self.assertEqual(PROCESSOR_OCR, payload["processorId"])
        self.assertEqual(1, payload["completedPages"])
        self.assertEqual(3, payload["totalPages"])

    def test_progress_cannot_exceed_total_pages(self) -> None:
        with self.assertRaises(ValidationError):
            JobStatusResponse(
                id="abc",
                processor_id=PROCESSOR_OCR,
                state=JobState.RUNNING,
                stage=JobStage.ANALYZING,
                completed_pages=4,
                total_pages=3,
                created_at="2026-08-04T00:00:00Z",
            )

    def test_processed_raster_dimensions_are_authoritative_for_overlays(self) -> None:
        aligned = BinaryPayload(
            media_type="image/png",
            data="AQ==",
            width=720,
            height=1280,
        )

        dimensions = _page_dimensions(
            {
                "width": 1280,
                "height": 720,
                "doc_preprocessor_res": {"width": 1280, "height": 720},
            },
            aligned,
        )

        self.assertEqual((720, 1280), dimensions)

    def test_markdown_conversion_runs_only_when_explicitly_requested(self) -> None:
        pipeline = PaddlePipeline(PROCESSOR_STRUCTURE, "cpu")
        result = _FakeParsingResult()

        without_markdown = pipeline._serialize_page(
            1,
            result,
            StructureOptions(return_markdown=False, return_docx=False),
        )
        with_markdown = pipeline._serialize_page(
            1,
            result,
            StructureOptions(return_markdown=True, return_docx=False),
        )

        self.assertIsNone(without_markdown.markdown)
        self.assertEqual("# Requested", with_markdown.markdown.text)
        self.assertEqual(1, result.markdown_calls)

    def test_provider_resource_paths_reject_absolute_and_traversal_names(self) -> None:
        self.assertEqual("imgs/chart.png", _safe_resource_name("imgs/chart.png"))
        for value in ("../chart.png", "imgs/../chart.png", "/etc/passwd", "C:\\secret.png"):
            with self.subTest(value=value):
                with self.assertRaises(ValueError):
                    _safe_resource_name(value)

    def test_model_manifest_detects_missing_or_altered_offline_assets(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory) / "models"
            root.mkdir()
            model = root / "model.pdmodel"
            model.write_bytes(b"pinned model")
            manifest = Path(directory) / "manifest.json"
            create_manifest(root, manifest)
            validate_manifest(root, manifest)

            model.write_bytes(b"altered")
            with self.assertRaisesRegex(RuntimeError, "verification failed"):
                validate_manifest(root, manifest)

    def test_offline_preflight_validates_exact_inventory_before_pipeline_construction(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory) / "models"
            root.mkdir()
            model = root / "model.pdmodel"
            model.write_bytes(b"pinned model")
            manifest = Path(directory) / "manifest.json"
            create_manifest(root, manifest)
            pipeline = PaddlePipeline(PROCESSOR_OCR, "cpu")
            environment = {
                "OCR_REQUIRE_OFFLINE_MODELS": "true",
                "OCR_MODEL_ROOT": str(root),
                "OCR_MODEL_MANIFEST": str(manifest),
            }

            with (
                patch.dict(os.environ, environment, clear=False),
                patch.object(pipeline, "_get_pipeline", return_value=object()) as construct,
                patch("gateway.pipelines.urllib.request.urlopen", side_effect=AssertionError("egress forbidden")),
            ):
                pipeline.preflight()
                construct.assert_called_once_with()

                model.unlink()
                construct.reset_mock()
                with self.assertRaisesRegex(RuntimeError, "inventory differs"):
                    pipeline.preflight()
                construct.assert_not_called()


class _FakeParsingResult(dict):
    def __init__(self) -> None:
        super().__init__(width=100, height=200, imgs_in_doc=[])
        self.markdown_calls = 0

    @property
    def json(self):
        return {"res": {"parsing_res_list": []}}

    def _to_markdown(self, *, pretty: bool, show_formula_number: bool):
        del pretty, show_formula_number
        self.markdown_calls += 1
        return {"markdown_texts": "# Requested", "markdown_images": {}}
