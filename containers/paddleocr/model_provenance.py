"""Verify and stage the exact PaddleX model archives declared by this release."""

from __future__ import annotations

import argparse
import hashlib
import http.client
import json
import os
import shutil
import ssl
import tarfile
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path, PurePosixPath
from typing import Any


_SHA256_LENGTH = 64
_GIT_SHA_LENGTH = 40
_MODEL_ORIGIN = "paddle-model-ecology.bj.bcebos.com"
_MODEL_PATH_PREFIX = "/paddlex/official_inference_model/paddle3.0.0/"
_MAX_ARCHIVE_EXPANSION_BYTES = 1024 * 1024 * 1024


class ProvenanceError(RuntimeError):
    """Raised when the immutable model provenance contract is violated."""


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        while chunk := stream.read(1024 * 1024):
            digest.update(chunk)
    return digest.hexdigest()


def load_lock(path: Path) -> dict[str, Any]:
    document: Any = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(document, dict):
        raise ProvenanceError("Model provenance lock must contain a JSON object")
    validate_lock(document)
    return document


def validate_lock(document: dict[str, Any]) -> None:
    if set(document) != {"schemaVersion", "source", "modelSets", "artifacts"}:
        raise ProvenanceError("Model provenance lock has an unexpected root shape")
    if document["schemaVersion"] != 1:
        raise ProvenanceError("Unsupported model provenance lock version")

    source = document["source"]
    if not isinstance(source, dict) or set(source) != {
        "project",
        "version",
        "gitTag",
        "gitCommit",
        "sourceUrl",
        "artifactHost",
    }:
        raise ProvenanceError("Model provenance source metadata is incomplete")
    if source["project"] != "PaddlePaddle/PaddleX" or source["version"] != "3.7.0":
        raise ProvenanceError("Model provenance must resolve PaddleX 3.7.0")
    if source["gitTag"] != "v3.7.0" or not _is_hex(source["gitCommit"], _GIT_SHA_LENGTH):
        raise ProvenanceError("PaddleX provenance must include its exact v3.7.0 commit")
    expected_source_url = f"https://github.com/PaddlePaddle/PaddleX/tree/{source['gitCommit']}"
    if source["sourceUrl"] != expected_source_url or source["artifactHost"] != "BOS":
        raise ProvenanceError("PaddleX source URL or artifact host is not canonical")

    artifacts = document["artifacts"]
    model_sets = document["modelSets"]
    if not isinstance(artifacts, dict) or not artifacts:
        raise ProvenanceError("Model provenance must declare artifacts")
    if not isinstance(model_sets, dict) or set(model_sets) != {
        "pp-ocrv6",
        "pp-structure-v3",
        "paddleocr-vl-1.6",
    }:
        raise ProvenanceError("Model provenance must declare the three processor model sets")

    referenced: set[str] = set()
    for set_name, names in model_sets.items():
        if not isinstance(names, list) or not names or len(names) != len(set(names)):
            raise ProvenanceError(f"Model set {set_name!r} must be a non-empty unique list")
        for name in names:
            if not isinstance(name, str) or name not in artifacts:
                raise ProvenanceError(f"Model set {set_name!r} references an unknown artifact")
            referenced.add(name)
    if referenced != set(artifacts):
        raise ProvenanceError("Every locked model artifact must be used by a processor set")

    for name, artifact in artifacts.items():
        _validate_artifact(name, artifact)


