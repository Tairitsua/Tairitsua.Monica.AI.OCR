using Tairitsua.Monica.AI.OCR.Models;

namespace Tairitsua.Monica.AI.OCR.Abstractions;

/// <summary>Recognizes text through a provider-neutral OCR contract.</summary>
public interface IOcrRecognizer : IOcrProcessor
{
    /// <summary>Recognizes text in one trusted document.</summary>
    Task<OcrRecognitionResult> RecognizeAsync(
        OcrRecognitionRequest request,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
