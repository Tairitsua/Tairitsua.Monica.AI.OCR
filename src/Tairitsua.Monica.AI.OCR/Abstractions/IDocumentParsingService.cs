using Tairitsua.Monica.AI.OCR.Models;

namespace Tairitsua.Monica.AI.OCR.Abstractions;

/// <summary>
/// Provides application-facing structured document parsing through the processors composed by the host.
/// </summary>
public interface IDocumentParsingService
{
    /// <summary>Gets the processors that support structured document parsing.</summary>
    IReadOnlyList<OcrProcessorDescriptor> Processors { get; }

    /// <summary>Creates a validated OCR document from bytes and parses its structure.</summary>
    /// <param name="processorId">The registered processor identifier.</param>
    /// <param name="content">The trusted document content.</param>
    /// <param name="fileName">The document file name, including its extension.</param>
    /// <param name="options">Optional document-parsing behavior.</param>
    /// <param name="progress">Optional operation progress sink.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The typed document-parsing result.</returns>
    Task<DocumentParsingResult> ParseAsync(
        string processorId,
        ReadOnlyMemory<byte> content,
        string fileName,
        DocumentParsingOptions? options = null,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Parses one validated request through the selected processor.</summary>
    /// <param name="processorId">The registered processor identifier.</param>
    /// <param name="request">The document-parsing request.</param>
    /// <param name="progress">Optional operation progress sink.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The typed document-parsing result.</returns>
    Task<DocumentParsingResult> ParseAsync(
        string processorId,
        DocumentParsingRequest request,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Checks readiness of one document-parsing processor.</summary>
    /// <param name="processorId">The registered processor identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The processor health snapshot.</returns>
    ValueTask<OcrProcessorHealth> CheckHealthAsync(
        string processorId,
        CancellationToken cancellationToken = default);
}
