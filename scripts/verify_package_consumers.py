#!/usr/bin/env python3
"""Build isolated consumers for every published OCR NuGet package."""

from __future__ import annotations

import argparse
from dataclasses import dataclass
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
from typing import Any, Callable, Mapping, Sequence
from xml.etree import ElementTree
from xml.sax.saxutils import quoteattr
import zipfile


NUGET_ORG = "https://api.nuget.org/v3/index.json"
_SAFE_VERSION = re.compile(r"^[0-9A-Za-z][0-9A-Za-z.+-]*$")
_SAFE_FRAMEWORK = re.compile(r"^net[0-9]+(?:\.[0-9]+)*(?:-[0-9A-Za-z.-]+)?$")


class ConsumerVerificationFailure(RuntimeError):
    """Raised when a packed package cannot satisfy a clean consumer."""


@dataclass(frozen=True)
class ConsumerSpec:
    package_id: str
    program_source: str
    requires_aspnetcore: bool = False


CONSUMERS = {
    "Tairitsua.Monica.AI.OCR": ConsumerSpec(
        "Tairitsua.Monica.AI.OCR",
        """using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Facades;
using Tairitsua.Monica.AI.OCR.Models;

var confidence = OcrConfidence.FromRatio(0.875);
var document = OcrDocument.Create("BM"u8, "consumer.bmp");
var options = new OcrRecognitionOptions(
    minimumConfidence: confidence,
    preprocessing: OcrPreprocessingFeatures.DocumentOrientationClassification |
                   OcrPreprocessingFeatures.DocumentUnwarping |
                   OcrPreprocessingFeatures.TextLineOrientation);
var request = new OcrRecognitionRequest(document, options);
var progress = new OcrOperationProgress(
    OcrOperationStage.Uploading,
    OcrProgressAccuracy.Measured,
    TimeSpan.Zero,
    completedUnits: document.Length,
    totalUnits: document.Length,
    unit: OcrProgressUnit.Bytes);

Console.WriteLine(
    $"{typeof(IOcrProcessorCatalog).FullName}:{typeof(OcrRecognitionFacade).FullName}:" +
    $"{request.Document.Format}:{options.MinimumConfidence?.Ratio}:{progress.Fraction}");
""",
    ),
    "Tairitsua.Monica.AI.OCR.PaddleOCR": ConsumerSpec(
        "Tairitsua.Monica.AI.OCR.PaddleOCR",
        """using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Services;

var ocr = new ModulePaddleOcrV6Option
{
    BaseAddress = new Uri("http://127.0.0.1:8080/"),
    RequestTimeout = TimeSpan.FromMinutes(1),
};
var structure = new ModulePaddleStructureV3Option
{
    BaseAddress = new Uri("http://127.0.0.1:8082/"),
};
var vl = new ModulePaddleOcrVl16Option
{
    BaseAddress = new Uri("http://127.0.0.1:8084/"),
    MaximumNewTokens = 1024,
};

Console.WriteLine(
    $"{typeof(PaddleOcrV6Recognizer).FullName}:" +
    $"{typeof(PaddleStructureV3Parser).FullName}:" +
    $"{typeof(PaddleOcrVl16Parser).FullName}:" +
    $"{ocr.BaseAddress}:{structure.BaseAddress}:{vl.BaseAddress}");
""",
    ),
    "Tairitsua.Monica.AI.OCR.UI": ConsumerSpec(
        "Tairitsua.Monica.AI.OCR.UI",
        """using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.UI.Localization;
using Tairitsua.Monica.AI.OCR.UI.Modules;

var options = new ModuleOcrUIOption { DisableWorkbenchPage = true };
var confidence = OcrConfidence.FromRatio(0.9);

Console.WriteLine(
    $"{typeof(ModuleOcrUI).FullName}:{typeof(OcrUIResource).FullName}:" +
    $"{options.DisableWorkbenchPage}:{confidence}");
""",
        requires_aspnetcore=True,
    ),
}


def _require_mapping(value: Any, path: str) -> Mapping[str, Any]:
    if not isinstance(value, Mapping):
        raise ConsumerVerificationFailure(f"{path} must be a JSON object")
    return value


