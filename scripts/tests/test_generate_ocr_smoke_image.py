from __future__ import annotations

from contextlib import redirect_stderr, redirect_stdout
import hashlib
import io
from pathlib import Path
import struct
import tempfile
import unittest
import zlib

from scripts import generate_ocr_smoke_image


class OcrSmokeImageTests(unittest.TestCase):
    def test_png_is_valid_high_contrast_and_deterministic(self) -> None:
        width, height, rgb = generate_ocr_smoke_image.render_rgb()
        first = generate_ocr_smoke_image.encode_png(width, height, rgb)
        second = generate_ocr_smoke_image.encode_png(width, height, rgb)

        self.assertEqual(first, second)
        self.assertEqual(first[:8], b"\x89PNG\r\n\x1a\n")
        ihdr_length = struct.unpack(">I", first[8:12])[0]
        self.assertEqual(ihdr_length, 13)
        self.assertEqual(first[12:16], b"IHDR")
        self.assertEqual(struct.unpack(">II", first[16:24]), (1200, 360))

        idat_offset = 8 + 12 + ihdr_length
        idat_length = struct.unpack(">I", first[idat_offset : idat_offset + 4])[0]
        self.assertEqual(first[idat_offset + 4 : idat_offset + 8], b"IDAT")
        compressed = first[idat_offset + 8 : idat_offset + 8 + idat_length]
        scanlines = zlib.decompress(compressed)
        self.assertEqual(len(scanlines), height * (1 + width * 3))
        self.assertIn(b"\x00\x00\x00", scanlines)
        self.assertIn(b"\xff\xff\xff", scanlines)

    def test_bmp_headers_and_pixels_are_valid_and_deterministic(self) -> None:
        width, height, rgb = generate_ocr_smoke_image.render_rgb()
        first = generate_ocr_smoke_image.encode_bmp(width, height, rgb)
        second = generate_ocr_smoke_image.encode_bmp(width, height, rgb)

        self.assertEqual(first, second)
        signature, file_size, _, _, pixel_offset = struct.unpack("<2sIHHI", first[:14])
        self.assertEqual(signature, b"BM")
        self.assertEqual(file_size, len(first))
        self.assertEqual(pixel_offset, 54)
        self.assertEqual(struct.unpack("<ii", first[18:26]), (1200, 360))
        self.assertIn(b"\x00\x00\x00", first[pixel_offset:])
        self.assertIn(b"\xff\xff\xff", first[pixel_offset:])

    def test_cli_creates_parent_directory_and_reports_stable_digest(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / "nested" / "ocr-smoke.png"
            stdout = io.StringIO()
            with redirect_stdout(stdout):
                exit_code = generate_ocr_smoke_image.main(
                    ["--output", str(output)]
                )

            content = output.read_bytes()

        self.assertEqual(exit_code, 0)
        self.assertIn("PASS document", stdout.getvalue())
        self.assertIn(hashlib.sha256(content).hexdigest(), stdout.getvalue())

    def test_pdf_is_deterministic_and_contains_requested_page_tree(self) -> None:
        first = generate_ocr_smoke_image.encode_pdf(4)
        second = generate_ocr_smoke_image.encode_pdf(4)

        self.assertEqual(first, second)
        self.assertTrue(first.startswith(b"%PDF-1.7"))
        self.assertIn(b"/Type /Pages /Count 4", first)
        self.assertEqual(4, first.count(b"/Type /Page /Parent"))
        self.assertEqual(4, first.count(b"PADDLE OCR PAGE"))
        self.assertTrue(first.rstrip().endswith(b"%%EOF"))

    def test_tiff_is_deterministic_and_links_requested_page_ifds(self) -> None:
        first = generate_ocr_smoke_image.encode_tiff(3)
        second = generate_ocr_smoke_image.encode_tiff(3)

        self.assertEqual(first, second)
        self.assertEqual(b"II\x2a\x00", first[:4])
        offset = struct.unpack("<I", first[4:8])[0]
        visited: list[int] = []
        strip_offsets: list[int] = []
        while offset:
            visited.append(offset)
            entry_count = struct.unpack("<H", first[offset : offset + 2])[0]
            self.assertEqual(13, entry_count)
            for entry_index in range(entry_count):
                start = offset + 2 + entry_index * 12
                tag, _, _, value = struct.unpack("<HHII", first[start : start + 12])
                if tag == 273:
                    strip_offsets.append(value)
            offset = struct.unpack(
                "<I", first[offset + 2 + entry_count * 12 : offset + 6 + entry_count * 12]
            )[0]

        self.assertEqual(3, len(visited))
        self.assertEqual(3, len(strip_offsets))
        self.assertEqual(sorted(strip_offsets), strip_offsets)
        self.assertTrue(all(first[offset : offset + 3] in (b"\xff\xff\xff", b"\x00\x00\x00") for offset in strip_offsets))

    def test_cli_rejects_unsupported_output_extension(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / "ocr-smoke.jpg"
            stderr = io.StringIO()
            with redirect_stderr(stderr):
                exit_code = generate_ocr_smoke_image.main(
                    ["--output", str(output)]
                )

        self.assertEqual(exit_code, 1)
        self.assertIn("output extension must be .png, .bmp, .pdf, .tif, or .tiff", stderr.getvalue())
        self.assertFalse(output.exists())


if __name__ == "__main__":
    unittest.main()
