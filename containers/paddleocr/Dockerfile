# syntax=docker/dockerfile:1.7@sha256:a57df69d0ea827fb7266491f2813635de6f17269be881f696fbfdf2d83dda33e

ARG PYTHON_IMAGE=python:3.10.18-slim-bookworm@sha256:b4d66d07136c546f1765eae2bfcce9a64fa95f37c717c02bedd06d0476d1dbbd
ARG VLLM_PYTHON_IMAGE=python:3.10.18-bookworm@sha256:796f651174d14a85df8186546af021cd11616473aef6e8de61c7beacb20d45fc

FROM ${PYTHON_IMAGE} AS python-base

ENV PIP_DISABLE_PIP_VERSION_CHECK=1 \
    PIP_NO_COMPILE=1 \
    PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1

RUN --mount=type=cache,target=/var/cache/apt,sharing=locked \
    --mount=type=cache,target=/var/lib/apt,sharing=locked \
    sed -i 's|http://deb.debian.org/|https://deb.debian.org/|g' \
        /etc/apt/sources.list.d/debian.sources && \
    apt-get -o Acquire::Retries=5 update && \
    apt-get -o Acquire::Retries=5 -o APT::Keep-Downloaded-Packages=true \
        install --no-install-recommends --yes \
        libgl1 \
        libglib2.0-0 \
        libgomp1 \
        tini && \
    python -m venv /opt/venv


FROM python-base AS dependencies-common

ARG PYPI_INDEX_URL=https://pypi.org/simple

ENV PADDLE_PDX_MODEL_SOURCE=BOS \
    PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK=True

COPY requirements.lock /tmp/requirements.lock
COPY gateway/model_manifest.py /usr/local/lib/monica-model-manifest.py
COPY model_provenance.py /usr/local/lib/monica-model-provenance.py
COPY license_inventory.py /usr/local/lib/monica-license-inventory.py

RUN --mount=type=cache,target=/root/.cache/pip \
    /opt/venv/bin/python -m pip install \
        --index-url "${PYPI_INDEX_URL}" \
        --no-deps \
        --only-binary=:all: \
        --require-hashes \
        --requirement /tmp/requirements.lock && \
    /opt/venv/bin/python -c \
        "from importlib.metadata import version; assert version('paddleocr') == '3.7.0'; assert version('paddlex') == '3.7.0'" && \
    /opt/venv/bin/python -m pip check && \
    chmod 0444 \
        /usr/local/lib/monica-license-inventory.py \
        /usr/local/lib/monica-model-manifest.py \
        /usr/local/lib/monica-model-provenance.py

COPY model-provenance.lock.json /usr/local/share/monica-ocr/model-provenance.lock.json

RUN /opt/venv/bin/python /usr/local/lib/monica-model-provenance.py verify-lock \
        --lock /usr/local/share/monica-ocr/model-provenance.lock.json && \
    chmod 0444 /usr/local/share/monica-ocr/model-provenance.lock.json


FROM dependencies-common AS gateway-tested-source

COPY gateway /workspace/gateway
COPY tests /workspace/tests

WORKDIR /workspace
RUN /opt/venv/bin/python -m compileall -q gateway tests && \
    /opt/venv/bin/python -m unittest discover -s tests -v


FROM dependencies-common AS dependencies-cpu

ARG PADDLE_CPU_WHEEL_URL=https://paddle-whl.bj.bcebos.com/stable/cpu/paddlepaddle/paddlepaddle-3.3.0-cp310-cp310-linux_x86_64.whl

RUN --mount=type=cache,target=/root/.cache/pip \
    /opt/venv/bin/python -c \
        "import os, urllib.request; urllib.request.urlretrieve(os.environ['PADDLE_CPU_WHEEL_URL'], '/tmp/paddlepaddle-3.3.0-cp310-cp310-linux_x86_64.whl')" && \
    echo "2c8507b5cec35286e05ba67100edcb4e528bdd80be03d40bbac2a1396e03fc70  /tmp/paddlepaddle-3.3.0-cp310-cp310-linux_x86_64.whl" | \
        sha256sum --check --strict && \
    /opt/venv/bin/python -m pip install --no-deps --only-binary=:all: \
        /tmp/paddlepaddle-3.3.0-cp310-cp310-linux_x86_64.whl && \
    /opt/venv/bin/python -c \
        "import paddle; assert paddle.__version__ == '3.3.0'; assert not paddle.is_compiled_with_cuda()" && \
    /opt/venv/bin/python -m pip check && \
    rm /tmp/paddlepaddle-3.3.0-cp310-cp310-linux_x86_64.whl

