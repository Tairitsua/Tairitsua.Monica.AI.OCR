#!/usr/bin/env python3
"""Run the packaged .NET Paddle connector against one live local gateway.

The probe restores only the packed OCR artifacts, executes the public connector,
and captures the exact gateway result seen by that connector. Binary payloads are
replaced with a one-byte Base64 placeholder in the retained JSON while their
original lengths and SHA-256 digests are recorded separately. The provider-owned
``providerResult`` object is otherwise retained in full, subject to explicit size
limits, so upstream PaddleX 3.7 shape drift remains diagnosable.
"""

from __future__ import annotations

import argparse
import base64
import binascii
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from typing import Any, Mapping, Sequence
from urllib.parse import urlsplit

try:
    from scripts import verify_package_consumers
except ModuleNotFoundError:  # Direct ``python scripts/...`` invocation.
    import verify_package_consumers  # type: ignore[no-redef]


PROCESSOR_OCR = "paddle.pp-ocrv6"
PROCESSOR_STRUCTURE = "paddle.pp-structure-v3"
PROCESSOR_VL = "paddle.paddleocr-vl-1.6"
PROCESSORS = frozenset({PROCESSOR_OCR, PROCESSOR_STRUCTURE, PROCESSOR_VL})
CORE_PACKAGE = "Tairitsua.Monica.AI.OCR"
PROVIDER_PACKAGE = "Tairitsua.Monica.AI.OCR.PaddleOCR"
PADDLEX_VERSION = "3.7.0"
PADDLEOCR_VERSION = "3.7.0"
PADDLEX_COMMIT = "e0068ce0bfe75b2992e5b38d06a0393c70f887f7"
PADDLEOCR_COMMIT = "b03f46425e8ff4442b268ce449e3eef758146cd4"
DEFAULT_MAXIMUM_RESPONSE_BYTES = 128 * 1024 * 1024
DEFAULT_MAXIMUM_CAPTURE_BYTES = 8 * 1024 * 1024
MAXIMUM_BINARY_BYTES = 32 * 1024 * 1024
REDACTED_BASE64 = "AA=="
REDACTED_INPUT_PATH = "<redacted-input-path>"


class LiveProviderFailure(RuntimeError):
    """Raised when the packaged connector cannot prove the live provider path."""


def _require_mapping(value: Any, path: str) -> dict[str, Any]:
    if not isinstance(value, dict):
        raise LiveProviderFailure(f"{path} must be a JSON object")
    return value


def _json_pointer(parts: Sequence[str]) -> str:
    return "/" + "/".join(part.replace("~", "~0").replace("/", "~1") for part in parts)


def _redact_binary_payload(
    value: Any,
    path: tuple[str, ...],
    evidence: list[dict[str, Any]],
) -> None:
    payload = _require_mapping(value, _json_pointer(path))
    encoded = payload.get("data")
    if not isinstance(encoded, str) or not encoded:
        raise LiveProviderFailure(f"{_json_pointer((*path, 'data'))} must be non-empty Base64")
    try:
        decoded = base64.b64decode(encoded, validate=True)
    except (binascii.Error, ValueError) as exc:
        raise LiveProviderFailure(
            f"{_json_pointer((*path, 'data'))} is not valid Base64"
        ) from exc
    if not decoded or len(decoded) > MAXIMUM_BINARY_BYTES:
        raise LiveProviderFailure(
            f"{_json_pointer((*path, 'data'))} must decode to 1-{MAXIMUM_BINARY_BYTES} bytes"
        )
    evidence.append(
        {
            "jsonPointer": _json_pointer((*path, "data")),
            "decodedBytes": len(decoded),
            "sha256": hashlib.sha256(decoded).hexdigest(),
            "mediaType": payload.get("mediaType"),
            "fileName": payload.get("fileName"),
        }
    )
    payload["data"] = REDACTED_BASE64


def _redact_input_paths(value: Any) -> int:
    redacted = 0
    if isinstance(value, dict):
        for key, item in value.items():
            if key.replace("_", "").casefold() == "inputpath" and isinstance(item, str):
                value[key] = REDACTED_INPUT_PATH
                redacted += 1
            else:
                redacted += _redact_input_paths(item)
    elif isinstance(value, list):
        for item in value:
            redacted += _redact_input_paths(item)
    return redacted


