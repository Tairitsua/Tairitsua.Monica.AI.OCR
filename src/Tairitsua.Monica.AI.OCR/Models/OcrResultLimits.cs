using System.Globalization;
using System.Text;

namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>
/// Defines provider-neutral structural ceilings applied before untrusted processor output reaches a host or UI.
/// </summary>
public static class OcrResultLimits
{
    /// <summary>Maximum vertices accepted in one arbitrary polygon.</summary>
    public const int MaximumPolygonVertices = 256;

    /// <summary>Maximum pages accepted in one canonical result.</summary>
    public const int MaximumPages = 1000;

    /// <summary>Maximum recognized regions or parsed blocks accepted on one page.</summary>
    public const int MaximumElementsPerPage = 10_000;

    /// <summary>Maximum recognized regions or parsed blocks accepted in one result.</summary>
    public const int MaximumElementsPerResult = 50_000;

    /// <summary>Maximum UTF-16 characters accepted in one textual element.</summary>
    public const int MaximumElementTextLength = 1 * 1024 * 1024;

    /// <summary>Maximum aggregate UTF-16 element characters accepted on one page.</summary>
    public const int MaximumTextCharactersPerPage = 8 * 1024 * 1024;

    /// <summary>Maximum aggregate UTF-16 element characters accepted in one result.</summary>
    public const int MaximumTextCharactersPerResult = 32 * 1024 * 1024;

    /// <summary>Maximum UTF-16 characters accepted in page-level Markdown.</summary>
    public const int MaximumPageMarkdownLength = 8 * 1024 * 1024;

    /// <summary>Maximum UTF-16 characters accepted in document-level Markdown.</summary>
    public const int MaximumDocumentMarkdownLength = 32 * 1024 * 1024;

    /// <summary>Maximum key-value entries accepted in one typed block.</summary>
    public const int MaximumKeyValueEntriesPerBlock = 10_000;

    /// <summary>Maximum binary resources accepted in one result.</summary>
    public const int MaximumResourcesPerResult = 2048;

    /// <summary>Maximum bytes accepted in one binary resource.</summary>
    public const int MaximumResourceBytes = 32 * 1024 * 1024;

    /// <summary>Maximum aggregate binary resource bytes accepted in one result.</summary>
    public const int MaximumResourceBytesPerResult = 128 * 1024 * 1024;

    /// <summary>Maximum width or height accepted for one input or aligned raster.</summary>
    public const int MaximumRasterDimension = 16_384;

    /// <summary>Maximum decoded pixels accepted for one input or aligned raster.</summary>
    public const long MaximumRasterPixels = 50_000_000;
}

/// <summary>Provides one deterministic, cross-platform policy for export and resource leaf names.</summary>
public static class OcrPortableFileName
{
    /// <summary>Maximum UTF-16 length of a portable file name.</summary>
    public const int MaximumLength = 180;

    private static readonly HashSet<string> ReservedBaseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Returns whether a value is a normalized, portable, non-path leaf name.</summary>
    public static bool IsSafeLeafName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumLength ||
            !value.IsNormalized(NormalizationForm.FormC) ||
            value is "." or ".." || value[0] is '.' or ' ' || value[^1] is '.' or ' ' ||
            value.Any(static character => !IsAllowed(character)))
        {
            return false;
        }

        var separator = value.IndexOf('.');
        var baseName = separator < 0 ? value : value[..separator];
        return !ReservedBaseNames.Contains(baseName);
    }

    /// <summary>Converts arbitrary display text into one safe portable leaf name.</summary>
    public static string SanitizeLeafName(string? value, string fallback = "ocr-resource")
    {
        var source = string.IsNullOrWhiteSpace(value)
            ? fallback
            : value.Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(source.Length);
        foreach (var character in source)
        {
            builder.Append(IsAllowed(character) ? character : '_');
        }

        var candidate = builder.ToString().Trim(' ', '.');
        if (candidate.Length == 0)
        {
            candidate = "ocr-resource";
        }

        candidate = LimitPreservingExtension(candidate);
        var separator = candidate.IndexOf('.');
        var baseName = separator < 0 ? candidate : candidate[..separator];
        if (ReservedBaseNames.Contains(baseName))
        {
            candidate = LimitPreservingExtension($"_{candidate}");
        }

        return candidate;
    }

    private static string LimitPreservingExtension(string value)
    {
        if (value.Length <= MaximumLength)
        {
            return value;
        }

        var lastDot = value.LastIndexOf('.');
        if (lastDot > 0 && value.Length - lastDot <= 20)
        {
            var extension = value[lastDot..];
            return value[..(MaximumLength - extension.Length)].TrimEnd(' ', '.') + extension;
        }

        return value[..MaximumLength].TrimEnd(' ', '.');
    }

    private static bool IsAllowed(char character)
    {
        if (character is '.' or '-' or '_' or ' ' or '(' or ')' or '[' or ']')
        {
            return true;
        }

        if (char.IsLetterOrDigit(character))
        {
            return true;
        }

        var category = char.GetUnicodeCategory(character);
        return category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
    }
}