RUN /opt/venv/bin/python /usr/local/lib/monica-license-inventory.py \
        --destination /opt/license-bundle/python \
        --require paddleocr \
        --require paddlex \
        --require paddlepaddle \
        --require fastapi \
        --require python-multipart \
        --require uvicorn


FROM dependencies-common AS dependencies-nvidia-cu126

ARG PADDLE_GPU_WHEEL_URL=https://paddle-whl.bj.bcebos.com/stable/cu126/paddlepaddle-gpu/paddlepaddle_gpu-3.3.0-cp310-cp310-linux_x86_64.whl

COPY requirements-paddle-cu126.lock /tmp/requirements-paddle-cu126.lock

RUN --mount=type=cache,target=/root/.cache/pip \
    /opt/venv/bin/python -m pip install \
        --index-url "${PYPI_INDEX_URL}" \
        --no-deps \
        --only-binary=:all: \
        --require-hashes \
        --requirement /tmp/requirements-paddle-cu126.lock && \
    /opt/venv/bin/python -c \
        "import os, urllib.request; urllib.request.urlretrieve(os.environ['PADDLE_GPU_WHEEL_URL'], '/tmp/paddlepaddle_gpu-3.3.0-cp310-cp310-linux_x86_64.whl')" && \
    echo "47424ce0e2188ec6dd8174d196f5cfa7bf8ed1762f1ea48bf805d04aa4ad7c99  /tmp/paddlepaddle_gpu-3.3.0-cp310-cp310-linux_x86_64.whl" | \
        sha256sum --check --strict && \
    /opt/venv/bin/python -m pip install --no-deps --only-binary=:all: \
        /tmp/paddlepaddle_gpu-3.3.0-cp310-cp310-linux_x86_64.whl && \
    /opt/venv/bin/python -c \
        "from importlib.metadata import version; assert version('paddlepaddle-gpu') == '3.3.0'" && \
    /opt/venv/bin/python -m pip check && \
    rm \
        /tmp/paddlepaddle_gpu-3.3.0-cp310-cp310-linux_x86_64.whl \
        /tmp/requirements-paddle-cu126.lock

RUN /opt/venv/bin/python /usr/local/lib/monica-license-inventory.py \
        --destination /opt/license-bundle/python \
        --require paddleocr \
        --require paddlex \
        --require paddlepaddle-gpu \
        --require fastapi \
        --require python-multipart \
        --require uvicorn


# PaddleX 3.7.0's supported vLLM integration is intentionally isolated from
# the CUDA 12.6 Paddle pipeline. The complete Python/CUDA 12.8 graph is locked
# for CPython 3.10 and Linux/amd64 rather than inherited implicitly from a
# mutable application image.
FROM ${VLLM_PYTHON_IMAGE} AS vllm-python-base

ENV PIP_DISABLE_PIP_VERSION_CHECK=1 \
    PIP_NO_COMPILE=1 \
    PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1

RUN --mount=type=cache,target=/var/cache/apt,sharing=locked \
    --mount=type=cache,target=/var/lib/apt,sharing=locked \
    apt-get -o Acquire::Retries=5 update && \
    apt-get -o Acquire::Retries=5 -o APT::Keep-Downloaded-Packages=true \
        install --no-install-recommends --yes \
        libgl1 && \
    python -m venv /opt/venv


FROM vllm-python-base AS dependencies-vllm-cu128

ARG PYPI_INDEX_URL=https://pypi.org/simple

COPY requirements-vllm-cu128.lock /tmp/requirements-vllm-cu128.lock
COPY license_inventory.py /usr/local/lib/monica-license-inventory.py
COPY verified_wheel_cache.py /usr/local/lib/monica-verified-wheel-cache.py

