#!/usr/bin/env python3
"""Promote verified live PaddleX 3.7 captures into deterministic test fixtures.

The input is the three-file capture produced by ``verify_live_provider.py``.
Promotion never accepts a raw provider response directly: it requires the
schema-faithful sanitized result, detached binary evidence, and the successful
package-only mapper proof to agree before writing a checked-in fixture.
"""

from __future__ import annotations

import argparse
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import tempfile
from typing import Any, Mapping, Sequence

try:
    from scripts import verify_live_provider, verify_package_consumers
except ModuleNotFoundError:  # Direct ``python scripts/...`` invocation.
    import verify_live_provider  # type: ignore[no-redef]
    import verify_package_consumers  # type: ignore[no-redef]


PROCESSOR_FILES = {
    verify_live_provider.PROCESSOR_OCR: "paddlex-3.7.0-live-pp-ocrv6.json",
    verify_live_provider.PROCESSOR_STRUCTURE: "paddlex-3.7.0-live-pp-structure-v3.json",
    verify_live_provider.PROCESSOR_VL: "paddlex-3.7.0-live-paddleocr-vl-1.6.json",
}
EXPECTED_PACKAGES = frozenset(
    {
        verify_live_provider.CORE_PACKAGE,
        verify_live_provider.PROVIDER_PACKAGE,
    }
)
FIXTURE_KIND = "paddlex-live-gateway-result"
SHA256_PATTERN = re.compile(r"^[0-9a-f]{64}$")


class FixturePromotionFailure(RuntimeError):
    """Raised when live evidence cannot be promoted without weakening it."""


def _canonical_bytes(value: Any) -> bytes:
    return (json.dumps(value, ensure_ascii=False, indent=2, sort_keys=True) + "\n").encode(
        "utf-8"
    )


def _sha256(value: bytes) -> str:
    return hashlib.sha256(value).hexdigest()


def _require_mapping(value: Any, path: str) -> dict[str, Any]:
    if not isinstance(value, dict):
        raise FixturePromotionFailure(f"{path} must be a JSON object")
    return value


def _require_list(value: Any, path: str) -> list[Any]:
    if not isinstance(value, list):
        raise FixturePromotionFailure(f"{path} must be a JSON array")
    return value


def _require_integer(value: Any, path: str, *, minimum: int = 0) -> int:
    if isinstance(value, bool) or not isinstance(value, int) or value < minimum:
        raise FixturePromotionFailure(f"{path} must be an integer >= {minimum}")
    return value


def _require_sha256(value: Any, path: str) -> str:
    if not isinstance(value, str) or SHA256_PATTERN.fullmatch(value) is None:
        raise FixturePromotionFailure(f"{path} must be a lowercase SHA-256 digest")
    return value


def _load_json(path: Path, label: str) -> tuple[dict[str, Any], bytes]:
    try:
        raw = path.read_bytes()
        value = json.loads(raw)
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise FixturePromotionFailure(f"cannot read {label} {path}: {exc}") from exc
    return _require_mapping(value, label), raw


def _validate_timestamp(value: Any) -> str:
    if not isinstance(value, str):
        raise FixturePromotionFailure("capture manifest capturedAtUtc must be a string")
    try:
        parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError as exc:
        raise FixturePromotionFailure("capture manifest capturedAtUtc is invalid") from exc
    if parsed.tzinfo is None or parsed.utcoffset() is None or parsed.utcoffset().total_seconds() != 0:
        raise FixturePromotionFailure("capture manifest capturedAtUtc must identify UTC")
    return value


def _decode_pointer(pointer: str) -> list[str]:
    if not pointer.startswith("/"):
        raise FixturePromotionFailure(f"invalid JSON pointer: {pointer!r}")
    return [part.replace("~1", "/").replace("~0", "~") for part in pointer[1:].split("/")]


