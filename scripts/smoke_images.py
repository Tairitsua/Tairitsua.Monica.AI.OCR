#!/usr/bin/env python3
"""Build and exercise the complete local PaddleOCR CPU or NVIDIA image set.

This is the executable release-gate command referenced by ``monica.manifest.json``.
It starts every runtime through the repository's real Compose profiles, assigns
ephemeral host ports, and delegates protocol/result assertions to
``smoke_paddleocr.py``. This keeps the tested security, GPU, dependency, and
sidecar topology identical to the documented deployment contract.
"""

from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
from typing import Sequence
from uuid import uuid4


PROCESSOR_OCR = "paddle.pp-ocrv6"
PROCESSOR_STRUCTURE = "paddle.pp-structure-v3"
PROCESSOR_VL = "paddle.paddleocr-vl-1.6"

_STANDARD_COMPOSE_PROFILES = {
    (False, PROCESSOR_OCR): ("ocr-cpu", "pp-ocrv6-cpu", "PPOCRV6_CPU_HOST_PORT"),
    (True, PROCESSOR_OCR): ("ocr-gpu", "pp-ocrv6-nvidia", "PPOCRV6_GPU_HOST_PORT"),
    (False, PROCESSOR_STRUCTURE): (
        "structure-cpu",
        "pp-structure-v3-cpu",
        "PPSTRUCTURE_CPU_HOST_PORT",
    ),
    (True, PROCESSOR_STRUCTURE): (
        "structure-gpu",
        "pp-structure-v3-nvidia",
        "PPSTRUCTURE_GPU_HOST_PORT",
    ),
}
_VL_COMPOSE_PROFILE = "vl-gpu"
_VL_PIPELINE_SERVICE = "paddleocr-vl"
_VL_VLLM_SERVICE = "paddleocr-vl-vllm"
_VL_HOST_PORT_VARIABLE = "PADDLEOCR_VL_HOST_PORT"


class ImageSmokeFailure(RuntimeError):
    """Raised when image orchestration or a delegated smoke assertion fails."""


def run(
    arguments: Sequence[str],
    *,
    cwd: Path,
    timeout_seconds: float,
    capture_output: bool = False,
    environment: dict[str, str] | None = None,
) -> subprocess.CompletedProcess[str]:
    try:
        completed = subprocess.run(
            list(arguments),
            cwd=cwd,
            env=environment,
            check=False,
            text=True,
            capture_output=capture_output,
            timeout=timeout_seconds,
        )
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise ImageSmokeFailure(f"could not run {' '.join(arguments)}: {exc}") from exc
    if completed.returncode != 0:
        detail = ""
        if capture_output:
            detail = (completed.stderr or completed.stdout or "").strip()
        suffix = f": {detail}" if detail else ""
        raise ImageSmokeFailure(
            f"command failed ({completed.returncode}): {' '.join(arguments)}{suffix}"
        )
    return completed


def load_image_contract(root: Path) -> tuple[str, str, dict[str, str]]:
    try:
        manifest = json.loads((root / "monica.manifest.json").read_text(encoding="utf-8"))
        image = manifest["ociImages"][0]
        repository = str(image["repository"])
        version = str(manifest["version"])
        suffixes = {
            str(target["bakeTarget"]): str(target["tagSuffix"])
            for target in image["targets"]
        }
    except (OSError, KeyError, TypeError, ValueError, IndexError) as exc:
        raise ImageSmokeFailure(f"invalid OCI contract in monica.manifest.json: {exc}") from exc
    required = {
        "pp-ocrv6-cpu-amd64",
        "pp-ocrv6-nvidia-cu126-amd64",
        "pp-structure-v3-cpu-amd64",
        "pp-structure-v3-nvidia-cu126-amd64",
        "paddleocr-vl-1-6-nvidia-cu126-amd64",
        "paddleocr-vl-1-6-vllm-nvidia-cu128-amd64",
    }
    missing = required.difference(suffixes)
    if missing:
        raise ImageSmokeFailure("manifest lacks image targets: " + ", ".join(sorted(missing)))
    return repository, version, suffixes


