from __future__ import annotations

import asyncio
from io import BytesIO
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from fastapi import HTTPException, UploadFile
from PIL import Image

from gateway.app import _page_count, _save_upload


class GatewayInputValidationTests(unittest.TestCase):
    def test_input_byte_limit_returns_structured_detail(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            upload = UploadFile(file=BytesIO(b"four"), filename="sample.bin")
            with patch("gateway.app.MAXIMUM_INPUT_BYTES", 3):
                with self.assertRaises(HTTPException) as raised:
                    asyncio.run(_save_upload(upload, Path(directory)))

        self._assert_limit(raised.exception, "inputBytes", 3, 4)

    def test_pdf_page_limit_is_rejected_before_raster_dimension_scanning(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "too-many-pages.pdf"
            first = Image.new("RGB", (40, 40), "white")
            second = Image.new("RGB", (40, 40), "white")
            first.save(path, format="PDF", resolution=72, save_all=True, append_images=[second])

            with patch("gateway.app.MAXIMUM_PAGES", 1):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "application/pdf")

        self._assert_limit(raised.exception, "pageCount", 1, 2)

    def test_tiff_page_limit_is_rejected_before_frame_dimension_scanning(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "too-many-pages.tiff"
            first = Image.new("1", (40, 40))
            second = Image.new("1", (40, 40))
            first.save(path, format="TIFF", compression="tiff_lzw", save_all=True, append_images=[second])

            with patch("gateway.app.MAXIMUM_PAGES", 1):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "image/tiff")

        self._assert_limit(raised.exception, "pageCount", 1, 2)

    def test_compressed_image_is_rejected_by_decoded_pixel_dimensions(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "oversized.png"
            Image.new("1", (100, 100)).save(path, format="PNG", optimize=True)

            with patch("gateway.app.MAXIMUM_PAGE_PIXELS", 9_999):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "image/png")

        self._assert_limit(raised.exception, "pagePixels", 9_999, 10_000)

    def test_configured_page_limit_replaces_pillows_implicit_threshold(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "valid-under-configured-limit.png"
            Image.new("1", (20, 10)).save(path, format="PNG", optimize=True)

            with (
                patch("gateway.app.Image.MAX_IMAGE_PIXELS", 100),
                patch("gateway.app.MAXIMUM_PAGE_PIXELS", 1_000),
            ):
                self.assertEqual(1, _page_count(path, "image/png"))
                self.assertIsNone(Image.MAX_IMAGE_PIXELS)

    def test_every_compressed_tiff_frame_is_dimension_checked(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "oversized.tiff"
            first = Image.new("1", (32, 32))
            second = Image.new("1", (256, 16))
            first.save(path, format="TIFF", compression="tiff_lzw", save_all=True, append_images=[second])

            with patch("gateway.app.MAXIMUM_PAGE_DIMENSION", 128):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "image/tiff")

        self._assert_limit(raised.exception, "pageDimension", 128, 256)

    def test_compressed_multi_page_tiff_obeys_aggregate_pixel_budget(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "aggregate.tiff"
            first = Image.new("1", (100, 100))
            second = Image.new("1", (100, 100))
            first.save(path, format="TIFF", compression="tiff_lzw", save_all=True, append_images=[second])

            with patch("gateway.app.MAXIMUM_DOCUMENT_PIXELS", 19_999):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "image/tiff")

        self._assert_limit(raised.exception, "documentPixels", 19_999, 20_000)

    def test_pdf_pages_are_checked_at_paddlex_fixed_two_x_render_scale(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "oversized.pdf"
            first = Image.new("RGB", (40, 40), "white")
            second = Image.new("RGB", (200, 20), "white")
            first.save(path, format="PDF", resolution=72, save_all=True, append_images=[second])

            with patch("gateway.app.MAXIMUM_PAGE_DIMENSION", 300):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "application/pdf")

        self._assert_limit(raised.exception, "pageDimension", 300)

    def _assert_limit(
        self,
        exception: HTTPException,
        kind: str,
        limit: int,
        actual: int | None = None,
    ) -> None:
        self.assertEqual(413, exception.status_code)
        self.assertIsInstance(exception.detail, dict)
        self.assertEqual("ocrLimitExceeded", exception.detail["code"])
        self.assertEqual(kind, exception.detail["kind"])
        self.assertEqual(limit, exception.detail["limit"])
        if actual is None:
            self.assertGreater(exception.detail["actual"], limit)
        else:
            self.assertEqual(actual, exception.detail["actual"])


if __name__ == "__main__":
    unittest.main()
