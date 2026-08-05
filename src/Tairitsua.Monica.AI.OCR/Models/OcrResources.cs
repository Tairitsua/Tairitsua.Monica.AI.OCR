namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>Identifies a safe binary resource returned beside canonical OCR data.</summary>
public enum OcrResourceKind
{
    /// <summary>A page raster aligned with element geometry.</summary>
    PageVisual,

    /// <summary>An image extracted from document content.</summary>
    ExtractedImage,

    /// <summary>A rendered chart image.</summary>
    ChartImage,

    /// <summary>A rendered seal or stamp image.</summary>
    SealImage,

    /// <summary>A provider-generated DOCX document.</summary>
    Docx,

    /// <summary>Another safe opaque attachment.</summary>
    Attachment
}

/// <summary>
/// Represents an immutable binary resource whose bytes are deliberately excluded from canonical JSON.
/// </summary>
public sealed class OcrDocumentResource
{
    private readonly byte[] _content;

    /// <summary>Creates and copies a validated resource.</summary>
    public OcrDocumentResource(
        string id,
        string fileName,
        string mediaType,
        OcrResourceKind kind,
        ReadOnlyMemory<byte> content)
    {
        Id = OcrResultValidation.ValidateElementId(id, nameof(id));
        FileName = ValidateFileName(fileName);
        MediaType = ValidateMediaType(mediaType);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "The OCR resource kind is invalid.");
        }

        if (content.IsEmpty || content.Length > OcrResultLimits.MaximumResourceBytes)
        {
            throw new ArgumentException(
                $"OCR resources must contain 1-{OcrResultLimits.MaximumResourceBytes} bytes.",
                nameof(content));
        }

        Kind = kind;
        ValidateKindMediaType(kind, MediaType);
        _content = content.ToArray();
    }

    /// <summary>Gets the stable result-local resource identifier.</summary>
    public string Id { get; }

    /// <summary>
    /// Gets the result-unique safe leaf file name. Portable Markdown exports reference it below <c>assets/</c>.
    /// </summary>
    public string FileName { get; }

    /// <summary>Gets the resource media type.</summary>
    public string MediaType { get; }

    /// <summary>Gets the typed resource purpose.</summary>
    public OcrResourceKind Kind { get; }

    /// <summary>Gets the byte count without serializing the bytes.</summary>
    public int Length => _content.Length;

    /// <summary>Returns a copy of the resource bytes.</summary>
    public byte[] ToArray() => (byte[])_content.Clone();

    /// <summary>Opens a read-only stream over the resource without exposing its backing array.</summary>
    public Stream OpenRead() => new MemoryStream(_content, writable: false);

    private static string ValidateFileName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var trimmed = value.Trim();
        if (!OcrPortableFileName.IsSafeLeafName(trimmed))
        {
            throw new ArgumentException(
                $"OCR resource names must be portable leaf names of at most {OcrPortableFileName.MaximumLength} characters.",
                nameof(value));
        }

        return trimmed;
    }

    private static void ValidateKindMediaType(OcrResourceKind kind, string mediaType)
    {
        var imageKind = kind is OcrResourceKind.PageVisual or
            OcrResourceKind.ExtractedImage or
            OcrResourceKind.ChartImage or
            OcrResourceKind.SealImage;
        if (imageKind && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Image OCR resources must use an image media type.", nameof(mediaType));
        }

        if (kind == OcrResourceKind.Docx &&
            !string.Equals(
                mediaType,
                "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("DOCX OCR resources must use the Office Open XML media type.", nameof(mediaType));
        }
    }

    private static string ValidateMediaType(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var trimmed = value.Trim();
        if (!trimmed.Contains('/') || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("OCR resource media types must use a valid type/subtype form.", nameof(value));
        }

        return trimmed;
    }
}

/// <summary>References a page raster aligned exactly with its page coordinate space.</summary>
public sealed record OcrPageVisual
{
    /// <summary>Creates a validated page-visual reference.</summary>
    public OcrPageVisual(string resourceId, OcrRasterSize rasterSize)
    {
        ResourceId = OcrResultValidation.ValidateElementId(resourceId, nameof(resourceId));
        if (rasterSize.Width <= 0 || rasterSize.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rasterSize), "Page-visual dimensions must be positive.");
        }

        RasterSize = rasterSize;
    }

    /// <summary>Gets the result-local page-visual resource identifier.</summary>
    public string ResourceId { get; }

    /// <summary>Gets the visual's pixel dimensions.</summary>
    public OcrRasterSize RasterSize { get; }
}
