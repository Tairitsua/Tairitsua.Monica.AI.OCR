using Microsoft.Extensions.Options;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Models;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;

namespace Tairitsua.Monica.AI.OCR.PaddleOCR.Services;

/// <summary>Parses structured documents through a progress-aware PP-StructureV3 companion service.</summary>
public sealed class PaddleStructureV3Parser : IDocumentParser
{
    private readonly PaddleJobClient _client;

    /// <summary>Creates the PP-StructureV3 connector.</summary>
    public PaddleStructureV3Parser(
        IHttpClientFactory httpClientFactory,
        IOptions<ModulePaddleStructureV3Option> options)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(options);
        _client = new PaddleJobClient(httpClientFactory, options.Value, Descriptor.Id);
    }

    /// <inheritdoc />
    public OcrProcessorDescriptor Descriptor => PaddleProcessorDescriptors.StructureV3;

    /// <inheritdoc />
    public async Task<DocumentParsingResult> ParseAsync(
        DocumentParsingRequest request,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        PaddleParserValidation.Validate(Descriptor, request);
        var options = request.Options;
        var features = PaddleParserValidation.ResolveFeatures(options, Descriptor);
        var preprocessing = options.Preprocessing;
        var execution = await _client.ExecuteAsync(
            request.Document,
            new PaddleStructureV3JobOptions(
                preprocessing.HasFlag(OcrPreprocessingFeatures.DocumentOrientationClassification),
                preprocessing.HasFlag(OcrPreprocessingFeatures.DocumentUnwarping),
                preprocessing.HasFlag(OcrPreprocessingFeatures.TextLineOrientation),
                features.HasFlag(DocumentParsingFeatures.Seals),
                features.HasFlag(DocumentParsingFeatures.Tables),
                features.HasFlag(DocumentParsingFeatures.Formulas),
                features.HasFlag(DocumentParsingFeatures.Charts),
                // Paddle's region detector is a required internal dependency
                // for ordered parsing, even when Layout is not requested as
                // an exposed canonical output feature.
                UseRegionDetection: true,
                FormatBlockContent: true,
                ReturnMarkdown: options.RequestedExports.HasFlag(DocumentExportFormats.Markdown),
                PrettifyMarkdown: true,
                ShowFormulaNumber: false,
                ReturnDocx: options.RequestedExports.HasFlag(DocumentExportFormats.Docx),
                MinimumConfidence: options.MinimumConfidence?.Ratio ?? 0d),
            progress,
            cancellationToken).ConfigureAwait(false);
        return PaddleResultMapper.MapDocumentParsing(
            Descriptor,
            execution,
            includeConfidence: true,
            includeMarkdown: options.RequestedExports.HasFlag(DocumentExportFormats.Markdown),
            includeDocx: options.RequestedExports.HasFlag(DocumentExportFormats.Docx),
            minimumConfidence: options.MinimumConfidence,
            requestedFeatures: features);
    }

    /// <inheritdoc />
    public ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
        _client.CheckHealthAsync(Descriptor, cancellationToken);
}

/// <summary>Parses semantic documents through a GPU-only PaddleOCR-VL-1.6 companion service.</summary>
public sealed class PaddleOcrVl16Parser : IDocumentParser
{
    private readonly PaddleJobClient _client;
    private readonly ModulePaddleOcrVl16Option _options;

    /// <summary>Creates the PaddleOCR-VL-1.6 connector.</summary>
    public PaddleOcrVl16Parser(
        IHttpClientFactory httpClientFactory,
        IOptions<ModulePaddleOcrVl16Option> options)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _client = new PaddleJobClient(httpClientFactory, _options, Descriptor.Id);
    }

    /// <inheritdoc />
    public OcrProcessorDescriptor Descriptor => PaddleProcessorDescriptors.OcrVl16;

    /// <inheritdoc />
    public async Task<DocumentParsingResult> ParseAsync(
        DocumentParsingRequest request,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        PaddleParserValidation.Validate(Descriptor, request);
        var options = request.Options;
        var features = PaddleParserValidation.ResolveFeatures(options, Descriptor);
        var preprocessing = options.Preprocessing;
        var execution = await _client.ExecuteAsync(
            request.Document,
            new PaddleOcrVl16JobOptions(
                preprocessing.HasFlag(OcrPreprocessingFeatures.DocumentOrientationClassification),
                preprocessing.HasFlag(OcrPreprocessingFeatures.DocumentUnwarping),
                // VL layout detection feeds all semantic blocks. RequestedFeatures
                // controls canonical output, not this required provider internal.
                UseLayoutDetection: true,
                UseChartRecognition: features.HasFlag(DocumentParsingFeatures.Charts),
                UseSealRecognition: features.HasFlag(DocumentParsingFeatures.Seals),
                UseOcrForImageBlock: features.HasFlag(DocumentParsingFeatures.Images),
                FormatBlockContent: true,
                MergeLayoutBlocks: true,
                ReturnMarkdown: options.RequestedExports.HasFlag(DocumentExportFormats.Markdown),
                PrettifyMarkdown: true,
                ShowFormulaNumber: false,
                ReturnDocx: options.RequestedExports.HasFlag(DocumentExportFormats.Docx),
                Temperature: _options.Temperature,
                TopP: _options.TopP,
                RepetitionPenalty: _options.RepetitionPenalty,
                MaxNewTokens: _options.MaximumNewTokens),
            progress,
            cancellationToken).ConfigureAwait(false);
        return PaddleResultMapper.MapDocumentParsing(
            Descriptor,
            execution,
            includeConfidence: false,
            includeMarkdown: options.RequestedExports.HasFlag(DocumentExportFormats.Markdown),
            includeDocx: options.RequestedExports.HasFlag(DocumentExportFormats.Docx),
            minimumConfidence: null,
            requestedFeatures: features);
    }

    /// <inheritdoc />
    public ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
        _client.CheckHealthAsync(Descriptor, cancellationToken);
}

internal static class PaddleParserValidation
{
    internal static void Validate(OcrProcessorDescriptor descriptor, DocumentParsingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var capabilities = descriptor.Capabilities.DocumentParsing!;
        if (!capabilities.Supports(request))
        {
            throw new OcrException(
                capabilities.SupportedDocumentFormats.Contains(request.Document.Format)
                    ? OcrErrorCode.InvalidInput
                    : OcrErrorCode.UnsupportedFormat,
                $"{descriptor.DisplayName} does not support this document-parsing request.");
        }
    }

    internal static DocumentParsingFeatures ResolveFeatures(
        DocumentParsingOptions options,
        OcrProcessorDescriptor descriptor) =>
        // Paddle pipelines do not expose a safe one-to-one switch for every
        // provider-neutral feature. This value is therefore the requested
        // canonical output set; exact optional upstream switches are applied
        // where available and the mapper filters the final typed blocks.
        options.RequestedFeatures == DocumentParsingFeatures.None
            ? descriptor.Capabilities.DocumentParsing!.SupportedFeatures
            : options.RequestedFeatures;
}
