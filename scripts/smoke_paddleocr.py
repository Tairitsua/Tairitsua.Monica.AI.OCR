#!/usr/bin/env python3
"""Exercise the asynchronous PaddleOCR 3.7 companion-service protocol.

The smoke client uploads local bytes as multipart data, observes the bounded job
protocol, checks page progress, validates a model-specific result, and can prove
that NVIDIA execution is active inside the owned service containers.
"""

from __future__ import annotations

import argparse
import base64
import json
import math
import mimetypes
from pathlib import Path
import re
import subprocess
import sys
import time
from typing import Any, Callable, Mapping, Sequence
from urllib import error, parse, request
from uuid import uuid4


PROCESSOR_OCR = "paddle.pp-ocrv6"
PROCESSOR_STRUCTURE = "paddle.pp-structure-v3"
PROCESSOR_VL = "paddle.paddleocr-vl-1.6"
PROCESSORS = frozenset({PROCESSOR_OCR, PROCESSOR_STRUCTURE, PROCESSOR_VL})
DEFAULT_CONFIDENCE_THRESHOLD = 0.5
DEFAULT_REQUEST_TIMEOUT_SECONDS = 300.0
STATUS_REQUEST_TIMEOUT_SECONDS = 120.0
_CONTAINER_NAME_PATTERN = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_.-]*$")


class SmokeFailure(RuntimeError):
    """Raised when a smoke-test contract is not satisfied."""


PADDLE_GPU_PROBE_SOURCE = r"""
import json
import os
import paddle

fallback = os.environ.get("PADDLE_PDX_DISABLE_DEVICE_FALLBACK", "")
if fallback.strip().lower() not in {"1", "on", "true", "yes"}:
    raise SystemExit("PaddleX device fallback is not disabled")
if not paddle.is_compiled_with_cuda():
    raise SystemExit("PaddlePaddle is not compiled with CUDA")
visible = paddle.device.cuda.device_count()
if visible < 1:
    raise SystemExit("No CUDA device is visible to PaddlePaddle")
paddle.device.set_device("gpu:0")
probe = paddle.to_tensor([1.0], place=paddle.CUDAPlace(0))
if float(probe.cpu().numpy()[0]) != 1.0:
    raise SystemExit("CUDA tensor probe failed")
print(json.dumps({
    "activeDevice": paddle.device.get_device(),
    "compiledWithCuda": True,
    "deviceFallbackDisabled": True,
    "visibleDeviceCount": visible,
}, sort_keys=True))
""".strip()


VLLM_GPU_PROBE_SOURCE = r"""
import json
import torch

if not torch.cuda.is_available():
    raise SystemExit("CUDA is not available to the vLLM process")
visible = torch.cuda.device_count()
if visible < 1:
    raise SystemExit("No CUDA device is visible to vLLM")
probe = torch.tensor([1.0], device="cuda:0")
if float(probe.cpu().item()) != 1.0:
    raise SystemExit("CUDA tensor probe failed")
print(json.dumps({
    "activeDevice": "cuda:0",
    "cudaVersion": torch.version.cuda,
    "visibleDeviceCount": visible,
}, sort_keys=True))
""".strip()


def _require_mapping(value: Any, path: str) -> Mapping[str, Any]:
    if not isinstance(value, Mapping):
        raise SmokeFailure(f"{path} must be a JSON object")
    return value


def _require_list(value: Any, path: str) -> list[Any]:
    if not isinstance(value, list):
        raise SmokeFailure(f"{path} must be a JSON array")
    return value


def _require_integer(value: Any, path: str) -> int:
    if isinstance(value, bool) or not isinstance(value, int):
        raise SmokeFailure(f"{path} must be an integer")
    return value


def _require_finite_number(value: Any, path: str) -> float:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise SmokeFailure(f"{path} must be a number")
    number = float(value)
    if not math.isfinite(number):
        raise SmokeFailure(f"{path} must be finite")
    return number


