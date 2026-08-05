#!/usr/bin/env python3
"""Validate the immutable Python 3.10/CUDA 12.8 PaddleX vLLM lock."""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
from dataclasses import asdict, dataclass
from pathlib import Path
from urllib.parse import unquote, urlparse


INPUT_PATH = Path("containers/paddleocr/requirements-vllm-cu128.in")
LOCK_PATH = Path("containers/paddleocr/requirements-vllm-cu128.lock")
COMPILE_COMMAND = (
    "uv pip compile containers/paddleocr/requirements-vllm-cu128.in "
    "--generate-hashes --no-build --python-version 3.10 "
    "--python-platform x86_64-manylinux_2_28 "
    "--output-file containers/paddleocr/requirements-vllm-cu128.lock"
)
FLASH_ATTENTION_URL = (
    "https://github.com/mjun0812/flash-attention-prebuild-wheels/releases/"
    "download/v0.3.14/"
    "flash_attn-2.8.2%2Bcu128torch2.8-cp310-cp310-linux_x86_64.whl"
)
FLASH_ATTENTION_SHA256 = (
    "bd3b5d154025c1be7176a77178d51b8d51397562a0ff5e3045f15366bc8f888c"
)

DIRECT_REQUIREMENTS = {
    "paddlex==3.7.0",
    "vllm==0.10.2",
    "torch==2.8.0",
    "torchaudio==2.8.0",
    "torchvision==0.23.0",
    "transformers==4.57.6",
    "xformers==0.0.32.post1",
    "einops==0.8.2",
    "uvloop==0.21.0",
    f"flash-attn @ {FLASH_ATTENTION_URL}",
}

REQUIRED_PINS = {
    "paddlex": "3.7.0",
    "vllm": "0.10.2",
    "torch": "2.8.0",
    "torchaudio": "2.8.0",
    "torchvision": "0.23.0",
    "transformers": "4.57.6",
    "xformers": "0.0.32.post1",
    "einops": "0.8.2",
    "uvloop": "0.21.0",
    "nvidia-cuda-nvrtc-cu12": "12.8.93",
    "nvidia-cuda-runtime-cu12": "12.8.90",
    "nvidia-cuda-cupti-cu12": "12.8.90",
    "nvidia-cudnn-cu12": "9.10.2.21",
    "nvidia-cublas-cu12": "12.8.4.1",
    "nvidia-cufft-cu12": "11.3.3.83",
    "nvidia-curand-cu12": "10.3.9.90",
    "nvidia-cusolver-cu12": "11.7.3.90",
    "nvidia-cusparse-cu12": "12.5.8.93",
    "nvidia-cusparselt-cu12": "0.7.1",
    "nvidia-nccl-cu12": "2.27.3",
    "nvidia-nvtx-cu12": "12.8.90",
    "nvidia-nvjitlink-cu12": "12.8.93",
    "nvidia-cufile-cu12": "1.13.1.3",
    "triton": "3.4.0",
}

# Updated only when the target-specific resolver output is intentionally
# regenerated and reviewed.
EXPECTED_PACKAGE_COUNT = 167
EXPECTED_LOCK_SHA256 = (
    "5506aab32c99c15a3d7e310e41cf6522c463f44e74dd94bdc97e2f2fdd862239"
)

NAME_PATTERN = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]*")
PIN_PATTERN = re.compile(
    r"^(?P<name>[A-Za-z0-9][A-Za-z0-9._-]*)(?:\[[^]]+\])?"
    r"==(?P<version>[^\s;\\]+)$"
)
HASH_PATTERN = re.compile(r"--hash=sha256:([0-9a-f]{64})(?:\s|$)")


@dataclass(frozen=True)
class Finding:
    code: str
    message: str
    path: str


@dataclass(frozen=True)
class LockedRequirement:
    name: str
    version: str | None
    url: str | None
    hashes: frozenset[str]
    source: str


def normalize_name(value: str) -> str:
    return re.sub(r"[-_.]+", "-", value).lower()


def requirement_blocks(text: str) -> list[list[str]]:
    blocks: list[list[str]] = []
    current: list[str] = []
    for line in text.splitlines():
        if (
            line
            and not line[0].isspace()
            and not line.startswith("#")
            and not line.startswith("--")
        ):
            if current:
                blocks.append(current)
            current = [line]
        elif current:
            current.append(line)
    if current:
        blocks.append(current)
    return blocks


def parse_locked_requirement(block: list[str]) -> LockedRequirement:
    source = "\n".join(block)
    head = block[0].removesuffix("\\").strip()
    hashes = frozenset(HASH_PATTERN.findall(source))
    if " @ " in head:
        raw_name, url = head.split(" @ ", maxsplit=1)
        if not NAME_PATTERN.fullmatch(raw_name):
            raise ValueError(f"invalid direct requirement name: {raw_name!r}")
        return LockedRequirement(normalize_name(raw_name), None, url, hashes, source)
    match = PIN_PATTERN.fullmatch(head)
    if match is None:
        raise ValueError(f"requirement is not an exact pin: {head!r}")
    return LockedRequirement(
        normalize_name(match.group("name")),
        match.group("version"),
        None,
        hashes,
        source,
    )


