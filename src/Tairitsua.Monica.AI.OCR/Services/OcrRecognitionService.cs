using System.Diagnostics;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.Services.Support;

namespace Tairitsua.Monica.AI.OCR.Services;

internal sealed class OcrRecognitionService(OcrProcessorResolver resolver) : IOcrRecognitionService
{
    public IReadOnlyList<OcrProcessorDescriptor> Processors => resolver.GetDescriptors<IOcrRecognizer>();

    public Task<OcrRecognitionResult> RecognizeAsync(
        string processorId,
        ReadOnlyMemory<byte> content,
        string fileName,
        OcrRecognitionOptions? options,
        IProgress<OcrOperationProgress>? progress,
        CancellationToken cancellationToken) =>
        RecognizeAsync(
            processorId,
            new OcrRecognitionRequest(resolver.CreateDocument(content, fileName), options),
            progress,
            cancellationToken);

    public async Task<OcrRecognitionResult> RecognizeAsync(
        string processorId,
        OcrRecognitionRequest request,
        IProgress<OcrOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        resolver.ValidateDocument(request.Document);
        var processor = resolver.Resolve<IOcrRecognizer>(processorId);
        var descriptor = processor.Descriptor;
        var capabilities = descriptor.Capabilities.Recognition!;
        if (!capabilities.Supports(request))
        {
            throw new OcrException(
                capabilities.SupportedDocumentFormats.Contains(request.Document.Format)
                    ? OcrErrorCode.InvalidInput
                    : OcrErrorCode.UnsupportedFormat,
                "The selected OCR processor does not support this recognition request.");
        }

        var guardedProgress = new OcrProgressGuard(descriptor.Capabilities.Execution, progress);
        var timer = Stopwatch.StartNew();
        var result = await processor.RecognizeAsync(request, guardedProgress, cancellationToken).ConfigureAwait(false);
        timer.Stop();
        OcrProcessorResolver.ValidateResultProcessor(descriptor, result.Processor);
        resolver.ValidatePageCount(result.Pages.Count);
        guardedProgress.Complete(timer.Elapsed);
        return result;
    }

    public async ValueTask<OcrProcessorHealth> CheckHealthAsync(
        string processorId,
        CancellationToken cancellationToken)
    {
        var processor = resolver.Resolve<IOcrRecognizer>(processorId);
        var descriptor = processor.Descriptor;
        var health = await processor.CheckHealthAsync(cancellationToken).ConfigureAwait(false);
        OcrProcessorResolver.ValidateResultProcessor(descriptor, health.Processor);
        return health;
    }
}