def _service_urls(endpoint: str) -> tuple[str, str]:
    parsed = parse.urlsplit(endpoint.strip())
    if parsed.scheme not in {"http", "https"} or not parsed.netloc:
        raise SmokeFailure("endpoint must be an absolute HTTP(S) URL")
    if parsed.query or parsed.fragment:
        raise SmokeFailure("endpoint must not contain a query or fragment")
    path = parsed.path.rstrip("/")
    if path.endswith("/v1/jobs"):
        base_path = path[:-8].rstrip("/")
    else:
        base_path = path
    root = parse.urlunsplit((parsed.scheme, parsed.netloc, base_path, "", ""))
    return f"{root}/health", f"{root}/v1/jobs"


def build_options(processor_id: str, confidence_threshold: float) -> dict[str, Any]:
    if processor_id not in PROCESSORS:
        raise SmokeFailure(f"unsupported processor: {processor_id}")
    threshold = _require_finite_number(confidence_threshold, "confidence threshold")
    if not 0.0 <= threshold <= 1.0:
        raise SmokeFailure("confidence threshold must be in [0, 1]")
    common = {
        "useDocumentOrientationClassification": True,
        "useDocumentUnwarping": True,
    }
    if processor_id == PROCESSOR_OCR:
        return {
            **common,
            "useTextLineOrientation": True,
            "minimumConfidence": threshold,
        }
    if processor_id == PROCESSOR_STRUCTURE:
        return {
            **common,
            "useTextLineOrientation": True,
            "useSealRecognition": True,
            "useTableRecognition": True,
            "useFormulaRecognition": True,
            "useChartRecognition": True,
            "useRegionDetection": True,
            "formatBlockContent": True,
            "returnMarkdown": True,
            "prettifyMarkdown": True,
            "returnDocx": True,
            "minimumConfidence": threshold,
        }
    return {
        **common,
        "useLayoutDetection": True,
        "useChartRecognition": True,
        "useSealRecognition": True,
        "useOcrForImageBlock": True,
        "formatBlockContent": True,
        "mergeLayoutBlocks": True,
        "returnMarkdown": True,
        "prettifyMarkdown": True,
        "returnDocx": True,
    }


def build_multipart_request(
    input_path: Path,
    options: Mapping[str, Any],
    *,
    boundary: str | None = None,
) -> tuple[bytes, str]:
    try:
        document = input_path.read_bytes()
    except OSError as exc:
        raise SmokeFailure(f"cannot read input file {input_path}: {exc}") from exc
    if not document:
        raise SmokeFailure(f"input file is empty: {input_path}")
    boundary = boundary or f"monica-ocr-{uuid4().hex}"
    file_name = input_path.name.replace('"', "_").replace("\r", "_").replace("\n", "_")
    media_type = mimetypes.guess_type(file_name)[0] or "application/octet-stream"
    option_json = json.dumps(options, allow_nan=False, separators=(",", ":")).encode("utf-8")
    chunks = [
        f"--{boundary}\r\n".encode(),
        b'Content-Disposition: form-data; name="options"\r\n',
        b"Content-Type: application/json\r\n\r\n",
        option_json,
        b"\r\n",
        f"--{boundary}\r\n".encode(),
        f'Content-Disposition: form-data; name="file"; filename="{file_name}"\r\n'.encode(),
        f"Content-Type: {media_type}\r\n\r\n".encode(),
        document,
        b"\r\n",
        f"--{boundary}--\r\n".encode(),
    ]
    return b"".join(chunks), f"multipart/form-data; boundary={boundary}"


def validate_health_response(payload: Any, expected_processor: str | None = None) -> str:
    health = _require_mapping(payload, "health response")
    if health.get("status") != "ready":
        raise SmokeFailure(f"service is not ready: {health.get('status')!r}")
    processor_id = health.get("processorId")
    if processor_id not in PROCESSORS:
        raise SmokeFailure(f"health response has unknown processorId: {processor_id!r}")
    if expected_processor is not None and processor_id != expected_processor:
        raise SmokeFailure(
            f"service processor {processor_id!r} does not match {expected_processor!r}"
        )
    if health.get("providerVersion") != "3.7.0":
        raise SmokeFailure("health response must report PaddleOCR/PaddleX 3.7.0")
    capacity = _require_integer(health.get("queueCapacity"), "health response.queueCapacity")
    if capacity < 1:
        raise SmokeFailure("health response.queueCapacity must be positive")
    return processor_id


