#!/usr/bin/env python3
"""Inspect immutable model provenance and license bundles inside local OCR images."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import subprocess
import sys
from dataclasses import asdict, dataclass
from pathlib import Path


_MODEL_SET_BY_TARGET = {
    "pp-ocrv6-cpu-amd64": "pp-ocrv6",
    "pp-ocrv6-nvidia-cu126-amd64": "pp-ocrv6",
    "pp-structure-v3-cpu-amd64": "pp-structure-v3",
    "pp-structure-v3-nvidia-cu126-amd64": "pp-structure-v3",
    "paddleocr-vl-1-6-nvidia-cu126-amd64": "paddleocr-vl-1.6",
    "paddleocr-vl-1-6-vllm-nvidia-cu128-amd64": "paddleocr-vl-1.6",
}

_PADDLE_CUDA_TARGETS = {
    "pp-ocrv6-nvidia-cu126-amd64",
    "pp-structure-v3-nvidia-cu126-amd64",
    "paddleocr-vl-1-6-nvidia-cu126-amd64",
}

_VLLM_DISTRIBUTIONS = {
    "flash-attn": "2.8.2",
    "paddlex": "3.7.0",
    "torch": "2.8.0",
    "transformers": "4.57.6",
    "vllm": "0.10.2",
    "xformers": "0.0.32.post1",
}

_PROBE = r"""
import hashlib, json, os, pwd
from pathlib import Path

def digest(path):
    value = hashlib.sha256()
    with path.open('rb') as stream:
        while chunk := stream.read(1024 * 1024):
            value.update(chunk)
    return value.hexdigest()

