"""Wire models and validation for the Monica PaddleOCR job gateway."""

from __future__ import annotations

from enum import Enum
from typing import Annotated, Any, Literal

from pydantic import BaseModel, ConfigDict, Field, model_validator


def _to_camel(value: str) -> str:
    first, *rest = value.split("_")
    return first + "".join(part.capitalize() for part in rest)


MODEL_CONFIG = ConfigDict(extra="forbid", alias_generator=_to_camel, populate_by_name=True)


class JobState(str, Enum):
    QUEUED = "queued"
    RUNNING = "running"
    SUCCEEDED = "succeeded"
    FAILED = "failed"
    CANCELED = "canceled"


class JobStage(str, Enum):
    QUEUED = "queued"
    ANALYZING = "analyzing"
    FINALIZING = "finalizing"
    COMPLETED = "completed"


class OcrOptions(BaseModel):
    model_config = MODEL_CONFIG

    use_document_orientation_classification: bool = True
    use_document_unwarping: bool = True
    use_text_line_orientation: bool = True
    minimum_confidence: Annotated[float, Field(ge=0.0, le=1.0)] = 0.0


class StructureOptions(BaseModel):
    model_config = MODEL_CONFIG

    use_document_orientation_classification: bool = True
    use_document_unwarping: bool = True
    use_text_line_orientation: bool = True
    use_seal_recognition: bool = True
    use_table_recognition: bool = True
    use_formula_recognition: bool = True
    use_chart_recognition: bool = True
    use_region_detection: bool = True
    format_block_content: bool = True
    return_markdown: bool = False
    prettify_markdown: bool = True
    show_formula_number: bool = False
    return_docx: bool = True
    minimum_confidence: Annotated[float, Field(ge=0.0, le=1.0)] = 0.0


class VlOptions(BaseModel):
    model_config = MODEL_CONFIG

    use_document_orientation_classification: bool = True
    use_document_unwarping: bool = True
    use_layout_detection: bool = True
    use_chart_recognition: bool = True
    use_seal_recognition: bool = True
    use_ocr_for_image_block: bool = True
    format_block_content: bool = True
    merge_layout_blocks: bool = True
    return_markdown: bool = False
    prettify_markdown: bool = True
    show_formula_number: bool = False
    return_docx: bool = True
    temperature: Annotated[float, Field(ge=0.0, le=2.0)] | None = None
    top_p: Annotated[float, Field(gt=0.0, le=1.0)] | None = None
    repetition_penalty: Annotated[float, Field(gt=0.0, le=2.0)] | None = None
    max_new_tokens: Annotated[int, Field(ge=1, le=8192)] | None = None


class BinaryPayload(BaseModel):
    model_config = MODEL_CONFIG

    media_type: str
    data: str
    file_name: str | None = None
    width: int | None = Field(default=None, gt=0)
    height: int | None = Field(default=None, gt=0)


class MarkdownPayload(BaseModel):
    model_config = MODEL_CONFIG

    text: str


class GatewayPageResult(BaseModel):
    model_config = MODEL_CONFIG

    page_number: int
    input_width: int
    input_height: int
    coordinate_width: int
    coordinate_height: int
    provider_result: dict[str, Any]
    aligned_page_image: BinaryPayload | None = None
    resources: dict[str, BinaryPayload] = Field(default_factory=dict)
    markdown: MarkdownPayload | None = None
    docx: BinaryPayload | None = None


class GatewayJobResult(BaseModel):
    model_config = MODEL_CONFIG

    processor_id: str
    provider_version: Literal["3.7.0"] = "3.7.0"
    pages: list[GatewayPageResult]


class GatewayError(BaseModel):
    model_config = MODEL_CONFIG

    code: str
    message: str


class JobStatusResponse(BaseModel):
    model_config = MODEL_CONFIG

    id: str
    processor_id: str
    state: JobState
    stage: JobStage
    completed_pages: int
    total_pages: int
    created_at: str
    started_at: str | None = None
    completed_at: str | None = None
    cancel_requested: bool = False
    error: GatewayError | None = None

    @model_validator(mode="after")
    def validate_progress(self) -> "JobStatusResponse":
        if not 0 <= self.completed_pages <= self.total_pages:
            raise ValueError("completed_pages must be between zero and total_pages")
        return self


class CreateJobResponse(BaseModel):
    model_config = MODEL_CONFIG

    id: str
    status_url: str
    result_url: str


ProcessorOptions = OcrOptions | StructureOptions | VlOptions
