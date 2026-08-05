from __future__ import annotations

import json
from pathlib import Path
import re
import unittest


ROOT = Path(__file__).resolve().parents[2]
CONTAINER = ROOT / "containers" / "paddleocr"


class ContainerContractTests(unittest.TestCase):
    def _text(self, relative_path: str) -> str:
        return (CONTAINER / relative_path).read_text(encoding="utf-8")

    def test_common_python_dependencies_are_exact_and_hash_locked(self) -> None:
        dockerfile = self._text("Dockerfile")
        bake = (ROOT / "docker-bake.hcl").read_text(encoding="utf-8")
        dockerignore = self._text(".dockerignore")
        requirements = self._text("requirements.txt")
        lock = self._text("requirements.lock")

        self.assertIn("!requirements.lock", dockerignore.splitlines())
        self.assertIn("COPY requirements.lock /tmp/requirements.lock", dockerfile)
        self.assertIn("--no-deps", dockerfile)
        self.assertIn("--require-hashes", dockerfile)
        self.assertIn("--requirement /tmp/requirements.lock", dockerfile)
        self.assertEqual(3, dockerfile.count('--index-url "${PYPI_INDEX_URL}"'))
        self.assertIn('variable "PYPI_INDEX_URL"', bake)
        self.assertIn("PYPI_INDEX_URL = PYPI_INDEX_URL", bake)
        self.assertIn("/opt/venv/bin/python -m pip check", dockerfile)
        self.assertNotIn("--requirement /tmp/requirements.txt", dockerfile)
        self.assertIn("paddleocr[doc-parser]==3.7.0", requirements)
        self.assertIn("paddlex[ocr,genai-client,serving]==3.7.0", requirements)
        self.assertIn("python-multipart==0.0.32", requirements)
        self.assertIn("networkx==3.4.2", requirements)
        self.assertIn("opt-einsum==3.3.0", requirements)
        self.assertIn("protobuf==7.35.1", requirements)
        self.assertRegex(lock, r"(?m)^paddleocr(?:\[[^]]+\])?==3\.7\.0\s")
        self.assertRegex(lock, r"(?m)^paddlex(?:\[[^]]+\])?==3\.7\.0\s")
        self.assertRegex(lock, r"(?m)^python-multipart==0\.0\.32\s")

        requirement_blocks: list[list[str]] = []
        current_block: list[str] = []
        for line in lock.splitlines():
            if line and not line[0].isspace() and not line.startswith("#"):
                if current_block:
                    requirement_blocks.append(current_block)
                current_block = [line]
            elif current_block:
                current_block.append(line)
        if current_block:
            requirement_blocks.append(current_block)

        self.assertGreater(len(requirement_blocks), 60)
        for block in requirement_blocks:
            with self.subTest(requirement=block[0]):
                self.assertIn("==", block[0])
                self.assertTrue(
                    any("--hash=sha256:" in line for line in block),
                    "every locked requirement must include a SHA-256 artifact hash",
                )

    def test_paddle_wheels_cannot_resolve_unlocked_transitive_dependencies(self) -> None:
        dockerfile = self._text("Dockerfile")

        self.assertEqual(
            2,
            dockerfile.count("pip install --no-deps --only-binary=:all:"),
        )
        self.assertIn(
            "/tmp/paddlepaddle-3.3.0-cp310-cp310-linux_x86_64.whl",
            dockerfile,
        )
        self.assertIn(
            "/tmp/paddlepaddle_gpu-3.3.0-cp310-cp310-linux_x86_64.whl",
            dockerfile,
        )
        self.assertEqual(2, dockerfile.count("sha256sum --check --strict"))

    def test_paddle_gpu_cuda_dependencies_are_exact_and_hash_locked(self) -> None:
        dockerfile = self._text("Dockerfile")
        dockerignore = self._text(".dockerignore")
        requirements = self._text("requirements-paddle-cu126.in")
        lock = self._text("requirements-paddle-cu126.lock")

        self.assertIn("!requirements-paddle-cu126.in", dockerignore.splitlines())
        self.assertIn("!requirements-paddle-cu126.lock", dockerignore.splitlines())
        self.assertIn(
            "COPY requirements-paddle-cu126.lock /tmp/requirements-paddle-cu126.lock",
            dockerfile,
        )
        self.assertIn("--requirement /tmp/requirements-paddle-cu126.lock", dockerfile)
        self.assertEqual(15, sum("==" in line for line in requirements.splitlines()))
        self.assertEqual(15, sum("==" in line for line in lock.splitlines()))
        self.assertEqual(23, lock.count("--hash=sha256:"))
        self.assertIn("nvidia-cudnn-cu12==9.5.1.17", requirements)
        self.assertIn("nvidia-cublas-cu12==12.6.4.1", requirements)
        self.assertIn("nvidia-nccl-cu12==2.25.1", requirements)

    def test_vllm_dependencies_are_target_locked_for_python_310_cuda_128(self) -> None:
        dockerfile = self._text("Dockerfile")
        dockerignore = self._text(".dockerignore")
        requirements = self._text("requirements-vllm-cu128.in")
        lock = self._text("requirements-vllm-cu128.lock")

        self.assertIn("!requirements-vllm-cu128.in", dockerignore.splitlines())
        self.assertIn("!requirements-vllm-cu128.lock", dockerignore.splitlines())
        self.assertIn("!verified_wheel_cache.py", dockerignore.splitlines())
        self.assertIn(
            "COPY requirements-vllm-cu128.lock /tmp/requirements-vllm-cu128.lock",
            dockerfile,
        )
        self.assertIn(
            "COPY verified_wheel_cache.py /usr/local/lib/monica-verified-wheel-cache.py",
            dockerfile,
        )
        self.assertIn("id=monica-ocr-vllm-wheels", dockerfile)
        self.assertIn("--install-lock /tmp/requirements-vllm-install.lock", dockerfile)
        self.assertIn("--requirement /tmp/requirements-vllm-install.lock", dockerfile)
        self.assertIn(
            "requirements-vllm-cu128.lock /usr/share/monica-ocr/provenance/requirements-vllm-cu128.lock",
            dockerfile,
        )
        self.assertIn("paddlex==3.7.0", requirements)
        self.assertIn("vllm==0.10.2", requirements)
        self.assertIn("torch==2.8.0", requirements)
        self.assertIn("transformers==4.57.6", requirements)
        self.assertIn(
            "flash_attn-2.8.2%2Bcu128torch2.8-cp310-cp310-linux_x86_64.whl",
            requirements,
        )
        self.assertRegex(lock, r"(?m)^paddlex==3\.7\.0\s")
        self.assertRegex(lock, r"(?m)^vllm==0\.10\.2\s")
        self.assertRegex(lock, r"(?m)^torch==2\.8\.0\s")
        self.assertRegex(lock, r"(?m)^transformers==4\.57\.6\s")

    def test_gateway_source_and_tests_are_build_gates_for_every_runtime(self) -> None:
        dockerfile = self._text("Dockerfile")
        dockerignore = self._text(".dockerignore")
        jobs = self._text("gateway/jobs.py")
        models = self._text("gateway/models.py")

        self.assertIn("!gateway/**", dockerignore.splitlines())
        self.assertIn("!tests/**", dockerignore.splitlines())
        self.assertIn("FROM dependencies-common AS gateway-tested-source", dockerfile)
        self.assertIn("COPY tests /workspace/tests", dockerfile)
        self.assertIn("python -m unittest discover -s tests -v", dockerfile)
        self.assertIn(
            "COPY --from=gateway-tested-source /workspace/gateway /app/gateway",
            dockerfile,
        )
        self.assertNotIn("from datetime import UTC", jobs)
        self.assertNotIn("StrEnum", models)
        self.assertIn("class JobState(str, Enum)", models)
        self.assertNotIn("OCR_PIPELINE_CONFIG", self._text("gateway/pipelines.py"))

    def test_manifest_declares_exact_six_layered_runtime_targets(self) -> None:
        manifest = json.loads(
            (ROOT / "monica.manifest.json").read_text(encoding="utf-8")
        )
        targets = manifest["ociImages"][0]["targets"]
        bake_targets = {target["bakeTarget"] for target in targets}

        self.assertEqual(
            {
                "pp-ocrv6-cpu-amd64",
                "pp-ocrv6-nvidia-cu126-amd64",
                "pp-structure-v3-cpu-amd64",
                "pp-structure-v3-nvidia-cu126-amd64",
                "paddleocr-vl-1-6-nvidia-cu126-amd64",
                "paddleocr-vl-1-6-vllm-nvidia-cu128-amd64",
            },
            bake_targets,
        )
        self.assertEqual(6, len(targets))
        self.assertTrue(all(target["platform"] == "linux/amd64" for target in targets))

        release_gates = manifest["ociImages"][0]["releaseGates"]
        self.assertEqual(
            "python scripts/smoke_images.py --root . --accelerator cpu",
            release_gates["cpuSmokeCommand"],
        )
        self.assertEqual(
            "python scripts/smoke_images.py --root . --accelerator nvidia",
            release_gates["nvidiaSmokeCommand"],
        )
        smoke_orchestrator = (ROOT / "scripts" / "smoke_images.py").read_text(
            encoding="utf-8"
        )
        for processor in (
            "paddle.pp-ocrv6",
            "paddle.pp-structure-v3",
            "paddle.paddleocr-vl-1.6",
        ):
            self.assertIn(processor, smoke_orchestrator)
        self.assertIn("--require-live-progress", smoke_orchestrator)
        self.assertIn("--cancel-after-pages", smoke_orchestrator)
        self.assertIn("--vllm-container", smoke_orchestrator)

        dockerfile = self._text("Dockerfile")
        for target in targets:
            self.assertIn(f"AS {target['stage']}", dockerfile)

    def test_async_gateway_has_bounded_jobs_progress_cancel_and_cleanup(self) -> None:
        app = self._text("gateway/app.py")
        jobs = self._text("gateway/jobs.py")

        self.assertIn('@app.post("/v1/jobs"', app)
        self.assertIn('@app.get("/v1/jobs/{job_id}"', app)
        self.assertIn('@app.get("/v1/jobs/{job_id}/result"', app)
        self.assertIn('@app.delete("/v1/jobs/{job_id}"', app)
        self.assertNotIn('@app.post("/ocr"', app)
        self.assertIn("UploadFile", app)
        self.assertIn("20 * 1024 * 1024", app)
        self.assertIn('OCR_MAX_PAGES", "10"', app)
        self.assertIn('OCR_QUEUE_CAPACITY", "4"', app)
        self.assertIn('OCR_RESULT_TTL_SECONDS", "900"', app)
        self.assertIn("self._queue: deque[str] = deque()", jobs)
        self.assertIn("self._queue_available = asyncio.Event()", jobs)
        self.assertIn("len(self._queue) >= self._queue_capacity", jobs)
        self.assertIn("self._queue.remove(job.id)", jobs)
        self.assertIn("self._maximum_retained_result_bytes", jobs)
        self.assertIn("self._maximum_terminal_jobs", jobs)
        self.assertIn("completed_pages = len(job.pages)", jobs)
        self.assertIn("if job.cancel_requested", jobs)
        self.assertIn("shutil.rmtree(job.temporary_directory", jobs)
        self.assertIn("paddleocr-job-worker", jobs)

    def test_gateway_options_are_typed_per_processor_and_forbid_unknown_fields(self) -> None:
        models = self._text("gateway/models.py")
        pipelines = self._text("gateway/pipelines.py")

        self.assertIn('ConfigDict(extra="forbid"', models)
        self.assertIn("class OcrOptions", models)
        self.assertIn("class StructureOptions", models)
        self.assertIn("class VlOptions", models)
        for processor in (
            "paddle.pp-ocrv6",
            "paddle.pp-structure-v3",
            "paddle.paddleocr-vl-1.6",
        ):
            self.assertIn(processor, pipelines)
        self.assertIn("predict_iter", pipelines)
        self.assertIn("PaddleOCR-VL-1.6-0.9B", pipelines)

    def test_gateway_returns_aligned_rasters_and_explicit_coordinate_extents(self) -> None:
        models = self._text("gateway/models.py")
        pipelines = self._text("gateway/pipelines.py")

        for field in (
            "input_width",
            "input_height",
            "coordinate_width",
            "coordinate_height",
            "aligned_page_image",
        ):
            self.assertIn(field, models)
        self.assertIn("output_img", pipelines)
        self.assertIn("authoritative for polygons", pipelines)

    def test_models_are_resolved_at_build_and_runtime_is_network_independent(self) -> None:
        dockerfile = self._text("Dockerfile")

        self.assertGreaterEqual(dockerfile.count("RUN --network=none"), 3)
        self.assertIn("COPY --from=models-pp-ocrv6", dockerfile)
        self.assertIn("COPY --from=models-pp-structure-v3", dockerfile)
        self.assertIn("COPY --from=models-paddleocr-vl-1-6", dockerfile)
        self.assertIn("official_models.get_model_path", dockerfile)
        runtime = dockerfile.split("FROM python-base AS runtime-gateway-base", 1)[1]
        self.assertNotIn("snapshot_download", runtime)
        self.assertNotIn(
            "urlretrieve",
            runtime.split(
                "FROM dependencies-vllm-cu128 AS runtime-paddleocr-vl-1-6-vllm-nvidia-cu128",
                1,
            )[0],
        )

    def test_model_archives_are_locked_before_safe_offline_staging(self) -> None:
        dockerfile = self._text("Dockerfile")
        dockerignore = self._text(".dockerignore")
        lock = json.loads(self._text("model-provenance.lock.json"))

        self.assertIn("!model-provenance.lock.json", dockerignore.splitlines())
        self.assertIn("!model_provenance.py", dockerignore.splitlines())
        self.assertEqual(19, len(lock["artifacts"]))
        self.assertEqual(
            "e0068ce0bfe75b2992e5b38d06a0393c70f887f7",
            lock["source"]["gitCommit"],
        )
        for artifact in lock["artifacts"].values():
            self.assertRegex(artifact["sha256"], r"^[0-9a-f]{64}$")
            self.assertRegex(artifact["modelCardRevision"], r"^[0-9a-f]{40}$")
            self.assertGreater(artifact["archiveSize"], 0)
        self.assertEqual(3, dockerfile.count("monica-model-provenance.py stage"))
        self.assertGreaterEqual(dockerfile.count("--network=none"), 3)
        self.assertNotIn("urlretrieve(os.environ['MODEL", dockerfile)

    def test_every_final_image_contains_licenses_and_model_provenance(self) -> None:
        dockerfile = self._text("Dockerfile")
        bake = (ROOT / "docker-bake.hcl").read_text(encoding="utf-8")

        self.assertNotIn("org.opencontainers.image.licenses=", dockerfile)
        self.assertIn('io.monica.licenses.path="/licenses"', dockerfile)
        self.assertIn("COPY licenses /licenses", dockerfile)
        self.assertIn("/usr/share/monica-ocr/provenance/model-provenance.lock.json", dockerfile)
        self.assertEqual(6, dockerfile.count("model-provenance.json /usr/share/monica-ocr/provenance/model-provenance.json"))
        self.assertNotIn("NVIDIA-NGC-DL-CONTAINER-LICENSE", dockerfile)
        self.assertIn('"type=provenance,mode=max"', bake)
        self.assertIn('"type=sbom"', bake)
        self.assertIn("io.monica.ocr.model-provenance", bake)

    def test_accelerator_dependencies_and_licenses_are_shared_before_model_layers(self) -> None:
        dockerfile = self._text("Dockerfile")
        cpu_base = dockerfile.split(
            "FROM runtime-gateway-base AS runtime-cpu-base", maxsplit=1
        )[1].split(
            "FROM runtime-gateway-base AS runtime-nvidia-cu126-base", maxsplit=1
        )[0]
        nvidia_base = dockerfile.split(
            "FROM runtime-gateway-base AS runtime-nvidia-cu126-base", maxsplit=1
        )[1].split("FROM runtime-cpu-base AS runtime-pp-ocrv6-cpu", maxsplit=1)[0]
        processor_layers = dockerfile.split(
            "FROM runtime-cpu-base AS runtime-pp-ocrv6-cpu", maxsplit=1
        )[1].split(
            "FROM dependencies-vllm-cu128 AS runtime-paddleocr-vl-1-6-vllm-nvidia-cu128",
            maxsplit=1,
        )[0]

        self.assertIn("COPY --from=dependencies-cpu /opt/venv /opt/venv", cpu_base)
        self.assertIn(
            "COPY --from=dependencies-cpu /opt/license-bundle/python /licenses/python",
            cpu_base,
        )
        self.assertIn(
            "COPY --from=dependencies-nvidia-cu126 /opt/venv /opt/venv",
            nvidia_base,
        )
        self.assertIn(
            "COPY --from=dependencies-nvidia-cu126 /opt/license-bundle/python /licenses/python",
            nvidia_base,
        )
        self.assertIn(
            "requirements-paddle-cu126.lock /usr/share/monica-ocr/provenance/requirements-paddle-cu126.lock",
            nvidia_base,
        )
        self.assertNotIn("/opt/license-bundle/python /licenses/python", processor_layers)
        self.assertEqual(
            3,
            dockerfile.count("/opt/license-bundle/python /licenses/python"),
            "CPU, NVIDIA, and the independently locked vLLM family each own one shared layer",
        )

    def test_paddle_gpu_build_and_runtime_are_fail_closed(self) -> None:
        dockerfile = self._text("Dockerfile")
        entrypoint = self._text("entrypoint.sh")
        gpu_dependencies = dockerfile.split(
            "FROM dependencies-common AS dependencies-nvidia-cu126", maxsplit=1
        )[1].split("FROM dependencies-cpu AS models-pp-ocrv6", maxsplit=1)[0]

        self.assertIn("version('paddlepaddle-gpu') == '3.3.0'", gpu_dependencies)
        self.assertIn("pip check", gpu_dependencies)
        self.assertNotIn("import paddle", gpu_dependencies)
        self.assertIn("paddle.is_compiled_with_cuda()", entrypoint)
        self.assertIn("paddle.device.cuda.device_count()", entrypoint)
        self.assertIn('paddle.device.set_device("gpu:0")', entrypoint)
        self.assertIn("paddle.CUDAPlace(0)", entrypoint)
        self.assertIn("PADDLE_PDX_DISABLE_DEVICE_FALLBACK=True", dockerfile)

    def test_vl_sidecar_uses_exact_upstream_supported_vllm_integration(self) -> None:
        dockerfile = self._text("Dockerfile")
        dockerignore = self._text(".dockerignore")
        entrypoint = self._text("vllm-entrypoint.sh")
        backend_config = self._text("paddleocr-vl-1.6-vllm.yaml")

        self.assertIn(
            "python:3.10.18-bookworm@sha256:"
            "796f651174d14a85df8186546af021cd11616473aef6e8de61c7beacb20d45fc",
            dockerfile,
        )
        self.assertIn("FROM vllm-python-base AS dependencies-vllm-cu128", dockerfile)
        self.assertIn("--requirement /tmp/requirements-vllm-install.lock", dockerfile)
        self.assertNotIn("vllm/vllm-openai", dockerfile)
        self.assertIn("runtime-paddleocr-vl-1-6-vllm-nvidia-cu128", dockerfile)
        self.assertIn('io.monica.ocr.cuda.version="12.8"', dockerfile)
        self.assertIn('io.monica.ocr.vllm.version="0.10.2"', dockerfile)
        self.assertIn(
            'ENTRYPOINT ["/usr/local/bin/paddleocr-vllm-entrypoint"]',
            dockerfile,
        )
        self.assertIn('exec paddlex_genai_server "$@"', entrypoint)
        self.assertIn("torch.cuda.is_available()", entrypoint)
        self.assertIn("torch.tensor([1.0], device=\"cuda:0\")", entrypoint)
        self.assertIn("groupadd --gid \"$APP_GID\" paddleocr-vllm", dockerfile)
        self.assertIn("--home-dir /tmp/vllm-home", dockerfile)
        self.assertIn("getent passwd \"$APP_UID\"", dockerfile)
        self.assertIn('install -d -m 0700 "$HOME" "$XDG_CACHE_HOME"', entrypoint)
        self.assertIn("PaddleOCR-VL-1.6-0.9B", dockerfile)
        self.assertNotIn("vllm.entrypoints.openai.api_server", dockerfile)
        self.assertNotIn("--gpu-memory-utilization", dockerfile)
        self.assertIn("!paddleocr-vl-1.6-vllm.yaml", dockerignore.splitlines())
        self.assertIn(
            "COPY paddleocr-vl-1.6-vllm.yaml /usr/share/monica-ocr/config/paddleocr-vl-1.6-vllm.yaml",
            dockerfile,
        )
        self.assertIn(
            '"--backend_config", "/usr/share/monica-ocr/config/paddleocr-vl-1.6-vllm.yaml"',
            dockerfile,
        )
        effective_lines = [
            line
            for line in backend_config.splitlines()
            if line.strip() and not line.lstrip().startswith("#")
        ]
        self.assertEqual(["gpu-memory-utilization: 0.7"], effective_lines)
        effective_config = "\n".join(effective_lines)
        self.assertNotIn("quantization", effective_config)
        self.assertNotIn("max-model-len", effective_config)
        self.assertNotIn("v0.11.1", dockerfile)

    def test_vl_pipeline_bypasses_host_proxy_for_its_internal_sidecar(self) -> None:
        dockerfile = self._text("Dockerfile")
        entrypoint = self._text("entrypoint.sh")
        compose = (ROOT / "compose.yaml").read_text(encoding="utf-8")
        vl_runtime = dockerfile.split(
            "FROM runtime-nvidia-cu126-base AS runtime-paddleocr-vl-1-6-nvidia-cu126",
            maxsplit=1,
        )[1].split(
            "FROM dependencies-vllm-cu128 AS runtime-paddleocr-vl-1-6-vllm-nvidia-cu128",
            maxsplit=1,
        )[0]

        bypass = "localhost,127.0.0.1,paddleocr-vl-vllm"
        self.assertIn(f"NO_PROXY={bypass}", vl_runtime)
        self.assertIn(f"no_proxy={bypass}", vl_runtime)
        self.assertIn(f"NO_PROXY: {bypass}", compose)
        self.assertIn(f"no_proxy: {bypass}", compose)
        self.assertIn('if [ "${OCR_PROCESSOR_ID:-}" = "paddle.paddleocr-vl-1.6" ]', entrypoint)
        self.assertIn('urlsplit(server)', entrypoint)
        self.assertIn('export NO_PROXY="${NO_PROXY:+$NO_PROXY,}$vlm_host"', entrypoint)
        self.assertIn('export no_proxy="${no_proxy:+$no_proxy,}$vlm_host"', entrypoint)

    def test_external_downloads_are_digest_or_sha256_verified(self) -> None:
        dockerfile = self._text("Dockerfile")

        image_arguments = re.findall(r"(?m)^ARG\s+\w+_IMAGE=([^\s]+)$", dockerfile)
        self.assertGreaterEqual(len(image_arguments), 2)
        for image in image_arguments:
            with self.subTest(image=image):
                self.assertRegex(image, r"@sha256:[0-9a-f]{64}$")
        self.assertGreaterEqual(dockerfile.count("sha256sum --check --strict"), 2)


if __name__ == "__main__":
    unittest.main()
