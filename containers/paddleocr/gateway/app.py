"""FastAPI application exposing the Monica OCR asynchronous job protocol."""

from __future__ import annotations

import json
import math
import os
import tempfile
import warnings
from contextlib import asynccontextmanager
from pathlib import Path
from typing import Annotated, Any

import filetype
import pypdfium2
from fastapi import FastAPI, File, Form, HTTPException, Request, UploadFile, status
from fastapi.responses import JSONResponse
from PIL import Image
from pydantic import ValidationError

from .jobs import JobManager, JobNotFoundError, QueueFullError, ResultNotReadyError
from .models import CreateJobResponse, JobState, JobStatusResponse
from .pipelines import create_pipeline_from_environment, parse_options


MAXIMUM_INPUT_BYTES = int(os.environ.get("OCR_MAX_INPUT_BYTES", str(20 * 1024 * 1024)))
MAXIMUM_PAGES = int(os.environ.get("OCR_MAX_PAGES", "10"))
QUEUE_CAPACITY = int(os.environ.get("OCR_QUEUE_CAPACITY", "4"))
RETENTION_SECONDS = int(os.environ.get("OCR_RESULT_TTL_SECONDS", "900"))
MAXIMUM_RESULT_BYTES = int(os.environ.get("OCR_MAX_RESULT_BYTES", str(128 * 1024 * 1024)))
MAXIMUM_RETAINED_RESULT_BYTES = int(
    os.environ.get("OCR_MAX_RETAINED_RESULT_BYTES", str(256 * 1024 * 1024))
)
MAXIMUM_TERMINAL_JOBS = int(os.environ.get("OCR_MAX_TERMINAL_JOBS", "32"))
MAXIMUM_PAGE_DIMENSION = int(os.environ.get("OCR_MAX_PAGE_DIMENSION", "16384"))
MAXIMUM_PAGE_PIXELS = int(os.environ.get("OCR_MAX_PAGE_PIXELS", "50000000"))
MAXIMUM_DOCUMENT_PIXELS = int(os.environ.get("OCR_MAX_DOCUMENT_PIXELS", "100000000"))
PDF_RENDER_SCALE = float(os.environ.get("PADDLE_PDX_PDF_RENDER_SCALE", "2.0"))
UPLOAD_CHUNK_BYTES = 1024 * 1024
SUPPORTED_MEDIA_TYPES = {
    "image/png": ".png",
    "image/jpeg": ".jpg",
    "image/webp": ".webp",
    "image/bmp": ".bmp",
    "image/tiff": ".tiff",
    "application/pdf": ".pdf",
}


@asynccontextmanager
async def lifespan(app: FastAPI):
    manager = JobManager(
        create_pipeline_from_environment(),
        queue_capacity=QUEUE_CAPACITY,
        retention_seconds=RETENTION_SECONDS,
        maximum_result_bytes=MAXIMUM_RESULT_BYTES,
        maximum_retained_result_bytes=MAXIMUM_RETAINED_RESULT_BYTES,
        maximum_terminal_jobs=MAXIMUM_TERMINAL_JOBS,
    )
    await manager.start()
    app.state.jobs = manager
    try:
        yield
    finally:
        await manager.close()


app = FastAPI(
    title="Monica PaddleOCR Job Gateway",
    version="0.1.0-alpha.1",
    lifespan=lifespan,
    docs_url=None,
    redoc_url=None,
    openapi_url=None,
)


@app.get("/health")
async def health(request: Request) -> dict[str, Any]:
    manager = _manager(request)
    return {
        "status": "ready",
        "processorId": manager.processor_id,
        "providerVersion": "3.7.0",
        "queueCapacity": QUEUE_CAPACITY,
    }


@app.post("/v1/jobs", response_model=CreateJobResponse, status_code=status.HTTP_202_ACCEPTED)
async def create_job(
    request: Request,
    file: Annotated[UploadFile, File()],
    options: Annotated[str, Form()] = "{}",
) -> CreateJobResponse:
    directory = Path(tempfile.mkdtemp(prefix="monica-paddleocr-"))
    try:
        input_path, media_type = await _save_upload(file, directory)
        total_pages = _page_count(input_path, media_type)
        try:
            raw_options = json.loads(options)
            if not isinstance(raw_options, dict):
                raise ValueError("options must be a JSON object")
            parsed_options = parse_options(_manager(request).processor_id, raw_options)
        except (json.JSONDecodeError, ValidationError, ValueError) as exception:
            raise HTTPException(
                status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
                detail="The processor options are invalid.",
            ) from exception

        try:
            job = _manager(request).submit(input_path, directory, parsed_options, total_pages)
        except QueueFullError as exception:
            raise HTTPException(
                status_code=status.HTTP_429_TOO_MANY_REQUESTS,
                detail="The inference queue is full.",
                headers={"Retry-After": "5"},
            ) from exception
        directory = Path()  # Ownership transferred to JobManager.
        return CreateJobResponse(
            id=job.id,
            status_url=f"/v1/jobs/{job.id}",
            result_url=f"/v1/jobs/{job.id}/result",
        )
    finally:
        if directory != Path():
            import shutil

            shutil.rmtree(directory, ignore_errors=True)
        await file.close()


@app.get("/v1/jobs/{job_id}", response_model=JobStatusResponse)
async def get_job(request: Request, job_id: str) -> JobStatusResponse:
    return _get_job(request, job_id).status()


