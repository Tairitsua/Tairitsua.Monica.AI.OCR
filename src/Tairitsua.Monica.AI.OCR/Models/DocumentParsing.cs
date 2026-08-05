using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>Provides typed controls for one structured-document parsing operation.</summary>
public sealed record DocumentParsingOptions
{
    /// <summary>Creates validated parsing controls.</summary>
    public DocumentParsingOptions(
        OcrLanguage? languageHint = null,
        OcrConfidence? minimumConfidence = null,
        OcrPreprocessingFeatures preprocessing = OcrPreprocessingFeatures.None,
        DocumentParsingFeatures requestedFeatures = DocumentParsingFeatures.None,
        DocumentExportFormats requestedExports = DocumentExportFormats.None)
    {
        OcrCapabilityValidation.ValidateFlags(
            preprocessing,
            OcrPreprocessingFeatures.DocumentOrientationClassification |
            OcrPreprocessingFeatures.DocumentUnwarping |
            OcrPreprocessingFeatures.TextLineOrientation,
            nameof(preprocessing));
        OcrCapabilityValidation.ValidateFlags(requestedFeatures, DocumentParsingFeatures.All, nameof(requestedFeatures));
        OcrCapabilityValidation.ValidateFlags(
            requestedExports,
            DocumentExportFormats.Markdown | DocumentExportFormats.Docx,
            nameof(requestedExports));
        LanguageHint = languageHint;
        MinimumConfidence = minimumConfidence;
        Preprocessing = preprocessing;
        RequestedFeatures = requestedFeatures;
        RequestedExports = requestedExports;
    }

    /// <summary>Gets an optional primary-language hint.</summary>
    public OcrLanguage? LanguageHint { get; }

    /// <summary>
    /// Gets an optional minimum provider-reported confidence. Blocks without a reported confidence are retained.
    /// </summary>
    public OcrConfidence? MinimumConfidence { get; }

    /// <summary>Gets requested preprocessing operations.</summary>
    public OcrPreprocessingFeatures Preprocessing { get; }

    /// <summary>Gets requested typed structures, or <see cref="DocumentParsingFeatures.None"/> for processor defaults.</summary>
    public DocumentParsingFeatures RequestedFeatures { get; }

    /// <summary>Gets requested provider-generated exports.</summary>
    public DocumentExportFormats RequestedExports { get; }
}

/// <summary>Represents one provider-neutral structured-document parsing request.</summary>
public sealed class DocumentParsingRequest
{
    /// <summary>Creates a parsing request.</summary>
    public DocumentParsingRequest(OcrDocument document, DocumentParsingOptions? options = null)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        Options = options ?? new DocumentParsingOptions();
    }

    /// <summary>Gets the trusted input document.</summary>
    public OcrDocument Document { get; }

    /// <summary>Gets typed parsing controls.</summary>
    public DocumentParsingOptions Options { get; }
}

/// <summary>Identifies a typed document block.</summary>
public enum OcrDocumentBlockKind
{
    /// <summary>Paragraph, heading, caption, or other text.</summary>
    Text,

    /// <summary>Structured table.</summary>
    Table,

    /// <summary>Mathematical formula.</summary>
    Formula,

    /// <summary>Chart with optional image and structured data.</summary>
    Chart,

    /// <summary>Seal or stamp.</summary>
    Seal,

    /// <summary>Embedded image.</summary>
    Image,

    /// <summary>Structured key-value entries.</summary>
    KeyValue,

    /// <summary>Unrecognized provider block represented only as safe text.</summary>
    Unknown
}

