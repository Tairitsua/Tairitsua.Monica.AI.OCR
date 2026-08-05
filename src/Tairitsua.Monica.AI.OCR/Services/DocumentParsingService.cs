using System.Diagnostics;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.Services.Support;

namespace Tairitsua.Monica.AI.OCR.Services;

internal sealed class DocumentParsingService(OcrProcessorResolver resolver) : IDocumentParsingService
{
    public IReadOnlyList<OcrProcessorDescriptor> Processors => resolver.GetDescriptors<IDocumentParser>();

    public Task<DocumentParsingResult> ParseAsync(
        string processorId,
        ReadOnlyMemory<byte> content,
        string fileName,
        DocumentParsingOptions? options,
        IProgress<OcrOperationProgress>? progress,
        CancellationToken cancellationToken) =>
        ParseAsync(
            processorId,
            new DocumentParsingRequest(resolver.CreateDocument(content, fileName), options),
            progress,
            cancellationToken);

    public async Task<DocumentParsingResult> ParseAsync(
        string processorId,
        DocumentParsingRequest request,
        IProgress<OcrOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        resolver.ValidateDocument(request.Document);
        var processor = resolver.Resolve<IDocumentParser>(processorId);
        var descriptor = processor.Descriptor;
        var capabilities = descriptor.Capabilities.DocumentParsing!;
        if (!capabilities.Supports(request))
        {
            throw new OcrException(
                capabilities.SupportedDocumentFormats.Contains(request.Document.Format)
                    ? OcrErrorCode.InvalidInput
                    : OcrErrorCode.UnsupportedFormat,
                "The selected OCR processor does not support this document-parsing request.");
        }

        var guardedProgress = new OcrProgressGuard(descriptor.Capabilities.Execution, progress);
        var timer = Stopwatch.StartNew();
        var result = await processor.ParseAsync(request, guardedProgress, cancellationToken).ConfigureAwait(false);
        timer.Stop();
        OcrProcessorResolver.ValidateResultProcessor(descriptor, result.Processor);
        ValidateResultFeatures(request.Options, capabilities, result);
        resolver.ValidatePageCount(result.Pages.Count);
        guardedProgress.Complete(timer.Elapsed);
        return result;
    }

    public async ValueTask<OcrProcessorHealth> CheckHealthAsync(
        string processorId,
        CancellationToken cancellationToken)
    {
        var processor = resolver.Resolve<IDocumentParser>(processorId);
        var descriptor = processor.Descriptor;
        var health = await processor.CheckHealthAsync(cancellationToken).ConfigureAwait(false);
        OcrProcessorResolver.ValidateResultProcessor(descriptor, health.Processor);
        return health;
    }

    private static void ValidateResultFeatures(
        DocumentParsingOptions options,
        DocumentParsingCapabilities capabilities,
        DocumentParsingResult result)
    {
        var requested = options.RequestedFeatures;
        var allowed = requested == DocumentParsingFeatures.None
            ? capabilities.SupportedFeatures
            : requested;
        foreach (var block in result.Pages.SelectMany(static page => page.Blocks))
        {
            var feature = block switch
            {
                OcrTextBlock => DocumentParsingFeatures.Text,
                OcrTableBlock => DocumentParsingFeatures.Tables,
                OcrFormulaBlock => DocumentParsingFeatures.Formulas,
                OcrChartBlock => DocumentParsingFeatures.Charts,
                OcrSealBlock => DocumentParsingFeatures.Seals,
                OcrImageBlock => DocumentParsingFeatures.Images,
                OcrKeyValueBlock => DocumentParsingFeatures.KeyValuePairs,
                OcrUnknownBlock when requested == DocumentParsingFeatures.None => DocumentParsingFeatures.None,
                _ => throw InvalidResultFeatures()
            };
            if (feature != DocumentParsingFeatures.None && !allowed.HasFlag(feature))
            {
                throw InvalidResultFeatures();
            }
        }
    }

    private static OcrException InvalidResultFeatures() => new(
        OcrErrorCode.InvalidProcessorResponse,
        "The document parser returned blocks outside its declared or requested feature set.");
}
