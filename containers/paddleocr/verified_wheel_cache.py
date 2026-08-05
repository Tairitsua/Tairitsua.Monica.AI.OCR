#!/usr/bin/env python3
"""Prepare the audited flash-attention wheel through a resumable cache."""

from __future__ import annotations

import argparse
import hashlib
import os
import re
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import BinaryIO, Callable
from urllib.parse import urlparse


FLASH_ATTENTION_URL = (
    "https://github.com/mjun0812/flash-attention-prebuild-wheels/releases/"
    "download/v0.3.14/"
    "flash_attn-2.8.2%2Bcu128torch2.8-cp310-cp310-linux_x86_64.whl"
)
FLASH_ATTENTION_FILENAME = (
    "flash_attn-2.8.2+cu128torch2.8-cp310-cp310-linux_x86_64.whl"
)
FLASH_ATTENTION_SHA256 = (
    "bd3b5d154025c1be7176a77178d51b8d51397562a0ff5e3045f15366bc8f888c"
)
FLASH_ATTENTION_SIZE = 253_529_692
ALLOWED_DOWNLOAD_HOSTS = frozenset(
    {
        "github.com",
        "release-assets.githubusercontent.com",
    }
)
CHUNK_SIZE = 1024 * 1024
PROGRESS_INTERVAL = 16 * 1024 * 1024
DEFAULT_ATTEMPTS = 6
DEFAULT_TIMEOUT_SECONDS = 120

OpenRequest = Callable[[urllib.request.Request, int], BinaryIO]


class WheelCacheError(RuntimeError):
    """Raised when the audited wheel cannot be prepared safely."""


def _validate_download_url(url: str) -> None:
    parsed = urlparse(url)
    if parsed.scheme != "https" or parsed.hostname not in ALLOWED_DOWNLOAD_HOSTS:
        raise WheelCacheError(
            "Wheel download must remain on the audited HTTPS GitHub origins."
        )


class _SafeRedirectHandler(urllib.request.HTTPRedirectHandler):
    def redirect_request(  # type: ignore[override]
        self,
        req: urllib.request.Request,
        fp: BinaryIO,
        code: int,
        msg: str,
        headers: object,
        newurl: str,
    ) -> urllib.request.Request | None:
        _validate_download_url(newurl)
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def _default_open(request: urllib.request.Request, timeout: int) -> BinaryIO:
    opener = urllib.request.build_opener(_SafeRedirectHandler())
    return opener.open(request, timeout=timeout)


def _sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(CHUNK_SIZE), b""):
            digest.update(chunk)
    return digest.hexdigest()


def _is_verified(path: Path, expected_size: int, expected_sha256: str) -> bool:
    return (
        path.is_file()
        and path.stat().st_size == expected_size
        and _sha256(path) == expected_sha256
    )


def _response_status(response: BinaryIO) -> int:
    status = getattr(response, "status", None)
    if status is None:
        status = response.getcode()  # type: ignore[attr-defined]
    return int(status)


def _response_header(response: BinaryIO, name: str) -> str | None:
    headers = getattr(response, "headers", None)
    if headers is None:
        return None
    return headers.get(name)


def _validate_content_range(value: str | None, offset: int, expected_size: int) -> None:
    match = re.fullmatch(r"bytes (\d+)-(\d+)/(\d+)", value or "")
    if match is None:
        raise WheelCacheError("Resumed response has an invalid Content-Range header.")
    start, end, total = (int(part) for part in match.groups())
    if start != offset or end < start or end >= total or total != expected_size:
        raise WheelCacheError("Resumed response does not match the audited byte range.")


def _validate_full_length(value: str | None, expected_size: int) -> None:
    if value is None:
        return
    try:
        actual = int(value)
    except ValueError as exc:
        raise WheelCacheError("Full response has an invalid Content-Length header.") from exc
    if actual != expected_size:
        raise WheelCacheError("Full response length does not match the audited wheel size.")


