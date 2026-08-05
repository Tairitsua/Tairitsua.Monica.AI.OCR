"""Lazy PaddleOCR 3.7 pipeline adapter used by the job worker."""

from __future__ import annotations

import base64
import io
import os
import tempfile
import urllib.request
from pathlib import Path
from typing import Any, Iterator
from urllib.parse import urlsplit, urlunsplit

from PIL import Image

from .model_manifest import validate_manifest
from .models import (
    BinaryPayload,
    GatewayPageResult,
    MarkdownPayload,
    OcrOptions,
    ProcessorOptions,
    StructureOptions,
    VlOptions,
)


PROCESSOR_OCR = "paddle.pp-ocrv6"
PROCESSOR_STRUCTURE = "paddle.pp-structure-v3"
PROCESSOR_VL = "paddle.paddleocr-vl-1.6"
SUPPORTED_PROCESSORS = frozenset({PROCESSOR_OCR, PROCESSOR_STRUCTURE, PROCESSOR_VL})


def parse_options(processor_id: str, value: dict[str, Any]) -> ProcessorOptions:
    if processor_id == PROCESSOR_OCR:
        return OcrOptions.model_validate(value)
    if processor_id == PROCESSOR_STRUCTURE:
        return StructureOptions.model_validate(value)
    if processor_id == PROCESSOR_VL:
        return VlOptions.model_validate(value)
    raise ValueError(f"Unsupported processor: {processor_id}")