def validate_job_status(
    payload: Any,
    *,
    expected_job_id: str,
    expected_processor: str,
) -> dict[str, Any]:
    status = dict(_require_mapping(payload, "job status"))
    if status.get("id") != expected_job_id:
        raise SmokeFailure("job status id does not match the submitted job")
    if status.get("processorId") != expected_processor:
        raise SmokeFailure("job status processorId does not match the service")
    state = status.get("state")
    if state not in {"queued", "running", "succeeded", "failed", "canceled"}:
        raise SmokeFailure(f"job status has invalid state: {state!r}")
    stage = status.get("stage")
    if stage not in {"queued", "analyzing", "finalizing", "completed"}:
        raise SmokeFailure(f"job status has invalid stage: {stage!r}")
    completed = _require_integer(status.get("completedPages"), "job status.completedPages")
    total = _require_integer(status.get("totalPages"), "job status.totalPages")
    if total < 1 or not 0 <= completed <= total:
        raise SmokeFailure("job page progress must satisfy 0 <= completed <= total")
    if state in {"succeeded", "failed", "canceled"} and stage != "completed":
        raise SmokeFailure("terminal jobs must report the completed stage")
    if state == "succeeded" and completed != total:
        raise SmokeFailure("successful jobs must complete every page")
    return status


def _validate_binary_payload(value: Any, path: str, expected_prefix: str) -> int:
    payload = _require_mapping(value, path)
    media_type = payload.get("mediaType")
    if not isinstance(media_type, str) or not media_type.startswith(expected_prefix):
        raise SmokeFailure(f"{path}.mediaType must begin with {expected_prefix!r}")
    data = payload.get("data")
    if not isinstance(data, str) or not data:
        raise SmokeFailure(f"{path}.data must be non-empty Base64")
    try:
        decoded = base64.b64decode(data, validate=True)
    except ValueError as exc:
        raise SmokeFailure(f"{path}.data must be valid Base64") from exc
    if not decoded:
        raise SmokeFailure(f"{path}.data must decode to non-empty bytes")
    return len(decoded)


def _validate_polygon(value: Any, path: str) -> None:
    points = _require_list(value, path)
    if len(points) < 3:
        raise SmokeFailure(f"{path} must contain at least three points")
    for point_index, point_value in enumerate(points):
        point = _require_list(point_value, f"{path}[{point_index}]")
        if len(point) != 2:
            raise SmokeFailure(f"{path}[{point_index}] must contain x and y")
        _require_finite_number(point[0], f"{path}[{point_index}][0]")
        _require_finite_number(point[1], f"{path}[{point_index}][1]")


