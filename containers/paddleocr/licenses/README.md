# Container license bundle

This directory is copied to `/licenses` in every published companion image.

- `Tairitsua.Monica.AI.OCR-MIT.txt` is the license for this image's original
  gateway and packaging work.
- `Apache-2.0.txt` is retained for PaddleOCR, PaddleX, PaddlePaddle, vLLM, and
  the locked official Paddle model artifacts identified in
  `/usr/share/monica-ocr/provenance/model-provenance.lock.json`.
- `THIRD-PARTY-NOTICES.md` identifies exact upstream versions and source
  revisions.
- `python/python-distributions.json` records every installed Python
  distribution and copies each `License-File` declared by its package metadata.
- Python's own license is copied from the exact pinned Python base image.
- Debian package copyright files remain available under `/usr/share/doc` and
  are indexed in `/licenses/debian-packages.tsv`.
- The vLLM sidecar records its complete Python 3.10/CUDA 12.8 wheel graph in
  `python/python-distributions.json`; the corresponding versions and artifact
  hashes are fixed by `requirements-vllm-cu128.lock`.

The OCI SBOM and SLSA provenance attestations complement this human-readable
bundle; neither replaces the other.