def docker_output(root: Path, *arguments: str, timeout_seconds: float = 60) -> str:
    return run(
        ("docker", *arguments),
        cwd=root,
        timeout_seconds=timeout_seconds,
        capture_output=True,
    ).stdout.strip()


def container_endpoint(root: Path, container: str) -> str:
    port = docker_output(
        root,
        "inspect",
        "--format",
        '{{(index (index .NetworkSettings.Ports "8080/tcp") 0).HostPort}}',
        container,
    )
    if not port.isdigit():
        raise ImageSmokeFailure(
            f"Docker returned an invalid host port for {container!r}: {port!r}"
        )
    return f"http://127.0.0.1:{port}"


def compose_prefix(project_name: str, profile: str) -> tuple[str, ...]:
    return (
        "docker",
        "compose",
        "--project-name",
        project_name,
        "--profile",
        profile,
    )


def compose_environment(
    repository: str,
    version: str,
    host_port_variable: str,
) -> dict[str, str]:
    environment = os.environ.copy()
    environment["IMAGE_REPOSITORY"] = repository
    environment["RELEASE_VERSION"] = version
    environment[host_port_variable] = "0"
    return environment


def compose_up(
    root: Path,
    *,
    project_name: str,
    profile: str,
    environment: dict[str, str],
    timeout_seconds: int,
) -> None:
    run(
        (
            *compose_prefix(project_name, profile),
            "up",
            "--detach",
            "--no-build",
            "--pull",
            "never",
        ),
        cwd=root,
        environment=environment,
        timeout_seconds=timeout_seconds,
    )


def compose_service_id(
    root: Path,
    *,
    project_name: str,
    profile: str,
    service: str,
    environment: dict[str, str],
) -> str:
    output = run(
        (*compose_prefix(project_name, profile), "ps", "--quiet", service),
        cwd=root,
        environment=environment,
        timeout_seconds=60,
        capture_output=True,
    ).stdout.splitlines()
    containers = [value.strip() for value in output if value.strip()]
    if len(containers) != 1:
        raise ImageSmokeFailure(
            f"Compose service {service!r} produced {len(containers)} container IDs"
        )
    return containers[0]


def compose_logs(
    root: Path,
    *,
    project_name: str,
    profile: str,
    environment: dict[str, str],
) -> None:
    try:
        subprocess.run(
            [*compose_prefix(project_name, profile), "logs", "--no-color"],
            cwd=root,
            env=environment,
            check=False,
            text=True,
            timeout=120,
        )
    except (OSError, subprocess.TimeoutExpired):
        pass


def compose_down(
    root: Path,
    *,
    project_name: str,
    profile: str,
    environment: dict[str, str],
) -> None:
    try:
        subprocess.run(
            [
                *compose_prefix(project_name, profile),
                "down",
                "--remove-orphans",
                "--volumes",
            ],
            cwd=root,
            env=environment,
            check=False,
            text=True,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            timeout=180,
        )
    except (OSError, subprocess.TimeoutExpired):
        pass


def invoke_smoke(
    root: Path,
    *,
    endpoint: str,
    input_path: Path,
    processor: str,
    wait_seconds: int,
    request_timeout_seconds: int,
    gpu_container: str | None = None,
    vllm_container: str | None = None,
    require_live_progress: bool = False,
    cancel_after_pages: int | None = None,
) -> None:
    arguments = [
        sys.executable,
        str(root / "scripts" / "smoke_paddleocr.py"),
        "--endpoint",
        endpoint,
        "--input",
        str(input_path),
        "--processor",
        processor,
        "--confidence-threshold",
        "0.5",
        "--wait-seconds",
        str(wait_seconds),
        "--request-timeout-seconds",
        str(request_timeout_seconds),
    ]
    if gpu_container:
        arguments.extend(("--gpu-container", gpu_container))
    if vllm_container:
        arguments.extend(("--vllm-container", vllm_container))
    if require_live_progress:
        arguments.append("--require-live-progress")
    if cancel_after_pages is not None:
        arguments.extend(("--cancel-after-pages", str(cancel_after_pages)))
    run(arguments, cwd=root, timeout_seconds=request_timeout_seconds + wait_seconds + 60)


