from __future__ import annotations

import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from fastapi import HTTPException
from PIL import Image

from gateway.app import _page_count


class GatewayInputValidationTests(unittest.TestCase):
    def test_pdf_page_limit_is_rejected_before_raster_dimension_scanning(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "too-many-pages.pdf"
            first = Image.new("RGB", (40, 40), "white")
            second = Image.new("RGB", (40, 40), "white")
            first.save(path, format="PDF", resolution=72, save_all=True, append_images=[second])

            with patch("gateway.app.MAXIMUM_PAGES", 1):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "application/pdf")

        self.assertEqual(413, raised.exception.status_code)

    def test_tiff_page_limit_is_rejected_before_frame_dimension_scanning(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "too-many-pages.tiff"
            first = Image.new("1", (40, 40))
            second = Image.new("1", (40, 40))
            first.save(path, format="TIFF", compression="tiff_lzw", save_all=True, append_images=[second])

            with patch("gateway.app.MAXIMUM_PAGES", 1):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "image/tiff")

        self.assertEqual(413, raised.exception.status_code)

    def test_compressed_image_is_rejected_by_decoded_pixel_dimensions(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "oversized.png"
            Image.new("1", (100, 100)).save(path, format="PNG", optimize=True)

            with patch("gateway.app.MAXIMUM_PAGE_PIXELS", 9_999):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "image/png")

        self.assertEqual(413, raised.exception.status_code)

    def test_every_compressed_tiff_frame_is_dimension_checked(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "oversized.tiff"
            first = Image.new("1", (32, 32))
            second = Image.new("1", (256, 16))
            first.save(path, format="TIFF", compression="tiff_lzw", save_all=True, append_images=[second])

            with patch("gateway.app.MAXIMUM_PAGE_DIMENSION", 128):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "image/tiff")

        self.assertEqual(413, raised.exception.status_code)

    def test_compressed_multi_page_tiff_obeys_aggregate_pixel_budget(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "aggregate.tiff"
            first = Image.new("1", (100, 100))
            second = Image.new("1", (100, 100))
            first.save(path, format="TIFF", compression="tiff_lzw", save_all=True, append_images=[second])

            with patch("gateway.app.MAXIMUM_DOCUMENT_PIXELS", 19_999):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "image/tiff")

        self.assertEqual(413, raised.exception.status_code)

    def test_pdf_pages_are_checked_at_paddlex_fixed_two_x_render_scale(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "oversized.pdf"
            first = Image.new("RGB", (40, 40), "white")
            second = Image.new("RGB", (200, 20), "white")
            first.save(path, format="PDF", resolution=72, save_all=True, append_images=[second])

            with patch("gateway.app.MAXIMUM_PAGE_DIMENSION", 300):
                with self.assertRaises(HTTPException) as raised:
                    _page_count(path, "application/pdf")

        self.assertEqual(413, raised.exception.status_code)


if __name__ == "__main__":
    unittest.main()
