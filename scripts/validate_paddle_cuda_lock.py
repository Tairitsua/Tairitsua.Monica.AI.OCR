#!/usr/bin/env python3
"""Validate PaddlePaddle GPU 3.3.0's exact CUDA 12.6 dependency lock."""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
from dataclasses import asdict, dataclass
from pathlib import Path


INPUT_PATH = Path("containers/paddleocr/requirements-paddle-cu126.in")
LOCK_PATH = Path("containers/paddleocr/requirements-paddle-cu126.lock")
DOCKERFILE_PATH = Path("containers/paddleocr/Dockerfile")
DOCKERIGNORE_PATH = Path("containers/paddleocr/.dockerignore")

EXPECTED_VERSIONS = {
    "nvidia-cublas-cu12": "12.6.4.1",
    "nvidia-cuda-cccl-cu12": "12.6.77",
    "nvidia-cuda-cupti-cu12": "12.6.80",
    "nvidia-cuda-nvrtc-cu12": "12.6.77",
    "nvidia-cuda-runtime-cu12": "12.6.77",
    "nvidia-cudnn-cu12": "9.5.1.17",
    "nvidia-cufft-cu12": "11.3.0.4",
    "nvidia-cufile-cu12": "1.11.1.6",
    "nvidia-curand-cu12": "10.3.7.77",
    "nvidia-cusolver-cu12": "11.7.1.2",
    "nvidia-cusparse-cu12": "12.5.4.2",
    "nvidia-cusparselt-cu12": "0.6.3",
    "nvidia-nccl-cu12": "2.25.1",
    "nvidia-nvjitlink-cu12": "12.6.85",
    "nvidia-nvtx-cu12": "12.6.77",
}

EXPECTED_HASHES = {
    "nvidia-cublas-cu12": frozenset({
        "08ed2686e9875d01b58e3cb379c6896df8e76c75e0d4a7f7dace3d7b6d9ef8eb",
    }),
    "nvidia-cuda-cccl-cu12": frozenset({
        "86ef75453d27b4f36af14d296cd9ac7f3013338ba8625cb9fd2cbba25253d9c8",
        "ea80be91ccd49b0785fd744afd470cd0c0175bcf25d4fe65b7d548095b68687a",
    }),
    "nvidia-cuda-cupti-cu12": frozenset({
        "6768bad6cab4f19e8292125e5f1ac8aa7d1718704012a0e3272a6f61c4bce132",
        "a3eff6cdfcc6a4c35db968a06fcadb061cbc7d6dde548609a941ff8701b98b73",
    }),
    "nvidia-cuda-nvrtc-cu12": frozenset({
        "35b0cc6ee3a9636d5409133e79273ce1f3fd087abb0532d2d2e8fff1fe9efc53",
    }),
    "nvidia-cuda-runtime-cu12": frozenset({
        "a84d15d5e1da416dd4774cb42edf5e954a3e60cc945698dc1d5be02321c44dc8",
        "ba3b56a4f896141e25e19ab287cd71e52a6a0f4b29d0d31609f60e3b4d5219b7",
    }),
    "nvidia-cudnn-cu12": frozenset({
        "30ac3869f6db17d170e0e556dd6cc5eee02647abc31ca856634d5a40f82c15b2",
    }),
    "nvidia-cufft-cu12": frozenset({
        "768160ac89f6f7b459bee747e8d175dbf53619cfe74b2a5636264163138013ca",
        "ccba62eb9cef5559abd5e0d54ceed2d9934030f51163df018532142a8ec533e5",
    }),
    "nvidia-cufile-cu12": frozenset({
        "cc23469d1c7e52ce6c1d55253273d32c565dd22068647f3aa59b3c6b005bf159",
    }),
    "nvidia-curand-cu12": frozenset({
        "99f1a32f1ac2bd134897fc7a203f779303261268a65762a623bf30cc9fe79117",
        "a42cd1344297f70b9e39a1e4f467a4e1c10f1da54ff7a85c12197f6c652c8bdf",
    }),
    "nvidia-cusolver-cu12": frozenset({
        "6cf28f17f64107a0c4d7802be5ff5537b2130bfc112f25d5a30df227058ca0e6",
        "e9e49843a7707e42022babb9bcfa33c29857a93b88020c4e4434656a655b698c",
    }),
    "nvidia-cusparse-cu12": frozenset({
        "23749a6571191a215cb74d1cdbff4a86e7b19f1200c071b3fcf844a5bea23a2f",
        "7556d9eca156e18184b94947ade0fba5bb47d69cec46bf8660fd2c71a4b48b73",
    }),
    "nvidia-cusparselt-cu12": frozenset({
        "e5c8a26c36445dd2e6812f1177978a24e2d37cacce7e090f297a688d1ec44f46",
    }),
    "nvidia-nccl-cu12": frozenset({
        "362aed5963fb9ea2ed2f264409baae30143498fd0e5c503aeaa1badd88cdc54a",
    }),
    "nvidia-nvjitlink-cu12": frozenset({
        "eedc36df9e88b682efe4309aa16b5b4e78c2407eac59e8c10a6a47535164369a",
    }),
    "nvidia-nvtx-cu12": frozenset({
        "6574241a3ec5fdc9334353ab8c479fe75841dbe8f4532a8fc97ce63503330ba1",
        "b90bed3df379fa79afbd21be8e04a0314336b8ae16768b58f2d34cb1d04cd7d2",
    }),
}