def sanitize_gateway_result(
    raw: bytes,
    *,
    expected_processor: str,
    maximum_response_bytes: int = DEFAULT_MAXIMUM_RESPONSE_BYTES,
    maximum_capture_bytes: int = DEFAULT_MAXIMUM_CAPTURE_BYTES,
) -> tuple[bytes, dict[str, Any]]:
    """Return bounded schema-faithful JSON plus detached binary evidence."""

    if not raw or len(raw) > maximum_response_bytes:
        raise LiveProviderFailure(
            f"gateway result must contain 1-{maximum_response_bytes} bytes"
        )
    try:
        document = json.loads(raw)
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise LiveProviderFailure("gateway result is not valid UTF-8 JSON") from exc
    result = _require_mapping(document, "gateway result")
    if result.get("processorId") != expected_processor:
        raise LiveProviderFailure("gateway result processorId does not match the requested processor")
    if result.get("providerVersion") != PADDLEX_VERSION:
        raise LiveProviderFailure("gateway result providerVersion must be 3.7.0")
    pages = result.get("pages")
    if not isinstance(pages, list) or not pages:
        raise LiveProviderFailure("gateway result.pages must be a non-empty array")

    evidence: list[dict[str, Any]] = []
    redacted_paths = 0
    for index, page_value in enumerate(pages):
        page = _require_mapping(page_value, f"gateway result.pages[{index}]")
        provider_result = _require_mapping(
            page.get("providerResult"), f"gateway result.pages[{index}].providerResult"
        )
        redacted_paths += _redact_input_paths(provider_result)
        aligned = page.get("alignedPageImage")
        if aligned is not None:
            _redact_binary_payload(aligned, ("pages", str(index), "alignedPageImage"), evidence)
        resources = page.get("resources")
        if resources is not None:
            resources = _require_mapping(resources, f"gateway result.pages[{index}].resources")
            for name, resource in resources.items():
                _redact_binary_payload(
                    resource,
                    ("pages", str(index), "resources", str(name)),
                    evidence,
                )
        docx = page.get("docx")
        if docx is not None:
            _redact_binary_payload(docx, ("pages", str(index), "docx"), evidence)

    sanitized = (
        json.dumps(result, ensure_ascii=False, indent=2, sort_keys=True) + "\n"
    ).encode("utf-8")
    if len(sanitized) > maximum_capture_bytes:
        raise LiveProviderFailure(
            "sanitized gateway result exceeds the capture limit; refusing to truncate provider schema"
        )
    capture_evidence = {
        "schemaVersion": 1,
        "placeholderBase64": REDACTED_BASE64,
        "rawResultBytes": len(raw),
        "rawResultSha256": hashlib.sha256(raw).hexdigest(),
        "sanitizedResultBytes": len(sanitized),
        "sanitizedResultSha256": hashlib.sha256(sanitized).hexdigest(),
        "redactedInputPathCount": redacted_paths,
        "binaryPayloads": evidence,
    }
    return sanitized, capture_evidence


def validate_endpoint(value: str) -> str:
    parsed = urlsplit(value.strip())
    if (
        parsed.scheme not in {"http", "https"}
        or parsed.hostname not in {"127.0.0.1", "localhost", "::1"}
        or parsed.username is not None
        or parsed.password is not None
        or parsed.query
        or parsed.fragment
        or parsed.path.rstrip("/")
    ):
        raise LiveProviderFailure(
            "endpoint must be an absolute loopback HTTP(S) service-root URL"
        )
    return value.rstrip("/") + "/"


def render_project(package_version: str, target_framework: str) -> str:
    return f"""<Project Sdk=\"Microsoft.NET.Sdk\">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>{target_framework}</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include=\"{PROVIDER_PACKAGE}\" Version=\"[{package_version}]\" />
  </ItemGroup>
</Project>
"""