def _resolve_pointer(document: Any, pointer: str) -> Any:
    current = document
    for part in _decode_pointer(pointer):
        if isinstance(current, list):
            if not part.isdecimal() or int(part) >= len(current):
                raise FixturePromotionFailure(f"binary evidence points outside the result: {pointer}")
            current = current[int(part)]
        elif isinstance(current, dict) and part in current:
            current = current[part]
        else:
            raise FixturePromotionFailure(f"binary evidence points outside the result: {pointer}")
    return current


def _expected_binary_pointers(result: Mapping[str, Any]) -> set[str]:
    pointers: set[str] = set()
    pages = _require_list(result.get("pages"), "gateway result.pages")
    for index, page_value in enumerate(pages):
        page = _require_mapping(page_value, f"gateway result.pages[{index}]")
        if page.get("alignedPageImage") is not None:
            pointers.add(f"/pages/{index}/alignedPageImage/data")
        resources = page.get("resources")
        if resources is not None:
            for name in _require_mapping(
                resources, f"gateway result.pages[{index}].resources"
            ):
                escaped = str(name).replace("~", "~0").replace("/", "~1")
                pointers.add(f"/pages/{index}/resources/{escaped}/data")
        if page.get("docx") is not None:
            pointers.add(f"/pages/{index}/docx/data")
    return pointers


def _validate_binary_evidence(
    result: Mapping[str, Any], value: Any
) -> list[dict[str, Any]]:
    entries = _require_list(value, "capture manifest.gatewayCapture.binaryPayloads")
    normalized: list[dict[str, Any]] = []
    observed: set[str] = set()
    for index, entry_value in enumerate(entries):
        path = f"capture manifest.gatewayCapture.binaryPayloads[{index}]"
        entry = _require_mapping(entry_value, path)
        pointer = entry.get("jsonPointer")
        if not isinstance(pointer, str) or not pointer.endswith("/data") or pointer in observed:
            raise FixturePromotionFailure(f"{path}.jsonPointer must be a unique binary data pointer")
        observed.add(pointer)
        if _resolve_pointer(result, pointer) != verify_live_provider.REDACTED_BASE64:
            raise FixturePromotionFailure(
                f"{pointer} must contain the deterministic detached-binary placeholder"
            )
        decoded_bytes = _require_integer(entry.get("decodedBytes"), f"{path}.decodedBytes", minimum=1)
        if decoded_bytes > verify_live_provider.MAXIMUM_BINARY_BYTES:
            raise FixturePromotionFailure(f"{path}.decodedBytes exceeds the capture limit")
        digest = _require_sha256(entry.get("sha256"), f"{path}.sha256")
        media_type = entry.get("mediaType")
        file_name = entry.get("fileName")
        if not isinstance(media_type, str) or not media_type.strip():
            raise FixturePromotionFailure(f"{path}.mediaType must be non-empty")
        if file_name is not None and (not isinstance(file_name, str) or not file_name):
            raise FixturePromotionFailure(f"{path}.fileName must be null or non-empty")
        normalized.append(
            {
                "decodedBytes": decoded_bytes,
                "fileName": file_name,
                "jsonPointer": pointer,
                "mediaType": media_type,
                "sha256": digest,
            }
        )
    expected = _expected_binary_pointers(result)
    if observed != expected:
        raise FixturePromotionFailure(
            "detached binary evidence does not exactly cover gateway binary payloads "
            f"(missing={sorted(expected - observed)}, unexpected={sorted(observed - expected)})"
        )
    return sorted(normalized, key=lambda item: item["jsonPointer"])


def _count_redacted_input_paths(value: Any) -> int:
    count = 0
    if isinstance(value, dict):
        for key, item in value.items():
            if key.replace("_", "").casefold() == "inputpath" and isinstance(item, str):
                if item != verify_live_provider.REDACTED_INPUT_PATH:
                    raise FixturePromotionFailure("sanitized fixture retains a provider input path")
                count += 1
            else:
                count += _count_redacted_input_paths(item)
    elif isinstance(value, list):
        for item in value:
            count += _count_redacted_input_paths(item)
    return count


