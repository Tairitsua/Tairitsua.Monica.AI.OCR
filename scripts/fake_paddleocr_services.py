#!/usr/bin/env python3
"""Local-only deterministic Paddle job services for real browser tests.

The fixture services implement the same asynchronous HTTP boundary as the
container gateway. They never replace container inference tests; they make the
full adaptive UI interaction matrix deterministic and runnable on ordinary CI.
"""

from __future__ import annotations

import argparse
import base64
from dataclasses import dataclass, field
from datetime import UTC, datetime
from email.parser import BytesParser
from email.policy import default as email_policy
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import re
import signal
import struct
import sys
import threading
from typing import Any, Mapping, Sequence
from uuid import uuid4
import zlib


PROCESSORS = (
    "paddle.pp-ocrv6",
    "paddle.pp-structure-v3",
    "paddle.paddleocr-vl-1.6",
)
JOB_PATH = re.compile(r"^/v1/jobs/([0-9a-f]{32})(?:/(result))?$")
MAX_FIXTURE_UPLOAD_BYTES = 21 * 1024 * 1024


def _png(width: int, height: int, rgb: tuple[int, int, int]) -> bytes:
    def chunk(kind: bytes, data: bytes) -> bytes:
        return (
            struct.pack(">I", len(data))
            + kind
            + data
            + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
        )

    row = bytes(rgb) * width
    pixels = b"".join(b"\0" + row for _ in range(height))
    header = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    return (
        b"\x89PNG\r\n\x1a\n"
        + chunk(b"IHDR", header)
        + chunk(b"IDAT", zlib.compress(pixels, 9))
        + chunk(b"IEND", b"")
    )


def _binary_payload(
    content: bytes,
    media_type: str,
    *,
    file_name: str | None = None,
    width: int | None = None,
    height: int | None = None,
) -> dict[str, Any]:
    result: dict[str, Any] = {
        "mediaType": media_type,
        "data": base64.b64encode(content).decode("ascii"),
    }
    if file_name is not None:
        result["fileName"] = file_name
    if width is not None:
        result["width"] = width
    if height is not None:
        result["height"] = height
    return result


def _recognition_page(page_number: int) -> dict[str, Any]:
    width, height = 320, 160
    y = 12 if page_number == 1 else 76
    text = "Monica OCR" if page_number == 1 else "Measured page progress"
    polygon = [[12, y], [292, y], [292, y + 42], [12, y + 42]]
    return {
        "pageNumber": page_number,
        "inputWidth": width,
        "inputHeight": height,
        "coordinateWidth": width,
        "coordinateHeight": height,
        "providerResult": {
            "model_settings": {
                "use_doc_preprocessor": True,
                "use_textline_orientation": True,
            },
            "dt_polys": [polygon],
            "textline_orientation_angles": [0],
            "text_rec_score_thresh": 0.5,
            "rec_texts": [text],
            "rec_scores": [0.9875 if page_number == 1 else 0.8125],
            "rec_polys": [polygon],
            "rec_boxes": [[12, y, 292, y + 42]],
        },
        "alignedPageImage": _binary_payload(
            _png(width, height, (246, 248, 251)),
            "image/png",
            width=width,
            height=height,
        ),
    }


def _parsing_page(processor_id: str, page_number: int) -> dict[str, Any]:
    width, height = 320, 420
    image_path = "imgs/chart.png"
    heading = "Structured OCR workbench" if page_number == 1 else "Second parsed page"
    blocks = [
        {
            "block_id": 1,
            "block_label": "doc_title",
            "block_content": heading,
            "block_polygon_points": [[18, 18], [160, 14], [300, 16], [298, 58], [20, 60]],
            "score": 0.975 if processor_id == "paddle.pp-structure-v3" else None,
        },
        {
            "block_id": 2,
            "block_label": "table",
            "block_content": "<table><tr><th>Model</th><th>Pages</th></tr><tr><td>PaddleOCR</td><td>2</td></tr></table>",
            "block_bbox": [18, 82, 302, 170],
            "score": 0.88 if processor_id == "paddle.pp-structure-v3" else None,
        },
        {
            "block_id": 3,
            "block_label": "display_formula",
            "block_content": "E = mc^2",
            "block_bbox": [18, 194, 172, 238],
        },
        {
            "block_id": 4,
            "block_label": "chart",
            "block_content": image_path,
            "block_bbox": [18, 260, 302, 398],
        },
    ]
    # ``None`` is not emitted because exact Paddle fixtures omit confidence
    # where the upstream VLM does not report it.
    for block in blocks:
        if block.get("score") is None:
            block.pop("score", None)
    markdown = f"# {heading}\n\n![Chart]({image_path})"
    return {
        "pageNumber": page_number,
        "inputWidth": width,
        "inputHeight": height,
        "coordinateWidth": width,
        "coordinateHeight": height,
        "providerResult": {
            "model_settings": {
                "use_doc_preprocessor": True,
                "use_layout_detection": True,
                "use_table_recognition": True,
                "use_formula_recognition": True,
                "use_chart_recognition": True,
            },
            "layout_det_res": {
                "boxes": [
                    {
                        "label": "doc_title",
                        "score": 0.975,
                        "coordinate": [18, 18, 300, 60],
                    }
                ]
            },
            "parsing_res_list": blocks,
        },
        "alignedPageImage": _binary_payload(
            _png(width, height, (250, 247, 241)),
            "image/png",
            width=width,
            height=height,
        ),
        "resources": {
            image_path: _binary_payload(
                _png(80, 48, (16, 185, 129)),
                "image/png",
                file_name=image_path,
                width=80,
                height=48,
            )
        },
        "markdown": {"text": markdown},
        "docx": _binary_payload(
            b"fixture-docx-" + str(page_number).encode("ascii"),
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            file_name="result.docx",
        ),
    }