lock = Path('/usr/share/monica-ocr/provenance/model-provenance.lock.json')
receipt = Path('/usr/share/monica-ocr/provenance/model-provenance.json')
licenses = Path('/licenses')
python_inventory = licenses / 'python' / 'python-distributions.json'
gateway_manifest = Path('/home/paddleocr/.paddlex/model-manifest.json')
vllm_manifest = Path('/models/PaddleOCR-VL-1.6/model-manifest.json')
paddle_cuda_lock = Path('/usr/share/monica-ocr/provenance/requirements-paddle-cu126.lock')
vllm_lock = Path('/usr/share/monica-ocr/provenance/requirements-vllm-cu128.lock')
vllm_backend_config = Path('/usr/share/monica-ocr/config/paddleocr-vl-1.6-vllm.yaml')
print(json.dumps({
    'lockSha256': digest(lock),
    'receipt': json.loads(receipt.read_text(encoding='utf-8')),
    'licenseFiles': sorted(path.relative_to(licenses).as_posix() for path in licenses.rglob('*') if path.is_file()),
    'pythonInventory': json.loads(python_inventory.read_text(encoding='utf-8')),
    'runtimeManifestExists': gateway_manifest.is_file() or vllm_manifest.is_file(),
    'runtimeUser': pwd.getpwuid(os.getuid()).pw_name,
    'paddleCudaLockSha256': digest(paddle_cuda_lock) if paddle_cuda_lock.is_file() else None,
    'vllmLockSha256': digest(vllm_lock) if vllm_lock.is_file() else None,
    'vllmBackendConfigSha256': digest(vllm_backend_config) if vllm_backend_config.is_file() else None,
}, separators=(',', ':'), sort_keys=True))
"""


@dataclass(frozen=True)
class Finding:
    code: str
    target: str
    message: str


def _sha256(path: Path) -> str:
    digest = hashlib.sha256()
    digest.update(path.read_bytes())
    return digest.hexdigest()


def _probe(reference: str) -> dict[str, object]:
    completed = subprocess.run(
        ["docker", "run", "--rm", "--entrypoint", "python", reference, "-c", _PROBE],
        check=False,
        capture_output=True,
        text=True,
        timeout=180,
    )
    if completed.returncode != 0:
        detail = completed.stderr.strip() or completed.stdout.strip() or "unknown Docker error"
        raise RuntimeError(detail)
    result = json.loads(completed.stdout)
    if not isinstance(result, dict):
        raise RuntimeError("Image provenance probe returned an invalid payload")
    return result


def validate(root: Path, selected_targets: set[str] | None = None) -> list[Finding]:
    manifest = json.loads((root / "monica.manifest.json").read_text(encoding="utf-8-sig"))
    version = manifest["version"]
    image = manifest["ociImages"][0]
    repository = image["repository"]
    declarations = {target["bakeTarget"]: target for target in image["targets"]}
    requested = selected_targets or set(declarations)
    unknown = requested - set(declarations)
    if unknown:
        raise ValueError(f"Unknown OCI target(s): {sorted(unknown)}")

    expected_lock = _sha256(
        root / "containers" / "paddleocr" / "model-provenance.lock.json"
    )
    vllm_lock_path = (
        root / "containers" / "paddleocr" / "requirements-vllm-cu128.lock"
    )
    paddle_cuda_lock_path = (
        root / "containers" / "paddleocr" / "requirements-paddle-cu126.lock"
    )
    expected_paddle_cuda_lock = _sha256(paddle_cuda_lock_path)
    expected_vllm_lock = _sha256(vllm_lock_path) if vllm_lock_path.is_file() else None
    vllm_backend_config_path = (
        root / "containers" / "paddleocr" / "paddleocr-vl-1.6-vllm.yaml"
    )
    expected_vllm_backend_config = (
        _sha256(vllm_backend_config_path)
        if vllm_backend_config_path.is_file()
        else None
    )
    findings: list[Finding] = []
    for target_name in sorted(requested):
        declared = declarations[target_name]
        reference = f"{repository}:{version}-{declared['tagSuffix']}"
        try:
            result = _probe(reference)
        except (OSError, RuntimeError, subprocess.SubprocessError, json.JSONDecodeError) as exc:
            findings.append(Finding("MTC001", target_name, str(exc)))
            continue

        if result.get("lockSha256") != expected_lock:
            findings.append(Finding("MTC002", target_name, "Embedded provenance lock differs from the repository lock."))
        receipt = result.get("receipt")
        if not isinstance(receipt, dict):
            findings.append(Finding("MTC003", target_name, "Embedded model receipt is missing or invalid."))
        else:
            if receipt.get("lockSha256") != expected_lock:
                findings.append(Finding("MTC004", target_name, "Model receipt does not bind the embedded lock digest."))
            if receipt.get("modelSet") != _MODEL_SET_BY_TARGET[target_name]:
                findings.append(Finding("MTC005", target_name, "Model receipt declares the wrong processor model set."))
        license_files = result.get("licenseFiles")
        required = {
            "Apache-2.0.txt",
            "Python-3.10.18-LICENSE.txt",
            "README.md",
            "THIRD-PARTY-NOTICES.md",
            "Tairitsua.Monica.AI.OCR-MIT.txt",
            "debian-packages.tsv",
            "python/python-distributions.json",
        }
        if not isinstance(license_files, list) or not required.issubset(set(license_files)):
            findings.append(Finding("MTC006", target_name, "Image license bundle is incomplete."))
        has_ngc = isinstance(license_files, list) and "NVIDIA-NGC-DL-CONTAINER-LICENSE" in license_files
        if has_ngc:
            findings.append(Finding("MTC007", target_name, "Legacy NVIDIA NGC license found although no image uses an NGC base."))
        inventory = result.get("pythonInventory")
        if not isinstance(inventory, dict) or inventory.get("schemaVersion") != 1 or not inventory.get("distributions"):
            findings.append(Finding("MTC008", target_name, "Python distribution license inventory is missing or empty."))
        else:
            distributions = inventory.get("distributions")
            incomplete_licenses = [
                str(item.get("name", "<unknown>"))
                for item in distributions
                if not isinstance(item, dict)
                or not isinstance(item.get("missingDeclaredLicenseFiles"), list)
                or item.get("missingDeclaredLicenseFiles")
            ]
            if incomplete_licenses:
                findings.append(
                    Finding(
                        "MTC012",
                        target_name,
                        "Python distributions have incomplete declared license files: "
                        + ", ".join(incomplete_licenses),
                    )
                )
        if (
            isinstance(inventory, dict)
            and isinstance(inventory.get("distributions"), list)
            and target_name.endswith("vllm-nvidia-cu128-amd64")
        ):
            distributions = inventory["distributions"]
            installed = {
                str(item.get("name", "")).lower().replace("_", "-"): str(
                    item.get("version", "")
                )
                for item in distributions
                if isinstance(item, dict)
            }
            mismatches = {
                name: {"expected": version, "actual": installed.get(name)}
                for name, version in _VLLM_DISTRIBUTIONS.items()
                if installed.get(name) != version
            }
            if mismatches:
                findings.append(
                    Finding(
                        "MTC010",
                        target_name,
                        f"vLLM sidecar dependency inventory does not match the audited stack: {mismatches}.",
                    )
                )
            if (
                expected_vllm_lock is None
                or result.get("vllmLockSha256") != expected_vllm_lock
            ):
                findings.append(
                    Finding(
                        "MTC011",
                        target_name,
                        "Embedded vLLM dependency lock differs from the repository lock.",
                    )
                )
            if (
                expected_vllm_backend_config is None
                or result.get("vllmBackendConfigSha256")
                != expected_vllm_backend_config
            ):
                findings.append(
                    Finding(
                        "MTC015",
                        target_name,
                        "Embedded vLLM backend configuration differs from the repository profile.",
                    )
                )
        if result.get("runtimeManifestExists") is not True:
            findings.append(Finding("MTC009", target_name, "Runtime model file manifest is missing."))
        runtime_user = result.get("runtimeUser")
        if not isinstance(runtime_user, str) or not runtime_user:
            findings.append(
                Finding(
                    "MTC014",
                    target_name,
                    "Runtime UID has no passwd identity.",
                )
            )
        if (
            target_name in _PADDLE_CUDA_TARGETS
            and result.get("paddleCudaLockSha256") != expected_paddle_cuda_lock
        ):
            findings.append(
                Finding(
                    "MTC013",
                    target_name,
                    "Embedded Paddle CUDA 12.6 dependency lock differs from the repository lock.",
                )
            )
    return findings


def _main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--target", action="append", default=[], dest="targets")
    parser.add_argument("--json", action="store_true")
    arguments = parser.parse_args()
    try:
        findings = validate(arguments.root.resolve(), set(arguments.targets) or None)
    except (OSError, ValueError, json.JSONDecodeError) as exc:
        parser.exit(2, f"image content inspection failed: {exc}\n")
    if arguments.json:
        print(json.dumps({"status": "failed" if findings else "passed", "findings": [asdict(item) for item in findings]}, indent=2))
    elif findings:
        for finding in findings:
            print(f"[ERROR] {finding.code} {finding.target}: {finding.message}")
    else:
        print("[PASS] OCI model provenance, runtime manifests, and license bundles are complete.")
    return 1 if findings else 0


if __name__ == "__main__":
    raise SystemExit(_main())
