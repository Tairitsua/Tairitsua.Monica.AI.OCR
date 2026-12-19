from __future__ import annotations

import json
from pathlib import Path
import re
import unittest


ROOT = Path(__file__).resolve().parents[2]
PACKAGE_VERSION = json.loads((ROOT / "monica.manifest.json").read_text(encoding="utf-8"))["version"]
WORKFLOW_DIRECTORY = ROOT / ".github" / "workflows"
ACTION_REFERENCE = re.compile(r"^\s*-\s+uses:\s+([^@\s]+)@([^\s#]+)", re.MULTILINE)
FULL_COMMIT = re.compile(r"[0-9a-f]{40}")
PINNED_ACTIONS = {
    "actions/checkout": "3d3c42e5aac5ba805825da76410c181273ba90b1",
    "actions/setup-python": "5fda3b95a4ea91299a34e894583c3862153e4b97",
    "actions/setup-dotnet": "a98b56852c35b8e3190ac28c8c2271da59106c68",
    "actions/upload-artifact": "043fb46d1a93c77aae656e7c1c64a875d1fc6a0a",
    "docker/setup-buildx-action": "bb05f3f5519dd87d3ba754cc423b652a5edd6d2c",
    "docker/login-action": "dbcb813823bdd20940b903addbd779551569679f",
    "NuGet/login": "8d196754b4036150537f80ac539e15c2f1028841",
}
PROCESSORS = {
    "paddle.pp-ocrv6",
    "paddle.pp-structure-v3",
    "paddle.paddleocr-vl-1.6",
}


class ReleaseWorkflowContractTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.manifest = json.loads(
            (ROOT / "monica.manifest.json").read_text(encoding="utf-8")
        )
        cls.targets = {
            target["bakeTarget"]
            for image in cls.manifest["ociImages"]
            for target in image["targets"]
        }

    def _workflow(self, name: str) -> str:
        return (WORKFLOW_DIRECTORY / name).read_text(encoding="utf-8")

    def test_all_actions_are_pinned_to_exact_commit_shas(self) -> None:
        for workflow in sorted(WORKFLOW_DIRECTORY.glob("*.yml")):
            content = workflow.read_text(encoding="utf-8")
            references = ACTION_REFERENCE.findall(content)
            self.assertTrue(references, f"{workflow.name} must use at least one action")
            for action, reference in references:
                with self.subTest(workflow=workflow.name, action=action):
                    self.assertRegex(reference, FULL_COMMIT)
                    self.assertEqual(40, len(reference))
                    self.assertEqual(PINNED_ACTIONS[action], reference)

    def test_every_workflow_uses_the_exact_repository_dotnet_sdk(self) -> None:
        global_json = json.loads((ROOT / "global.json").read_text(encoding="utf-8"))

        self.assertEqual(
            {
                "version": "10.0.401",
                "rollForward": "disable",
                "allowPrerelease": False,
            },
            global_json["sdk"],
        )
        for workflow in sorted(WORKFLOW_DIRECTORY.glob("*.yml")):
            with self.subTest(workflow=workflow.name):
                content = workflow.read_text(encoding="utf-8")
                self.assertIn("global-json-file: global.json", content)
                self.assertNotIn("dotnet-version:", content)

    def test_ci_uses_only_locked_nuget_and_package_consumers(self) -> None:
        ci = self._workflow("ci.yml")

        self.assertIn("dotnet restore Tairitsua.Monica.AI.OCR.slnx --locked-mode", ci)
        self.assertIn("scripts/verify_package_consumers.py", ci)
        self.assertIn("scripts/inspect_packages.py", ci)
        self.assertIn("Pack all three public packages", ci)
        self.assertNotIn("MonicaSourceRoot", ci)
        self.assertNotIn("ProjectReference", ci)

    def test_ci_requires_the_complete_promoted_exact_paddlex_fixture_set(self) -> None:
        ci = self._workflow("ci.yml")

        self.assertIn("python scripts/promote_paddlex_fixtures.py validate", ci)
        self.assertIn(
            "tests/Test.Tairitsua.Monica.AI.OCR.PaddleOCR/Fixtures/Exact",
            ci,
        )
        fixture_validation = ci[
            ci.index("python scripts/promote_paddlex_fixtures.py validate") :
            ci.index("python -m unittest discover")
        ]
        self.assertIn("--root .", fixture_validation)
        self.assertNotIn("--artifacts", fixture_validation)
        self.assertLess(
            ci.index("python scripts/promote_paddlex_fixtures.py validate"),
            ci.index("Pack all three public packages"),
        )

    def test_every_image_workflow_validates_the_paddle_cuda_lock(self) -> None:
        for name in ("ci.yml", "gpu-smoke.yml", "publish.yml"):
            with self.subTest(workflow=name):
                self.assertIn(
                    "python scripts/validate_paddle_cuda_lock.py --root .",
                    self._workflow(name),
                )

    def test_ci_runs_exact_playwright_workbench_gate(self) -> None:
        ci = self._workflow("ci.yml")

        self.assertIn("runs-on: ubuntu-24.04", ci.split("dotnet-and-contracts:", 1)[1].split("cpu-image-smoke:", 1)[0])
        self.assertIn('"playwright==1.58.0"', ci)
        self.assertIn("python -m playwright install --with-deps chromium", ci)
        self.assertIn("python scripts/browser_workbench.py", ci)
        self.assertIn("--package-artifacts artifacts", ci)
        self.assertIn(f"--package-version {PACKAGE_VERSION}", ci)
        self.assertIn("--artifacts .tmp/browser-workbench/ci", ci)
        self.assertLess(
            ci.index("Pack all three public packages"),
            ci.index("Test the packaged OCR workbench"),
        )

    def test_cpu_ci_builds_and_executes_both_cpu_processors(self) -> None:
        ci = self._workflow("ci.yml")

        for target in (
            "pp-ocrv6-cpu-amd64",
            "pp-structure-v3-cpu-amd64",
        ):
            self.assertIn(target, ci)
        self.assertIn("--processor paddle.pp-ocrv6", ci)
        self.assertIn("--processor paddle.pp-structure-v3", ci)
        self.assertIn("ocr-smoke-2.tiff", ci)
        self.assertIn("--require-live-progress", ci)
        self.assertIn("--cancel-after-pages 1", ci)

    def test_gpu_workflow_exercises_every_nvidia_target_and_proves_cuda(self) -> None:
        gpu = self._workflow("gpu-smoke.yml")
        nvidia_targets = {
            target["bakeTarget"]
            for image in self.manifest["ociImages"]
            for target in image["targets"]
            if target["accelerator"] == "nvidia"
        }

        self.assertEqual(4, len(nvidia_targets))
        for target in nvidia_targets:
            self.assertIn(target, gpu)
        for processor in PROCESSORS:
            self.assertIn(f"--processor {processor}", gpu)
        self.assertIn("--gpu-container", gpu)
        self.assertIn("--vllm-container", gpu)
        self.assertIn("nvidia-smi", gpu)
        self.assertIn("--require-live-progress", gpu)
        self.assertIn("--cancel-after-pages 1", gpu)
        self.assertIn("ocr-smoke-2.tiff", gpu)
        self.assertIn("vllm-nvidia-cu128-amd64", gpu)
        self.assertNotIn("vllm-nvidia-cu129-amd64", gpu)

    def test_live_images_are_mapped_through_the_packed_public_connector(self) -> None:
        ci = self._workflow("ci.yml")
        gpu = self._workflow("gpu-smoke.yml")
        publish = self._workflow("publish.yml")

        self.assertEqual(2, ci.count("python scripts/verify_live_provider.py"))
        self.assertEqual(3, gpu.count("python scripts/verify_live_provider.py"))
        self.assertEqual(5, publish.count("python scripts/verify_live_provider.py"))
        for content in (ci, gpu):
            self.assertIn("Pack the live connector and its core dependency", content)
            self.assertIn("Tairitsua.Monica.AI.OCR.PaddleOCR.csproj --locked-mode", content)
            self.assertIn("--artifacts artifacts", content)
            self.assertIn("--expected-pages", content)
        for processor in PROCESSORS:
            combined = ci + gpu
            self.assertIn(f"--processor {processor}", combined)
        self.assertIn("live-provider-captures/ci-cpu", ci)
        self.assertIn("live-provider-captures/gpu", gpu)
        self.assertEqual(
            5,
            publish.count(
                '--root . --artifacts artifacts --package-version "$RELEASE_VERSION"'
            ),
        )
        self.assertEqual(2, publish.count("live-provider-captures/release/cpu"))
        self.assertEqual(3, publish.count("live-provider-captures/release/gpu"))
        self.assertIn(".tmp/live-provider-captures/release", publish)

    def test_gpu_and_release_workflows_serialize_the_nvidia_runner(self) -> None:
        for name in ("gpu-smoke.yml", "publish.yml"):
            content = self._workflow(name)
            self.assertIn("group: monica-ai-ocr-nvidia-runner", content)
            self.assertIn("cancel-in-progress: false", content)
            self.assertIn("runs-on: [self-hosted, linux, x64, nvidia]", content)
            self.assertIn("--publish 127.0.0.1::8080", content)
            self.assertNotIn("--publish 127.0.0.1:8080:8080", content)

    def test_release_tests_locally_then_exports_attested_images(self) -> None:
        publish = self._workflow("publish.yml")

        self.assertIn("environment: release", publish)
        self.assertEqual(2, publish.count("docker buildx bake"))
        self.assertIn("--metadata-file .tmp/release-image-metadata.json", publish)
        self.assertIn("--metadata-file .tmp/release-attested-metadata.json", publish)
        self.assertIn("--load", publish)
        self.assertIn("--push", publish)
        self.assertNotIn("docker push", publish)
        self.assertNotIn("push_and_verify", publish)
        self.assertIn("Verify tested local image identities are unchanged", publish)
        self.assertIn("--build-metadata .tmp/release-image-metadata.json", publish)
        self.assertIn("--remote", publish)
        self.assertIn("SPDX SBOM and SLSA provenance attestation", publish)

        for target in self.targets:
            self.assertIn(target, publish)
        self.assertEqual(6, len(self.targets))
        self.assertIn("ocr-smoke-2.tiff", publish)

    def test_local_image_loads_disable_registry_only_attestations(self) -> None:
        for name in ("ci.yml", "gpu-smoke.yml", "publish.yml"):
            with self.subTest(workflow=name):
                content = self._workflow(name)
                load = content.index("--load")
                local_export = content[max(0, load - 300) : load]
                self.assertIn("--provenance=false", local_export)
                self.assertIn("--sbom=false", local_export)

        publish = self._workflow("publish.yml")
        remote_export = publish[publish.index("Export the verified image graph") :]
        self.assertIn("--push", remote_export)
        self.assertNotIn("--provenance=false", remote_export)
        self.assertNotIn("--sbom=false", remote_export)

    def test_release_refuses_existing_ghcr_and_nuget_identities(self) -> None:
        publish = self._workflow("publish.yml")

        self.assertIn("packages/container/", publish)
        self.assertIn("GHCR_TOKEN", publish)
        self.assertIn("existing_image_tags", publish)
        self.assertIn("target['tagSuffix']", publish)
        self.assertIn("v3-flatcontainer", publish)
        self.assertNotIn("--skip-duplicate", publish)

    def test_every_image_is_strictly_inspected_with_revision_and_creation(self) -> None:
        for name in ("ci.yml", "gpu-smoke.yml", "publish.yml"):
            content = self._workflow(name)
            self.assertIn("--expected-revision", content)
            self.assertIn("--expected-created", content)

        combined = "\n".join(
            self._workflow(name) for name in ("ci.yml", "gpu-smoke.yml")
        )
        for target in self.targets:
            self.assertIn(f"--target {target}", combined)

    def test_compose_profiles_match_processors_ports_and_hardening(self) -> None:
        compose = (ROOT / "compose.yaml").read_text(encoding="utf-8")

        for profile in (
            "ocr-cpu",
            "ocr-gpu",
            "structure-cpu",
            "structure-gpu",
            "vl-gpu",
        ):
            self.assertIn(f"profiles: [{profile}]", compose)
        for port in ("8080", "8081", "8082", "8083", "8084"):
            self.assertRegex(compose, rf"127\.0\.0\.1:.*{port}.*:8080")
        self.assertIn("read_only: true", compose)
        self.assertIn("no-new-privileges:true", compose)
        self.assertIn("cap_drop:", compose)
        self.assertIn("pids_limit: 512", compose)
        self.assertIn("condition: service_healthy", compose)
        self.assertIn("PaddleOCR-VL-1.6-0.9B", compose)
        self.assertIn("vllm-nvidia-cu128-amd64", compose)
        self.assertIn("/tmp:rw,exec,nosuid,nodev,size=4294967296", compose)
        self.assertIn("/tmp:rw,noexec,nosuid,nodev,size=536870912", compose)
        self.assertEqual(
            6,
            compose.count(
                "${IMAGE_REPOSITORY:-ghcr.io/tairitsua/monica-ai-ocr-paddleocr}"
            ),
        )
        self.assertEqual(6, compose.count(f"${{RELEASE_VERSION:-{PACKAGE_VERSION}}}"))

    def test_canonical_image_smoke_executes_every_real_compose_profile(self) -> None:
        smoke = (ROOT / "scripts" / "smoke_images.py").read_text(encoding="utf-8")

        for profile in (
            "ocr-cpu",
            "ocr-gpu",
            "structure-cpu",
            "structure-gpu",
            "vl-gpu",
        ):
            self.assertIn(f'"{profile}"', smoke)
        for service in (
            "pp-ocrv6-cpu",
            "pp-ocrv6-nvidia",
            "pp-structure-v3-cpu",
            "pp-structure-v3-nvidia",
            "paddleocr-vl",
            "paddleocr-vl-vllm",
        ):
            self.assertIn(f'"{service}"', smoke)
        self.assertIn('"compose"', smoke)
        self.assertIn('environment[host_port_variable] = "0"', smoke)
        self.assertIn('"--pull",', smoke)
        self.assertIn('"never",', smoke)
        self.assertIn('"--provenance=false",', smoke)
        self.assertIn('"--sbom=false",', smoke)
        self.assertNotIn("PADDLE_RUNTIME_ARGUMENTS", smoke)
        self.assertNotIn('("docker", "run"', smoke)

    def test_runtime_tmpfs_mounts_do_not_hide_baked_model_assets(self) -> None:
        delivery_files = [
            (ROOT / "compose.yaml").read_text(encoding="utf-8"),
            *(self._workflow(name) for name in ("ci.yml", "gpu-smoke.yml", "publish.yml")),
        ]

        forbidden_mount = "/home/paddleocr/.paddlex:rw"
        writable_subdirectories = (
            "/home/paddleocr/.paddlex/locks:rw",
            "/home/paddleocr/.paddlex/temp:rw",
            "/home/paddleocr/.paddlex/func_ret:rw",
        )
        for content in delivery_files:
            self.assertNotIn(forbidden_mount, content)
            for subdirectory in writable_subdirectories:
                self.assertIn(subdirectory, content)

    def test_vllm_tmpfs_is_executable_only_in_the_isolated_sidecar(self) -> None:
        compose = (ROOT / "compose.yaml").read_text(encoding="utf-8")
        gpu = self._workflow("gpu-smoke.yml")
        publish = self._workflow("publish.yml")
        executable_tmpfs = "/tmp:rw,exec,nosuid,nodev,size=4294967296"

        self.assertEqual(1, compose.count(executable_tmpfs))
        self.assertEqual(1, gpu.count(executable_tmpfs))
        self.assertEqual(1, publish.count(executable_tmpfs))

        for content in (compose, gpu, publish):
            self.assertIn(
                "/tmp:rw,noexec,nosuid,nodev,size=536870912",
                content,
            )


if __name__ == "__main__":
    unittest.main()
