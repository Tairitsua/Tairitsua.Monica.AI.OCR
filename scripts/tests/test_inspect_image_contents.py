from __future__ import annotations

import hashlib
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from scripts import inspect_image_contents


class ImageContentInspectionTests(unittest.TestCase):
    def _root(self, directory: str, target: str = "pp-ocrv6-cpu-amd64") -> Path:
        root = Path(directory)
        lock = root / "containers" / "paddleocr" / "model-provenance.lock.json"
        lock.parent.mkdir(parents=True)
        lock.write_text("{}\n", encoding="utf-8")
        (lock.parent / "requirements-vllm-cu128.lock").write_text(
            "vllm-lock\n", encoding="utf-8"
        )
        (lock.parent / "requirements-paddle-cu126.lock").write_text(
            "paddle-cuda-lock\n", encoding="utf-8"
        )
        (lock.parent / "paddleocr-vl-1.6-vllm.yaml").write_text(
            "gpu-memory-utilization: 0.7\n", encoding="utf-8"
        )
        (root / "monica.manifest.json").write_text(
            json.dumps(
                {
                    "version": "0.1.0-alpha.1",
                    "ociImages": [
                        {
                            "repository": "example/ocr",
                            "targets": [
                                {
                                    "bakeTarget": target,
                                    "tagSuffix": target,
                                }
                            ],
                        }
                    ],
                }
            ),
            encoding="utf-8",
        )
        return root

    def test_complete_probe_passes(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory)
            lock_sha = hashlib.sha256(b"{}\n").hexdigest()
            probe = {
                "lockSha256": lock_sha,
                "receipt": {"lockSha256": lock_sha, "modelSet": "pp-ocrv6"},
                "licenseFiles": [
                    "Apache-2.0.txt",
                    "Python-3.10.18-LICENSE.txt",
                    "README.md",
                    "THIRD-PARTY-NOTICES.md",
                    "Tairitsua.Monica.AI.OCR-MIT.txt",
                    "debian-packages.tsv",
                    "python/python-distributions.json",
                ],
                "pythonInventory": {
                    "schemaVersion": 1,
                    "distributions": [
                        {"name": "paddleocr", "missingDeclaredLicenseFiles": []}
                    ],
                },
                "runtimeManifestExists": True,
                "runtimeUser": "paddleocr",
            }
            with patch.object(inspect_image_contents, "_probe", return_value=probe):
                findings = inspect_image_contents.validate(root)

        self.assertEqual([], findings)

    def test_vllm_probe_requires_the_audited_dependency_stack(self) -> None:
        target = "paddleocr-vl-1-6-vllm-nvidia-cu128-amd64"
        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory, target)
            lock_sha = hashlib.sha256(b"{}\n").hexdigest()
            probe = {
                "lockSha256": lock_sha,
                "receipt": {
                    "lockSha256": lock_sha,
                    "modelSet": "paddleocr-vl-1.6",
                },
                "licenseFiles": [
                    "Apache-2.0.txt",
                    "Python-3.10.18-LICENSE.txt",
                    "README.md",
                    "THIRD-PARTY-NOTICES.md",
                    "Tairitsua.Monica.AI.OCR-MIT.txt",
                    "debian-packages.tsv",
                    "python/python-distributions.json",
                ],
                "pythonInventory": {
                    "schemaVersion": 1,
                    "distributions": [
                        {
                            "name": name,
                            "version": version,
                            "missingDeclaredLicenseFiles": [],
                        }
                        for name, version in inspect_image_contents._VLLM_DISTRIBUTIONS.items()
                    ],
                },
                "runtimeManifestExists": True,
                "runtimeUser": "paddleocr-vllm",
                "vllmLockSha256": hashlib.sha256(b"vllm-lock\n").hexdigest(),
                "vllmBackendConfigSha256": hashlib.sha256(
                    b"gpu-memory-utilization: 0.7\n"
                ).hexdigest(),
            }
            with patch.object(inspect_image_contents, "_probe", return_value=probe):
                complete = inspect_image_contents.validate(root)

            probe["pythonInventory"]["distributions"][0]["version"] = "0.0.0"
            with patch.object(inspect_image_contents, "_probe", return_value=probe):
                mismatched = inspect_image_contents.validate(root)

            probe["pythonInventory"]["distributions"][0]["version"] = (
                inspect_image_contents._VLLM_DISTRIBUTIONS["flash-attn"]
            )
            probe["vllmLockSha256"] = "0" * 64
            with patch.object(inspect_image_contents, "_probe", return_value=probe):
                wrong_lock = inspect_image_contents.validate(root)

            probe["vllmLockSha256"] = hashlib.sha256(b"vllm-lock\n").hexdigest()
            probe["vllmBackendConfigSha256"] = "0" * 64
            with patch.object(inspect_image_contents, "_probe", return_value=probe):
                wrong_backend_config = inspect_image_contents.validate(root)

        self.assertEqual([], complete)
        self.assertIn("MTC010", {finding.code for finding in mismatched})
        self.assertIn("MTC011", {finding.code for finding in wrong_lock})
        self.assertIn(
            "MTC015", {finding.code for finding in wrong_backend_config}
        )

    def test_paddle_nvidia_probe_requires_the_embedded_cuda_lock(self) -> None:
        target = "pp-ocrv6-nvidia-cu126-amd64"
        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory, target)
            lock_sha = hashlib.sha256(b"{}\n").hexdigest()
            paddle_cuda_sha = hashlib.sha256(b"paddle-cuda-lock\n").hexdigest()
            probe = {
                "lockSha256": lock_sha,
                "receipt": {"lockSha256": lock_sha, "modelSet": "pp-ocrv6"},
                "licenseFiles": [
                    "Apache-2.0.txt",
                    "Python-3.10.18-LICENSE.txt",
                    "README.md",
                    "THIRD-PARTY-NOTICES.md",
                    "Tairitsua.Monica.AI.OCR-MIT.txt",
                    "debian-packages.tsv",
                    "python/python-distributions.json",
                ],
                "pythonInventory": {
                    "schemaVersion": 1,
                    "distributions": [
                        {"name": "paddleocr", "missingDeclaredLicenseFiles": []}
                    ],
                },
                "runtimeManifestExists": True,
                "runtimeUser": "paddleocr",
                "paddleCudaLockSha256": paddle_cuda_sha,
            }
            with patch.object(inspect_image_contents, "_probe", return_value=probe):
                complete = inspect_image_contents.validate(root)

            probe["paddleCudaLockSha256"] = "0" * 64
            with patch.object(inspect_image_contents, "_probe", return_value=probe):
                wrong_lock = inspect_image_contents.validate(root)

        self.assertEqual([], complete)
        self.assertIn("MTC013", {finding.code for finding in wrong_lock})

    def test_missing_declared_python_license_file_fails(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory)
            lock_sha = hashlib.sha256(b"{}\n").hexdigest()
            probe = {
                "lockSha256": lock_sha,
                "receipt": {"lockSha256": lock_sha, "modelSet": "pp-ocrv6"},
                "licenseFiles": [
                    "Apache-2.0.txt",
                    "Python-3.10.18-LICENSE.txt",
                    "README.md",
                    "THIRD-PARTY-NOTICES.md",
                    "Tairitsua.Monica.AI.OCR-MIT.txt",
                    "debian-packages.tsv",
                    "python/python-distributions.json",
                ],
                "pythonInventory": {
                    "schemaVersion": 1,
                    "distributions": [
                        {
                            "name": "paddleocr",
                            "missingDeclaredLicenseFiles": ["LICENSE"],
                        }
                    ],
                },
                "runtimeManifestExists": True,
                "runtimeUser": "paddleocr",
            }
            with patch.object(inspect_image_contents, "_probe", return_value=probe):
                findings = inspect_image_contents.validate(root)

        self.assertIn("MTC012", {finding.code for finding in findings})

    def test_legacy_inventory_without_license_completeness_field_fails(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory)
            lock_sha = hashlib.sha256(b"{}\n").hexdigest()
            probe = {
                "lockSha256": lock_sha,
                "receipt": {"lockSha256": lock_sha, "modelSet": "pp-ocrv6"},
                "licenseFiles": [
                    "Apache-2.0.txt",
                    "Python-3.10.18-LICENSE.txt",
                    "README.md",
                    "THIRD-PARTY-NOTICES.md",
                    "Tairitsua.Monica.AI.OCR-MIT.txt",
                    "debian-packages.tsv",
                    "python/python-distributions.json",
                ],
                "pythonInventory": {
                    "schemaVersion": 1,
                    "distributions": [{"name": "paddleocr"}],
                },
                "runtimeManifestExists": True,
                "runtimeUser": "paddleocr",
            }
            with patch.object(inspect_image_contents, "_probe", return_value=probe):
                findings = inspect_image_contents.validate(root)

        self.assertIn("MTC012", {finding.code for finding in findings})

    def test_tampered_lock_and_missing_bundle_fail(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = self._root(directory)
            probe = {
                "lockSha256": "0" * 64,
                "receipt": {"lockSha256": "1" * 64, "modelSet": "wrong"},
                "licenseFiles": [],
                "pythonInventory": {},
                "runtimeManifestExists": False,
                "runtimeUser": "paddleocr",
            }
            with patch.object(inspect_image_contents, "_probe", return_value=probe):
                findings = inspect_image_contents.validate(root)

        self.assertEqual(
            {"MTC002", "MTC004", "MTC005", "MTC006", "MTC008", "MTC009"},
            {finding.code for finding in findings},
        )


if __name__ == "__main__":
    unittest.main()
