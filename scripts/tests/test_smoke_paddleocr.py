from __future__ import annotations

import base64
from contextlib import redirect_stderr, redirect_stdout
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
from pathlib import Path
import subprocess
import tempfile
import threading
import unittest

from scripts import smoke_paddleocr


JOB_ID = "a" * 32


def recognition_result(page_count: int = 1) -> dict[str, object]:
    return {
        "processorId": smoke_paddleocr.PROCESSOR_OCR,
        "providerVersion": "3.7.0",
        "pages": [
            {
                "pageNumber": page,
                "inputWidth": 1200,
                "inputHeight": 360,
                "coordinateWidth": 1200,
                "coordinateHeight": 360,
                "providerResult": {
                    "rec_texts": ["Monica OCR"],
                    "rec_scores": [0.96],
                    "rec_polys": [[[10, 10], [110, 10], [110, 30], [10, 30]]],
                },
                "alignedPageImage": {
                    "mediaType": "image/png",
                    "data": base64.b64encode(b"png fixture").decode(),
                    "width": 1200,
                    "height": 360,
                },
            }
            for page in range(1, page_count + 1)
        ],
    }


class PaddleOcrSmokeTests(unittest.TestCase):
    def test_options_are_model_specific(self) -> None:
        ocr = smoke_paddleocr.build_options(smoke_paddleocr.PROCESSOR_OCR, 0.6)
        structure = smoke_paddleocr.build_options(
            smoke_paddleocr.PROCESSOR_STRUCTURE, 0.6
        )
        vl = smoke_paddleocr.build_options(smoke_paddleocr.PROCESSOR_VL, 0.6)

        self.assertEqual(0.6, ocr["minimumConfidence"])
        self.assertNotIn("useTableRecognition", ocr)
        self.assertIs(structure["useTableRecognition"], True)
        self.assertIs(structure["returnMarkdown"], True)
        self.assertIs(structure["returnDocx"], True)
        self.assertNotIn("minimumConfidence", vl)
        self.assertIs(vl["mergeLayoutBlocks"], True)
        self.assertIs(vl["returnMarkdown"], True)

    def test_multipart_request_contains_local_bytes_and_typed_options(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'unsafe"name.png'
            path.write_bytes(b"document bytes")
            body, content_type = smoke_paddleocr.build_multipart_request(
                path,
                {"minimumConfidence": 0.5},
                boundary="fixed-boundary",
            )

        self.assertEqual("multipart/form-data; boundary=fixed-boundary", content_type)
        self.assertIn(b'document bytes', body)
        self.assertIn(b'filename="unsafe_name.png"', body)
        self.assertIn(b'{"minimumConfidence":0.5}', body)
        self.assertNotIn(b"file://", body)

    def test_health_requires_ready_exact_processor_and_version(self) -> None:
        payload = {
            "status": "ready",
            "processorId": smoke_paddleocr.PROCESSOR_STRUCTURE,
            "providerVersion": "3.7.0",
            "queueCapacity": 4,
        }
        self.assertEqual(
            smoke_paddleocr.PROCESSOR_STRUCTURE,
            smoke_paddleocr.validate_health_response(
                payload, smoke_paddleocr.PROCESSOR_STRUCTURE
            ),
        )
        with self.assertRaisesRegex(smoke_paddleocr.SmokeFailure, "does not match"):
            smoke_paddleocr.validate_health_response(
                payload, smoke_paddleocr.PROCESSOR_OCR
            )
        payload["providerVersion"] = "3.6.0"
        with self.assertRaisesRegex(smoke_paddleocr.SmokeFailure, "3.7.0"):
            smoke_paddleocr.validate_health_response(payload)

    def test_status_rejects_non_monotonic_or_incomplete_terminal_shape(self) -> None:
        status = {
            "id": JOB_ID,
            "processorId": smoke_paddleocr.PROCESSOR_OCR,
            "state": "succeeded",
            "stage": "completed",
            "completedPages": 1,
            "totalPages": 2,
        }
        with self.assertRaisesRegex(smoke_paddleocr.SmokeFailure, "every page"):
            smoke_paddleocr.validate_job_status(
                status,
                expected_job_id=JOB_ID,
                expected_processor=smoke_paddleocr.PROCESSOR_OCR,
            )

    def test_recognition_result_requires_aligned_arrays_polygons_and_confidence(self) -> None:
        result = recognition_result()
        summary = smoke_paddleocr.validate_job_result(
            result,
            expected_processor=smoke_paddleocr.PROCESSOR_OCR,
            expected_pages=1,
            confidence_threshold=0.5,
        )

        self.assertEqual(1, summary["textCount"])
        self.assertEqual(0.96, summary["minimumConfidence"])
        self.assertGreater(summary["resourceBytes"], 0)

        result["pages"][0]["providerResult"]["rec_scores"] = []  # type: ignore[index]
        with self.assertRaisesRegex(smoke_paddleocr.SmokeFailure, "must align"):
            smoke_paddleocr.validate_job_result(
                result,
                expected_processor=smoke_paddleocr.PROCESSOR_OCR,
                expected_pages=1,
                confidence_threshold=0.5,
            )

    def test_document_parser_result_requires_safe_markdown_payload(self) -> None:
        result = {
            "processorId": smoke_paddleocr.PROCESSOR_STRUCTURE,
            "providerVersion": "3.7.0",
            "pages": [
                {
                    "pageNumber": 1,
                    "inputWidth": 1200,
                    "inputHeight": 360,
                    "coordinateWidth": 1200,
                    "coordinateHeight": 360,
                    "providerResult": {"parsing_res_list": []},
                    "markdown": {"text": "# Invoice"},
                    "resources": {
                        "chart.png": {
                            "mediaType": "image/png",
                            "data": base64.b64encode(b"image fixture").decode(),
                            "fileName": "chart.png",
                            "width": 20,
                            "height": 10,
                        }
                    },
                    "docx": {
                        "mediaType": "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                        "data": base64.b64encode(b"docx fixture").decode(),
                    },
                }
            ],
        }

        summary = smoke_paddleocr.validate_job_result(
            result,
            expected_processor=smoke_paddleocr.PROCESSOR_STRUCTURE,
            expected_pages=1,
            confidence_threshold=0.5,
        )

        self.assertGreater(summary["resourceBytes"], 0)

    def test_paddle_and_vllm_gpu_probes_require_real_cuda_evidence(self) -> None:
        outputs = iter(
            [
                {
                    "activeDevice": "gpu:0",
                    "compiledWithCuda": True,
                    "deviceFallbackDisabled": True,
                    "visibleDeviceCount": 1,
                },
                {
                    "activeDevice": "cuda:0",
                    "cudaVersion": "12.6",
                    "visibleDeviceCount": 1,
                },
            ]
        )

        def runner(*args: object, **kwargs: object) -> subprocess.CompletedProcess[str]:
            command = args[0]
            self.assertEqual(["docker", "exec", "ocr-gpu", "python", "-c"], command[:5])
            return subprocess.CompletedProcess(
                command, 0, stdout=json.dumps(next(outputs)) + "\n", stderr=""
            )

        paddle = smoke_paddleocr.assert_gpu_container("ocr-gpu", runner=runner)
        vllm = smoke_paddleocr.assert_vllm_gpu_container("ocr-gpu", runner=runner)

        self.assertEqual("gpu:0", paddle["activeDevice"])
        self.assertEqual("12.6", vllm["cudaVersion"])

    def test_cli_uses_async_job_protocol_and_observes_page_progress(self) -> None:
        received_body = b""
        status_reads = 0

        class Handler(BaseHTTPRequestHandler):
            def do_GET(self) -> None:
                nonlocal status_reads
                if self.path == "/health":
                    self._write_json(
                        {
                            "status": "ready",
                            "processorId": smoke_paddleocr.PROCESSOR_OCR,
                            "providerVersion": "3.7.0",
                            "queueCapacity": 4,
                        }
                    )
                elif self.path == f"/v1/jobs/{JOB_ID}/result":
                    self._write_json(recognition_result(page_count=2))
                else:
                    status_reads += 1
                    completed = min(status_reads, 2)
                    terminal = completed == 2
                    self._write_json(
                        {
                            "id": JOB_ID,
                            "processorId": smoke_paddleocr.PROCESSOR_OCR,
                            "state": "succeeded" if terminal else "running",
                            "stage": "completed" if terminal else "analyzing",
                            "completedPages": completed,
                            "totalPages": 2,
                        }
                    )

            def do_POST(self) -> None:
                nonlocal received_body
                received_body = self.rfile.read(int(self.headers["Content-Length"]))
                self._write_json(
                    {
                        "id": JOB_ID,
                        "statusUrl": f"/v1/jobs/{JOB_ID}",
                        "resultUrl": f"/v1/jobs/{JOB_ID}/result",
                    },
                    status_code=202,
                )

            def _write_json(self, payload: object, status_code: int = 200) -> None:
                body = json.dumps(payload).encode()
                self.send_response(status_code)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

            def log_message(self, format: str, *args: object) -> None:
                return

        server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            with tempfile.TemporaryDirectory() as directory:
                path = Path(directory) / "two-pages.tiff"
                path.write_bytes(b"fixture document")
                output = io.StringIO()
                errors = io.StringIO()
                with redirect_stdout(output), redirect_stderr(errors):
                    exit_code = smoke_paddleocr.main(
                        [
                            "--endpoint",
                            f"http://127.0.0.1:{server.server_port}",
                            "--input",
                            str(path),
                            "--processor",
                            smoke_paddleocr.PROCESSOR_OCR,
                            "--require-live-progress",
                            "--request-timeout-seconds",
                            "5",
                        ]
                    )
        finally:
            server.shutdown()
            server.server_close()
            thread.join(timeout=5)

        self.assertEqual(0, exit_code, errors.getvalue())
        self.assertIn("PASS health", output.getvalue())
        self.assertIn("PASS job state=succeeded pages=2", output.getvalue())
        self.assertIn(b"fixture document", received_body)
        self.assertNotIn(b"://", received_body)


if __name__ == "__main__":
    unittest.main()
