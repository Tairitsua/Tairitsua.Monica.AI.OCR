using System.Globalization;

namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>
/// Represents a normalized OCR confidence ratio from zero through one.
/// </summary>
public readonly record struct OcrConfidence : IComparable<OcrConfidence>
{
    private OcrConfidence(double ratio)
    {
        Ratio = ratio;
    }

    /// <summary>Gets the normalized confidence ratio.</summary>
    public double Ratio { get; }

    /// <summary>Gets the confidence expressed as a percentage.</summary>
    public double Percentage => Ratio * 100d;

    /// <summary>Creates a validated confidence value.</summary>
    /// <param name="ratio">A finite value from zero through one.</param>
    /// <returns>The normalized confidence value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The ratio is outside the supported range or not finite.</exception>
    public static OcrConfidence FromRatio(double ratio)
    {
        if (!double.IsFinite(ratio) || ratio is < 0d or > 1d)
        {
            throw new ArgumentOutOfRangeException(nameof(ratio), ratio, "OCR confidence must be a finite value from 0 through 1.");
        }

        return new OcrConfidence(ratio);
    }

    /// <inheritdoc />
    public int CompareTo(OcrConfidence other) => Ratio.CompareTo(other.Ratio);

    /// <summary>Returns whether the left confidence is lower than the right confidence.</summary>
    public static bool operator <(OcrConfidence left, OcrConfidence right) => left.CompareTo(right) < 0;

    /// <summary>Returns whether the left confidence is lower than or equal to the right confidence.</summary>
    public static bool operator <=(OcrConfidence left, OcrConfidence right) => left.CompareTo(right) <= 0;

    /// <summary>Returns whether the left confidence is greater than the right confidence.</summary>
    public static bool operator >(OcrConfidence left, OcrConfidence right) => left.CompareTo(right) > 0;

    /// <summary>Returns whether the left confidence is greater than or equal to the right confidence.</summary>
    public static bool operator >=(OcrConfidence left, OcrConfidence right) => left.CompareTo(right) >= 0;

    /// <inheritdoc />
    public override string ToString() => Percentage.ToString("0.##", CultureInfo.InvariantCulture) + "%";
}
