# Tairitsua.Monica.AI.OCR

<p align="center">
  <img src="https://raw.githubusercontent.com/Tairitsua/Tairitsua.Monica.AI.OCR/main/monica-compatibility-mark.png" alt="Monica Compatibility Mark" width="128" />
</p>

<p align="center">
  <a href="https://www.nuget.org/packages/Tairitsua.Monica.AI.OCR"><img src="https://img.shields.io/nuget/vpre/Tairitsua.Monica.AI.OCR.svg" alt="NuGet"></a>
  <a href="https://github.com/Tairitsua/Tairitsua.Monica.AI.OCR/actions/workflows/ci.yml"><img src="https://github.com/Tairitsua/Tairitsua.Monica.AI.OCR/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-10B981.svg" alt="License: MIT"></a>
</p>

<p align="center">
  English | <a href="README.zh_CN.md">简体中文</a>
</p>

Provider-neutral text recognition and document parsing for Monica, with three
PaddleOCR 3.7 processors, progress-aware companion services, and a localized
visual review workbench.

> Monica compatibility is self-attested by the publisher. This community package is independently maintained and is not affiliated with, endorsed by, or supported by the Monica project.

The three NuGet packages share version `0.1.0-alpha.2`:

| Package | Purpose |
| --- | --- |
| `Tairitsua.Monica.AI.OCR` | Provider-neutral processor catalog, application service interfaces, typed recognition/parsing contracts, progress, geometry, and results |
| `Tairitsua.Monica.AI.OCR.PaddleOCR` | One connector package containing additive PP-OCRv6, PP-StructureV3, and PaddleOCR-VL-1.6 Monica modules |
| `Tairitsua.Monica.AI.OCR.UI` | Localized, provider-neutral `/ai-ocr` test and review workbench |

All projects consume Monica `1.0.0-rc.12` packages from NuGet. There is no local
Monica source override.

## Workbench preview

The package-only browser gate exercises the same responsive, localized
workbench that ships in the UI NuGet package.

### Desktop

<p align="center">
  <img src="https://raw.githubusercontent.com/Tairitsua/Tairitsua.Monica.AI.OCR/main/docs/images/ocr-workbench-en-desktop.png" alt="OCR workbench in English at desktop width" width="49%" />
  <img src="https://raw.githubusercontent.com/Tairitsua/Tairitsua.Monica.AI.OCR/main/docs/images/ocr-workbench-zh-desktop.png" alt="OCR workbench in Simplified Chinese at desktop width" width="49%" />
</p>

### Narrow viewport

<p align="center">
  <img src="https://raw.githubusercontent.com/Tairitsua/Tairitsua.Monica.AI.OCR/main/docs/images/ocr-workbench-en-mobile.png" alt="OCR workbench in English at narrow width" width="366" />
  <img src="https://raw.githubusercontent.com/Tairitsua/Tairitsua.Monica.AI.OCR/main/docs/images/ocr-workbench-zh-mobile.png" alt="OCR workbench in Simplified Chinese at narrow width" width="366" />
</p>

## Choose a processor

The three stable processor IDs are deliberately operation-specific:

| Processor ID | Operation | Best for | Runtime | Confidence |
| --- | --- | --- | --- | --- |
| `paddle.pp-ocrv6` | Text recognition | Fast multilingual text, polygons, and reading order | CPU or NVIDIA | Provider-reported per region |
| `paddle.pp-structure-v3` | Document parsing | Deterministic layout, tables, formulas, charts, seals, Markdown, and DOCX | CPU or NVIDIA | Provider-reported where upstream supplies it |
| `paddle.paddleocr-vl-1.6` | Semantic document parsing | Complex semantic layouts through the 0.9B PaddleOCR-VL model | NVIDIA only; pipeline plus vLLM | `null` when the VLM does not report it |

PP-OCRv6 Medium advertises automatic output coverage for 50 languages. They all
use the same unified v6 recognition model, so the provider does not expose a
misleading request-time language selector. Language coverage and selectable
language hints are separate capabilities in the public API.

