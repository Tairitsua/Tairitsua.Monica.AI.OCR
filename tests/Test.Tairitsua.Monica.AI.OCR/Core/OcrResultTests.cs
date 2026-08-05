using System.Text.Json;
using AwesomeAssertions;
using Tairitsua.Monica.AI.OCR.Models;
using Test.Tairitsua.Monica.AI.OCR.Support;

namespace Test.Tairitsua.Monica.AI.OCR.Core;

public sealed class OcrResultTests
{
    [Theory]
    [InlineData("result.json", true)]
    [InlineData("中文 结果 (1).json", true)]
    [InlineData("CON.txt", false)]
    [InlineData("report?.json", false)]
    [InlineData("trailing. ", false)]
    [InlineData("../result.json", false)]
    public void PortableFileNamePolicyIsPlatformIndependent(string value, bool expected)
    {
        OcrPortableFileName.IsSafeLeafName(value).Should().Be(expected);
    }

    [Theory]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("../report?.json", "_report_.json")]
    [InlineData(" 结果：一.json ", "结果_一.json")]
    public void PortableFileNameSanitizerProducesSafeNames(string value, string expected)
    {
        var result = OcrPortableFileName.SanitizeLeafName(value);

        result.Should().Be(expected);
        OcrPortableFileName.IsSafeLeafName(result).Should().BeTrue();
    }

    [Fact]
    public void CanonicalModelsRejectOversizedTextAndBinaryResources()
    {
        var oversizedText = new string('x', OcrResultLimits.MaximumElementTextLength + 1);
        var textAct = () => new OcrTextRegion("region", oversizedText, OcrTestData.Rectangle());
        var resourceAct = () => new OcrDocumentResource(
            "resource",
            "resource.bin",
            "application/octet-stream",
            OcrResourceKind.Attachment,
            new byte[OcrResultLimits.MaximumResourceBytes + 1]);

        textAct.Should().Throw<ArgumentException>().WithMessage("*characters*");
        resourceAct.Should().Throw<ArgumentException>().WithMessage("*bytes*");
    }

    [Fact]
    public void PageRejectsExcessiveElementCountsBeforeFurtherValidation()
    {
        var regions = Enumerable.Range(0, OcrResultLimits.MaximumElementsPerPage + 1)
            .Select(index => new OcrTextRegion($"region-{index}", "text", OcrTestData.Rectangle()));
        var act = () => new OcrRecognitionPage(
            1,
            new OcrRasterSize(100, 100),
            OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
            regions);

        act.Should().Throw<ArgumentException>().WithMessage("*recognized regions*");
    }

    [Fact]
    public void TableRejectsDimensionsAndSpansThatExceedSafeLimits()
    {
        var oversizedRows = () => new OcrTable(
            OcrTable.MaximumRowCount + 1,
            1,
            [new OcrTableCell(0, 0, "value")]);
        var overflowingSpan = () => new OcrTable(
            1,
            1,
            [new OcrTableCell(0, 0, "value", int.MaxValue, int.MaxValue)]);

        oversizedRows.Should().Throw<ArgumentOutOfRangeException>();
        overflowingSpan.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TableMarkdownParticipatesInElementAndPageTextLimits()
    {
        var table = new OcrTable(1, 1, [new OcrTableCell(0, 0, "value")]);
        var oversizedMarkdown = new string('x', OcrResultLimits.MaximumElementTextLength + 1);
        var oversizedElementAct = () => new OcrTableBlock(
            "table",
            table,
            OcrTestData.Rectangle(),
            oversizedMarkdown);

        oversizedElementAct.Should().Throw<ArgumentException>().WithMessage("*characters*");

        var maximumElementMarkdown = new string('x', OcrResultLimits.MaximumElementTextLength);
        var blocks = Enumerable.Range(0, 9)
            .Select(index => new OcrTableBlock(
                $"table-{index}",
                table,
                OcrTestData.Rectangle(),
                maximumElementMarkdown));
        var oversizedPageAct = () => new DocumentParsingPage(
            1,
            new OcrRasterSize(100, 100),
            OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
            blocks);

        oversizedPageAct.Should().Throw<ArgumentException>().WithMessage("*aggregate characters*");
    }

    [Fact]
    public void ResultRejectsDuplicateResourceFileNamesCaseInsensitively()
    {
        var descriptor = OcrTestData.RecognitionDescriptor(returnsAlignedVisuals: true);
        var resources = new[]
        {
            new OcrDocumentResource(
                "image-1",
                "page.png",
                "image/png",
                OcrResourceKind.PageVisual,
                new byte[] { 1 }),
            new OcrDocumentResource(
                "image-2",
                "PAGE.PNG",
                "image/png",
                OcrResourceKind.PageVisual,
                new byte[] { 2 })
        };
        var act = () => new OcrRecognitionResult(
            descriptor,
            [
                new OcrRecognitionPage(
                    1,
                    new OcrRasterSize(100, 100),
                    OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
                    [])
            ],
            TimeSpan.Zero,
            resources);

        act.Should().Throw<ArgumentException>()
            .WithMessage("*file names must be unique*");
    }

    [Fact]
    public void RecognitionStatisticsIgnoreMissingConfidence()
    {
        var descriptor = OcrTestData.RecognitionDescriptor(returnsConfidence: true);
        var page = new OcrRecognitionPage(
            1,
            new OcrRasterSize(100, 100),
            OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
            [
                new OcrTextRegion("one", "One", OcrTestData.Rectangle(), OcrConfidence.FromRatio(0.8)),
                new OcrTextRegion("two", "Two", OcrTestData.Rectangle(10, 40, 90, 60))
            ]);
        var result = new OcrRecognitionResult(descriptor, [page], TimeSpan.Zero);

        result.Confidence.SampleCount.Should().Be(1);
        result.Confidence.Average.Should().Be(OcrConfidence.FromRatio(0.8));
    }

    [Fact]
    public void RecognitionResultRejectsDuplicateStableElementIds()
    {
        var act = () => new OcrRecognitionPage(
            1,
            new OcrRasterSize(100, 100),
            OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
            [
                new OcrTextRegion("same", "One", OcrTestData.Rectangle()),
                new OcrTextRegion("same", "Two", OcrTestData.Rectangle(10, 40, 90, 60))
            ]);

        act.Should().Throw<ArgumentException>().WithMessage("*unique*");
    }

    [Fact]
    public void AlignedVisualMustReferenceAnImagePageResource()
    {
        var descriptor = OcrTestData.RecognitionDescriptor(returnsAlignedVisuals: true);
        var page = new OcrRecognitionPage(
            1,
            new OcrRasterSize(100, 100),
            OcrCoordinateSpace.ProcessorAligned(new OcrRasterSize(80, 90)),
            [new OcrTextRegion("one", "One", OcrTestData.Rectangle(1, 1, 70, 20))],
            new OcrPageVisual("visual-1", new OcrRasterSize(80, 90)));
        var wrongResource = new OcrDocumentResource(
            "visual-1",
            "page.docx",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            OcrResourceKind.Docx,
            "bytes"u8.ToArray());

        var act = () => new OcrRecognitionResult(
            descriptor,
            [page],
            TimeSpan.Zero,
            [wrongResource]);

        act.Should().Throw<ArgumentException>().WithMessage("*PageVisual*");
    }

    [Fact]
    public void ParsingResultPreservesTypedBlocksAndValidatesResources()
    {
        var descriptor = OcrTestData.ParsingDescriptor();
        var image = new OcrDocumentResource(
            "image-1",
            "figure.png",
            "image/png",
            OcrResourceKind.ExtractedImage,
            new byte[] { 1, 2, 3 });
        var table = new OcrTable(
            2,
            2,
            [
                new OcrTableCell(0, 0, "A"),
                new OcrTableCell(0, 1, "B"),
                new OcrTableCell(1, 0, "1"),
                new OcrTableCell(1, 1, "2")
            ]);
        var page = new DocumentParsingPage(
            1,
            new OcrRasterSize(100, 100),
            OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
            [
                new OcrTableBlock("table-1", table, OcrTestData.Rectangle()),
                new OcrFormulaBlock("formula-1", "x^2", OcrTestData.Rectangle(10, 40, 90, 60)),
                new OcrImageBlock("image-block", "image-1", OcrTestData.Rectangle(10, 65, 90, 90))
            ]);

        var result = new DocumentParsingResult(descriptor, [page], TimeSpan.Zero, [image]);

        result.Pages[0].Blocks.OfType<OcrTableBlock>().Should().ContainSingle();
        result.Pages[0].Blocks.OfType<OcrFormulaBlock>().Should().ContainSingle();
        result.Resources.Should().ContainSingle(resource => resource.Id == "image-1");
    }

    [Fact]
    public void CanonicalJsonExcludesDocumentAndResourceBytes()
    {
        var secret = "secret-binary-payload"u8.ToArray();
        var document = OcrDocument.Create([0xFF, 0xD8, 0xFF, .. secret], "sample.jpg");
        var resource = new OcrDocumentResource(
            "resource-1",
            "resource.bin",
            "application/octet-stream",
            OcrResourceKind.Attachment,
            secret);

        var documentJson = JsonSerializer.Serialize(document);
        var resourceJson = JsonSerializer.Serialize(resource);
        var encodedSecret = Convert.ToBase64String(secret);

        documentJson.Should().NotContain(encodedSecret);
        resourceJson.Should().NotContain(encodedSecret);
        resourceJson.Should().Contain("\"Length\":");
    }

    [Fact]
    public void PolymorphicParsingJsonUsesSafeTypedDiscriminators()
    {
        var result = OcrTestData.ParsingResult(OcrTestData.ParsingDescriptor());

        var json = JsonSerializer.Serialize(result);

        json.Should().Contain("\"kind\":\"text\"");
        json.Contains("rawProvider", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
    }
}