class PaddlePipeline:
    """Owns one lazily created Paddle pipeline for the single inference worker."""

    def __init__(self, processor_id: str, device: str) -> None:
        if processor_id not in SUPPORTED_PROCESSORS:
            raise ValueError(f"Unsupported processor: {processor_id}")
        self.processor_id = processor_id
        self.device = device
        self._pipeline: Any | None = None

    def close(self) -> None:
        if self._pipeline is not None:
            self._pipeline.close()
            self._pipeline = None

    def preflight(self) -> None:
        """Load the full pipeline and fail closed on missing runtime dependencies."""
        if self.device.startswith("gpu"):
            import paddle

            if not paddle.is_compiled_with_cuda() or paddle.device.cuda.device_count() < 1:
                raise RuntimeError("The configured NVIDIA processor has no visible CUDA device")

        if os.environ.get("OCR_REQUIRE_OFFLINE_MODELS", "false").lower() == "true":
            model_root = Path(os.environ["OCR_MODEL_ROOT"])
            model_manifest = Path(os.environ["OCR_MODEL_MANIFEST"])
            validate_manifest(model_root, model_manifest)

        self._get_pipeline()
        if self.processor_id == PROCESSOR_VL:
            server = os.environ.get(
                "OCR_VLM_SERVER_URL",
                "http://paddleocr-vl-vllm:8000/v1",
            )
            parsed = urlsplit(server)
            if parsed.scheme not in ("http", "https") or not parsed.netloc:
                raise RuntimeError("OCR_VLM_SERVER_URL is invalid")
            health_url = urlunsplit((parsed.scheme, parsed.netloc, "/health", "", ""))
            with urllib.request.urlopen(health_url, timeout=10) as response:
                if response.status != 200:
                    raise RuntimeError("The PaddleOCR-VL vLLM service is not ready")

    def predict(self, input_path: Path, options: ProcessorOptions) -> Iterator[GatewayPageResult]:
        pipeline = self._get_pipeline()
        kwargs = self._prediction_arguments(options)
        for page_number, item in enumerate(pipeline.predict_iter(str(input_path), **kwargs), start=1):
            yield self._serialize_page(page_number, item, options)

    def _get_pipeline(self) -> Any:
        if self._pipeline is not None:
            return self._pipeline

        common = {"device": self.device}

        if self.processor_id == PROCESSOR_OCR:
            from paddleocr import PaddleOCR

            self._pipeline = PaddleOCR(
                text_detection_model_name="PP-OCRv6_medium_det",
                text_recognition_model_name="PP-OCRv6_medium_rec",
                **common,
            )
        elif self.processor_id == PROCESSOR_STRUCTURE:
            from paddleocr import PPStructureV3

            # Initialize the superset once. Per-job options may safely disable
            # subsets, but PaddleX cannot enable models that were omitted when
            # the pipeline was constructed.
            self._pipeline = PPStructureV3(
                use_doc_orientation_classify=True,
                use_doc_unwarping=True,
                use_textline_orientation=True,
                use_seal_recognition=True,
                use_table_recognition=True,
                use_formula_recognition=True,
                use_chart_recognition=True,
                use_region_detection=True,
                **common,
            )
        else:
            from paddleocr import PaddleOCRVL

            self._pipeline = PaddleOCRVL(
                pipeline_version="v1.6",
                use_doc_orientation_classify=True,
                use_doc_unwarping=True,
                use_layout_detection=True,
                use_chart_recognition=True,
                use_seal_recognition=True,
                use_ocr_for_image_block=True,
                vl_rec_backend="vllm-server",
                vl_rec_server_url=os.environ.get(
                    "OCR_VLM_SERVER_URL",
                    "http://paddleocr-vl-vllm:8000/v1",
                ),
                vl_rec_api_model_name=os.environ.get(
                    "OCR_VLM_MODEL_NAME",
                    "PaddleOCR-VL-1.6-0.9B",
                ),
                **common,
            )
        return self._pipeline

    def _prediction_arguments(self, options: ProcessorOptions) -> dict[str, Any]:
        if isinstance(options, OcrOptions):
            return {
                "use_doc_orientation_classify": options.use_document_orientation_classification,
                "use_doc_unwarping": options.use_document_unwarping,
                "use_textline_orientation": options.use_text_line_orientation,
                "text_rec_score_thresh": options.minimum_confidence,
            }
        if isinstance(options, StructureOptions):
            return {
                "use_doc_orientation_classify": options.use_document_orientation_classification,
                "use_doc_unwarping": options.use_document_unwarping,
                "use_textline_orientation": options.use_text_line_orientation,
                "use_seal_recognition": options.use_seal_recognition,
                "use_table_recognition": options.use_table_recognition,
                "use_formula_recognition": options.use_formula_recognition,
                "use_chart_recognition": options.use_chart_recognition,
                "use_region_detection": options.use_region_detection,
                "format_block_content": options.format_block_content,
                "text_rec_score_thresh": options.minimum_confidence,
            }
        if isinstance(options, VlOptions):
            return {
                "use_doc_orientation_classify": options.use_document_orientation_classification,
                "use_doc_unwarping": options.use_document_unwarping,
                "use_layout_detection": options.use_layout_detection,
                "use_chart_recognition": options.use_chart_recognition,
                "use_seal_recognition": options.use_seal_recognition,
                "use_ocr_for_image_block": options.use_ocr_for_image_block,
                "format_block_content": options.format_block_content,
                "merge_layout_blocks": options.merge_layout_blocks,
                "temperature": options.temperature,
                "top_p": options.top_p,
                "repetition_penalty": options.repetition_penalty,
                "max_new_tokens": options.max_new_tokens,
            }
        raise TypeError(f"Unsupported options type: {type(options)!r}")

    def _serialize_page(
        self,
        page_number: int,
        result: Any,
        options: ProcessorOptions,
    ) -> GatewayPageResult:
        provider_result = result.json["res"]
        page_image = _aligned_page_image(result)
        input_width, input_height = _input_dimensions(result)
        coordinate_width, coordinate_height = _page_dimensions(result, page_image)
        resources = _document_resources(result)
        markdown = None
        docx = None

        if isinstance(options, (StructureOptions, VlOptions)):
            if options.return_markdown:
                markdown_data = result._to_markdown(
                    pretty=options.prettify_markdown,
                    show_formula_number=options.show_formula_number,
                )
                markdown = MarkdownPayload(text=markdown_data.get("markdown_texts", ""))
                resources.update({
                    _safe_resource_name(name): _named_image_payload(name, image)
                    for name, image in markdown_data.get("markdown_images", {}).items()
                })
            if options.return_docx:
                docx = _docx_payload(result, page_number)

        return GatewayPageResult(
            page_number=page_number,
            input_width=input_width,
            input_height=input_height,
            coordinate_width=coordinate_width,
            coordinate_height=coordinate_height,
            provider_result=provider_result,
            aligned_page_image=page_image,
            resources=resources,
            markdown=markdown,
            docx=docx,
        )


def _aligned_page_image(result: Any) -> BinaryPayload | None:
    candidates = [result.get("doc_preprocessor_res")]
    overall_ocr = result.get("overall_ocr_res")
    if overall_ocr is not None:
        candidates.append(overall_ocr.get("doc_preprocessor_res"))
    for candidate in candidates:
        if candidate is not None and candidate.get("output_img") is not None:
            return _image_payload(candidate["output_img"])
    return None