def validate_job_result(
    payload: Any,
    *,
    expected_processor: str,
    expected_pages: int,
    confidence_threshold: float,
) -> dict[str, Any]:
    result = _require_mapping(payload, "job result")
    if result.get("processorId") != expected_processor:
        raise SmokeFailure("job result processorId does not match the service")
    if result.get("providerVersion") != "3.7.0":
        raise SmokeFailure("job result must report provider version 3.7.0")
    pages = _require_list(result.get("pages"), "job result.pages")
    if len(pages) != expected_pages:
        raise SmokeFailure(
            f"job result returned {len(pages)} pages; expected {expected_pages}"
        )

    text_count = 0
    minimum_confidence: float | None = None
    resource_bytes = 0
    for index, page_value in enumerate(pages, start=1):
        page = _require_mapping(page_value, f"job result.pages[{index - 1}]")
        if page.get("pageNumber") != index:
            raise SmokeFailure("job result pages must be consecutively numbered from one")
        input_width = _require_integer(
            page.get("inputWidth"), f"job result.pages[{index - 1}].inputWidth"
        )
        input_height = _require_integer(
            page.get("inputHeight"), f"job result.pages[{index - 1}].inputHeight"
        )
        coordinate_width = _require_integer(
            page.get("coordinateWidth"),
            f"job result.pages[{index - 1}].coordinateWidth",
        )
        coordinate_height = _require_integer(
            page.get("coordinateHeight"),
            f"job result.pages[{index - 1}].coordinateHeight",
        )
        if min(input_width, input_height, coordinate_width, coordinate_height) < 1:
            raise SmokeFailure("job result raster and coordinate extents must be positive")
        provider_result = _require_mapping(
            page.get("providerResult"), f"job result.pages[{index - 1}].providerResult"
        )
        aligned = page.get("alignedPageImage")
        if aligned is not None:
            resource_bytes += _validate_binary_payload(
                aligned, f"job result.pages[{index - 1}].alignedPageImage", "image/"
            )
            aligned_payload = _require_mapping(
                aligned, f"job result.pages[{index - 1}].alignedPageImage"
            )
            if (
                aligned_payload.get("width") != coordinate_width
                or aligned_payload.get("height") != coordinate_height
            ):
                raise SmokeFailure(
                    "the aligned page image must match the declared coordinate extent"
                )

        if expected_processor == PROCESSOR_OCR:
            recognition = provider_result
            texts = _require_list(recognition.get("rec_texts"), "providerResult.rec_texts")
            scores = _require_list(recognition.get("rec_scores"), "providerResult.rec_scores")
            polygons = _require_list(recognition.get("rec_polys"), "providerResult.rec_polys")
            if len(texts) == 0 or len(texts) != len(scores) or len(texts) != len(polygons):
                raise SmokeFailure("recognition text, confidence, and polygon arrays must align")
            for text_index, (text, score, polygon) in enumerate(zip(texts, scores, polygons, strict=True)):
                if not isinstance(text, str) or not text.strip():
                    raise SmokeFailure(f"recognized text {text_index} must be non-empty")
                confidence = _require_finite_number(score, f"providerResult.rec_scores[{text_index}]")
                if not confidence_threshold <= confidence <= 1.0:
                    raise SmokeFailure("provider confidence is outside the requested range")
                _validate_polygon(polygon, f"providerResult.rec_polys[{text_index}]")
                minimum_confidence = confidence if minimum_confidence is None else min(minimum_confidence, confidence)
                text_count += 1
        else:
            markdown = _require_mapping(
                page.get("markdown"), f"job result.pages[{index - 1}].markdown"
            )
            if not isinstance(markdown.get("text"), str):
                raise SmokeFailure("document parser Markdown must be text")
            resources = _require_mapping(
                page.get("resources", {}),
                f"job result.pages[{index - 1}].resources",
            )
            for resource_name, resource in resources.items():
                if not isinstance(resource_name, str) or not resource_name:
                    raise SmokeFailure("document resource names must be non-empty")
                resource_bytes += _validate_binary_payload(
                    resource,
                    f"job result.pages[{index - 1}].resources[{resource_name!r}]",
                    "image/",
                )
            docx = page.get("docx")
            if docx is not None:
                resource_bytes += _validate_binary_payload(
                    docx,
                    f"job result.pages[{index - 1}].docx",
                    "application/vnd.openxmlformats-officedocument",
                )

    if expected_processor == PROCESSOR_OCR and text_count == 0:
        raise SmokeFailure("PP-OCRv6 returned no recognized text")
    return {
        "pageCount": len(pages),
        "textCount": text_count,
        "minimumConfidence": minimum_confidence,
        "resourceBytes": resource_bytes,
    }


def _read_json_response(response: Any) -> Any:
    body = response.read()
    try:
        return json.loads(body)
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise SmokeFailure("service returned invalid JSON") from exc


def _request_json(
    url: str,
    *,
    method: str,
    body: bytes | None = None,
    content_type: str | None = None,
    timeout_seconds: float,
) -> Any:
    headers = {"Accept": "application/json"}
    if content_type is not None:
        headers["Content-Type"] = content_type
    http_request = request.Request(url, data=body, headers=headers, method=method)
    try:
        with request.urlopen(http_request, timeout=timeout_seconds) as response:
            return _read_json_response(response)
    except error.HTTPError as exc:
        response_body = exc.read().decode("utf-8", errors="replace")
        raise SmokeFailure(
            f"{method} {url} returned HTTP {exc.code}: {response_body[:500]}"
        ) from exc
    except (error.URLError, TimeoutError, OSError) as exc:
        raise SmokeFailure(f"{method} {url} failed: {exc}") from exc