/// <summary>Base type for safe, typed document blocks.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(OcrTextBlock), "text")]
[JsonDerivedType(typeof(OcrTableBlock), "table")]
[JsonDerivedType(typeof(OcrFormulaBlock), "formula")]
[JsonDerivedType(typeof(OcrChartBlock), "chart")]
[JsonDerivedType(typeof(OcrSealBlock), "seal")]
[JsonDerivedType(typeof(OcrImageBlock), "image")]
[JsonDerivedType(typeof(OcrKeyValueBlock), "keyValue")]
[JsonDerivedType(typeof(OcrUnknownBlock), "unknown")]
public abstract class OcrDocumentBlock
{
    /// <summary>Initializes shared block identity, geometry, and optional provider-reported confidence.</summary>
    protected OcrDocumentBlock(
        string id,
        OcrDocumentBlockKind kind,
        OcrPolygon polygon,
        OcrConfidence? confidence)
    {
        Id = OcrResultValidation.ValidateElementId(id, nameof(id));
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "The OCR document-block kind is invalid.");
        }

        Kind = kind;
        Polygon = polygon ?? throw new ArgumentNullException(nameof(polygon));
        Confidence = confidence;
    }

    /// <summary>Gets the stable page-local block identifier.</summary>
    public string Id { get; }

    /// <summary>Gets the typed block kind.</summary>
    [JsonIgnore]
    public OcrDocumentBlockKind Kind { get; }

    /// <summary>Gets arbitrary polygon geometry.</summary>
    public OcrPolygon Polygon { get; }

    /// <summary>Gets computed axis-aligned bounds.</summary>
    public OcrBoundingBox Bounds => Polygon.Bounds;

    /// <summary>Gets provider-reported confidence, or null when unavailable.</summary>
    public OcrConfidence? Confidence { get; }

    internal virtual IEnumerable<string> ReferencedResourceIds => [];
}

/// <summary>Represents a safe text block.</summary>
public sealed class OcrTextBlock : OcrDocumentBlock
{
    /// <summary>Creates a text block.</summary>
    public OcrTextBlock(string id, string text, OcrPolygon polygon, OcrConfidence? confidence = null)
        : base(id, OcrDocumentBlockKind.Text, polygon, confidence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        OcrResultValidation.ValidateTextLength(text, nameof(text));
        Text = text.Trim();
    }

    /// <summary>Gets plain block text.</summary>
    public string Text { get; }
}

/// <summary>Represents one table cell including row and column spans.</summary>
public sealed record OcrTableCell
{
    /// <summary>Creates a validated table cell.</summary>
    public OcrTableCell(int row, int column, string text, int rowSpan = 1, int columnSpan = 1)
    {
        if (row < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(row), "Table cell positions cannot be negative.");
        }

        if (column < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(column), "Table cell positions cannot be negative.");
        }

        if (rowSpan < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(rowSpan), "Table cell spans must be positive.");
        }

        if (columnSpan < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(columnSpan), "Table cell spans must be positive.");
        }

        Row = row;
        Column = column;
        Text = text ?? throw new ArgumentNullException(nameof(text));
        RowSpan = rowSpan;
        ColumnSpan = columnSpan;
    }

    /// <summary>Gets the zero-based row.</summary>
    public int Row { get; }

    /// <summary>Gets the zero-based column.</summary>
    public int Column { get; }

    /// <summary>Gets plain cell text.</summary>
    public string Text { get; }

    /// <summary>Gets the number of occupied rows.</summary>
    public int RowSpan { get; }

    /// <summary>Gets the number of occupied columns.</summary>
    public int ColumnSpan { get; }
}

/// <summary>Represents a typed rectangular table without provider HTML.</summary>
public sealed record OcrTable
{
    /// <summary>Maximum rows accepted in one canonical table.</summary>
    public const int MaximumRowCount = 1000;

    /// <summary>Maximum columns accepted in one canonical table.</summary>
    public const int MaximumColumnCount = 256;

    /// <summary>Maximum explicit cells accepted in one canonical table.</summary>
    public const int MaximumCellCount = 50_000;

    /// <summary>Maximum UTF-16 characters accepted in one cell.</summary>
    public const int MaximumCellTextLength = 262_144;

    /// <summary>Maximum aggregate UTF-16 characters accepted in one table.</summary>
    public const int MaximumTotalTextLength = 4 * 1024 * 1024;

    /// <summary>Creates and validates a table.</summary>
    public OcrTable(int rowCount, int columnCount, IEnumerable<OcrTableCell> cells)
    {
        if (rowCount is < 1 or > MaximumRowCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(rowCount),
                $"OCR tables must contain between 1 and {MaximumRowCount} rows.");
        }

