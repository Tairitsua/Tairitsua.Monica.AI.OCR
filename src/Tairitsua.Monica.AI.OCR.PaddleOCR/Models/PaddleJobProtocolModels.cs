using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tairitsua.Monica.AI.OCR.PaddleOCR.Models;

internal sealed class PaddleCreateJobResponse
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("statusUrl")]
    public string? StatusUrl { get; init; }

    [JsonPropertyName("resultUrl")]
    public string? ResultUrl { get; init; }
}

internal sealed class PaddleErrorResponse
{
    [JsonPropertyName("detail")]
    public PaddleLimitViolationDetail? Detail { get; init; }
}

internal sealed class PaddleLimitViolationDetail
{
    [JsonPropertyName("code")]
    public string? Code { get; init; }

    [JsonPropertyName("kind")]
    public string? Kind { get; init; }

    [JsonPropertyName("limit")]
    public long? Limit { get; init; }

    [JsonPropertyName("actual")]
    public long? Actual { get; init; }
}

internal sealed class PaddleJobStatus
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("processorId")]
    public string? ProcessorId { get; init; }

    [JsonPropertyName("state")]
    public string? State { get; init; }

    [JsonPropertyName("stage")]
    public string? Stage { get; init; }

    [JsonPropertyName("completedPages")]
    public int? CompletedPages { get; init; }

    [JsonPropertyName("totalPages")]
    public int? TotalPages { get; init; }

    [JsonPropertyName("createdAt")]
    public DateTimeOffset? CreatedAt { get; init; }

    [JsonPropertyName("startedAt")]
    public DateTimeOffset? StartedAt { get; init; }

    [JsonPropertyName("completedAt")]
    public DateTimeOffset? CompletedAt { get; init; }

    [JsonPropertyName("cancelRequested")]
    public bool? CancelRequested { get; init; }

    [JsonPropertyName("error")]
    public PaddleJobError? Error { get; init; }
}

internal sealed class PaddleJobError
{
    [JsonPropertyName("code")]
    public string? Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }
}

internal sealed class PaddleJobResult
{
    [JsonPropertyName("processorId")]
    public string? ProcessorId { get; init; }

    [JsonPropertyName("providerVersion")]
    public string? ProviderVersion { get; init; }

    [JsonPropertyName("pages")]
    public List<PaddlePageResult?>? Pages { get; init; }
}

internal sealed class PaddlePageResult
{
    [JsonPropertyName("pageNumber")]
    public int? PageNumber { get; init; }

    [JsonPropertyName("inputWidth")]
    public int? InputWidth { get; init; }

    [JsonPropertyName("inputHeight")]
    public int? InputHeight { get; init; }

    [JsonPropertyName("coordinateWidth")]
    public int? CoordinateWidth { get; init; }

    [JsonPropertyName("coordinateHeight")]
    public int? CoordinateHeight { get; init; }

    [JsonPropertyName("providerResult")]
    public JsonElement ProviderResult { get; init; }

    [JsonPropertyName("alignedPageImage")]
    public PaddleBinaryPayload? AlignedPageImage { get; init; }

    [JsonPropertyName("resources")]
    public Dictionary<string, PaddleBinaryPayload?>? Resources { get; init; }

    [JsonPropertyName("markdown")]
    public PaddleMarkdownPayload? Markdown { get; init; }

    [JsonPropertyName("docx")]
    public PaddleBinaryPayload? Docx { get; init; }
}

internal sealed class PaddleBinaryPayload
{
    [JsonPropertyName("mediaType")]
    public string? MediaType { get; init; }

    [JsonPropertyName("data")]
    public string? Data { get; init; }

    [JsonPropertyName("fileName")]
    public string? FileName { get; init; }

    [JsonPropertyName("width")]
    public int? Width { get; init; }

    [JsonPropertyName("height")]
    public int? Height { get; init; }
}

internal sealed class PaddleMarkdownPayload
{
    [JsonPropertyName("text")]
    public string? Text { get; init; }
}

internal sealed class PaddleHealthResponse
{
    [JsonPropertyName("status")]
    public string? Status { get; init; }

    [JsonPropertyName("processorId")]
    public string? ProcessorId { get; init; }

    [JsonPropertyName("providerVersion")]
    public string? ProviderVersion { get; init; }
}

internal sealed record PaddleJobExecutionResult(PaddleJobResult Result, TimeSpan Duration);