LIVE_PROBE_SOURCE = r'''using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Services;

return await LiveProbe.RunAsync(args);

internal static class LiveProbe
{
    private const string Ocr = "paddle.pp-ocrv6";
    private const string Structure = "paddle.pp-structure-v3";
    private const string VisionLanguage = "paddle.paddleocr-vl-1.6";
    private const int MaximumResponseBytes = 128 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    internal static async Task<int> RunAsync(string[] arguments)
    {
        if (arguments.Length != 7)
        {
            Console.Error.WriteLine(
                "usage: <processor> <endpoint> <input> <expected-pages> <raw-capture> <proof> <timeout-seconds>");
            return 2;
        }

        var processorId = arguments[0];
        var endpoint = new Uri(arguments[1], UriKind.Absolute);
        var inputPath = Path.GetFullPath(arguments[2]);
        var expectedPages = int.Parse(arguments[3], System.Globalization.CultureInfo.InvariantCulture);
        var rawCapturePath = Path.GetFullPath(arguments[4]);
        var proofPath = Path.GetFullPath(arguments[5]);
        var timeoutSeconds = int.Parse(arguments[6], System.Globalization.CultureInfo.InvariantCulture);
        var document = OcrDocument.Create(
            await File.ReadAllBytesAsync(inputPath),
            Path.GetFileName(inputPath));
        var progress = new RecordingProgress();
        using var factory = new CapturingHttpClientFactory(rawCapturePath, MaximumResponseBytes);

        Dictionary<string, object?> proof;
        object canonicalResult;
        if (processorId == Ocr)
        {
            var recognizer = new PaddleOcrV6Recognizer(
                factory,
                Options.Create(new ModulePaddleOcrV6Option
                {
                    BaseAddress = endpoint,
                    PollInterval = TimeSpan.FromMilliseconds(250),
                    RequestTimeout = TimeSpan.FromSeconds(timeoutSeconds),
                    MaximumResponseBytes = MaximumResponseBytes,
                }));
            await RequireHealthyAsync(recognizer.CheckHealthAsync);
            var result = await recognizer.RecognizeAsync(
                new OcrRecognitionRequest(
                    document,
                    new OcrRecognitionOptions(
                        preprocessing: OcrPreprocessingFeatures.DocumentOrientationClassification |
                                       OcrPreprocessingFeatures.DocumentUnwarping |
                                       OcrPreprocessingFeatures.TextLineOrientation)),
                progress);
            canonicalResult = result;
            proof = RecognitionProof(result);
        }
        else
        {
            var preprocessing = OcrPreprocessingFeatures.DocumentOrientationClassification |
                                OcrPreprocessingFeatures.DocumentUnwarping;
            var request = new DocumentParsingRequest(
                document,
                new DocumentParsingOptions(
                    preprocessing: processorId == Structure
                        ? preprocessing | OcrPreprocessingFeatures.TextLineOrientation
                        : preprocessing,
                    requestedFeatures: DocumentParsingFeatures.Text |
                                       DocumentParsingFeatures.Tables |
                                       DocumentParsingFeatures.Formulas |
                                       DocumentParsingFeatures.Charts |
                                       DocumentParsingFeatures.Seals |
                                       DocumentParsingFeatures.Images,
                    requestedExports: DocumentExportFormats.Markdown | DocumentExportFormats.Docx));
            DocumentParsingResult result;
            if (processorId == Structure)
            {
                var parser = new PaddleStructureV3Parser(
                    factory,
                    Options.Create(new ModulePaddleStructureV3Option
                    {
                        BaseAddress = endpoint,
                        PollInterval = TimeSpan.FromMilliseconds(250),
                        RequestTimeout = TimeSpan.FromSeconds(timeoutSeconds),
                        MaximumResponseBytes = MaximumResponseBytes,
                    }));
                await RequireHealthyAsync(parser.CheckHealthAsync);
                result = await parser.ParseAsync(request, progress);
            }
            else if (processorId == VisionLanguage)
            {
                var parser = new PaddleOcrVl16Parser(
                    factory,
                    Options.Create(new ModulePaddleOcrVl16Option
                    {
                        BaseAddress = endpoint,
                        PollInterval = TimeSpan.FromMilliseconds(250),
                        RequestTimeout = TimeSpan.FromSeconds(timeoutSeconds),
                        MaximumResponseBytes = MaximumResponseBytes,
                    }));
                await RequireHealthyAsync(parser.CheckHealthAsync);
                result = await parser.ParseAsync(request, progress);
            }
            else
            {
                throw new ArgumentException($"Unsupported processor: {processorId}");
            }
            canonicalResult = result;
            proof = ParsingProof(result);
        }

        var canonicalJson = JsonSerializer.Serialize(canonicalResult, canonicalResult.GetType(), JsonOptions);
        if (canonicalJson.Contains("providerResult", StringComparison.OrdinalIgnoreCase) ||
            canonicalJson.Contains("\"data\":", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Canonical JSON contains provider or embedded binary data");
        }
        var canonicalBytes = Encoding.UTF8.GetBytes(canonicalJson);
        proof["schemaVersion"] = 1;
        proof["processorId"] = processorId;
        proof["providerVersion"] = "3.7.0";
        proof["expectedPages"] = expectedPages;
        proof["canonicalJsonBytes"] = canonicalBytes.Length;
        proof["canonicalJsonSha256"] = Convert.ToHexStringLower(SHA256.HashData(canonicalBytes));
        proof["progress"] = progress.Values.Select(value => new
        {
            stage = value.Stage.ToString(),
            accuracy = value.Accuracy.ToString(),
            value.CompletedUnits,
            value.TotalUnits,
            unit = value.Unit?.ToString(),
            elapsedMilliseconds = value.Elapsed.TotalMilliseconds,
            estimatedRemainingMilliseconds = value.EstimatedRemaining?.TotalMilliseconds,
        }).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(proofPath)!);
        await File.WriteAllTextAsync(proofPath, JsonSerializer.Serialize(proof, JsonOptions));
        return 0;
    }

    private static async Task RequireHealthyAsync(
        Func<CancellationToken, ValueTask<OcrProcessorHealth>> probe)
    {
        var health = await probe(CancellationToken.None);
        if (!health.IsAvailable)
        {
            throw new InvalidOperationException("The live Paddle gateway did not pass connector health validation");
        }
    }

    private static Dictionary<string, object?> RecognitionProof(OcrRecognitionResult result)
    {
        var regions = result.Pages.SelectMany(page => page.Regions).ToArray();
        return new Dictionary<string, object?>
        {
            ["operation"] = "recognition",
            ["pageCount"] = result.Pages.Count,
            ["elementCount"] = regions.Length,
            ["polygonVertexCount"] = regions.Sum(region => region.Polygon.Points.Count),
            ["reportedConfidenceCount"] = regions.Count(region => region.Confidence is not null),
            ["alignedPageCount"] = result.Pages.Count(page => page.AlignedVisual is not null),
            ["resourceCount"] = result.Resources.Count,
            ["resourceBytes"] = result.Resources.Sum(resource => (long)resource.Length),
            ["durationMilliseconds"] = result.RecognitionDuration.TotalMilliseconds,
        };
    }

    private static Dictionary<string, object?> ParsingProof(DocumentParsingResult result)
    {
        var blocks = result.Pages.SelectMany(page => page.Blocks).ToArray();
        return new Dictionary<string, object?>
        {
            ["operation"] = "documentParsing",
            ["pageCount"] = result.Pages.Count,
            ["elementCount"] = blocks.Length,
            ["polygonVertexCount"] = blocks.Sum(block => block.Polygon.Points.Count),
            ["reportedConfidenceCount"] = blocks.Count(block => block.Confidence is not null),
            ["blockKinds"] = blocks.GroupBy(block => block.Kind.ToString())
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal),
            ["alignedPageCount"] = result.Pages.Count(page => page.AlignedVisual is not null),
            ["resourceCount"] = result.Resources.Count,
            ["resourceBytes"] = result.Resources.Sum(resource => (long)resource.Length),
            ["markdownCharacters"] = result.Markdown?.Length ?? 0,
            ["durationMilliseconds"] = result.ParsingDuration.TotalMilliseconds,
        };
    }
}

internal sealed class RecordingProgress : IProgress<OcrOperationProgress>
{
    private readonly List<OcrOperationProgress> _values = [];

    internal IReadOnlyList<OcrOperationProgress> Values => _values;

    public void Report(OcrOperationProgress value) => _values.Add(value);
}

internal sealed class CapturingHttpClientFactory : IHttpClientFactory, IDisposable
{
    private readonly HttpClient _client;

    internal CapturingHttpClientFactory(string capturePath, int maximumBytes)
    {
        _client = new HttpClient(new ResultCaptureHandler(capturePath, maximumBytes), true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public HttpClient CreateClient(string name) => _client;

    public void Dispose() => _client.Dispose();
}

internal sealed class ResultCaptureHandler(string capturePath, int maximumBytes) : DelegatingHandler(
    new SocketsHttpHandler { AllowAutoRedirect = false })
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode ||
            request.Method != HttpMethod.Get ||
            request.RequestUri?.AbsolutePath.EndsWith("/result", StringComparison.Ordinal) != true)
        {
            return response;
        }

        var original = response.Content;
        await using var source = await original.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (true)
        {
            var count = await source.ReadAsync(chunk, cancellationToken);
            if (count == 0)
            {
                break;
            }
            if (buffer.Length + count > maximumBytes)
            {
                throw new InvalidDataException("Gateway result exceeds the live-probe capture limit");
            }
            await buffer.WriteAsync(chunk.AsMemory(0, count), cancellationToken);
        }

        var bytes = buffer.ToArray();
        var replacement = new ByteArrayContent(bytes);
        foreach (var header in original.Headers)
        {
            replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        response.Content = replacement;
        original.Dispose();
        Directory.CreateDirectory(Path.GetDirectoryName(capturePath)!);
        await File.WriteAllBytesAsync(capturePath, bytes, cancellationToken);
        return response;
    }
}
'''


