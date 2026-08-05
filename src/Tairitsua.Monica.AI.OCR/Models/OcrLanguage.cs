namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>Represents a recognition language using a canonical BCP 47 language tag.</summary>
public sealed record OcrLanguage
{
    /// <summary>Creates a validated recognition language.</summary>
    public OcrLanguage(string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);

        if (!TryCanonicalize(tag.Trim(), out var canonicalTag))
        {
            throw new ArgumentException(
                "OCR languages must use a well-formed BCP 47 language tag.",
                nameof(tag));
        }

        Tag = canonicalTag;
    }

    /// <summary>Gets the canonical BCP 47 language tag.</summary>
    public string Tag { get; }

    /// <inheritdoc />
    public override string ToString() => Tag;

    private static bool TryCanonicalize(string tag, out string canonicalTag)
    {
        canonicalTag = string.Empty;
        var subtags = tag.Split('-');
        if (subtags.Length == 0 || subtags.Any(static subtag => subtag.Length == 0))
        {
            return false;
        }

        if (subtags[0].Equals("x", StringComparison.OrdinalIgnoreCase))
        {
            if (subtags.Length == 1 || subtags.Skip(1).Any(static subtag => !IsAlphaNumeric(subtag, 1, 8)))
            {
                return false;
            }

            canonicalTag = string.Join('-', subtags.Select(static subtag => subtag.ToLowerInvariant()));
            return true;
        }

        if (!IsLetters(subtags[0], 2, 8))
        {
            return false;
        }

        var canonical = new List<string>(subtags.Length) { subtags[0].ToLowerInvariant() };
        var index = 1;
        if (subtags[0].Length <= 3)
        {
            for (var count = 0; count < 3 && index < subtags.Length && IsLetters(subtags[index], 3, 3); count++)
            {
                canonical.Add(subtags[index].ToLowerInvariant());
                index++;
            }
        }

        if (index < subtags.Length && IsLetters(subtags[index], 4, 4))
        {
            var script = subtags[index];
            canonical.Add(char.ToUpperInvariant(script[0]) + script[1..].ToLowerInvariant());
            index++;
        }

        if (index < subtags.Length &&
            (IsLetters(subtags[index], 2, 2) || IsDigits(subtags[index], 3, 3)))
        {
            canonical.Add(subtags[index].ToUpperInvariant());
            index++;
        }

        var variants = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (index < subtags.Length && IsVariant(subtags[index]))
        {
            if (!variants.Add(subtags[index]))
            {
                return false;
            }

            canonical.Add(subtags[index].ToLowerInvariant());
            index++;
        }

        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (index < subtags.Length && IsExtensionSingleton(subtags[index]))
        {
            if (!extensions.Add(subtags[index]))
            {
                return false;
            }

            canonical.Add(subtags[index].ToLowerInvariant());
            index++;
            var extensionStart = index;
            while (index < subtags.Length && IsAlphaNumeric(subtags[index], 2, 8))
            {
                canonical.Add(subtags[index].ToLowerInvariant());
                index++;
            }

            if (index == extensionStart)
            {
                return false;
            }
        }

        if (index < subtags.Length && subtags[index].Equals("x", StringComparison.OrdinalIgnoreCase))
        {
            canonical.Add("x");
            index++;
            var privateUseStart = index;
            while (index < subtags.Length && IsAlphaNumeric(subtags[index], 1, 8))
            {
                canonical.Add(subtags[index].ToLowerInvariant());
                index++;
            }

            if (index == privateUseStart)
            {
                return false;
            }
        }

        if (index != subtags.Length)
        {
            return false;
        }

        canonicalTag = string.Join('-', canonical);
        return true;
    }

    private static bool IsVariant(string subtag) =>
        IsAlphaNumeric(subtag, 5, 8) ||
        (subtag.Length == 4 && char.IsAsciiDigit(subtag[0]) && subtag.All(char.IsAsciiLetterOrDigit));

    private static bool IsExtensionSingleton(string subtag) =>
        subtag.Length == 1 &&
        char.IsAsciiLetterOrDigit(subtag[0]) &&
        !subtag.Equals("x", StringComparison.OrdinalIgnoreCase);

    private static bool IsLetters(string subtag, int minimumLength, int maximumLength) =>
        subtag.Length >= minimumLength &&
        subtag.Length <= maximumLength &&
        subtag.All(char.IsAsciiLetter);

    private static bool IsDigits(string subtag, int minimumLength, int maximumLength) =>
        subtag.Length >= minimumLength &&
        subtag.Length <= maximumLength &&
        subtag.All(char.IsAsciiDigit);

    private static bool IsAlphaNumeric(string subtag, int minimumLength, int maximumLength) =>
        subtag.Length >= minimumLength &&
        subtag.Length <= maximumLength &&
        subtag.All(char.IsAsciiLetterOrDigit);
}
