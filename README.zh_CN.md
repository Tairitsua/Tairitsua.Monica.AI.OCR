# Tairitsua.Monica.AI.OCR

<p align="center">
  <img src="https://raw.githubusercontent.com/Tairitsua/Tairitsua.Monica.AI.OCR/main/monica-compatibility-mark.png" alt="Monica 兼容性标志" width="128" />
</p>

<p align="center">
  <a href="https://www.nuget.org/packages/Tairitsua.Monica.AI.OCR"><img src="https://img.shields.io/nuget/vpre/Tairitsua.Monica.AI.OCR.svg" alt="NuGet"></a>
  <a href="https://github.com/Tairitsua/Tairitsua.Monica.AI.OCR/actions/workflows/ci.yml"><img src="https://github.com/Tairitsua/Tairitsua.Monica.AI.OCR/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-10B981.svg" alt="许可证：MIT"></a>
</p>

<p align="center">
  <a href="README.md">English</a> | 简体中文
</p>

面向 Monica 的 Provider 无关文本识别与文档解析扩展，包含三个 PaddleOCR 3.7
处理器、可报告真实进度的配套服务，以及本地化可视化审阅工作台。

> Monica 兼容性由发布者自行声明。本社区包由第三方独立维护，与 Monica 项目不
> 存在隶属、背书或官方支持关系。

三个 NuGet 包共享版本 `0.1.0-alpha.2`：

| 包 | 用途 |
| --- | --- |
| `Tairitsua.Monica.AI.OCR` | Provider 无关的处理器目录、应用 Service 接口、强类型识别/解析协议、进度与几何结果 |
| `Tairitsua.Monica.AI.OCR.PaddleOCR` | 一个连接器包，包含可增量注册的 PP-OCRv6、PP-StructureV3 与 PaddleOCR-VL-1.6 Monica 模块 |
| `Tairitsua.Monica.AI.OCR.UI` | Provider 无关、本地化的 `/ai-ocr` 测试与审阅工作台 |

所有项目均从 NuGet 使用 Monica `1.0.0-rc.12` 包，不存在本地 Monica 源码替换。

## 工作台预览

仅使用发布包的浏览器门禁会测试 UI NuGet 包中实际交付的同一套响应式、本地化
工作台。

### 桌面端

<p align="center">
  <img src="https://raw.githubusercontent.com/Tairitsua/Tairitsua.Monica.AI.OCR/main/docs/images/ocr-workbench-zh-desktop.png" alt="桌面宽度下的简体中文 OCR 工作台" width="49%" />
  <img src="https://raw.githubusercontent.com/Tairitsua/Tairitsua.Monica.AI.OCR/main/docs/images/ocr-workbench-en-desktop.png" alt="桌面宽度下的英文 OCR 工作台" width="49%" />
</p>

### 窄屏

<p align="center">
  <img src="https://raw.githubusercontent.com/Tairitsua/Tairitsua.Monica.AI.OCR/main/docs/images/ocr-workbench-zh-mobile.png" alt="窄屏下的简体中文 OCR 工作台" width="366" />
  <img src="https://raw.githubusercontent.com/Tairitsua/Tairitsua.Monica.AI.OCR/main/docs/images/ocr-workbench-en-mobile.png" alt="窄屏下的英文 OCR 工作台" width="366" />
</p>

## 处理器选择

三个稳定 ID 分别对应清晰的操作语义：

| 处理器 ID | 操作 | 适用场景 | 运行方式 | 置信度 |
| --- | --- | --- | --- | --- |
| `paddle.pp-ocrv6` | 文本识别 | 快速多语言文本、阅读顺序与多边形 | CPU 或 NVIDIA | 文本区域的 Provider 原始置信度 |
| `paddle.pp-structure-v3` | 文档解析 | 确定性的版面、表格、公式、图表、印章、Markdown 与 DOCX | CPU 或 NVIDIA | 仅在上游提供时返回 |
| `paddle.paddleocr-vl-1.6` | 语义文档解析 | 使用 0.9B PaddleOCR-VL 模型处理复杂语义版面 | 仅 NVIDIA；流水线与 vLLM 双服务 | VLM 未提供时保持 `null` |

