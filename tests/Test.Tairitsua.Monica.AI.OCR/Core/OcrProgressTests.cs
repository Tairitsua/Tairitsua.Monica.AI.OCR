using AwesomeAssertions;
using Tairitsua.Monica.AI.OCR.Models;

namespace Test.Tairitsua.Monica.AI.OCR.Core;

public sealed class OcrProgressTests
{
    [Fact]
    public void MeasuredCountersDeriveExactFraction()
    {
        var progress = new OcrOperationProgress(
            OcrOperationStage.Analyzing,
            OcrProgressAccuracy.Measured,
            TimeSpan.FromSeconds(2),
            completedUnits: 2,
            totalUnits: 5,
            unit: OcrProgressUnit.Pages,
            estimatedRemaining: TimeSpan.FromSeconds(3));

        progress.Fraction.Should().Be(0.4);
        progress.EstimatedRemaining.Should().Be(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void IndeterminateProgressRejectsInventedFraction()
    {
        var act = () => new OcrOperationProgress(
            OcrOperationStage.Analyzing,
            OcrProgressAccuracy.Indeterminate,
            TimeSpan.Zero,
            fraction: 0.5);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EtaRequiresAtLeastOneCompletedUnfinishedPage()
    {
        var noCompletedPage = () => new OcrOperationProgress(
            OcrOperationStage.Analyzing,
            OcrProgressAccuracy.Measured,
            TimeSpan.Zero,
            completedUnits: 0,
            totalUnits: 3,
            unit: OcrProgressUnit.Pages,
            estimatedRemaining: TimeSpan.FromSeconds(3));
        var alreadyComplete = () => new OcrOperationProgress(
            OcrOperationStage.Analyzing,
            OcrProgressAccuracy.Measured,
            TimeSpan.Zero,
            completedUnits: 3,
            totalUnits: 3,
            unit: OcrProgressUnit.Pages,
            estimatedRemaining: TimeSpan.Zero);

        noCompletedPage.Should().Throw<ArgumentException>();
        alreadyComplete.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void CompletedPageCountersCannotBeEstimated()
    {
        var act = () => new OcrOperationProgress(
            OcrOperationStage.Analyzing,
            OcrProgressAccuracy.Estimated,
            TimeSpan.FromSeconds(1),
            completedUnits: 1,
            totalUnits: 2,
            unit: OcrProgressUnit.Pages);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EtaCannotEscapeMeasuredMultiPageAnalysis()
    {
        var act = () => new OcrOperationProgress(
            OcrOperationStage.Finalizing,
            OcrProgressAccuracy.Measured,
            TimeSpan.FromSeconds(1),
            completedUnits: 1,
            totalUnits: 2,
            unit: OcrProgressUnit.Pages,
            estimatedRemaining: TimeSpan.FromSeconds(1));

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void QueuedAndCompletedStagesRejectInventedAccuracy()
    {
        var queued = () => new OcrOperationProgress(
            OcrOperationStage.Queued,
            OcrProgressAccuracy.Estimated,
            TimeSpan.Zero,
            fraction: 0.1);
        var completed = () => new OcrOperationProgress(
            OcrOperationStage.Completed,
            OcrProgressAccuracy.Estimated,
            TimeSpan.FromSeconds(1),
            fraction: 1);

        queued.Should().Throw<ArgumentException>();
        completed.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SinglePageAnalysisMustRemainIndeterminateUntilComplete(long completedPages)
    {
        var act = () => new OcrOperationProgress(
            OcrOperationStage.Analyzing,
            OcrProgressAccuracy.Measured,
            TimeSpan.Zero,
            completedUnits: completedPages,
            totalUnits: 1,
            unit: OcrProgressUnit.Pages);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void CompletedFactoryProducesMeasuredTerminalObservation()
    {
        var progress = OcrOperationProgress.Completed(TimeSpan.FromSeconds(4));

        progress.Stage.Should().Be(OcrOperationStage.Completed);
        progress.Accuracy.Should().Be(OcrProgressAccuracy.Measured);
        progress.Fraction.Should().Be(1);
    }
}
