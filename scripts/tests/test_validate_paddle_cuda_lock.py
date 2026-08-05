from __future__ import annotations

import shutil
import tempfile
import unittest
from pathlib import Path

from scripts import validate_paddle_cuda_lock


ROOT = Path(__file__).resolve().parents[2]


class PaddleCudaLockValidationTests(unittest.TestCase):
    def _copy_contract(self, directory: str) -> Path:
        root = Path(directory)
        for relative_path in (
            validate_paddle_cuda_lock.INPUT_PATH,
            validate_paddle_cuda_lock.LOCK_PATH,
            validate_paddle_cuda_lock.DOCKERFILE_PATH,
            validate_paddle_cuda_lock.DOCKERIGNORE_PATH,
        ):
            destination = root / relative_path
            destination.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(ROOT / relative_path, destination)
        return root

    def test_checked_in_contract_has_exact_versions_hashes_and_install_boundary(self) -> None:
        self.assertEqual([], validate_paddle_cuda_lock.validate(ROOT))

        lock = (ROOT / validate_paddle_cuda_lock.LOCK_PATH).read_text(
            encoding="utf-8"
        )
        parsed = {
            requirement.name: requirement
            for requirement in (
                validate_paddle_cuda_lock.parse_locked_requirement(block)
                for block in validate_paddle_cuda_lock.requirement_blocks(lock)
            )
        }
        self.assertEqual(15, len(parsed))
        self.assertEqual(
            set(validate_paddle_cuda_lock.EXPECTED_VERSIONS),
            set(parsed),
        )
        for name, version in validate_paddle_cuda_lock.EXPECTED_VERSIONS.items():
            with self.subTest(name=name):
                self.assertEqual(version, parsed[name].version)
                self.assertEqual(
                    validate_paddle_cuda_lock.EXPECTED_HASHES[name],
                    parsed[name].hashes,
                )

    def test_non_exact_direct_requirement_is_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._copy_contract(directory)
            path = root / validate_paddle_cuda_lock.INPUT_PATH
            path.write_text(
                path.read_text(encoding="utf-8").replace(
                    "nvidia-cublas-cu12==12.6.4.1",
                    "nvidia-cublas-cu12>=12.6.4.1",
                ),
                encoding="utf-8",
            )

            codes = {
                finding.code for finding in validate_paddle_cuda_lock.validate(root)
            }

        self.assertIn("MCL002", codes)

    def test_changed_locked_version_and_hash_are_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._copy_contract(directory)
            path = root / validate_paddle_cuda_lock.LOCK_PATH
            text = path.read_text(encoding="utf-8")
            text = text.replace(
                "nvidia-cublas-cu12==12.6.4.1",
                "nvidia-cublas-cu12==12.6.4.2",
            ).replace(
                "08ed2686e9875d01b58e3cb379c6896df8e76c75e0d4a7f7dace3d7b6d9ef8eb",
                "0" * 64,
            )
            path.write_text(text, encoding="utf-8")

            codes = {
                finding.code for finding in validate_paddle_cuda_lock.validate(root)
            }

        self.assertIn("MCL004", codes)
        self.assertIn("MCL008", codes)
        self.assertIn("MCL009", codes)

    def test_missing_hash_is_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._copy_contract(directory)
            path = root / validate_paddle_cuda_lock.LOCK_PATH
            text = path.read_text(encoding="utf-8").replace(
                "    --hash=sha256:08ed2686e9875d01b58e3cb379c6896df8e76c75e0d4a7f7dace3d7b6d9ef8eb\n",
                "",
            )
            path.write_text(text, encoding="utf-8")

            codes = {
                finding.code for finding in validate_paddle_cuda_lock.validate(root)
            }

        self.assertIn("MCL009", codes)

    def test_docker_stage_cannot_disable_hash_enforcement(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._copy_contract(directory)
            path = root / validate_paddle_cuda_lock.DOCKERFILE_PATH
            dockerfile = path.read_text(encoding="utf-8")
            marker = "FROM dependencies-common AS dependencies-nvidia-cu126"
            prefix, nvidia_stages = dockerfile.split(marker, maxsplit=1)
            nvidia_stages = nvidia_stages.replace(
                "--require-hashes",
                "--hash-check-disabled",
                1,
            )
            path.write_text(prefix + marker + nvidia_stages, encoding="utf-8")

            codes = {
                finding.code for finding in validate_paddle_cuda_lock.validate(root)
            }

        self.assertIn("MCL011", codes)


if __name__ == "__main__":
    unittest.main()