def _write_consumer(
    directory: Path,
    *,
    package_version: str,
    target_framework: str,
    local_source: str,
) -> Path:
    directory.mkdir(parents=True)
    project = directory / "LiveProviderProbe.csproj"
    project_text = render_project(package_version, target_framework)
    if "ProjectReference" in project_text:
        raise LiveProviderFailure("generated live provider probe contains ProjectReference")
    project.write_text(project_text, encoding="utf-8", newline="\n")
    (directory / "Program.cs").write_text(
        LIVE_PROBE_SOURCE, encoding="utf-8", newline="\n"
    )
    (directory / "NuGet.Config").write_text(
        verify_package_consumers.render_nuget_config(local_source),
        encoding="utf-8",
        newline="\n",
    )
    return project


def _write_atomic(path: Path, value: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, prefix=f".{path.name}.", delete=False) as stream:
        temporary = Path(stream.name)
        stream.write(value)
        stream.flush()
        os.fsync(stream.fileno())
    temporary.replace(path)


def _capture_directory(root: Path, processor_id: str) -> Path:
    return root / processor_id.replace(".", "-")


def _validate_proof(proof: Any, *, processor_id: str, expected_pages: int) -> dict[str, Any]:
    document = _require_mapping(proof, "mapper proof")
    if document.get("schemaVersion") != 1:
        raise LiveProviderFailure("mapper proof schemaVersion must be 1")
    if document.get("processorId") != processor_id or document.get("providerVersion") != PADDLEX_VERSION:
        raise LiveProviderFailure("mapper proof processor/provider identity is invalid")
    if document.get("pageCount") != expected_pages or document.get("expectedPages") != expected_pages:
        raise LiveProviderFailure("packaged connector returned an unexpected page count")

    def require_non_negative_integer(name: str, *, positive: bool = False) -> int:
        value = document.get(name)
        minimum = 1 if positive else 0
        if isinstance(value, bool) or not isinstance(value, int) or value < minimum:
            qualifier = "positive" if positive else "non-negative"
            raise LiveProviderFailure(f"mapper proof {name} must be a {qualifier} integer")
        return value

    require_non_negative_integer("elementCount", positive=True)
    require_non_negative_integer("polygonVertexCount", positive=True)
    confidence_count = require_non_negative_integer("reportedConfidenceCount")
    require_non_negative_integer("resourceCount", positive=True)
    require_non_negative_integer("resourceBytes", positive=True)
    if document.get("alignedPageCount") != expected_pages:
        raise LiveProviderFailure("packaged connector did not retain an aligned visual for every page")

    expected_operation = "recognition" if processor_id == PROCESSOR_OCR else "documentParsing"
    if document.get("operation") != expected_operation:
        raise LiveProviderFailure("mapper proof operation does not match the selected processor")
    if processor_id == PROCESSOR_OCR and confidence_count < 1:
        raise LiveProviderFailure("PP-OCRv6 mapper proof contains no provider-reported confidence")
    if processor_id == PROCESSOR_VL and confidence_count != 0:
        raise LiveProviderFailure("PaddleOCR-VL mapper proof must not synthesize confidence")
    if processor_id != PROCESSOR_OCR:
        block_kinds = document.get("blockKinds")
        if not isinstance(block_kinds, dict) or not block_kinds or any(
            not isinstance(name, str) or
            isinstance(count, bool) or
            not isinstance(count, int) or
            count < 1
            for name, count in block_kinds.items()
        ):
            raise LiveProviderFailure("document parser mapper proof contains no typed block kinds")

    progress = document.get("progress")
    if not isinstance(progress, list) or not progress:
        raise LiveProviderFailure("mapper proof contains no connector progress observations")
    elapsed = -1.0
    observed_stages: set[str] = set()
    for index, item in enumerate(progress):
        observation = _require_mapping(item, f"mapper proof.progress[{index}]")
        current_elapsed = observation.get("elapsedMilliseconds")
        if (
            isinstance(current_elapsed, bool) or
            not isinstance(current_elapsed, (int, float)) or
            current_elapsed < elapsed
        ):
            raise LiveProviderFailure("mapper proof progress elapsed time is not monotonic")
        elapsed = float(current_elapsed)
        stage = observation.get("stage")
        accuracy = observation.get("accuracy")
        if not isinstance(stage, str) or not isinstance(accuracy, str):
            raise LiveProviderFailure("mapper proof progress stage/accuracy is invalid")
        observed_stages.add(stage)
        estimated = observation.get("estimatedRemainingMilliseconds")
        if estimated is not None and (
            stage != "Analyzing" or
            accuracy != "Measured" or
            not isinstance(estimated, (int, float)) or
            isinstance(estimated, bool) or
            estimated < 0 or
            not isinstance(observation.get("completedUnits"), int) or
            observation["completedUnits"] < 1 or
            not isinstance(observation.get("totalUnits"), int) or
            observation["completedUnits"] >= observation["totalUnits"]
        ):
            raise LiveProviderFailure("mapper proof contains an invalid estimated remaining time")
    if not {"Uploading", "Queued", "Finalizing"}.issubset(observed_stages):
        raise LiveProviderFailure("mapper proof is missing required connector progress stages")

    if document["polygonVertexCount"] < 3:
        raise LiveProviderFailure("packaged connector produced no valid polygon geometry")
    digest = document.get("canonicalJsonSha256")
    if not isinstance(digest, str) or len(digest) != 64 or any(character not in "0123456789abcdef" for character in digest):
        raise LiveProviderFailure("mapper proof canonical JSON digest is invalid")
    if (
        isinstance(document.get("canonicalJsonBytes"), bool) or
        not isinstance(document.get("canonicalJsonBytes"), int) or
        document["canonicalJsonBytes"] < 2
    ):
        raise LiveProviderFailure("mapper proof canonical JSON size is invalid")
    if (
        isinstance(document.get("durationMilliseconds"), bool) or
        not isinstance(document.get("durationMilliseconds"), (int, float)) or
        document["durationMilliseconds"] < 0
    ):
        raise LiveProviderFailure("mapper proof operation duration is invalid")
    return document