def _validate_provider_shape(result: Mapping[str, Any], processor_id: str, pages: int) -> None:
    if result.get("processorId") != processor_id:
        raise FixturePromotionFailure("gateway result processorId does not match its fixture")
    if result.get("providerVersion") != verify_live_provider.PADDLEX_VERSION:
        raise FixturePromotionFailure("gateway result providerVersion must be PaddleX 3.7.0")
    page_values = _require_list(result.get("pages"), "gateway result.pages")
    if len(page_values) != pages:
        raise FixturePromotionFailure("gateway result page count does not match capture provenance")
    for index, page_value in enumerate(page_values, start=1):
        page = _require_mapping(page_value, f"gateway result.pages[{index - 1}]")
        if page.get("pageNumber") != index:
            raise FixturePromotionFailure("gateway pages must be consecutively numbered from one")
        for name in ("inputWidth", "inputHeight", "coordinateWidth", "coordinateHeight"):
            _require_integer(page.get(name), f"gateway result.pages[{index - 1}].{name}", minimum=1)
        provider = _require_mapping(
            page.get("providerResult"), f"gateway result.pages[{index - 1}].providerResult"
        )
        if processor_id == verify_live_provider.PROCESSOR_OCR:
            texts = _require_list(provider.get("rec_texts"), "providerResult.rec_texts")
            scores = _require_list(provider.get("rec_scores"), "providerResult.rec_scores")
            polygons = _require_list(provider.get("rec_polys"), "providerResult.rec_polys")
            if not texts or len(texts) != len(scores) or len(texts) != len(polygons):
                raise FixturePromotionFailure("PP-OCRv6 exact arrays must be non-empty and aligned")
        else:
            blocks = _require_list(
                provider.get("parsing_res_list"), "providerResult.parsing_res_list"
            )
            if not blocks:
                raise FixturePromotionFailure("document-parser exact fixture contains no parsed blocks")


def _validate_package_artifacts(value: Any, package_version: Any) -> dict[str, Any]:
    if not isinstance(package_version, str) or not package_version:
        raise FixturePromotionFailure("capture manifest packageVersion must be non-empty")
    artifacts = _require_mapping(value, "capture manifest.packageArtifacts")
    if set(artifacts) != EXPECTED_PACKAGES:
        raise FixturePromotionFailure("capture must prove exactly the core and Paddle connector packages")
    normalized: dict[str, Any] = {}
    for package_id in sorted(artifacts):
        entry = _require_mapping(artifacts[package_id], f"packageArtifacts.{package_id}")
        file_name = entry.get("fileName")
        expected_name = f"{package_id}.{package_version}.nupkg"
        if file_name != expected_name:
            raise FixturePromotionFailure(
                f"packageArtifacts.{package_id}.fileName must be {expected_name!r}"
            )
        normalized[package_id] = {
            "bytes": _require_integer(
                entry.get("bytes"), f"packageArtifacts.{package_id}.bytes", minimum=1
            ),
            "fileName": file_name,
            "sha256": _require_sha256(
                entry.get("sha256"), f"packageArtifacts.{package_id}.sha256"
            ),
        }
    return normalized


def _current_package_provenance(
    root: Path,
    artifacts_directory: Path,
) -> tuple[str, dict[str, Any]]:
    """Resolve the exact current core/connector artifacts from the package feed."""

    try:
        package_version, _, package_ids = verify_package_consumers.load_repository_contract(root)
        if not EXPECTED_PACKAGES.issubset(package_ids):
            raise FixturePromotionFailure(
                "repository manifest does not declare the core and Paddle connector packages"
            )
        artifacts = verify_package_consumers.locate_artifacts(
            artifacts_directory,
            sorted(EXPECTED_PACKAGES),
            package_version,
        )
    except verify_package_consumers.ConsumerVerificationFailure as exc:
        raise FixturePromotionFailure(
            f"cannot verify current packed OCR artifacts: {exc}"
        ) from exc

    return package_version, {
        package_id: {
            "bytes": artifact.stat().st_size,
            "fileName": artifact.name,
            "sha256": _sha256(artifact.read_bytes()),
        }
        for package_id, artifact in sorted(artifacts.items())
    }


