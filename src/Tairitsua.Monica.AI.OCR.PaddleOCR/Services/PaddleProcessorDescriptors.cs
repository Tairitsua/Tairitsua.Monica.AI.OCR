using Tairitsua.Monica.AI.OCR.Models;

namespace Tairitsua.Monica.AI.OCR.PaddleOCR.Services;

internal static class PaddleProcessorDescriptors
{
    internal const string OcrV6Id = "paddle.pp-ocrv6";
    internal const string StructureV3Id = "paddle.pp-structure-v3";
    internal const string OcrVl16Id = "paddle.paddleocr-vl-1.6";
    private const string Version = "3.7.0";
    private static readonly OcrDocumentFormat[] Formats =
    [
        OcrDocumentFormat.Png,
        OcrDocumentFormat.Jpeg,
        OcrDocumentFormat.WebP,
        OcrDocumentFormat.Bmp,
        OcrDocumentFormat.Tiff,
        OcrDocumentFormat.Pdf
    ];
    private static readonly OcrPreprocessingFeatures OcrAndStructurePreprocessing =
        OcrPreprocessingFeatures.DocumentOrientationClassification |
        OcrPreprocessingFeatures.DocumentUnwarping |
        OcrPreprocessingFeatures.TextLineOrientation;
    private static readonly OcrPreprocessingFeatures VisionLanguagePreprocessing =
        OcrPreprocessingFeatures.DocumentOrientationClassification |
        OcrPreprocessingFeatures.DocumentUnwarping;
    private static readonly OcrLanguage[] OcrV6Languages =
    [
        new("zh-Hans"), new("zh-Hant"), new("en"), new("ja"), new("af"),
        new("az"), new("bs"), new("ca"), new("cs"), new("cy"),
        new("da"), new("de"), new("es"), new("et"), new("eu"),
        new("fi"), new("fr"), new("ga"), new("gl"), new("hr"),
        new("hu"), new("id"), new("is"), new("it"), new("ku"),
        new("la"), new("lb"), new("lt"), new("lv"), new("mi"),
        new("ms"), new("mt"), new("nl"), new("no"), new("oc"),
        new("pl"), new("pt"), new("qu"), new("rm"), new("ro"),
        new("sr-Latn"), new("sk"), new("sl"), new("sq"), new("sv"),
        new("sw"), new("tl"), new("tr"), new("uz"), new("vi")
    ];
    private static readonly OcrExecutionCapabilities Execution = new(
        supportsCancellation: true,
        analysisProgressAccuracy: OcrProgressAccuracy.Measured,
        analysisProgressUnit: OcrProgressUnit.Pages,
        supportsEstimatedRemainingTime: true);

    internal static OcrProcessorDescriptor OcrV6 { get; } = new(
        OcrV6Id,
        "PP-OCRv6 Medium",
        new OcrProcessorCapabilities(
            Execution,
            recognition: new OcrRecognitionCapabilities(
                Formats,
                new OcrLanguageCapabilities(OcrV6Languages),
                OcrAndStructurePreprocessing,
                returnsConfidence: true,
                returnsAlignedPageVisuals: true,
                supportsMinimumConfidenceFilter: true)),
        Version);

    internal static OcrProcessorDescriptor StructureV3 { get; } = new(
        StructureV3Id,
        "PP-StructureV3",
        new OcrProcessorCapabilities(
            Execution,
            documentParsing: CreateParsingCapabilities(
                returnsConfidence: true,
                preprocessing: OcrAndStructurePreprocessing)),
        Version);

    internal static OcrProcessorDescriptor OcrVl16 { get; } = new(
        OcrVl16Id,
        "PaddleOCR-VL-1.6",
        new OcrProcessorCapabilities(
            Execution,
            documentParsing: CreateParsingCapabilities(
                returnsConfidence: false,
                preprocessing: VisionLanguagePreprocessing)),
        Version);

    private static DocumentParsingCapabilities CreateParsingCapabilities(
        bool returnsConfidence,
        OcrPreprocessingFeatures preprocessing) => new(
        Formats,
        new OcrLanguageCapabilities(),
        DocumentParsingFeatures.Text |
        DocumentParsingFeatures.Tables |
        DocumentParsingFeatures.Formulas |
        DocumentParsingFeatures.Charts |
        DocumentParsingFeatures.Seals |
        DocumentParsingFeatures.Images,
        preprocessing,
        DocumentExportFormats.Markdown | DocumentExportFormats.Docx,
        returnsConfidence,
        returnsAlignedPageVisuals: true,
        supportsMinimumConfidenceFilter: returnsConfidence);
}
