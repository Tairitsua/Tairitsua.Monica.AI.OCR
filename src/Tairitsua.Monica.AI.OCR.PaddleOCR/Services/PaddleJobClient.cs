using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Models;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;

namespace Tairitsua.Monica.AI.OCR.PaddleOCR.Services;

internal sealed class PaddleJobClient(
    IHttpClientFactory httpClientFactory,
    IPaddleJobClientOptions options,
    string processorId)
{
    internal const string HttpClientName = "Tairitsua.Monica.AI.OCR.PaddleOCR.Jobs";
    private const int MaximumHealthResponseBytes = 64 * 1024;
    private const int MaximumErrorResponseBytes = 16 * 1024;
    private const int MAXIMUM_JOB_GET_RETRIES = 2;
    private static readonly TimeSpan JOB_GET_RETRY_DELAY = TimeSpan.FromMilliseconds(200);
    private const string LimitErrorCode = "ocrLimitExceeded";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<PaddleJobExecutionResult> ExecuteAsync(
        OcrDocument document,
        object processorOptions,
        IProgress<OcrOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(processorOptions);

        var timer = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(options.RequestTimeout);
        string? jobId = null;

        try
        {
            jobId = await SubmitAsync(document, processorOptions, timer, progress, deadline.Token)
                .ConfigureAwait(false);
            var result = await AwaitResultAsync(jobId, timer, progress, deadline.Token).ConfigureAwait(false);
            return new PaddleJobExecutionResult(result, timer.Elapsed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (jobId is not null)
            {
                await TryCancelAsync(jobId).ConfigureAwait(false);
            }

            throw;
        }
        catch (OperationCanceledException exception)
        {
            if (jobId is not null)
            {
                await TryCancelAsync(jobId).ConfigureAwait(false);
            }

            throw new OcrException(
                OcrErrorCode.ProcessorTimeout,
                "The PaddleOCR processor did not complete before the configured deadline.",
                exception);
        }
        catch (HttpRequestException exception)
        {
            throw new OcrException(
                OcrErrorCode.ProcessorUnavailable,
                "The PaddleOCR companion service is unavailable.",
                exception);
        }
        catch (JsonException exception)
        {
            throw InvalidResponse(exception);
        }
        catch (IOException exception)
        {
            throw InvalidResponse(exception);
        }
    }

    public async ValueTask<OcrProcessorHealth> CheckHealthAsync(
        OcrProcessorDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(options.HealthCheckTimeout);

        try
        {
            using var response = await Client.GetAsync(
                CreateEndpoint("health"),
                HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Unavailable(descriptor, timer.Elapsed);
            }

            var bytes = await LimitedHttpContentReader.ReadAsync(
                response.Content,
                MaximumHealthResponseBytes,
                deadline.Token).ConfigureAwait(false);
            var health = JsonSerializer.Deserialize<PaddleHealthResponse>(bytes, JsonOptions);
            var ready = health is not null &&
                        string.Equals(health.Status, "ready", StringComparison.Ordinal) &&
                        string.Equals(health.ProcessorId, processorId, StringComparison.Ordinal) &&
                        string.Equals(health.ProviderVersion, "3.7.0", StringComparison.Ordinal);
            return ready
                ? new OcrProcessorHealth(descriptor, true, "PaddleOCR is ready.", timer.Elapsed)
                : Unavailable(descriptor, timer.Elapsed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or OperationCanceledException or JsonException or IOException or OcrException)
        {
            return Unavailable(descriptor, timer.Elapsed);
        }
    }

    private HttpClient Client => httpClientFactory.CreateClient(HttpClientName);

    private async Task<string> SubmitAsync(
        OcrDocument document,
        object processorOptions,
        Stopwatch timer,
        IProgress<OcrOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new OcrOperationProgress(
            OcrOperationStage.Uploading,
            OcrProgressAccuracy.Measured,
            timer.Elapsed,
            completedUnits: 0,
            totalUnits: document.Length,
            unit: OcrProgressUnit.Bytes));

        using var upload = new ProgressByteArrayContent(
            document.ToArray(),
            document.MediaType,
            sent => progress?.Report(new OcrOperationProgress(
                OcrOperationStage.Uploading,
                OcrProgressAccuracy.Measured,
                timer.Elapsed,
                completedUnits: sent,
                totalUnits: document.Length,
                unit: OcrProgressUnit.Bytes)));
        using var form = new MultipartFormDataContent();
        form.Add(upload, "file", GetTransportFileName(document.Format));
        form.Add(
            new StringContent(JsonSerializer.Serialize(processorOptions, JsonOptions), Encoding.UTF8),
            "options");

        using var request = new HttpRequestMessage(HttpMethod.Post, CreateEndpoint("v1/jobs"))
        {
            Content = form
        };
        using var response = await Client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        var create = await ReadAsync<PaddleCreateJobResponse>(
            response.Content,
            options.MaximumResponseBytes,
            cancellationToken).ConfigureAwait(false);
        var id = ValidateJobId(create.Id);
        progress?.Report(new OcrOperationProgress(
            OcrOperationStage.Queued,
            OcrProgressAccuracy.Indeterminate,
            timer.Elapsed));
        return id;
    }

    private async Task<PaddleJobResult> AwaitResultAsync(
        string jobId,
        Stopwatch timer,
        IProgress<OcrOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        int? totalPages = null;
        var completedPages = 0;
        DateTimeOffset? analysisStartedAt = null;

        while (true)
        {
            var status = await ReadJobAsync<PaddleJobStatus>(
                $"v1/jobs/{jobId}", cancellationToken).ConfigureAwait(false);
            ValidateStatus(
                status,
                jobId,
                ref totalPages,
                ref completedPages,
                ref analysisStartedAt);

            switch (status.State)
            {
                case "queued":
                    progress?.Report(new OcrOperationProgress(
                        OcrOperationStage.Queued,
                        OcrProgressAccuracy.Indeterminate,
                        timer.Elapsed));
                    break;
                case "running":
                    if (string.Equals(status.Stage, "finalizing", StringComparison.Ordinal))
                    {
                        progress?.Report(new OcrOperationProgress(
                            OcrOperationStage.Finalizing,
                            OcrProgressAccuracy.Indeterminate,
                            timer.Elapsed));
                    }
                    else
                    {
                        ReportAnalysis(
                            progress,
                            timer.Elapsed,
                            analysisStartedAt!.Value,
                            completedPages,
                            totalPages!.Value);
                    }

                    break;
                case "succeeded":
                    progress?.Report(new OcrOperationProgress(
                        OcrOperationStage.Finalizing,
                        OcrProgressAccuracy.Indeterminate,
                        timer.Elapsed));
                    return await GetResultAsync(jobId, totalPages!.Value, cancellationToken).ConfigureAwait(false);
                case "failed":
                    throw new OcrException(
                        OcrErrorCode.ProcessorFailure,
                        string.IsNullOrWhiteSpace(status.Error?.Message)
                            ? "The PaddleOCR processor could not process this document."
                            : status.Error.Message);
                case "canceled":
                    throw new OcrException(
                        OcrErrorCode.ProcessorFailure,
                        "The PaddleOCR processor canceled the operation.");
                default:
                    throw InvalidResponse();
            }

            await Task.Delay(options.PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<PaddleJobResult> GetResultAsync(
        string jobId,
        int expectedPageCount,
        CancellationToken cancellationToken)
    {
        var result = await ReadJobAsync<PaddleJobResult>(
            $"v1/jobs/{jobId}/result", cancellationToken).ConfigureAwait(false);
        if (!string.Equals(result.ProcessorId, processorId, StringComparison.Ordinal) ||
            !string.Equals(result.ProviderVersion, "3.7.0", StringComparison.Ordinal) ||
            result.Pages is null ||
            result.Pages.Count != expectedPageCount ||
            result.Pages.Any(static page => page is null))
        {
            throw InvalidResponse();
        }

        return result;
    }

    private async Task<T> ReadJobAsync<T>(string relativePath, CancellationToken cancellationToken)
    {
        for (var retry = 0; ; retry++)
        {
            var receivedHttpFailure = false;
            try
            {
                using var response = await Client.GetAsync(
                    CreateEndpoint(relativePath),
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                receivedHttpFailure = !response.IsSuccessStatusCode;
                await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
                return await ReadAsync<T>(response.Content, options.MaximumResponseBytes, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (
                !receivedHttpFailure && exception.StatusCode is null && retry < MAXIMUM_JOB_GET_RETRIES &&
                !cancellationToken.IsCancellationRequested)
            {
                // Re-read the existing job only; never resubmit input or extend its deadline.
                await Task.Delay(JOB_GET_RETRY_DELAY * (retry + 1), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task TryCancelAsync(string jobId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Delete,
                CreateEndpoint($"v1/jobs/{jobId}"));
            using var response = await Client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            await EnsureSuccessAsync(response, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or OperationCanceledException or OcrException)
        {
            // Cancellation is best effort; the gateway still cleans every terminal/expired job.
        }
    }

    private static void ReportAnalysis(
        IProgress<OcrOperationProgress>? progress,
        TimeSpan elapsed,
        DateTimeOffset analysisStartedAt,
        int completedPages,
        int totalPages)
    {
        if (totalPages == 1)
        {
            progress?.Report(new OcrOperationProgress(
                OcrOperationStage.Analyzing,
                OcrProgressAccuracy.Indeterminate,
                elapsed));
            return;
        }

        var analysisElapsed = DateTimeOffset.UtcNow - analysisStartedAt;
        TimeSpan? remaining = null;
        if (analysisElapsed > TimeSpan.Zero &&
            completedPages is > 0 && completedPages < totalPages)
        {
            var remainingTicks = analysisElapsed.Ticks * (totalPages - completedPages) / completedPages;
            remaining = TimeSpan.FromTicks(Math.Max(0, remainingTicks));
        }

        progress?.Report(new OcrOperationProgress(
            OcrOperationStage.Analyzing,
            OcrProgressAccuracy.Measured,
            elapsed,
            completedUnits: completedPages,
            totalUnits: totalPages,
            unit: OcrProgressUnit.Pages,
            estimatedRemaining: remaining));
    }

    private void ValidateStatus(
        PaddleJobStatus status,
        string jobId,
        ref int? totalPages,
        ref int completedPages,
        ref DateTimeOffset? analysisStartedAt)
    {
        if (!string.Equals(status.Id, jobId, StringComparison.Ordinal) ||
            !string.Equals(status.ProcessorId, processorId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(status.State) ||
            string.IsNullOrWhiteSpace(status.Stage) ||
            status.CompletedPages is not { } completed ||
            status.TotalPages is not { } total ||
            total <= 0 || completed < completedPages || completed > total ||
            totalPages is { } previousTotal && previousTotal != total)
        {
            throw InvalidResponse();
        }

        var validStage = status.State switch
        {
            "queued" => status.Stage == "queued" && completed == 0,
            "running" => status.Stage is "analyzing" or "finalizing",
            "succeeded" => status.Stage == "completed" && completed == total,
            "failed" or "canceled" => status.Stage == "completed",
            _ => false
        };
        if (!validStage)
        {
            throw InvalidResponse();
        }

        ValidateStatusTimestamps(status, ref analysisStartedAt);

        totalPages ??= total;
        completedPages = completed;
    }

    private static void ValidateStatusTimestamps(
        PaddleJobStatus status,
        ref DateTimeOffset? analysisStartedAt)
    {
        var now = DateTimeOffset.UtcNow;
        if (status.CreatedAt is not { } createdAt || createdAt > now.AddSeconds(5))
        {
            throw InvalidResponse();
        }

        if (status.StartedAt is { } startedAt)
        {
            if (startedAt < createdAt || startedAt > now.AddSeconds(5) ||
                analysisStartedAt is { } previousStart && previousStart != startedAt)
            {
                throw InvalidResponse();
            }

            analysisStartedAt ??= startedAt;
        }

        var requiresStart = status.State is "running" or "succeeded" or "failed";
        var terminal = status.State is "succeeded" or "failed" or "canceled";
        if (requiresStart && status.StartedAt is null ||
            !terminal && status.CompletedAt is not null ||
            terminal && status.CompletedAt is not { } completedAt ||
            status.CompletedAt is { } terminalAt &&
            (terminalAt < (status.StartedAt ?? createdAt) || terminalAt > now.AddSeconds(5)))
        {
            throw InvalidResponse();
        }
    }

    private static string ValidateJobId(string? value)
    {
        if (value is null || value.Length != 32 || value.Any(static character => !char.IsAsciiHexDigit(character)))
        {
            throw InvalidResponse();
        }

        return value;
    }

    private static string GetTransportFileName(OcrDocumentFormat format) => format switch
    {
        OcrDocumentFormat.Png => "document.png",
        OcrDocumentFormat.Jpeg => "document.jpg",
        OcrDocumentFormat.WebP => "document.webp",
        OcrDocumentFormat.Bmp => "document.bmp",
        OcrDocumentFormat.Tiff => "document.tiff",
        OcrDocumentFormat.Pdf => "document.pdf",
        _ => throw new OcrException(OcrErrorCode.UnsupportedFormat, "The document format is unsupported.")
    };

    private static async Task<T> ReadAsync<T>(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        var bytes = await LimitedHttpContentReader.ReadAsync(content, maximumBytes, cancellationToken)
            .ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes, JsonOptions) ?? throw InvalidResponse();
    }

    private Uri CreateEndpoint(string relativePath) => new(options.BaseAddress, relativePath);

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var statusCode = response.StatusCode;
        if ((int)statusCode is >= 200 and <= 299)
        {
            return;
        }

        if (statusCode == HttpStatusCode.RequestEntityTooLarge)
        {
            var violation = await TryReadLimitViolationAsync(response.Content, cancellationToken)
                .ConfigureAwait(false);
            if (violation is not null)
            {
                throw new OcrException(
                    OcrErrorCode.PayloadTooLarge,
                    "The PaddleOCR companion service rejected the document because a configured limit was exceeded.",
                    violation);
            }
        }

        var code = statusCode switch
        {
            HttpStatusCode.RequestEntityTooLarge => OcrErrorCode.PayloadTooLarge,
            HttpStatusCode.UnsupportedMediaType => OcrErrorCode.UnsupportedFormat,
            HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest => OcrErrorCode.InvalidInput,
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => OcrErrorCode.ProcessorTimeout,
            HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable =>
                OcrErrorCode.ProcessorUnavailable,
            _ => OcrErrorCode.ProcessorFailure
        };
        throw new OcrException(code, "The PaddleOCR companion service rejected the operation.");
    }

    private static async Task<OcrLimitViolation?> TryReadLimitViolationAsync(
        HttpContent content,
        CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await LimitedHttpContentReader.ReadAsync(
                content,
                MaximumErrorResponseBytes,
                cancellationToken).ConfigureAwait(false);
            var detail = JsonSerializer.Deserialize<PaddleErrorResponse>(bytes, JsonOptions)?.Detail;
            if (detail is null ||
                !string.Equals(detail.Code, LimitErrorCode, StringComparison.Ordinal) ||
                detail.Limit is not > 0 ||
                detail.Actual is { } actual && actual <= detail.Limit ||
                !TryMapLimitKind(detail.Kind, out var kind))
            {
                return null;
            }

            return new OcrLimitViolation(kind, detail.Limit.Value, detail.Actual);
        }
        catch (Exception exception) when (exception is JsonException or IOException or OcrException)
        {
            return null;
        }
    }

    private static bool TryMapLimitKind(string? value, out OcrLimitKind kind)
    {
        kind = value switch
        {
            "inputBytes" => OcrLimitKind.InputBytes,
            "pageCount" => OcrLimitKind.PageCount,
            "pageDimension" => OcrLimitKind.PageDimension,
            "pagePixels" => OcrLimitKind.PagePixels,
            "documentPixels" => OcrLimitKind.DocumentPixels,
            _ => default
        };
        return value is "inputBytes" or "pageCount" or "pageDimension" or "pagePixels" or "documentPixels";
    }

    private static OcrProcessorHealth Unavailable(OcrProcessorDescriptor descriptor, TimeSpan latency) =>
        new(descriptor, false, "PaddleOCR is unavailable.", latency);

    private static OcrException InvalidResponse(Exception? innerException = null) => innerException is null
        ? new OcrException(
            OcrErrorCode.InvalidProcessorResponse,
            "The PaddleOCR companion service returned an invalid response.")
        : new OcrException(
            OcrErrorCode.InvalidProcessorResponse,
            "The PaddleOCR companion service returned an invalid response.",
            innerException);

    private sealed class ProgressByteArrayContent : HttpContent
    {
        private readonly byte[] _content;
        private readonly Action<long> _report;

        internal ProgressByteArrayContent(byte[] content, string mediaType, Action<long> report)
        {
            _content = content;
            _report = report;
            Headers.ContentType = MediaTypeHeaderValue.Parse(mediaType);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken)
        {
            const int chunkSize = 64 * 1024;
            var offset = 0;
            while (offset < _content.Length)
            {
                var count = Math.Min(chunkSize, _content.Length - offset);
                await stream.WriteAsync(_content.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
                offset += count;
                _report(offset);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _content.Length;
            return true;
        }
    }
}
