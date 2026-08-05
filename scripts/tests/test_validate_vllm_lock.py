from __future__ import annotations

import shutil
import tempfile
import unittest
import importlib.util
from pathlib import Path

from scripts import validate_vllm_lock


ROOT = Path(__file__).resolve().parents[2]
WHEEL_CACHE_PATH = ROOT / "containers" / "paddleocr" / "verified_wheel_cache.py"
WHEEL_CACHE_SPEC = importlib.util.spec_from_file_location(
    "verified_wheel_cache_contract",
    WHEEL_CACHE_PATH,
)
assert WHEEL_CACHE_SPEC is not None and WHEEL_CACHE_SPEC.loader is not None
verified_wheel_cache = importlib.util.module_from_spec(WHEEL_CACHE_SPEC)
WHEEL_CACHE_SPEC.loader.exec_module(verified_wheel_cache)


class VllmLockValidationTests(unittest.TestCase):
    def test_checked_in_lock_is_complete_exact_and_hash_locked(self) -> None:
        self.assertEqual([], validate_vllm_lock.validate(ROOT))

        lock = (
            ROOT / validate_vllm_lock.LOCK_PATH
        ).read_text(encoding="utf-8")
        parsed = {
            requirement.name: requirement
            for requirement in (
                validate_vllm_lock.parse_locked_requirement(block)
                for block in validate_vllm_lock.requirement_blocks(lock)
            )
        }
        self.assertEqual(validate_vllm_lock.EXPECTED_PACKAGE_COUNT, len(parsed))
        self.assertTrue(all(requirement.hashes for requirement in parsed.values()))
        for name, version in validate_vllm_lock.REQUIRED_PINS.items():
            with self.subTest(name=name):
                self.assertEqual(version, parsed[name].version)

        flash_attention = parsed["flash-attn"]
        self.assertEqual(validate_vllm_lock.FLASH_ATTENTION_URL, flash_attention.url)
        self.assertEqual(
            {validate_vllm_lock.FLASH_ATTENTION_SHA256},
            flash_attention.hashes,
        )
        self.assertEqual(
            validate_vllm_lock.FLASH_ATTENTION_URL,
            verified_wheel_cache.FLASH_ATTENTION_URL,
        )
        self.assertEqual(
            validate_vllm_lock.FLASH_ATTENTION_SHA256,
            verified_wheel_cache.FLASH_ATTENTION_SHA256,
        )
        self.assertEqual(253_529_692, verified_wheel_cache.FLASH_ATTENTION_SIZE)

    def test_unpinned_requirement_is_rejected(self) -> None:
        requirement = ["vllm>=0.10.2 \\", "    --hash=sha256:" + "1" * 64]
        with self.assertRaisesRegex(ValueError, "not an exact pin"):
            validate_vllm_lock.parse_locked_requirement(requirement)

    def test_requirement_without_hash_is_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            destination = root / "containers" / "paddleocr"
            destination.mkdir(parents=True)
            shutil.copy2(ROOT / validate_vllm_lock.INPUT_PATH, destination)
            lock_path = destination / validate_vllm_lock.LOCK_PATH.name
            lines = (ROOT / validate_vllm_lock.LOCK_PATH).read_text(
                encoding="utf-8"
            ).splitlines()
            output: list[str] = []
            in_paddlex = False
            for line in lines:
                if line.startswith("paddlex=="):
                    in_paddlex = True
                elif in_paddlex and line and not line[0].isspace() and not line.startswith("#"):
                    in_paddlex = False
                if in_paddlex and "--hash=sha256:" in line:
                    continue
                output.append(line)
            lock_path.write_text("\n".join(output) + "\n", encoding="utf-8")

            codes = {finding.code for finding in validate_vllm_lock.validate(root)}
            self.assertIn("MVL007", codes)

    def test_wrong_python_abi_flash_attention_wheel_is_rejected(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            destination = root / "containers" / "paddleocr"
            destination.mkdir(parents=True)
            shutil.copy2(ROOT / validate_vllm_lock.INPUT_PATH, destination)
            lock = (ROOT / validate_vllm_lock.LOCK_PATH).read_text(
                encoding="utf-8"
            ).replace("cp310-cp310", "cp311-cp311")
            (destination / validate_vllm_lock.LOCK_PATH.name).write_text(
                lock, encoding="utf-8"
            )

            codes = {finding.code for finding in validate_vllm_lock.validate(root)}
            self.assertIn("MVL012", codes)


if __name__ == "__main__":
    unittest.main()