def generate_inputs(root: Path) -> tuple[Path, Path, Path, Path]:
    work = root / ".tmp" / "image-smoke"
    single = work / "ocr-smoke.bmp"
    four_pages = work / "ocr-smoke-4.pdf"
    ten_pages = work / "ocr-smoke-10.pdf"
    two_page_tiff = work / "ocr-smoke-2.tiff"
    for path, pages in (
        (single, 1),
        (four_pages, 4),
        (ten_pages, 10),
        (two_page_tiff, 2),
    ):
        arguments = [
            sys.executable,
            str(root / "scripts" / "generate_ocr_smoke_image.py"),
            "--output",
            str(path),
        ]
        if path.suffix in (".pdf", ".tif", ".tiff"):
            arguments.extend(("--pages", str(pages)))
        run(arguments, cwd=root, timeout_seconds=60)
    return single, four_pages, ten_pages, two_page_tiff


def build_images(root: Path, accelerator: str, targets: Sequence[str], timeout: int) -> None:
    environment = os.environ.copy()
    environment.setdefault("RELEASE_VERSION", load_image_contract(root)[1])
    try:
        completed = subprocess.run(
            [
                "docker",
                "buildx",
                "bake",
                "--file",
                "docker-bake.hcl",
                *targets,
                "--provenance=false",
                "--sbom=false",
                "--load",
            ],
            cwd=root,
            env=environment,
            check=False,
            text=True,
            timeout=timeout,
        )
    except (OSError, subprocess.TimeoutExpired) as exc:
        raise ImageSmokeFailure(f"could not build {accelerator} images: {exc}") from exc
    if completed.returncode != 0:
        raise ImageSmokeFailure(f"Docker Bake failed for {accelerator} images")


def exercise_standard_processor(
    root: Path,
    *,
    repository: str,
    version: str,
    processor: str,
    gpu: bool,
    single: Path,
    four_pages: Path,
    ten_pages: Path,
    two_page_tiff: Path,
    run_id: str,
) -> None:
    try:
        profile, service, port_variable = _STANDARD_COMPOSE_PROFILES[(gpu, processor)]
    except KeyError as exc:
        raise ImageSmokeFailure(
            f"no Compose smoke profile is declared for {processor!r} (gpu={gpu})"
        ) from exc
    project_name = f"monica-ocr-smoke-{run_id}-{profile}"
    environment = compose_environment(repository, version, port_variable)
    try:
        compose_up(
            root,
            project_name=project_name,
            profile=profile,
            environment=environment,
            timeout_seconds=180,
        )
        container = compose_service_id(
            root,
            project_name=project_name,
            profile=profile,
            service=service,
            environment=environment,
        )
        endpoint = container_endpoint(root, container)
        common = {"gpu_container": container} if gpu else {}
        if processor == PROCESSOR_OCR:
            invoke_smoke(
                root,
                endpoint=endpoint,
                input_path=single,
                processor=processor,
                wait_seconds=900,
                request_timeout_seconds=900,
                **common,
            )
            invoke_smoke(
                root,
                endpoint=endpoint,
                input_path=two_page_tiff,
                processor=processor,
                wait_seconds=900,
                request_timeout_seconds=1200,
                require_live_progress=True,
                **common,
            )
        else:
            invoke_smoke(
                root,
                endpoint=endpoint,
                input_path=four_pages,
                processor=processor,
                wait_seconds=900,
                request_timeout_seconds=1200,
                require_live_progress=True,
                **common,
            )
            invoke_smoke(
                root,
                endpoint=endpoint,
                input_path=ten_pages,
                processor=processor,
                wait_seconds=0,
                request_timeout_seconds=1200,
                cancel_after_pages=1,
                **common,
            )
    except Exception:
        compose_logs(
            root,
            project_name=project_name,
            profile=profile,
            environment=environment,
        )
        raise
    finally:
        compose_down(
            root,
            project_name=project_name,
            profile=profile,
            environment=environment,
        )


