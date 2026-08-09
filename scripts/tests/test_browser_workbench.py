from __future__ import annotations

import importlib.metadata
import inspect
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from xml.etree import ElementTree

from scripts import browser_workbench
from scripts import verify_package_consumers


PACKAGE_IDS = tuple(verify_package_consumers.CONSUMERS)
VERSION = "0.1.0-alpha.1"


def _write_package_only_assets(
    host: Path, *, local_source: str = "/local/feed", project_library: bool = False
) -> None:
    libraries = {
        f"{package_id}/{VERSION}": {
            "type": "project" if project_library and index == 0 else "package",
            "path": f"{package_id.casefold()}/{VERSION}",
        }
        for index, package_id in enumerate(PACKAGE_IDS)
    }
    libraries["Monica.Core/1.0.0-rc.12"] = {
        "type": "package",
        "path": "monica.core/1.0.0-rc.12",
    }
    obj = host / "obj"
    obj.mkdir()
    (obj / "project.assets.json").write_text(
        json.dumps({"libraries": libraries}), encoding="utf-8"
    )
    for package_id in PACKAGE_IDS:
        package = host / "packages" / package_id.casefold() / VERSION
        package.mkdir(parents=True)
        (package / ".nupkg.metadata").write_text(
            json.dumps({"source": local_source}), encoding="utf-8"
        )


class BrowserWorkbenchTests(unittest.TestCase):
    def test_playwright_gate_is_pinned_to_exact_installed_version(self) -> None:
        self.assertEqual("1.58.0", browser_workbench.PLAYWRIGHT_VERSION)
        self.assertEqual(
            importlib.metadata.version("playwright"),
            browser_workbench.exact_playwright_version(),
        )

    def test_allocate_ports_returns_distinct_local_endpoints(self) -> None:
        ports = browser_workbench.allocate_ports(4)

        self.assertEqual(4, len(ports))
        self.assertEqual(4, len(set(ports)))
        self.assertTrue(all(0 < port <= 65535 for port in ports))

    def test_allocate_ports_rejects_empty_request(self) -> None:
        with self.assertRaisesRegex(ValueError, "at least one port"):
            browser_workbench.allocate_ports(0)

    def test_allocate_bridge_port_returns_valid_runtime_port(self) -> None:
        port = browser_workbench.allocate_bridge_port()

        self.assertGreater(port, 0)
        self.assertLessEqual(port, 65535)

    def test_browser_transport_gate_rejects_errors_and_failed_requests(self) -> None:
        browser_workbench.assert_browser_transport_clean("en-US", [], [])

        with self.assertRaisesRegex(
            browser_workbench.BrowserWorkbenchFailure,
            "browser errors",
        ):
            browser_workbench.assert_browser_transport_clean(
                "en-US", ["pageerror: boom"], []
            )

        with self.assertRaisesRegex(
            browser_workbench.BrowserWorkbenchFailure,
            "failed browser requests",
        ):
            browser_workbench.assert_browser_transport_clean(
                "en-US", [], ["GET /missing: net::ERR_FAILED"]
            )

    def test_default_root_is_repository_root(self) -> None:
        args = browser_workbench.parse_args([])

        self.assertEqual(Path(__file__).resolve().parents[2], args.root)
        self.assertIsNone(args.artifacts)
        self.assertIsNone(args.package_artifacts)
        self.assertIsNone(args.package_version)

    def test_packaged_bridge_references_all_three_exact_packages_and_no_projects(self) -> None:
        project = browser_workbench.render_packaged_bridge_project(
            PACKAGE_IDS,
            VERSION,
            "net10.0",
        )
        root = ElementTree.fromstring(project)
        references = root.findall(".//PackageReference")

        self.assertEqual("Microsoft.NET.Sdk.Web", root.attrib["Sdk"])
        self.assertEqual(3, len(references))
        self.assertEqual(set(PACKAGE_IDS), {item.attrib["Include"] for item in references})
        self.assertTrue(all(item.attrib["Version"] == f"[{VERSION}]" for item in references))
        self.assertNotIn("ProjectReference", project)
        self.assertIn("<TreatWarningsAsErrors>true</TreatWarningsAsErrors>", project)
        self.assertIn("<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>", project)

    def test_packaged_bridge_assets_are_all_packages_from_the_local_feed(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            host = Path(directory)
            _write_package_only_assets(host)

            proof = browser_workbench.verify_packaged_bridge_assets(
                host,
                PACKAGE_IDS,
                VERSION,
                "/local/feed",
            )

        self.assertEqual(4, proof["libraryCount"])
        self.assertEqual(["package"], proof["libraryTypes"])
        self.assertEqual(3, len(proof["ocrPackageLibraries"]))

    def test_packaged_bridge_rejects_a_restored_project_library(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            host = Path(directory)
            _write_package_only_assets(host, project_library=True)

            with self.assertRaisesRegex(
                browser_workbench.BrowserWorkbenchFailure,
                "restored project libraries",
            ):
                browser_workbench.verify_packaged_bridge_assets(
                    host,
                    PACKAGE_IDS,
                    VERSION,
                    "/local/feed",
                )

    def test_packaged_restore_and_build_commands_are_logged_and_fail_closed(self) -> None:
        def runner(*args: object, **kwargs: object) -> subprocess.CompletedProcess[str]:
            return subprocess.CompletedProcess(
                args[0], 1, stdout="build output", stderr="warning promoted to error"
            )

        with tempfile.TemporaryDirectory() as directory:
            log = Path(directory) / "build.log"
            with self.assertRaisesRegex(
                browser_workbench.BrowserWorkbenchFailure,
                "warning promoted to error",
            ):
                browser_workbench._run_dotnet_with_log(
                    ["dotnet", "build", "-warnaserror"],
                    Path(directory),
                    log,
                    runner=runner,
                )
            contents = log.read_text(encoding="utf-8")

        self.assertIn("-warnaserror", contents)
        self.assertIn("build output", contents)
        self.assertIn("warning promoted to error", contents)

    def test_each_locale_and_viewport_executes_the_same_comprehensive_processor_flow(self) -> None:
        self.assertEqual(
            (
                ("en-US", 1440, 1000),
                ("en-US", 390, 844),
                ("zh-CN", 1440, 1000),
                ("zh-CN", 390, 844),
            ),
            browser_workbench.WORKBENCH_SCENARIOS,
        )
        signature = inspect.signature(browser_workbench.run_context)
        self.assertNotIn("comprehensive", signature.parameters)
        source = inspect.getsource(browser_workbench.run_context)
        for processor_id in browser_workbench.PROCESSOR_NAMES:
            self.assertIn(processor_id, source)


if __name__ == "__main__":
    unittest.main()
