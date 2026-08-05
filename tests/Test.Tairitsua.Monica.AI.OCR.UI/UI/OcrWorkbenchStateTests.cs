using AwesomeAssertions;
using Microsoft.AspNetCore.Components.Forms;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.State;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.Support;

namespace Test.Tairitsua.Monica.AI.OCR.UI;

public sealed class OcrWorkbenchStateTests
{
    [Fact]
    public async Task RunPublishesProviderNeutralResultAndSelectedOptions()
    {
        var gateway = new ControlledGateway();
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));
        await state.LoadFileAsync(JpegFile());
        state.KnownPageCount.Should().Be(1);
        state.SetLanguage("zh-Hans");
        state.SetDocumentOrientation(true);
        state.SetDocumentUnwarping(true);
        state.SetTextLineOrientation(true);
        state.SetMinimumConfidence(0.65d);

        var feedback = await state.RunAsync();

        feedback.Kind.Should().Be(OcrWorkbenchFeedbackKind.Success);
        feedback.ResourceKey.Should().Be("Messages:RecognitionCompleted");
        state.Activity.Should().Be(OcrWorkbenchActivity.Idle);
        state.Review.Result.Should().BeSameAs(gateway.Result);
        state.Progress.Should().Match<OcrWorkbenchProgress>(progress =>
            progress.Stage == OcrWorkbenchProgressStage.Completed &&
            progress.Fraction == 1d &&
            progress.EstimatedRemaining == null);
        gateway.LastRequest.Should().NotBeNull();
        gateway.LastRequest!.Language.Should().Be("zh-Hans");
        gateway.LastRequest.MinimumConfidence.Should().Be(0.65d);
        gateway.LastRequest.UseDocumentOrientation.Should().BeTrue();
        gateway.LastRequest.UseDocumentUnwarping.Should().BeTrue();
        gateway.LastRequest.UseTextLineOrientation.Should().BeTrue();
    }

    [Fact]
    public async Task OriginalImagePreviewRemainsAvailableWhenTheResultHasNoAlignedRaster()
    {
        var gateway = new ControlledGateway { Result = Result(withVisual: false) };
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));
        await state.LoadFileAsync(JpegFile());
        var originalPreview = state.SourcePreviewDataUrl;

        await state.RunAsync();

        originalPreview.Should().NotBeNull();
        state.SourcePreviewDataUrl.Should().Be(originalPreview);
        state.Review.HasAlignedVisual.Should().BeFalse();
        state.Review.CanShowOverlay.Should().BeFalse();
        state.Review.CanZoom.Should().BeFalse();
    }

    [Fact]
    public async Task UnsupportedLanguageAndCapabilitiesCannotLeakIntoRequest()
    {
        var operation = RecognitionOperation() with
        {
            SupportsDocumentOrientation = false,
            SupportsDocumentUnwarping = false,
            SupportsTextLineOrientation = false
        };
        var gateway = new ControlledGateway([Processor(operation)]);
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));
        await state.LoadFileAsync(JpegFile());

        state.SetLanguage("ar");
        state.SetDocumentOrientation(true);
        state.SetDocumentUnwarping(true);
        state.SetTextLineOrientation(true);
        await state.RunAsync();

        gateway.LastRequest!.Language.Should().BeNull();
        gateway.LastRequest.UseDocumentOrientation.Should().BeFalse();
        gateway.LastRequest.UseDocumentUnwarping.Should().BeFalse();
        gateway.LastRequest.UseTextLineOrientation.Should().BeFalse();
    }

    [Fact]
    public async Task ProcessorWithoutAutomaticDetectionSelectsAValidRequiredHint()
    {
        var operation = RecognitionOperation() with { SupportsAutomaticLanguageDetection = false };
        var gateway = new ControlledGateway([Processor(operation)]);
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));

        state.Language.Should().Be("en");
        state.CanConfigureLanguage.Should().BeTrue();
    }

    [Fact]
    public async Task DefaultSelectionPrefersTheFirstRecognitionProcessor()
    {
        var parser = new OcrProcessorChoice(
            "test.parser",
            "Parser",
            "1.0",
            Recognition: null,
            DocumentParsing: ParsingOperation(),
            SupportsCancellation: true,
            AnalysisProgressAccuracy: OcrWorkbenchProgressAccuracy.Measured);
        var recognizer = Processor();
        var gateway = new ControlledGateway([parser, recognizer]);

        await using var state = new OcrWorkbenchState(gateway, Limits(1024));

        state.SelectedProcessorId.Should().Be(recognizer.Id);
        state.Mode.Should().Be(OcrWorkbenchMode.Recognition);
    }

    [Fact]
    public async Task ProcessorSelectionPublishesOnlyCoherentSnapshots()
    {
        var recognizer = Processor();
        var parser = new OcrProcessorChoice(
            "test.parser",
            "Parser",
            "1.0",
            Recognition: null,
            DocumentParsing: ParsingOperation(),
            SupportsCancellation: true,
            AnalysisProgressAccuracy: OcrWorkbenchProgressAccuracy.Measured);
        var gateway = new ControlledGateway([recognizer, parser]);
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));
        var snapshots = new List<(string? ProcessorId, OcrWorkbenchMode Mode, bool HasOperation)>();
        state.Changed += () => snapshots.Add((
            state.SelectedProcessorId,
            state.Mode,
            state.SelectedOperation is not null));

        state.SelectProcessor(parser.Id);

        snapshots.Should().ContainSingle();
        snapshots.Should().OnlyContain(snapshot =>
            snapshot.ProcessorId == parser.Id &&
            snapshot.Mode == OcrWorkbenchMode.DocumentParsing &&
            snapshot.HasOperation);
    }

    [Fact]
    public async Task ParserSelectionsDefaultToCapabilitiesAndFlowIntoTheRequest()
    {
        var gateway = new ControlledGateway([
            Processor(parsing: ParsingOperation())
        ]);
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));
        state.SetMode(OcrWorkbenchMode.DocumentParsing);

        state.SelectedParsingFeatures.Should().Be(DocumentParsingFeatures.All);
        state.SelectedParsingExports.Should().Be(
            DocumentExportFormats.Markdown | DocumentExportFormats.Docx);
        state.SetParsingFeature(DocumentParsingFeatures.Tables, enabled: false);
        state.SetParsingExport(DocumentExportFormats.Docx, enabled: false);
        await state.LoadFileAsync(JpegFile());
        await state.RunAsync();

        gateway.LastRequest!.ParsingFeatures.Should().Be(
            DocumentParsingFeatures.All & ~DocumentParsingFeatures.Tables);
        gateway.LastRequest.ParsingExports.Should().Be(DocumentExportFormats.Markdown);
    }

    [Fact]
    public async Task CancellationPreventsLateResultPublication()
    {
        var gateway = new ControlledGateway { WaitForCancellation = true };
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));
        await state.LoadFileAsync(JpegFile());
        var execution = state.RunAsync();
        await gateway.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        state.RequestCancellation();
        var feedback = await execution;

        feedback.Kind.Should().Be(OcrWorkbenchFeedbackKind.Cancelled);
        feedback.ResourceKey.Should().Be("Messages:OperationCancelled");
        state.Activity.Should().Be(OcrWorkbenchActivity.Idle);
        state.Progress.Should().BeNull();
        state.Review.Result.Should().BeNull();
    }

    [Fact]
    public async Task DisposalSuppressesLateOperationFeedback()
    {
        var gateway = new ControlledGateway { WaitForCancellation = true };
        var state = new OcrWorkbenchState(gateway, Limits(1024));
        await state.LoadFileAsync(JpegFile());
        var execution = state.RunAsync();
        await gateway.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        await state.DisposeAsync();
        var feedback = await execution;

        feedback.Should().Be(OcrWorkbenchFeedback.None);
        state.Review.Result.Should().BeNull();
    }

    [Fact]
    public async Task ProcessorSwitchClearsCompletedProgress()
    {
        var parser = new OcrProcessorChoice(
            "test.parser",
            "Parser",
            "1.0",
            Recognition: null,
            DocumentParsing: ParsingOperation(),
            SupportsCancellation: true,
            AnalysisProgressAccuracy: OcrWorkbenchProgressAccuracy.Measured);
        var gateway = new ControlledGateway([Processor(), parser]);
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));
        await state.LoadFileAsync(JpegFile());
        await state.RunAsync();
        state.Progress.Should().NotBeNull();

        state.SelectProcessor(parser.Id);

        state.Progress.Should().BeNull();
        state.Mode.Should().Be(OcrWorkbenchMode.DocumentParsing);
    }

    [Fact]
    public async Task OperationModeSwitchClearsCompletedProgress()
    {
        var gateway = new ControlledGateway([Processor(parsing: ParsingOperation())]);
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));
        await state.LoadFileAsync(JpegFile());
        await state.RunAsync();
        state.Progress.Should().NotBeNull();

        state.SetMode(OcrWorkbenchMode.DocumentParsing);

        state.Progress.Should().BeNull();
        state.Mode.Should().Be(OcrWorkbenchMode.DocumentParsing);
    }

    [Fact]
    public async Task ProgressNeverRegressesWhileAnOperationIsRunning()
    {
        var gateway = new ControlledGateway { PauseAfterProgress = true };
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));
        await state.LoadFileAsync(JpegFile());
        var execution = state.RunAsync();
        await gateway.ProgressReported.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => state.Progress?.Fraction == 0.6d,
            TestContext.Current.CancellationToken);

        state.Progress.Should().Match<OcrWorkbenchProgress>(progress =>
            progress.Fraction == 0.6d &&
            progress.CompletedUnits == 3 &&
            progress.Elapsed == TimeSpan.FromSeconds(6));
        state.KnownPageCount.Should().Be(5);

        gateway.ReleaseProgress.TrySetResult();
        await execution;
        state.KnownPageCount.Should().Be(1);
    }

    [Fact]
    public async Task SinglePageAnalysisRemainsIndeterminateUntilCompleted()
    {
        var gateway = new ControlledGateway
        {
            PauseAfterProgress = true,
            ReportSinglePageProgress = true
        };
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));
        await state.LoadFileAsync(JpegFile());
        var execution = state.RunAsync();
        await gateway.ProgressReported.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => state.Progress is
            {
                Stage: OcrWorkbenchProgressStage.Analyzing,
                Accuracy: OcrWorkbenchProgressAccuracy.Indeterminate
            },
            TestContext.Current.CancellationToken);

        state.Progress.Should().Match<OcrWorkbenchProgress>(progress =>
            progress.Stage == OcrWorkbenchProgressStage.Analyzing &&
            progress.Fraction == null &&
            progress.CompletedUnits == null &&
            progress.TotalUnits == null &&
            progress.EstimatedRemaining == null);

        gateway.ReleaseProgress.TrySetResult();
        await execution;
        state.Progress!.EstimatedRemaining.Should().BeNull();
    }

    [Fact]
    public async Task UnsupportedDocumentRemainsAvailableForProcessorSwitching()
    {
        var gateway = new ControlledGateway();
        await using var state = new OcrWorkbenchState(gateway, Limits(1024));

        var feedback = await state.LoadFileAsync(
            new BrowserFileStub("%PDF-1.7"u8.ToArray(), "sample.pdf", "application/pdf"));

        feedback.Kind.Should().Be(OcrWorkbenchFeedbackKind.Warning);
        feedback.ResourceKey.Should().Be("Messages:ProcessorUnsupportedInput");
        state.Document.Should().NotBeNull();
        state.KnownPageCount.Should().BeNull();
        state.CanRun.Should().BeFalse();
    }

    [Fact]
    public async Task InputLimitIsEnforcedBeforeReadingBrowserFile()
    {
        var gateway = new ControlledGateway();
        await using var state = new OcrWorkbenchState(gateway, Limits(3));
        var file = new BrowserFileStub([0xff, 0xd8, 0xff, 0x00], "sample.jpg", "image/jpeg");

        var feedback = await state.LoadFileAsync(file);

        feedback.Kind.Should().Be(OcrWorkbenchFeedbackKind.Warning);
        feedback.ResourceKey.Should().Be("Messages:InputBytesLimitExceeded");
        file.OpenCount.Should().Be(0);
        state.Document.Should().BeNull();
    }

    [Theory]
    [InlineData(OcrLimitKind.InputBytes, 20L * 1024 * 1024, "Messages:InputBytesLimitExceeded")]
    [InlineData(OcrLimitKind.PageCount, 10, "Messages:PageCountLimitExceeded")]
    [InlineData(OcrLimitKind.PageDimension, 16_384, "Messages:PageDimensionLimitExceeded")]
    [InlineData(OcrLimitKind.PagePixels, 50_000_000, "Messages:PagePixelsLimitExceeded")]
    [InlineData(OcrLimitKind.DocumentPixels, 100_000_000, "Messages:DocumentPixelsLimitExceeded")]
    public async Task StructuredProcessorLimitsProduceSpecificFeedback(
        OcrLimitKind kind,
        long limit,
        string expectedResourceKey)
    {
        var violation = new OcrLimitViolation(kind, limit);
        var gateway = new ControlledGateway
        {
            Failure = new OcrWorkbenchGatewayException(
                "Messages:ProcessorLimitExceeded",
                violation)
        };
        await using var state = new OcrWorkbenchState(gateway, Limits(1024, 7));
        await state.LoadFileAsync(JpegFile());

        var feedback = await state.RunAsync();

        feedback.Kind.Should().Be(OcrWorkbenchFeedbackKind.Error);
        feedback.ResourceKey.Should().Be(expectedResourceKey);
        feedback.Arguments.Should().ContainSingle().Which.Should().Be(
            kind == OcrLimitKind.InputBytes
                ? OcrUIFormatting.FormatBytes(limit)
                : OcrUIFormatting.FormatInteger(limit));
        state.MaximumPageCount.Should().Be(7);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        while (!predicate())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static OcrWorkbenchLimits Limits(int maximumInputBytes, int maximumPageCount = 10) =>
        new(maximumInputBytes, maximumPageCount);

    private static BrowserFileStub JpegFile() =>
        new([0xff, 0xd8, 0xff], "sample.jpg", "image/jpeg");

    private static OcrProcessorOperationChoice RecognitionOperation() => new(
        new HashSet<string>([".jpg", ".jpeg"], StringComparer.OrdinalIgnoreCase),
        SupportsDocumentOrientation: true,
        SupportsDocumentUnwarping: true,
        SupportsTextLineOrientation: true,
        SupportsLanguageSelection: true,
        SupportedLanguages: ["en", "zh-Hans"],
        SupportedOutputLanguages: ["en", "zh-Hans"],
        SupportsAutomaticLanguageDetection: true,
        ReturnsConfidence: true,
        SupportsMinimumConfidenceFilter: true,
        SupportedFeatures: DocumentParsingFeatures.None,
        SupportedExports: DocumentExportFormats.None);

    private static OcrProcessorOperationChoice ParsingOperation() => new(
        new HashSet<string>([".jpg", ".jpeg", ".pdf"], StringComparer.OrdinalIgnoreCase),
        SupportsDocumentOrientation: true,
        SupportsDocumentUnwarping: true,
        SupportsTextLineOrientation: false,
        SupportsLanguageSelection: false,
        SupportedLanguages: [],
        SupportedOutputLanguages: ["en", "zh-Hans"],
        SupportsAutomaticLanguageDetection: true,
        ReturnsConfidence: false,
        SupportsMinimumConfidenceFilter: false,
        SupportedFeatures: DocumentParsingFeatures.All,
        SupportedExports: DocumentExportFormats.Markdown | DocumentExportFormats.Docx);

    private static OcrProcessorChoice Processor(
        OcrProcessorOperationChoice? operation = null,
        OcrProcessorOperationChoice? parsing = null) => new(
        "test.recognizer",
        "Controlled recognizer",
        "1.0",
        operation ?? RecognitionOperation(),
        DocumentParsing: parsing,
        SupportsCancellation: true,
        AnalysisProgressAccuracy: OcrWorkbenchProgressAccuracy.Measured);

    private static OcrReviewResult Result(bool withVisual = true) => new(
        "test.recognizer",
        "Controlled recognizer",
        "1.0",
        OcrWorkbenchMode.Recognition,
        TimeSpan.FromMilliseconds(125),
        [new OcrReviewPage(
            1,
            100,
            100,
            withVisual
                ? new OcrReviewVisual("image/png", "data:image/png;base64,AQ==", 100, 100)
                : null,
            [new OcrReviewElement(
                "region-1",
                1,
                OcrReviewElementKind.Text,
                "recognized",
                null,
                0.9d,
                new OcrReviewPolygon([
                    new OcrReviewPoint(0, 0),
                    new OcrReviewPoint(20, 0),
                    new OcrReviewPoint(20, 10),
                    new OcrReviewPoint(0, 10)
                ]))])],
        "{\"pages\":1}",
        "recognized",
        null,
        [new OcrExportFile(
            "canonical-json",
            OcrExportKind.CanonicalJson,
            "sample.ocr.json",
            "application/json",
            "{}"u8.ToArray())]);

    private sealed class ControlledGateway : IOcrWorkbenchGateway
    {
        public ControlledGateway(IReadOnlyList<OcrProcessorChoice>? processors = null)
        {
            Processors = processors ?? [Processor()];
        }

        public IReadOnlyList<OcrProcessorChoice> Processors { get; }

        public OcrReviewResult Result { get; init; } = OcrWorkbenchStateTests.Result();

        public OcrWorkbenchRequest? LastRequest { get; private set; }

        public bool WaitForCancellation { get; init; }

        public bool PauseAfterProgress { get; init; }

        public bool ReportSinglePageProgress { get; init; }

        public Exception? Failure { get; init; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ProgressReported { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseProgress { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<OcrReviewResult> ExecuteAsync(
            OcrWorkbenchRequest request,
            IProgress<OcrWorkbenchProgress> progress,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            Started.TrySetResult();
            if (Failure is not null)
            {
                throw Failure;
            }

            if (WaitForCancellation)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (PauseAfterProgress)
            {
                if (ReportSinglePageProgress)
                {
                    progress.Report(new OcrWorkbenchProgress(
                        OcrWorkbenchProgressStage.Analyzing,
                        OcrWorkbenchProgressAccuracy.Estimated,
                        0.5d,
                        0,
                        1,
                        "Pages",
                        TimeSpan.FromSeconds(2),
                        TimeSpan.FromSeconds(2)));
                }
                else
                {
                    progress.Report(new OcrWorkbenchProgress(
                        OcrWorkbenchProgressStage.Analyzing,
                        OcrWorkbenchProgressAccuracy.Measured,
                        0.6d,
                        3,
                        5,
                        "Pages",
                        TimeSpan.FromSeconds(6),
                        TimeSpan.FromSeconds(4)));
                    progress.Report(new OcrWorkbenchProgress(
                        OcrWorkbenchProgressStage.Analyzing,
                        OcrWorkbenchProgressAccuracy.Measured,
                        0.4d,
                        2,
                        5,
                        "Pages",
                        TimeSpan.FromSeconds(4),
                        TimeSpan.FromSeconds(6)));
                }
                ProgressReported.TrySetResult();
                await ReleaseProgress.Task.WaitAsync(cancellationToken);
            }

            return Result;
        }

        public ValueTask<OcrProcessorHealthView> CheckHealthAsync(
            string processorId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new OcrProcessorHealthView(processorId, true, TimeSpan.FromMilliseconds(4)));
    }

    private sealed class BrowserFileStub(byte[] content, string name, string contentType) : IBrowserFile
    {
        public string Name { get; } = name;

        public DateTimeOffset LastModified { get; } = DateTimeOffset.UtcNow;

        public long Size => content.LongLength;

        public string ContentType { get; } = contentType;

        public int OpenCount { get; private set; }

        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default)
        {
            OpenCount++;
            if (Size > maxAllowedSize)
            {
                throw new IOException("The file exceeds the configured test limit.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new MemoryStream(content, writable: false);
        }
    }
}