def exercise_vl(
    root: Path,
    *,
    repository: str,
    version: str,
    four_pages: Path,
    ten_pages: Path,
    run_id: str,
) -> None:
    project_name = f"monica-ocr-smoke-{run_id}-{_VL_COMPOSE_PROFILE}"
    environment = compose_environment(
        repository,
        version,
        _VL_HOST_PORT_VARIABLE,
    )
    try:
        compose_up(
            root,
            project_name=project_name,
            profile=_VL_COMPOSE_PROFILE,
            environment=environment,
            timeout_seconds=1500,
        )
        pipeline = compose_service_id(
            root,
            project_name=project_name,
            profile=_VL_COMPOSE_PROFILE,
            service=_VL_PIPELINE_SERVICE,
            environment=environment,
        )
        vllm = compose_service_id(
            root,
            project_name=project_name,
            profile=_VL_COMPOSE_PROFILE,
            service=_VL_VLLM_SERVICE,
            environment=environment,
        )
        endpoint = container_endpoint(root, pipeline)
        for input_path, cancel_after_pages in ((four_pages, None), (ten_pages, 1)):
            invoke_smoke(
                root,
                endpoint=endpoint,
                input_path=input_path,
                processor=PROCESSOR_VL,
                wait_seconds=1200 if cancel_after_pages is None else 0,
                request_timeout_seconds=2400,
                gpu_container=pipeline,
                vllm_container=vllm,
                require_live_progress=cancel_after_pages is None,
                cancel_after_pages=cancel_after_pages,
            )
    except Exception:
        compose_logs(
            root,
            project_name=project_name,
            profile=_VL_COMPOSE_PROFILE,
            environment=environment,
        )
        raise
    finally:
        compose_down(
            root,
            project_name=project_name,
            profile=_VL_COMPOSE_PROFILE,
            environment=environment,
        )


def parse_args(argv: Sequence[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--accelerator", required=True, choices=("cpu", "nvidia"))
    parser.add_argument(
        "--skip-build",
        action="store_true",
        help="Exercise already-built manifest-tagged images without invoking Docker Bake.",
    )
    parser.add_argument("--build-timeout-seconds", type=int, default=10800)
    return parser.parse_args(argv)


def main(argv: Sequence[str] | None = None) -> int:
    args = parse_args(argv)
    root = args.root.resolve()
    try:
        if args.build_timeout_seconds <= 0:
            raise ImageSmokeFailure("build timeout must be positive")
        run(("docker", "info"), cwd=root, timeout_seconds=60, capture_output=True)
        repository, version, _ = load_image_contract(root)
        if args.accelerator == "cpu":
            targets = ("pp-ocrv6-cpu-amd64", "pp-structure-v3-cpu-amd64")
        else:
            targets = (
                "pp-ocrv6-nvidia-cu126-amd64",
                "pp-structure-v3-nvidia-cu126-amd64",
                "paddleocr-vl-1-6-nvidia-cu126-amd64",
                "paddleocr-vl-1-6-vllm-nvidia-cu128-amd64",
            )
        if not args.skip_build:
            build_images(root, args.accelerator, targets, args.build_timeout_seconds)

        single, four_pages, ten_pages, two_page_tiff = generate_inputs(root)
        run_id = uuid4().hex[:10]
        gpu = args.accelerator == "nvidia"
        for processor in (PROCESSOR_OCR, PROCESSOR_STRUCTURE):
            exercise_standard_processor(
                root,
                repository=repository,
                version=version,
                processor=processor,
                gpu=gpu,
                single=single,
                four_pages=four_pages,
                ten_pages=ten_pages,
                two_page_tiff=two_page_tiff,
                run_id=run_id,
            )
        if gpu:
            exercise_vl(
                root,
                repository=repository,
                version=version,
                four_pages=four_pages,
                ten_pages=ten_pages,
                run_id=run_id,
            )
        print(f"PASS complete {args.accelerator} image smoke")
        return 0
    except ImageSmokeFailure as exc:
        print(f"FAIL {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