def _validate_coordinated_package_provenance(
    fixtures: Mapping[str, Mapping[str, Any]],
    *,
    current_package_version: str,
    current_package_artifacts: Mapping[str, Any],
) -> None:
    """Require one package build across all processors and the current feed."""

    observed: list[tuple[str, dict[str, Any]]] = []
    for processor_id in sorted(PROCESSOR_FILES):
        fixture = fixtures[processor_id]
        provenance = _require_mapping(
            fixture.get("provenance"), f"{processor_id} fixture.provenance"
        )
        package_version = provenance.get("packageVersion")
        package_artifacts = _validate_package_artifacts(
            provenance.get("packageArtifacts"), package_version
        )
        observed.append((package_version, package_artifacts))

    coordinated_version, coordinated_artifacts = observed[0]
    if any(
        version != coordinated_version or artifacts != coordinated_artifacts
        for version, artifacts in observed[1:]
    ):
        raise FixturePromotionFailure(
            "all three processor fixtures must share one coordinated package version "
            "and artifact SHA-256 set"
        )
    if coordinated_version != current_package_version:
        raise FixturePromotionFailure(
            "fixture package version does not match the current packed OCR artifacts"
        )
    if coordinated_artifacts != current_package_artifacts:
        raise FixturePromotionFailure(
            "fixture package SHA-256 evidence does not match the current packed OCR artifacts"
        )