        if (columnCount is < 1 or > MaximumColumnCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(columnCount),
                $"OCR tables must contain between 1 and {MaximumColumnCount} columns.");
        }

        ArgumentNullException.ThrowIfNull(cells);
        var snapshot = cells.Take(MaximumCellCount + 1).ToArray();
        if (snapshot.Length is 0 or > MaximumCellCount)
        {
            throw new ArgumentException(
                $"A typed OCR table must contain between 1 and {MaximumCellCount} cells.",
                nameof(cells));
        }

        long totalTextLength = 0;
        var occupied = new HashSet<(int Row, int Column)>();
        foreach (var cell in snapshot)
        {
            if (cell.Text.Length > MaximumCellTextLength)
            {
                throw new ArgumentException(
                    $"OCR table cells cannot exceed {MaximumCellTextLength} characters.",
                    nameof(cells));
            }

            totalTextLength += cell.Text.Length;
            if (totalTextLength > MaximumTotalTextLength)
            {
                throw new ArgumentException(
                    $"OCR table text cannot exceed {MaximumTotalTextLength} characters.",
                    nameof(cells));
            }

            var rowEnd = (long)cell.Row + cell.RowSpan;
            var columnEnd = (long)cell.Column + cell.ColumnSpan;
            if (rowEnd > rowCount || columnEnd > columnCount)
            {
                throw new ArgumentException("A table cell extends outside the declared table dimensions.", nameof(cells));
            }

            for (var row = cell.Row; row < cell.Row + cell.RowSpan; row++)
            {
                for (var column = cell.Column; column < cell.Column + cell.ColumnSpan; column++)
                {
                    if (!occupied.Add((row, column)))
                    {
                        throw new ArgumentException("OCR table cells cannot overlap.", nameof(cells));
                    }
                }
            }
        }

        RowCount = rowCount;
        ColumnCount = columnCount;
        Cells = new ReadOnlyCollection<OcrTableCell>(snapshot);
    }

    /// <summary>Gets the table row count.</summary>
    public int RowCount { get; }

    /// <summary>Gets the table column count.</summary>
    public int ColumnCount { get; }

    /// <summary>Gets cells in provider reading order.</summary>
    public IReadOnlyList<OcrTableCell> Cells { get; }
}

/// <summary>Represents a typed table block.</summary>
public sealed class OcrTableBlock : OcrDocumentBlock
{
    /// <summary>Creates a table block.</summary>
    public OcrTableBlock(
        string id,
        OcrTable table,
        OcrPolygon polygon,
        string? markdown = null,
        OcrConfidence? confidence = null)
        : base(id, OcrDocumentBlockKind.Table, polygon, confidence)
    {
        Table = table ?? throw new ArgumentNullException(nameof(table));
        OcrResultValidation.ValidateOptionalTextLength(markdown, nameof(markdown));
        Markdown = string.IsNullOrWhiteSpace(markdown) ? null : markdown.Trim();
    }

    /// <summary>Gets structured table data.</summary>
    public OcrTable Table { get; }

    /// <summary>
    /// Gets optional provider Markdown for export. Resource links use <c>assets/{resource.FileName}</c>;
    /// UI rendering must remain sanitized.
    /// </summary>
    public string? Markdown { get; }
}

/// <summary>Represents a formula encoded as plain LaTeX source.</summary>
public sealed class OcrFormulaBlock : OcrDocumentBlock
{
    /// <summary>Creates a formula block.</summary>
    public OcrFormulaBlock(string id, string latex, OcrPolygon polygon, OcrConfidence? confidence = null)
        : base(id, OcrDocumentBlockKind.Formula, polygon, confidence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(latex);
        OcrResultValidation.ValidateTextLength(latex, nameof(latex));
        Latex = latex.Trim();
    }

    /// <summary>Gets plain LaTeX source.</summary>
    public string Latex { get; }
}

