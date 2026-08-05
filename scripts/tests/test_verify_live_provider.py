from __future__ import annotations

import base64
import hashlib
import json
from pathlib import Path
import unittest

from scripts import verify_live_provider


class LiveProviderVerificationTests(unittest.TestCase):
    def test_checked_in_ocr_fixture_matches_direct_paddlex_gateway_shape(self) -> None:
        root = Path(__file__).resolve().parents[2]
        fixture = json.loads(
            (
                root
                / "tests"
                / "Test.Tairitsua.Monica.AI.OCR.PaddleOCR"
                / "Fixtures"
                / "paddlex-3.7.0-pp-ocrv6.json"
            ).read_text(encoding="utf-8")
        )

        for page in fixture["pages"]:
            provider_result = page["providerResult"]
            self.assertIn("rec_texts", provider_result)
            self.assertIn("rec_scores", provider_result)
            self.assertIn("rec_polys", provider_result)
            self.assertNotIn("prunedResult", provider_result)

    def test_sanitizer_preserves_provider_shape_and_detaches_binary_evidence(self) -> None:
        page_png = b"\x89PNG\r\n\x1a\nlive-page"
        chart_png = b"\x89PNG\r\n\x1a\nlive-chart"
        docx = b"PK\x03\x04live-docx"
        provider_result = {
            "input_path": "/tmp/monica-paddleocr-secret/document.pdf",
            "model_settings": {"use_doc_preprocessor": True},
            "parsing_res_list": [
                {
                    "block_id": 17,
                    "block_label": "chart",
                    "block_content": "imgs/chart.png",
                    "block_polygon_points": [[1, 2], [30, 2], [29, 20], [1, 19]],
                    "provider_extension": {"inputPath": "C:/secret/source.pdf", "kept": 42},
                }
            ],
        }
        raw_document = {
            "processorId": verify_live_provider.PROCESSOR_STRUCTURE,
            "providerVersion": "3.7.0",
            "pages": [
                {
                    "pageNumber": 1,
                    "inputWidth": 30,
                    "inputHeight": 20,
                    "coordinateWidth": 30,
                    "coordinateHeight": 20,
                    "providerResult": provider_result,
                    "alignedPageImage": {
                        "mediaType": "image/png",
                        "data": base64.b64encode(page_png).decode("ascii"),
                        "width": 30,
                        "height": 20,
                    },
                    "resources": {
                        "imgs/chart.png": {
                            "mediaType": "image/png",
                            "data": base64.b64encode(chart_png).decode("ascii"),
                            "fileName": "imgs/chart.png",
                        }
                    },
                    "docx": {
                        "mediaType": "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                        "data": base64.b64encode(docx).decode("ascii"),
                        "fileName": "page-1.docx",
                    },
                }
            ],
        }
        raw = json.dumps(raw_document).encode("utf-8")

        sanitized_bytes, evidence = verify_live_provider.sanitize_gateway_result(
            raw,
            expected_processor=verify_live_provider.PROCESSOR_STRUCTURE,
        )
        sanitized = json.loads(sanitized_bytes)
        retained = sanitized["pages"][0]["providerResult"]

        self.assertEqual(
            verify_live_provider.REDACTED_INPUT_PATH,
            retained["input_path"],
        )
        self.assertEqual(
            verify_live_provider.REDACTED_INPUT_PATH,
            retained["parsing_res_list"][0]["provider_extension"]["inputPath"],
        )
        self.assertEqual(42, retained["parsing_res_list"][0]["provider_extension"]["kept"])
        self.assertEqual(
            [[1, 2], [30, 2], [29, 20], [1, 19]],
            retained["parsing_res_list"][0]["block_polygon_points"],
        )
        self.assertEqual(
            verify_live_provider.REDACTED_BASE64,
            sanitized["pages"][0]["alignedPageImage"]["data"],
        )
        self.assertEqual(
            verify_live_provider.REDACTED_BASE64,
            sanitized["pages"][0]["resources"]["imgs/chart.png"]["data"],
        )
        self.assertEqual(
            verify_live_provider.REDACTED_BASE64,
            sanitized["pages"][0]["docx"]["data"],
        )
        self.assertEqual(2, evidence["redactedInputPathCount"])
        self.assertEqual(hashlib.sha256(raw).hexdigest(), evidence["rawResultSha256"])
        self.assertEqual(
            [len(page_png), len(chart_png), len(docx)],
            [item["decodedBytes"] for item in evidence["binaryPayloads"]],
        )
        self.assertEqual(
            [
                hashlib.sha256(page_png).hexdigest(),
                hashlib.sha256(chart_png).hexdigest(),
                hashlib.sha256(docx).hexdigest(),
            ],
            [item["sha256"] for item in evidence["binaryPayloads"]],
        )

    def test_sanitizer_rejects_invalid_binary_and_refuses_schema_truncation(self) -> None:
        result = {
            "processorId": verify_live_provider.PROCESSOR_OCR,
            "providerVersion": "3.7.0",
            "pages": [
                {
                    "providerResult": {"rec_texts": ["Monica"]},
                    "alignedPageImage": {"mediaType": "image/png", "data": "not base64"},
                }
            ],
        }
        with self.assertRaisesRegex(verify_live_provider.LiveProviderFailure, "valid Base64"):
            verify_live_provider.sanitize_gateway_result(
                json.dumps(result).encode("utf-8"),
                expected_processor=verify_live_provider.PROCESSOR_OCR,
            )

        result["pages"][0]["alignedPageImage"]["data"] = "AA=="
        result["pages"][0]["providerResult"]["unknown_exact_paddlex_field"] = "x" * 512
        with self.assertRaisesRegex(verify_live_provider.LiveProviderFailure, "refusing to truncate"):
            verify_live_provider.sanitize_gateway_result(
                json.dumps(result).encode("utf-8"),
                expected_processor=verify_live_provider.PROCESSOR_OCR,
                maximum_capture_bytes=128,
            )

    def test_endpoint_is_restricted_to_loopback_service_root(self) -> None:
        self.assertEqual(
            "http://127.0.0.1:8080/",
            verify_live_provider.validate_endpoint("http://127.0.0.1:8080"),
        )
        self.assertEqual(
            "http://[::1]:8080/",
            verify_live_provider.validate_endpoint("http://[::1]:8080/"),
        )
        for endpoint in (
            "http://gateway:8080/",
            "http://127.0.0.1:8080/v1/jobs",
            "http://user:password@127.0.0.1:8080/",
            "file:///tmp/gateway",
        ):
            with self.subTest(endpoint=endpoint):
                with self.assertRaises(verify_live_provider.LiveProviderFailure):
                    verify_live_provider.validate_endpoint(endpoint)

    def test_generated_consumer_uses_only_exact_package_and_public_connectors(self) -> None:
        project = verify_live_provider.render_project("0.1.0-alpha.1", "net10.0")
        source = verify_live_provider.LIVE_PROBE_SOURCE

        self.assertIn(
            '<PackageReference Include="Tairitsua.Monica.AI.OCR.PaddleOCR" '
            'Version="[0.1.0-alpha.1]" />',
            project,
        )
        self.assertNotIn("ProjectReference", project)
        self.assertIn("PaddleOcrV6Recognizer", source)
        self.assertIn("PaddleStructureV3Parser", source)
        self.assertIn("PaddleOcrVl16Parser", source)
        self.assertIn("RecognizeAsync", source)
        self.assertIn("ParseAsync", source)
        self.assertIn("ResultCaptureHandler", source)
        self.assertIn('EndsWith("/result"', source)
        self.assertNotIn("PaddleResultMapper", source)

    def test_mapper_proof_requires_canonical_geometry_resources_and_confidence_semantics(self) -> None:
        proof = {
            "schemaVersion": 1,
            "processorId": verify_live_provider.PROCESSOR_OCR,
            "providerVersion": "3.7.0",
            "expectedPages": 2,
            "pageCount": 2,
            "elementCount": 2,
            "polygonVertexCount": 8,
            "reportedConfidenceCount": 2,
            "alignedPageCount": 2,
            "resourceCount": 2,
            "resourceBytes": 200,
            "durationMilliseconds": 100.5,
            "canonicalJsonBytes": 500,
            "canonicalJsonSha256": "a" * 64,
            "operation": "recognition",
            "progress": [
                {
                    "stage": "Uploading",
                    "accuracy": "Measured",
                    "elapsedMilliseconds": 1.0,
                    "completedUnits": 100,
                    "totalUnits": 100,
                    "unit": "Bytes",
                    "estimatedRemainingMilliseconds": None,
                },
                {
                    "stage": "Queued",
                    "accuracy": "Indeterminate",
                    "elapsedMilliseconds": 2.0,
                    "completedUnits": None,
                    "totalUnits": None,
                    "unit": None,
                    "estimatedRemainingMilliseconds": None,
                },
                {
                    "stage": "Finalizing",
                    "accuracy": "Indeterminate",
                    "elapsedMilliseconds": 20.0,
                    "completedUnits": None,
                    "totalUnits": None,
                    "unit": None,
                    "estimatedRemainingMilliseconds": None,
                },
            ],
        }

        validated = verify_live_provider._validate_proof(
            proof,
            processor_id=verify_live_provider.PROCESSOR_OCR,
            expected_pages=2,
        )
        self.assertIs(proof, validated)

        proof["alignedPageCount"] = 1
        with self.assertRaisesRegex(verify_live_provider.LiveProviderFailure, "aligned visual"):
            verify_live_provider._validate_proof(
                proof,
                processor_id=verify_live_provider.PROCESSOR_OCR,
                expected_pages=2,
            )


if __name__ == "__main__":
    unittest.main()