def result_fixture(processor_id: str) -> dict[str, Any]:
    if processor_id == "paddle.pp-ocrv6":
        pages = [_recognition_page(1), _recognition_page(2)]
    elif processor_id in PROCESSORS:
        pages = [_parsing_page(processor_id, 1), _parsing_page(processor_id, 2)]
    else:
        raise ValueError(f"unsupported fixture processor: {processor_id}")
    return {
        "processorId": processor_id,
        "providerVersion": "3.7.0",
        "pages": pages,
    }


def parse_options(content_type: str, body: bytes) -> Mapping[str, Any]:
    if not content_type.casefold().startswith("multipart/form-data;"):
        raise ValueError("fixture submissions must use multipart/form-data")
    message = BytesParser(policy=email_policy).parsebytes(
        f"Content-Type: {content_type}\r\nMIME-Version: 1.0\r\n\r\n".encode("ascii") + body
    )
    for part in message.iter_parts():
        if part.get_param("name", header="content-disposition") == "options":
            payload = json.loads(part.get_payload(decode=True) or b"null")
            if not isinstance(payload, dict):
                raise ValueError("options must be a JSON object")
            return payload
    raise ValueError("multipart submission did not include options")


@dataclass(slots=True)
class FixtureJob:
    id: str
    options: Mapping[str, Any]
    poll_count: int = 0
    canceled: bool = False
    created_at: datetime = field(default_factory=lambda: datetime.now(UTC))
    started_at: datetime | None = None
    completed_at: datetime | None = None

    def status(self, processor_id: str) -> dict[str, Any]:
        if self.canceled:
            state, stage, completed = (
                "canceled",
                "completed",
                max(0, min(1, self.poll_count - 1)),
            )
        elif self.poll_count == 0:
            state, stage, completed = "queued", "queued", 0
        elif self.poll_count == 1:
            state, stage, completed = "running", "analyzing", 0
        elif self.poll_count == 2:
            state, stage, completed = "running", "analyzing", 1
        elif self.poll_count == 3:
            state, stage, completed = "running", "finalizing", 2
        else:
            state, stage, completed = "succeeded", "completed", 2
        now = datetime.now(UTC)
        if state in {"running", "succeeded", "failed"} and self.started_at is None:
            self.started_at = now
        if state in {"succeeded", "failed", "canceled"} and self.completed_at is None:
            self.completed_at = now
        self.poll_count += 1

        def timestamp(value: datetime | None) -> str | None:
            return value.isoformat().replace("+00:00", "Z") if value is not None else None

        return {
            "id": self.id,
            "processorId": processor_id,
            "state": state,
            "stage": stage,
            "completedPages": completed,
            "totalPages": 2,
            "createdAt": timestamp(self.created_at),
            "startedAt": timestamp(self.started_at),
            "completedAt": timestamp(self.completed_at),
            "cancelRequested": self.canceled,
            "error": None,
        }


@dataclass(slots=True)
class FixtureState:
    processor_id: str
    jobs: dict[str, FixtureJob] = field(default_factory=dict)
    lock: threading.Lock = field(default_factory=threading.Lock)