/// <summary>Represents a chart with optional structured data and image resource.</summary>
public sealed class OcrChartBlock : OcrDocumentBlock
{
    /// <summary>Creates a chart block.</summary>
    public OcrChartBlock(
        string id,
        OcrPolygon polygon,
        string? title = null,
        string? summary = null,
        OcrTable? data = null,
        string? resourceId = null,
        OcrConfidence? confidence = null)
        : base(id, OcrDocumentBlockKind.Chart, polygon, confidence)
    {
        Title = NormalizeOptional(title);
        Summary = NormalizeOptional(summary);
        OcrResultValidation.ValidateOptionalTextLength(Title, nameof(title));
        OcrResultValidation.ValidateOptionalTextLength(Summary, nameof(summary));
        Data = data;
        ResourceId = resourceId is null ? null : OcrResultValidation.ValidateElementId(resourceId, nameof(resourceId));
        if (Title is null && Summary is null && Data is null && ResourceId is null)
        {
            throw new ArgumentException("A chart block must contain a title, summary, data, or image resource.");
        }
    }

    /// <summary>Gets an optional chart title.</summary>
    public string? Title { get; }

    /// <summary>Gets an optional plain-text chart summary.</summary>
    public string? Summary { get; }

    /// <summary>Gets optional structured chart data.</summary>
    public OcrTable? Data { get; }

    /// <summary>Gets an optional chart-image resource identifier.</summary>
    public string? ResourceId { get; }

    internal override IEnumerable<string> ReferencedResourceIds =>
        ResourceId is null ? [] : [ResourceId];

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Represents a seal or stamp.</summary>
public sealed class OcrSealBlock : OcrDocumentBlock
{
    /// <summary>Creates a seal block.</summary>
    public OcrSealBlock(
        string id,
        OcrPolygon polygon,
        string? text = null,
        string? resourceId = null,
        OcrConfidence? confidence = null)
        : base(id, OcrDocumentBlockKind.Seal, polygon, confidence)
    {
        Text = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        OcrResultValidation.ValidateOptionalTextLength(Text, nameof(text));
        ResourceId = resourceId is null ? null : OcrResultValidation.ValidateElementId(resourceId, nameof(resourceId));
        if (Text is null && ResourceId is null)
        {
            throw new ArgumentException("A seal block must contain text or an image resource.");
        }
    }

    /// <summary>Gets recognized seal text.</summary>
    public string? Text { get; }

    /// <summary>Gets an optional seal-image resource identifier.</summary>
    public string? ResourceId { get; }

    internal override IEnumerable<string> ReferencedResourceIds =>
        ResourceId is null ? [] : [ResourceId];
}

/// <summary>Represents an embedded image resource.</summary>
public sealed class OcrImageBlock : OcrDocumentBlock
{
    /// <summary>Creates an image block.</summary>
    public OcrImageBlock(
        string id,
        string resourceId,
        OcrPolygon polygon,
        string? alternativeText = null,
        OcrConfidence? confidence = null)
        : base(id, OcrDocumentBlockKind.Image, polygon, confidence)
    {
        ResourceId = OcrResultValidation.ValidateElementId(resourceId, nameof(resourceId));
        AlternativeText = string.IsNullOrWhiteSpace(alternativeText) ? null : alternativeText.Trim();
        OcrResultValidation.ValidateOptionalTextLength(AlternativeText, nameof(alternativeText));
    }

    /// <summary>Gets the extracted-image resource identifier.</summary>
    public string ResourceId { get; }

    /// <summary>Gets optional plain alternative text.</summary>
    public string? AlternativeText { get; }

    internal override IEnumerable<string> ReferencedResourceIds => [ResourceId];
}

/// <summary>Represents one plain key-value entry.</summary>
public sealed record OcrKeyValueEntry
{
    /// <summary>Creates a key-value entry.</summary>
    public OcrKeyValueEntry(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        OcrResultValidation.ValidateTextLength(key, nameof(key));
        OcrResultValidation.ValidateTextLength(value, nameof(value));
        Key = key.Trim();
        Value = value;
    }

    /// <summary>Gets the plain key text.</summary>
    public string Key { get; }