def build_promoted_fixture(
    capture_directory: Path,
    *,
    processor_id: str,
    model_lock_sha256: str,
) -> dict[str, Any]:
    """Validate one complete live capture and return its canonical fixture bundle."""

    if processor_id not in PROCESSOR_FILES:
        raise FixturePromotionFailure(f"unsupported processor: {processor_id}")
    manifest, _ = _load_json(capture_directory / "capture-manifest.json", "capture manifest")
    result, result_bytes = _load_json(
        capture_directory / "gateway-result.sanitized.json", "sanitized gateway result"
    )
    proof, proof_bytes = _load_json(capture_directory / "mapper-proof.json", "mapper proof")

    if manifest.get("schemaVersion") != 1 or manifest.get("processorId") != processor_id:
        raise FixturePromotionFailure("capture manifest schema or processor identity is invalid")
    if manifest.get("providerVersion") != verify_live_provider.PADDLEX_VERSION:
        raise FixturePromotionFailure("capture manifest providerVersion must be 3.7.0")
    if manifest.get("paddleXVersion") != verify_live_provider.PADDLEX_VERSION:
        raise FixturePromotionFailure("capture manifest must record PaddleX 3.7.0")
    if manifest.get("paddleOcrVersion") != verify_live_provider.PADDLEOCR_VERSION:
        raise FixturePromotionFailure("capture manifest must record PaddleOCR 3.7.0")
    if manifest.get("paddleXCommit") != verify_live_provider.PADDLEX_COMMIT:
        raise FixturePromotionFailure("capture manifest PaddleX commit is not the audited v3.7.0 commit")
    if manifest.get("paddleOcrCommit") != verify_live_provider.PADDLEOCR_COMMIT:
        raise FixturePromotionFailure("capture manifest PaddleOCR commit is not the audited v3.7.0 commit")
    if manifest.get("modelProvenanceLockSha256") != model_lock_sha256:
        raise FixturePromotionFailure("capture was not made against the current model-provenance lock")
    if manifest.get("packageId") != verify_live_provider.PROVIDER_PACKAGE:
        raise FixturePromotionFailure("capture manifest packageId is invalid")
    if manifest.get("mapperStatus") != "passed":
        raise FixturePromotionFailure("capture mapper did not pass")
    captured_at = _validate_timestamp(manifest.get("capturedAtUtc"))
    expected_pages = _require_integer(manifest.get("expectedPages"), "expectedPages", minimum=1)
    if expected_pages > 10:
        raise FixturePromotionFailure("expectedPages exceeds the gateway limit")

    _validate_provider_shape(result, processor_id, expected_pages)
    canonical_result = _canonical_bytes(result)
    if result_bytes != canonical_result:
        raise FixturePromotionFailure("sanitized gateway result is not canonical JSON")
    gateway = _require_mapping(manifest.get("gatewayCapture"), "capture manifest.gatewayCapture")
    if gateway.get("schemaVersion") != 1:
        raise FixturePromotionFailure("gateway capture evidence schemaVersion must be 1")
    if gateway.get("placeholderBase64") != verify_live_provider.REDACTED_BASE64:
        raise FixturePromotionFailure("gateway capture uses an unknown binary placeholder")
    _require_integer(gateway.get("rawResultBytes"), "gatewayCapture.rawResultBytes", minimum=1)
    _require_sha256(gateway.get("rawResultSha256"), "gatewayCapture.rawResultSha256")
    if gateway.get("sanitizedResultBytes") != len(result_bytes):
        raise FixturePromotionFailure("sanitized gateway result byte count does not match evidence")
    if gateway.get("sanitizedResultSha256") != _sha256(result_bytes):
        raise FixturePromotionFailure("sanitized gateway result digest does not match evidence")
    redacted_paths = _count_redacted_input_paths(result)
    if gateway.get("redactedInputPathCount") != redacted_paths:
        raise FixturePromotionFailure("redacted input-path count does not match the sanitized result")
    binary_payloads = _validate_binary_evidence(result, gateway.get("binaryPayloads"))

    expected_proof_sha = _require_sha256(
        manifest.get("mapperProofSha256"), "capture manifest.mapperProofSha256"
    )
    if _sha256(proof_bytes) != expected_proof_sha:
        raise FixturePromotionFailure("mapper proof digest does not match the captured bytes")
    verify_live_provider._validate_proof(
        proof, processor_id=processor_id, expected_pages=expected_pages
    )

    input_name = manifest.get("inputFileName")
    if (
        not isinstance(input_name, str)
        or not input_name
        or Path(input_name).name != input_name
        or "/" in input_name
        or "\\" in input_name
    ):
        raise FixturePromotionFailure("capture inputFileName must be a safe leaf name")
    input_bytes = _require_integer(manifest.get("inputBytes"), "inputBytes", minimum=1)
    input_sha = _require_sha256(manifest.get("inputSha256"), "inputSha256")
    packages = _validate_package_artifacts(
        manifest.get("packageArtifacts"), manifest.get("packageVersion")
    )

    gateway_provenance = {
        name: gateway[name]
        for name in (
            "placeholderBase64",
            "rawResultBytes",
            "rawResultSha256",
            "redactedInputPathCount",
            "sanitizedResultBytes",
            "sanitizedResultSha256",
            "schemaVersion",
        )
    }
    return {
        "binaryPayloads": binary_payloads,
        "fixtureKind": FIXTURE_KIND,
        "gatewayResult": result,
        "mapperProof": proof,
        "processorId": processor_id,
        "provenance": {
            "capturedAtUtc": captured_at,
            "gatewayCapture": gateway_provenance,
            "input": {
                "bytes": input_bytes,
                "fileName": input_name,
                "sha256": input_sha,
            },
            "mapperProofCanonicalSha256": _sha256(_canonical_bytes(proof)),
            "mapperProofCaptureSha256": expected_proof_sha,
            "modelProvenanceLockSha256": model_lock_sha256,
            "packageArtifacts": packages,
            "packageVersion": manifest["packageVersion"],
        },
        "provider": {
            "paddleOcrCommit": verify_live_provider.PADDLEOCR_COMMIT,
            "paddleOcrVersion": verify_live_provider.PADDLEOCR_VERSION,
            "paddleXCommit": verify_live_provider.PADDLEX_COMMIT,
            "paddleXVersion": verify_live_provider.PADDLEX_VERSION,
        },
        "schemaVersion": 1,
    }


