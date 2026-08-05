#!/usr/bin/env python3
"""Generate deterministic, dependency-free OCR smoke documents."""

from __future__ import annotations

import argparse
import binascii
import hashlib
from pathlib import Path
import struct
import sys
from typing import Sequence
import zlib


WIDTH = 1200
HEIGHT = 360
GLYPH_SCALE = 12
LETTER_GAP = 12
LINE_GAP = 32
DEFAULT_LINES = ("MONICA OCR", "PADDLE OCR GPU", "CONFIDENCE 98")

# Five-by-seven uppercase bitmap glyphs. Keeping the glyphs in source makes the
# generated pixels independent from installed fonts, operating system, and locale.
GLYPHS = {
    " ": ("00000",) * 7,
    "0": ("01110", "10001", "10011", "10101", "11001", "10001", "01110"),
    "1": ("00100", "01100", "00100", "00100", "00100", "00100", "01110"),
    "2": ("01110", "10001", "00001", "00010", "00100", "01000", "11111"),
    "3": ("11110", "00001", "00001", "01110", "00001", "00001", "11110"),
    "4": ("00010", "00110", "01010", "10010", "11111", "00010", "00010"),
    "5": ("11111", "10000", "10000", "11110", "00001", "00001", "11110"),
    "6": ("01110", "10000", "10000", "11110", "10001", "10001", "01110"),
    "7": ("11111", "00001", "00010", "00100", "01000", "01000", "01000"),
    "8": ("01110", "10001", "10001", "01110", "10001", "10001", "01110"),
    "9": ("01110", "10001", "10001", "01111", "00001", "00001", "01110"),
    "A": ("01110", "10001", "10001", "11111", "10001", "10001", "10001"),
    "B": ("11110", "10001", "10001", "11110", "10001", "10001", "11110"),
    "C": ("01111", "10000", "10000", "10000", "10000", "10000", "01111"),
    "D": ("11110", "10001", "10001", "10001", "10001", "10001", "11110"),
    "E": ("11111", "10000", "10000", "11110", "10000", "10000", "11111"),
    "F": ("11111", "10000", "10000", "11110", "10000", "10000", "10000"),
    "G": ("01111", "10000", "10000", "10111", "10001", "10001", "01111"),
    "H": ("10001", "10001", "10001", "11111", "10001", "10001", "10001"),
    "I": ("11111", "00100", "00100", "00100", "00100", "00100", "11111"),
    "J": ("00111", "00010", "00010", "00010", "00010", "10010", "01100"),
    "K": ("10001", "10010", "10100", "11000", "10100", "10010", "10001"),
    "L": ("10000", "10000", "10000", "10000", "10000", "10000", "11111"),
    "M": ("10001", "11011", "10101", "10101", "10001", "10001", "10001"),
    "N": ("10001", "11001", "10101", "10011", "10001", "10001", "10001"),
    "O": ("01110", "10001", "10001", "10001", "10001", "10001", "01110"),
    "P": ("11110", "10001", "10001", "11110", "10000", "10000", "10000"),
    "Q": ("01110", "10001", "10001", "10001", "10101", "10010", "01101"),
    "R": ("11110", "10001", "10001", "11110", "10100", "10010", "10001"),
    "S": ("01111", "10000", "10000", "01110", "00001", "00001", "11110"),
    "T": ("11111", "00100", "00100", "00100", "00100", "00100", "00100"),
    "U": ("10001", "10001", "10001", "10001", "10001", "10001", "01110"),
    "V": ("10001", "10001", "10001", "10001", "10001", "01010", "00100"),
    "W": ("10001", "10001", "10001", "10101", "10101", "11011", "10001"),
    "X": ("10001", "10001", "01010", "00100", "01010", "10001", "10001"),
    "Y": ("10001", "10001", "01010", "00100", "00100", "00100", "00100"),
    "Z": ("11111", "00001", "00010", "00100", "01000", "10000", "11111"),
}


class ImageGenerationFailure(RuntimeError):
    """Raised when the requested smoke image cannot be generated."""