class FixtureRequestHandler(BaseHTTPRequestHandler):
    server_version = "MonicaOcrFixture/1.0"
    protocol_version = "HTTP/1.1"

    @property
    def state(self) -> FixtureState:
        return self.server.fixture_state  # type: ignore[attr-defined]

    def log_message(self, format: str, *args: object) -> None:
        return

    def _json(self, status: int, payload: Any) -> None:
        body = json.dumps(payload, separators=(",", ":"), allow_nan=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def _job_match(self) -> re.Match[str] | None:
        return JOB_PATH.fullmatch(self.path.split("?", 1)[0])

    def do_GET(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        if self.path == "/health":
            self._json(
                200,
                {
                    "status": "ready",
                    "processorId": self.state.processor_id,
                    "providerVersion": "3.7.0",
                    "queueCapacity": 4,
                },
            )
            return
        if self.path == "/test/requests":
            with self.state.lock:
                requests = [job.options for job in self.state.jobs.values()]
            self._json(200, requests)
            return
        match = self._job_match()
        if match is None:
            self._json(404, {"detail": "not found"})
            return
        with self.state.lock:
            job = self.state.jobs.get(match.group(1))
            if job is None:
                self._json(404, {"detail": "job not found"})
                return
            if match.group(2) == "result":
                if not job.canceled and job.poll_count >= 5:
                    self._json(200, result_fixture(self.state.processor_id))
                else:
                    self._json(409, {"detail": "result not ready"})
                return
            response = job.status(self.state.processor_id)
        self._json(200, response)

    def do_POST(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        if self.path != "/v1/jobs":
            self._json(404, {"detail": "not found"})
            return
        try:
            length = int(self.headers.get("Content-Length", "-1"))
        except ValueError:
            length = -1
        if length < 1 or length > MAX_FIXTURE_UPLOAD_BYTES:
            self._json(413, {"detail": "invalid upload length"})
            return
        try:
            options = parse_options(
                self.headers.get("Content-Type", ""),
                self.rfile.read(length),
            )
        except (ValueError, json.JSONDecodeError) as exc:
            self._json(422, {"detail": str(exc)})
            return
        job_id = uuid4().hex
        with self.state.lock:
            self.state.jobs[job_id] = FixtureJob(job_id, options)
        self._json(
            202,
            {
                "id": job_id,
                "statusUrl": f"/v1/jobs/{job_id}",
                "resultUrl": f"/v1/jobs/{job_id}/result",
            },
        )

    def do_DELETE(self) -> None:  # noqa: N802 - BaseHTTPRequestHandler API
        match = self._job_match()
        if match is None or match.group(2) is not None:
            self._json(404, {"detail": "not found"})
            return
        with self.state.lock:
            job = self.state.jobs.get(match.group(1))
            if job is None:
                self._json(404, {"detail": "job not found"})
                return
            job.canceled = True
            response = job.status(self.state.processor_id)
        self._json(200, response)


class FixtureServer(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True

    def __init__(self, address: tuple[str, int], processor_id: str) -> None:
        self.fixture_state = FixtureState(processor_id)
        super().__init__(address, FixtureRequestHandler)

    def handle_error(self, request: Any, client_address: Any) -> None:
        # Cancellation deliberately closes an in-flight status request. That
        # is a successful browser scenario, not a fixture-server failure.
        exception = sys.exc_info()[1]
        if isinstance(exception, (BrokenPipeError, ConnectionResetError)):
            return
        super().handle_error(request, client_address)


class FixtureServices:
    def __init__(self, host: str, ports: Sequence[int]) -> None:
        if len(ports) != len(PROCESSORS) or len(set(ports)) != len(ports):
            raise ValueError("exactly three unique fixture ports are required")
        self._servers = [
            FixtureServer((host, port), processor)
            for processor, port in zip(PROCESSORS, ports, strict=True)
        ]
        self._threads: list[threading.Thread] = []

    def start(self) -> None:
        for server in self._servers:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            self._threads.append(thread)

    def close(self) -> None:
        for server in self._servers:
            server.shutdown()
        for server in self._servers:
            server.server_close()
        for thread in self._threads:
            thread.join(timeout=5)
        self._threads.clear()

    def __enter__(self) -> "FixtureServices":
        self.start()
        return self

    def __exit__(self, *_: object) -> None:
        self.close()


def parse_args(argv: Sequence[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--ports", default="18080,18082,18084")
    return parser.parse_args(argv)


def main(argv: Sequence[str] | None = None) -> int:
    args = parse_args(argv)
    ports = tuple(int(part) for part in args.ports.split(","))
    stopped = threading.Event()
    signal.signal(signal.SIGINT, lambda *_: stopped.set())
    signal.signal(signal.SIGTERM, lambda *_: stopped.set())
    with FixtureServices(args.host, ports):
        print(
            "READY "
            + " ".join(
                f"{processor}=http://{args.host}:{port}"
                for processor, port in zip(PROCESSORS, ports, strict=True)
            ),
            flush=True,
        )
        stopped.wait()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