def _validate_artifact(name: str, artifact: Any) -> None:
    required = {
        "cacheName",
        "archiveUrl",
        "archiveSize",
        "sha256",
        "modelCardRevision",
        "modelCardUrl",
        "license",
    }
    if not isinstance(artifact, dict) or set(artifact) != required:
        raise ProvenanceError(f"Model artifact {name!r} has an unexpected shape")
    if artifact["cacheName"] != name:
        raise ProvenanceError(f"Model artifact {name!r} must use the matching PaddleX cache name")
    expected_url = (
        "https://paddle-model-ecology.bj.bcebos.com"
        f"{_MODEL_PATH_PREFIX}{name}_infer.tar"
    )
    if artifact["archiveUrl"] != expected_url:
        raise ProvenanceError(f"Model artifact {name!r} has a non-canonical BOS URL")
    if not isinstance(artifact["archiveSize"], int) or artifact["archiveSize"] <= 0:
        raise ProvenanceError(f"Model artifact {name!r} has an invalid archive size")
    if not _is_hex(artifact["sha256"], _SHA256_LENGTH):
        raise ProvenanceError(f"Model artifact {name!r} has an invalid SHA-256")
    revision = artifact["modelCardRevision"]
    expected_card = f"https://huggingface.co/PaddlePaddle/{name}/tree/{revision}"
    if not _is_hex(revision, _GIT_SHA_LENGTH) or artifact["modelCardUrl"] != expected_card:
        raise ProvenanceError(f"Model artifact {name!r} has an invalid model-card revision")
    if artifact["license"] != "Apache-2.0":
        raise ProvenanceError(f"Model artifact {name!r} must retain its Apache-2.0 declaration")


def stage_model_set(
    lock_path: Path,
    model_set: str,
    destination: Path,
    archive_cache: Path,
    receipt_path: Path,
) -> None:
    document = load_lock(lock_path)
    names = document["modelSets"].get(model_set)
    if names is None:
        raise ProvenanceError(f"Unknown model set: {model_set}")
    destination.mkdir(parents=True, exist_ok=True)
    archive_cache.mkdir(parents=True, exist_ok=True)

    receipt_artifacts: list[dict[str, Any]] = []
    for name in names:
        artifact = document["artifacts"][name]
        archive = archive_cache / f"{name}_infer.tar"
        _obtain_verified_archive(artifact, archive)
        _extract_model_archive(archive, destination, artifact["cacheName"])
        receipt_artifacts.append({"name": name, **artifact})

    receipt_path.parent.mkdir(parents=True, exist_ok=True)
    receipt = {
        "schemaVersion": 1,
        "lockSha256": sha256_file(lock_path),
        "source": document["source"],
        "modelSet": model_set,
        "artifacts": receipt_artifacts,
    }
    receipt_path.write_text(
        json.dumps(receipt, ensure_ascii=False, indent=2, sort_keys=True) + "\n",
        encoding="utf-8",
    )


def _obtain_verified_archive(artifact: dict[str, Any], destination: Path) -> None:
    expected_size = artifact["archiveSize"]
    expected_digest = artifact["sha256"]
    if destination.is_file():
        if destination.stat().st_size == expected_size and sha256_file(destination) == expected_digest:
            return
        destination.unlink()

    last_error: Exception | None = None
    for attempt in range(1, 4):
        temporary = destination.with_name(f".{destination.name}.{os.getpid()}.tmp")
        try:
            _download(artifact["archiveUrl"], temporary, expected_size)
            digest = sha256_file(temporary)
            if digest != expected_digest:
                raise ProvenanceError(
                    f"Model archive digest mismatch for {artifact['cacheName']}: "
                    f"expected {expected_digest}, found {digest}"
                )
            temporary.replace(destination)
            return
        except (OSError, http.client.IncompleteRead, urllib.error.URLError) as exc:
            last_error = exc
            temporary.unlink(missing_ok=True)
            if attempt < 3:
                time.sleep(attempt * 2)
        except Exception:
            temporary.unlink(missing_ok=True)
            raise
    raise ProvenanceError(f"Unable to download {artifact['cacheName']}: {last_error}")