PP-OCRv6 Medium 自动覆盖 50 种输出语言。v6 的这些语言共用同一个统一识别模型，
因此 Provider 不展示一个实际不会切换模型的语言选择器。公共 API 将“输出语言覆盖”
和“请求时可选择的语言提示”明确分开。

模型定位遵循 [PaddleOCR 3.7 仓库](https://github.com/PaddlePaddle/PaddleOCR)、
[官方 Serving API 映射](https://www.paddleocr.ai/latest/en/version3.x/inference_deployment/serving/paddleocr_official_api/python.html)
与 [PaddleOCR-VL-1.6 说明](https://www.paddleocr.ai/main/en/version3.x/algorithm/PaddleOCR-VL/PaddleOCR-VL-1.6.html)。

## Monica 配置

安装宿主需要的包：

```bash
dotnet add package Tairitsua.Monica.AI.OCR.PaddleOCR --version 0.1.0-alpha.2
dotnet add package Tairitsua.Monica.AI.OCR.UI --version 0.1.0-alpha.2
```

Provider 包会传递引用核心抽象包。宿主可以自由组合处理器；注册为增量添加，重复的
稳定处理器 ID 会在宿主启动阶段直接失败。

```csharp
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;
using Tairitsua.Monica.AI.OCR.UI.Modules;

builder.AddMonica(monica =>
{
    var ocr = monica.AddOcr(options =>
        {
            options.MaximumInputBytes = 20 * 1024 * 1024;
            options.MaximumPageCount = 10;
        });
    ocr.UsePaddleOcrV6Provider(options =>
        options.BaseAddress = new Uri("http://127.0.0.1:8081/"));
    ocr.UsePaddleStructureV3Provider(options =>
        options.BaseAddress = new Uri("http://127.0.0.1:8083/"));
    ocr.UsePaddleOcrVl16Provider(options =>
        options.BaseAddress = new Uri("http://127.0.0.1:8084/"));

    monica.AddOcrUI();
    monica.AddUIShell()
        .AddRouteRedirect("/", "/ai-ocr");
});
```

上述显式地址对应纯 GPU Compose Profile。`.UsePaddleOcrProviders()` 便捷方法仍
保留包的 8080/8082/8084 默认端口，适合 CPU 优先或混合的本地部署。

### 输入与结果限制

Monica 宿主统一管理跨 Processor 生效的限制，工作台会在文档选择区旁直接显示
当前实际值。

| 宿主选项 | 默认值 | 有效范围 |
| --- | ---: | ---: |
| `MaximumInputBytes` | 20 MiB | 1 KiB–100 MiB |
| `MaximumPageCount` | 10 页 | 1–1,000 页 |

示例 Bridge 从 `appsettings.json` 的 `Ocr:Limits` 读取这些值，也支持标准的
ASP.NET Core 覆盖方式，例如 `Ocr__Limits__MaximumInputBytes=52428800`。

Paddle 配套容器还会独立保护解码后的图像。其默认值可通过
`OCR_MAX_INPUT_BYTES`（20 MiB）、`OCR_MAX_PAGES`（10）、
`OCR_MAX_PAGE_DIMENSION`（16,384 像素）、
`OCR_MAX_PAGE_PIXELS`（50,000,000）与
`OCR_MAX_DOCUMENT_PIXELS`（100,000,000）配置。共享的字节数和页数应与
Monica 宿主保持一致。超过任一限制时，客户端会报告具体限制类别与阈值，而不是
笼统的 HTTP 413 错误。

## 应用 API（接口）

文本识别和结构化文档解析是两个独立操作。应用与模块代码分别注入
`IOcrRecognitionService` 或 `IDocumentParsingService`，并通过稳定 ID 选择
Processor。

```csharp
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;

var progress = new Progress<OcrOperationProgress>(update =>
{
    // Accuracy 区分实测、预估和不确定进度；至少完成一页后才会出现 ETA。
});

var recognition = await recognitionService.RecognizeAsync(
    "paddle.pp-ocrv6",
    await File.ReadAllBytesAsync("invoice.png", cancellationToken),
    "invoice.png",
    new OcrRecognitionOptions(
        minimumConfidence: OcrConfidence.FromRatio(0.6),
        preprocessing:
            OcrPreprocessingFeatures.DocumentOrientationClassification |
            OcrPreprocessingFeatures.DocumentUnwarping |
            OcrPreprocessingFeatures.TextLineOrientation),
    progress,
    cancellationToken);

var parsed = await documentParsingService.ParseAsync(
    "paddle.pp-structure-v3",
    await File.ReadAllBytesAsync("report.pdf", cancellationToken),
    "report.pdf",
    new DocumentParsingOptions(
        requestedFeatures:
            DocumentParsingFeatures.Tables |
            DocumentParsingFeatures.Formulas,
        requestedExports:
            DocumentExportFormats.Markdown |
            DocumentExportFormats.Docx),
    progress,
    cancellationToken);
```

这些 Service 会先校验 Processor、输入限制、格式、语言提示、预处理、解析特性
和导出能力，再委托给已配置的 Provider。它们直接返回强类型结果，并通过
`OcrException` 报告稳定错误；调用方主动取消仍抛出
`OperationCanceledException`，并会传递到连接器及配套任务。

`OcrRecognitionFacade` 与 `DocumentParsingFacade` 是 UI 展示边界使用的适配器。
每个 Facade 都依赖对应的公共 Service 接口，并把错误转换为适合界面展示的 Monica
`Res<T>`。应用与模块使用者不需要依赖 Facade。

每个解析页面始终包含有序块及其多边形几何信息；版面与阅读顺序属于结果的基础
语义，而不是可选特性开关。`requestedFeatures` 只筛选表格、公式、图表、印章、
图片等类型化内容，不会关闭 Provider 内部必需的版面分析。

## Provider 与跨模块契约

Provider 作者实现 `Tairitsua.Monica.AI.OCR.Abstractions` 中的公共契约。每个
Provider 都实现 `IOcrProcessor`；文本识别 Provider 还实现 `IOcrRecognizer`，
结构化文档 Provider 实现 `IDocumentParser`。同一个 Provider 可以同时实现两个
能力接口。通过
`ModuleRegistration<ModuleOcr, ModuleOcrOption>.AddProcessor<TProcessor>()`
注册实现。

其他 Monica 模块集成 OCR 时，应使用 `IOcrRecognitionService` 或
`IDocumentParsingService` 以及 `Models` 中的数据类型。`IOcrRecognizer` 与
`IDocumentParser` 属于 Provider 实现契约。Facade 保持为展示/UI 适配器，不作为
主要的跨模块 API。

## 进度与结果协议

两个操作共享同一套诚实的进度模型：

- 阶段为 `Uploading`、`Queued`、`Analyzing`、`Finalizing`、`Completed`；
- 上传字节数和已完成页数属于实测值；
- 每个阶段内的比例有界且单调；
- ETA 明确标记为基于当前任务的预估，并且至少完成一页后才展示；
- 单页分析在完成前始终保持不确定状态；
- 不伪造平滑增长的百分比，也不合成不存在的置信度。

文本识别返回按页、阅读顺序排列的区域，包含稳定元素 ID、任意合法多边形、可选的
Provider 原始置信度、仅基于已报告值的汇总统计和总识别耗时。文档解析返回按顺序
排列的强类型文本、表格、公式、图表、印章、图片、键值与未知块，同时可包含
Markdown、安全二进制资源、上游 DOCX 和总解析耗时。

每一页都声明输入栅格尺寸与必需的坐标范围。只有 Provider 同时返回与坐标范围对齐
的处理后页面栅格时，叠加框才是安全的；没有对齐栅格时，调用方必须禁用 Overlay，
不能将处理后坐标画在未对齐的源图上。规范 JSON 不包含 Paddle 原始 Payload，也不
内嵌 Base64 资源。

## 异步配套服务协议

NuGet 不适合承载 Python 运行时、Paddle 原生库、数 GB 模型和多个 CUDA 变体。
因此连接器保持轻量，并连接版本匹配的 OCI 配套服务：

```text
POST   /v1/jobs              multipart 本地文件与强类型 JSON 选项
GET    /v1/jobs/{id}         状态、阶段、页数、时间戳与失败信息
GET    /v1/jobs/{id}/result  完成后的 Provider 结果与资源
DELETE /v1/jobs/{id}         立即取消排队任务，或在下一安全页边界取消运行任务
```

状态和结果 GET 仅在没有 HTTP 状态码的传输 `HttpRequestException` 时，最多重试两次，
分别等待 200 ms 和 400 ms。重试只读取同一任务，沿用原端到端截止时间并响应取消。
连接器不重试上传、取消请求、HTTP 错误响应或无效 JSON／协议结果；失败上传不能自动重发。

服务禁止远程 URL 输入。每个服务只有一个推理 Worker、容量为四的有界队列，最大
输入 20 MiB、最多十页；结果仅在内存保留 15 分钟，临时文件会被清理，不持久化
文档数据。

## 分层 OCI 镜像

`docker-bake.hcl` 构建六个 `linux/amd64` 目标。模型制品已经包含在不可变层中，
服务启动时不下载模型。

| Bake 目标 / Tag 后缀 | 加速器 | 服务 |
| --- | --- | --- |
| `pp-ocrv6-cpu-amd64` | CPU | PP-OCRv6 Gateway |
| `pp-ocrv6-nvidia-cu126-amd64` | NVIDIA CUDA 12.6 | PP-OCRv6 Gateway |
| `pp-structure-v3-cpu-amd64` | CPU | PP-StructureV3 Gateway |
| `pp-structure-v3-nvidia-cu126-amd64` | NVIDIA CUDA 12.6 | PP-StructureV3 Gateway |
| `paddleocr-vl-1-6-nvidia-cu126-amd64` | NVIDIA CUDA 12.6 | PaddleOCR-VL 流水线/Gateway |
| `paddleocr-vl-1-6-vllm-nvidia-cu128-amd64` | NVIDIA CUDA 12.8 | PaddleOCR-VL vLLM Sidecar |

vLLM Sidecar 刻意标记为 `cu128`：PaddleX 3.7 的
`genai-vllm-server` 集成固定使用 vLLM `0.10.2`、Torch `2.8.0` 及其
CUDA 12.8 依赖族。Sidecar 从 Digest 固定的 Python 3.10 基础镜像构建这套与上游
兼容的依赖，并使用经审核、完整 Hash 锁定的 Wheel 依赖图；PaddleX 会为该版本注册
兼容的 PaddleOCR-VL 模型插件。Paddle 流水线仍使用固定的 CUDA 12.6 PaddlePaddle
Wheel。全部 GPU 目标都要求 NVIDIA
Container Toolkit 与兼容驱动；没有可见 CUDA 设备时会直接失败，绝不静默回退到 CPU。

Sidecar 内置
[`paddleocr-vl-1.6-vllm.yaml`](containers/paddleocr/paddleocr-vl-1.6-vllm.yaml)，
其中唯一生效的覆盖项是 `gpu-memory-utilization: 0.7`。PaddleX 3.7 默认的 0.5
可以在本地 RTX A2000 12GB 上加载 BF16 0.9B 模型，但无法分配任何 KV Cache Block。
固定的 0.7 配置保留上游 16,384 Token Context、不使用量化，并保持其余默认值；实测
可提供 2.22 GiB KV Cache，并通过四页推理和安全页边界取消。Pipeline 与 Sidecar
合计显存峰值约 11.6 GiB，仅余约 0.5 GiB，因此该显卡不应同时承载其他显存工作负载。

构建完整矩阵：

```bash
docker buildx bake --file docker-bake.hcl
```

可以通过 `PYPI_INDEX_URL` 让 Bake 使用可信的本地或区域 Python 包镜像。
默认值仍为 `https://pypi.org/simple`；所有选中的 Wheel 仍必须匹配仓库中固定的
SHA-256，因此更换传输镜像不会放宽制品身份校验。

```bash
PYPI_INDEX_URL=https://your-mirror.example/simple \
  docker buildx bake --file docker-bake.hcl
```

Compose Profile 只启动宿主实际需要的处理器：

```bash
# PP-OCRv6：http://127.0.0.1:8080
docker compose --profile ocr-cpu up -d

# PP-StructureV3：http://127.0.0.1:8082
docker compose --profile structure-cpu up -d

# GPU 变体：端口分别为 8081 与 8083
docker compose --profile ocr-gpu up -d
docker compose --profile structure-gpu up -d

# PaddleOCR-VL Gateway：http://127.0.0.1:8084；同时启动流水线和 vLLM
# 12 GiB 显卡启动此 Profile 前，应先停止其他 GPU Processor。
docker compose --profile vl-gpu up -d
```

Profile 默认只绑定回环地址，根文件系统只读，移除 Linux Capabilities，启用
`no-new-privileges`，限制进程和可写内存资源，并为 GPU 服务保留 NVIDIA 设备。
可以使用 `PPOCRV6_CPU_HOST_PORT`、`PPOCRV6_GPU_HOST_PORT`、
`PPSTRUCTURE_CPU_HOST_PORT`、`PPSTRUCTURE_GPU_HOST_PORT` 或
`PADDLEOCR_VL_HOST_PORT` 覆盖宿主端口。

只有隔离的 vLLM Sidecar 使用可执行 `/tmp`，因为 TorchInductor 与 Triton 需要从中
加载即时生成的 CUDA 模块；Paddle Gateway 的临时文件系统仍保持 `noexec`。VL
Compose Profile 会显式让内部别名 `paddleocr-vl-vllm` 绕过宿主 HTTP Proxy；同时
Gateway 入口脚本会从 `OCR_VLM_SERVER_URL` 提取主机名，并追加到两种 `NO_PROXY`
变量。即使编排器分配了不同的受信任 Sidecar 主机名，或容器运行时注入了代理变量，
内部流量也不会误走宿主代理。

Python 包与 Paddle Wheel 固定版本并通过 SHA-256 锁定，上游基础镜像固定 Digest。
仓库内的
[`model-provenance.lock.json`](containers/paddleocr/model-provenance.lock.json)
把三条流水线使用的每个模型绑定到 PaddleX `v3.7.0` 的精确提交
`e0068ce0bfe75b2992e5b38d06a0393c70f887f7`、官方 BOS 制品 URL、字节数、
SHA-256、不可变模型卡提交和 Apache-2.0 声明。构建先验证完整制品，再进行安全
解包，并在禁网状态下初始化 PaddleX。完整锁、目标专属回执和逐文件运行时清单都会
保留在最终镜像中。

BuildKit 复用依赖、Gateway、模型、文档预处理和加速器层，但不会把不同 CPU/GPU/
模型组合伪装成一个所谓的“通用 GPU 镜像”。发布镜像附带 SPDX SBOM 与最大化
SLSA Provenance 证明；每个镜像还包含 `/licenses`，其中保留本项目 MIT 许可证、
第三方说明、Python 包许可证元数据与文件及精确包清单。vLLM 镜像还会在该目录记录
完整且 Hash 锁定的 CUDA 12.8 Python Distribution 依赖图。如果 Python
Distribution 声明的许可证文件无法被收集，镜像构建会采用 Fail-closed 策略直接失败；
镜像检查器也会独立拒绝不完整的清单。

## OCR 审阅工作台

`/ai-ocr` 页面会发现已注册处理器，并根据能力动态调整控件与结果 Tab。它支持
文件选择、拖放、剪贴板粘贴，图片/PDF/TIFF 校验与页数展示，预处理，适用时的
置信度过滤，本地化阶段/进度/ETA/耗时，取消操作和清晰的 Provider 错误。

双栏审阅界面将 Provider 返回的对齐页面栅格与强类型结果同步。鼠标 Hover 或键盘
Focus 结果会高亮对应多边形，点击或触摸可固定；选择多边形会滚动到对应结果，按
Escape 或点击空白画布可清除选择。页面导航、25–400% 缩放、适应/重置、平移、
Overlay 开关、元素过滤以及安全的表格/公式/图表/印章/图片预览均已提供。界面不会
渲染 Provider HTML 或脚本。

所有处理器都可导出规范 JSON；文本识别可导出 UTF-8 TXT；文档解析可导出
Markdown 与资源 ZIP，并在上游提供时导出 DOCX。文件名和资源大小均有限制。
纠错/编辑以及信息抽取/Q&A 不属于本版本范围。

## 开发与验证

```bash
dotnet restore Tairitsua.Monica.AI.OCR.slnx --locked-mode
dotnet build Tairitsua.Monica.AI.OCR.slnx --configuration Release --no-restore
dotnet test Tairitsua.Monica.AI.OCR.slnx --configuration Release --no-build
dotnet pack Tairitsua.Monica.AI.OCR.slnx --configuration Release --no-build --output artifacts

python scripts/validate_repository.py --root .
python scripts/validate_localization.py --root . --strict
python scripts/validate_paddle_cuda_lock.py --root .
python -m unittest discover --start-directory scripts/tests --verbose
python scripts/inspect_packages.py --root . --artifacts artifacts
python scripts/verify_package_consumers.py --root . --artifacts artifacts
# 构建本地镜像后：
python scripts/inspect_image_contents.py --root .

# 规范部署拓扑门禁；以下命令会运行全部真实 Compose Profile：
python scripts/smoke_images.py --root . --accelerator cpu --skip-build
python scripts/smoke_images.py --root . --accelerator nvidia --skip-build

# 确定性的真实浏览器 UI 门禁（使用 Fixture Service，不替代模型推理）。
# 默认命令会自行构建并运行项目 Host，适合作为快速开发门禁：
python -m pip install "playwright==1.58.0"
python -m playwright install chromium
python scripts/browser_workbench.py --root . --artifacts .tmp/browser-workbench/local

# 最终的纯 NuGet 门禁：临时 Web Host 只从下列三个制品与 NuGet.org 恢复，
# 不引用仓库中的任何项目：
python scripts/browser_workbench.py \
  --root . \
  --package-artifacts artifacts \
  --package-version 0.1.0-alpha.2 \
  --artifacts .tmp/browser-workbench/packages
```

纯 NuGet 模式使用隔离的包缓存，NuGet Source 严格限定为 `artifacts` 与
NuGet.org。它会拒绝 `project.assets.json` 中的任何 `project` Library，要求三个
OCR Library 均以精确版本从本地制品源恢复，并将临时 Host 的所有警告提升为错误。
门禁会保留生成的项目与 NuGet 配置、Lock File、还原 Assets、包哈希、还原/构建日志以及
`packaged-host-proof.json`。不传 `--package-artifacts` 时，仍使用检入的示例 Bridge
作为开发 Host。

### PaddleX 到 NuGet 映射的真实证据

仓库内的 Provider JSON 是确定性的协议与安全 Fixture，不声称它们来自真实推理。
打包 NuGet 制品并启动本机构建的 Gateway 后，运行仅依赖已打包 NuGet 的真实探针：

```bash
python scripts/generate_ocr_smoke_image.py --output .tmp/ocr-smoke-2.tiff --pages 2
python scripts/generate_ocr_smoke_image.py --output .tmp/ocr-smoke-4.pdf --pages 4

python scripts/verify_live_provider.py \
  --root . --artifacts artifacts \
  --capture-directory .tmp/live-provider-captures/cpu \
  --processor paddle.pp-ocrv6 --endpoint http://127.0.0.1:8080/ \
  --input .tmp/ocr-smoke-2.tiff --expected-pages 2 --timeout-seconds 1200

python scripts/verify_live_provider.py \
  --root . --artifacts artifacts \
  --capture-directory .tmp/live-provider-captures/cpu \
  --processor paddle.pp-structure-v3 --endpoint http://127.0.0.1:8082/ \
  --input .tmp/ocr-smoke-4.pdf --expected-pages 4 --timeout-seconds 1800
```

NVIDIA PP-OCRv6、PP-StructureV3 与 PaddleOCR-VL Profile 分别使用端口
`8081`、`8083` 与 `8084`，并将捕获目录设为
`.tmp/live-provider-captures/gpu`。VL 使用处理器 ID
`paddle.paddleocr-vl-1.6`，超时可设为上限 3600 秒。

探针只从 `artifacts` 恢复精确版本的
`Tairitsua.Monica.AI.OCR.PaddleOCR`，调用其公开 Connector，并在映射前截获
真实 `/result` 响应。`gateway-result.sanitized.json` 保留未知的 PaddleX 3.7
字段与几何数据，仅替换输入路径和二进制正文；Manifest 保留原始/脱敏结果哈希及
原始二进制长度与哈希。`mapper-proof.json` 则证明已打包 Connector 生成了规范的
类型化元素、多边形、置信度语义、对齐页面、资源、耗时和进度。保留捕获结果时只应
使用生成的非敏感输入，因为识别文本不会被脱敏。

三个真实捕获全部通过后，将它们作为一组不可拆分的 Fixture 提升（下列路径是实时
探针创建的处理器目录）：

```bash
python scripts/promote_paddlex_fixtures.py promote \
  --root . --artifacts artifacts \
  --fixture-directory tests/Test.Tairitsua.Monica.AI.OCR.PaddleOCR/Fixtures/Exact \
  --capture paddle.pp-ocrv6=.tmp/live-provider-captures/cpu/paddle-pp-ocrv6 \
  --capture paddle.pp-structure-v3=.tmp/live-provider-captures/cpu/paddle-pp-structure-v3 \
  --capture paddle.paddleocr-vl-1.6=.tmp/live-provider-captures/gpu/paddle-paddleocr-vl-1-6

python scripts/promote_paddlex_fixtures.py validate \
  --root . \
  --fixture-directory tests/Test.Tairitsua.Monica.AI.OCR.PaddleOCR/Fixtures/Exact
```

提升过程会在改动任何已检入 Fixture 前拒绝不完整、过期、被篡改、映射失败或手工
拼装的捕获。三个捕获必须记录完全一致的包版本以及 Core/Connector SHA-256 集合，且
该证据必须与 `artifacts` 中当前的 NuGet 文件一致。捕获前只打包一次，在捕获与提升
之间不要重新构建或替换这些包。后续验证会将这些包哈希视为不可变的历史捕获证据；
当前包则由纯包消费者独立检查并执行。普通 Provider 测试强制读取并检查三个提升后
的 Bundle；用于畸形响应与安全测试的合成 Fixture 仍独立保留。

CI 以零警告构建，验证协议与纯 NuGet 消费者，然后从隔离的已打包制品 Host 驱动
英文桌面和中文 390 px 工作台。两种语言与视口都会执行全部三个 Processor 以及完整
的交互、进度、安全预览和导出检查；CI 还会对 PP-OCRv6 与 PP-StructureV3 执行真实
CPU 推理。浏览器
制品包含截图、Playwright Trace、下载文件、Bridge 日志和机器可读报告。手动触发的
NVIDIA 工作流会构建并运行所有 GPU 目标、证明
CUDA 确实启用、启动 VL 流水线与 vLLM，并验证多页进度及取消。受保护的发布流程
拒绝已存在的不可变 NuGet 版本或 GHCR Tag，测试每个本地加载的镜像，并使用已打包
的 NuGet Connector 对 CPU、GPU 变体和 VL 流水线分别进行真实映射证明，然后复用已
验证的 BuildKit 缓存导出带 SBOM 和 Provenance 证明的镜像图。远端门禁要求每个可运行
Manifest 与 Config Digest 都和本地测试结果一致，并要求两类证明绑定到该 Manifest。

## 许可证

本仓库采用 MIT 许可证。Monica、PaddleOCR、PaddleX、PaddlePaddle、vLLM、
MudBlazor、模型制品、容器基础镜像与传递依赖均保留各自许可证。详见
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 与 [SECURITY.md](SECURITY.md)。