def fetch_verified_wheel(
    cache_directory: Path,
    *,
    url: str = FLASH_ATTENTION_URL,
    filename: str = FLASH_ATTENTION_FILENAME,
    expected_size: int = FLASH_ATTENTION_SIZE,
    expected_sha256: str = FLASH_ATTENTION_SHA256,
    attempts: int = DEFAULT_ATTEMPTS,
    timeout_seconds: int = DEFAULT_TIMEOUT_SECONDS,
    open_request: OpenRequest = _default_open,
) -> Path:
    """Resume, verify, and atomically promote one audited wheel."""

    _validate_download_url(url)
    if expected_size <= 0 or attempts <= 0:
        raise ValueError("Expected size and attempt count must be positive.")

    cache_directory.mkdir(parents=True, exist_ok=True)
    wheel_path = cache_directory / filename
    partial_path = wheel_path.with_name(f"{wheel_path.name}.part")

    if _is_verified(wheel_path, expected_size, expected_sha256):
        return wheel_path
    if wheel_path.exists():
        wheel_path.unlink()
    if partial_path.exists() and partial_path.stat().st_size > expected_size:
        partial_path.unlink()

    last_error_message = "unknown error"
    for attempt in range(1, attempts + 1):
        offset = partial_path.stat().st_size if partial_path.exists() else 0
        print(
            "Audited wheel transfer "
            f"attempt {attempt}/{attempts}: {offset}/{expected_size} bytes retained.",
            flush=True,
        )
        request = urllib.request.Request(
            url,
            headers={"Range": f"bytes={offset}-"} if offset else {},
        )
        try:
            with open_request(request, timeout_seconds) as response:
                final_url = response.geturl()  # type: ignore[attr-defined]
                _validate_download_url(final_url)
                status = _response_status(response)
                if offset and status == 206:
                    _validate_content_range(
                        _response_header(response, "Content-Range"),
                        offset,
                        expected_size,
                    )
                    mode = "ab"
                elif status == 200:
                    _validate_full_length(
                        _response_header(response, "Content-Length"),
                        expected_size,
                    )
                    mode = "wb"
                elif not offset and status == 206:
                    _validate_content_range(
                        _response_header(response, "Content-Range"),
                        0,
                        expected_size,
                    )
                    mode = "wb"
                else:
                    raise WheelCacheError(
                        f"Wheel server returned unsupported HTTP status {status}."
                    )

                with partial_path.open(mode) as output:
                    next_progress = (
                        (output.tell() // PROGRESS_INTERVAL) + 1
                    ) * PROGRESS_INTERVAL
                    while True:
                        chunk = response.read(CHUNK_SIZE)
                        if not chunk:
                            break
                        output.write(chunk)
                        if output.tell() > expected_size:
                            raise WheelCacheError(
                                "Wheel response exceeded the audited size bound."
                            )
                        if output.tell() >= next_progress:
                            print(
                                "Audited wheel transfer: "
                                f"{output.tell()}/{expected_size} bytes.",
                                flush=True,
                            )
                            next_progress = (
                                (output.tell() // PROGRESS_INTERVAL) + 1
                            ) * PROGRESS_INTERVAL
                    output.flush()
                    os.fsync(output.fileno())

            current_size = partial_path.stat().st_size
            if current_size < expected_size:
                raise WheelCacheError(
                    f"Wheel response ended early at {current_size} of {expected_size} bytes."
                )
            if not _is_verified(partial_path, expected_size, expected_sha256):
                partial_path.unlink(missing_ok=True)
                raise WheelCacheError("Wheel SHA-256 does not match the audited digest.")
            partial_path.replace(wheel_path)
            return wheel_path
        except (OSError, urllib.error.URLError, WheelCacheError) as exc:
            last_error_message = (
                str(exc) if isinstance(exc, WheelCacheError) else type(exc).__name__
            )
            if attempt < attempts:
                retained = partial_path.stat().st_size if partial_path.exists() else 0
                print(
                    "Audited wheel transfer will retry after "
                    f"{last_error_message}; {retained}/{expected_size} bytes retained.",
                    flush=True,
                )
                time.sleep(min(2 ** (attempt - 1), 8))

    raise WheelCacheError(
        "Unable to prepare the audited wheel after "
        f"{attempts} attempts ({last_error_message})."
    )


def write_install_lock(source_lock: Path, destination_lock: Path, wheel_path: Path) -> None:
    """Replace exactly one audited network URL with the verified local wheel URI."""

    source = source_lock.read_text(encoding="utf-8")
    requirement = (
        f"flash-attn @ {FLASH_ATTENTION_URL} \\\n"
        f"    --hash=sha256:{FLASH_ATTENTION_SHA256}"
    )
    if source.count(requirement) != 1 or source.count(FLASH_ATTENTION_URL) != 1:
        raise WheelCacheError(
            "The vLLM lock does not contain exactly one audited flash-attn requirement."
        )
    replacement = (
        f"flash-attn @ {wheel_path.resolve().as_uri()} \\\n"
        f"    --hash=sha256:{FLASH_ATTENTION_SHA256}"
    )
    rendered = source.replace(requirement, replacement)
    temporary = destination_lock.with_name(f"{destination_lock.name}.tmp")
    temporary.write_text(rendered, encoding="utf-8", newline="")
    temporary.replace(destination_lock)


def prepare(source_lock: Path, destination_lock: Path, cache_directory: Path) -> Path:
    wheel_path = fetch_verified_wheel(cache_directory)
    write_install_lock(source_lock, destination_lock, wheel_path)
    return wheel_path


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    subparsers = parser.add_subparsers(dest="command", required=True)
    prepare_parser = subparsers.add_parser(
        "prepare",
        help="prepare the verified wheel and a cache-local installation lock",
    )
    prepare_parser.add_argument("--lock", required=True, type=Path)
    prepare_parser.add_argument("--install-lock", required=True, type=Path)
    prepare_parser.add_argument("--cache-directory", required=True, type=Path)
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        wheel_path = prepare(args.lock, args.install_lock, args.cache_directory)
    except (OSError, ValueError, WheelCacheError) as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 1
    print(f"Prepared verified wheel: {wheel_path.name}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
