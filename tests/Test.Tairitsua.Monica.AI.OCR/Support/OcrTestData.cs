using Tairitsua.Monica.AI.OCR.Models;

namespace Test.Tairitsua.Monica.AI.OCR.Support;

internal static class OcrTestData
{
    internal static OcrDocument JpegDocument(string fileName = "sample.jpg") =>
        OcrDocument.Create([0xFF, 0xD8, 0xFF], fileName);

    internal static OcrPolygon Rectangle(
        double left = 10,
        double top = 10,
        double right = 90,
        double bottom = 30) =>
        new([
            new OcrPoint(left, top),
            new OcrPoint(right, top),
            new OcrPoint(right, bottom),
            new OcrPoint(left, bottom)
        ]);

    internal static OcrLanguageCapabilities AutomaticLanguages() =>
        new(
            supportedOutputLanguages: [new OcrLanguage("zh-Hans"), new OcrLanguage("en")],
            supportsAutomaticDetection: true);

    internal static OcrProcessorDescriptor RecognitionDescriptor(
        string id = "test.recognizer",
        bool returnsConfidence = true,
        bool returnsAlignedVisuals = false) =>
        new(
            id,
            "Test recognizer",
            new OcrProcessorCapabilities(
                new OcrExecutionCapabilities(
                    supportsCancellation: true,
                    OcrProgressAccuracy.Measured,
                    OcrProgressUnit.Pages,
                    supportsEstimatedRemainingTime: true),
                recognition: new OcrRecognitionCapabilities(
                    [OcrDocumentFormat.Jpeg, OcrDocumentFormat.Png],
                    AutomaticLanguages(),
                    OcrPreprocessingFeatures.DocumentOrientationClassification,
                    returnsConfidence,
                    returnsAlignedVisuals)));

    internal static OcrProcessorDescriptor ParsingDescriptor(
        string id = "test.parser",
        bool returnsConfidence = false,
        bool returnsAlignedVisuals = false) =>
        new(
            id,
            "Test parser",
            new OcrProcessorCapabilities(
                new OcrExecutionCapabilities(
                    supportsCancellation: true,
                    OcrProgressAccuracy.Measured,
                    OcrProgressUnit.Pages,
                    supportsEstimatedRemainingTime: true),
                documentParsing: new DocumentParsingCapabilities(
                    [OcrDocumentFormat.Jpeg, OcrDocumentFormat.Pdf],
                    AutomaticLanguages(),
                    DocumentParsingFeatures.All,
                    OcrPreprocessingFeatures.DocumentOrientationClassification |
                    OcrPreprocessingFeatures.DocumentUnwarping,
                    DocumentExportFormats.Markdown | DocumentExportFormats.Docx,
                    returnsConfidence,
                    returnsAlignedVisuals)));

    internal static OcrRecognitionResult RecognitionResult(OcrProcessorDescriptor descriptor) =>
        new(
            descriptor,
            [
                new OcrRecognitionPage(
                    1,
                    new OcrRasterSize(100, 100),
                    OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
                    [
                        new OcrTextRegion(
                            "text-1",
                            "Hello",
                            Rectangle(),
                            descriptor.Capabilities.Recognition!.ReturnsConfidence
                                ? OcrConfidence.FromRatio(0.9)
                                : null)
                    ])
            ],
            TimeSpan.FromMilliseconds(20));

    internal static DocumentParsingResult ParsingResult(OcrProcessorDescriptor descriptor) =>
        new(
            descriptor,
            [
                new DocumentParsingPage(
                    1,
                    new OcrRasterSize(100, 100),
                    OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
                    [new OcrTextBlock("block-1", "Hello", Rectangle())],
                    markdown: "Hello")
            ],
            TimeSpan.FromMilliseconds(30),
            markdown: "Hello");
}
