# Security policy

Report vulnerabilities privately through
[GitHub Security Advisories](https://github.com/Tairitsua/Tairitsua.Monica.AI.OCR/security/advisories/new).
Do not attach secrets, private documents, or personally identifiable images to
public issues.

## Trust boundary

The NuGet connector sends the complete selected document to its configured
companion-service endpoint. Run that service in the same trusted environment as
the Monica host, or place it behind authenticated TLS and restrictive network
policy. The service does not include tenant authentication, authorization,
rate-limiting, or public-Internet hardening.

Compose binds all published endpoints to `127.0.0.1` by default:

| Service | Default host port |
| --- | --- |
| PP-OCRv6 CPU / NVIDIA | `8080` / `8081` |
| PP-StructureV3 CPU / NVIDIA | `8082` / `8083` |
| PaddleOCR-VL pipeline/gateway | `8084` |

The internal PaddleOCR-VL vLLM sidecar is not published to the host. Do not
expose it directly.

## Upload and result controls

The gateway accepts multipart local-file uploads only. Remote URLs are rejected,
which keeps SSRF and provider-side URL fetching outside the supported protocol.
Defaults are one inference worker, a bounded four-job queue, 20 MiB per input,
ten pages, 128 MiB per completed result, and 15-minute in-memory retention.
Temporary files are deleted after processing, cancellation, failure, or expiry;
document data is not deliberately persisted.

These checks are resource controls, not malware scanning or content safety
classification. Validate caller identity and file provenance before accepting
untrusted uploads. Keep logs free of document bytes, extracted sensitive text,
and provider payloads.

Queued jobs cancel immediately. Running inference observes cancellation at the
next safe page boundary. Operators must still provision request deadlines and
memory/CPU/GPU limits appropriate for their environment.

Canonical API results exclude raw Paddle payloads and embedded Base64 resources.
The workbench renders typed data rather than provider HTML or scripts, sanitizes
export filenames, and enforces resource limits. Preserve those boundaries when
building another UI or API over the contracts.

## Container posture

The supplied Compose profiles run the Paddle gateways as a non-root user with a
read-only root filesystem, all Linux capabilities dropped,
`no-new-privileges`, a process limit, and bounded writable memory filesystems
for temporary data and caches. Those gateway filesystems remain `noexec`. The
vLLM sidecar receives only the writable runtime paths it requires; its isolated
`/tmp` is executable because TorchInductor and Triton load generated CUDA
modules from it. Do not copy that exception to the document-processing
containers. Apply equivalent controls in Kubernetes or another orchestrator.

The default VL Compose profile adds the internal `paddleocr-vl-vllm` service
name to both `NO_PROXY` variants so Docker-internal traffic cannot be routed
through an injected host proxy. The gateway entrypoint also derives the host
from `OCR_VLM_SERVER_URL` and appends it at runtime, which preserves that
boundary for a trusted custom sidecar hostname.

NVIDIA images require NVIDIA Container Toolkit and fail startup unless a real
CUDA device can execute a tensor operation. Paddle device fallback is disabled;
the service never silently switches sensitive or expensive GPU work to CPU.
Keep the host driver, container runtime, PaddlePaddle, and vLLM patched.

Paddle gateway images use CUDA 12.6. The PaddleOCR-VL sidecar uses a
digest-pinned Python 3.10 base and the fully hash-locked CUDA 12.8/vLLM 0.10.2
wheel graph matching PaddleX 3.7's exact `genai-vllm-server` dependency.
Validate driver compatibility before deployment rather than relying only on
the tag.

## Supply chain and release

Python packages and Paddle wheels are version- and SHA-256-locked, and base
images are digest-pinned. Official PaddleX models are resolved and cached during
the build, never fetched during service startup. Review dependency and model
licenses before redistribution.
Release image tags and NuGet versions are immutable: the protected workflow
refuses existing identities, records exact revision/creation labels, exercises
the locally built CPU and NVIDIA images, and pushes those exact tested image
identities without rebuilding. Duplicate NuGet publication is never treated as
success.