def verify_live_provider(
    root: Path,
    artifacts_directory: Path,
    capture_directory: Path,
    *,
    package_version_override: str | None,
    processor_id: str,
    endpoint: str,
    input_path: Path,
    expected_pages: int,
    timeout_seconds: int,
) -> Path:
    if processor_id not in PROCESSORS:
        raise LiveProviderFailure(f"unsupported processor: {processor_id}")
    endpoint = validate_endpoint(endpoint)
    if expected_pages < 1 or expected_pages > 10:
        raise LiveProviderFailure("expected-pages must be between one and ten")
    if timeout_seconds < 1 or timeout_seconds > 3600:
        raise LiveProviderFailure("timeout-seconds must be between one and 3600")
    if not input_path.is_file() or input_path.stat().st_size < 1:
        raise LiveProviderFailure(f"input document does not exist or is empty: {input_path}")

    manifest_version, target_framework, package_ids = (
        verify_package_consumers.load_repository_contract(root)
    )
    package_version = package_version_override or manifest_version
    required_package_ids = (CORE_PACKAGE, PROVIDER_PACKAGE)
    if any(package_id not in package_ids for package_id in required_package_ids):
        raise LiveProviderFailure("repository manifest does not declare the core and Paddle provider packages")
    artifacts = verify_package_consumers.locate_artifacts(
        artifacts_directory, required_package_ids, package_version
    )
    if PROVIDER_PACKAGE not in artifacts:
        raise LiveProviderFailure(f"missing packed provider artifact: {PROVIDER_PACKAGE}")

    dotnet = os.environ.get("DOTNET_HOST_PATH") or shutil.which("dotnet")
    if not dotnet:
        raise LiveProviderFailure("dotnet executable was not found")
    windows_dotnet = verify_package_consumers._is_windows_dotnet(dotnet)
    local_source = verify_package_consumers._format_source_path(
        artifacts_directory, windows_dotnet
    )
    capture_target = _capture_directory(capture_directory, processor_id)
    capture_target.mkdir(parents=True, exist_ok=True)
    for name in (
        "gateway-result.sanitized.json",
        "mapper-proof.json",
        "capture-manifest.json",
    ):
        (capture_target / name).unlink(missing_ok=True)
    input_digest = hashlib.sha256(input_path.read_bytes()).hexdigest()

    temporary_parent = root / ".tmp"
    temporary_parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="ocr-live-provider-", dir=temporary_parent) as value:
        temporary = Path(value)
        (temporary / "Directory.Build.props").write_text(
            "<Project />\n", encoding="utf-8", newline="\n"
        )
        consumer = temporary / "consumer"
        project = _write_consumer(
            consumer,
            package_version=package_version,
            target_framework=target_framework,
            local_source=local_source,
        )
        verify_package_consumers._run_dotnet(
            [
                dotnet,
                "restore",
                project.name,
                "--configfile",
                "NuGet.Config",
                "--packages",
                "packages",
                "--no-cache",
                "--force",
                "--disable-parallel",
            ],
            consumer,
        )
        verify_package_consumers.verify_restored_packages(
            consumer, PROVIDER_PACKAGE, package_version, local_source
        )
        verify_package_consumers._run_dotnet(
            [
                dotnet,
                "build",
                project.name,
                "--configuration",
                "Release",
                "--no-restore",
                "--nologo",
            ],
            consumer,
        )

        raw_capture = temporary / "raw-gateway-result.json"
        mapper_proof = temporary / "mapper-proof.json"
        run_arguments = [
            dotnet,
            "run",
            "--project",
            project.name,
            "--configuration",
            "Release",
            "--no-build",
            "--",
            processor_id,
            endpoint,
            verify_package_consumers._format_source_path(input_path, windows_dotnet),
            str(expected_pages),
            verify_package_consumers._format_source_path(raw_capture, windows_dotnet),
            verify_package_consumers._format_source_path(mapper_proof, windows_dotnet),
            str(timeout_seconds),
        ]
        completed = subprocess.run(
            run_arguments,
            cwd=consumer,
            check=False,
            capture_output=True,
            text=True,
            timeout=timeout_seconds + 60,
        )

        capture_manifest: dict[str, Any] = {
            "schemaVersion": 1,
            "capturedAtUtc": datetime.now(timezone.utc).isoformat(),
            "processorId": processor_id,
            "providerVersion": PADDLEX_VERSION,
            "paddleXVersion": PADDLEX_VERSION,
            "paddleOcrVersion": PADDLEOCR_VERSION,
            "packageId": PROVIDER_PACKAGE,
            "packageVersion": package_version,
            "packageArtifacts": {
                package_id: {
                    "fileName": artifact.name,
                    "bytes": artifact.stat().st_size,
                    "sha256": hashlib.sha256(artifact.read_bytes()).hexdigest(),
                }
                for package_id, artifact in sorted(artifacts.items())
            },
            "paddleXCommit": PADDLEX_COMMIT,
            "paddleOcrCommit": PADDLEOCR_COMMIT,
            "modelProvenanceLockSha256": hashlib.sha256(
                (root / "containers" / "paddleocr" / "model-provenance.lock.json").read_bytes()
            ).hexdigest(),
            "inputFileName": input_path.name,
            "inputBytes": input_path.stat().st_size,
            "inputSha256": input_digest,
            "expectedPages": expected_pages,
            "mapperStatus": "passed" if completed.returncode == 0 else "failed",
        }
        if raw_capture.is_file():
            sanitized, evidence = sanitize_gateway_result(
                raw_capture.read_bytes(), expected_processor=processor_id
            )
            _write_atomic(capture_target / "gateway-result.sanitized.json", sanitized)
            capture_manifest["gatewayCapture"] = evidence
        else:
            capture_manifest["gatewayCapture"] = None

        if completed.returncode != 0:
            diagnostic = "\n".join(
                part.strip() for part in (completed.stdout, completed.stderr) if part.strip()
            )
            capture_manifest["mapperDiagnostic"] = diagnostic[-4000:]
            _write_atomic(
                capture_target / "capture-manifest.json",
                (json.dumps(capture_manifest, ensure_ascii=False, indent=2, sort_keys=True) + "\n").encode("utf-8"),
            )
            raise LiveProviderFailure(
                f"packaged connector failed ({completed.returncode}); sanitized capture retained at {capture_target}"
            )
        if not raw_capture.is_file():
            raise LiveProviderFailure(
                "packaged connector completed without exposing the exact gateway result"
            )
        if not mapper_proof.is_file():
            raise LiveProviderFailure("packaged connector did not write its mapper proof")
        try:
            proof = _validate_proof(
                json.loads(mapper_proof.read_text(encoding="utf-8")),
                processor_id=processor_id,
                expected_pages=expected_pages,
            )
        except json.JSONDecodeError as exc:
            raise LiveProviderFailure("mapper proof is not valid JSON") from exc
        _write_atomic(
            capture_target / "mapper-proof.json",
            (json.dumps(proof, ensure_ascii=False, indent=2, sort_keys=True) + "\n").encode("utf-8"),
        )
        capture_manifest["mapperProofSha256"] = hashlib.sha256(
            (capture_target / "mapper-proof.json").read_bytes()
        ).hexdigest()
        _write_atomic(
            capture_target / "capture-manifest.json",
            (json.dumps(capture_manifest, ensure_ascii=False, indent=2, sort_keys=True) + "\n").encode("utf-8"),
        )
    return capture_target