def render_rgb(lines: Sequence[str] = DEFAULT_LINES) -> tuple[int, int, bytes]:
    if not lines:
        raise ImageGenerationFailure("at least one text line is required")
    normalized = tuple(line.upper() for line in lines)
    unsupported = sorted({char for line in normalized for char in line if char not in GLYPHS})
    if unsupported:
        raise ImageGenerationFailure(
            "unsupported smoke-image characters: " + " ".join(unsupported)
        )

    glyph_width = 5 * GLYPH_SCALE
    glyph_height = 7 * GLYPH_SCALE
    text_widths = [
        len(line) * glyph_width + max(0, len(line) - 1) * LETTER_GAP
        for line in normalized
    ]
    if max(text_widths) > WIDTH:
        raise ImageGenerationFailure("smoke-image text does not fit the canvas")
    content_height = len(normalized) * glyph_height + (len(normalized) - 1) * LINE_GAP
    if content_height > HEIGHT:
        raise ImageGenerationFailure("smoke-image lines do not fit the canvas")

    pixels = bytearray(b"\xff" * (WIDTH * HEIGHT * 3))
    black_run = b"\x00" * (GLYPH_SCALE * 3)
    start_y = (HEIGHT - content_height) // 2
    for line_index, line in enumerate(normalized):
        start_x = (WIDTH - text_widths[line_index]) // 2
        origin_y = start_y + line_index * (glyph_height + LINE_GAP)
        for character_index, character in enumerate(line):
            origin_x = start_x + character_index * (glyph_width + LETTER_GAP)
            for glyph_y, row in enumerate(GLYPHS[character]):
                for glyph_x, bit in enumerate(row):
                    if bit != "1":
                        continue
                    block_x = origin_x + glyph_x * GLYPH_SCALE
                    block_y = origin_y + glyph_y * GLYPH_SCALE
                    for offset_y in range(GLYPH_SCALE):
                        pixel_offset = (
                            (block_y + offset_y) * WIDTH + block_x
                        ) * 3
                        pixels[pixel_offset : pixel_offset + len(black_run)] = black_run
    return WIDTH, HEIGHT, bytes(pixels)


def _png_chunk(chunk_type: bytes, data: bytes) -> bytes:
    checksum = binascii.crc32(chunk_type + data) & 0xFFFFFFFF
    return (
        struct.pack(">I", len(data))
        + chunk_type
        + data
        + struct.pack(">I", checksum)
    )


def encode_png(width: int, height: int, rgb: bytes) -> bytes:
    expected_length = width * height * 3
    if len(rgb) != expected_length:
        raise ImageGenerationFailure(
            f"RGB buffer has {len(rgb)} bytes; expected {expected_length}"
        )
    scanlines = bytearray()
    row_length = width * 3
    for row in range(height):
        scanlines.append(0)
        start = row * row_length
        scanlines.extend(rgb[start : start + row_length])
    header = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    return (
        b"\x89PNG\r\n\x1a\n"
        + _png_chunk(b"IHDR", header)
        + _png_chunk(b"IDAT", zlib.compress(bytes(scanlines), level=9))
        + _png_chunk(b"IEND", b"")
    )


def encode_bmp(width: int, height: int, rgb: bytes) -> bytes:
    expected_length = width * height * 3
    if len(rgb) != expected_length:
        raise ImageGenerationFailure(
            f"RGB buffer has {len(rgb)} bytes; expected {expected_length}"
        )
    row_bytes = width * 3
    padding = b"\x00" * ((4 - row_bytes % 4) % 4)
    bitmap = bytearray()
    for row in range(height - 1, -1, -1):
        start = row * row_bytes
        source = rgb[start : start + row_bytes]
        for pixel in range(0, len(source), 3):
            red, green, blue = source[pixel : pixel + 3]
            bitmap.extend((blue, green, red))
        bitmap.extend(padding)

    pixel_offset = 14 + 40
    file_size = pixel_offset + len(bitmap)
    file_header = struct.pack("<2sIHHI", b"BM", file_size, 0, 0, pixel_offset)
    dib_header = struct.pack(
        "<IiiHHIIiiII",
        40,
        width,
        height,
        1,
        24,
        0,
        len(bitmap),
        2835,
        2835,
        0,
        0,
    )
    return file_header + dib_header + bytes(bitmap)


def encode_tiff(page_count: int) -> bytes:
    """Encode a deterministic, uncompressed, multipage baseline TIFF.

    Each page owns one full-width RGB strip.  The implementation intentionally
    uses only baseline TIFF fields so the smoke document exercises Paddle's real
    TIFF decoder without adding a host-side imaging dependency.
    """

    if not 1 <= page_count <= 10:
        raise ImageGenerationFailure("TIFF page count must be from 1 through 10")

    entry_count = 13
    ifd_size = 2 + entry_count * 12 + 4
    auxiliary_size = 6 + 2 + 8 + 8
    ifd_stride = ifd_size + auxiliary_size
    first_ifd_offset = 8
    pixel_offset = first_ifd_offset + page_count * ifd_stride

    pages: list[bytes] = []
    for index in range(page_count):
        _, _, rgb = render_rgb(("MONICA OCR", f"PADDLE PAGE {index + 1}", "CONFIDENCE 98"))
        pages.append(rgb)

    def entry(tag: int, field_type: int, count: int, value: int | bytes) -> bytes:
        if isinstance(value, bytes):
            if len(value) != 4:
                raise ImageGenerationFailure("inline TIFF values must be four bytes")
            encoded_value = value
        else:
            encoded_value = struct.pack("<I", value)
        return struct.pack("<HHI", tag, field_type, count) + encoded_value

    document = bytearray(b"II\x2a\x00" + struct.pack("<I", first_ifd_offset))
    page_byte_count = WIDTH * HEIGHT * 3
    for index in range(page_count):
        ifd_offset = first_ifd_offset + index * ifd_stride
        bits_offset = ifd_offset + ifd_size
        x_resolution_offset = bits_offset + 8
        y_resolution_offset = x_resolution_offset + 8
        strip_offset = pixel_offset + index * page_byte_count
        next_ifd = (
            first_ifd_offset + (index + 1) * ifd_stride
            if index + 1 < page_count
            else 0
        )
        short = lambda value: struct.pack("<H", value) + b"\x00\x00"
        entries = (
            entry(256, 4, 1, WIDTH),
            entry(257, 4, 1, HEIGHT),
            entry(258, 3, 3, bits_offset),
            entry(259, 3, 1, short(1)),
            entry(262, 3, 1, short(2)),
            entry(273, 4, 1, strip_offset),
            entry(277, 3, 1, short(3)),
            entry(278, 4, 1, HEIGHT),
            entry(279, 4, 1, page_byte_count),
            entry(282, 5, 1, x_resolution_offset),
            entry(283, 5, 1, y_resolution_offset),
            entry(284, 3, 1, short(1)),
            entry(296, 3, 1, short(2)),
        )
        document.extend(struct.pack("<H", entry_count))
        document.extend(b"".join(entries))
        document.extend(struct.pack("<I", next_ifd))
        document.extend(struct.pack("<HHH", 8, 8, 8))
        document.extend(b"\x00\x00")
        document.extend(struct.pack("<II", 300, 1))
        document.extend(struct.pack("<II", 300, 1))

    for rgb in pages:
        document.extend(rgb)
    return bytes(document)