RUN --mount=type=cache,target=/root/.cache/pip \
    --mount=type=cache,id=monica-ocr-vllm-wheels,target=/var/cache/monica-ocr-wheels,sharing=locked \
    python /usr/local/lib/monica-verified-wheel-cache.py prepare \
        --lock /tmp/requirements-vllm-cu128.lock \
        --install-lock /tmp/requirements-vllm-install.lock \
        --cache-directory /var/cache/monica-ocr-wheels && \
    /opt/venv/bin/python -m pip install \
        --index-url "${PYPI_INDEX_URL}" \
        --no-deps \
        --only-binary=:all: \
        --require-hashes \
        --requirement /tmp/requirements-vllm-install.lock && \
    /opt/venv/bin/python -m pip check && \
    /opt/venv/bin/python -c \
        "from importlib.metadata import version; assert version('paddlex') == '3.7.0'; assert version('vllm') == '0.10.2'; assert version('torch') == '2.8.0'; assert version('transformers') == '4.57.6'; assert version('flash-attn') == '2.8.2'" && \
    /opt/venv/bin/python -c \
        "from paddlex.inference.genai.backends.vllm import register_models; register_models(); from paddlex.inference.genai.models import get_model_components; from vllm import ModelRegistry; network, _ = get_model_components('PaddleOCR-VL-1.6-0.9B', 'vllm'); assert network.__name__ in ModelRegistry.get_supported_archs()" && \
    /opt/venv/bin/python /usr/local/lib/monica-license-inventory.py \
        --destination /opt/license-bundle/python \
        --require paddlex \
        --require vllm \
        --require torch \
        --require transformers \
        --require flash-attn \
        --require xformers && \
    rm \
        /tmp/requirements-vllm-cu128.lock \
        /tmp/requirements-vllm-install.lock && \
    chmod 0444 \
        /usr/local/lib/monica-license-inventory.py \
        /usr/local/lib/monica-verified-wheel-cache.py


# BuildKit persists these downloaded official model artifacts in immutable
# layers. Runtime images therefore start without network model downloads.
FROM dependencies-cpu AS models-pp-ocrv6

RUN --mount=type=cache,target=/var/cache/monica-ocr-models,sharing=locked \
    /opt/venv/bin/python /usr/local/lib/monica-model-provenance.py stage \
        --lock /usr/local/share/monica-ocr/model-provenance.lock.json \
        --model-set pp-ocrv6 \
        --destination /root/.paddlex/official_models \
        --archive-cache /var/cache/monica-ocr-models \
        --receipt /root/.paddlex/model-provenance.json

RUN --network=none /opt/venv/bin/python -c \
    "from paddleocr import PaddleOCR; p=PaddleOCR(text_detection_model_name='PP-OCRv6_medium_det', text_recognition_model_name='PP-OCRv6_medium_rec', device='cpu'); p.close()"

RUN /opt/venv/bin/python /usr/local/lib/monica-model-manifest.py create \
        /root/.paddlex/official_models /root/.paddlex/model-manifest.json && \
    /opt/venv/bin/python /usr/local/lib/monica-model-manifest.py validate \
        /root/.paddlex/official_models /root/.paddlex/model-manifest.json && \
    find /root/.paddlex/official_models -type d -exec chmod 0555 {} + && \
    find /root/.paddlex/official_models -type f -exec chmod 0444 {} + && \
    chmod 0444 /root/.paddlex/model-manifest.json


FROM dependencies-cpu AS models-pp-structure-v3

RUN --mount=type=cache,target=/var/cache/monica-ocr-models,sharing=locked \
    /opt/venv/bin/python /usr/local/lib/monica-model-provenance.py stage \
        --lock /usr/local/share/monica-ocr/model-provenance.lock.json \
        --model-set pp-structure-v3 \
        --destination /root/.paddlex/official_models \
        --archive-cache /var/cache/monica-ocr-models \
        --receipt /root/.paddlex/model-provenance.json

RUN --network=none /opt/venv/bin/python -c \
    "from paddleocr import PPStructureV3; p=PPStructureV3(use_doc_orientation_classify=True, use_doc_unwarping=True, use_textline_orientation=True, use_seal_recognition=True, use_table_recognition=True, use_formula_recognition=True, use_chart_recognition=True, use_region_detection=True, device='cpu'); p.close()"

RUN /opt/venv/bin/python /usr/local/lib/monica-model-manifest.py create \
        /root/.paddlex/official_models /root/.paddlex/model-manifest.json && \
    /opt/venv/bin/python /usr/local/lib/monica-model-manifest.py validate \
        /root/.paddlex/official_models /root/.paddlex/model-manifest.json && \
    find /root/.paddlex/official_models -type d -exec chmod 0555 {} + && \
    find /root/.paddlex/official_models -type f -exec chmod 0444 {} + && \
    chmod 0444 /root/.paddlex/model-manifest.json