EXPECTED_LOCK_SHA256 = (
    "f6e54a901f451d1fd67e57455ed8731a37b4084a406db846ee7d23f1bae0ae19"
)

PIN_PATTERN = re.compile(
    r"^(?P<name>[A-Za-z0-9][A-Za-z0-9._-]*)==(?P<version>[^\s;\\]+)$"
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
    version: str
    hashes: frozenset[str]


def normalize_name(value: str) -> str:
    return re.sub(r"[-_.]+", "-", value).lower()


def requirement_blocks(text: str) -> list[list[str]]:
    blocks: list[list[str]] = []
    current: list[str] = []
    for line in text.splitlines():
        if line and not line[0].isspace() and not line.startswith(("#", "--")):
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
    match = PIN_PATTERN.fullmatch(head)
    if match is None:
        raise ValueError(f"requirement is not an exact pin: {head!r}")
    return LockedRequirement(
        normalize_name(match.group("name")),
        match.group("version"),
        frozenset(HASH_PATTERN.findall(source)),
    )


def load_direct_requirements(path: Path) -> dict[str, str]:
    requirements: dict[str, str] = {}
    for raw_line in path.read_text(encoding="utf-8").splitlines():
        line = raw_line.strip()
        if not line or line.startswith("#"):
            continue
        match = PIN_PATTERN.fullmatch(line)
        if match is None:
            raise ValueError(f"direct requirement is not an exact pin: {line!r}")
        name = normalize_name(match.group("name"))
        if name in requirements:
            raise ValueError(f"duplicate direct requirement: {name}")
        requirements[name] = match.group("version")
    return requirements


def _docker_stage(dockerfile: str) -> str | None:
    marker = "FROM dependencies-common AS dependencies-nvidia-cu126"
    start = dockerfile.find(marker)
    if start < 0:
        return None
    remainder = dockerfile[start + len(marker):]
    next_stage = re.search(r"(?m)^FROM\s+", remainder)
    return remainder[:next_stage.start()] if next_stage else remainder


def validate(root: Path) -> list[Finding]:
    findings: list[Finding] = []
    required_paths = (INPUT_PATH, LOCK_PATH, DOCKERFILE_PATH, DOCKERIGNORE_PATH)
    for relative_path in required_paths:
        if not (root / relative_path).is_file():
            findings.append(
                Finding(
                    "MCL001",
                    "Required Paddle CUDA lock contract file is missing.",
                    relative_path.as_posix(),
                )
            )
    if findings:
        return findings

    try:
        direct = load_direct_requirements(root / INPUT_PATH)
    except ValueError as exc:
        findings.append(Finding("MCL002", str(exc), INPUT_PATH.as_posix()))
    else:
        if direct != EXPECTED_VERSIONS:
            findings.append(
                Finding(
                    "MCL003",
                    "Direct requirements must exactly match the 15 dependencies "
                    f"declared by PaddlePaddle GPU 3.3.0; found {direct!r}.",
                    INPUT_PATH.as_posix(),
                )
            )

    lock_bytes = (root / LOCK_PATH).read_bytes()
    lock_text = lock_bytes.decode("utf-8")
    actual_digest = hashlib.sha256(lock_bytes).hexdigest()
    if actual_digest != EXPECTED_LOCK_SHA256:
        findings.append(
            Finding(
                "MCL004",
                f"Lock digest changed: expected {EXPECTED_LOCK_SHA256}, found {actual_digest}.",
                LOCK_PATH.as_posix(),
            )
        )

    parsed: dict[str, LockedRequirement] = {}
    for block in requirement_blocks(lock_text):
        try:
            requirement = parse_locked_requirement(block)
        except ValueError as exc:
            findings.append(Finding("MCL005", str(exc), LOCK_PATH.as_posix()))
            continue
        if requirement.name in parsed:
            findings.append(
                Finding(
                    "MCL006",
                    f"Duplicate locked requirement: {requirement.name}.",
                    LOCK_PATH.as_posix(),
                )
            )
            continue
        parsed[requirement.name] = requirement

    if set(parsed) != set(EXPECTED_VERSIONS):
        findings.append(
            Finding(
                "MCL007",
                "Locked package names must exactly match the 15 audited CUDA dependencies; "
                f"found {sorted(parsed)!r}.",
                LOCK_PATH.as_posix(),
            )
        )

    for name, expected_version in EXPECTED_VERSIONS.items():
        requirement = parsed.get(name)
        if requirement is None:
            continue
        if requirement.version != expected_version:
            findings.append(
                Finding(
                    "MCL008",
                    f"{name} must be locked to {expected_version}; found {requirement.version!r}.",
                    LOCK_PATH.as_posix(),
                )
            )
        expected_hashes = EXPECTED_HASHES[name]
        if requirement.hashes != expected_hashes:
            findings.append(
                Finding(
                    "MCL009",
                    f"{name} artifact hashes differ from the audited official PyPI set.",
                    LOCK_PATH.as_posix(),
                )
            )

    dockerignore_lines = set(
        (root / DOCKERIGNORE_PATH).read_text(encoding="utf-8").splitlines()
    )
    if not {
        "!requirements-paddle-cu126.in",
        "!requirements-paddle-cu126.lock",
    }.issubset(dockerignore_lines):
        findings.append(
            Finding(
                "MCL010",
                "Docker build context must include both Paddle CUDA dependency files.",
                DOCKERIGNORE_PATH.as_posix(),
            )
        )

    dockerfile = (root / DOCKERFILE_PATH).read_text(encoding="utf-8")
    stage = _docker_stage(dockerfile)
    locked_install = """/opt/venv/bin/python -m pip install \\
        --index-url "${PYPI_INDEX_URL}" \\
        --no-deps \\
        --only-binary=:all: \\
        --require-hashes \\
        --requirement /tmp/requirements-paddle-cu126.lock"""
    required_stage_fragments = (
        "COPY requirements-paddle-cu126.lock /tmp/requirements-paddle-cu126.lock",
        locked_install,
        "/opt/venv/bin/python -m pip check",
        "/tmp/requirements-paddle-cu126.lock",
    )
    if stage is None or any(fragment not in stage for fragment in required_stage_fragments):
        findings.append(
            Finding(
                "MCL011",
                "The NVIDIA CUDA 12.6 dependency stage must consume the lock with "
                "no dependency resolution, binary-only artifacts, hash checking, and pip check.",
                DOCKERFILE_PATH.as_posix(),
            )
        )

    return findings


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Validate PaddlePaddle GPU 3.3.0's CUDA 12.6 dependency lock."
    )
    parser.add_argument("--root", required=True, type=Path, help="Repository root.")
    parser.add_argument("--json", action="store_true", help="Emit JSON findings.")
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    root = args.root.resolve()
    try:
        findings = validate(root)
    except (OSError, UnicodeError) as exc:
        print(f"Paddle CUDA dependency lock validation failed: {exc}", file=sys.stderr)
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
            "[PASS] Validated 15 exact, hash-locked PaddlePaddle GPU 3.3.0 "
            "CUDA 12.6 dependencies and their Docker install boundary."
        )
    return 1 if findings else 0


if __name__ == "__main__":
    raise SystemExit(main())
