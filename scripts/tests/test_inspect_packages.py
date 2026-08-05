from __future__ import annotations

from pathlib import Path
import tempfile
import unittest
import zipfile

from scripts import inspect_packages


class InspectPackagesTests(unittest.TestCase):
    def test_internal_dependency_requires_exact_coordinated_version(self) -> None:
        findings = self._inspect("0.1.0-alpha.1")

        self.assertIn("MTPA027", {finding.code for finding in findings})

    def test_internal_dependency_accepts_exact_coordinated_version(self) -> None:
        findings = self._inspect("[0.1.0-alpha.1]")

        self.assertNotIn("MTPA027", {finding.code for finding in findings})

    def test_monica_dependency_requires_exact_manifest_version(self) -> None:
        findings = self._inspect("[0.1.0-alpha.1]", "1.0.0-rc.5")

        self.assertIn("MTPA029", {finding.code for finding in findings})

    def test_monica_dependency_accepts_exact_manifest_version(self) -> None:
        findings = self._inspect("[0.1.0-alpha.1]", "[1.0.0-rc.6]")

        self.assertNotIn("MTPA029", {finding.code for finding in findings})

    def test_package_requires_a_direct_monica_dependency(self) -> None:
        findings = self._inspect("[0.1.0-alpha.1]", None)

        self.assertIn("MTPA028", {finding.code for finding in findings})

    @staticmethod
    def _inspect(
        dependency_version: str,
        monica_dependency_version: str | None = "[1.0.0-rc.6]",
    ) -> list[inspect_packages.Finding]:
        package_id = "Tairitsua.Monica.AI.OCR.UI"
        dependency_id = "Tairitsua.Monica.AI.OCR"
        version = "0.1.0-alpha.1"
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / f"{package_id}.{version}.nupkg"
            monica_dependency = (
                f'<dependency id="Monica.UI" version="{monica_dependency_version}" />'
                if monica_dependency_version is not None
                else ""
            )
            nuspec = f"""<?xml version="1.0" encoding="utf-8"?>
<package>
  <metadata>
    <id>{package_id}</id>
    <version>{version}</version>
    <authors>Tairitsua</authors>
    <description>Fixture</description>
    <readme>README.md</readme>
    <icon>icon.png</icon>
    <license type="file">LICENSE</license>
    <dependencies>
      <group targetFramework="net10.0">
        <dependency id="{dependency_id}" version="{dependency_version}" />
        {monica_dependency}
      </group>
    </dependencies>
  </metadata>
</package>
"""
            with zipfile.ZipFile(path, "w") as archive:
                archive.writestr(f"{package_id}.nuspec", nuspec)
                archive.writestr("README.md", "Fixture")
                archive.writestr("icon.png", b"fixture")
                archive.writestr("LICENSE", "Fixture")

            return inspect_packages.inspect_archive(
                path,
                version,
                package_id,
                {dependency_id.casefold()},
                {package_id.casefold(), dependency_id.casefold()},
                "1.0.0-rc.6",
            )


if __name__ == "__main__":
    unittest.main()
