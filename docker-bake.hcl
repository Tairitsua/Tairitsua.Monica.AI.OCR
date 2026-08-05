variable "IMAGE_REPOSITORY" {
  default = "ghcr.io/tairitsua/monica-ai-ocr-paddleocr"
}

variable "RELEASE_VERSION" {
  default = "0.1.0-alpha.1"
}

variable "VCS_REF" {
  default = "unknown"
}

variable "BUILD_DATE" {
  default = "1970-01-01T00:00:00Z"
}

variable "SOURCE_URL" {
  default = "https://github.com/Tairitsua/Tairitsua.Monica.AI.OCR"
}

variable "PADDLE_CPU_WHEEL_URL" {
  default = "https://paddle-whl.bj.bcebos.com/stable/cpu/paddlepaddle/paddlepaddle-3.3.0-cp310-cp310-linux_x86_64.whl"
}

variable "PADDLE_GPU_WHEEL_URL" {
  default = "https://paddle-whl.bj.bcebos.com/stable/cu126/paddlepaddle-gpu/paddlepaddle_gpu-3.3.0-cp310-cp310-linux_x86_64.whl"
}

variable "PYPI_INDEX_URL" {
  default = "https://pypi.org/simple"
}

group "default" {
  targets = [
    "pp-ocrv6-cpu-amd64",
    "pp-ocrv6-nvidia-cu126-amd64",
    "pp-structure-v3-cpu-amd64",
    "pp-structure-v3-nvidia-cu126-amd64",
    "paddleocr-vl-1-6-nvidia-cu126-amd64",
    "paddleocr-vl-1-6-vllm-nvidia-cu128-amd64",
  ]
}

target "paddle-service-base" {
  context    = "containers/paddleocr"
  dockerfile = "Dockerfile"
  platforms  = ["linux/amd64"]
  attest = [
    "type=provenance,mode=max",
    "type=sbom",
  ]
  annotations = [
    "manifest:io.monica.ocr.model-provenance=/usr/share/monica-ocr/provenance/model-provenance.json",
    "manifest:io.monica.licenses.path=/licenses",
  ]
  args = {
    BUILD_DATE    = BUILD_DATE
    IMAGE_VERSION = RELEASE_VERSION
    PADDLE_CPU_WHEEL_URL = PADDLE_CPU_WHEEL_URL
    PADDLE_GPU_WHEEL_URL = PADDLE_GPU_WHEEL_URL
    PYPI_INDEX_URL = PYPI_INDEX_URL
    SOURCE_URL    = SOURCE_URL
    VCS_REF       = VCS_REF
  }
}

target "pp-ocrv6-cpu-amd64" {
  inherits = ["paddle-service-base"]
  target   = "runtime-pp-ocrv6-cpu"
  tags     = ["${IMAGE_REPOSITORY}:${RELEASE_VERSION}-pp-ocrv6-cpu-amd64"]
}

target "pp-ocrv6-nvidia-cu126-amd64" {
  inherits = ["paddle-service-base"]
  target   = "runtime-pp-ocrv6-nvidia-cu126"
  tags     = ["${IMAGE_REPOSITORY}:${RELEASE_VERSION}-pp-ocrv6-nvidia-cu126-amd64"]
}

target "pp-structure-v3-cpu-amd64" {
  inherits = ["paddle-service-base"]
  target   = "runtime-pp-structure-v3-cpu"
  tags     = ["${IMAGE_REPOSITORY}:${RELEASE_VERSION}-pp-structure-v3-cpu-amd64"]
}

target "pp-structure-v3-nvidia-cu126-amd64" {
  inherits = ["paddle-service-base"]
  target   = "runtime-pp-structure-v3-nvidia-cu126"
  tags     = ["${IMAGE_REPOSITORY}:${RELEASE_VERSION}-pp-structure-v3-nvidia-cu126-amd64"]
}

target "paddleocr-vl-1-6-nvidia-cu126-amd64" {
  inherits = ["paddle-service-base"]
  target   = "runtime-paddleocr-vl-1-6-nvidia-cu126"
  tags     = ["${IMAGE_REPOSITORY}:${RELEASE_VERSION}-paddleocr-vl-1-6-nvidia-cu126-amd64"]
}

target "paddleocr-vl-1-6-vllm-nvidia-cu128-amd64" {
  inherits = ["paddle-service-base"]
  target   = "runtime-paddleocr-vl-1-6-vllm-nvidia-cu128"
  tags     = ["${IMAGE_REPOSITORY}:${RELEASE_VERSION}-paddleocr-vl-1-6-vllm-nvidia-cu128-amd64"]
}
