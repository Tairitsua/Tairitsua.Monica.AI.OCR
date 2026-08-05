namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>Identifies the current processor-independent operation stage.</summary>
public enum OcrOperationStage
{
    /// <summary>Document bytes are being uploaded.</summary>
    Uploading,

    /// <summary>The operation is waiting for processor capacity.</summary>
    Queued,

    /// <summary>The processor is recognizing or parsing content.</summary>
    Analyzing,

    /// <summary>The processor output is being normalized and finalized.</summary>
    Finalizing,

    /// <summary>The operation completed successfully.</summary>
    Completed
}

/// <summary>Describes whether progress is unavailable, measured, or estimated.</summary>
public enum OcrProgressAccuracy
{
    /// <summary>No meaningful fraction or unit count is currently available.</summary>
    Indeterminate,

    /// <summary>The reported fraction is derived from observed work such as uploaded bytes or completed pages.</summary>
    Measured,

    /// <summary>The reported fraction is a clearly identified estimate.</summary>
    Estimated
}

/// <summary>Identifies the work unit represented by progress counters.</summary>
public enum OcrProgressUnit
{
    /// <summary>Transferred bytes.</summary>
    Bytes,

    /// <summary>Completed document pages.</summary>
    Pages,

    /// <summary>Completed structured blocks.</summary>
    Blocks
}

/// <summary>Represents one validated progress observation.</summary>
public sealed record OcrOperationProgress
{
    /// <summary>Creates a progress observation.</summary>
    public OcrOperationProgress(
        OcrOperationStage stage,
        OcrProgressAccuracy accuracy,
        TimeSpan elapsed,
        double? fraction = null,
        long? completedUnits = null,
        long? totalUnits = null,
        OcrProgressUnit? unit = null,
        TimeSpan? estimatedRemaining = null)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "The OCR operation stage is invalid.");
        }

        if (!Enum.IsDefined(accuracy))
        {
            throw new ArgumentOutOfRangeException(nameof(accuracy), accuracy, "The OCR progress accuracy is invalid.");
        }

        if (elapsed < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(elapsed), elapsed, "Elapsed time cannot be negative.");
        }

        if (fraction is { } suppliedFraction &&
            (!double.IsFinite(suppliedFraction) || suppliedFraction is < 0d or > 1d))
        {
            throw new ArgumentOutOfRangeException(nameof(fraction), fraction, "Progress fractions must be from zero through one.");
        }

        if ((completedUnits is null) != (totalUnits is null))
        {
            throw new ArgumentException("Completed and total progress units must be supplied together.");
        }

        if (completedUnits is { } completed && totalUnits is { } total)
        {
            if (completed < 0 || total <= 0 || completed > total)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(completedUnits),
                    completedUnits,
                    "Progress units require 0 <= completed <= total and total > 0.");
            }

            if (unit is null)
            {
                throw new ArgumentException("Progress counters require a unit.", nameof(unit));
            }

            var measuredFraction = (double)completed / total;
            if (fraction is { } explicitFraction && Math.Abs(explicitFraction - measuredFraction) > 0.000001d)
            {
                throw new ArgumentException("The progress fraction must agree with completed and total units.", nameof(fraction));
            }

            fraction = measuredFraction;
        }
        else if (unit is not null)
        {
            throw new ArgumentException("A progress unit requires completed and total counters.", nameof(unit));
        }

        if (unit is { } definedUnit && !Enum.IsDefined(definedUnit))
        {
            throw new ArgumentOutOfRangeException(nameof(unit), unit, "The OCR progress unit is invalid.");
        }

        if (estimatedRemaining is { } remaining && remaining < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(estimatedRemaining),
                estimatedRemaining,
                "Estimated remaining time cannot be negative.");
        }

        if (estimatedRemaining is not null &&
            (stage != OcrOperationStage.Analyzing ||
             accuracy != OcrProgressAccuracy.Measured ||
             unit != OcrProgressUnit.Pages ||
             completedUnits is not long completedPageCount ||
             totalUnits is not long totalPageCount ||
             completedPageCount < 1 ||
             completedPageCount >= totalPageCount))
        {
            throw new ArgumentException(
                "Remaining-time estimates require at least one completed page and unfinished page work.",
                nameof(estimatedRemaining));
        }

        if (stage == OcrOperationStage.Uploading &&
            (accuracy != OcrProgressAccuracy.Measured ||
             completedUnits is not null && unit != OcrProgressUnit.Bytes))
        {
            throw new ArgumentException(
                "Upload progress must be measured and any counters must represent bytes.",
                nameof(accuracy));
        }

        if (stage == OcrOperationStage.Queued && accuracy != OcrProgressAccuracy.Indeterminate)
        {
            throw new ArgumentException("Queued progress must remain indeterminate.", nameof(accuracy));
        }

        if (stage == OcrOperationStage.Analyzing &&
            unit == OcrProgressUnit.Pages &&
            accuracy != OcrProgressAccuracy.Measured)
        {
            throw new ArgumentException("Completed-page progress must be measured.", nameof(accuracy));
        }

        if (accuracy == OcrProgressAccuracy.Indeterminate &&
            (fraction is not null || completedUnits is not null || estimatedRemaining is not null))
        {
            throw new ArgumentException("Indeterminate progress cannot carry a fraction, counters, or remaining-time estimate.");
        }

        if (stage == OcrOperationStage.Completed &&
            (accuracy != OcrProgressAccuracy.Measured || fraction != 1d))
        {
            throw new ArgumentException(
                "Completed progress must be measured with a fraction of one.",
                nameof(fraction));
        }


        if (stage == OcrOperationStage.Analyzing &&
            unit == OcrProgressUnit.Pages && totalUnits == 1)
        {
            throw new ArgumentException(
                "Single-page analysis must remain indeterminate until it completes.",
                nameof(totalUnits));
        }

        Stage = stage;
        Accuracy = accuracy;
        Elapsed = elapsed;
        Fraction = fraction;
        CompletedUnits = completedUnits;
        TotalUnits = totalUnits;
        Unit = unit;
        EstimatedRemaining = estimatedRemaining;
    }

    /// <summary>Gets the current operation stage.</summary>
    public OcrOperationStage Stage { get; }

    /// <summary>Gets whether the observation is indeterminate, measured, or estimated.</summary>
    public OcrProgressAccuracy Accuracy { get; }

    /// <summary>Gets the stage-local fraction from zero through one.</summary>
    public double? Fraction { get; }

    /// <summary>Gets completed units when measurable.</summary>
    public long? CompletedUnits { get; }

    /// <summary>Gets total units when measurable.</summary>
    public long? TotalUnits { get; }

    /// <summary>Gets the counter unit when measurable.</summary>
    public OcrProgressUnit? Unit { get; }

    /// <summary>Gets elapsed end-to-end operation time.</summary>
    public TimeSpan Elapsed { get; }

    /// <summary>Gets an explicitly estimated remaining duration, when meaningful.</summary>
    public TimeSpan? EstimatedRemaining { get; }

    /// <summary>Creates a measured completed observation.</summary>
    public static OcrOperationProgress Completed(TimeSpan elapsed) =>
        new(OcrOperationStage.Completed, OcrProgressAccuracy.Measured, elapsed, fraction: 1d);
}
