using AwesomeAssertions;
using Tairitsua.Monica.AI.OCR.Models;
using Test.Tairitsua.Monica.AI.OCR.Support;

namespace Test.Tairitsua.Monica.AI.OCR.Core;

public sealed class OcrCapabilitiesTests
{
    [Fact]
    public void RecognitionCapabilitiesValidateTypedRequestControls()
    {
        var capabilities = OcrTestData.RecognitionDescriptor().Capabilities.Recognition!;
        var supported = new OcrRecognitionRequest(
            OcrTestData.JpegDocument(),
            new OcrRecognitionOptions(
                preprocessing: OcrPreprocessingFeatures.DocumentOrientationClassification));
        var unsupported = new OcrRecognitionRequest(
            OcrTestData.JpegDocument(),
            new OcrRecognitionOptions(preprocessing: OcrPreprocessingFeatures.DocumentUnwarping));

        capabilities.Supports(supported).Should().BeTrue();
        capabilities.Supports(unsupported).Should().BeFalse();
    }

    [Fact]
    public void ParsingCapabilitiesValidateFeaturesExportsAndConfidence()
    {
        var capabilities = OcrTestData.ParsingDescriptor().Capabilities.DocumentParsing!;
        var supported = new DocumentParsingRequest(
            OcrTestData.JpegDocument(),
            new DocumentParsingOptions(
                requestedFeatures: DocumentParsingFeatures.Tables | DocumentParsingFeatures.Formulas,
                requestedExports: DocumentExportFormats.Docx));
        var unsupportedConfidence = new DocumentParsingRequest(
            OcrTestData.JpegDocument(),
            new DocumentParsingOptions(minimumConfidence: OcrConfidence.FromRatio(0.5)));

        capabilities.Supports(supported).Should().BeTrue();
        capabilities.Supports(unsupportedConfidence).Should().BeFalse();
    }

    [Fact]
    public void ReturningConfidenceDoesNotImplicitlyPromiseRequestFiltering()
    {
        var withoutFilter = new OcrRecognitionCapabilities(
            [OcrDocumentFormat.Jpeg],
            OcrTestData.AutomaticLanguages(),
            returnsConfidence: true);
        var withFilter = new OcrRecognitionCapabilities(
            [OcrDocumentFormat.Jpeg],
            OcrTestData.AutomaticLanguages(),
            returnsConfidence: true,
            supportsMinimumConfidenceFilter: true);
        var request = new OcrRecognitionRequest(
            OcrTestData.JpegDocument(),
            new OcrRecognitionOptions(minimumConfidence: OcrConfidence.FromRatio(0.5)));

        withoutFilter.Supports(request).Should().BeFalse();
        withFilter.Supports(request).Should().BeTrue();
    }

    [Fact]
    public void ExecutionCapabilitiesRequireUnitsForDeterminateProgress()
    {
        var act = () => new OcrExecutionCapabilities(
            supportsCancellation: true,
            OcrProgressAccuracy.Measured);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ProcessorCapabilitiesRequireAtLeastOneOperation()
    {
        var act = () => new OcrProcessorCapabilities(
            new OcrExecutionCapabilities(supportsCancellation: false));

        act.Should().Throw<ArgumentException>();
    }
}