def load_repository_contract(root: Path) -> tuple[str, str, tuple[str, ...]]:
    manifest_path = root / "monica.manifest.json"
    try:
        manifest = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
    except OSError as exc:
        raise ConsumerVerificationFailure(
            f"cannot read manifest {manifest_path}: {exc}"
        ) from exc
    except json.JSONDecodeError as exc:
        raise ConsumerVerificationFailure(
            f"manifest is not valid JSON: {manifest_path}: {exc}"
        ) from exc

    manifest = _require_mapping(manifest, "monica.manifest.json")
    if manifest.get("schemaVersion") != 2:
        raise ConsumerVerificationFailure("manifest schemaVersion must be 2")

    version = manifest.get("version")
    if not isinstance(version, str) or not _SAFE_VERSION.fullmatch(version):
        raise ConsumerVerificationFailure("manifest version is missing or invalid")
    target_framework = manifest.get("targetFramework")
    if not isinstance(target_framework, str) or not _SAFE_FRAMEWORK.fullmatch(
        target_framework
    ):
        raise ConsumerVerificationFailure(
            "manifest targetFramework is missing or invalid"
        )

    packages_value = manifest.get("packages")
    if not isinstance(packages_value, list):
        raise ConsumerVerificationFailure("manifest packages must be an array")
    package_ids: list[str] = []
    for index, package_value in enumerate(packages_value):
        package = _require_mapping(package_value, f"manifest packages[{index}]")
        package_id = package.get("packageId")
        if not isinstance(package_id, str) or not package_id:
            raise ConsumerVerificationFailure(
                f"manifest packages[{index}].packageId is missing"
            )
        package_ids.append(package_id)

    expected = set(CONSUMERS)
    actual = set(package_ids)
    if actual != expected or len(package_ids) != len(expected):
        raise ConsumerVerificationFailure(
            "manifest packages must contain exactly: " + ", ".join(sorted(expected))
        )
    return version, target_framework, tuple(package_ids)


def _read_nuspec_identity(artifact: Path) -> tuple[str, str]:
    try:
        with zipfile.ZipFile(artifact) as archive:
            nuspec_names = [
                name
                for name in archive.namelist()
                if name.count("/") == 0 and name.lower().endswith(".nuspec")
            ]
            if len(nuspec_names) != 1:
                raise ConsumerVerificationFailure(
                    f"{artifact.name} must contain exactly one root .nuspec"
                )
            root = ElementTree.fromstring(archive.read(nuspec_names[0]))
    except (OSError, zipfile.BadZipFile, ElementTree.ParseError) as exc:
        raise ConsumerVerificationFailure(
            f"cannot inspect NuGet artifact {artifact}: {exc}"
        ) from exc

    metadata = root.find("{*}metadata")
    if metadata is None:
        raise ConsumerVerificationFailure(f"{artifact.name} has no nuspec metadata")
    package_id = metadata.findtext("{*}id")
    version = metadata.findtext("{*}version")
    if not package_id or not version:
        raise ConsumerVerificationFailure(
            f"{artifact.name} nuspec must contain id and version"
        )
    return package_id, version


def locate_artifacts(
    artifacts_directory: Path,
    package_ids: Sequence[str],
    package_version: str,
) -> dict[str, Path]:
    if not _SAFE_VERSION.fullmatch(package_version):
        raise ConsumerVerificationFailure("package version is invalid")
    if not artifacts_directory.is_dir():
        raise ConsumerVerificationFailure(
            f"artifacts directory does not exist: {artifacts_directory}"
        )

    available = [
        path
        for path in artifacts_directory.iterdir()
        if path.is_file() and path.suffix.casefold() == ".nupkg"
    ]
    located: dict[str, Path] = {}
    for package_id in package_ids:
        expected_name = f"{package_id}.{package_version}.nupkg"
        matches = [
            path for path in available if path.name.casefold() == expected_name.casefold()
        ]
        if len(matches) != 1:
            raise ConsumerVerificationFailure(
                f"expected exactly one artifact named {expected_name}, found {len(matches)}"
            )
        artifact = matches[0].resolve()
        nuspec_id, nuspec_version = _read_nuspec_identity(artifact)
        if nuspec_id != package_id or nuspec_version != package_version:
            raise ConsumerVerificationFailure(
                f"{artifact.name} nuspec identity is {nuspec_id} {nuspec_version}; "
                f"expected {package_id} {package_version}"
            )
        located[package_id] = artifact
    return located


def _is_windows_dotnet(dotnet_path: str) -> bool:
    try:
        return Path(dotnet_path).resolve().suffix.casefold() == ".exe"
    except OSError:
        return dotnet_path.casefold().endswith(".exe")


def _format_source_path(path: Path, windows_dotnet: bool) -> str:
    resolved = path.resolve()
    if not windows_dotnet:
        return str(resolved)
    parts = resolved.parts
    if len(parts) >= 4 and parts[1] == "mnt" and len(parts[2]) == 1:
        drive = parts[2].upper()
        remainder = "\\".join(parts[3:])
        return f"{drive}:\\{remainder}"
    raise ConsumerVerificationFailure(
        "Windows dotnet requires --root and --artifacts under /mnt/<drive>"
    )