    /// <summary>Gets the plain value text.</summary>
    public string Value { get; }
}

/// <summary>Represents one key-value block.</summary>
public sealed class OcrKeyValueBlock : OcrDocumentBlock
{
    /// <summary>Creates a key-value block.</summary>
    public OcrKeyValueBlock(
        string id,
        IEnumerable<OcrKeyValueEntry> entries,
        OcrPolygon polygon,
        OcrConfidence? confidence = null)
        : base(id, OcrDocumentBlockKind.KeyValue, polygon, confidence)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var snapshot = entries.Take(OcrResultLimits.MaximumKeyValueEntriesPerBlock + 1).ToArray();
        if (snapshot.Length == 0)
        {
            throw new ArgumentException("A key-value block must contain at least one entry.", nameof(entries));
        }

        if (snapshot.Length > OcrResultLimits.MaximumKeyValueEntriesPerBlock)
        {
            throw new ArgumentException(
                $"Key-value blocks cannot exceed {OcrResultLimits.MaximumKeyValueEntriesPerBlock} entries.",
                nameof(entries));
        }

        Entries = new ReadOnlyCollection<OcrKeyValueEntry>(snapshot);
    }

    /// <summary>Gets entries in reading order.</summary>
    public IReadOnlyList<OcrKeyValueEntry> Entries { get; }
}

/// <summary>Represents an unknown provider block as safe plain text.</summary>
public sealed class OcrUnknownBlock : OcrDocumentBlock
{
    /// <summary>Creates an unknown block.</summary>
    public OcrUnknownBlock(string id, string text, OcrPolygon polygon, OcrConfidence? confidence = null)
        : base(id, OcrDocumentBlockKind.Unknown, polygon, confidence)
    {
        Text = text ?? throw new ArgumentNullException(nameof(text));
        OcrResultValidation.ValidateTextLength(Text, nameof(text));
    }

    /// <summary>Gets the safe plain-text fallback content.</summary>
    public string Text { get; }
}

/// <summary>Represents ordered structured parsing output for one page.</summary>
public sealed record DocumentParsingPage
{
    /// <summary>Creates and validates one parsed page.</summary>
    public DocumentParsingPage(
        int pageNumber,
        OcrRasterSize inputRasterSize,
        OcrCoordinateSpace coordinateSpace,
        IEnumerable<OcrDocumentBlock> blocks,
        string? markdown = null,
        OcrPageVisual? alignedVisual = null)
    {
        OcrResultValidation.ValidatePageNumber(pageNumber);
        OcrResultValidation.ValidateRasterSize(inputRasterSize, nameof(inputRasterSize));
        CoordinateSpace = coordinateSpace ?? throw new ArgumentNullException(nameof(coordinateSpace));
        if (coordinateSpace.Kind == OcrCoordinateSpaceKind.InputRasterPixels &&
            coordinateSpace.Extent != inputRasterSize)
        {
            throw new ArgumentException(
                "An input-raster coordinate space must match the page input raster.",
                nameof(coordinateSpace));
        }

        if (alignedVisual is not null && alignedVisual.RasterSize != coordinateSpace.Extent)
        {
            throw new ArgumentException(
                "An aligned page visual must match the page coordinate extent.",
                nameof(alignedVisual));
        }

        ArgumentNullException.ThrowIfNull(blocks);
        var snapshot = blocks.Take(OcrResultLimits.MaximumElementsPerPage + 1).ToArray();
        if (snapshot.Length > OcrResultLimits.MaximumElementsPerPage)
        {
            throw new ArgumentException(
                $"Parsed pages cannot exceed {OcrResultLimits.MaximumElementsPerPage} blocks.",
                nameof(blocks));
        }

        OcrResultValidation.ValidateBlockTextLength(
            snapshot,
            OcrResultLimits.MaximumTextCharactersPerPage,
            nameof(blocks));
        OcrResultValidation.ValidateOptionalLength(
            markdown,
            OcrResultLimits.MaximumPageMarkdownLength,
            nameof(markdown),
            "Page Markdown");
        OcrResultValidation.ValidateUniqueIds(snapshot.Select(static block => block.Id), nameof(blocks));
        foreach (var block in snapshot)
        {
            OcrGeometryValidation.ValidatePolygonWithin(block.Polygon, coordinateSpace, nameof(blocks));
        }

        PageNumber = pageNumber;
        InputRasterSize = inputRasterSize;
        Blocks = new ReadOnlyCollection<OcrDocumentBlock>(snapshot);
        Markdown = string.IsNullOrWhiteSpace(markdown) ? null : markdown;
        AlignedVisual = alignedVisual;
        Confidence = OcrConfidenceStatistics.Create(snapshot.Select(static block => block.Confidence));
    }

