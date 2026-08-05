namespace Tairitsua.Monica.AI.OCR.PaddleOCR.Models;

internal sealed record PaddleOcrV6JobOptions(
    bool UseDocumentOrientationClassification,
    bool UseDocumentUnwarping,
    bool UseTextLineOrientation,
    double MinimumConfidence);

internal sealed record PaddleStructureV3JobOptions(
    bool UseDocumentOrientationClassification,
    bool UseDocumentUnwarping,
    bool UseTextLineOrientation,
    bool UseSealRecognition,
    bool UseTableRecognition,
    bool UseFormulaRecognition,
    bool UseChartRecognition,
    bool UseRegionDetection,
    bool FormatBlockContent,
    bool ReturnMarkdown,
    bool PrettifyMarkdown,
    bool ShowFormulaNumber,
    bool ReturnDocx,
    double MinimumConfidence);

internal sealed record PaddleOcrVl16JobOptions(
    bool UseDocumentOrientationClassification,
    bool UseDocumentUnwarping,
    bool UseLayoutDetection,
    bool UseChartRecognition,
    bool UseSealRecognition,
    bool UseOcrForImageBlock,
    bool FormatBlockContent,
    bool MergeLayoutBlocks,
    bool ReturnMarkdown,
    bool PrettifyMarkdown,
    bool ShowFormulaNumber,
    bool ReturnDocx,
    double? Temperature,
    double? TopP,
    double? RepetitionPenalty,
    int? MaxNewTokens);