FROM dependencies-cpu AS models-paddleocr-vl-1-6

RUN --mount=type=cache,target=/var/cache/monica-ocr-models,sharing=locked \
    /opt/venv/bin/python /usr/local/lib/monica-model-provenance.py stage \
        --lock /usr/local/share/monica-ocr/model-provenance.lock.json \
        --model-set paddleocr-vl-1.6 \
        --destination /root/.paddlex/official_models \
        --archive-cache /var/cache/monica-ocr-models \
        --receipt /root/.paddlex/model-provenance.json

RUN --network=none /opt/venv/bin/python -c \
    "from pathlib import Path; from paddleocr import PaddleOCRVL; p=PaddleOCRVL(pipeline_version='v1.6', use_doc_orientation_classify=True, use_doc_unwarping=True, use_layout_detection=True, use_chart_recognition=True, use_seal_recognition=True, use_ocr_for_image_block=True, vl_rec_backend='vllm-server', vl_rec_server_url='http://127.0.0.1:8000/v1', vl_rec_api_model_name='PaddleOCR-VL-1.6-0.9B', device='cpu'); p.close(); model=Path('/root/.paddlex/official_models/PaddleOCR-VL-1.6'); assert model.is_dir() and (model / 'config.json').is_file(), model"

# PaddleX intentionally canonicalizes PaddleOCR-VL-1.6-0.9B to a cache
# directory named PaddleOCR-VL-1.6. Normalize the resolver result to a stable
# cross-stage path so the final COPY does not depend on that internal naming.
RUN /opt/venv/bin/python -c \
    "from pathlib import Path; import shutil; from paddlex.inference.utils.official_models import official_models; source=Path(official_models.get_model_path('PaddleOCR-VL-1.6-0.9B', model_formats=('safetensors',))); target=Path('/opt/models/PaddleOCR-VL-1.6'); target.parent.mkdir(parents=True, exist_ok=True); shutil.move(str(source), target); assert (target / 'config.json').is_file()"

RUN --network=none /opt/venv/bin/python -c \
    "from pathlib import Path; from paddleocr import PaddleOCRVL; p=PaddleOCRVL(pipeline_version='v1.6', use_doc_orientation_classify=True, use_doc_unwarping=True, use_layout_detection=True, use_chart_recognition=True, use_seal_recognition=True, use_ocr_for_image_block=True, vl_rec_backend='vllm-server', vl_rec_server_url='http://127.0.0.1:8000/v1', vl_rec_api_model_name='PaddleOCR-VL-1.6-0.9B', device='cpu'); p.close(); cache=Path('/root/.paddlex/official_models'); staged=Path('/opt/models/PaddleOCR-VL-1.6'); assert cache.is_dir() and any(cache.iterdir()); assert staged.is_dir() and (staged / 'config.json').is_file()"

RUN /opt/venv/bin/python /usr/local/lib/monica-model-manifest.py create \
        /root/.paddlex/official_models /root/.paddlex/model-manifest.json && \
    /opt/venv/bin/python /usr/local/lib/monica-model-manifest.py create \
        /opt/models/PaddleOCR-VL-1.6 /opt/models/PaddleOCR-VL-1.6/model-manifest.json && \
    /opt/venv/bin/python /usr/local/lib/monica-model-manifest.py validate \
        /root/.paddlex/official_models /root/.paddlex/model-manifest.json && \
    /opt/venv/bin/python /usr/local/lib/monica-model-manifest.py validate \
        /opt/models/PaddleOCR-VL-1.6 /opt/models/PaddleOCR-VL-1.6/model-manifest.json && \
    find /root/.paddlex/official_models -type d -exec chmod 0555 {} + && \
    find /root/.paddlex/official_models -type f -exec chmod 0444 {} + && \
    chmod 0444 /root/.paddlex/model-manifest.json


FROM python-base AS runtime-gateway-base

ARG APP_UID=10001
ARG APP_GID=10001
ARG IMAGE_VERSION=0.1.0-alpha.1
ARG VCS_REF=unknown
ARG BUILD_DATE=1970-01-01T00:00:00Z
ARG SOURCE_URL=https://github.com/Tairitsua/Tairitsua.Monica.AI.OCR