def encode_pdf(page_count: int) -> bytes:
    if not 1 <= page_count <= 10:
        raise ImageGenerationFailure("PDF page count must be from 1 through 10")

    font_object = 3 + page_count * 2
    kids = " ".join(f"{3 + index * 2} 0 R" for index in range(page_count))
    objects: list[bytes] = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        f"<< /Type /Pages /Count {page_count} /Kids [{kids}] >>".encode(),
    ]
    for index in range(page_count):
        page_object = 3 + index * 2
        stream_object = page_object + 1
        content = (
            "BT /F1 38 Tf 72 660 Td (MONICA OCR) Tj "
            f"0 -72 Td (PADDLE OCR PAGE {index + 1}) Tj "
            "0 -72 Td (CONFIDENCE 98) Tj ET"
        ).encode()
        objects.extend(
            [
                (
                    f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] "
                    f"/Resources << /Font << /F1 {font_object} 0 R >> >> "
                    f"/Contents {stream_object} 0 R >>"
                ).encode(),
                f"<< /Length {len(content)} >>\nstream\n".encode()
                + content
                + b"\nendstream",
            ]
        )
    objects.append(b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>")

    document = bytearray(b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n")
    offsets = [0]
    for number, value in enumerate(objects, start=1):
        offsets.append(len(document))
        document.extend(f"{number} 0 obj\n".encode())
        document.extend(value)
        document.extend(b"\nendobj\n")
    xref_offset = len(document)
    document.extend(f"xref\n0 {len(objects) + 1}\n".encode())
    document.extend(b"0000000000 65535 f \n")
    for offset in offsets[1:]:
        document.extend(f"{offset:010d} 00000 n \n".encode())
    document.extend(
        (
            f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R >>\n"
            f"startxref\n{xref_offset}\n%%EOF\n"
        ).encode()
    )
    return bytes(document)


def generate_image(output: Path, page_count: int = 1) -> bytes:
    width, height, rgb = render_rgb()
    suffix = output.suffix.casefold()
    if suffix == ".png":
        if page_count != 1:
            raise ImageGenerationFailure("PNG output supports exactly one page")
        content = encode_png(width, height, rgb)
    elif suffix == ".bmp":
        if page_count != 1:
            raise ImageGenerationFailure("BMP output supports exactly one page")
        content = encode_bmp(width, height, rgb)
    elif suffix == ".pdf":
        content = encode_pdf(page_count)
    elif suffix in (".tif", ".tiff"):
        content = encode_tiff(page_count)
    else:
        raise ImageGenerationFailure(
            "output extension must be .png, .bmp, .pdf, .tif, or .tiff"
        )

    try:
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_bytes(content)
    except OSError as exc:
        raise ImageGenerationFailure(f"cannot write {output}: {exc}") from exc
    return content


def _build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Generate the deterministic high-contrast PaddleOCR smoke image."
    )
    parser.add_argument(
        "--output",
        required=True,
        type=Path,
        help="Destination .png, .bmp, .pdf, .tif, or .tiff path",
    )
    parser.add_argument(
        "--pages",
        type=int,
        default=1,
        help="Number of pages for PDF/TIFF output, from 1 through 10 (default: %(default)s)",
    )
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    args = _build_parser().parse_args(argv)
    try:
        content = generate_image(args.output, args.pages)
    except ImageGenerationFailure as exc:
        print(f"FAIL {exc}", file=sys.stderr)
        return 1
    digest = hashlib.sha256(content).hexdigest()
    print(
        f"PASS document path={args.output.resolve()} pages={args.pages} "
        f"canvas={WIDTH}x{HEIGHT} sha256={digest}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
