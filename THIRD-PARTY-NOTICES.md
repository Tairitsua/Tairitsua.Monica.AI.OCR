# Third-party notices

This repository integrates with or redistributes the components below. Their
licenses and trademarks remain independent from this repository's MIT license.

## NuGet packages and workbench

The exact resolved .NET dependency graph is recorded in each checked-in
`packages.lock.json` file.

| Component | Exact release | License | Source |
| --- | --- | --- | --- |
| Monica | `1.0.0-rc.12` | MIT | https://github.com/Tairitsua/Monica |
| MudBlazor and MudBlazor.Markdown | `9.0.0`, transitively supplied by Monica.UI | MIT | https://github.com/MudBlazor/MudBlazor |

## Companion OCI images

| Component | Exact release/source | License evidence |
| --- | --- | --- |
| PaddleOCR | `3.7.0`, tag `v3.7.0`, commit `b03f46425e8ff4442b268ce449e3eef758146cd4` | Apache License 2.0; package metadata/license files and bundled `Apache-2.0.txt` |
| PaddleX | `3.7.0`, tag `v3.7.0`, commit `e0068ce0bfe75b2992e5b38d06a0393c70f887f7` | Apache License 2.0; package metadata/license files and bundled `Apache-2.0.txt` |
| PaddlePaddle | `3.3.0`, tag `v3.3.0`, commit `cbf3469113cd76b7d5f4cba7b8d7d5f55d9e9911`; exact CPU or CUDA 12.6 wheel SHA-256 in the Dockerfile | Apache License 2.0; package metadata/license files and bundled `Apache-2.0.txt` |
| vLLM | `0.10.2`, tag `v0.10.2`, commit `01efc7ef781391e744ed08c3292817a773d654e6`; exact wheel and transitive artifact hashes in `containers/paddleocr/requirements-vllm-cu128.lock` | Apache License 2.0; package metadata/license files and bundled `Apache-2.0.txt` |
| Official Paddle model artifacts | 19 exact BOS archives totaling 5,602,129,920 bytes; URLs, byte lengths, SHA-256 values, immutable model-card revisions, and processor membership in `containers/paddleocr/model-provenance.lock.json` | Every locked official model card declares Apache License 2.0; bundled `Apache-2.0.txt` |
| Python | `3.10.18`; exact base-image digest in the Dockerfile | PSF License; exact license copy at `containers/paddleocr/licenses/Python-3.10.18-LICENSE.txt` |
| Python distributions | exact locked gateway graph and exact installed sidecar graph | Package-declared license metadata and discoverable `License-File` payloads are inventoried in each image under `/licenses/python` |
| NVIDIA CUDA 12.8 user-space wheels | exact `nvidia-*-cu12` versions and artifact hashes in `containers/paddleocr/requirements-vllm-cu128.lock` | Package-declared license metadata and discoverable `License-File` payloads are bundled under `/licenses/python` |
| Debian runtime packages | exact versions resolved from the digest-pinned base image | Package versions are indexed at `/licenses/debian-packages.tsv`; copyright/license files remain under `/usr/share/doc` |

The PaddleOCR-VL service is split between a CUDA 12.6 Paddle pipeline image and
the separately versioned CUDA 12.8 vLLM sidecar. Each final image embeds the
exact model provenance lock and a target-specific receipt that binds its model
set to that lock.

Every published image includes the human-readable `/licenses` bundle and is
published with a digest-bound SPDX SBOM plus maximal SLSA provenance
attestations. The remote release inspector requires both attestations on the
same runnable manifest that passed local inference tests. Mirrors and derived
images must preserve all applicable licenses, notices, and attestations.

PaddlePaddle, NVIDIA, and all other third-party names and marks remain the
property of their respective owners. No trademark license or endorsement is
implied.
