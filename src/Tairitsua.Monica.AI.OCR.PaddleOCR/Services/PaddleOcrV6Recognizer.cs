using Microsoft.Extensions.Options;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Models;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;

namespace Tairitsua.Monica.AI.OCR.PaddleOCR.Services;

/// <summary>Recognizes text through a progress-aware PP-OCRv6 Medium companion service.</summary>
public sealed class PaddleOcrV6Recognizer : IOcrRecognizer
{
    private readonly PaddleJobClient _client;

    /// <summary>Creates the PP-OCRv6 connector.</summary>
    public PaddleOcrV6Recognizer(
        IHttpClientFactory httpClientFactory,
        IOptions<ModulePaddleOcrV6Option> options)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(options);
        _client = new PaddleJobClient(httpClientFactory, options.Value, Descriptor.Id);
    }

    /// <inheritdoc />
    public OcrProcessorDescriptor Descriptor => PaddleProcessorDescriptors.OcrV6;

    /// <inheritdoc />
    public async Task<OcrRecognitionResult> RecognizeAsync(
        OcrRecognitionRequest request,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Descriptor.Capabilities.Recognition!.Supports(request))
        {
            throw new OcrException(
                Descriptor.Capabilities.Recognition.SupportedDocumentFormats.Contains(request.Document.Format)
                    ? OcrErrorCode.InvalidInput
                    : OcrErrorCode.UnsupportedFormat,
                "PP-OCRv6 does not support this recognition request.");
        }

        var features = request.Options.Preprocessing;
        var execution = await _client.ExecuteAsync(
            request.Document,
            new PaddleOcrV6JobOptions(
                features.HasFlag(OcrPreprocessingFeatures.DocumentOrientationClassification),
                features.HasFlag(OcrPreprocessingFeatures.DocumentUnwarping),
                features.HasFlag(OcrPreprocessingFeatures.TextLineOrientation),
                request.Options.MinimumConfidence?.Ratio ?? 0d),
            progress,
            cancellationToken).ConfigureAwait(false);
        return PaddleResultMapper.MapRecognition(
            Descriptor,
            execution,
            request.Options.MinimumConfidence);
    }

    /// <inheritdoc />
    public ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
        _client.CheckHealthAsync(Descriptor, cancellationToken);
}
