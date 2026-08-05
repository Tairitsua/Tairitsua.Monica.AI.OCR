# Paddle connector fixtures

The JSON files directly in this directory are small, deterministic protocol fixtures.
They cover provider-shape drift, malformed payloads, canonical mapping,
confidence semantics, geometry, and resource limits without requiring model
inference during every .NET test run. They are intentionally synthetic and must
not be described as captured PaddleX output.

Exact live PaddleX 3.7 integration is verified separately with
`scripts/verify_live_provider.py`. That gate:

1. restores only the packed `Tairitsua.Monica.AI.OCR.PaddleOCR` package and its
   packaged dependencies;
2. calls a public recognizer or parser against a loopback gateway;
3. captures the exact gateway result before the connector maps it;
4. preserves the complete provider-owned JSON shape while replacing input paths
   and binary bodies with deterministic markers;
5. records raw and binary SHA-256 evidence; and
6. proves the packaged connector produced canonical typed results.

Raw live captures belong under `.tmp/live-provider-captures`. A complete,
successful capture set is promoted by `scripts/promote_paddlex_fixtures.py` into
`Exact/`. Those three checked-in bundles are consumed by the ordinary .NET
provider tests. Promotion validates the package-only mapper proof, exact
PaddleOCR/PaddleX versions and source commits, current model-provenance lock,
input and NuGet hashes, raw/sanitized response hashes, and detached binary
size/SHA evidence before writing any fixture. The three manifests must identify
one coordinated core/connector package build, and its version, size, and SHA-256
must match the current `.nupkg` files supplied to the promotion CLI.

Use only the repository's generated smoke documents: recognized text remains in
the schema-faithful capture by design. Never hand-edit or synthesize a file in
`Exact/`.