@app.get("/v1/jobs/{job_id}/result")
async def get_result(request: Request, job_id: str) -> JSONResponse:
    try:
        result = _manager(request).result(job_id)
    except JobNotFoundError as exception:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Job not found.") from exception
    except ResultNotReadyError as exception:
        job = _get_job(request, job_id)
        code = status.HTTP_409_CONFLICT if job.state is not JobState.FAILED else status.HTTP_422_UNPROCESSABLE_ENTITY
        raise HTTPException(status_code=code, detail="The job result is not available.") from exception
    return JSONResponse(result.model_dump(mode="json", by_alias=True))


@app.delete("/v1/jobs/{job_id}", response_model=JobStatusResponse)
async def cancel_job(request: Request, job_id: str) -> JobStatusResponse:
    try:
        return _manager(request).cancel(job_id).status()
    except JobNotFoundError as exception:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Job not found.") from exception


def _manager(request: Request) -> JobManager:
    return request.app.state.jobs


def _get_job(request: Request, job_id: str):
    try:
        return _manager(request).get(job_id)
    except JobNotFoundError as exception:
        raise HTTPException(status_code=status.HTTP_404_NOT_FOUND, detail="Job not found.") from exception


async def _save_upload(file: UploadFile, directory: Path) -> tuple[Path, str]:
    temporary = directory / "upload.bin"
    total = 0
    with temporary.open("xb") as output:
        while chunk := await file.read(UPLOAD_CHUNK_BYTES):
            total += len(chunk)
            if total > MAXIMUM_INPUT_BYTES:
                raise HTTPException(
                    status_code=status.HTTP_413_CONTENT_TOO_LARGE,
                    detail=f"Documents may not exceed {MAXIMUM_INPUT_BYTES} bytes.",
                )
            output.write(chunk)
    if total == 0:
        raise HTTPException(status_code=status.HTTP_422_UNPROCESSABLE_ENTITY, detail="The document is empty.")

    kind = filetype.guess(temporary)
    media_type = kind.mime if kind else ""
    if media_type not in SUPPORTED_MEDIA_TYPES:
        raise HTTPException(
            status_code=status.HTTP_415_UNSUPPORTED_MEDIA_TYPE,
            detail="The uploaded document format is unsupported.",
        )
    final_path = directory / f"document{SUPPORTED_MEDIA_TYPES[media_type]}"
    temporary.rename(final_path)
    return final_path, media_type


def _page_count(path: Path, media_type: str) -> int:
    try:
        total_pixels = 0
        if media_type == "application/pdf":
            with pypdfium2.PdfDocument(path) as document:
                count = _validate_page_count(len(document))
                for page_index in range(count):
                    page = document[page_index]
                    try:
                        width_points, height_points = page.get_size()
                    finally:
                        page.close()
                    total_pixels += _validate_page_dimensions(
                        math.ceil(width_points * PDF_RENDER_SCALE),
                        math.ceil(height_points * PDF_RENDER_SCALE),
                    )
                    _validate_document_pixel_budget(total_pixels)
        elif media_type == "image/tiff":
            with warnings.catch_warnings():
                warnings.simplefilter("error", Image.DecompressionBombWarning)
                with Image.open(path) as image:
                    count = _validate_page_count(getattr(image, "n_frames", 1))
                    for frame_index in range(count):
                        image.seek(frame_index)
                        total_pixels += _validate_page_dimensions(image.width, image.height)
                        _validate_document_pixel_budget(total_pixels)
        else:
            with warnings.catch_warnings():
                warnings.simplefilter("error", Image.DecompressionBombWarning)
                with Image.open(path) as image:
                    total_pixels = _validate_page_dimensions(image.width, image.height)
                    _validate_document_pixel_budget(total_pixels)
                    image.verify()
            count = _validate_page_count(1)
    except HTTPException:
        raise
    except (Image.DecompressionBombError, Image.DecompressionBombWarning) as exception:
        raise HTTPException(
            status_code=status.HTTP_413_CONTENT_TOO_LARGE,
            detail="A decoded page exceeds Pillow's decompression safety limit.",
        ) from exception
    except Exception as exception:
        raise HTTPException(
            status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
            detail="The uploaded document is malformed.",
        ) from exception
    return count


def _validate_page_count(count: int) -> int:
    if count < 1:
        raise HTTPException(
            status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
            detail="The document has no pages.",
        )
    if count > MAXIMUM_PAGES:
        raise HTTPException(
            status_code=status.HTTP_413_CONTENT_TOO_LARGE,
            detail=f"Documents may contain at most {MAXIMUM_PAGES} pages.",
        )
    return count


def _validate_page_dimensions(width: int, height: int) -> int:
    if width < 1 or height < 1:
        raise HTTPException(
            status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
            detail="The document contains an invalid page raster.",
        )
    if (
        width > MAXIMUM_PAGE_DIMENSION
        or height > MAXIMUM_PAGE_DIMENSION
        or width * height > MAXIMUM_PAGE_PIXELS
    ):
        raise HTTPException(
            status_code=status.HTTP_413_CONTENT_TOO_LARGE,
            detail=(
                "A decoded page exceeds the configured raster limit "
                f"({MAXIMUM_PAGE_DIMENSION}px per dimension, {MAXIMUM_PAGE_PIXELS} pixels)."
            ),
        )
    return width * height


def _validate_document_pixel_budget(total_pixels: int) -> None:
    if total_pixels > MAXIMUM_DOCUMENT_PIXELS:
        raise HTTPException(
            status_code=status.HTTP_413_CONTENT_TOO_LARGE,
            detail=(
                "The decoded document exceeds the configured aggregate raster limit "
                f"({MAXIMUM_DOCUMENT_PIXELS} pixels)."
            ),
        )