def _build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", required=True, type=Path)
    parser.add_argument("--artifacts", required=True, type=Path)
    parser.add_argument("--capture-directory", required=True, type=Path)
    parser.add_argument("--package-version")
    parser.add_argument("--processor", required=True, choices=sorted(PROCESSORS))
    parser.add_argument("--endpoint", required=True)
    parser.add_argument("--input", required=True, type=Path)
    parser.add_argument("--expected-pages", required=True, type=int)
    parser.add_argument("--timeout-seconds", type=int, default=1800)
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    arguments = _build_parser().parse_args(argv)
    try:
        destination = verify_live_provider(
            arguments.root.resolve(),
            arguments.artifacts.resolve(),
            arguments.capture_directory.resolve(),
            package_version_override=arguments.package_version,
            processor_id=arguments.processor,
            endpoint=arguments.endpoint,
            input_path=arguments.input.resolve(),
            expected_pages=arguments.expected_pages,
            timeout_seconds=arguments.timeout_seconds,
        )
    except (
        LiveProviderFailure,
        verify_package_consumers.ConsumerVerificationFailure,
        OSError,
        subprocess.SubprocessError,
    ) as exc:
        print(f"FAIL {exc}", file=sys.stderr)
        return 1
    print(
        f"PASS packaged-provider processor={arguments.processor} capture={destination}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