def load_direct_requirements(path: Path) -> set[str]:
    return {
        line.strip()
        for line in path.read_text(encoding="utf-8").splitlines()
        if line.strip() and not line.lstrip().startswith("#")
    }


def validate(root: Path) -> list[Finding]:
    findings: list[Finding] = []
    input_file = root / INPUT_PATH
    lock_file = root / LOCK_PATH
    for path in (input_file, lock_file):
        if not path.is_file():
            findings.append(Finding("MVL001", "Required vLLM dependency file is missing.", path.relative_to(root).as_posix()))
    if findings:
        return findings

    direct = load_direct_requirements(input_file)
    if direct != DIRECT_REQUIREMENTS:
        findings.append(
            Finding(
                "MVL002",
                f"Direct requirements must exactly match the audited set; found {sorted(direct)!r}.",
                INPUT_PATH.as_posix(),
            )
        )

    lock_bytes = lock_file.read_bytes()
    lock_text = lock_bytes.decode("utf-8")
    if COMPILE_COMMAND not in lock_text:
        findings.append(
            Finding(
                "MVL003",
                "Lock header must record the reviewed Python 3.10/Linux amd64/no-build command.",
                LOCK_PATH.as_posix(),
            )
        )

    actual_digest = hashlib.sha256(lock_bytes).hexdigest()
    if actual_digest != EXPECTED_LOCK_SHA256:
        findings.append(
            Finding(
                "MVL004",
                f"Lock digest changed: expected {EXPECTED_LOCK_SHA256}, found {actual_digest}.",
                LOCK_PATH.as_posix(),
            )
        )

    parsed: dict[str, LockedRequirement] = {}
    for block in requirement_blocks(lock_text):
        try:
            requirement = parse_locked_requirement(block)
        except ValueError as exc:
            findings.append(Finding("MVL005", str(exc), LOCK_PATH.as_posix()))
            continue
        if requirement.name in parsed:
            findings.append(
                Finding(
                    "MVL006",
                    f"Duplicate locked requirement: {requirement.name}.",
                    LOCK_PATH.as_posix(),
                )
            )
        parsed[requirement.name] = requirement
        if not requirement.hashes:
            findings.append(
                Finding(
                    "MVL007",
                    f"Locked requirement has no SHA-256 artifact hash: {requirement.name}.",
                    LOCK_PATH.as_posix(),
                )
            )
        if requirement.url is not None and requirement.name != "flash-attn":
            findings.append(
                Finding(
                    "MVL008",
                    f"Unexpected direct URL requirement: {requirement.name}.",
                    LOCK_PATH.as_posix(),
                )
            )

    if len(parsed) != EXPECTED_PACKAGE_COUNT:
        findings.append(
            Finding(
                "MVL009",
                f"Resolved graph must contain exactly {EXPECTED_PACKAGE_COUNT} packages; found {len(parsed)}.",
                LOCK_PATH.as_posix(),
            )
        )

    for name, expected_version in REQUIRED_PINS.items():
        requirement = parsed.get(name)
        if requirement is None or requirement.version != expected_version:
            actual = None if requirement is None else requirement.version
            findings.append(
                Finding(
                    "MVL010",
                    f"{name} must be locked to {expected_version}; found {actual!r}.",
                    LOCK_PATH.as_posix(),
                )
            )

    flash_attention = parsed.get("flash-attn")
    if flash_attention is None:
        findings.append(Finding("MVL011", "flash-attn is missing.", LOCK_PATH.as_posix()))
    else:
        decoded_name = Path(unquote(urlparse(flash_attention.url or "").path)).name
        expected_name = (
            "flash_attn-2.8.2+cu128torch2.8-cp310-cp310-linux_x86_64.whl"
        )
        if flash_attention.url != FLASH_ATTENTION_URL or decoded_name != expected_name:
            findings.append(
                Finding(
                    "MVL012",
                    "flash-attn must use the reviewed CPython 3.10/Linux amd64/CUDA 12.8 wheel.",
                    LOCK_PATH.as_posix(),
                )
            )
        if flash_attention.hashes != {FLASH_ATTENTION_SHA256}:
            findings.append(
                Finding(
                    "MVL013",
                    "flash-attn wheel SHA-256 does not match the reviewed GitHub release asset.",
                    LOCK_PATH.as_posix(),
                )
            )

    return findings


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Validate the PaddleX 3.7 vLLM CUDA 12.8 dependency lock."
    )
    parser.add_argument("--root", required=True, type=Path, help="Repository root.")
    parser.add_argument("--json", action="store_true", help="Emit JSON findings.")
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    root = args.root.resolve()
    try:
        findings = validate(root)
    except (OSError, UnicodeError, ValueError) as exc:
        print(f"vLLM dependency lock validation failed: {exc}", file=sys.stderr)
        return 2
    if args.json:
        print(
            json.dumps(
                {
                    "status": "failed" if findings else "passed",
                    "findings": [asdict(item) for item in findings],
                },
                indent=2,
            )
        )
    elif findings:
        for finding in findings:
            print(f"[ERROR] {finding.code} {finding.path}: {finding.message}")
    else:
        print(
            f"[PASS] Validated {EXPECTED_PACKAGE_COUNT} hash-locked Python 3.10/"
            "Linux amd64/CUDA 12.8 packages."
        )
    return 1 if findings else 0


if __name__ == "__main__":
    raise SystemExit(main())
