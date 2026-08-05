# OCR workbench bridge

This development host uses the compact `Monica OCR` / `monica-ocr` shell
identity, registers all three PaddleOCR processors, and redirects the Monica
root route to `/ai-ocr`.

Start the NVIDIA companion services:

```bash
docker compose \
  --profile ocr-gpu \
  --profile structure-gpu \
  up -d
```

The VL profile is intentionally not started alongside them on a 12 GiB GPU:
its pipeline and vLLM sidecar peak near 11.6 GiB together. Stop the two services
above before testing PaddleOCR-VL-1.6, then start its exclusive profile:

```bash
docker compose stop pp-ocrv6-nvidia pp-structure-v3-nvidia
docker compose --profile vl-gpu up -d
```

Then run the bridge from the repository root:

```bash
dotnet run --project samples/Tairitsua.Monica.AI.OCR.Bridge
```

Default endpoints are configured in `appsettings.json`:

- PP-OCRv6 NVIDIA: `http://127.0.0.1:8081/`
- PP-StructureV3 NVIDIA: `http://127.0.0.1:8083/`
- PaddleOCR-VL-1.6 pipeline: `http://127.0.0.1:8084/`

The vLLM service is an internal dependency of the `vl-gpu` profile and is not
called directly by the Monica connector.

The same file configures the host-owned workbench limits:

```json
{
  "Ocr": {
    "Limits": {
      "MaximumInputBytes": 20971520,
      "MaximumPageCount": 10
    }
  }
}
```

The effective values are shown beside the document picker. Override them with
normal ASP.NET Core configuration, for example
`Ocr__Limits__MaximumInputBytes=52428800`. Processor containers can enforce
additional decoded-image safety limits, which are reported precisely when
exceeded.

## Repeatable browser gate

The repository browser gate uses this project-host path by default, starts the
real Blazor bridge on an ephemeral loopback port, and supplies deterministic
in-process implementations of the three async job endpoints:

```bash
python -m pip install "playwright==1.58.0"
python -m playwright install chromium
python scripts/browser_workbench.py \
  --root . \
  --artifacts .tmp/browser-workbench/local
```

After packing, the final distribution gate can instead generate a temporary
Web host with exact references to all three `.nupkg` files. Its only restore
sources are the local artifact directory and NuGet.org:

```bash
python scripts/browser_workbench.py \
  --root . \
  --package-artifacts artifacts \
  --package-version 0.1.0-alpha.1 \
  --artifacts .tmp/browser-workbench/packages
```

Both modes verify English at 1440×1000 and Chinese at 390×844 comprehensively
across all three processors, including health, cancellation and recovery, measured page progress,
ETA and timing, processor switching, synchronized polygon/result interaction,
zoom and pan, confidence semantics, typed safe previews, exports,
accessibility, containment, and browser errors. Screenshots, Playwright traces,
downloads, `bridge.log`, and `report.json` are retained in the chosen artifact
directory. The bridge and fixture processes are owned by the command and are
stopped on both success and failure.

Package mode additionally rejects project libraries in the restored assets,
proves the three OCR packages came from the local feed, and builds with every
warning promoted to an error. The generated project, assets, lock file, package
hashes, and restore/build logs are retained with the browser artifacts.

These fixture services validate the connector-to-UI browser contract only.
They intentionally do not replace the real CPU and NVIDIA container inference
gates.