def wait_until_ready(
    health_url: str,
    expected_processor: str,
    wait_seconds: float,
    request_timeout_seconds: float,
    *,
    get_json: Callable[[str, float], Any] | None = None,
) -> None:
    if wait_seconds < 0 or request_timeout_seconds <= 0:
        raise SmokeFailure("readiness wait must be non-negative and timeout positive")
    if get_json is None:
        get_json = lambda url, timeout: _request_json(
            url, method="GET", timeout_seconds=timeout
        )
    deadline = time.monotonic() + wait_seconds
    last_error: Exception | None = None
    while True:
        try:
            validate_health_response(
                get_json(health_url, min(request_timeout_seconds, 5.0)),
                expected_processor,
            )
            return
        except SmokeFailure as exc:
            last_error = exc
        if time.monotonic() >= deadline:
            raise SmokeFailure(
                f"service did not become ready within {wait_seconds:g}s: {last_error}"
            )
        time.sleep(min(1.0, max(0.0, deadline - time.monotonic())))


def _assert_container_gpu(
    container: str,
    source: str,
    *,
    runner: Callable[..., subprocess.CompletedProcess[str]] = subprocess.run,
) -> dict[str, Any]:
    if not _CONTAINER_NAME_PATTERN.fullmatch(container):
        raise SmokeFailure(f"invalid Docker container name: {container!r}")
    completed = runner(
        ["docker", "exec", container, "python", "-c", source],
        check=False,
        capture_output=True,
        text=True,
    )
    if completed.returncode != 0:
        detail = completed.stderr.strip() or completed.stdout.strip()
        raise SmokeFailure(f"GPU assertion failed in {container}: {detail}")
    lines = [line for line in completed.stdout.splitlines() if line.strip()]
    if not lines:
        raise SmokeFailure(f"GPU assertion in {container} returned no result")
    try:
        result = dict(_require_mapping(json.loads(lines[-1]), "GPU probe result"))
    except json.JSONDecodeError as exc:
        raise SmokeFailure("GPU assertion returned invalid JSON") from exc
    visible = _require_integer(result.get("visibleDeviceCount"), "GPU visibleDeviceCount")
    if visible < 1:
        raise SmokeFailure("GPU probe did not find a visible CUDA device")
    return result


def assert_gpu_container(
    container: str,
    *,
    runner: Callable[..., subprocess.CompletedProcess[str]] = subprocess.run,
) -> dict[str, Any]:
    result = _assert_container_gpu(container, PADDLE_GPU_PROBE_SOURCE, runner=runner)
    if result.get("compiledWithCuda") is not True or result.get("activeDevice") != "gpu:0":
        raise SmokeFailure("Paddle GPU probe did not activate CUDA gpu:0")
    if result.get("deviceFallbackDisabled") is not True:
        raise SmokeFailure("Paddle GPU probe did not confirm disabled fallback")
    return result


def assert_vllm_gpu_container(
    container: str,
    *,
    runner: Callable[..., subprocess.CompletedProcess[str]] = subprocess.run,
) -> dict[str, Any]:
    return _assert_container_gpu(container, VLLM_GPU_PROBE_SOURCE, runner=runner)


