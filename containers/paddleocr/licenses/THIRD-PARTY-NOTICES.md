# Third-party notices for the companion images

The Monica OCR gateway source is MIT-licensed. The images also distribute
independent software and model artifacts whose licenses remain in force.

| Component | Exact release/source | License evidence |
| --- | --- | --- |
| PaddleOCR | `3.7.0`, tag `v3.7.0`, commit `b03f46425e8ff4442b268ce449e3eef758146cd4` | Apache License 2.0; bundled package `License-File` and `Apache-2.0.txt` |
| PaddleX | `3.7.0`, tag `v3.7.0`, commit `e0068ce0bfe75b2992e5b38d06a0393c70f887f7` | Apache License 2.0; bundled package `License-File` and `Apache-2.0.txt` |
| PaddlePaddle | `3.3.0`, tag `v3.3.0`, commit `cbf3469113cd76b7d5f4cba7b8d7d5f55d9e9911`; exact CPU or CUDA 12.6 wheel SHA-256 declared by the Dockerfile | Apache License 2.0; bundled package `License-File` and `Apache-2.0.txt` |
| vLLM | `0.10.2`, tag `v0.10.2`, commit `01efc7ef781391e744ed08c3292817a773d654e6`; exact wheel and transitive artifact hashes in `requirements-vllm-cu128.lock` | Apache License 2.0; bundled package `License-File` and `Apache-2.0.txt` |
| Official Paddle model artifacts | exact BOS archive URL, byte length, SHA-256, immutable model-card revision, and processor membership in `model-provenance.lock.json` | Each locked official model card declares Apache License 2.0; `Apache-2.0.txt` is bundled |
| NVIDIA CUDA 12.8 user-space wheels | exact `nvidia-*-cu12` versions and artifact hashes in `requirements-vllm-cu128.lock` | Package-declared license metadata and discoverable `License-File` payloads are bundled under `/licenses/python` |
| Python and Python distributions | exact base-image digest and exact package versions in `python/python-distributions.json` | Package-declared license metadata and all available `License-File` payloads are bundled |
| Debian runtime packages | exact package versions in `debian-packages.tsv` | Copyright/license texts remain at `/usr/share/doc/<package>/copyright` |

The complete machine-readable inventory is the OCI SPDX SBOM attestation. The
SLSA provenance attestation records the build inputs and parameters. These
attestations and this directory must remain attached when images are mirrored
or redistributed.

PaddlePaddle and NVIDIA names and marks remain the property of their respective
owners. No trademark license or endorsement is implied.
