using Tairitsua.Monica.AI.OCR.Models;

namespace Tairitsua.Monica.AI.OCR.Abstractions;

/// <summary>Parses structured documents through a provider-neutral contract.</summary>
public interface IDocumentParser : IOcrProcessor
{
    /// <summary>Parses one trusted document into ordered typed blocks.</summary>
    Task<DocumentParsingResult> ParseAsync(
        DocumentParsingRequest request,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