LABEL org.opencontainers.image.title="Monica AI OCR PaddleOCR Service" \
      org.opencontainers.image.description="Progress-aware PaddleOCR 3.7 companion service for Monica" \
      org.opencontainers.image.version="$IMAGE_VERSION" \
      org.opencontainers.image.revision="$VCS_REF" \
      org.opencontainers.image.created="$BUILD_DATE" \
      org.opencontainers.image.source="$SOURCE_URL" \
      org.opencontainers.image.vendor="Tairitsua" \
      io.monica.compatibility="third-party" \
      io.monica.companion-package="Tairitsua.Monica.AI.OCR.PaddleOCR" \
      io.monica.licenses.path="/licenses" \
      io.monica.ocr.paddleocr.version="3.7.0" \
      io.monica.ocr.paddlex.version="3.7.0" \
      io.monica.ocr.paddlepaddle.version="3.3.0"

ENV HOME=/home/paddleocr \
    OCR_HOST=0.0.0.0 \
    OCR_PORT=8080 \
    OCR_MAX_INPUT_BYTES=20971520 \
    OCR_MAX_PAGES=10 \
    OCR_MAX_PAGE_DIMENSION=16384 \
    OCR_MAX_PAGE_PIXELS=50000000 \
    OCR_MAX_DOCUMENT_PIXELS=100000000 \
    OCR_MAX_RESULT_BYTES=134217728 \
    OCR_MAX_RETAINED_RESULT_BYTES=268435456 \
    OCR_MAX_TERMINAL_JOBS=32 \
    OCR_QUEUE_CAPACITY=4 \
    OCR_RESULT_TTL_SECONDS=900 \
    OCR_REQUIRE_OFFLINE_MODELS=true \
    OCR_MODEL_ROOT=/home/paddleocr/.paddlex/official_models \
    OCR_MODEL_MANIFEST=/home/paddleocr/.paddlex/model-manifest.json \
    PADDLE_PDX_PDF_RENDER_SCALE=2.0 \
    PADDLE_PDX_MODEL_SOURCE=BOS \
    PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK=True \
    PATH=/opt/venv/bin:$PATH \
    XDG_CACHE_HOME=/home/paddleocr/.cache

RUN groupadd --gid "$APP_GID" paddleocr && \
    useradd --uid "$APP_UID" --gid "$APP_GID" --create-home --shell /usr/sbin/nologin paddleocr && \
    install -d -o "$APP_UID" -g "$APP_GID" -m 0755 \
        /app \
        /home/paddleocr/.cache \
        /home/paddleocr/.paddlex && \
    install -d -o "$APP_UID" -g "$APP_GID" -m 0700 \
        /home/paddleocr/.paddlex/locks \
        /home/paddleocr/.paddlex/temp \
        /home/paddleocr/.paddlex/func_ret

COPY --from=gateway-tested-source /workspace/gateway /app/gateway
COPY entrypoint.sh /usr/local/bin/paddleocr-entrypoint
COPY licenses /licenses
COPY model-provenance.lock.json /usr/share/monica-ocr/provenance/model-provenance.lock.json

RUN chmod 0555 /usr/local/bin/paddleocr-entrypoint && \
    dpkg-query --show --showformat='${Package}\t${Version}\n' | sort > /licenses/debian-packages.tsv && \
    find /app/gateway -type d -exec chmod 0555 {} + && \
    find /app/gateway -type f -exec chmod 0444 {} + && \
    find /licenses /usr/share/monica-ocr/provenance -type d -exec chmod 0555 {} + && \
    find /licenses /usr/share/monica-ocr/provenance -type f -exec chmod 0444 {} +

WORKDIR /app
USER ${APP_UID}:${APP_GID}
EXPOSE 8080
STOPSIGNAL SIGTERM

HEALTHCHECK --interval=30s --timeout=5s --start-period=180s --retries=5 \
    CMD ["python", "-c", "import os, urllib.request; urllib.request.urlopen('http://127.0.0.1:' + os.environ['OCR_PORT'] + '/health', timeout=3).read()"]


FROM runtime-gateway-base AS runtime-cpu-base

LABEL io.monica.accelerator="cpu"
ENV PADDLE_PDX_ENABLE_MKLDNN_BYDEFAULT=False
COPY --from=dependencies-cpu /opt/venv /opt/venv
COPY --from=dependencies-cpu /opt/license-bundle/python /licenses/python
ENTRYPOINT ["/usr/bin/tini", "--", "/usr/local/bin/paddleocr-entrypoint", "cpu"]


