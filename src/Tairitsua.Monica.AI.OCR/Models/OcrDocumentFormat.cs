namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>
/// Identifies an input format supported by the OCR contract.
/// </summary>
public enum OcrDocumentFormat
{
    /// <summary>Portable Network Graphics.</summary>
    Png,

    /// <summary>JPEG image.</summary>
    Jpeg,

    /// <summary>WebP image.</summary>
    WebP,

    /// <summary>Bitmap image.</summary>
    Bmp,

    /// <summary>Tagged Image File Format, including multipage TIFF.</summary>
    Tiff,

    /// <summary>Portable Document Format.</summary>
    Pdf
}