def validate_promoted_fixture(
    value: Any,
    *,
    processor_id: str,
    model_lock_sha256: str,
) -> dict[str, Any]:
    """Validate a checked-in fixture without relying on its original capture tree."""

    fixture = _require_mapping(value, "promoted fixture")
    expected_root_keys = {
        "binaryPayloads",
        "fixtureKind",
        "gatewayResult",
        "mapperProof",
        "processorId",
        "provenance",
        "provider",
        "schemaVersion",
    }
    if set(fixture) != expected_root_keys:
        raise FixturePromotionFailure("promoted fixture root shape is not canonical")
    if (
        fixture.get("schemaVersion") != 1
        or fixture.get("fixtureKind") != FIXTURE_KIND
        or fixture.get("processorId") != processor_id
    ):
        raise FixturePromotionFailure("promoted fixture identity is invalid")
    provider = _require_mapping(fixture.get("provider"), "promoted fixture.provider")
    if provider != {
        "paddleOcrCommit": verify_live_provider.PADDLEOCR_COMMIT,
        "paddleOcrVersion": verify_live_provider.PADDLEOCR_VERSION,
        "paddleXCommit": verify_live_provider.PADDLEX_COMMIT,
        "paddleXVersion": verify_live_provider.PADDLEX_VERSION,
    }:
        raise FixturePromotionFailure("promoted fixture provider provenance is invalid")
    provenance = _require_mapping(fixture.get("provenance"), "promoted fixture.provenance")
    if set(provenance) != {
        "capturedAtUtc",
        "gatewayCapture",
        "input",
        "mapperProofCanonicalSha256",
        "mapperProofCaptureSha256",
        "modelProvenanceLockSha256",
        "packageArtifacts",
        "packageVersion",
    }:
        raise FixturePromotionFailure("promoted fixture provenance shape is not canonical")
    if provenance.get("modelProvenanceLockSha256") != model_lock_sha256:
        raise FixturePromotionFailure("promoted fixture model lock is stale")
    expected_pages = _require_integer(
        _require_mapping(fixture.get("mapperProof"), "promoted fixture.mapperProof").get(
            "expectedPages"
        ),
        "promoted fixture.mapperProof.expectedPages",
        minimum=1,
    )
    result = _require_mapping(fixture.get("gatewayResult"), "promoted fixture.gatewayResult")
    _validate_provider_shape(result, processor_id, expected_pages)
    gateway = _require_mapping(
        provenance.get("gatewayCapture"), "promoted fixture.provenance.gatewayCapture"
    )
    if set(gateway) != {
        "placeholderBase64",
        "rawResultBytes",
        "rawResultSha256",
        "redactedInputPathCount",
        "sanitizedResultBytes",
        "sanitizedResultSha256",
        "schemaVersion",
    } or gateway.get("schemaVersion") != 1:
        raise FixturePromotionFailure("promoted fixture gateway evidence shape is not canonical")
    result_bytes = _canonical_bytes(result)
    if gateway.get("sanitizedResultBytes") != len(result_bytes) or gateway.get(
        "sanitizedResultSha256"
    ) != _sha256(result_bytes):
        raise FixturePromotionFailure("promoted fixture gateway result evidence is invalid")
    if gateway.get("placeholderBase64") != verify_live_provider.REDACTED_BASE64:
        raise FixturePromotionFailure("promoted fixture binary placeholder is invalid")
    redacted_paths = _require_integer(
        gateway.get("redactedInputPathCount"), "gatewayCapture.redactedInputPathCount"
    )
    if redacted_paths != _count_redacted_input_paths(result):
        raise FixturePromotionFailure("promoted fixture input-path evidence is invalid")
    _require_integer(gateway.get("rawResultBytes"), "gatewayCapture.rawResultBytes", minimum=1)
    _require_sha256(gateway.get("rawResultSha256"), "gatewayCapture.rawResultSha256")
    _validate_binary_evidence(result, fixture.get("binaryPayloads"))

    proof = _require_mapping(fixture.get("mapperProof"), "promoted fixture.mapperProof")
    _require_sha256(
        provenance.get("mapperProofCaptureSha256"),
        "promoted fixture.provenance.mapperProofCaptureSha256",
    )
    canonical_proof_sha = _require_sha256(
        provenance.get("mapperProofCanonicalSha256"),
        "promoted fixture.provenance.mapperProofCanonicalSha256",
    )
    if canonical_proof_sha != _sha256(_canonical_bytes(proof)):
        raise FixturePromotionFailure("promoted fixture mapper proof digest is invalid")
    verify_live_provider._validate_proof(
        proof, processor_id=processor_id, expected_pages=expected_pages
    )
    _validate_timestamp(provenance.get("capturedAtUtc"))
    input_provenance = _require_mapping(provenance.get("input"), "promoted fixture.input")
    _require_integer(input_provenance.get("bytes"), "promoted fixture.input.bytes", minimum=1)
    _require_sha256(input_provenance.get("sha256"), "promoted fixture.input.sha256")
    input_name = input_provenance.get("fileName")
    if not isinstance(input_name, str) or Path(input_name).name != input_name:
        raise FixturePromotionFailure("promoted fixture input file name is unsafe")
    _validate_package_artifacts(
        provenance.get("packageArtifacts"), provenance.get("packageVersion")
    )
    return fixture