Model roles follow the [PaddleOCR 3.7 repository](https://github.com/PaddlePaddle/PaddleOCR),
the [official serving API mapping](https://www.paddleocr.ai/latest/en/version3.x/inference_deployment/serving/paddleocr_official_api/python.html),
and the [PaddleOCR-VL-1.6 description](https://www.paddleocr.ai/main/en/version3.x/algorithm/PaddleOCR-VL/PaddleOCR-VL-1.6.html).

## Host setup

Install the packages required by the host:

```bash
dotnet add package Tairitsua.Monica.AI.OCR.PaddleOCR --version 0.1.0-alpha.2
dotnet add package Tairitsua.Monica.AI.OCR.UI --version 0.1.0-alpha.2
```

The provider package brings in the core abstractions transitively. Register any
combination of processors; registrations are additive and duplicate stable IDs
fail during host startup.

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;
using Tairitsua.Monica.AI.OCR.UI.Modules;

builder.AddMonica(monica =>
{
    var ocr = monica.AddOcr(options =>
        {
            options.MaximumInputBytes = 20 * 1024 * 1024;
            options.MaximumPageCount = 10;
        });
    ocr.UsePaddleOcrV6Provider(options =>
        options.BaseAddress = new Uri("http://127.0.0.1:8081/"));
    ocr.UsePaddleStructureV3Provider(options =>
        options.BaseAddress = new Uri("http://127.0.0.1:8083/"));
    ocr.UsePaddleOcrVl16Provider(options =>
        options.BaseAddress = new Uri("http://127.0.0.1:8084/"));

    monica.AddOcrUI();
    monica.AddUIShell()
        .AddRouteRedirect("/", "/ai-ocr");
});
```

The explicit addresses above match the GPU-only Compose profiles. The
`.UsePaddleOcrProviders()` convenience method retains the package defaults on
ports 8080/8082/8084 for CPU-first or mixed local deployments.

### Input and result limits

The Monica host owns the limits that apply consistently across processors. The
workbench displays their effective values beside the document picker.

| Host option | Default | Valid range |
| --- | ---: | ---: |
| `MaximumInputBytes` | 20 MiB | 1 KiB–100 MiB |
| `MaximumPageCount` | 10 pages | 1–1,000 pages |

The sample Bridge binds these values from `Ocr:Limits` in `appsettings.json`;
normal ASP.NET Core overrides such as
`Ocr__Limits__MaximumInputBytes=52428800` work as expected.

Paddle companion containers independently protect decoded images. Their
defaults are configurable with `OCR_MAX_INPUT_BYTES` (20 MiB),
`OCR_MAX_PAGES` (10), `OCR_MAX_PAGE_DIMENSION` (16,384 px),
`OCR_MAX_PAGE_PIXELS` (50,000,000), and `OCR_MAX_DOCUMENT_PIXELS`
(100,000,000). Keep the shared byte/page values aligned with the Monica host.
When any limit is exceeded, the client reports the specific limit category and
threshold instead of a generic HTTP 413 message.

## Application API (interfaces)

Text recognition and structured parsing are intentionally separate operations.
Application and module code injects `IOcrRecognitionService` or
`IDocumentParsingService` and selects a processor by stable ID.

```csharp
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;

var progress = new Progress<OcrOperationProgress>(update =>
{
    // update.Accuracy distinguishes measured, estimated, and indeterminate data.
    // ETA is populated only after at least one page has completed.
});

var recognition = await recognitionService.RecognizeAsync(
    "paddle.pp-ocrv6",
    await File.ReadAllBytesAsync("invoice.png", cancellationToken),
    "invoice.png",
    new OcrRecognitionOptions(
        minimumConfidence: OcrConfidence.FromRatio(0.6),
        preprocessing:
            OcrPreprocessingFeatures.DocumentOrientationClassification |
            OcrPreprocessingFeatures.DocumentUnwarping |
            OcrPreprocessingFeatures.TextLineOrientation),
    progress,
    cancellationToken);

var parsed = await documentParsingService.ParseAsync(
    "paddle.pp-structure-v3",
    await File.ReadAllBytesAsync("report.pdf", cancellationToken),
    "report.pdf",
    new DocumentParsingOptions(
        requestedFeatures:
            DocumentParsingFeatures.Tables |
            DocumentParsingFeatures.Formulas,
        requestedExports:
            DocumentExportFormats.Markdown |
            DocumentExportFormats.Docx),
    progress,
    cancellationToken);
```

These services validate the selected processor, input limits, format, language
hints, preprocessing flags, requested parser features, and exports before
delegating to the configured provider. They return typed results and report
stable failures as `OcrException`; caller-requested cancellation remains an
`OperationCanceledException` and propagates to the connector and companion
job.

`OcrRecognitionFacade` and `DocumentParsingFacade` are presentation adapters
used by the UI boundary. Each Facade depends on the corresponding public
service interface and translates failures into presentation-safe Monica
`Res<T>` values. Application and module consumers do not need to use the
Facades.

Every parsing page always carries ordered blocks and polygon geometry; layout
and reading order are baseline result semantics, not an optional feature flag.
`requestedFeatures` filters typed content such as tables, formulas, charts,
seals, and images without disabling the provider's required internal layout
analysis.

## Provider and cross-module contracts

Provider authors implement the public contracts in
`Tairitsua.Monica.AI.OCR.Abstractions`. Every provider implements
`IOcrProcessor`; a recognition provider also implements `IOcrRecognizer`, and a
structured document provider implements `IDocumentParser`. A single provider
may implement both capability interfaces. Register the implementation through
`ModuleRegistration<ModuleOcr, ModuleOcrOption>.AddProcessor<TProcessor>()`.

When another Monica module integrates with OCR, it consumes
`IOcrRecognitionService` or `IDocumentParsingService` plus the data types from
`Models`. `IOcrRecognizer` and `IDocumentParser` are provider implementation
contracts. Facades remain presentation/UI adapters and are not the primary
cross-module API.

## Progress and result contract

Both operations report the same honest progress model:

- stages are `Uploading`, `Queued`, `Analyzing`, `Finalizing`, and `Completed`;
- uploaded bytes and completed pages are measured;
- fractions are bounded and monotonic within a stage;
- ETA is explicitly estimated from the current job and appears only after the
  first page completes;
- a one-page analysis stays indeterminate until it finishes; and
- neither percentages nor confidence values are fabricated.

Recognition returns ordered pages and text regions with stable element IDs,
arbitrary validated polygons, optional provider confidence, aggregate
statistics over reported values, and total recognition time. Parsing returns
ordered typed text, table, formula, chart, seal, image, key-value, or unknown
blocks, plus Markdown, safe binary resources, optional upstream DOCX, and total
parsing time.

Every page declares its input raster dimensions and required coordinate extent.
An overlay is safe only when the provider also returns a processed page raster
aligned to that extent. Consumers must disable overlays when no aligned raster
exists; processed geometry must never be drawn over an unaligned source image.
Canonical JSON excludes raw Paddle payloads and embedded Base64 resources.

## Async companion-service protocol

NuGet is a poor vehicle for Python runtimes, native Paddle libraries, multi-GB
models, and CUDA variants. The connector therefore stays small and talks to a
version-matched OCI companion service:

```text
POST   /v1/jobs              multipart local file plus typed JSON options
GET    /v1/jobs/{id}         state, stage, page counts, timestamps, failure
GET    /v1/jobs/{id}/result  completed provider response and resources
DELETE /v1/jobs/{id}         queued cancellation or next safe page boundary
```

Status and result GETs retry a transport `HttpRequestException` with no HTTP
status at most twice, after 200 ms and 400 ms. Each retry reads the same job
within the original end-to-end deadline and honors cancellation. The connector
does not retry uploads, cancellation requests, HTTP error responses, or invalid
JSON/protocol results. A failed upload must not be automatically resubmitted.

Remote URL inputs are forbidden. Each service runs one inference worker with a
bounded four-job queue, accepts at most 20 MiB and ten pages, retains in-memory
results for 15 minutes, cleans temporary files, and persists no document data.

## Layered OCI images

All six `linux/amd64` targets are built through `docker-bake.hcl`. Model assets
are included in immutable layers, so service startup does not download models.

| Bake target / tag suffix | Accelerator | Service |
| --- | --- | --- |
| `pp-ocrv6-cpu-amd64` | CPU | PP-OCRv6 gateway |
| `pp-ocrv6-nvidia-cu126-amd64` | NVIDIA CUDA 12.6 | PP-OCRv6 gateway |
| `pp-structure-v3-cpu-amd64` | CPU | PP-StructureV3 gateway |
| `pp-structure-v3-nvidia-cu126-amd64` | NVIDIA CUDA 12.6 | PP-StructureV3 gateway |
| `paddleocr-vl-1-6-nvidia-cu126-amd64` | NVIDIA CUDA 12.6 | PaddleOCR-VL pipeline/gateway |
| `paddleocr-vl-1-6-vllm-nvidia-cu128-amd64` | NVIDIA CUDA 12.8 | PaddleOCR-VL vLLM sidecar |

The vLLM sidecar is intentionally labeled `cu128`: PaddleX 3.7's
`genai-vllm-server` integration pins vLLM `0.10.2`, Torch `2.8.0`, and its
CUDA 12.8 dependency family. The sidecar builds that upstream-compatible stack
from a digest-pinned Python 3.10 base using a reviewed, fully hash-locked wheel
graph; PaddleX supplies the compatible PaddleOCR-VL model plugin. The Paddle
pipeline remains on the pinned CUDA 12.6 PaddlePaddle wheel.
NVIDIA Container Toolkit and a compatible host driver are required for every
GPU target. GPU images fail fast without a visible CUDA device and never fall
back to CPU.

The sidecar embeds
[`paddleocr-vl-1.6-vllm.yaml`](containers/paddleocr/paddleocr-vl-1.6-vllm.yaml),
whose only effective override is `gpu-memory-utilization: 0.7`. PaddleX 3.7's
0.5 default loaded the BF16 0.9B model on the local RTX A2000 12GB but left no
KV-cache blocks. The pinned 0.7 profile kept the upstream 16,384-token context,
no quantization, and every other default; it provided 2.22 GiB of KV cache and
passed four-page inference plus page-boundary cancellation. Combined pipeline
and sidecar use peaked near 11.6 GiB, leaving roughly 0.5 GiB free, so this card
must not share GPU memory with another workload.

Build the complete matrix:

```bash
docker buildx bake --file docker-bake.hcl
```

`PYPI_INDEX_URL` may point Bake at a trusted local or regional Python package
mirror. The default remains `https://pypi.org/simple`; every selected wheel is
still checked against the committed SHA-256 lock, so changing the transport
does not relax artifact identity.

```bash
PYPI_INDEX_URL=https://your-mirror.example/simple \
  docker buildx bake --file docker-bake.hcl
```

Compose profiles start only the processor a host needs:

```bash
# PP-OCRv6: http://127.0.0.1:8080
docker compose --profile ocr-cpu up -d

# PP-StructureV3: http://127.0.0.1:8082
docker compose --profile structure-cpu up -d

# GPU alternatives: ports 8081 and 8083
docker compose --profile ocr-gpu up -d
docker compose --profile structure-gpu up -d

# PaddleOCR-VL gateway: http://127.0.0.1:8084; starts pipeline and vLLM
# On a 12 GiB card, stop the other GPU processors before starting this profile.
docker compose --profile vl-gpu up -d
```

The profiles bind published ports to loopback, use read-only root filesystems,
drop Linux capabilities, enable `no-new-privileges`, bound process and writable
memory resources, and reserve NVIDIA devices where required. Override the host
ports with `PPOCRV6_CPU_HOST_PORT`, `PPOCRV6_GPU_HOST_PORT`,
`PPSTRUCTURE_CPU_HOST_PORT`, `PPSTRUCTURE_GPU_HOST_PORT`, or
`PADDLEOCR_VL_HOST_PORT`.

The isolated vLLM sidecar is the only service with an executable `/tmp`, because
TorchInductor and Triton load their generated CUDA modules there. Paddle gateway
temporary filesystems remain `noexec`. The VL Compose profile explicitly
bypasses host HTTP proxies for `paddleocr-vl-vllm`, and the gateway entrypoint
also appends the hostname derived from `OCR_VLM_SERVER_URL` to both `NO_PROXY`
variants. This remains correct when an orchestrator assigns a different trusted
sidecar hostname, even if the container runtime injects proxy variables.

Python packages and Paddle wheels are version- and SHA-256-locked, and upstream
base images are digest-pinned. The checked-in
[`model-provenance.lock.json`](containers/paddleocr/model-provenance.lock.json)
binds every model used by the three pipelines to PaddleX `v3.7.0` commit
`e0068ce0bfe75b2992e5b38d06a0393c70f887f7`, an exact official BOS archive URL,
byte length, SHA-256, immutable model-card revision, and Apache-2.0 declaration.
The build verifies those bytes before safe extraction, then initializes PaddleX
with networking disabled. The lock, target-specific receipt, and a per-file
runtime manifest are retained in each image.

Shared dependency, gateway, model, preprocessing, and accelerator layers let
BuildKit reuse expensive work without pretending one universal image can serve
every CPU/GPU/model combination. Published images carry SPDX SBOM and maximal
SLSA provenance attestations. Every image also includes `/licenses` with this
project's MIT license, third-party notices, Python package license metadata and
files, and exact package inventories. The vLLM image additionally inventories
the complete hash-locked CUDA 12.8 Python distribution graph there. Image builds
fail closed when a Python distribution declares a license file that cannot be
bundled, and image inspection independently rejects an incomplete inventory.

## OCR review workbench

The `/ai-ocr` page discovers registered processors and adapts its controls and
result tabs to their capabilities. It supports browse, drag-and-drop, clipboard
paste, image/PDF/TIFF validation, page count, preprocessing, confidence
filtering when meaningful, localized progress/ETA/timing, cancellation, and
clear provider errors.

The two-pane review view synchronizes the provider-returned aligned page raster
with typed results. Hovering or focusing a result highlights its polygon; click
or tap pins it. Selecting a polygon scrolls to the result, and Escape or a blank
canvas click clears selection. Page navigation, 25–400% zoom, fit/reset, pan,
overlay toggles, element filters, safe table/formula/chart/seal/image previews,
and confidence display are included. Provider HTML and scripts are never
rendered.

Exports are canonical JSON for every processor, UTF-8 text for recognition,
Markdown plus assets ZIP for parsers, and upstream DOCX when supplied. Filenames
and resource sizes are constrained. Editing/correction and information
extraction/Q&A are intentionally outside this release.

## Development and verification

```bash
dotnet restore Tairitsua.Monica.AI.OCR.slnx --locked-mode
dotnet build Tairitsua.Monica.AI.OCR.slnx --configuration Release --no-restore
dotnet test Tairitsua.Monica.AI.OCR.slnx --configuration Release --no-build
dotnet pack Tairitsua.Monica.AI.OCR.slnx --configuration Release --no-build --output artifacts

python scripts/validate_repository.py --root .
python scripts/validate_localization.py --root . --strict
python scripts/validate_paddle_cuda_lock.py --root .
python -m unittest discover --start-directory scripts/tests --verbose
python scripts/inspect_packages.py --root . --artifacts artifacts
python scripts/verify_package_consumers.py --root . --artifacts artifacts
# After local images have been built:
python scripts/inspect_image_contents.py --root .

# Canonical deployment-topology gates; these run every real Compose profile:
python scripts/smoke_images.py --root . --accelerator cpu --skip-build
python scripts/smoke_images.py --root . --accelerator nvidia --skip-build

# Deterministic real-browser UI gate (fixture services, not model inference).
# This default builds and runs the project host for a fast development gate:
python -m pip install "playwright==1.58.0"
python -m playwright install chromium
python scripts/browser_workbench.py --root . --artifacts .tmp/browser-workbench/local

# Final package-only gate. The temporary Web host restores only the three exact
# OCR artifacts below plus NuGet.org; no repository project is referenced:
python scripts/browser_workbench.py \
  --root . \
  --package-artifacts artifacts \
  --package-version 0.1.0-alpha.2 \
  --artifacts .tmp/browser-workbench/packages
```

The package-only mode uses an isolated package cache and a NuGet configuration
whose sources are exactly `artifacts` and NuGet.org. It rejects any `project`
library in `project.assets.json`, requires all three OCR libraries to resolve as
the exact packaged version from the local feed, and builds the temporary host
with warnings promoted to errors. Its retained proof includes the generated
project and NuGet configuration, lock file, restored assets, package hashes, restore/build logs, and
`packaged-host-proof.json`. The checked-in sample bridge remains the default
development-host mode when `--package-artifacts` is omitted.

### Live PaddleX-to-NuGet mapper evidence

The checked-in provider JSON files are deterministic contract/security fixtures;
they are not presented as captured inference output. After packing the NuGet
artifacts and starting a locally built gateway, run the package-only live probe:

```bash
python scripts/generate_ocr_smoke_image.py --output .tmp/ocr-smoke-2.tiff --pages 2
python scripts/generate_ocr_smoke_image.py --output .tmp/ocr-smoke-4.pdf --pages 4

python scripts/verify_live_provider.py \
  --root . --artifacts artifacts \
  --capture-directory .tmp/live-provider-captures/cpu \
  --processor paddle.pp-ocrv6 --endpoint http://127.0.0.1:8080/ \
  --input .tmp/ocr-smoke-2.tiff --expected-pages 2 --timeout-seconds 1200

python scripts/verify_live_provider.py \
  --root . --artifacts artifacts \
  --capture-directory .tmp/live-provider-captures/cpu \
  --processor paddle.pp-structure-v3 --endpoint http://127.0.0.1:8082/ \
  --input .tmp/ocr-smoke-4.pdf --expected-pages 4 --timeout-seconds 1800
```

Use ports `8081`, `8083`, and `8084` with capture directory
`.tmp/live-provider-captures/gpu` for the NVIDIA PP-OCRv6,
PP-StructureV3, and PaddleOCR-VL profiles respectively. The VL invocation uses
`paddle.paddleocr-vl-1.6` and may use the full 3600-second timeout.

The probe restores the exact `Tairitsua.Monica.AI.OCR.PaddleOCR` package from
`artifacts`, calls its public connector, and intercepts the live `/result`
response before mapping. `gateway-result.sanitized.json` preserves unknown
PaddleX 3.7 fields and geometry; only input paths and binary bodies are replaced.
The manifest retains raw/result hashes plus original binary lengths and hashes,
while `mapper-proof.json` proves that the packaged connector produced canonical
typed elements, polygons, confidence semantics, aligned visuals, resources,
duration, and progress. Use only generated, non-sensitive inputs for retained
captures because recognized text is intentionally not redacted.

After all three real captures pass, promote them as one coordinated fixture set (the
paths below are the processor directories created by the live probe):

```bash
python scripts/promote_paddlex_fixtures.py promote \
  --root . --artifacts artifacts \
  --fixture-directory tests/Test.Tairitsua.Monica.AI.OCR.PaddleOCR/Fixtures/Exact \
  --capture paddle.pp-ocrv6=.tmp/live-provider-captures/cpu/paddle-pp-ocrv6 \
  --capture paddle.pp-structure-v3=.tmp/live-provider-captures/cpu/paddle-pp-structure-v3 \
  --capture paddle.paddleocr-vl-1.6=.tmp/live-provider-captures/gpu/paddle-paddleocr-vl-1-6

python scripts/promote_paddlex_fixtures.py validate \
  --root . \
  --fixture-directory tests/Test.Tairitsua.Monica.AI.OCR.PaddleOCR/Fixtures/Exact
```

Promotion refuses incomplete, stale, tampered, failed, or hand-shaped captures
before changing any checked-in fixture. All three captures must identify the
same package version and core/connector SHA-256 set, and that evidence must match
the current NuGet files in `artifacts`. Pack once and do not rebuild or replace
those packages between capture and promotion. Later validation treats those
package hashes as immutable historical capture evidence; current packages are
independently inspected and exercised by package-only consumers. Ordinary
provider tests require and inspect all three promoted bundles; the synthetic
fixtures remain separate for malformed-response and security cases.

CI builds with zero warnings, tests the contracts and package-only consumers,
then drives the English desktop and Chinese 390 px workbench from that isolated
packed-artifact host. Both localized viewports execute all three processors and
the complete interaction, progress, safe-preview, and export suite. CI also runs
real CPU inference for PP-OCRv6 and PP-StructureV3. Browser
artifacts include screenshots, Playwright traces, downloads, the bridge log,
and a machine-readable report. The manually
triggered NVIDIA workflow builds and exercises every GPU target, proves CUDA is
active, runs the VL pipeline with vLLM, and verifies multipage progress and
cancellation. The protected release workflow refuses existing immutable NuGet
versions or GHCR tags, tests each locally loaded image, and proves the packed
connector against both CPU and GPU variants plus the VL pipeline before it uses
the verified BuildKit cache to export the graph with SBOM and provenance
attestations. Its remote gate requires every runnable manifest and config digest to match the
locally tested result and requires both attestations to bind that manifest.

## License

This repository is MIT licensed. Monica, PaddleOCR, PaddleX, PaddlePaddle,
vLLM, MudBlazor, model artifacts, container bases, and transitive packages keep
their own licenses. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and
[SECURITY.md](SECURITY.md).
