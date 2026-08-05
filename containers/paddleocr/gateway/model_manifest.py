"""Create and validate immutable model-file inventories for offline images."""

from __future__ import annotations

import argparse
import hashlib
import json
import re
from pathlib import Path
from typing import Any


_SHA256 = re.compile(r"^[0-9a-f]{64}$")


def create_manifest(root: Path, manifest_path: Path) -> None:
    root = root.resolve(strict=True)
    files = []
    for path in _files(root, manifest_path):
        relative = path.relative_to(root).as_posix()
        files.append(
            {
                "path": relative,
                "size": path.stat().st_size,
                "sha256": _hash(path),
            }
        )
    if not files:
        raise RuntimeError(f"Model root is empty: {root}")
    manifest_path.parent.mkdir(parents=True, exist_ok=True)
    manifest_path.write_text(
        json.dumps({"version": 1, "files": files}, separators=(",", ":"), sort_keys=True),
        encoding="utf-8",
    )


def validate_manifest(root: Path, manifest_path: Path) -> None:
    root = root.resolve(strict=True)
    manifest_path = manifest_path.resolve(strict=True)
    document: Any = json.loads(manifest_path.read_text(encoding="utf-8"))
    if not isinstance(document, dict) or set(document) != {"version", "files"}:
        raise RuntimeError("The model manifest has an invalid root shape")
    if document["version"] != 1 or not isinstance(document["files"], list) or not document["files"]:
        raise RuntimeError("The model manifest version or file inventory is invalid")

    expected: dict[str, tuple[int, str]] = {}
    for item in document["files"]:
        if not isinstance(item, dict) or set(item) != {"path", "size", "sha256"}:
            raise RuntimeError("The model manifest contains an invalid file entry")
        relative = item["path"]
        size = item["size"]
        digest = item["sha256"]
        if (
            not isinstance(relative, str)
            or not relative
            or relative.startswith("/")
            or any(part in ("", ".", "..") for part in relative.split("/"))
            or not isinstance(size, int)
            or size < 0
            or not isinstance(digest, str)
            or _SHA256.fullmatch(digest) is None
            or relative in expected
        ):
            raise RuntimeError("The model manifest contains an unsafe file entry")
        expected[relative] = (size, digest)

    actual_paths = _files(root, manifest_path)
    actual = {path.relative_to(root).as_posix(): path for path in actual_paths}
    if set(actual) != set(expected):
        missing = sorted(set(expected) - set(actual))
        unexpected = sorted(set(actual) - set(expected))
        raise RuntimeError(
            f"The offline model inventory differs (missing={missing}, unexpected={unexpected})"
        )
    for relative, path in actual.items():
        size, digest = expected[relative]
        if path.stat().st_size != size or _hash(path) != digest:
            raise RuntimeError(f"Offline model file verification failed: {relative}")


def _files(root: Path, manifest_path: Path) -> list[Path]:
    resolved_manifest = manifest_path.resolve(strict=False)
    files: list[Path] = []
    for path in sorted(root.rglob("*")):
        if path.is_symlink():
            raise RuntimeError(f"Model inventories cannot contain symbolic links: {path}")
        if path.is_file() and path.resolve() != resolved_manifest:
            files.append(path)
    return files


def _hash(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        while chunk := stream.read(1024 * 1024):
            digest.update(chunk)
    return digest.hexdigest()


def _main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=("create", "validate"))
    parser.add_argument("root", type=Path)
    parser.add_argument("manifest", type=Path)
    arguments = parser.parse_args()
    if arguments.action == "create":
        create_manifest(arguments.root, arguments.manifest)
    else:
        validate_manifest(arguments.root, arguments.manifest)


if __name__ == "__main__":
    _main()
