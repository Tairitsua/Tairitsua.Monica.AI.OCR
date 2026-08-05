from __future__ import annotations

import hashlib
import importlib.util
import io
import tempfile
import unittest
import urllib.error
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
MODULE_PATH = ROOT / "containers" / "paddleocr" / "verified_wheel_cache.py"
SPEC = importlib.util.spec_from_file_location("verified_wheel_cache", MODULE_PATH)
assert SPEC is not None and SPEC.loader is not None
verified_wheel_cache = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(verified_wheel_cache)


class FakeResponse:
    def __init__(
        self,
        payload: bytes,
        *,
        status: int = 200,
        headers: dict[str, str] | None = None,
        url: str = verified_wheel_cache.FLASH_ATTENTION_URL,
        fail_after_first_read: bool = False,
    ) -> None:
        self.status = status
        self.headers = headers or {}
        self._stream = io.BytesIO(payload)
        self._url = url
        self._fail_after_first_read = fail_after_first_read
        self._reads = 0

    def __enter__(self) -> "FakeResponse":
        return self

    def __exit__(self, *_: object) -> None:
        return None

    def geturl(self) -> str:
        return self._url

    def read(self, size: int = -1) -> bytes:
        self._reads += 1
        if self._fail_after_first_read and self._reads > 1:
            raise urllib.error.URLError("simulated interruption")
        return self._stream.read(min(size, 4) if size >= 0 else size)


class SequenceOpener:
    def __init__(self, *responses: FakeResponse) -> None:
        self.responses = list(responses)
        self.requests: list[object] = []

    def __call__(self, request: object, _: int) -> FakeResponse:
        self.requests.append(request)
        if not self.responses:
            raise AssertionError("unexpected request")
        return self.responses.pop(0)


class VerifiedWheelCacheTests(unittest.TestCase):
    def _fetch(
        self,
        directory: Path,
        payload: bytes,
        opener: SequenceOpener,
        *,
        attempts: int = 3,
    ) -> Path:
        return verified_wheel_cache.fetch_verified_wheel(
            directory,
            filename="fixture.whl",
            expected_size=len(payload),
            expected_sha256=hashlib.sha256(payload).hexdigest(),
            attempts=attempts,
            timeout_seconds=1,
            open_request=opener,
        )

    def test_interrupted_download_resumes_with_a_valid_range(self) -> None:
        payload = b"0123456789"
        opener = SequenceOpener(
            FakeResponse(
                payload,
                headers={"Content-Length": str(len(payload))},
                fail_after_first_read=True,
            ),
            FakeResponse(
                payload[4:],
                status=206,
                headers={"Content-Range": f"bytes 4-9/{len(payload)}"},
            ),
        )
        with tempfile.TemporaryDirectory() as directory:
            wheel = self._fetch(Path(directory), payload, opener)

            self.assertEqual(payload, wheel.read_bytes())
            self.assertIsNone(opener.requests[0].get_header("Range"))
            self.assertEqual("bytes=4-", opener.requests[1].get_header("Range"))

    def test_ignored_range_restarts_from_zero(self) -> None:
        payload = b"abcdefghij"
        opener = SequenceOpener(
            FakeResponse(
                payload,
                headers={"Content-Length": str(len(payload))},
            )
        )
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "fixture.whl.part").write_bytes(payload[:3])

            wheel = self._fetch(root, payload, opener)

            self.assertEqual(payload, wheel.read_bytes())
            self.assertEqual("bytes=3-", opener.requests[0].get_header("Range"))

    def test_malformed_content_range_is_rejected_without_losing_partial_data(self) -> None:
        payload = b"abcdefghij"
        opener = SequenceOpener(
            FakeResponse(
                payload[3:],
                status=206,
                headers={"Content-Range": "bytes 4-9/10"},
            )
        )
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            partial = root / "fixture.whl.part"
            partial.write_bytes(payload[:3])

            with self.assertRaisesRegex(
                verified_wheel_cache.WheelCacheError,
                "audited byte range",
            ):
                self._fetch(root, payload, opener, attempts=1)

            self.assertEqual(payload[:3], partial.read_bytes())

    def test_oversized_and_digest_mismatched_payloads_are_rejected(self) -> None:
        payload = b"expected"
        scenarios = (
            (
                FakeResponse(payload + b"!", headers={}),
                "exceeded the audited size",
            ),
            (
                FakeResponse(b"tampered", headers={"Content-Length": "8"}),
                "SHA-256",
            ),
        )
        for response, message in scenarios:
            with self.subTest(message=message), tempfile.TemporaryDirectory() as directory:
                with self.assertRaisesRegex(
                    verified_wheel_cache.WheelCacheError,
                    message,
                ):
                    self._fetch(
                        Path(directory),
                        payload,
                        SequenceOpener(response),
                        attempts=1,
                    )

    def test_untrusted_final_redirect_origin_is_rejected(self) -> None:
        payload = b"expected"
        response = FakeResponse(
            payload,
            headers={"Content-Length": str(len(payload))},
            url="https://example.invalid/signed-wheel",
        )
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaisesRegex(
                verified_wheel_cache.WheelCacheError,
                "audited HTTPS GitHub origins",
            ):
                self._fetch(
                    Path(directory),
                    payload,
                    SequenceOpener(response),
                    attempts=1,
                )

    def test_verified_cached_wheel_is_reused_without_network_access(self) -> None:
        payload = b"already cached"
        opener = SequenceOpener()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "fixture.whl").write_bytes(payload)

            wheel = self._fetch(root, payload, opener)

            self.assertEqual(payload, wheel.read_bytes())
            self.assertEqual([], opener.requests)

    def test_install_lock_changes_only_the_audited_url(self) -> None:
        source = (
            "header\n"
            f"flash-attn @ {verified_wheel_cache.FLASH_ATTENTION_URL} \\\n"
            f"    --hash=sha256:{verified_wheel_cache.FLASH_ATTENTION_SHA256}\n"
            "tail\n"
        )
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source_lock = root / "source.lock"
            destination_lock = root / "install.lock"
            wheel = root / verified_wheel_cache.FLASH_ATTENTION_FILENAME
            source_lock.write_text(source, encoding="utf-8")
            wheel.write_bytes(b"fixture")

            verified_wheel_cache.write_install_lock(
                source_lock,
                destination_lock,
                wheel,
            )

            rendered = destination_lock.read_text(encoding="utf-8")
            self.assertEqual(
                source.replace(
                    verified_wheel_cache.FLASH_ATTENTION_URL,
                    wheel.resolve().as_uri(),
                ),
                rendered,
            )
            self.assertEqual(
                source.replace(
                    verified_wheel_cache.FLASH_ATTENTION_URL,
                    "<local-wheel>",
                ),
                rendered.replace(wheel.resolve().as_uri(), "<local-wheel>"),
            )


if __name__ == "__main__":
    unittest.main()
