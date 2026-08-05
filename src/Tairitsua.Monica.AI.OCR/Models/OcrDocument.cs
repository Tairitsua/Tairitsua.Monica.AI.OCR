namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>
/// Immutable, trusted OCR input held entirely in memory.
/// </summary>
public sealed class OcrDocument
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> JpegSignature => [0xFF, 0xD8, 0xFF];
    private static ReadOnlySpan<byte> LittleEndianTiffSignature => [0x49, 0x49, 0x2A, 0x00];
    private static ReadOnlySpan<byte> BigEndianTiffSignature => [0x4D, 0x4D, 0x00, 0x2A];
    private readonly byte[] _content;

    private OcrDocument(byte[] content, string fileName, OcrDocumentFormat format)
    {
        _content = content;
        FileName = fileName;
        Format = format;
    }

    /// <summary>Gets the caller-supplied display file name.</summary>
    public string FileName { get; }

    /// <summary>Gets the detected document format.</summary>
    public OcrDocumentFormat Format { get; }

    /// <summary>Gets the standard media type for <see cref="Format"/>.</summary>
    public string MediaType => Format switch
    {
        OcrDocumentFormat.Png => "image/png",
        OcrDocumentFormat.Jpeg => "image/jpeg",
        OcrDocumentFormat.WebP => "image/webp",
        OcrDocumentFormat.Bmp => "image/bmp",
        OcrDocumentFormat.Tiff => "image/tiff",
        OcrDocumentFormat.Pdf => "application/pdf",
        _ => throw new InvalidOperationException($"Unsupported OCR document format '{Format}'.")
    };

    /// <summary>Gets the input size in bytes.</summary>
    public int Length => _content.Length;

    /// <summary>Returns a copy of the trusted input bytes.</summary>
    public byte[] ToArray() => (byte[])_content.Clone();

    /// <summary>Opens a read-only stream over the trusted input without exposing its backing array.</summary>
    public Stream OpenRead() => new MemoryStream(_content, writable: false);

    /// <summary>
    /// Creates an OCR document and detects its format from the byte signature.
    /// </summary>
    /// <param name="content">Trusted file bytes. They are copied before this method returns.</param>
    /// <param name="fileName">Display file name used for diagnostics and UI.</param>
    /// <returns>An immutable OCR input.</returns>
    /// <exception cref="ArgumentException">The content is empty, the file name is blank, or the signature is unsupported.</exception>
    public static OcrDocument Create(ReadOnlySpan<byte> content, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (content.IsEmpty)
        {
            throw new ArgumentException("OCR input cannot be empty.", nameof(content));
        }

        return new OcrDocument(content.ToArray(), fileName.Trim(), DetectFormat(content));
    }

    private static OcrDocumentFormat DetectFormat(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith(PngSignature))
        {
            return OcrDocumentFormat.Png;
        }

        if (content.StartsWith(JpegSignature))
        {
            return OcrDocumentFormat.Jpeg;
        }

        if (content.Length >= 12 &&
            content[..4].SequenceEqual("RIFF"u8) &&
            content.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return OcrDocumentFormat.WebP;
        }

        if (content.StartsWith("BM"u8))
        {
            return OcrDocumentFormat.Bmp;
        }

        if (content.StartsWith(LittleEndianTiffSignature) ||
            content.StartsWith(BigEndianTiffSignature))
        {
            return OcrDocumentFormat.Tiff;
        }

        if (content.StartsWith("%PDF-"u8))
        {
            return OcrDocumentFormat.Pdf;
        }

        throw new ArgumentException(
            "Unsupported OCR input. Supported formats are PNG, JPEG, WebP, BMP, TIFF, and PDF.",
            nameof(content));
    }
}
