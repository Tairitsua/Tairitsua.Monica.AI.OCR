using System.Collections.ObjectModel;
using Tairitsua.Monica.AI.OCR.Models;

namespace Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

internal enum OcrWorkbenchMode
{
    Recognition,
    DocumentParsing
}

internal enum OcrReviewElementKind
{
    Text,
    Table,
    Formula,
    Chart,
    Seal,
    Image,
    KeyValue,
    Unknown
}

internal enum OcrExportKind
{
    CanonicalJson,
    PlainText,
    MarkdownArchive,
    Docx
}

internal enum OcrWorkbenchProgressStage
{
    Uploading,
    Queued,
    Analyzing,
    Finalizing,
    Completed
}

internal enum OcrWorkbenchProgressAccuracy
{
    Indeterminate,
    Measured,
    Estimated
}

internal sealed record OcrProcessorChoice(
    string Id,
    string DisplayName,
    string? Version,
    OcrProcessorOperationChoice? Recognition,
    OcrProcessorOperationChoice? DocumentParsing,
    bool SupportsCancellation,
    OcrWorkbenchProgressAccuracy AnalysisProgressAccuracy)
{
    internal bool SupportsRecognition => Recognition is not null;

    internal bool SupportsDocumentParsing => DocumentParsing is not null;

    internal IReadOnlySet<string> SupportedExtensions =>
        (Recognition is null ? Enumerable.Empty<string>() : Recognition.SupportedExtensions)
        .Concat(DocumentParsing is null ? Enumerable.Empty<string>() : DocumentParsing.SupportedExtensions)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal OcrProcessorOperationChoice? GetOperation(OcrWorkbenchMode mode) => mode switch
    {
        OcrWorkbenchMode.Recognition => Recognition,
        OcrWorkbenchMode.DocumentParsing => DocumentParsing,
        _ => null
    };
}

internal sealed record OcrProcessorOperationChoice(
    IReadOnlySet<string> SupportedExtensions,
    bool SupportsDocumentOrientation,
    bool SupportsDocumentUnwarping,
    bool SupportsTextLineOrientation,
    bool SupportsLanguageSelection,
    IReadOnlyList<string> SupportedLanguages,
    IReadOnlyList<string> SupportedOutputLanguages,
    bool SupportsAutomaticLanguageDetection,
    bool ReturnsConfidence,
    bool SupportsMinimumConfidenceFilter,
    DocumentParsingFeatures SupportedFeatures,
    DocumentExportFormats SupportedExports);

internal sealed record OcrWorkbenchDocument(
    string FileName,
    string MediaType,
    string Extension,
    byte[] Content,
    string? InputPreviewDataUrl)
{
    internal int Length => Content.Length;
}

internal readonly record struct OcrReviewPoint(double X, double Y);

internal sealed record OcrReviewPolygon
{
    internal OcrReviewPolygon(IEnumerable<OcrReviewPoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var snapshot = points.ToArray();
        if (snapshot.Length < 3)
        {
            throw new ArgumentException("An OCR review polygon requires at least three points.", nameof(points));
        }

        Points = new ReadOnlyCollection<OcrReviewPoint>(snapshot);
    }

    internal IReadOnlyList<OcrReviewPoint> Points { get; }
}

internal sealed record OcrReviewVisual(
    string MediaType,
    string DataUrl,
    int Width,
    int Height);

internal sealed record OcrReviewTableCell(
    int Row,
    int Column,
    string Text,
    int RowSpan = 1,
    int ColumnSpan = 1,
    bool IsPlaceholder = false);

internal sealed record OcrReviewTableRow(int Row, IReadOnlyList<OcrReviewTableCell> Cells);

internal sealed record OcrReviewTable(int ColumnCount, IReadOnlyList<OcrReviewTableRow> Rows);

internal sealed record OcrReviewResource(
    string FileName,
    string MediaType,
    string DataUrl);

internal sealed record OcrReviewKeyValue(string Key, string Value);

internal sealed record OcrReviewElement(
    string Id,
    int Sequence,
    OcrReviewElementKind Kind,
    string? Text,
    string? Markdown,
    double? Confidence,
    OcrReviewPolygon Polygon,
    OcrReviewTable? Table = null,
    OcrReviewResource? Resource = null,
    IReadOnlyList<OcrReviewKeyValue>? KeyValues = null);

internal sealed record OcrReviewPage(
    int PageNumber,
    int CoordinateWidth,
    int CoordinateHeight,
    OcrReviewVisual? Visual,
    IReadOnlyList<OcrReviewElement> Elements);

internal sealed record OcrExportFile(
    string Id,
    OcrExportKind Kind,
    string FileName,
    string MediaType,
    byte[] Content);

internal sealed record OcrReviewResult(
    string ProcessorId,
    string ProcessorDisplayName,
    string? ProcessorVersion,
    OcrWorkbenchMode Mode,
    TimeSpan Duration,
    IReadOnlyList<OcrReviewPage> Pages,
    string CanonicalJson,
    string? PlainText,
    string? Markdown,
    IReadOnlyList<OcrExportFile> Exports)
{
    internal int ElementCount => Pages.Sum(static page => page.Elements.Count);

    internal IEnumerable<OcrReviewElement> Elements => Pages.SelectMany(static page => page.Elements);

    internal double? AverageConfidence
    {
        get
        {
            var values = Elements
                .Where(static element => element.Confidence.HasValue)
                .Select(static element => element.Confidence!.Value)
                .ToArray();
            return values.Length == 0 ? null : values.Average();
        }
    }
}

internal sealed record OcrWorkbenchProgress(
    OcrWorkbenchProgressStage Stage,
    OcrWorkbenchProgressAccuracy Accuracy,
    double? Fraction,
    long? CompletedUnits,
    long? TotalUnits,
    string? Unit,
    TimeSpan Elapsed,
    TimeSpan? EstimatedRemaining)
{
    internal static OcrWorkbenchProgress Initial(OcrWorkbenchProgressStage stage) =>
        new(
            stage,
            OcrWorkbenchProgressAccuracy.Indeterminate,
            null,
            null,
            null,
            null,
            TimeSpan.Zero,
            null);
}

internal sealed record OcrWorkbenchRequest(
    string ProcessorId,
    OcrWorkbenchMode Mode,
    OcrWorkbenchDocument Document,
    double? MinimumConfidence,
    string? Language,
    bool UseDocumentOrientation,
    bool UseDocumentUnwarping,
    bool UseTextLineOrientation,
    DocumentParsingFeatures ParsingFeatures,
    DocumentExportFormats ParsingExports);

internal sealed record OcrProcessorHealthView(
    string ProcessorId,
    bool IsAvailable,
    TimeSpan Latency);