FROM runtime-gateway-base AS runtime-nvidia-cu126-base

LABEL io.monica.accelerator="nvidia" \
      io.monica.ocr.cuda.version="12.6"
ENV PADDLE_PDX_DISABLE_DEVICE_FALLBACK=True
COPY --from=dependencies-nvidia-cu126 /opt/venv /opt/venv
COPY --from=dependencies-nvidia-cu126 /opt/license-bundle/python /licenses/python
COPY --chmod=0444 requirements-paddle-cu126.lock /usr/share/monica-ocr/provenance/requirements-paddle-cu126.lock
ENTRYPOINT ["/usr/bin/tini", "--", "/usr/local/bin/paddleocr-entrypoint", "nvidia"]


FROM runtime-cpu-base AS runtime-pp-ocrv6-cpu
ENV OCR_PROCESSOR_ID=paddle.pp-ocrv6
LABEL io.monica.ocr.processor="paddle.pp-ocrv6"
COPY --from=models-pp-ocrv6 --chown=10001:10001 /root/.paddlex /home/paddleocr/.paddlex
COPY --from=models-pp-ocrv6 /root/.paddlex/model-provenance.json /usr/share/monica-ocr/provenance/model-provenance.json


FROM runtime-nvidia-cu126-base AS runtime-pp-ocrv6-nvidia-cu126
ENV OCR_PROCESSOR_ID=paddle.pp-ocrv6
LABEL io.monica.ocr.processor="paddle.pp-ocrv6"
COPY --from=models-pp-ocrv6 --chown=10001:10001 /root/.paddlex /home/paddleocr/.paddlex
COPY --from=models-pp-ocrv6 /root/.paddlex/model-provenance.json /usr/share/monica-ocr/provenance/model-provenance.json


FROM runtime-cpu-base AS runtime-pp-structure-v3-cpu
ENV OCR_PROCESSOR_ID=paddle.pp-structure-v3
LABEL io.monica.ocr.processor="paddle.pp-structure-v3"
COPY --from=models-pp-structure-v3 --chown=10001:10001 /root/.paddlex /home/paddleocr/.paddlex
COPY --from=models-pp-structure-v3 /root/.paddlex/model-provenance.json /usr/share/monica-ocr/provenance/model-provenance.json


FROM runtime-nvidia-cu126-base AS runtime-pp-structure-v3-nvidia-cu126
ENV OCR_PROCESSOR_ID=paddle.pp-structure-v3
LABEL io.monica.ocr.processor="paddle.pp-structure-v3"
COPY --from=models-pp-structure-v3 --chown=10001:10001 /root/.paddlex /home/paddleocr/.paddlex
COPY --from=models-pp-structure-v3 /root/.paddlex/model-provenance.json /usr/share/monica-ocr/provenance/model-provenance.json


FROM runtime-nvidia-cu126-base AS runtime-paddleocr-vl-1-6-nvidia-cu126
ENV OCR_PROCESSOR_ID=paddle.paddleocr-vl-1.6 \
    OCR_VLM_SERVER_URL=http://paddleocr-vl-vllm:8000/v1 \
    OCR_VLM_MODEL_NAME=PaddleOCR-VL-1.6-0.9B \
    NO_PROXY=localhost,127.0.0.1,paddleocr-vl-vllm \
    no_proxy=localhost,127.0.0.1,paddleocr-vl-vllm
LABEL io.monica.ocr.processor="paddle.paddleocr-vl-1.6"
COPY --from=models-paddleocr-vl-1-6 --chown=10001:10001 /root/.paddlex /home/paddleocr/.paddlex
COPY --from=models-paddleocr-vl-1-6 /root/.paddlex/model-provenance.json /usr/share/monica-ocr/provenance/model-provenance.json


FROM dependencies-vllm-cu128 AS runtime-paddleocr-vl-1-6-vllm-nvidia-cu128

ARG APP_UID=10001
ARG APP_GID=10001
ARG IMAGE_VERSION=0.1.0-alpha.1
ARG VCS_REF=unknown
ARG BUILD_DATE=1970-01-01T00:00:00Z
ARG SOURCE_URL=https://github.com/Tairitsua/Tairitsua.Monica.AI.OCR