    /// <summary>Gets the one-based source page number.</summary>
    public int PageNumber { get; }

    /// <summary>Gets the processor's original input-page raster dimensions.</summary>
    public OcrRasterSize InputRasterSize { get; }

    /// <summary>Gets the required coordinate space for every block.</summary>
    public OcrCoordinateSpace CoordinateSpace { get; }

    /// <summary>Gets a processor-returned visual aligned with the coordinate space, when available.</summary>
    public OcrPageVisual? AlignedVisual { get; }

    /// <summary>Gets typed blocks in reading order.</summary>
    public IReadOnlyList<OcrDocumentBlock> Blocks { get; }

    /// <summary>Gets optional provider Markdown for export; UI rendering must remain sanitized.</summary>
    public string? Markdown { get; }

    /// <summary>Gets statistics over reported confidence values only.</summary>
    public OcrConfidenceStatistics Confidence { get; }
}

/// <summary>Represents a complete provider-neutral structured-document parsing result.</summary>
public sealed record DocumentParsingResult
{
    /// <summary>Creates and validates a parsing result.</summary>
    public DocumentParsingResult(
        OcrProcessorDescriptor processor,
        IEnumerable<DocumentParsingPage> pages,
        TimeSpan parsingDuration,
        IEnumerable<OcrDocumentResource>? resources = null,
        string? markdown = null)
    {
        Processor = processor ?? throw new ArgumentNullException(nameof(processor));
        var parsingCapabilities = processor.Capabilities.DocumentParsing
            ?? throw new ArgumentException(
                "The result processor does not declare document-parsing capability.",
                nameof(processor));

        OcrResultValidation.ValidateDuration(parsingDuration, nameof(parsingDuration));
        var pageSnapshot = OcrResultValidation.SnapshotPages(pages, static page => page.PageNumber, nameof(pages));
        OcrResultValidation.ValidateElementCount(
            pageSnapshot.Sum(static page => (long)page.Blocks.Count),
            nameof(pages));
        OcrResultValidation.ValidateBlockTextLength(
            pageSnapshot.SelectMany(static page => page.Blocks),
            OcrResultLimits.MaximumTextCharactersPerResult,
            nameof(pages));
        OcrResultValidation.ValidateOptionalLength(
            markdown,
            OcrResultLimits.MaximumDocumentMarkdownLength,
            nameof(markdown),
            "Document Markdown");
        if (!parsingCapabilities.ReturnsConfidence &&
            pageSnapshot.SelectMany(static page => page.Blocks).Any(static block => block.Confidence is not null))
        {
            throw new ArgumentException(
                "The parsing result contains confidence that its processor does not declare.",
                nameof(pages));
        }

        if (!parsingCapabilities.ReturnsAlignedPageVisuals &&
            pageSnapshot.Any(static page => page.AlignedVisual is not null))
        {
            throw new ArgumentException(
                "The parsing result contains aligned visuals that its processor does not declare.",
                nameof(pages));
        }

        var resourceSnapshot = OcrResultValidation.SnapshotResources(resources);
        OcrResultValidation.ValidatePageVisuals(
            pageSnapshot.Select(static page => page.AlignedVisual),
            resourceSnapshot);
        OcrResultValidation.ValidateBlockResources(
            pageSnapshot.SelectMany(static page => page.Blocks),
            resourceSnapshot);

        Pages = new ReadOnlyCollection<DocumentParsingPage>(pageSnapshot);
        Resources = new ReadOnlyCollection<OcrDocumentResource>(resourceSnapshot);
        Markdown = string.IsNullOrWhiteSpace(markdown) ? null : markdown;
        Confidence = OcrConfidenceStatistics.Create(
            pageSnapshot.SelectMany(static page => page.Blocks).Select(static block => block.Confidence));
        ParsingDuration = parsingDuration;
    }

    /// <summary>Gets the processor that produced this result.</summary>
    public OcrProcessorDescriptor Processor { get; }

