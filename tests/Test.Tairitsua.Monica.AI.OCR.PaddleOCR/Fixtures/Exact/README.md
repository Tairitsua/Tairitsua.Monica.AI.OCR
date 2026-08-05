# Promoted exact PaddleX fixtures

This directory accepts exactly three machine-promoted JSON bundles, one for each
processor. Do not author or edit them manually. Each bundle is derived from a
successful package-only `verify_live_provider.py` capture and contains:

- the schema-faithful PaddleX gateway result with input paths sanitized;
- binary bodies replaced by a deterministic marker, plus original size/SHA-256
  evidence for every aligned raster, resource, and DOCX;
- the packaged connector's canonical mapper/progress proof;
- PaddleOCR and PaddleX 3.7.0 versions and audited source commits;
- input, NuGet artifact, raw response, and model-provenance-lock hashes.

Validation also requires the current core and connector `.nupkg` directory. All
three fixtures must reference the same package version and artifact SHA-256 set,
and that set must match those supplied package files.

`PromotedPaddleXFixtureTests` requires the complete three-file set. The Python
promotion validator additionally verifies every cross-file digest.