def render_nuget_config(local_source: str) -> str:
    return f"""<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local-artifacts" value={quoteattr(local_source)} />
    <add key="nuget.org" value="{NUGET_ORG}" protocolVersion="3" />
  </packageSources>
</configuration>
"""


def render_project(
    spec: ConsumerSpec, package_version: str, target_framework: str
) -> str:
    framework_reference = ""
    if spec.requires_aspnetcore:
        framework_reference = """
  <ItemGroup>
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
  </ItemGroup>
"""
    return f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>{target_framework}</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
{framework_reference}
  <ItemGroup>
    <PackageReference Include="{spec.package_id}" Version="[{package_version}]" />
  </ItemGroup>
</Project>
"""


def write_consumer(
    consumer_directory: Path,
    spec: ConsumerSpec,
    package_version: str,
    target_framework: str,
    local_source: str,
) -> Path:
    consumer_directory.mkdir(parents=True)
    project_path = consumer_directory / "Consumer.csproj"
    project_text = render_project(spec, package_version, target_framework)
    if "ProjectReference" in project_text:
        raise ConsumerVerificationFailure("generated consumer contains ProjectReference")
    project_path.write_text(project_text, encoding="utf-8", newline="\n")
    (consumer_directory / "Program.cs").write_text(
        spec.program_source, encoding="utf-8", newline="\n"
    )
    (consumer_directory / "NuGet.Config").write_text(
        render_nuget_config(local_source), encoding="utf-8", newline="\n"
    )
    return project_path


def _run_dotnet(
    command: Sequence[str],
    working_directory: Path,
    *,
    runner: Callable[..., subprocess.CompletedProcess[str]] = subprocess.run,
) -> None:
    completed = runner(
        list(command),
        cwd=working_directory,
        check=False,
        capture_output=True,
        text=True,
    )
    if completed.returncode == 0:
        return
    output = "\n".join(
        part.strip() for part in (completed.stdout, completed.stderr) if part.strip()
    )
    raise ConsumerVerificationFailure(
        f"command failed ({completed.returncode}): {' '.join(command)}"
        + (f"\n{output}" if output else "")
    )


def _find_library(
    libraries: Mapping[str, Any], package_id: str, package_version: str
) -> tuple[str, Mapping[str, Any]]:
    matches: list[tuple[str, Mapping[str, Any]]] = []
    for identity, value in libraries.items():
        candidate_id, separator, candidate_version = identity.partition("/")
        if (
            separator
            and candidate_id.casefold() == package_id.casefold()
            and candidate_version.casefold() == package_version.casefold()
        ):
            matches.append((identity, _require_mapping(value, f"libraries.{identity}")))
    if len(matches) != 1:
        raise ConsumerVerificationFailure(
            f"assets file must contain exactly one {package_id}/{package_version} library"
        )
    return matches[0]


def _normalized_source(source: str) -> str:
    normalized = source.strip().replace("\\", "/").rstrip("/")
    if re.match(r"^[A-Za-z]:/", normalized):
        return normalized.casefold()
    return normalized


def verify_restored_packages(
    consumer_directory: Path,
    target_package_id: str,
    package_version: str,
    local_source: str,
) -> None:
    assets_path = consumer_directory / "obj" / "project.assets.json"
    try:
        assets = json.loads(assets_path.read_text(encoding="utf-8-sig"))
    except (OSError, json.JSONDecodeError) as exc:
        raise ConsumerVerificationFailure(
            f"cannot inspect restored assets {assets_path}: {exc}"
        ) from exc
    assets = _require_mapping(assets, "project.assets.json")
    libraries = _require_mapping(assets.get("libraries"), "project.assets.json libraries")

    project_libraries = [
        identity
        for identity, value in libraries.items()
        if _require_mapping(value, f"libraries.{identity}").get("type") == "project"
    ]
    if project_libraries:
        raise ConsumerVerificationFailure(
            "isolated consumer restored project libraries: "
            + ", ".join(sorted(project_libraries))
        )

    _, target_library = _find_library(libraries, target_package_id, package_version)
    if target_library.get("type") != "package":
        raise ConsumerVerificationFailure(
            f"{target_package_id} restored as {target_library.get('type')!r}, not package"
        )

    restored_ocr_ids: list[str] = []
    for identity, value in libraries.items():
        package_id = identity.partition("/")[0]
        if not package_id.casefold().startswith("tairitsua.monica.ai.ocr"):
            continue
        library = _require_mapping(value, f"libraries.{identity}")
        if library.get("type") != "package":
            raise ConsumerVerificationFailure(
                f"{identity} restored as {library.get('type')!r}, not package"
            )
        restored_ocr_ids.append(package_id)

    if not restored_ocr_ids:
        raise ConsumerVerificationFailure("no OCR package libraries were restored")

    packages_directory = consumer_directory / "packages"
    expected_source = _normalized_source(local_source)
    for package_id in restored_ocr_ids:
        package_root = packages_directory / package_id.casefold()
        if not package_root.is_dir():
            raise ConsumerVerificationFailure(
                f"isolated package cache is missing {package_id}: {package_root}"
            )
        versions = [
            path
            for path in package_root.iterdir()
            if path.is_dir() and path.name.casefold() == package_version.casefold()
        ]
        if len(versions) != 1:
            raise ConsumerVerificationFailure(
                f"isolated package cache must contain {package_id} {package_version}"
            )
        metadata_path = versions[0] / ".nupkg.metadata"
        try:
            metadata = json.loads(metadata_path.read_text(encoding="utf-8-sig"))
        except (OSError, json.JSONDecodeError) as exc:
            raise ConsumerVerificationFailure(
                f"cannot inspect package source metadata {metadata_path}: {exc}"
            ) from exc
        metadata = _require_mapping(metadata, str(metadata_path))
        source = metadata.get("source")
        if not isinstance(source, str) or _normalized_source(source) != expected_source:
            raise ConsumerVerificationFailure(
                f"{package_id} was restored from {source!r}, not local feed {local_source!r}"
            )


def verify_consumers(
    root: Path,
    artifacts_directory: Path,
    package_version_override: str | None,
) -> None:
    manifest_version, target_framework, package_ids = load_repository_contract(root)
    package_version = package_version_override or manifest_version
    if not _SAFE_VERSION.fullmatch(package_version):
        raise ConsumerVerificationFailure("package version is invalid")

    artifacts = locate_artifacts(
        artifacts_directory.resolve(), package_ids, package_version
    )
    for package_id in package_ids:
        print(f"PASS artifact package={package_id} path={artifacts[package_id]}")

    dotnet = os.environ.get("DOTNET_HOST_PATH") or shutil.which("dotnet")
    if not dotnet:
        raise ConsumerVerificationFailure("dotnet executable was not found")
    local_source = _format_source_path(
        artifacts_directory, _is_windows_dotnet(dotnet)
    )

    temporary_parent = root / ".tmp"
    temporary_parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(
        prefix="ocr-package-consumers-", dir=temporary_parent
    ) as temporary:
        temporary_root = Path(temporary)
        (temporary_root / "Directory.Build.props").write_text(
            "<Project />\n", encoding="utf-8", newline="\n"
        )
        for index, package_id in enumerate(package_ids, start=1):
            consumer_directory = temporary_root / f"consumer-{index}"
            write_consumer(
                consumer_directory,
                CONSUMERS[package_id],
                package_version,
                target_framework,
                local_source,
            )
            _run_dotnet(
                [
                    dotnet,
                    "restore",
                    "Consumer.csproj",
                    "--configfile",
                    "NuGet.Config",
                    "--packages",
                    "packages",
                    "--no-cache",
                    "--force",
                    "--disable-parallel",
                ],
                consumer_directory,
            )
            verify_restored_packages(
                consumer_directory,
                package_id,
                package_version,
                local_source,
            )
            _run_dotnet(
                [
                    dotnet,
                    "build",
                    "Consumer.csproj",
                    "--configuration",
                    "Release",
                    "--no-restore",
                    "--nologo",
                ],
                consumer_directory,
            )
            print(f"PASS consumer package={package_id} source=local-artifacts")


def _build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Restore and build isolated consumers for all three OCR packages."
    )
    parser.add_argument("--root", required=True, type=Path, help="Repository root")
    parser.add_argument(
        "--artifacts", required=True, type=Path, help="Directory containing .nupkg files"
    )
    parser.add_argument(
        "--package-version",
        help="Exact package version to consume (default: manifest version)",
    )
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    args = _build_parser().parse_args(argv)
    try:
        verify_consumers(
            args.root.resolve(),
            args.artifacts.resolve(),
            args.package_version,
        )
    except ConsumerVerificationFailure as exc:
        print(f"FAIL {exc}", file=sys.stderr)
        return 1
    print("PASS package-consumers count=3")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
