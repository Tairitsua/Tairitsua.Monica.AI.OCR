#!/usr/bin/env python3
"""Run the real Monica OCR workbench against deterministic local job services.

This is a browser integration gate, not a substitute for container inference.
It can start either the checked-in development bridge or an isolated temporary
host restored only from the three packed OCR artifacts plus NuGet.org. It then
drives the rendered Blazor UI with Playwright and keeps all process and browser
artifacts inside one task-owned directory.
"""

from __future__ import annotations

import argparse
from contextlib import AbstractContextManager, contextmanager
from dataclasses import dataclass
from datetime import UTC, datetime
import hashlib
import importlib.metadata
import json
import os
from pathlib import Path
import shutil
import signal
import socket
import subprocess
import sys
import tempfile
import time
from typing import Any, Iterator, Mapping, Sequence
from urllib.error import URLError
from urllib.request import urlopen
from xml.sax.saxutils import quoteattr
import zipfile

try:
    from .fake_paddleocr_services import FixtureServices, PROCESSORS
    from .generate_ocr_smoke_image import generate_image
    from . import verify_package_consumers
except ImportError:  # Direct ``python scripts/browser_workbench.py`` execution.
    from fake_paddleocr_services import FixtureServices, PROCESSORS
    from generate_ocr_smoke_image import generate_image
    import verify_package_consumers


PLAYWRIGHT_VERSION = "1.58.0"
BRIDGE_ROUTE = "/ai-ocr"
EXPECTED_MAXIMUM_INPUT_BYTES = 20 * 1024 * 1024
EXPECTED_MAXIMUM_PAGE_COUNT = 10
BRIDGE_PROJECT = Path("samples/Tairitsua.Monica.AI.OCR.Bridge/Tairitsua.Monica.AI.OCR.Bridge.csproj")
PACKAGED_BRIDGE_PROJECT = "PackagedOcrWorkbench.csproj"

PACKAGED_BRIDGE_PROGRAM = """using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;
using Tairitsua.Monica.AI.OCR.UI.Modules;

var builder = WebApplication.CreateBuilder(args);
var ocrLimits = builder.Configuration.GetSection("Ocr:Limits");

static Uri ReadServiceAddress(IConfiguration configuration, string key, string fallback) =>
    new(configuration[key] ?? fallback, UriKind.Absolute);

var ocrV6Address = ReadServiceAddress(
    builder.Configuration,
    "PaddleOCR:Processors:PPOcrV6:BaseAddress",
    "http://127.0.0.1:8081/");
var structureV3Address = ReadServiceAddress(
    builder.Configuration,
    "PaddleOCR:Processors:PPStructureV3:BaseAddress",
    "http://127.0.0.1:8083/");
var ocrVl16Address = ReadServiceAddress(
    builder.Configuration,
    "PaddleOCR:Processors:PaddleOcrVl16:BaseAddress",
    "http://127.0.0.1:8084/");

builder.AddMonica(monica =>
{
    monica.ConfigureApplication(options =>
    {
        options.AppId = "monica-ocr";
        options.AppName = "Monica OCR";
    });

    var ocr = monica.AddOcr(options =>
        {
            options.MaximumInputBytes = ocrLimits.GetValue(
                nameof(options.MaximumInputBytes),
                options.MaximumInputBytes);
            options.MaximumPageCount = ocrLimits.GetValue(
                nameof(options.MaximumPageCount),
                options.MaximumPageCount);
        });
    ocr.UsePaddleOcrV6Provider(options => options.BaseAddress = ocrV6Address);
    ocr.UsePaddleStructureV3Provider(options => options.BaseAddress = structureV3Address);
    ocr.UsePaddleOcrVl16Provider(options => options.BaseAddress = ocrVl16Address);
    monica.AddOcrUI();
    monica.AddUIShell()
        .AddRouteRedirect("/", "/ai-ocr");
});

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
"""


class BrowserWorkbenchFailure(RuntimeError):
    """Raised when the rendered workbench violates the browser contract."""


@dataclass(frozen=True, slots=True)
class LocaleText:
    culture: str
    page_title: str
    recognition_tab: str
    layout_tab: str
    json_tab: str
    canonical_json: str
    plain_text: str
    markdown_archive: str
    docx_prefix: str
    total_recognition_time: str
    total_parsing_time: str
    cancelling: str
    cancelled_message: str
    health_available: str
    limit_summary: str


@dataclass(frozen=True, slots=True)
class BridgeHost:
    working_directory: Path
    project: Path
    dotnet: str
    mode: str
    package_proof: Mapping[str, Any] | None = None


LOCALES = {
    "en-US": LocaleText(
        "en-US",
        "OCR Workbench",
        "Text",
        "Layout",
        "JSON",
        "Canonical JSON",
        "Plain text",
        "Markdown and assets (ZIP)",
        "Provider DOCX",
        "Total recognition time",
        "Total parsing time",
        "Cancelling…",
        "The OCR operation was cancelled.",
        "Processor available",
        "Up to 20 MiB per document · up to 10 pages per result",
    ),
    "zh-CN": LocaleText(
        "zh-CN",
        "OCR 工作台",
        "文本",
        "版面",
        "JSON",
        "标准 JSON",
        "纯文本",
        "Markdown 与资源（ZIP）",
        "Provider DOCX",
        "识别总用时",
        "解析总用时",
        "正在取消…",
        "OCR 操作已取消。",
        "Processor 可用",
        "每份文档最多 20 MiB · 每次结果最多 10 页",
    ),
}

WORKBENCH_SCENARIOS = (
    ("en-US", 1440, 1000),
    ("en-US", 390, 844),
    ("zh-CN", 1440, 1000),
    ("zh-CN", 390, 844),
)

PROCESSOR_NAMES = {
    "paddle.pp-ocrv6": "PP-OCRv6 Medium",
    "paddle.pp-structure-v3": "PP-StructureV3",
    "paddle.paddleocr-vl-1.6": "PaddleOCR-VL-1.6",
}


def require(condition: bool, message: str) -> None:
    if not condition:
        raise BrowserWorkbenchFailure(message)


def assert_browser_transport_clean(
    culture: str,
    errors: Sequence[str],
    failed_requests: Sequence[str],
) -> None:
    require(not errors, f"{culture} emitted browser errors: {list(errors)}")
    require(
        not failed_requests,
        f"{culture} emitted failed browser requests: {list(failed_requests)}",
    )


def render_packaged_bridge_project(
    package_ids: Sequence[str], package_version: str, target_framework: str
) -> str:
    references = "\n".join(
        "    <PackageReference "
        f"Include={quoteattr(package_id)} "
        f"Version={quoteattr(f'[{package_version}]')} />"
        for package_id in package_ids
    )
    return f"""<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>{target_framework}</TargetFramework>
    <AssemblyName>Tairitsua.Monica.AI.OCR.PackagedWorkbench</AssemblyName>
    <RootNamespace>Tairitsua.Monica.AI.OCR.PackagedWorkbench</RootNamespace>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <WarningsAsErrors>$(WarningsAsErrors);NU1603;NU1605;NU1701;NU1901;NU1902;NU1903;NU1904</WarningsAsErrors>
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
    <RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>
  </PropertyGroup>

  <ItemGroup>
{references}
  </ItemGroup>
</Project>
"""


def _read_packaged_assets(host_directory: Path) -> Mapping[str, Any]:
    assets_path = host_directory / "obj" / "project.assets.json"
    try:
        document = json.loads(assets_path.read_text(encoding="utf-8-sig"))
    except (OSError, json.JSONDecodeError) as exc:
        raise BrowserWorkbenchFailure(
            f"cannot inspect packaged-host assets {assets_path}: {exc}"
        ) from exc
    if not isinstance(document, Mapping):
        raise BrowserWorkbenchFailure("packaged-host project.assets.json must be an object")
    libraries = document.get("libraries")
    if not isinstance(libraries, Mapping):
        raise BrowserWorkbenchFailure(
            "packaged-host project.assets.json libraries must be an object"
        )
    return libraries


