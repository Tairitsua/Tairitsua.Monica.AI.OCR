#!/bin/sh
set -eu

accelerator="${1:-}"
if [ -z "$accelerator" ]; then
    echo "The image accelerator mode is missing." >&2
    exit 64
fi
shift

case "$OCR_PORT" in
    ''|*[!0-9]*)
        echo "OCR_PORT must be a numeric TCP port." >&2
        exit 64
        ;;
esac

if [ "${OCR_PROCESSOR_ID:-}" = "paddle.paddleocr-vl-1.6" ]; then
    vlm_host="$(python - <<'PY'
import os
import sys
from urllib.parse import urlsplit

server = os.environ.get(
    "OCR_VLM_SERVER_URL",
    "http://paddleocr-vl-vllm:8000/v1",
)
parsed = urlsplit(server)
if parsed.scheme not in ("http", "https") or not parsed.hostname:
    sys.exit("OCR_VLM_SERVER_URL must be an absolute HTTP(S) URL")
print(parsed.hostname)
PY
)"

    # Docker Desktop may replace image-level proxy variables when a container
    # is created. Re-assert the configured internal sidecar host at runtime so
    # both the preflight probe and PaddleX talk directly to vLLM.
    case ",${NO_PROXY:-}," in
        *,"$vlm_host",*) ;;
        *) export NO_PROXY="${NO_PROXY:+$NO_PROXY,}$vlm_host" ;;
    esac
    case ",${no_proxy:-}," in
        *,"$vlm_host",*) ;;
        *) export no_proxy="${no_proxy:+$no_proxy,}$vlm_host" ;;
    esac
fi

case "$accelerator" in
    cpu)
        device="cpu"
        ;;
    nvidia)
        python - <<'PY'
import sys

import paddle

if not paddle.is_compiled_with_cuda():
    sys.exit("This NVIDIA image does not contain a CUDA-enabled PaddlePaddle build.")

try:
    device_count = paddle.device.cuda.device_count()
    if device_count < 1:
        raise RuntimeError("no CUDA devices are visible")
    paddle.device.set_device("gpu:0")
    probe = paddle.to_tensor([1.0], place=paddle.CUDAPlace(0))
    if float(probe.cpu().numpy()[0]) != 1.0:
        raise RuntimeError("CUDA tensor probe returned an unexpected value")
except Exception as exc:
    sys.exit(
        "NVIDIA GPU initialization failed; the service will not fall back to CPU: "
        f"{exc}"
    )
PY
        device="gpu:0"
        ;;
    *)
        echo "Unsupported image accelerator mode: $accelerator" >&2
        exit 64
        ;;
esac

export OCR_DEVICE="$device"

exec python -m uvicorn gateway.app:app \
    --host "$OCR_HOST" \
    --port "$OCR_PORT" \
    --workers 1 \
    "$@"
