using Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

namespace Tairitsua.Monica.AI.OCR.UI.UIOcr.Support;

internal interface IOcrWorkbenchGateway
{
    IReadOnlyList<OcrProcessorChoice> Processors { get; }

    Task<OcrReviewResult> ExecuteAsync(
        OcrWorkbenchRequest request,
        IProgress<OcrWorkbenchProgress> progress,
        CancellationToken cancellationToken);

    ValueTask<OcrProcessorHealthView> CheckHealthAsync(
        string processorId,
        CancellationToken cancellationToken);
}
