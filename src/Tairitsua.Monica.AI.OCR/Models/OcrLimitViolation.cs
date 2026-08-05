namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>Identifies a provider-neutral OCR resource limit.</summary>
public enum OcrLimitKind
{
    /// <summary>The encoded document contains more bytes than accepted.</summary>
    InputBytes,

    /// <summary>The document or result contains more pages than accepted.</summary>
    PageCount,

    /// <summary>A decoded page is wider or taller than accepted.</summary>
    PageDimension,

    /// <summary>A decoded page contains more pixels than accepted.</summary>
    PagePixels,

    /// <summary>All decoded pages together contain more pixels than accepted.</summary>
    DocumentPixels
}

/// <summary>Describes which OCR resource limit was exceeded without depending on a processor.</summary>
public sealed record OcrLimitViolation
{
    /// <summary>Creates a limit violation.</summary>
    /// <param name="kind">The resource that exceeded its limit.</param>
    /// <param name="limit">The configured inclusive maximum.</param>
    /// <param name="actual">The observed value, when the complete value is known.</param>
    public OcrLimitViolation(OcrLimitKind kind, long limit, long? actual = null)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (actual is { } value && value <= limit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(actual),
                actual,
                "The observed value must exceed the configured limit.");
        }

        Kind = kind;
        Limit = limit;
        Actual = actual;
    }

    /// <summary>Gets the resource that exceeded its limit.</summary>
    public OcrLimitKind Kind { get; }

    /// <summary>Gets the configured inclusive maximum.</summary>
    public long Limit { get; }

    /// <summary>Gets the observed value, or <see langword="null"/> when it was not fully measured.</summary>
    public long? Actual { get; }
}
