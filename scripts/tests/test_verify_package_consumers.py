from __future__ import annotations

import json
from pathlib import Path, PurePosixPath, PureWindowsPath
import subprocess
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch
import zipfile

from scripts import verify_package_consumers


PACKAGE_IDS = tuple(verify_package_consumers.CONSUMERS)
VERSION = "0.1.0-alpha.1"


def _write_package(path: Path, package_id: str, version: str = VERSION) -> None:
    nuspec = f"""<?xml version="1.0"?>
<package>
  <metadata>
    <id>{package_id}</id>
    <version>{version}</version>
  </metadata>
</package>
"""
    with zipfile.ZipFile(path, "w") as archive:
        archive.writestr(f"{package_id}.nuspec", nuspec)


class PackageConsumerVerificationTests(unittest.TestCase):
    def test_native_windows_dotnet_preserves_native_feed_path(self) -> None:
        native = PureWindowsPath("D:/packages/local-feed")
        path = SimpleNamespace(resolve=lambda: native)
        with patch.object(verify_package_consumers.os, "name", "nt"):
            self.assertEqual(
                verify_package_consumers._format_source_path(path, True),
                str(native),
            )

    def test_wsl_windows_dotnet_still_converts_mounted_drive(self) -> None:
        mounted = PurePosixPath("/mnt/d/packages/local-feed")
        path = SimpleNamespace(resolve=lambda: mounted)
        with patch.object(verify_package_consumers.os, "name", "posix"):
            self.assertEqual(
                verify_package_consumers._format_source_path(path, True),
                "D:\\packages\\local-feed",
            )

    def test_loads_exact_three_package_contract(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "monica.manifest.json").write_text(
                json.dumps(
                    {
                        "schemaVersion": 2,
                        "version": VERSION,
                        "targetFramework": "net10.0",
                        "packages": [
                            {"packageId": package_id} for package_id in PACKAGE_IDS
                        ],
                    }
                ),
                encoding="utf-8",
            )

            version, framework, package_ids = (
                verify_package_consumers.load_repository_contract(root)
            )

        self.assertEqual(version, VERSION)
        self.assertEqual(framework, "net10.0")
        self.assertEqual(package_ids, PACKAGE_IDS)

    def test_locates_exact_artifacts_and_checks_nuspec_identity(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            artifacts = Path(directory)
            for package_id in PACKAGE_IDS:
                _write_package(artifacts / f"{package_id}.{VERSION}.nupkg", package_id)

            located = verify_package_consumers.locate_artifacts(
                artifacts, PACKAGE_IDS, VERSION
            )

        self.assertEqual(set(located), set(PACKAGE_IDS))

    def test_rejects_filename_with_wrong_nuspec_identity(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            artifacts = Path(directory)
            expected_path = artifacts / f"{PACKAGE_IDS[0]}.{VERSION}.nupkg"
            _write_package(expected_path, "Unexpected.Package")

            with self.assertRaisesRegex(
                verify_package_consumers.ConsumerVerificationFailure,
                "nuspec identity",
            ):
                verify_package_consumers.locate_artifacts(
                    artifacts, (PACKAGE_IDS[0],), VERSION
                )

    def test_ui_project_has_framework_reference_and_no_project_reference(self) -> None:
        project = verify_package_consumers.render_project(
            verify_package_consumers.CONSUMERS["Tairitsua.Monica.AI.OCR.UI"],
            VERSION,
            "net10.0",
        )

        self.assertIn('<FrameworkReference Include="Microsoft.AspNetCore.App" />', project)
        self.assertIn(
            f'<PackageReference Include="Tairitsua.Monica.AI.OCR.UI" Version="[{VERSION}]" />',
            project,
        )
        self.assertNotIn("ProjectReference", project)

    def test_consumers_compile_against_service_interfaces_and_three_paddle_modules(self) -> None:
        core = verify_package_consumers.CONSUMERS[
            "Tairitsua.Monica.AI.OCR"
        ].program_source
        provider = verify_package_consumers.CONSUMERS[
            "Tairitsua.Monica.AI.OCR.PaddleOCR"
        ].program_source

        self.assertIn("IOcrRecognitionService", core)
        self.assertIn("IDocumentParsingService", core)
        self.assertIn("OcrOperationProgress", core)
        self.assertNotIn("Facades", core)
        self.assertIn("ModulePaddleOcrV6Option", provider)
        self.assertIn("ModulePaddleStructureV3Option", provider)
        self.assertIn("ModulePaddleOcrVl16Option", provider)
        self.assertIn("PaddleOcrV6Recognizer", provider)
        self.assertIn("PaddleStructureV3Parser", provider)
        self.assertIn("PaddleOcrVl16Parser", provider)
        self.assertNotIn("ModulePaddleOcrOption", provider)

    def test_nuget_config_contains_only_local_feed_and_nuget_org(self) -> None:
        config = verify_package_consumers.render_nuget_config("/tmp/local & feed")

        self.assertIn("<clear />", config)
        self.assertIn("local-artifacts", config)
        self.assertIn("/tmp/local &amp; feed", config)
        self.assertIn(verify_package_consumers.NUGET_ORG, config)
        self.assertEqual(config.count("<add key="), 2)

    def test_restored_assets_must_be_packages_from_local_feed(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            consumer = Path(directory)
            obj = consumer / "obj"
            obj.mkdir()
            libraries = {
                f"{PACKAGE_IDS[0]}/{VERSION}": {
                    "type": "package",
                    "path": f"{PACKAGE_IDS[0].lower()}/{VERSION}",
                }
            }
            (obj / "project.assets.json").write_text(
                json.dumps({"libraries": libraries}), encoding="utf-8"
            )
            metadata_directory = consumer / "packages" / PACKAGE_IDS[0].lower() / VERSION
            metadata_directory.mkdir(parents=True)
            (metadata_directory / ".nupkg.metadata").write_text(
                json.dumps({"source": "/local/feed"}), encoding="utf-8"
            )

            verify_package_consumers.verify_restored_packages(
                consumer, PACKAGE_IDS[0], VERSION, "/local/feed"
            )

            libraries[f"{PACKAGE_IDS[0]}/{VERSION}"]["type"] = "project"
            (obj / "project.assets.json").write_text(
                json.dumps({"libraries": libraries}), encoding="utf-8"
            )
            with self.assertRaisesRegex(
                verify_package_consumers.ConsumerVerificationFailure,
                "restored project libraries",
            ):
                verify_package_consumers.verify_restored_packages(
                    consumer, PACKAGE_IDS[0], VERSION, "/local/feed"
                )

    def test_dotnet_failure_reports_command_and_output(self) -> None:
        def runner(*args: object, **kwargs: object) -> subprocess.CompletedProcess[str]:
            return subprocess.CompletedProcess(
                args[0], 1, stdout="restore output", stderr="restore failure"
            )

        with self.assertRaisesRegex(
            verify_package_consumers.ConsumerVerificationFailure,
            "(?s)restore output.*restore failure",
        ):
            verify_package_consumers._run_dotnet(
                ["dotnet", "restore"], Path.cwd(), runner=runner
            )


if __name__ == "__main__":
    unittest.main()