    /// <summary>Gets pages in source order.</summary>
    public IReadOnlyList<DocumentParsingPage> Pages { get; }

    /// <summary>Gets safe binary resources whose bytes are excluded from JSON.</summary>
    public IReadOnlyList<OcrDocumentResource> Resources { get; }

    /// <summary>Gets optional document-level Markdown for export; UI rendering must remain sanitized.</summary>
    public string? Markdown { get; }

    /// <summary>Gets result-wide statistics over reported confidence values.</summary>
    public OcrConfidenceStatistics Confidence { get; }

    /// <summary>Gets connector-observed parsing duration.</summary>
    public TimeSpan ParsingDuration { get; }
}

internal static class OcrResultValidation
{
    internal static string ValidateElementId(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        var trimmed = value.Trim();
        if (trimmed.Length > 256 || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("OCR result identifiers must be 1-256 printable characters.", parameterName);
        }

        return trimmed;
    }

    internal static void ValidatePageNumber(int pageNumber)
    {
        if (pageNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(pageNumber), pageNumber, "OCR page numbers are one-based.");
        }
    }

    internal static void ValidateRasterSize(OcrRasterSize rasterSize, string parameterName)
    {
        if (rasterSize.Width <= 0 || rasterSize.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "OCR raster dimensions must be positive.");
        }
    }

    internal static void ValidateDuration(TimeSpan duration, string parameterName)
    {
        if (duration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(parameterName, duration, "OCR operation duration cannot be negative.");
        }
    }

    internal static TPage[] SnapshotPages<TPage>(
        IEnumerable<TPage> pages,
        Func<TPage, int> pageNumber,
        string parameterName)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var snapshot = pages.Take(OcrResultLimits.MaximumPages + 1).ToArray();
        if (snapshot.Length == 0)
        {
            throw new ArgumentException("An OCR result must contain at least one page.", parameterName);
        }

        if (snapshot.Length > OcrResultLimits.MaximumPages)
        {
            throw new ArgumentException(
                $"OCR results cannot exceed {OcrResultLimits.MaximumPages} pages.",
                parameterName);
        }

        for (var index = 0; index < snapshot.Length; index++)
        {
            if (pageNumber(snapshot[index]) != index + 1)
            {
                throw new ArgumentException("OCR result pages must be consecutively numbered from one.", parameterName);
            }
        }

        return snapshot;
    }

    internal static OcrDocumentResource[] SnapshotResources(IEnumerable<OcrDocumentResource>? resources)
    {
        var snapshot = resources?.Take(OcrResultLimits.MaximumResourcesPerResult + 1).ToArray() ?? [];
        if (snapshot.Length > OcrResultLimits.MaximumResourcesPerResult)
        {
            throw new ArgumentException(
                $"OCR results cannot exceed {OcrResultLimits.MaximumResourcesPerResult} resources.",
                nameof(resources));
        }

        if (snapshot.Sum(static resource => (long)resource.Length) > OcrResultLimits.MaximumResourceBytesPerResult)
        {
            throw new ArgumentException(
                $"OCR result resources cannot exceed {OcrResultLimits.MaximumResourceBytesPerResult} aggregate bytes.",
                nameof(resources));
        }
        ValidateUniqueIds(snapshot.Select(static resource => resource.Id), nameof(resources));
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (snapshot.Any(resource => !fileNames.Add(resource.FileName)))
        {
            throw new ArgumentException(
                "OCR resource file names must be unique within a result.",
                nameof(resources));
        }

        return snapshot;
    }

    internal static void ValidateUniqueIds(IEnumerable<string> ids, string parameterName)
    {
        var unique = new HashSet<string>(StringComparer.Ordinal);
        if (ids.Any(id => !unique.Add(id)))
        {
            throw new ArgumentException("OCR result identifiers must be unique within their scope.", parameterName);
        }
    }

    internal static void ValidateTextLength(string value, string parameterName) =>
        ValidateOptionalLength(
            value,
            OcrResultLimits.MaximumElementTextLength,
            parameterName,
            "OCR element text");

    internal static void ValidateOptionalTextLength(string? value, string parameterName) =>
        ValidateOptionalLength(
            value,
            OcrResultLimits.MaximumElementTextLength,
            parameterName,
            "OCR element text");

    internal static void ValidateOptionalLength(
        string? value,
        int maximumLength,
        string parameterName,
        string description)
    {
        if (value?.Length > maximumLength)
        {
            throw new ArgumentException(
                $"{description} cannot exceed {maximumLength} characters.",
                parameterName);
        }
    }

    internal static void ValidateTotalTextLength(
        IEnumerable<string> values,
        int maximumLength,
        string parameterName)
    {
        long total = 0;
        foreach (var value in values)
        {
            total += value.Length;
            if (total > maximumLength)
            {
                throw new ArgumentException(
                    $"OCR result text cannot exceed {maximumLength} aggregate characters.",
                    parameterName);
            }
        }
    }

    internal static void ValidateBlockTextLength(
        IEnumerable<OcrDocumentBlock> blocks,
        int maximumLength,
        string parameterName)
    {
        long total = 0;
        foreach (var block in blocks)
        {
            total += block switch
            {
                OcrTextBlock text => text.Text.Length,
                OcrTableBlock table =>
                    table.Table.Cells.Sum(static cell => (long)cell.Text.Length) +
                    (table.Markdown?.Length ?? 0L),
                OcrFormulaBlock formula => formula.Latex.Length,
                OcrChartBlock chart => (chart.Title?.Length ?? 0L) +
                    (chart.Summary?.Length ?? 0L) +
                    (chart.Data?.Cells.Sum(static cell => (long)cell.Text.Length) ?? 0L),
                OcrSealBlock seal => seal.Text?.Length ?? 0L,
                OcrImageBlock image => image.AlternativeText?.Length ?? 0L,
                OcrKeyValueBlock keyValue => keyValue.Entries.Sum(
                    static entry => (long)entry.Key.Length + entry.Value.Length),
                OcrUnknownBlock unknown => unknown.Text.Length,
                _ => 0L
            };
            if (total > maximumLength)
            {
                throw new ArgumentException(
                    $"OCR result text cannot exceed {maximumLength} aggregate characters.",
                    parameterName);
            }
        }
    }

    internal static void ValidateElementCount(long count, string parameterName)
    {
        if (count > OcrResultLimits.MaximumElementsPerResult)
        {
            throw new ArgumentException(
                $"OCR results cannot exceed {OcrResultLimits.MaximumElementsPerResult} elements.",
                parameterName);
        }
    }

    internal static void ValidatePageVisuals(
        IEnumerable<OcrPageVisual?> visuals,
        IReadOnlyList<OcrDocumentResource> resources)
    {
        var resourcesById = resources.ToDictionary(static resource => resource.Id, StringComparer.Ordinal);
        foreach (var visual in visuals.Where(static value => value is not null))
        {
            if (!resourcesById.TryGetValue(visual!.ResourceId, out var resource) ||
                resource.Kind != OcrResourceKind.PageVisual ||
                !resource.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Aligned page visual '{visual.ResourceId}' must reference an image PageVisual resource.",
                    nameof(resources));
            }
        }
    }

    internal static void ValidateBlockResources(
        IEnumerable<OcrDocumentBlock> blocks,
        IReadOnlyList<OcrDocumentResource> resources)
    {
        var resourcesById = resources.ToDictionary(static resource => resource.Id, StringComparer.Ordinal);
        foreach (var block in blocks)
        {
            foreach (var resourceId in block.ReferencedResourceIds)
            {
                if (!resourcesById.TryGetValue(resourceId, out var resource))
                {
                    throw new ArgumentException(
                        $"Document block resource '{resourceId}' is not present in the result.",
                        nameof(resources));
                }

                var expectedKind = block switch
                {
                    OcrImageBlock => OcrResourceKind.ExtractedImage,
                    OcrChartBlock => OcrResourceKind.ChartImage,
                    OcrSealBlock => OcrResourceKind.SealImage,
                    _ => resource.Kind
                };
                if (resource.Kind != expectedKind)
                {
                    throw new ArgumentException(
                        $"Document block '{block.Id}' references a resource with an incompatible kind.",
                        nameof(resources));
                }
            }
        }
    }
}