def _write_atomic(path: Path, value: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(
        dir=path.parent, prefix=f".{path.name}.", delete=False
    ) as stream:
        temporary = Path(stream.name)
        stream.write(value)
        stream.flush()
        os.fsync(stream.fileno())
    temporary.replace(path)


def _model_lock_sha256(root: Path) -> str:
    path = root / "containers" / "paddleocr" / "model-provenance.lock.json"
    try:
        return _sha256(path.read_bytes())
    except OSError as exc:
        raise FixturePromotionFailure(f"cannot read model provenance lock {path}: {exc}") from exc


def promote_fixture_set(
    root: Path,
    captures: Mapping[str, Path],
    fixture_directory: Path,
    artifacts_directory: Path,
) -> list[Path]:
    """Validate the complete capture set before atomically replacing each fixture."""

    if set(captures) != set(PROCESSOR_FILES):
        raise FixturePromotionFailure(
            "promotion requires exactly one capture for each processor; "
            f"found {sorted(captures)}"
        )
    model_lock_sha = _model_lock_sha256(root)
    promoted = {
        processor_id: build_promoted_fixture(
            captures[processor_id],
            processor_id=processor_id,
            model_lock_sha256=model_lock_sha,
        )
        for processor_id in sorted(PROCESSOR_FILES)
    }
    for processor_id, fixture in promoted.items():
        validate_promoted_fixture(
            fixture, processor_id=processor_id, model_lock_sha256=model_lock_sha
        )
    current_version, current_artifacts = _current_package_provenance(
        root, artifacts_directory
    )
    _validate_coordinated_package_provenance(
        promoted,
        current_package_version=current_version,
        current_package_artifacts=current_artifacts,
    )
    destinations: list[Path] = []
    for processor_id in sorted(PROCESSOR_FILES):
        destination = fixture_directory / PROCESSOR_FILES[processor_id]
        _write_atomic(destination, _canonical_bytes(promoted[processor_id]))
        destinations.append(destination)
    return destinations


def validate_fixture_set(
    root: Path,
    fixture_directory: Path,
    artifacts_directory: Path,
) -> list[Path]:
    model_lock_sha = _model_lock_sha256(root)
    expected_names = set(PROCESSOR_FILES.values())
    actual_names = {path.name for path in fixture_directory.glob("*.json")}
    if actual_names != expected_names:
        raise FixturePromotionFailure(
            "promoted fixture directory must contain exactly three JSON fixtures "
            f"(missing={sorted(expected_names - actual_names)}, "
            f"unexpected={sorted(actual_names - expected_names)})"
        )
    validated: list[Path] = []
    fixtures: dict[str, dict[str, Any]] = {}
    for processor_id in sorted(PROCESSOR_FILES):
        path = fixture_directory / PROCESSOR_FILES[processor_id]
        fixture, raw = _load_json(path, "promoted fixture")
        if raw != _canonical_bytes(fixture):
            raise FixturePromotionFailure(f"promoted fixture is not canonical JSON: {path}")
        validate_promoted_fixture(
            fixture, processor_id=processor_id, model_lock_sha256=model_lock_sha
        )
        fixtures[processor_id] = fixture
        validated.append(path)
    current_version, current_artifacts = _current_package_provenance(
        root, artifacts_directory
    )
    _validate_coordinated_package_provenance(
        fixtures,
        current_package_version=current_version,
        current_package_artifacts=current_artifacts,
    )
    return validated


def _parse_capture(value: str) -> tuple[str, Path]:
    processor_id, separator, path = value.partition("=")
    if not separator or processor_id not in PROCESSOR_FILES or not path:
        raise argparse.ArgumentTypeError(
            "capture must be PROCESSOR=PATH for one of: " + ", ".join(sorted(PROCESSOR_FILES))
        )
    return processor_id, Path(path)


def _build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    subparsers = parser.add_subparsers(dest="command", required=True)
    promote = subparsers.add_parser("promote", help="promote three verified live captures")
    promote.add_argument("--root", required=True, type=Path)
    promote.add_argument(
        "--artifacts",
        required=True,
        type=Path,
        help="directory containing the current packed core and Paddle connector nupkgs",
    )
    promote.add_argument("--fixture-directory", required=True, type=Path)
    promote.add_argument(
        "--capture",
        action="append",
        required=True,
        type=_parse_capture,
        metavar="PROCESSOR=PATH",
    )
    validate = subparsers.add_parser("validate", help="validate the checked-in fixture set")
    validate.add_argument("--root", required=True, type=Path)
    validate.add_argument(
        "--artifacts",
        required=True,
        type=Path,
        help="directory containing the current packed core and Paddle connector nupkgs",
    )
    validate.add_argument("--fixture-directory", required=True, type=Path)
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    arguments = _build_parser().parse_args(argv)
    try:
        if arguments.command == "promote":
            captures: dict[str, Path] = {}
            for processor_id, path in arguments.capture:
                if processor_id in captures:
                    raise FixturePromotionFailure(f"duplicate capture for {processor_id}")
                captures[processor_id] = path.resolve()
            paths = promote_fixture_set(
                arguments.root.resolve(),
                captures,
                arguments.fixture_directory.resolve(),
                arguments.artifacts.resolve(),
            )
            action = "promoted"
        else:
            paths = validate_fixture_set(
                arguments.root.resolve(),
                arguments.fixture_directory.resolve(),
                arguments.artifacts.resolve(),
            )
            action = "validated"
    except (FixturePromotionFailure, verify_live_provider.LiveProviderFailure, OSError) as exc:
        print(f"FAIL {exc}", file=sys.stderr)
        return 1
    print(f"PASS {action} exact PaddleX fixtures: {', '.join(str(path) for path in paths)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
