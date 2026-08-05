using Tairitsua.Monica.AI.OCR.Models;

namespace Tairitsua.Monica.AI.OCR.Abstractions;

/// <summary>
/// Provides application-facing text recognition through the processors composed by the host.
/// </summary>
public interface IOcrRecognitionService
{
    /// <summary>Gets the processors that support text recognition.</summary>
    IReadOnlyList<OcrProcessorDescriptor> Processors { get; }

    /// <summary>Creates a validated OCR document from bytes and recognizes its text.</summary>
    /// <param name="processorId">The registered processor identifier.</param>
    /// <param name="content">The trusted document content.</param>
    /// <param name="fileName">The document file name, including its extension.</param>
    /// <param name="options">Optional recognition behavior.</param>
    /// <param name="progress">Optional operation progress sink.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The typed recognition result.</returns>
    Task<OcrRecognitionResult> RecognizeAsync(
        string processorId,
        ReadOnlyMemory<byte> content,
        string fileName,
        OcrRecognitionOptions? options = null,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Recognizes one validated request through the selected processor.</summary>
    /// <param name="processorId">The registered processor identifier.</param>
    /// <param name="request">The recognition request.</param>
    /// <param name="progress">Optional operation progress sink.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The typed recognition result.</returns>
    Task<OcrRecognitionResult> RecognizeAsync(
        string processorId,
        OcrRecognitionRequest request,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Checks readiness of one recognition processor.</summary>
    /// <param name="processorId">The registered processor identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The processor health snapshot.</returns>
    ValueTask<OcrProcessorHealth> CheckHealthAsync(
        string processorId,
        CancellationToken cancellationToken = default);
}
