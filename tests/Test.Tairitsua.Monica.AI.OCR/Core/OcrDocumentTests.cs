using AwesomeAssertions;
using Tairitsua.Monica.AI.OCR.Models;

namespace Test.Tairitsua.Monica.AI.OCR.Core;

public sealed class OcrDocumentTests
{
    public static TheoryData<byte[], OcrDocumentFormat, string> SupportedSignatures => new()
    {
        { [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], OcrDocumentFormat.Png, "image/png" },
        { [0xFF, 0xD8, 0xFF, 0xE0], OcrDocumentFormat.Jpeg, "image/jpeg" },
        { "RIFF0000WEBP"u8.ToArray(), OcrDocumentFormat.WebP, "image/webp" },
        { "BMexample"u8.ToArray(), OcrDocumentFormat.Bmp, "image/bmp" },
        { [0x49, 0x49, 0x2A, 0x00], OcrDocumentFormat.Tiff, "image/tiff" },
        { "%PDF-1.7"u8.ToArray(), OcrDocumentFormat.Pdf, "application/pdf" }
    };

    [Theory]
    [MemberData(nameof(SupportedSignatures))]
    public void CreateDetectsSupportedFormats(
        byte[] content,
        OcrDocumentFormat expectedFormat,
        string expectedMediaType)
    {
        var document = OcrDocument.Create(content, "sample.bin");

        document.Format.Should().Be(expectedFormat);
        document.MediaType.Should().Be(expectedMediaType);
        document.ToArray().Should().Equal(content);
    }

    [Fact]
    public void CreateDefensivelyCopiesInput()
    {
        byte[] bytes = [0xFF, 0xD8, 0xFF, 0xE0];
        var document = OcrDocument.Create(bytes, "sample.jpg");

        bytes[0] = 0;

        document.ToArray()[0].Should().Be(0xFF);
    }

    [Fact]
    public void ToArrayDoesNotExposeStoredContent()
    {
        var document = OcrDocument.Create([0xFF, 0xD8, 0xFF, 0xE0], "sample.jpg");
        var copy = document.ToArray();

        copy[0] = 0;

        document.ToArray()[0].Should().Be(0xFF);
    }

    [Fact]
    public void CreateRejectsUnknownSignature()
    {
        var act = () => OcrDocument.Create("not-an-image"u8, "sample.txt");

        act.Should().Throw<ArgumentException>()
            .WithMessage("Unsupported OCR input*");
    }
}