def verify_packaged_bridge_assets(
    host_directory: Path,
    package_ids: Sequence[str],
    package_version: str,
    local_source: str,
) -> dict[str, Any]:
    try:
        for package_id in package_ids:
            verify_package_consumers.verify_restored_packages(
                host_directory,
                package_id,
                package_version,
                local_source,
            )
    except verify_package_consumers.ConsumerVerificationFailure as exc:
        raise BrowserWorkbenchFailure(str(exc)) from exc

    libraries = _read_packaged_assets(host_directory)
    non_package_libraries = sorted(
        identity
        for identity, value in libraries.items()
        if not isinstance(value, Mapping) or value.get("type") != "package"
    )
    require(
        not non_package_libraries,
        "packaged workbench restored non-package libraries: "
        + ", ".join(non_package_libraries),
    )

    expected_ocr_libraries = {
        f"{package_id}/{package_version}".casefold() for package_id in package_ids
    }
    actual_ocr_libraries = {
        identity
        for identity in libraries
        if (
            identity.partition("/")[0]
            .casefold()
            .startswith("tairitsua.monica.ai.ocr")
        )
    }
    require(
        {identity.casefold() for identity in actual_ocr_libraries}
        == expected_ocr_libraries,
        "packaged workbench must restore exactly the three declared OCR package libraries",
    )
    return {
        "libraryCount": len(libraries),
        "libraryTypes": ["package"],
        "ocrPackageLibraries": sorted(actual_ocr_libraries),
    }


def _run_dotnet_with_log(
    command: Sequence[str],
    working_directory: Path,
    log_path: Path,
    *,
    runner: Any = subprocess.run,
) -> None:
    completed = runner(
        list(command),
        cwd=working_directory,
        check=False,
        capture_output=True,
        text=True,
    )
    output = "\n".join(
        part.rstrip() for part in (completed.stdout, completed.stderr) if part
    )
    log_path.write_text(
        "$ " + " ".join(command) + "\n" + output + ("\n" if output else ""),
        encoding="utf-8",
        newline="\n",
    )
    if completed.returncode != 0:
        raise BrowserWorkbenchFailure(
            f"dotnet host command failed ({completed.returncode}): {' '.join(command)}"
            + (f"\n{output}" if output else "")
        )


