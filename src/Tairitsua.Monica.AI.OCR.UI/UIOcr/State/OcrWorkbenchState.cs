using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Options;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.Support;

namespace Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

/// <summary>Owns one component-scoped OCR workbench session.</summary>
public sealed class OcrWorkbenchState : IAsyncDisposable
{
    private readonly IOcrWorkbenchGateway _gateway;
    private readonly object _operationGate = new();
    private CancellationTokenSource? _operationCancellation;
    private long _operationVersion;
    private bool _disposed;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];

    private static ReadOnlySpan<byte> JpegSignature => [0xff, 0xd8, 0xff];

    private static ReadOnlySpan<byte> LittleEndianTiffSignature => [0x49, 0x49, 0x2a, 0x00];

    private static ReadOnlySpan<byte> BigEndianTiffSignature => [0x4d, 0x4d, 0x00, 0x2a];

    internal OcrWorkbenchState(IOcrWorkbenchGateway gateway, OcrWorkbenchLimits limits)
    {
        _gateway = gateway;
        Limits = limits;
        var firstProcessor = gateway.Processors.FirstOrDefault(static processor => processor.SupportsRecognition) ??
                             (gateway.Processors.Count == 0 ? null : gateway.Processors[0]);
        SelectedProcessorId = firstProcessor?.Id;
        Mode = firstProcessor?.SupportsRecognition is true
            ? OcrWorkbenchMode.Recognition
            : OcrWorkbenchMode.DocumentParsing;
        Review = new OcrReviewState(NotifyChanged);
        NormalizeProcessorSelection();
    }

    internal event Action? Changed;

    internal IReadOnlyList<OcrProcessorChoice> Processors => _gateway.Processors;

    internal string? SelectedProcessorId { get; private set; }

    internal OcrProcessorChoice? SelectedProcessor =>
        Processors.FirstOrDefault(processor => processor.Id == SelectedProcessorId);

    internal OcrProcessorOperationChoice? SelectedOperation => SelectedProcessor?.GetOperation(Mode);

    internal OcrWorkbenchMode Mode { get; private set; }

    internal OcrWorkbenchDocument? Document { get; private set; }

    internal string? SourcePreviewDataUrl =>
        Review.CurrentPage?.Visual is null ? Document?.InputPreviewDataUrl : null;

    internal int? KnownPageCount { get; private set; }

    internal OcrReviewState Review { get; }

    internal OcrProcessorHealthView? ProcessorHealth { get; private set; }

    internal OcrWorkbenchProgress? Progress { get; private set; }

    internal OcrWorkbenchActivity Activity { get; private set; }

    internal bool IsBusy => Activity is not OcrWorkbenchActivity.Idle;

    internal bool CanSelectDocument => !IsBusy;

    internal bool CanRun =>
        Document is not null &&
        SelectedOperation is { } operation &&
        !IsBusy &&
        operation.SupportedExtensions.Contains(Document.Extension);

    internal bool CanConfigureLanguage =>
        !IsBusy &&
        SelectedOperation is { SupportsLanguageSelection: true, SupportedLanguages.Count: > 0 };

    internal OcrWorkbenchLimits Limits { get; }

    internal int MaximumInputBytes => Limits.MaximumInputBytes;

    internal int MaximumPageCount => Limits.MaximumPageCount;

    internal double MinimumConfidenceRatio { get; private set; } = 0.5d;

    internal string? Language { get; private set; }

    internal bool UseDocumentOrientation { get; private set; }

    internal bool UseDocumentUnwarping { get; private set; }

    internal bool UseTextLineOrientation { get; private set; }

    internal DocumentParsingFeatures SelectedParsingFeatures { get; private set; }

    internal DocumentExportFormats SelectedParsingExports { get; private set; }

    internal void SelectProcessor(string processorId)
    {
        ThrowIfDisposed();
        if (IsBusy ||
            string.Equals(SelectedProcessorId, processorId, StringComparison.Ordinal) ||
            Processors.All(processor => processor.Id != processorId))
        {
            return;
        }

        SelectedProcessorId = processorId;
        ProcessorHealth = null;
        Progress = null;
        NormalizeProcessorSelection();
        Review.SetResult(null, notify: false);
        NotifyChanged();
    }

    internal void SetMode(OcrWorkbenchMode mode)
    {
        ThrowIfDisposed();
        if (IsBusy ||
            Mode == mode ||
            SelectedProcessor is not { } processor ||
            !SupportsMode(processor, mode))
        {
            return;
        }

        Mode = mode;
        Progress = null;
        NormalizeProcessorSelection();
        Review.SetResult(null, notify: false);
        NotifyChanged();
    }

    internal void SetMinimumConfidence(double value)
    {
        MinimumConfidenceRatio = Math.Clamp(value, 0d, 1d);
        NotifyChanged();
    }

    internal void SetLanguage(string? language)
    {
        var operation = SelectedOperation;
        Language = operation switch
        {
            { SupportsAutomaticLanguageDetection: true } when language is null => null,
            { SupportsLanguageSelection: true } when
                operation.SupportedLanguages.Contains(language ?? string.Empty) => language,
            { SupportsAutomaticLanguageDetection: false, SupportsLanguageSelection: true } =>
                FirstLanguageOrDefault(operation),
            _ => null
        };
        NotifyChanged();
    }

    internal void SetDocumentOrientation(bool value)
    {
        UseDocumentOrientation = value && SelectedOperation?.SupportsDocumentOrientation is true;
        NotifyChanged();
    }

    internal void SetDocumentUnwarping(bool value)
    {
        UseDocumentUnwarping = value && SelectedOperation?.SupportsDocumentUnwarping is true;
        NotifyChanged();
    }

    internal void SetTextLineOrientation(bool value)
    {
        UseTextLineOrientation = value && SelectedOperation?.SupportsTextLineOrientation is true;
        NotifyChanged();
    }

    internal void SetParsingFeature(DocumentParsingFeatures feature, bool enabled)
    {
        if (IsBusy || SelectedOperation is not { } operation ||
            feature == DocumentParsingFeatures.None ||
            (feature & ~operation.SupportedFeatures) != 0)
        {
            return;
        }

        var updated = enabled
            ? SelectedParsingFeatures | feature
            : SelectedParsingFeatures & ~feature;
        if (updated == DocumentParsingFeatures.None)
        {
            return;
        }

        SelectedParsingFeatures = updated;
        NotifyChanged();
    }

    internal void SetParsingExport(DocumentExportFormats export, bool enabled)
    {
        if (IsBusy || SelectedOperation is not { } operation ||
            export == DocumentExportFormats.None ||
            (export & ~operation.SupportedExports) != 0)
        {
            return;
        }

        SelectedParsingExports = enabled
            ? SelectedParsingExports | export
            : SelectedParsingExports & ~export;
        NotifyChanged();
    }

    internal async Task<OcrWorkbenchFeedback> LoadFileAsync(IBrowserFile? file)
    {
        ThrowIfDisposed();
        if (file is null)
        {
            Clear();
            return OcrWorkbenchFeedback.None;
        }

        if (file.Size > MaximumInputBytes)
        {
            return FileTooLargeFeedback();
        }

        var operation = BeginOperation(OcrWorkbenchActivity.ReadingFile);
        try
        {
            await using var source = file.OpenReadStream(MaximumInputBytes, operation.Token);
            using var target = new MemoryStream(checked((int)file.Size));
            await source.CopyToAsync(target, operation.Token);
            return CompleteDocumentLoad(operation, target.ToArray(), file.Name, file.ContentType);
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested)
        {
            return CompleteOperation(operation)
                ? new OcrWorkbenchFeedback(OcrWorkbenchFeedbackKind.Cancelled)
                : OcrWorkbenchFeedback.None;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            return CompleteOperation(operation)
                ? new OcrWorkbenchFeedback(
                    OcrWorkbenchFeedbackKind.Error,
                    "Messages:FileReadFailed")
                : OcrWorkbenchFeedback.None;
        }
        finally
        {
            operation.Cancellation.Dispose();
        }
    }

    internal OcrWorkbenchFeedback LoadClipboardImage(OcrClipboardImage? clipboardImage)
    {
        ThrowIfDisposed();
        if (clipboardImage is null || clipboardImage.Outcome == "unavailable")
        {
            return new OcrWorkbenchFeedback(
                OcrWorkbenchFeedbackKind.Warning,
                "Messages:ClipboardUnavailable");
        }

        if (clipboardImage.Outcome == "denied")
        {
            return new OcrWorkbenchFeedback(
                OcrWorkbenchFeedbackKind.Warning,
                "Messages:ClipboardDenied");
        }

        if (clipboardImage.Outcome == "too-large")
        {
            return FileTooLargeFeedback();
        }

        if (clipboardImage.Outcome != "success" || clipboardImage.Content is null)
        {
            return new OcrWorkbenchFeedback(
                OcrWorkbenchFeedbackKind.Warning,
                "Messages:ClipboardNoImage");
        }

        if (clipboardImage.Content.Length > MaximumInputBytes)
        {
            return FileTooLargeFeedback();
        }

        var operation = BeginOperation(OcrWorkbenchActivity.ReadingFile);
        try
        {
            return CompleteDocumentLoad(
                operation,
                clipboardImage.Content,
                clipboardImage.FileName ?? "clipboard-image.png",
                clipboardImage.MediaType ?? "image/png");
        }
        finally
        {
            operation.Cancellation.Dispose();
        }
    }

    internal async Task<OcrWorkbenchFeedback> RunAsync()
    {
        ThrowIfDisposed();
        if (Document is null)
        {
            return new OcrWorkbenchFeedback(
                OcrWorkbenchFeedbackKind.Warning,
                "Messages:NoFileSelected");
        }

        if (SelectedProcessor is not { } processor || !CanRun)
        {
            return new OcrWorkbenchFeedback(
                OcrWorkbenchFeedbackKind.Warning,
                "Messages:ProcessorUnsupportedInput");
        }

        var request = new OcrWorkbenchRequest(
            processor.Id,
            Mode,
            Document,
            SelectedOperation?.SupportsMinimumConfidenceFilter is true
                ? MinimumConfidenceRatio
                : null,
            Language,
            UseDocumentOrientation,
            UseDocumentUnwarping,
            UseTextLineOrientation,
            SelectedParsingFeatures,
            SelectedParsingExports);
        var operation = BeginOperation(
            OcrWorkbenchActivity.Running,
            () =>
            {
                Review.SetResult(null, notify: false);
                Progress = OcrWorkbenchProgress.Initial(OcrWorkbenchProgressStage.Uploading);
            });
        var progress = new Progress<OcrWorkbenchProgress>(value => ApplyProgress(operation, value));

        try
        {
            var result = await _gateway.ExecuteAsync(request, progress, operation.Token);
            if (!CompleteOperation(
                    operation,
                    () =>
                    {
                        Progress = new OcrWorkbenchProgress(
                            OcrWorkbenchProgressStage.Completed,
                            OcrWorkbenchProgressAccuracy.Measured,
                            1d,
                            result.Pages.Count,
                            result.Pages.Count,
                            "Pages",
                            result.Duration,
                            null);
                        KnownPageCount = result.Pages.Count;
                        Review.SetResult(result, notify: false);
                    }))
            {
                return OcrWorkbenchFeedback.None;
            }

            return new OcrWorkbenchFeedback(
                OcrWorkbenchFeedbackKind.Success,
                Mode is OcrWorkbenchMode.Recognition
                    ? "Messages:RecognitionCompleted"
                    : "Messages:ParsingCompleted");
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested)
        {
            return CompleteOperation(operation, () => Progress = null)
                ? new OcrWorkbenchFeedback(
                    OcrWorkbenchFeedbackKind.Cancelled,
                    "Messages:OperationCancelled")
                : OcrWorkbenchFeedback.None;
        }
        catch (OcrWorkbenchGatewayException exception)
        {
            return CompleteOperation(operation, () => Progress = null)
                ? CreateGatewayFailureFeedback(exception)
                : OcrWorkbenchFeedback.None;
        }
        catch (Exception)
        {
            return CompleteOperation(operation, () => Progress = null)
                ? new OcrWorkbenchFeedback(
                    OcrWorkbenchFeedbackKind.Error,
                    "Messages:OperationFailed")
                : OcrWorkbenchFeedback.None;
        }
        finally
        {
            operation.Cancellation.Dispose();
        }
    }

    internal async Task<OcrWorkbenchFeedback> CheckProcessorAsync()
    {
        ThrowIfDisposed();
        if (SelectedProcessorId is not { } processorId)
        {
            return new OcrWorkbenchFeedback(
                OcrWorkbenchFeedbackKind.Warning,
                "Messages:NoProcessor");
        }

        var operation = BeginOperation(OcrWorkbenchActivity.CheckingProcessor);
        try
        {
            var health = await _gateway.CheckHealthAsync(processorId, operation.Token);
            if (!CompleteOperation(operation, () => ProcessorHealth = health))
            {
                return OcrWorkbenchFeedback.None;
            }

            return new OcrWorkbenchFeedback(
                health.IsAvailable ? OcrWorkbenchFeedbackKind.Success : OcrWorkbenchFeedbackKind.Warning,
                health.IsAvailable ? "Messages:ProcessorAvailable" : "Messages:ProcessorUnavailable");
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested)
        {
            return CompleteOperation(operation)
                ? new OcrWorkbenchFeedback(OcrWorkbenchFeedbackKind.Cancelled)
                : OcrWorkbenchFeedback.None;
        }
        catch (OcrWorkbenchGatewayException exception)
        {
            return CompleteOperation(operation)
                ? CreateGatewayFailureFeedback(exception)
                : OcrWorkbenchFeedback.None;
        }
        catch (Exception)
        {
            return CompleteOperation(operation)
                ? new OcrWorkbenchFeedback(
                    OcrWorkbenchFeedbackKind.Error,
                    "Messages:OperationFailed")
                : OcrWorkbenchFeedback.None;
        }
        finally
        {
            operation.Cancellation.Dispose();
        }
    }

    internal void RequestCancellation()
    {
        ThrowIfDisposed();
        CancellationTokenSource? cancellation;
        lock (_operationGate)
        {
            cancellation = _operationCancellation;
            if (cancellation is null)
            {
                return;
            }

            Activity = OcrWorkbenchActivity.Cancelling;
        }

        TryCancel(cancellation);
        NotifyChanged();
    }

    internal void Clear()
    {
        ThrowIfDisposed();
        CancellationTokenSource? cancellation;
        lock (_operationGate)
        {
            _operationVersion++;
            cancellation = _operationCancellation;
            _operationCancellation = null;
            Activity = OcrWorkbenchActivity.Idle;
            Document = null;
            KnownPageCount = null;
            Progress = null;
            ProcessorHealth = null;
        }

        TryCancel(cancellation);
        Review.SetResult(null, notify: false);
        NotifyChanged();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        CancellationTokenSource? cancellation;
        lock (_operationGate)
        {
            _disposed = true;
            _operationVersion++;
            cancellation = _operationCancellation;
            _operationCancellation = null;
            Activity = OcrWorkbenchActivity.Idle;
            Changed = null;
        }

        TryCancel(cancellation);
        return ValueTask.CompletedTask;
    }

    private OcrWorkbenchFeedback CompleteDocumentLoad(
        OperationLease operation,
        byte[] content,
        string fileName,
        string mediaType)
    {
        if (!TryDetectDocument(content, fileName, mediaType, out var extension, out var canonicalMediaType))
        {
            CompleteOperation(operation);
            return new OcrWorkbenchFeedback(
                OcrWorkbenchFeedbackKind.Warning,
                "Messages:UnsupportedFile");
        }

        var previewDataUrl = canonicalMediaType.StartsWith("image/", StringComparison.Ordinal) &&
                             canonicalMediaType is not "image/tiff" and not "image/bmp"
            ? $"data:{canonicalMediaType};base64,{Convert.ToBase64String(content)}"
            : null;
        if (!CompleteOperation(
                operation,
                () =>
                {
                    Document = new OcrWorkbenchDocument(
                        fileName,
                        canonicalMediaType,
                        extension,
                        content,
                        previewDataUrl);
                    KnownPageCount = extension is ".png" or ".jpg" or ".webp" or ".bmp"
                        ? 1
                        : null;
                    Progress = null;
                    Review.SetResult(null, notify: false);
                }))
        {
            return OcrWorkbenchFeedback.None;
        }

        return SelectedOperation?.SupportedExtensions.Contains(extension) is true
            ? OcrWorkbenchFeedback.None
            : new OcrWorkbenchFeedback(
                OcrWorkbenchFeedbackKind.Warning,
                "Messages:ProcessorUnsupportedInput");
    }

    private OperationLease BeginOperation(OcrWorkbenchActivity activity, Action? apply = null)
    {
        CancellationTokenSource? previous;
        OperationLease operation;
        lock (_operationGate)
        {
            previous = _operationCancellation;
            var cancellation = new CancellationTokenSource();
            _operationCancellation = cancellation;
            operation = new OperationLease(++_operationVersion, cancellation);
            Activity = activity;
            apply?.Invoke();
        }

        TryCancel(previous);
        NotifyChanged();
        return operation;
    }

    private bool CompleteOperation(OperationLease operation, Action? apply = null)
    {
        lock (_operationGate)
        {
            if (_disposed ||
                _operationVersion != operation.Version ||
                !ReferenceEquals(_operationCancellation, operation.Cancellation))
            {
                return false;
            }

            _operationCancellation = null;
            Activity = OcrWorkbenchActivity.Idle;
            apply?.Invoke();
        }

        NotifyChanged();
        return true;
    }

    private void ApplyProgress(OperationLease operation, OcrWorkbenchProgress value)
    {
        lock (_operationGate)
        {
            if (_disposed ||
                _operationVersion != operation.Version ||
                !ReferenceEquals(_operationCancellation, operation.Cancellation))
            {
                return;
            }

            var previous = Progress;
            if (string.Equals(value.Unit, "Pages", StringComparison.Ordinal) &&
                value.TotalUnits is > 0 and <= int.MaxValue)
            {
                KnownPageCount = (int)value.TotalUnits.Value;
            }

            value = NormalizeProgress(value);
            var sameWorkSeries = previous is not null &&
                                 previous.Stage == value.Stage &&
                                 string.Equals(previous.Unit, value.Unit, StringComparison.Ordinal) &&
                                 previous.TotalUnits == value.TotalUnits;
            var minimumFraction = sameWorkSeries && previous?.Fraction is { } previousFraction
                ? previousFraction
                : 0d;
            var minimumCompletedUnits = sameWorkSeries && previous?.CompletedUnits is { } previousCompletedUnits
                ? previousCompletedUnits
                : 0L;
            double? fraction = value.Fraction is { } candidate
                ? Math.Clamp(candidate, minimumFraction, 1d)
                : null;
            long? completedUnits = value.CompletedUnits is { } completed
                ? Math.Max(completed, minimumCompletedUnits)
                : null;
            var elapsed = previous is null || value.Elapsed >= previous.Elapsed
                ? value.Elapsed
                : previous.Elapsed;
            Progress = value with
            {
                Fraction = fraction,
                CompletedUnits = completedUnits,
                Elapsed = elapsed
            };
        }

        NotifyChanged();
    }

    private void NormalizeProcessorSelection()
    {
        if (SelectedProcessor is not { } processor)
        {
            return;
        }

        Mode = Mode switch
        {
            OcrWorkbenchMode.Recognition when processor.SupportsRecognition => Mode,
            OcrWorkbenchMode.DocumentParsing when processor.SupportsDocumentParsing => Mode,
            _ when processor.SupportsRecognition => OcrWorkbenchMode.Recognition,
            _ => OcrWorkbenchMode.DocumentParsing
        };
        var operation = processor.GetOperation(Mode);
        Language = operation switch
        {
            { SupportsAutomaticLanguageDetection: true } => null,
            { SupportsLanguageSelection: true } => FirstLanguageOrDefault(operation),
            _ => null
        };
        UseDocumentOrientation &= operation?.SupportsDocumentOrientation is true;
        UseDocumentUnwarping &= operation?.SupportsDocumentUnwarping is true;
        UseTextLineOrientation &= operation?.SupportsTextLineOrientation is true;
        SelectedParsingFeatures = operation?.SupportedFeatures ?? DocumentParsingFeatures.None;
        SelectedParsingExports = operation?.SupportedExports ?? DocumentExportFormats.None;
    }

    private OcrWorkbenchFeedback FileTooLargeFeedback() =>
        new(
            OcrWorkbenchFeedbackKind.Warning,
            "Messages:InputBytesLimitExceeded",
            OcrUIFormatting.FormatBytes(MaximumInputBytes));

    private static OcrWorkbenchFeedback CreateGatewayFailureFeedback(
        OcrWorkbenchGatewayException exception)
    {
        if (exception.LimitViolation is not { } violation)
        {
            return new OcrWorkbenchFeedback(
                OcrWorkbenchFeedbackKind.Error,
                exception.ResourceKey);
        }

        var resourceKey = violation.Kind switch
        {
            OcrLimitKind.InputBytes => "Messages:InputBytesLimitExceeded",
            OcrLimitKind.PageCount => "Messages:PageCountLimitExceeded",
            OcrLimitKind.PageDimension => "Messages:PageDimensionLimitExceeded",
            OcrLimitKind.PagePixels => "Messages:PagePixelsLimitExceeded",
            OcrLimitKind.DocumentPixels => "Messages:DocumentPixelsLimitExceeded",
            _ => "Messages:ProcessorLimitExceeded"
        };
        var formattedLimit = violation.Kind == OcrLimitKind.InputBytes
            ? OcrUIFormatting.FormatBytes(violation.Limit)
            : OcrUIFormatting.FormatInteger(violation.Limit);
        return new OcrWorkbenchFeedback(
            OcrWorkbenchFeedbackKind.Error,
            resourceKey,
            formattedLimit);
    }

    private void NotifyChanged()
    {
        if (!_disposed)
        {
            Changed?.Invoke();
        }
    }

    private static void TryCancel(CancellationTokenSource? cancellation)
    {
        if (cancellation is null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The superseded operation already completed and released its token source.
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private static bool SupportsMode(OcrProcessorChoice processor, OcrWorkbenchMode mode) => mode switch
    {
        OcrWorkbenchMode.Recognition => processor.SupportsRecognition,
        OcrWorkbenchMode.DocumentParsing => processor.SupportsDocumentParsing,
        _ => false
    };

    private static string? FirstLanguageOrDefault(OcrProcessorOperationChoice operation) =>
        operation.SupportedLanguages.Count == 0 ? null : operation.SupportedLanguages[0];

    private static OcrWorkbenchProgress NormalizeProgress(OcrWorkbenchProgress value)
    {
        var isSinglePageAnalysis = value.Stage == OcrWorkbenchProgressStage.Analyzing &&
                                   string.Equals(value.Unit, "Pages", StringComparison.Ordinal) &&
                                   value.TotalUnits == 1;
        if (isSinglePageAnalysis)
        {
            return value with
            {
                Accuracy = OcrWorkbenchProgressAccuracy.Indeterminate,
                Fraction = null,
                CompletedUnits = null,
                TotalUnits = null,
                Unit = null,
                EstimatedRemaining = null
            };
        }

        var canShowEstimatedRemaining = value.Stage == OcrWorkbenchProgressStage.Analyzing &&
                                        string.Equals(value.Unit, "Pages", StringComparison.Ordinal) &&
                                        value.CompletedUnits is { } completed &&
                                        value.TotalUnits is { } total &&
                                        completed >= 1 &&
                                        completed < total;
        return canShowEstimatedRemaining ? value : value with { EstimatedRemaining = null };
    }

    private static bool TryDetectDocument(
        ReadOnlySpan<byte> content,
        string fileName,
        string mediaType,
        out string extension,
        out string canonicalMediaType)
    {
        extension = Path.GetExtension(fileName).ToLowerInvariant();
        canonicalMediaType = mediaType.ToLowerInvariant();
        if (content.StartsWith(PngSignature))
        {
            extension = ".png";
            canonicalMediaType = "image/png";
            return true;
        }

        if (content.StartsWith(JpegSignature))
        {
            extension = ".jpg";
            canonicalMediaType = "image/jpeg";
            return true;
        }

        if (content.Length >= 12 &&
            content[..4].SequenceEqual("RIFF"u8) &&
            content.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            extension = ".webp";
            canonicalMediaType = "image/webp";
            return true;
        }

        if (content.StartsWith("BM"u8))
        {
            extension = ".bmp";
            canonicalMediaType = "image/bmp";
            return true;
        }

        if (content.StartsWith(LittleEndianTiffSignature) ||
            content.StartsWith(BigEndianTiffSignature))
        {
            extension = ".tiff";
            canonicalMediaType = "image/tiff";
            return true;
        }

        if (content.StartsWith("%PDF-"u8))
        {
            extension = ".pdf";
            canonicalMediaType = "application/pdf";
            return true;
        }

        return false;
    }

    private sealed record OperationLease(long Version, CancellationTokenSource Cancellation)
    {
        internal CancellationToken Token => Cancellation.Token;
    }
}

internal sealed class OcrWorkbenchStateFactory
{
    private readonly IOcrWorkbenchGateway _gateway;
    private readonly IOptions<ModuleOcrOption> _options;

    public OcrWorkbenchStateFactory(
        IOcrWorkbenchGateway gateway,
        IOptions<ModuleOcrOption> options)
    {
        _gateway = gateway;
        _options = options;
    }

    internal OcrWorkbenchState Create()
    {
        var options = _options.Value;
        return new OcrWorkbenchState(
            _gateway,
            new OcrWorkbenchLimits(options.MaximumInputBytes, options.MaximumPageCount));
    }
}

internal readonly record struct OcrWorkbenchLimits(
    int MaximumInputBytes,
    int MaximumPageCount);

internal sealed class OcrWorkbenchGatewayException(
    string resourceKey,
    OcrLimitViolation? limitViolation = null) : Exception(resourceKey)
{
    internal string ResourceKey { get; } = resourceKey;

    internal OcrLimitViolation? LimitViolation { get; } = limitViolation;
}