def _download(url: str, destination: Path, expected_size: int) -> None:
    request = urllib.request.Request(url, headers={"User-Agent": "monica-ocr-model-lock/1"})
    context = ssl.create_default_context()
    with urllib.request.urlopen(request, timeout=120, context=context) as response:
        final_url = urllib.parse.urlsplit(response.geturl())
        if (
            final_url.scheme != "https"
            or final_url.hostname != _MODEL_ORIGIN
            or not final_url.path.startswith(_MODEL_PATH_PREFIX)
        ):
            raise ProvenanceError("Model archive redirected outside the pinned official origin")
        declared = response.headers.get("Content-Length")
        if declared is not None and int(declared) != expected_size:
            raise ProvenanceError("Model archive Content-Length differs from the provenance lock")
        written = 0
        with destination.open("xb") as output:
            while chunk := response.read(1024 * 1024):
                written += len(chunk)
                if written > expected_size:
                    raise ProvenanceError("Model archive exceeds the locked size")
                output.write(chunk)
    if written != expected_size:
        raise ProvenanceError(
            f"Model archive is truncated: expected {expected_size} bytes, received {written}"
        )


def _extract_model_archive(archive: Path, destination: Path, cache_name: str) -> None:
    final_path = destination / cache_name
    if final_path.exists():
        raise ProvenanceError(f"Refusing to overwrite staged model directory: {final_path}")

    with tempfile.TemporaryDirectory(dir=destination, prefix=f".{cache_name}.") as temporary:
        extraction_root = Path(temporary)
        _safe_extract_tar(archive, extraction_root)
        entries = list(extraction_root.iterdir())
        if len(entries) == 1:
            source = entries[0]
        else:
            source = extraction_root / cache_name
        if not source.is_dir():
            raise ProvenanceError(
                f"Model archive {archive.name} does not contain one model directory"
            )
        shutil.move(str(source), final_path)


def _safe_extract_tar(archive: Path, destination: Path) -> None:
    maximum = archive.stat().st_size * 20 + _MAX_ARCHIVE_EXPANSION_BYTES
    expanded = 0
    with tarfile.open(archive, "r:*") as tar:
        for member in tar:
            relative = PurePosixPath(member.name)
            if relative.is_absolute() or not relative.parts or any(
                part in ("", ".", "..") for part in relative.parts
            ):
                raise ProvenanceError(f"Unsafe path in model archive: {member.name!r}")
            if member.issym() or member.islnk() or member.isdev() or member.isfifo():
                raise ProvenanceError(f"Unsupported entry in model archive: {member.name!r}")
            target = destination.joinpath(*relative.parts)
            if member.isdir():
                target.mkdir(parents=True, exist_ok=True)
                continue
            if not member.isfile():
                raise ProvenanceError(f"Unsupported tar entry in model archive: {member.name!r}")
            expanded += member.size
            if expanded > maximum:
                raise ProvenanceError("Model archive exceeds the safe extraction budget")
            target.parent.mkdir(parents=True, exist_ok=True)
            source = tar.extractfile(member)
            if source is None:
                raise ProvenanceError(f"Unable to read model archive entry: {member.name!r}")
            with source, target.open("xb") as output:
                shutil.copyfileobj(source, output, 1024 * 1024)
            target.chmod(member.mode & 0o777)


def _is_hex(value: Any, length: int) -> bool:
    return (
        isinstance(value, str)
        and len(value) == length
        and all(character in "0123456789abcdef" for character in value)
    )


def _main() -> int:
    parser = argparse.ArgumentParser()
    subparsers = parser.add_subparsers(dest="command", required=True)
    verify = subparsers.add_parser("verify-lock")
    verify.add_argument("--lock", required=True, type=Path)
    stage = subparsers.add_parser("stage")
    stage.add_argument("--lock", required=True, type=Path)
    stage.add_argument("--model-set", required=True)
    stage.add_argument("--destination", required=True, type=Path)
    stage.add_argument("--archive-cache", required=True, type=Path)
    stage.add_argument("--receipt", required=True, type=Path)
    arguments = parser.parse_args()
    try:
        if arguments.command == "verify-lock":
            load_lock(arguments.lock)
        else:
            stage_model_set(
                arguments.lock,
                arguments.model_set,
                arguments.destination,
                arguments.archive_cache,
                arguments.receipt,
            )
    except (OSError, ValueError, json.JSONDecodeError, ProvenanceError) as exc:
        parser.exit(1, f"model provenance verification failed: {exc}\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(_main())