def submit_and_observe(
    *,
    jobs_url: str,
    input_path: Path,
    processor_id: str,
    confidence_threshold: float,
    timeout_seconds: float,
    cancel_after_pages: int | None,
    require_live_progress: bool,
) -> tuple[dict[str, Any], list[dict[str, Any]]]:
    body, content_type = build_multipart_request(
        input_path, build_options(processor_id, confidence_threshold)
    )
    created = _require_mapping(
        _request_json(
            jobs_url,
            method="POST",
            body=body,
            content_type=content_type,
            timeout_seconds=timeout_seconds,
        ),
        "create-job response",
    )
    job_id = created.get("id")
    if not isinstance(job_id, str) or not re.fullmatch(r"[0-9a-f]{32}", job_id):
        raise SmokeFailure("create-job response returned an invalid id")
    status_url = f"{jobs_url}/{job_id}"
    result_url = f"{status_url}/result"
    deadline = time.monotonic() + timeout_seconds
    observed: list[dict[str, Any]] = []
    previous_completed = -1
    cancellation_sent = False
    while True:
        status_payload = _request_json(
            status_url,
            method="GET",
            timeout_seconds=min(STATUS_REQUEST_TIMEOUT_SECONDS, timeout_seconds),
        )
        current = validate_job_status(
            status_payload,
            expected_job_id=job_id,
            expected_processor=processor_id,
        )
        completed = int(current["completedPages"])
        if completed < previous_completed:
            raise SmokeFailure("measured completed-page progress regressed")
        previous_completed = completed
        observed.append(current)

        if cancel_after_pages is not None and not cancellation_sent and completed >= cancel_after_pages:
            current = validate_job_status(
                _request_json(
                    status_url,
                    method="DELETE",
                    timeout_seconds=min(STATUS_REQUEST_TIMEOUT_SECONDS, timeout_seconds),
                ),
                expected_job_id=job_id,
                expected_processor=processor_id,
            )
            observed.append(current)
            cancellation_sent = True

        state = current["state"]
        if state in {"succeeded", "failed", "canceled"}:
            break
        if time.monotonic() >= deadline:
            raise SmokeFailure(f"job {job_id} did not complete within {timeout_seconds:g}s")
        time.sleep(0.1)

    if cancel_after_pages is not None:
        if not cancellation_sent:
            raise SmokeFailure("job completed before the requested cancellation boundary")
        if current["state"] != "canceled":
            raise SmokeFailure(f"canceled job reached unexpected state {current['state']!r}")
        return {"state": "canceled", "pageCount": current["completedPages"]}, observed
    if current["state"] != "succeeded":
        raise SmokeFailure(f"job failed: {current.get('error')!r}")
    total_pages = int(current["totalPages"])
    if require_live_progress and total_pages > 1 and not any(
        status["state"] == "running" and 0 < status["completedPages"] < total_pages
        for status in observed
    ):
        raise SmokeFailure("no intermediate measured page-progress observation was visible")
    result = validate_job_result(
        _request_json(result_url, method="GET", timeout_seconds=timeout_seconds),
        expected_processor=processor_id,
        expected_pages=total_pages,
        confidence_threshold=confidence_threshold,
    )
    result["state"] = "succeeded"
    return result, observed


def _build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--endpoint", required=True)
    parser.add_argument("--input", required=True, type=Path)
    parser.add_argument("--processor", required=True, choices=sorted(PROCESSORS))
    parser.add_argument(
        "--confidence-threshold", type=float, default=DEFAULT_CONFIDENCE_THRESHOLD
    )
    parser.add_argument("--wait-seconds", type=float, default=0.0)
    parser.add_argument(
        "--request-timeout-seconds",
        type=float,
        default=DEFAULT_REQUEST_TIMEOUT_SECONDS,
    )
    parser.add_argument("--gpu-container")
    parser.add_argument("--vllm-container")
    parser.add_argument("--require-live-progress", action="store_true")
    parser.add_argument("--cancel-after-pages", type=int)
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    args = _build_parser().parse_args(argv)
    try:
        if args.request_timeout_seconds <= 0:
            raise SmokeFailure("request timeout must be positive")
        if args.cancel_after_pages is not None and args.cancel_after_pages < 0:
            raise SmokeFailure("cancel-after-pages cannot be negative")
        health_url, jobs_url = _service_urls(args.endpoint)
        wait_until_ready(
            health_url,
            args.processor,
            args.wait_seconds,
            args.request_timeout_seconds,
        )
        print(f"PASS health processor={args.processor} url={health_url}")
        if args.gpu_container:
            gpu = assert_gpu_container(args.gpu_container)
            print(
                f"PASS paddle-gpu active={gpu['activeDevice']} "
                f"visible={gpu['visibleDeviceCount']} fallback=disabled"
            )
        if args.vllm_container:
            gpu = assert_vllm_gpu_container(args.vllm_container)
            print(
                f"PASS vllm-gpu active={gpu['activeDevice']} "
                f"visible={gpu['visibleDeviceCount']} cuda={gpu.get('cudaVersion')}"
            )
        summary, observations = submit_and_observe(
            jobs_url=jobs_url,
            input_path=args.input,
            processor_id=args.processor,
            confidence_threshold=args.confidence_threshold,
            timeout_seconds=args.request_timeout_seconds,
            cancel_after_pages=args.cancel_after_pages,
            require_live_progress=args.require_live_progress,
        )
        print(
            f"PASS job state={summary['state']} pages={summary['pageCount']} "
            f"observations={len(observations)} texts={summary.get('textCount', 0)} "
            f"resources={summary.get('resourceBytes', 0)}"
        )
        return 0
    except SmokeFailure as exc:
        print(f"FAIL {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