ENV HOME=/tmp/vllm-home \
    XDG_CACHE_HOME=/tmp/vllm-cache \
    HF_HUB_OFFLINE=1 \
    TRANSFORMERS_OFFLINE=1 \
    PATH=/opt/venv/bin:$PATH \
    OCR_MODEL_ROOT=/models/PaddleOCR-VL-1.6 \
    OCR_MODEL_MANIFEST=/models/PaddleOCR-VL-1.6/model-manifest.json

LABEL org.opencontainers.image.title="Monica PaddleOCR-VL-1.6 vLLM Service" \
      org.opencontainers.image.description="Pinned PaddleOCR-VL-1.6 vLLM companion for the Monica OCR pipeline" \
      org.opencontainers.image.version="$IMAGE_VERSION" \
      org.opencontainers.image.revision="$VCS_REF" \
      org.opencontainers.image.created="$BUILD_DATE" \
      org.opencontainers.image.source="$SOURCE_URL" \
      org.opencontainers.image.vendor="Tairitsua" \
      io.monica.compatibility="third-party" \
      io.monica.companion-package="Tairitsua.Monica.AI.OCR.PaddleOCR" \
      io.monica.licenses.path="/licenses" \
      io.monica.accelerator="nvidia" \
      io.monica.ocr.processor="paddle.paddleocr-vl-1.6" \
      io.monica.ocr.cuda.version="12.8" \
      io.monica.ocr.paddlex.version="3.7.0" \
      io.monica.ocr.vllm.version="0.10.2"

COPY vllm-entrypoint.sh /usr/local/bin/paddleocr-vllm-entrypoint
COPY gateway/model_manifest.py /usr/local/lib/monica-model-manifest.py
COPY licenses /licenses
COPY --from=dependencies-vllm-cu128 /opt/license-bundle/python /licenses/python
COPY model-provenance.lock.json /usr/share/monica-ocr/provenance/model-provenance.lock.json
COPY requirements-vllm-cu128.lock /usr/share/monica-ocr/provenance/requirements-vllm-cu128.lock
COPY paddleocr-vl-1.6-vllm.yaml /usr/share/monica-ocr/config/paddleocr-vl-1.6-vllm.yaml
COPY --from=models-paddleocr-vl-1-6 /root/.paddlex/model-provenance.json /usr/share/monica-ocr/provenance/model-provenance.json
RUN groupadd --gid "$APP_GID" paddleocr-vllm && \
    useradd \
        --uid "$APP_UID" \
        --gid "$APP_GID" \
        --home-dir /tmp/vllm-home \
        --no-create-home \
        --shell /usr/sbin/nologin \
        paddleocr-vllm && \
    getent passwd "$APP_UID" >/dev/null && \
    chmod 0555 /usr/local/bin/paddleocr-vllm-entrypoint && \
    chmod 0444 /usr/local/lib/monica-model-manifest.py && \
    dpkg-query --show --showformat='${Package}\t${Version}\n' | sort > /licenses/debian-packages.tsv && \
    find /licenses /usr/share/monica-ocr/provenance /usr/share/monica-ocr/config -type d -exec chmod 0555 {} + && \
    find /licenses /usr/share/monica-ocr/provenance /usr/share/monica-ocr/config -type f -exec chmod 0444 {} +

COPY --from=models-paddleocr-vl-1-6 --chown=10001:10001 \
    /opt/models/PaddleOCR-VL-1.6 \
    /models/PaddleOCR-VL-1.6

RUN test -s /models/PaddleOCR-VL-1.6/config.json && \
    find /models/PaddleOCR-VL-1.6 -type d -exec chmod 0555 {} + && \
    find /models/PaddleOCR-VL-1.6 -type f -exec chmod 0444 {} +

EXPOSE 8000
HEALTHCHECK --interval=30s --timeout=5s --start-period=180s --retries=5 \
    CMD ["python", "-c", "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8000/health', timeout=3).read()"]
USER ${APP_UID}:${APP_GID}
ENTRYPOINT ["/usr/local/bin/paddleocr-vllm-entrypoint"]
CMD ["--model_name", "PaddleOCR-VL-1.6-0.9B", "--model_dir", "/models/PaddleOCR-VL-1.6", "--backend", "vllm", "--backend_config", "/usr/share/monica-ocr/config/paddleocr-vl-1.6-vllm.yaml", "--host", "0.0.0.0", "--port", "8000"]
