using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;

namespace Tairitsua.Monica.AI.OCR.Services.Support;

internal sealed class OcrProgressGuard(
    OcrExecutionCapabilities capabilities,
    IProgress<OcrOperationProgress>? destination)
    : IProgress<OcrOperationProgress>
{
    private readonly Lock _sync = new();
    private OcrOperationProgress? _last;

    public void Report(OcrOperationProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);
        lock (_sync)
        {
            ValidateCapabilities(capabilities, value);
            ValidateSequence(_last, value);
            _last = value;
        }

        destination?.Report(value);
    }

    private static void ValidateCapabilities(
        OcrExecutionCapabilities capabilities,
        OcrOperationProgress current)
    {
        if (current.Stage != OcrOperationStage.Analyzing)
        {
            return;
        }

        if (current.Accuracy != OcrProgressAccuracy.Indeterminate &&
            current.Accuracy != capabilities.AnalysisProgressAccuracy)
        {
            throw InvalidSequence("OCR analysis progress does not match the processor's declared accuracy.");
        }

        if (capabilities.AnalysisProgressAccuracy == OcrProgressAccuracy.Indeterminate &&
            current.Accuracy != OcrProgressAccuracy.Indeterminate)
        {
            throw InvalidSequence("OCR analysis progress exceeds the processor's declared indeterminate capability.");
        }

        if (current.Accuracy != OcrProgressAccuracy.Indeterminate &&
            current.Unit != capabilities.AnalysisProgressUnit)
        {
            throw InvalidSequence("OCR analysis progress does not match the processor's declared unit.");
        }

        if (current.EstimatedRemaining is not null && !capabilities.SupportsEstimatedRemainingTime)
        {
            throw InvalidSequence("The OCR processor reported an ETA without declaring ETA support.");
        }
    }

    public void Complete(TimeSpan elapsed)
    {
        OcrOperationProgress? last;
        lock (_sync)
        {
            last = _last;
        }

        if (last?.Stage == OcrOperationStage.Completed)
        {
            return;
        }

        var completionElapsed = last is null || elapsed >= last.Elapsed ? elapsed : last.Elapsed;
        Report(OcrOperationProgress.Completed(completionElapsed));
    }

    private static void ValidateSequence(OcrOperationProgress? previous, OcrOperationProgress current)
    {
        if (previous is null)
        {
            return;
        }

        if (previous.Stage == OcrOperationStage.Completed || current.Stage < previous.Stage)
        {
            throw InvalidSequence("OCR progress stages cannot move backward or continue after completion.");
        }

        if (current.Elapsed < previous.Elapsed)
        {
            throw InvalidSequence("OCR progress elapsed time cannot decrease.");
        }

        if (current.Stage != previous.Stage)
        {
            return;
        }

        if (current.Fraction is { } fraction &&
            previous.Fraction is { } previousFraction &&
            fraction < previousFraction)
        {
            throw InvalidSequence("OCR progress fractions cannot decrease within a stage.");
        }

        if (current.Unit == previous.Unit &&
            current.CompletedUnits is { } completed &&
            previous.CompletedUnits is { } previousCompleted &&
            completed < previousCompleted)
        {
            throw InvalidSequence("OCR completed-unit counters cannot decrease within a stage.");
        }

        if (current.Unit == previous.Unit &&
            current.TotalUnits is { } total &&
            previous.TotalUnits is { } previousTotal &&
            total != previousTotal)
        {
            throw InvalidSequence("OCR total-unit counters cannot change within a stage.");
        }
    }

    private static OcrException InvalidSequence(string message) =>
        new(OcrErrorCode.InvalidProcessorResponse, message);
}