def _artifact_sha256(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


@contextmanager
def prepare_bridge_host(
    root: Path,
    artifact_directory: Path,
    package_artifacts: Path | None,
    package_version_override: str | None,
) -> Iterator[BridgeHost]:
    dotnet = os.environ.get("DOTNET_HOST_PATH") or shutil.which("dotnet")
    require(bool(dotnet), "dotnet executable was not found")
    assert dotnet is not None

    if package_artifacts is None:
        require(
            package_version_override is None,
            "--package-version requires --package-artifacts",
        )
        bridge_project = root / BRIDGE_PROJECT
        require(bridge_project.is_file(), f"bridge project not found: {bridge_project}")
        _run_dotnet_with_log(
            [
                dotnet,
                "build",
                str(bridge_project),
                "--configuration",
                "Release",
                "--nologo",
                "--verbosity",
                "minimal",
                "--disable-build-servers",
                "-warnaserror",
            ],
            root,
            artifact_directory / "project-host-build.log",
        )
        yield BridgeHost(root, BRIDGE_PROJECT, dotnet, "project")
        return

    try:
        manifest_version, target_framework, package_ids = (
            verify_package_consumers.load_repository_contract(root)
        )
        package_version = package_version_override or manifest_version
        artifacts = verify_package_consumers.locate_artifacts(
            package_artifacts.resolve(), package_ids, package_version
        )
        local_source = verify_package_consumers._format_source_path(
            package_artifacts,
            verify_package_consumers._is_windows_dotnet(dotnet),
        )
    except verify_package_consumers.ConsumerVerificationFailure as exc:
        raise BrowserWorkbenchFailure(str(exc)) from exc

    with tempfile.TemporaryDirectory(
        prefix="packaged-host-", dir=artifact_directory
    ) as temporary:
        host_directory = Path(temporary)
        # Stop the temporary project from inheriting repository build policy or
        # project graph switches. Everything needed by this host is explicit.
        (host_directory / "Directory.Build.props").write_text(
            "<Project />\n", encoding="utf-8", newline="\n"
        )
        (host_directory / "Directory.Build.targets").write_text(
            "<Project />\n", encoding="utf-8", newline="\n"
        )
        project_text = render_packaged_bridge_project(
            package_ids, package_version, target_framework
        )
        require(
            "ProjectReference" not in project_text,
            "generated packaged workbench contains ProjectReference",
        )
        project_path = host_directory / PACKAGED_BRIDGE_PROJECT
        project_path.write_text(project_text, encoding="utf-8", newline="\n")
        (host_directory / "Program.cs").write_text(
            PACKAGED_BRIDGE_PROGRAM, encoding="utf-8", newline="\n"
        )
        (host_directory / "NuGet.Config").write_text(
            verify_package_consumers.render_nuget_config(local_source),
            encoding="utf-8",
            newline="\n",
        )

        restore_command = [
            dotnet,
            "restore",
            PACKAGED_BRIDGE_PROJECT,
            "--configfile",
            "NuGet.Config",
            "--packages",
            "packages",
            "--no-cache",
            "--force",
            "--disable-parallel",
            "--disable-build-servers",
            "-warnaserror",
        ]
        _run_dotnet_with_log(
            restore_command,
            host_directory,
            artifact_directory / "packaged-host-restore.log",
        )
        asset_proof = verify_packaged_bridge_assets(
            host_directory, package_ids, package_version, local_source
        )

        build_command = [
            dotnet,
            "build",
            PACKAGED_BRIDGE_PROJECT,
            "--configuration",
            "Release",
            "--no-restore",
            "--nologo",
            "--verbosity",
            "minimal",
            "--disable-build-servers",
            "-warnaserror",
        ]
        _run_dotnet_with_log(
            build_command,
            host_directory,
            artifact_directory / "packaged-host-build.log",
        )

        lock_path = host_directory / "packages.lock.json"
        require(lock_path.is_file(), "packaged workbench did not produce packages.lock.json")
        shutil.copy2(project_path, artifact_directory / "packaged-host.csproj")
        shutil.copy2(
            host_directory / "NuGet.Config",
            artifact_directory / "packaged-host.NuGet.Config",
        )
        shutil.copy2(
            host_directory / "obj" / "project.assets.json",
            artifact_directory / "packaged-host.project.assets.json",
        )
        shutil.copy2(lock_path, artifact_directory / "packaged-host.packages.lock.json")

        package_proof = {
            "mode": "packages",
            "version": package_version,
            "targetFramework": target_framework,
            "warningsAsErrors": True,
            "projectReferences": 0,
            "restoreSources": ["local-artifacts", "nuget.org"],
            **asset_proof,
            "artifacts": {
                package_id: {
                    "file": artifacts[package_id].name,
                    "sha256": _artifact_sha256(artifacts[package_id]),
                }
                for package_id in package_ids
            },
        }
        (artifact_directory / "packaged-host-proof.json").write_text(
            json.dumps(package_proof, indent=2, ensure_ascii=False) + "\n",
            encoding="utf-8",
            newline="\n",
        )
        yield BridgeHost(
            host_directory,
            Path(PACKAGED_BRIDGE_PROJECT),
            dotnet,
            "packages",
            package_proof,
        )


def exact_playwright_version() -> str:
    try:
        return importlib.metadata.version("playwright")
    except importlib.metadata.PackageNotFoundError as exc:
        raise BrowserWorkbenchFailure(
            f"Playwright {PLAYWRIGHT_VERSION} is required; install it before running this gate."
        ) from exc


def allocate_ports(count: int, host: str = "127.0.0.1") -> tuple[int, ...]:
    if count < 1:
        raise ValueError("at least one port is required")
    sockets: list[socket.socket] = []
    try:
        for _ in range(count):
            listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            listener.bind((host, 0))
            sockets.append(listener)
        return tuple(int(listener.getsockname()[1]) for listener in sockets)
    finally:
        for listener in sockets:
            listener.close()


def dotnet_uses_windows_runtime(dotnet: str | None = None) -> bool:
    selected = dotnet or os.environ.get("DOTNET_HOST_PATH") or shutil.which("dotnet")
    return selected is not None and Path(selected).resolve().suffix.casefold() == ".exe"


def allocate_bridge_port() -> int:
    """Allocate in the runtime namespace used by ``dotnet``.

    This repository is commonly built in WSL through the Windows .NET SDK. A
    WSL socket probe cannot see every Windows listener, so ask Windows for the
    ephemeral port in that one environment. Native Linux/CI uses the ordinary
    local allocator.
    """

    powershell = Path("/mnt/c/Windows/System32/WindowsPowerShell/v1.0/powershell.exe")
    if dotnet_uses_windows_runtime() and powershell.is_file():
        command = (
            "$listener=[System.Net.Sockets.TcpListener]::new("
            "[System.Net.IPAddress]::Loopback,0);"
            "$listener.Start();"
            "$port=([System.Net.IPEndPoint]$listener.LocalEndpoint).Port;"
            "$listener.Stop();"
            "[Console]::Write($port)"
        )
        completed = subprocess.run(
            [str(powershell), "-NoProfile", "-NonInteractive", "-Command", command],
            check=True,
            capture_output=True,
            text=True,
            timeout=15,
        )
        port = int(completed.stdout.strip())
        if 0 < port <= 65535:
            return port
        raise BrowserWorkbenchFailure("Windows returned an invalid ephemeral bridge port")
    return allocate_ports(1)[0]


def _tail(path: Path, maximum_characters: int = 12_000) -> str:
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return ""
    return text[-maximum_characters:]


class BridgeProcess(AbstractContextManager["BridgeProcess"]):
    """Own exactly one sample-bridge process group."""

    def __init__(
        self,
        host: BridgeHost,
        artifact_directory: Path,
        base_url: str,
        fixture_ports: tuple[int, int, int],
    ) -> None:
        self._host = host
        self._artifact_directory = artifact_directory
        self._base_url = base_url
        self._fixture_ports = fixture_ports
        self._process: subprocess.Popen[str] | None = None
        self._log_handle: Any = None
        self.log_path = artifact_directory / "bridge.log"

    def start(self) -> None:
        if self._process is not None:
            raise BrowserWorkbenchFailure("the bridge process is already running")
        environment = os.environ.copy()
        bridge_variables = {
            "ASPNETCORE_ENVIRONMENT": "Development",
            "DOTNET_NOLOGO": "1",
            # On Windows-hosted .NET invoked from WSL, localhost reaches
            # the WSL fixture servers through localhost forwarding. Keep
            # those test-only loopback calls out of any inherited proxy;
            # otherwise HttpClient can receive a proxy-generated 502 even
            # though the service is healthy and directly reachable.
            "NO_PROXY": "127.0.0.1,localhost",
            "no_proxy": "127.0.0.1,localhost",
            "PaddleOCR__Processors__PPOcrV6__BaseAddress":
                f"http://127.0.0.1:{self._fixture_ports[0]}/",
            "PaddleOCR__Processors__PPStructureV3__BaseAddress":
                f"http://127.0.0.1:{self._fixture_ports[1]}/",
            "PaddleOCR__Processors__PaddleOcrVl16__BaseAddress":
                f"http://127.0.0.1:{self._fixture_ports[2]}/",
            "Ocr__Limits__MaximumInputBytes": str(EXPECTED_MAXIMUM_INPUT_BYTES),
            "Ocr__Limits__MaximumPageCount": str(EXPECTED_MAXIMUM_PAGE_COUNT),
        }
        environment.update(bridge_variables)
        if dotnet_uses_windows_runtime(self._host.dotnet):
            # WSL forwards newly-created variables to Windows executables only
            # when they are declared in WSLENV. Without this, dotnet silently
            # reads checked-in configuration instead of the task-owned fixture
            # ports and deterministic host limits.
            forwarded = ":".join(bridge_variables)
            inherited = environment.get("WSLENV", "")
            environment["WSLENV"] = ":".join(filter(None, (inherited, forwarded)))
        self._log_handle = self.log_path.open("w", encoding="utf-8")
        command = [
            self._host.dotnet,
            "run",
            "--project",
            str(self._host.project),
            "--configuration",
            "Release",
            "--no-build",
            "--no-restore",
            "--",
            "--urls",
            self._base_url,
        ]
        self._process = subprocess.Popen(
            command,
            cwd=self._host.working_directory,
            env=environment,
            stdout=self._log_handle,
            stderr=subprocess.STDOUT,
            text=True,
            start_new_session=True,
        )

    def wait_ready(self, timeout_seconds: float) -> None:
        if self._process is None:
            raise BrowserWorkbenchFailure("the bridge process has not been started")
        deadline = time.monotonic() + timeout_seconds
        probe = f"{self._base_url}{BRIDGE_ROUTE}"
        last_error = "not ready"
        while time.monotonic() < deadline:
            if self._process.poll() is not None:
                raise BrowserWorkbenchFailure(
                    "the OCR bridge exited before readiness:\n" + _tail(self.log_path)
                )
            try:
                with urlopen(probe, timeout=2) as response:
                    if response.status == 200:
                        (self._artifact_directory / "bridge-ready.json").write_text(
                            json.dumps(
                                {
                                    "url": probe,
                                    "pid": self._process.pid,
                                    "readyAt": datetime.now(UTC).isoformat(),
                                },
                                indent=2,
                            )
                            + "\n",
                            encoding="utf-8",
                        )
                        return
                    last_error = f"HTTP {response.status}"
            except (OSError, URLError) as exc:
                last_error = str(exc)
            time.sleep(0.25)
        raise BrowserWorkbenchFailure(
            f"the OCR bridge was not ready after {timeout_seconds:g}s ({last_error}):\n"
            + _tail(self.log_path)
        )

    def close(self) -> None:
        process = self._process
        self._process = None
        if process is not None and process.poll() is None:
            try:
                os.killpg(process.pid, signal.SIGTERM)
            except ProcessLookupError:
                pass
            try:
                process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                try:
                    os.killpg(process.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
                process.wait(timeout=5)
        if self._log_handle is not None:
            self._log_handle.close()
            self._log_handle = None

    def __enter__(self) -> "BridgeProcess":
        self.start()
        return self

    def __exit__(self, *_: object) -> None:
        self.close()


def install_observers(page: Any) -> None:
    page.evaluate(
        """
        () => {
          window.__ocrProgressObserver?.disconnect();
          window.__ocrProgressSamples = [];
          const root = document.querySelector('[data-testid="ocr-workbench"]');
          if (!root) throw new Error('OCR workbench root was not rendered');
          const capture = () => {
            const progress = document.querySelector('[data-testid="ocr-progress"]');
            if (!progress) return;
            const visibleText = selector => {
              const node = document.querySelector(selector);
              return node && node.getClientRects().length ? node.innerText.trim() : '';
            };
            const sample = {
              stage: progress.getAttribute('data-progress-stage') || '',
              accuracy: progress.getAttribute('data-progress-accuracy') || '',
              count: visibleText('[data-testid="ocr-progress-count"]'),
              elapsed: visibleText('[data-testid="ocr-progress-elapsed"]'),
              eta: visibleText('[data-testid="ocr-progress-eta"]')
            };
            const serialized = JSON.stringify(sample);
            const samples = window.__ocrProgressSamples;
            if (!samples.length || JSON.stringify(samples[samples.length - 1]) !== serialized) {
              samples.push(sample);
            }
          };
          window.__ocrProgressObserver = new MutationObserver(capture);
          window.__ocrProgressObserver.observe(root, {
            subtree: true,
            childList: true,
            characterData: true,
            attributes: true
          });
          capture();
        }
        """
    )


def choose_processor(page: Any, processor_id: str) -> None:
    settings = page.get_by_test_id("ocr-processor-settings")
    if settings.get_attribute("data-processor-id") == processor_id:
        return
    wrapper = page.get_by_test_id("ocr-processor-select")
    wrapper.locator(".mud-input-control").click()
    choice = page.locator(".mud-popover-open .mud-list-item").filter(
        has_text=PROCESSOR_NAMES[processor_id]
    )
    choice.first.wait_for(state="visible")
    require(choice.count() == 1, f"processor menu did not uniquely expose {processor_id}")
    choice.click()
    page.wait_for_function(
        "id => document.querySelector('[data-testid=ocr-processor-settings]')?.dataset.processorId === id",
        arg=processor_id,
    )


def upload_document(page: Any, document_path: Path) -> None:
    upload = page.get_by_test_id("ocr-document-input").locator("input[type=file]")
    require(upload.count() == 1, "the workbench must expose exactly one file input")
    upload.set_input_files(str(document_path))
    page.get_by_test_id("ocr-selected-document").wait_for(state="visible")
    page.get_by_test_id("ocr-run").wait_for(state="visible")
    page.wait_for_function(
        "() => !document.querySelector('[data-testid=ocr-run]')?.disabled"
    )


def run_processor(page: Any, processor_id: str) -> list[dict[str, str]]:
    choose_processor(page, processor_id)
    install_observers(page)
    page.get_by_test_id("ocr-run").click()
    page.wait_for_function(
        "id => document.querySelector('[data-testid=ocr-result-processor]')?.dataset.processorId === id",
        arg=processor_id,
        timeout=20_000,
    )
    samples = page.evaluate("() => window.__ocrProgressSamples")
    require(isinstance(samples, list) and samples, f"{processor_id} emitted no visible progress")
    require(
        any(sample.get("stage") == "Analyzing" for sample in samples),
        f"{processor_id} never rendered its analyzing stage",
    )
    require(
        any("1 / 2" in sample.get("count", "") for sample in samples),
        f"{processor_id} never rendered measured 1 / 2 page progress",
    )
    require(
        any(sample.get("elapsed", "").strip() for sample in samples),
        f"{processor_id} never rendered elapsed time",
    )
    require(
        any(sample.get("eta", "").strip() for sample in samples),
        f"{processor_id} never rendered an ETA after its first completed page",
    )
    require(
        page.get_by_test_id("ocr-progress").get_attribute("data-progress-stage") == "Completed",
        f"{processor_id} did not retain a completed progress state",
    )
    return samples


def assert_health_check(page: Any, labels: LocaleText) -> None:
    page.get_by_test_id("ocr-health-check").click()
    page.get_by_test_id("ocr-execution").get_by_text(
        labels.health_available,
        exact=True,
    ).wait_for(state="visible")


def assert_cancellation_and_recovery(
    page: Any,
    labels: LocaleText,
    processor_id: str,
) -> None:
    choose_processor(page, processor_id)
    page.evaluate(
        """
        () => {
          window.__ocrCancellationObserver?.disconnect();
          window.__ocrCancellationSamples = [];
          const root = document.querySelector('[data-testid="ocr-workbench"]');
          if (!root) throw new Error('OCR workbench root was not rendered');
          const capture = () => {
            const cancel = document.querySelector('[data-testid="ocr-cancel"]');
            const stage = document.querySelector('[data-testid="ocr-progress-stage"]');
            const sample = {
              cancel: cancel?.innerText?.trim() || '',
              stage: stage?.innerText?.trim() || ''
            };
            const samples = window.__ocrCancellationSamples;
            const serialized = JSON.stringify(sample);
            if (!samples.length || JSON.stringify(samples[samples.length - 1]) !== serialized) {
              samples.push(sample);
            }
          };
          window.__ocrCancellationObserver = new MutationObserver(capture);
          window.__ocrCancellationObserver.observe(root, {
            subtree: true,
            childList: true,
            characterData: true,
            attributes: true
          });
          capture();
        }
        """
    )
    page.get_by_test_id("ocr-run").click()
    cancel = page.get_by_test_id("ocr-cancel")
    cancel.wait_for(state="visible")
    cancel.click()
    page.get_by_text(labels.cancelled_message, exact=True).wait_for(state="visible")
    page.get_by_test_id("ocr-run").wait_for(state="visible")
    cancellation_samples = page.evaluate("() => window.__ocrCancellationSamples")
    require(
        any(labels.cancelling in sample.get("cancel", "") for sample in cancellation_samples),
        "the localized cancelling state was not rendered",
    )
    require(
        page.get_by_test_id("ocr-result-processor").count() == 0,
        "a cancelled operation left a stale result visible",
    )

    # Recovery is part of the cancellation contract: the same state instance
    # must accept a fresh run after the previous CancellationTokenSource ends.
    run_processor(page, processor_id)


def activate_tab(page: Any, name: str) -> None:
    page.get_by_role("tab", name=name, exact=True).click()


def assert_canonical_json(page: Any, labels: LocaleText) -> dict[str, Any]:
    activate_tab(page, labels.json_tab)
    json_view = page.get_by_test_id("ocr-json-result")
    json_view.wait_for(state="visible")
    raw = json_view.inner_text()
    require("providerResult" not in raw, "canonical JSON leaked a raw Paddle provider payload")
    require("base64" not in raw.casefold(), "canonical JSON embedded Base64 resources")
    payload = json.loads(raw)
    require(isinstance(payload, dict), "canonical JSON must be an object")
    return payload


def visible_polygon_hit_point(page: Any, element_id: str) -> dict[str, float]:
    return page.evaluate(
        """
        id => {
          const polygon = document.querySelector(`[data-ocr-polygon="${CSS.escape(id)}"]`);
          const canvas = document.querySelector('[data-ocr-canvas]');
          const polygonBounds = polygon.getBoundingClientRect();
          const canvasBounds = canvas.getBoundingClientRect();
          const left = Math.max(polygonBounds.left, canvasBounds.left);
          const right = Math.min(polygonBounds.right, canvasBounds.right);
          const top = Math.max(polygonBounds.top, canvasBounds.top);
          const bottom = Math.min(polygonBounds.bottom, canvasBounds.bottom);
          return { x: (left + right) / 2, y: (top + bottom) / 2 };
        }
        """,
        element_id,
    )


def assert_geometry_review(
    page: Any,
    labels: LocaleText,
    *,
    expected_nonstandard_geometry: int,
) -> None:
    activate_tab(page, labels.layout_tab)
    page.get_by_test_id("ocr-fit-page").click()
    for _ in range(3):
        page.get_by_test_id("ocr-zoom-in").click()
    page.wait_for_function(
        "() => document.querySelector('[data-testid=ocr-zoom-value]')?.textContent?.trim() === '175%'"
    )

    cards = page.locator("[data-ocr-element]")
    cards.first.wait_for(state="visible")
    require(
        page.get_by_test_id("ocr-nonstandard-geometry").count()
        == expected_nonstandard_geometry,
        "result cards did not reduce ordinary quadrilateral metadata correctly",
    )
    first = cards.first
    element_id = first.get_attribute("data-ocr-element")
    require(bool(element_id), "a result card is missing its stable element ID")
    polygon = page.locator(f'[data-ocr-polygon="{element_id}"]')
    require(polygon.count() == 1, "a result card must have exactly one aligned polygon")
    canvas = page.locator("[data-ocr-canvas]")

    canvas.focus()
    before_keyboard_pan = canvas.get_attribute("viewBox")
    canvas.press("ArrowRight")
    page.wait_for_function(
        "before => document.querySelector('[data-ocr-canvas]')?.getAttribute('viewBox') !== before",
        arg=before_keyboard_pan,
    )
    for _ in range(4):
        canvas.press("ArrowRight")
    page.wait_for_timeout(150)
    panned_view_box = canvas.get_attribute("viewBox")

    first.hover()
    page.wait_for_function(
        "id => document.querySelector(`[data-ocr-polygon=\"${CSS.escape(id)}\"]`)?.classList.contains('is-active')",
        arg=element_id,
    )
    first.focus()
    page.wait_for_function(
        "id => document.querySelector(`[data-ocr-element=\"${CSS.escape(id)}\"]`) === document.activeElement && document.querySelector(`[data-ocr-polygon=\"${CSS.escape(id)}\"]`)?.classList.contains('is-active')",
        arg=element_id,
    )
    page.keyboard.press("Tab")
    require(
        page.evaluate(
            "id => document.activeElement !== document.querySelector(`[data-ocr-element=\"${CSS.escape(id)}\"]`)",
            element_id,
        ),
        "a result card trapped Tab focus",
    )
    page.keyboard.press("Shift+Tab")
    page.wait_for_function(
        "id => document.querySelector(`[data-ocr-element=\"${CSS.escape(id)}\"]`) === document.activeElement",
        arg=element_id,
    )
    page.keyboard.press("Enter")
    page.wait_for_function(
        "id => document.querySelector(`[data-ocr-element=\"${CSS.escape(id)}\"]`)?.getAttribute('aria-pressed')?.toLowerCase() === 'true'",
        arg=element_id,
    )
    page.wait_for_function(
        "before => document.querySelector('[data-ocr-canvas]')?.getAttribute('viewBox') !== before",
        arg=panned_view_box,
    )
    require("is-pinned" in (polygon.get_attribute("class") or ""), "pinning did not synchronize the polygon")
    page.keyboard.press("Escape")
    page.wait_for_function(
        "id => document.querySelector(`[data-ocr-element=\"${CSS.escape(id)}\"]`)?.getAttribute('aria-pressed')?.toLowerCase() === 'false'",
        arg=element_id,
    )

    polygon.scroll_into_view_if_needed()
    hit_point = visible_polygon_hit_point(page, element_id)
    page.evaluate("() => { window.__lastOcrScrolledElement = null; }")
    click_view_box = canvas.get_attribute("viewBox")
    page.mouse.move(hit_point["x"], hit_point["y"])
    page.mouse.down()
    page.wait_for_timeout(75)
    page.mouse.move(hit_point["x"] + 2, hit_point["y"] + 1)
    page.wait_for_timeout(50)
    page.mouse.up()
    page.wait_for_function("id => window.__lastOcrScrolledElement === id", arg=element_id)
    page.wait_for_function(
        "id => document.querySelector(`[data-ocr-element=\"${CSS.escape(id)}\"]`)?.getAttribute('aria-pressed')?.toLowerCase() === 'true'",
        arg=element_id,
    )
    require("is-pinned" in (polygon.get_attribute("class") or ""), "polygon activation did not pin its result")
    require(
        canvas.get_attribute("viewBox") == click_view_box,
        "sub-threshold pointer jitter panned the zoomed canvas",
    )

    canvas.scroll_into_view_if_needed()
    hit_point = visible_polygon_hit_point(page, element_id)
    canvas_bounds = canvas.bounding_box()
    require(canvas_bounds is not None, "the aligned canvas has no rendered bounds")
    drag_start_x = hit_point["x"]
    drag_start_y = hit_point["y"]
    drag_view_box = canvas.get_attribute("viewBox")
    drag_origin_x, _, drag_visible_width, _ = map(float, drag_view_box.split())
    coordinate_width = float(canvas.get_attribute("width") or "0")
    maximum_origin_x = max(0.0, coordinate_width - drag_visible_width)
    drag_direction = -1 if drag_origin_x <= maximum_origin_x / 2 else 1
    drag_distance = max(40, canvas_bounds["width"] * 0.14)
    page.mouse.move(drag_start_x, drag_start_y)
    page.mouse.down()
    page.wait_for_timeout(200)
    page.mouse.move(drag_start_x + drag_direction * 10, drag_start_y)
    page.wait_for_timeout(150)
    page.mouse.move(drag_start_x + drag_direction * drag_distance, drag_start_y)
    page.wait_for_timeout(150)
    page.mouse.up()
    page.wait_for_function(
        "before => document.querySelector('[data-ocr-canvas]')?.getAttribute('viewBox') !== before",
        arg=drag_view_box,
    )
    require(
        (first.get_attribute("aria-pressed") or "").casefold() == "true",
        "panning cleared the pinned result",
    )

    page.wait_for_timeout(300)
    page.locator("[data-ocr-canvas]").dispatch_event("click")
    page.wait_for_function(
        "id => document.querySelector(`[data-ocr-element=\"${CSS.escape(id)}\"]`)?.getAttribute('aria-pressed')?.toLowerCase() === 'false'",
        arg=element_id,
    )
    page.get_by_test_id("ocr-fit-page").click()


def assert_page_zoom_and_pan(page: Any) -> None:
    canvas = page.locator("[data-ocr-canvas]")
    require(canvas.get_attribute("data-ocr-page") == "1", "result review must open on page one")
    page.get_by_test_id("ocr-next-page").click()
    page.wait_for_function(
        "() => document.querySelector('[data-ocr-canvas]')?.dataset.ocrPage === '2'"
    )
    require("2" in page.get_by_test_id("ocr-page-indicator").inner_text(), "page indicator did not advance")
    page.get_by_test_id("ocr-previous-page").click()
    page.wait_for_function(
        "() => document.querySelector('[data-ocr-canvas]')?.dataset.ocrPage === '1'"
    )

    initial_view_box = canvas.get_attribute("viewBox")
    page.get_by_test_id("ocr-zoom-in").click()
    page.get_by_test_id("ocr-zoom-in").click()
    page.wait_for_function(
        "() => document.querySelector('[data-testid=ocr-zoom-value]')?.textContent?.trim() === '150%'"
    )
    zoomed_view_box = canvas.get_attribute("viewBox")
    require(zoomed_view_box != initial_view_box, "zooming did not update the coordinate viewport")
    canvas.focus()
    canvas.press("ArrowRight")
    page.wait_for_function(
        "before => document.querySelector('[data-ocr-canvas]')?.getAttribute('viewBox') !== before",
        arg=zoomed_view_box,
    )
    page.get_by_test_id("ocr-reset-view").click()
    page.wait_for_function(
        "() => document.querySelector('[data-testid=ocr-zoom-value]')?.textContent?.trim() === '100%'"
    )


def assert_confidence_filter(page: Any) -> None:
    container = page.get_by_test_id("ocr-display-confidence")
    container.wait_for(state="visible")
    elements = page.locator("[data-ocr-element]")
    initial_count = elements.count()
    reported_count = page.locator('[data-ocr-element][data-ocr-confidence="reported"]').count()
    unavailable_count = page.locator('[data-ocr-element][data-ocr-confidence="unavailable"]').count()
    require(reported_count > 0, "confidence filtering requires at least one scored element")
    require(
        initial_count == reported_count + unavailable_count,
        "every result element must declare whether confidence was reported",
    )
    slider = container.get_by_role("slider")
    slider.focus()
    slider.press("End")
    page.wait_for_function(
        "expected => document.querySelectorAll('[data-ocr-element]').length === expected && document.querySelectorAll('[data-ocr-element][data-ocr-confidence=reported]').length === 0",
        arg=unavailable_count,
    )
    slider.press("Home")
    page.wait_for_function(
        "expected => document.querySelectorAll('[data-ocr-element]').length === expected",
        arg=initial_count,
    )


def download_export(
    page: Any,
    export_id: str,
    destination: Path,
    expected_name_fragment: str,
) -> Path:
    page.get_by_test_id("ocr-export-menu").get_by_role("button").click()
    item = page.locator(f'[data-ocr-export="{export_id}"]')
    item.wait_for(state="visible")
    require(expected_name_fragment in item.inner_text(), f"unexpected label for export {export_id}")
    with page.expect_download() as download_info:
        item.click()
    download = download_info.value
    destination.mkdir(parents=True, exist_ok=True)
    path = destination / download.suggested_filename
    download.save_as(path)
    require(path.is_file() and path.stat().st_size > 0, f"export {export_id} was empty")
    return path


def assert_recognition_result(page: Any, labels: LocaleText, downloads: Path) -> None:
    require("Monica OCR" in page.get_by_test_id("ocr-text-result").inner_text(), "OCR text was not rendered")
    metrics = page.get_by_test_id("ocr-result-metrics").inner_text()
    require(labels.total_recognition_time in metrics, "recognition duration was not rendered")
    assert_page_zoom_and_pan(page)
    assert_geometry_review(page, labels, expected_nonstandard_geometry=0)
    assert_confidence_filter(page)
    payload = assert_canonical_json(page, labels)
    require(payload.get("processor", {}).get("id") == "paddle.pp-ocrv6", "wrong canonical OCR processor")

    json_path = download_export(page, "canonical-json", downloads, labels.canonical_json)
    json.loads(json_path.read_text(encoding="utf-8"))
    text_path = download_export(page, "plain-text", downloads, labels.plain_text)
    require("Monica OCR" in text_path.read_text(encoding="utf-8"), "plain-text export lost OCR text")


def assert_parser_result(
    page: Any,
    labels: LocaleText,
    processor_id: str,
    downloads: Path,
) -> None:
    metrics = page.get_by_test_id("ocr-result-metrics").inner_text()
    require(labels.total_parsing_time in metrics, "parsing duration was not rendered")
    activate_tab(page, labels.layout_tab)
    elements = page.get_by_test_id("ocr-result-elements")
    elements.wait_for(state="visible")
    require(elements.locator('[data-ocr-kind="table"] table').count() == 1, "typed table preview missing")
    require("PaddleOCR" in elements.locator('[data-ocr-kind="table"]').inner_text(), "table cells were not parsed")
    require("E = mc^2" in elements.locator('[data-ocr-kind="formula"]').inner_text(), "formula preview missing")
    chart_image = elements.locator('[data-ocr-kind="chart"] img')
    require(chart_image.count() == 1, "safe chart raster preview missing")
    require((chart_image.get_attribute("src") or "").startswith("data:image/png;base64,"), "chart source is unsafe")
    require(bool(chart_image.get_attribute("alt")), "chart preview requires alternative text")
    require(
        elements.locator("script, iframe, object, embed").count() == 0,
        "typed previews must not render provider scripts or embedded documents",
    )
    if processor_id == "paddle.paddleocr-vl-1.6":
        require(page.get_by_test_id("ocr-display-confidence").count() == 0, "VL exposed a synthetic confidence filter")
    else:
        assert_confidence_filter(page)
    assert_geometry_review(page, labels, expected_nonstandard_geometry=1)
    payload = assert_canonical_json(page, labels)
    require(payload.get("processor", {}).get("id") == processor_id, "wrong canonical parser processor")

    json_path = download_export(page, "canonical-json", downloads, labels.canonical_json)
    json.loads(json_path.read_text(encoding="utf-8"))
    archive_path = download_export(page, "markdown-archive", downloads, labels.markdown_archive)
    with zipfile.ZipFile(archive_path) as archive:
        names = set(archive.namelist())
        require("document.md" in names, "Markdown archive omitted document.md")
        require(any(name.startswith("assets/") for name in names), "Markdown archive omitted assets")
        require(all(".." not in Path(name).parts for name in names), "Markdown archive contains path traversal")
    docx = download_export(page, "docx:page-1-docx", downloads, labels.docx_prefix)
    require(docx.suffix.casefold() == ".docx", "provider DOCX export has the wrong extension")


def assert_accessibility_and_containment(page: Any) -> None:
    findings = page.evaluate(
        """
        () => {
          const root = document.querySelector('[data-testid="ocr-workbench"]');
          const visible = node => {
            const style = getComputedStyle(node);
            const rect = node.getBoundingClientRect();
            return style.visibility !== 'hidden' && style.display !== 'none' && rect.width > 0 && rect.height > 0;
          };
          const name = node => {
            const labelledBy = node.getAttribute('aria-labelledby');
            const labelled = labelledBy
              ? labelledBy.split(/\\s+/).map(id => document.getElementById(id)?.textContent || '').join(' ')
              : '';
            return (node.getAttribute('aria-label') || labelled || node.getAttribute('title') || node.innerText || '').trim();
          };
          const unnamed = [...root.querySelectorAll('button, [role="button"], [role="tab"], [role="slider"], [role="combobox"]')]
            .filter(visible)
            .filter(node => !name(node))
            .map(node => node.outerHTML.slice(0, 300));
          const duplicateIds = [...root.querySelectorAll('[id]')]
            .map(node => node.id)
            .filter((id, index, values) => values.indexOf(id) !== index);
          const missingAlt = [...root.querySelectorAll('img')]
            .filter(visible)
            .filter(node => !node.hasAttribute('alt'))
            .map(node => node.outerHTML.slice(0, 300));
          const surfaces = [
            document.documentElement,
            document.body,
            root,
            root.querySelector('.ocr-page__setup'),
            root.querySelector('.ocr-page__review'),
            root.querySelector('[data-testid="ocr-source-review"]'),
            root.querySelector('[data-testid="ocr-result-explorer"]')
          ].filter(Boolean);
          const overflow = surfaces
            .filter(node => node.scrollWidth - node.clientWidth > 1)
            .map(node => ({
              selector: node === document.documentElement ? 'html' : node === document.body ? 'body' : node.className,
              scrollWidth: node.scrollWidth,
              clientWidth: node.clientWidth
            }));
          const brandName = root.ownerDocument.querySelector('.navbar-brand .brand-name');
          const compactNav = root.ownerDocument.querySelector('.navbar-nav-compact');
          const brandOverlap = brandName && compactNav && visible(compactNav)
            ? brandName.getBoundingClientRect().right > compactNav.getBoundingClientRect().left + 1
            : false;
          return {
            unnamed,
            duplicateIds: [...new Set(duplicateIds)],
            missingAlt,
            overflow,
            brandOverlap
          };
        }
        """
    )
    require(not findings["unnamed"], "visible controls without accessible names: " + repr(findings["unnamed"]))
    require(not findings["duplicateIds"], "duplicate element IDs: " + repr(findings["duplicateIds"]))
    require(not findings["missingAlt"], "visible images without alt text: " + repr(findings["missingAlt"]))
    require(not findings["overflow"], "unexpected horizontal overflow: " + repr(findings["overflow"]))
    require(not findings["brandOverlap"], "the compact shell brand overlaps navigation")


def assert_layout_density(page: Any, viewport_width: int) -> None:
    geometry = page.evaluate(
        """
        () => {
          const bounds = selector => {
            const node = document.querySelector(selector);
            if (!node) return null;
            const rect = node.getBoundingClientRect();
            return { width: rect.width, height: rect.height };
          };
          const setup = [...document.querySelectorAll('.ocr-page__setup > *')]
            .map(node => node.getBoundingClientRect().height);
          const svg = document.querySelector('[data-ocr-canvas]');
          return {
            setup,
            canvasSurface: bounds('.ocr-canvas'),
            resultsSurface: bounds('.ocr-results'),
            canvasViewport: bounds('.ocr-canvas__viewport'),
            svg: bounds('[data-ocr-canvas]'),
            coordinateRatio: Number(svg?.getAttribute('width')) / Number(svg?.getAttribute('height'))
          };
        }
        """
    )
    require(
        geometry["canvasViewport"] is not None and geometry["svg"] is not None,
        "the aligned canvas did not expose measurable layout geometry",
    )
    rendered_ratio = geometry["svg"]["width"] / geometry["svg"]["height"]
    require(
        abs(rendered_ratio - geometry["coordinateRatio"]) < 0.03,
        "the source canvas no longer preserves the document aspect ratio",
    )
    require(
        geometry["canvasViewport"]["height"] - geometry["svg"]["height"] <= 3,
        "the source viewport reserves a large empty letterbox below its document",
    )

    if viewport_width >= 1040:
        require(
            max(geometry["setup"]) - min(geometry["setup"]) <= 2,
            "same-row setup cards do not share a stable height",
        )
        require(
            abs(
                geometry["canvasSurface"]["height"]
                - geometry["resultsSurface"]["height"]
            )
            <= 2,
            "same-row review cards do not share a stable height",
        )

        original_viewport = page.viewport_size
        require(original_viewport is not None, "the browser viewport is unavailable")
        page.set_viewport_size({"width": 900, "height": original_viewport["height"]})
        page.wait_for_timeout(100)
        intermediate = page.evaluate(
            """
            () => {
              const setup = document.querySelector('.ocr-page__setup').getBoundingClientRect();
              const cards = [...document.querySelectorAll('.ocr-page__setup > *')]
                .map(node => {
                  const rect = node.getBoundingClientRect();
                  return { left: rect.left, top: rect.top, right: rect.right, width: rect.width };
                });
              return { setup: { left: setup.left, right: setup.right, width: setup.width }, cards };
            }
            """
        )
        require(len(intermediate["cards"]) == 3, "the setup workspace must render three cards")
        first, second, third = intermediate["cards"]
        require(
            abs(first["top"] - second["top"]) <= 2 and third["top"] > first["top"],
            "the 900px setup workspace does not form a two-row grid",
        )
        require(
            abs(third["left"] - intermediate["setup"]["left"]) <= 2
            and abs(third["width"] - intermediate["setup"]["width"]) <= 2,
            "the third setup card does not span the intermediate-width row",
        )
        page.set_viewport_size(original_viewport)
        page.wait_for_timeout(100)


def new_context(browser: Any, base_url: str, labels: LocaleText, viewport: dict[str, int]) -> Any:
    context = browser.new_context(
        viewport=viewport,
        locale=labels.culture,
        accept_downloads=True,
        reduced_motion="reduce",
    )
    context.add_cookies(
        [
            {
                "name": ".AspNetCore.Culture",
                "value": f"c={labels.culture}|uic={labels.culture}",
                "url": base_url,
                "sameSite": "Lax",
            }
        ]
    )
    context.add_init_script(
        script=f"""
        (() => {{
          const culture = {json.dumps(labels.culture)};
          try {{ localStorage.setItem('mo:culture:preference', JSON.stringify(culture)); }} catch {{}}
          const original = Element.prototype.scrollIntoView;
          Element.prototype.scrollIntoView = function(...args) {{
            window.__lastOcrScrolledElement = this.getAttribute?.('data-ocr-element') || null;
            return original.apply(this, args);
          }};
        }})();
        """,
    )
    return context


def run_context(
    browser: Any,
    base_url: str,
    labels: LocaleText,
    viewport: dict[str, int],
    sample_document: Path,
    artifact_directory: Path,
) -> dict[str, Any]:
    errors: list[str] = []
    warnings: list[str] = []
    requests_failed: list[str] = []
    with new_context(browser, base_url, labels, viewport) as context:
        context.tracing.start(screenshots=True, snapshots=True, sources=False)
        page = context.new_page()
        page.on(
            "console",
            lambda message: (
                errors.append(f"console: {message.text}")
                if message.type == "error"
                else warnings.append(f"console {message.type}: {message.text}")
            ),
        )
        page.on("pageerror", lambda exception: errors.append(f"pageerror: {exception}"))
        page.on(
            "requestfailed",
            lambda request: requests_failed.append(
                f"{request.method} {request.url}: {request.failure}"
            ),
        )
        page.goto(f"{base_url}{BRIDGE_ROUTE}", wait_until="domcontentloaded")
        workbench = page.get_by_test_id("ocr-workbench")
        workbench.wait_for(state="visible")
        page.wait_for_function(
            "() => document.querySelector('[data-testid=ocr-workbench]')?.dataset.ocrInteractive === 'true'"
        )
        page.wait_for_function(
            "culture => document.documentElement.lang === culture",
            arg=labels.culture,
        )
        require(page.url.endswith(BRIDGE_ROUTE), "the workbench route changed unexpectedly")
        require(labels.page_title in page.title(), "the localized document title was not applied")
        require(page.get_by_role("main").count() == 1, "the workbench must expose one main landmark")
        limit_summary = page.get_by_test_id("ocr-limit-summary")
        limit_summary.wait_for(state="visible")
        require(
            labels.limit_summary in limit_summary.inner_text(),
            "the effective OCR host limits are not visible or localized",
        )
        require(
            limit_summary.get_attribute("data-maximum-input-bytes")
            == str(EXPECTED_MAXIMUM_INPUT_BYTES)
            and limit_summary.get_attribute("data-maximum-page-count")
            == str(EXPECTED_MAXIMUM_PAGE_COUNT),
            "the rendered OCR limit summary does not match the configured host values",
        )

        upload_document(page, sample_document)
        downloads = artifact_directory / "downloads" / labels.culture
        processor_runs: dict[str, list[dict[str, str]]] = {}
        choose_processor(page, "paddle.pp-ocrv6")
        require(
            page.get_by_test_id("ocr-language-select").count() == 0,
            "PP-OCRv6 exposed a misleading request-time language selector",
        )
        require(
            page.get_by_test_id("ocr-language-coverage").count() == 1,
            "PP-OCRv6 language coverage guidance is missing",
        )
        assert_health_check(page, labels)
        assert_cancellation_and_recovery(page, labels, "paddle.pp-ocrv6")
        processor_runs["paddle.pp-ocrv6"] = page.evaluate(
            "() => window.__ocrProgressSamples"
        )
        assert_recognition_result(page, labels, downloads / "pp-ocrv6")
        assert_layout_density(page, viewport["width"])

        processor_runs["paddle.pp-structure-v3"] = run_processor(
            page, "paddle.pp-structure-v3"
        )
        assert_parser_result(
            page,
            labels,
            "paddle.pp-structure-v3",
            downloads / "pp-structure-v3",
        )

        processor_runs["paddle.paddleocr-vl-1.6"] = run_processor(
            page, "paddle.paddleocr-vl-1.6"
        )
        assert_parser_result(
            page,
            labels,
            "paddle.paddleocr-vl-1.6",
            downloads / "paddleocr-vl-1.6",
        )

        activate_tab(page, labels.layout_tab)
        assert_accessibility_and_containment(page)
        page.wait_for_function(
            "() => document.querySelectorAll('#mud-snackbar-container .mud-snackbar').length === 0",
            timeout=10_000,
        )
        preview_target = (
            page.get_by_test_id("ocr-result-explorer")
            if viewport["width"] <= 600
            else page.get_by_test_id("ocr-review-workspace")
        )
        preview_target.evaluate(
            "element => element.scrollIntoView({ block: 'start', inline: 'nearest' })"
        )
        page.wait_for_timeout(150)
        demo_screenshot = artifact_directory / (
            f"{labels.culture}-{viewport['width']}x{viewport['height']}-demo.png"
        )
        mobile_demo = viewport["width"] <= 600
        if mobile_demo:
            preview_target.evaluate(
                """
                element => {
                    const results = element.querySelector('[data-testid="ocr-result-elements"]');
                    if (!results) {
                        throw new Error('the mobile demo result list is missing');
                    }
                    results.dataset.ocrDemoMaxHeight = results.style.maxHeight;
                    results.dataset.ocrDemoOverflowY = results.style.overflowY;
                    for (const child of Array.from(results.children).slice(1)) {
                        child.dataset.ocrDemoHidden = child.hidden ? 'true' : 'false';
                        child.hidden = true;
                    }
                    results.style.maxHeight = 'none';
                    results.style.overflowY = 'visible';
                }
                """
            )
        try:
            preview_target.screenshot(path=str(demo_screenshot))
        finally:
            if mobile_demo:
                preview_target.evaluate(
                    """
                    element => {
                        const results = element.querySelector('[data-testid="ocr-result-elements"]');
                        for (const child of Array.from(results.children)) {
                            if (child.dataset.ocrDemoHidden !== undefined) {
                                child.hidden = child.dataset.ocrDemoHidden === 'true';
                                delete child.dataset.ocrDemoHidden;
                            }
                        }
                        results.style.maxHeight = results.dataset.ocrDemoMaxHeight;
                        results.style.overflowY = results.dataset.ocrDemoOverflowY;
                        delete results.dataset.ocrDemoMaxHeight;
                        delete results.dataset.ocrDemoOverflowY;
                    }
                    """
                )
        screenshot = artifact_directory / f"{labels.culture}-{viewport['width']}x{viewport['height']}.png"
        page.screenshot(path=str(screenshot), full_page=True)
        trace = artifact_directory / f"{labels.culture}-{viewport['width']}x{viewport['height']}-trace.zip"
        context.tracing.stop(path=str(trace))

        assert_browser_transport_clean(labels.culture, errors, requests_failed)
        return {
            "culture": labels.culture,
            "viewport": viewport,
            "processors": sorted(processor_runs),
            "progressSamples": processor_runs,
            "consoleWarnings": warnings,
            "failedRequests": requests_failed,
            "demoScreenshot": str(demo_screenshot),
            "screenshot": str(screenshot),
            "trace": str(trace),
        }


def query_fixture_requests(ports: Sequence[int]) -> dict[str, list[dict[str, Any]]]:
    requests: dict[str, list[dict[str, Any]]] = {}
    for processor_id, port in zip(PROCESSORS, ports, strict=True):
        with urlopen(f"http://127.0.0.1:{port}/test/requests", timeout=5) as response:
            payload = json.load(response)
        require(isinstance(payload, list) and payload, f"no browser request reached {processor_id}")
        requests[processor_id] = payload
    return requests


def run_gate(
    root: Path,
    artifact_directory: Path,
    timeout_seconds: float,
    package_artifacts: Path | None = None,
    package_version: str | None = None,
) -> dict[str, Any]:
    installed_version = exact_playwright_version()
    require(
        installed_version == PLAYWRIGHT_VERSION,
        f"Playwright {PLAYWRIGHT_VERSION} is required; found {installed_version}",
    )
    root = root.resolve()
    artifact_directory.mkdir(parents=True, exist_ok=True)
    sample_document = artifact_directory / "browser-input.png"
    generate_image(sample_document)
    fixture_ports = allocate_ports(3)
    base_url = f"http://127.0.0.1:{allocate_bridge_port()}"

    from playwright.sync_api import sync_playwright

    started_at = datetime.now(UTC)
    with prepare_bridge_host(
        root,
        artifact_directory,
        package_artifacts,
        package_version,
    ) as host:
        with FixtureServices("127.0.0.1", fixture_ports):
            with BridgeProcess(host, artifact_directory, base_url, fixture_ports) as bridge:
                bridge.wait_ready(timeout_seconds)
                with sync_playwright() as playwright:
                    browser = playwright.chromium.launch(headless=True)
                    try:
                        scenarios = [
                            run_context(
                                browser,
                                base_url,
                                LOCALES[culture],
                                {"width": width, "height": height},
                                sample_document,
                                artifact_directory,
                            )
                            for culture, width, height in WORKBENCH_SCENARIOS
                        ]
                    finally:
                        browser.close()
                fixture_requests = query_fixture_requests(fixture_ports)

    report = {
        "status": "passed",
        "playwrightVersion": installed_version,
        "hostMode": host.mode,
        "packageProof": host.package_proof,
        "baseUrl": base_url,
        "startedAt": started_at.isoformat(),
        "completedAt": datetime.now(UTC).isoformat(),
        "scenarios": scenarios,
        "fixtureRequestCounts": {
            processor_id: len(requests)
            for processor_id, requests in fixture_requests.items()
        },
    }
    (artifact_directory / "report.json").write_text(
        json.dumps(report, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )
    return report


def parse_args(argv: Sequence[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument(
        "--artifacts",
        type=Path,
        help="Task-owned artifact directory (default: .tmp/browser-workbench/<timestamp>-<pid>)",
    )
    parser.add_argument(
        "--package-artifacts",
        type=Path,
        help=(
            "Directory containing the three packed OCR .nupkg artifacts. When set, "
            "the gate builds and runs an isolated package-only host instead of the "
            "checked-in development bridge."
        ),
    )
    parser.add_argument(
        "--package-version",
        help="Exact package version for --package-artifacts (default: manifest version)",
    )
    parser.add_argument("--ready-timeout", type=float, default=120.0)
    return parser.parse_args(argv)


def main(argv: Sequence[str] | None = None) -> int:
    args = parse_args(argv)
    root = args.root.resolve()
    artifact_directory = args.artifacts
    if artifact_directory is None:
        stamp = datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
        artifact_directory = root / ".tmp" / "browser-workbench" / f"{stamp}-{os.getpid()}"
    elif not artifact_directory.is_absolute():
        artifact_directory = root / artifact_directory
    package_artifacts = args.package_artifacts
    if package_artifacts is not None and not package_artifacts.is_absolute():
        package_artifacts = root / package_artifacts
    try:
        report = run_gate(
            root,
            artifact_directory.resolve(),
            args.ready_timeout,
            package_artifacts.resolve() if package_artifacts is not None else None,
            args.package_version,
        )
    except (
        BrowserWorkbenchFailure,
        OSError,
        subprocess.SubprocessError,
        zipfile.BadZipFile,
    ) as exc:
        print(f"[FAIL] {exc}", file=sys.stderr)
        return 1
    print(
        f"[OK] OCR browser workbench passed {len(report['scenarios'])} localized viewport scenarios."
    )
    print(f"Artifacts: {artifact_directory.resolve()}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