def _image_payload(value: Any) -> BinaryPayload:
    if isinstance(value, Image.Image):
        image = value.convert("RGB")
    else:
        # Paddle result images are BGR numpy arrays.
        import cv2

        rgb = cv2.cvtColor(value, cv2.COLOR_BGR2RGB)
        image = Image.fromarray(rgb)
    output = io.BytesIO()
    image.save(output, format="PNG", optimize=True)
    return BinaryPayload(
        media_type="image/png",
        data=base64.b64encode(output.getvalue()).decode("ascii"),
        width=image.width,
        height=image.height,
    )


def _named_image_payload(name: str, value: Any) -> BinaryPayload:
    payload = _image_payload(value)
    return payload.model_copy(update={"file_name": _safe_resource_name(name)})


def _document_resources(result: Any) -> dict[str, BinaryPayload]:
    resources: dict[str, BinaryPayload] = {}
    for item in result.get("imgs_in_doc", []):
        if not isinstance(item, dict) or not isinstance(item.get("path"), str) or item.get("img") is None:
            raise RuntimeError("PaddleOCR returned an invalid document image resource")
        name = _safe_resource_name(item["path"])
        if name in resources:
            raise RuntimeError("PaddleOCR returned duplicate document image resources")
        resources[name] = _named_image_payload(name, item["img"])
    return resources


def _page_dimensions(result: Any, aligned_page: BinaryPayload | None) -> tuple[int, int]:
    # Rotation and unwarping can change the OCR coordinate space. Whenever
    # Paddle returns the processed page raster, its dimensions are therefore
    # authoritative for polygons rendered over that raster.
    if aligned_page is not None and aligned_page.width is not None and aligned_page.height is not None:
        return aligned_page.width, aligned_page.height
    for candidate in (result, result.get("doc_preprocessor_res", {})):
        width = candidate.get("width") if hasattr(candidate, "get") else None
        height = candidate.get("height") if hasattr(candidate, "get") else None
        if isinstance(width, int) and width > 0 and isinstance(height, int) and height > 0:
            return width, height
    raise RuntimeError("PaddleOCR did not report valid page dimensions")


def _input_dimensions(result: Any) -> tuple[int, int]:
    preprocessor = result.get("doc_preprocessor_res")
    if preprocessor is None:
        overall_ocr = result.get("overall_ocr_res")
        preprocessor = overall_ocr.get("doc_preprocessor_res") if overall_ocr is not None else None
    if preprocessor is not None:
        raster = preprocessor.get("input_img")
        if raster is None:
            raster = preprocessor.get("output_img")
        if raster is not None:
            return _raster_dimensions(raster)
    width = result.get("width")
    height = result.get("height")
    if isinstance(width, int) and width > 0 and isinstance(height, int) and height > 0:
        return width, height
    raise RuntimeError("PaddleOCR did not report valid input page dimensions")


def _raster_dimensions(value: Any) -> tuple[int, int]:
    if isinstance(value, Image.Image):
        return value.width, value.height
    height, width = value.shape[0:2]
    if width <= 0 or height <= 0:
        raise RuntimeError("PaddleOCR returned an empty page raster")
    return int(width), int(height)


def _docx_payload(result: Any, page_number: int) -> BinaryPayload:
    with tempfile.TemporaryDirectory(prefix="monica-ocr-export-") as directory:
        result.save_to_word(directory)
        documents = list(Path(directory).glob("*.docx"))
        if len(documents) != 1:
            raise RuntimeError("PaddleOCR did not produce exactly one DOCX document")
        value = documents[0].read_bytes()
    return BinaryPayload(
        media_type="application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        data=base64.b64encode(value).decode("ascii"),
        file_name=f"page-{page_number}.docx",
    )


def _safe_resource_name(value: str) -> str:
    normalized = value.replace("\\", "/")
    if normalized.startswith("/") or ":" in normalized:
        raise ValueError("PaddleOCR returned an invalid Markdown resource name")
    raw_parts = normalized.split("/")
    if any(part in ("", ".", "..") for part in raw_parts):
        raise ValueError("PaddleOCR returned an invalid Markdown resource name")
    return "/".join(raw_parts)


def create_pipeline_from_environment() -> PaddlePipeline:
    return PaddlePipeline(
        processor_id=os.environ["OCR_PROCESSOR_ID"],
        device=os.environ.get("OCR_DEVICE", "cpu"),
    )
