#!/bin/sh
set -eu

install -d -m 0700 "$HOME" "$XDG_CACHE_HOME"

python /usr/local/lib/monica-model-manifest.py validate \
    "$OCR_MODEL_ROOT" \
    "$OCR_MODEL_MANIFEST"

python - <<'PY'
import sys

import torch

if not torch.cuda.is_available():
    sys.exit(
        "NVIDIA GPU initialization failed; the PaddleOCR-VL vLLM service "
        "will not start or fall back to CPU."
    )

try:
    device_count = torch.cuda.device_count()
    if device_count < 1:
        raise RuntimeError("no CUDA devices are visible")
    torch.cuda.set_device(0)
    probe = torch.tensor([1.0], device="cuda:0")
    if probe.cpu().item() != 1.0:
        raise RuntimeError("CUDA tensor probe returned an unexpected value")
    properties = torch.cuda.get_device_properties(0)
    print(
        "PaddleOCR-VL vLLM GPU preflight passed: "
        f"{properties.name}, {properties.total_memory} bytes",
        flush=True,
    )
except Exception as exc:
    sys.exit(
        "NVIDIA GPU initialization failed; the PaddleOCR-VL vLLM service "
        f"will not start or fall back to CPU: {exc}"
    )
PY

exec paddlex_genai_server "$@"
