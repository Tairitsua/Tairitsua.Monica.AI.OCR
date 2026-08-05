from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, patch


ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "containers" / "paddleocr"))

from license_inventory import collect  # noqa: E402


class LicenseInventoryTests(unittest.TestCase):
    @staticmethod
    def _distribution(name: str, version: str) -> Mock:
        metadata = Mock()
        metadata.get.side_effect = lambda key, default=None: {
            "Name": name,
            "License-Expression": "MIT",
            "License": None,
        }.get(key, default)
        metadata.get_all.return_value = []
        return Mock(metadata=metadata, version=version, files=[])

    def test_inventory_is_deterministic_and_records_distributions(self) -> None:
        distributions = [
            self._distribution("Zulu", "2.0.0"),
            self._distribution("Alpha", "1.0.0"),
        ]
        with tempfile.TemporaryDirectory() as directory:
            destination = Path(directory) / "licenses"
            with patch(
                "license_inventory.importlib.metadata.distributions",
                return_value=distributions,
            ):
                collect(destination, {"alpha", "zulu"})
                first = (destination / "python-distributions.json").read_bytes()
                document = json.loads(first)

                collect(destination, {"alpha", "zulu"})
                second = (destination / "python-distributions.json").read_bytes()

            self.assertEqual(first, second)
            self.assertEqual(1, document["schemaVersion"])
            self.assertEqual(
                ["Alpha", "Zulu"],
                [item["name"] for item in document["distributions"]],
            )
            self.assertTrue(
                all(
                    item["missingDeclaredLicenseFiles"] == []
                    for item in document["distributions"]
                )
            )

    def test_missing_required_distribution_fails_closed(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaisesRegex(RuntimeError, "Required Python distributions"):
                collect(Path(directory), {"package-that-cannot-exist-12345"})

    def test_unlocatable_declared_license_file_fails_closed(self) -> None:
        metadata = Mock()
        metadata.get.side_effect = lambda key, default=None: {
            "Name": "BrokenLicensePackage",
            "License-Expression": "MIT",
            "License": None,
        }.get(key, default)
        metadata.get_all.return_value = ["LICENSE"]
        distribution = Mock(metadata=metadata, version="1.2.3", files=[])

        with tempfile.TemporaryDirectory() as directory:
            with patch(
                "license_inventory.importlib.metadata.distributions",
                return_value=[distribution],
            ):
                with self.assertRaisesRegex(
                    RuntimeError,
                    "BrokenLicensePackage 1.2.3: LICENSE",
                ):
                    collect(Path(directory), set())

            self.assertFalse(
                (Path(directory) / "python-distributions.json").exists(),
                "an incomplete inventory must never be emitted",
            )

    def test_owned_metadata_license_wins_over_duplicate_package_copy(self) -> None:
        metadata = Mock()
        metadata.get.side_effect = lambda key, default=None: {
            "Name": "opencv-contrib-python",
            "License-Expression": None,
            "License": "Apache-2.0",
        }.get(key, default)
        metadata.get_all.return_value = ["LICENSE.txt"]

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            owned = (
                root
                / "opencv_contrib_python-4.10.0.84.dist-info"
                / "LICENSE.txt"
            )
            duplicate = root / "cv2" / "LICENSE.txt"
            owned.parent.mkdir(parents=True)
            duplicate.parent.mkdir(parents=True)
            owned.write_text("owned license", encoding="utf-8")
            duplicate.write_text("package copy", encoding="utf-8")
            distribution = Mock(
                metadata=metadata,
                version="4.10.0.84",
                files=[
                    Path("opencv_contrib_python-4.10.0.84.dist-info/LICENSE.txt"),
                    Path("cv2/LICENSE.txt"),
                ],
            )
            distribution.locate_file.side_effect = lambda entry: root / entry

            destination = root / "licenses"
            with patch(
                "license_inventory.importlib.metadata.distributions",
                return_value=[distribution],
            ):
                collect(destination, {"opencv-contrib-python"})

            inventory = json.loads(
                (destination / "python-distributions.json").read_text(encoding="utf-8")
            )
            record = inventory["distributions"][0]
            bundled = destination / record["licenseFiles"][0]["bundledPath"]
            self.assertEqual("owned license", bundled.read_text(encoding="utf-8"))
            self.assertEqual([], record["missingDeclaredLicenseFiles"])

    def test_owned_license_directory_wins_over_vendored_metadata(self) -> None:
        metadata = Mock()
        metadata.get.side_effect = lambda key, default=None: {
            "Name": "setuptools",
            "License-Expression": "MIT",
            "License": None,
        }.get(key, default)
        metadata.get_all.return_value = ["LICENSE"]

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            owned = root / "setuptools-83.0.0.dist-info" / "licenses" / "LICENSE"
            vendored = (
                root
                / "setuptools"
                / "_vendor"
                / "packaging-26.0.dist-info"
                / "licenses"
                / "LICENSE"
            )
            owned.parent.mkdir(parents=True)
            vendored.parent.mkdir(parents=True)
            owned.write_text("setuptools license", encoding="utf-8")
            vendored.write_text("vendored license", encoding="utf-8")
            distribution = Mock(
                metadata=metadata,
                version="83.0.0",
                files=[
                    Path("setuptools-83.0.0.dist-info/licenses/LICENSE"),
                    Path(
                        "setuptools/_vendor/packaging-26.0.dist-info/licenses/LICENSE"
                    ),
                ],
            )
            distribution.locate_file.side_effect = lambda entry: root / entry

            destination = root / "licenses"
            with patch(
                "license_inventory.importlib.metadata.distributions",
                return_value=[distribution],
            ):
                collect(destination, {"setuptools"})

            inventory = json.loads(
                (destination / "python-distributions.json").read_text(encoding="utf-8")
            )
            record = inventory["distributions"][0]
            bundled = destination / record["licenseFiles"][0]["bundledPath"]
            self.assertEqual("setuptools license", bundled.read_text(encoding="utf-8"))
            self.assertEqual([], record["missingDeclaredLicenseFiles"])


if __name__ == "__main__":
    unittest.main()
