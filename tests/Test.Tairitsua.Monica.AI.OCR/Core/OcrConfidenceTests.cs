using AwesomeAssertions;
using Tairitsua.Monica.AI.OCR.Models;
using Test.Tairitsua.Monica.AI.OCR.Support;

namespace Test.Tairitsua.Monica.AI.OCR.Core;

public sealed class OcrConfidenceTests
{
    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void FromRatioRejectsInvalidValue(double ratio)
    {
        var act = () => OcrConfidence.FromRatio(ratio);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ResultAggregatesConfidenceAcrossPages()
    {
        var first = CreateRegion("first", 0.8);
        var second = CreateRegion("second", 0.6);

        var result = new OcrRecognitionResult(
            OcrTestData.RecognitionDescriptor(),
            [
                CreatePage(1, first),
                CreatePage(2, second)
            ],
            TimeSpan.FromMilliseconds(250));

        result.FullText.Should().Be("first\n\nsecond");
        result.Confidence.SampleCount.Should().Be(2);
        result.Confidence.Average!.Value.Ratio.Should().BeApproximately(0.7, 0.000001);
        result.Confidence.Minimum!.Value.Ratio.Should().Be(0.6);
        result.Confidence.Maximum!.Value.Ratio.Should().Be(0.8);
        result.RecognitionDuration.Should().Be(TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public void ResultRejectsNegativeRecognitionDuration()
    {
        var processor = OcrTestData.RecognitionDescriptor();

        var act = () => new OcrRecognitionResult(
            processor,
            [CreatePage(1, CreateRegion("text", 0.8))],
            TimeSpan.FromTicks(-1));

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    private static OcrTextRegion CreateRegion(string text, double confidence) => new(
        $"id-{text}",
        text,
        OcrTestData.Rectangle(),
        OcrConfidence.FromRatio(confidence));

    private static OcrRecognitionPage CreatePage(int pageNumber, OcrTextRegion region)
    {
        var inputSize = new OcrRasterSize(100, 100);
        return new OcrRecognitionPage(
            pageNumber,
            inputSize,
            OcrCoordinateSpace.InputRaster(inputSize),
            [region]);
    }
}
