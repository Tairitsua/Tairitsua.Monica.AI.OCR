using System.Collections.ObjectModel;

namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>Provides typed controls for one text-recognition operation.</summary>
public sealed record OcrRecognitionOptions
{
    /// <summary>Creates validated recognition controls.</summary>
    public OcrRecognitionOptions(
        OcrLanguage? languageHint = null,
        OcrConfidence? minimumConfidence = null,
        OcrPreprocessingFeatures preprocessing = OcrPreprocessingFeatures.None)
    {
        OcrCapabilityValidation.ValidateFlags(
            preprocessing,
            OcrPreprocessingFeatures.DocumentOrientationClassification |
            OcrPreprocessingFeatures.DocumentUnwarping |
            OcrPreprocessingFeatures.TextLineOrientation,
            nameof(preprocessing));
        LanguageHint = languageHint;
        MinimumConfidence = minimumConfidence;
        Preprocessing = preprocessing;
    }

    /// <summary>Gets an optional primary-language hint.</summary>
    public OcrLanguage? LanguageHint { get; }

    /// <summary>
    /// Gets an optional minimum provider-reported confidence. Elements without a reported confidence are retained.
    /// </summary>
    public OcrConfidence? MinimumConfidence { get; }

    /// <summary>Gets requested preprocessing operations.</summary>
    public OcrPreprocessingFeatures Preprocessing { get; }
}

/// <summary>Represents one provider-neutral text-recognition request.</summary>
public sealed class OcrRecognitionRequest
{
    /// <summary>Creates a recognition request.</summary>
    public OcrRecognitionRequest(OcrDocument document, OcrRecognitionOptions? options = null)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        Options = options ?? new OcrRecognitionOptions();
    }

    /// <summary>Gets the trusted input document.</summary>
    public OcrDocument Document { get; }

    /// <summary>Gets typed recognition controls.</summary>
    public OcrRecognitionOptions Options { get; }
}

/// <summary>Aggregates the confidence values actually reported by a processor.</summary>
public sealed record OcrConfidenceStatistics
{
    private OcrConfidenceStatistics(
        int sampleCount,
        OcrConfidence? average,
        OcrConfidence? minimum,
        OcrConfidence? maximum)
    {
        SampleCount = sampleCount;
        Average = average;
        Minimum = minimum;
        Maximum = maximum;
    }

    /// <summary>Gets the number of elements that reported confidence.</summary>
    public int SampleCount { get; }

    /// <summary>Gets mean reported confidence, or null when none was reported.</summary>
    public OcrConfidence? Average { get; }

    /// <summary>Gets the lowest reported confidence, or null when none was reported.</summary>
    public OcrConfidence? Minimum { get; }

    /// <summary>Gets the highest reported confidence, or null when none was reported.</summary>
    public OcrConfidence? Maximum { get; }

    internal static OcrConfidenceStatistics Create(IEnumerable<OcrConfidence?> values)
    {
        var ratios = values
            .Where(static value => value is not null)
            .Select(static value => value!.Value.Ratio)
            .ToArray();
        return ratios.Length == 0
            ? new OcrConfidenceStatistics(0, null, null, null)
            : new OcrConfidenceStatistics(
                ratios.Length,
                OcrConfidence.FromRatio(ratios.Average()),
                OcrConfidence.FromRatio(ratios.Min()),
                OcrConfidence.FromRatio(ratios.Max()));
    }
}

/// <summary>Represents one recognized text region.</summary>
public sealed record OcrTextRegion
{
    /// <summary>Creates a recognized region with stable identity and arbitrary polygon geometry.</summary>
    public OcrTextRegion(
        string id,
        string text,
        OcrPolygon polygon,
        OcrConfidence? confidence = null)
    {
        Id = OcrResultValidation.ValidateElementId(id, nameof(id));
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        OcrResultValidation.ValidateTextLength(text, nameof(text));
        Text = text.Trim();
        Polygon = polygon ?? throw new ArgumentNullException(nameof(polygon));
        Confidence = confidence;
    }

    /// <summary>Gets the stable page-local element identifier.</summary>
    public string Id { get; }

    /// <summary>Gets recognized text.</summary>
    public string Text { get; }

    /// <summary>Gets arbitrary polygon geometry.</summary>
    public OcrPolygon Polygon { get; }

    /// <summary>Gets computed axis-aligned bounds.</summary>
    public OcrBoundingBox Bounds => Polygon.Bounds;

    /// <summary>Gets provider-reported confidence, or null when unavailable.</summary>
    public OcrConfidence? Confidence { get; }
}

/// <summary>Represents ordered recognition output for one page.</summary>
public sealed record OcrRecognitionPage
{
    /// <summary>Creates and validates a recognition page.</summary>
    public OcrRecognitionPage(
        int pageNumber,
        OcrRasterSize inputRasterSize,
        OcrCoordinateSpace coordinateSpace,
        IEnumerable<OcrTextRegion> regions,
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

        ArgumentNullException.ThrowIfNull(regions);
        var snapshot = regions.Take(OcrResultLimits.MaximumElementsPerPage + 1).ToArray();
        if (snapshot.Length > OcrResultLimits.MaximumElementsPerPage)
        {
            throw new ArgumentException(
                $"OCR pages cannot exceed {OcrResultLimits.MaximumElementsPerPage} recognized regions.",
                nameof(regions));
        }

        OcrResultValidation.ValidateTotalTextLength(
            snapshot.Select(static region => region.Text),
            OcrResultLimits.MaximumTextCharactersPerPage,
            nameof(regions));
        OcrResultValidation.ValidateUniqueIds(snapshot.Select(static region => region.Id), nameof(regions));
        foreach (var region in snapshot)
        {
            OcrGeometryValidation.ValidatePolygonWithin(region.Polygon, coordinateSpace, nameof(regions));
        }

        PageNumber = pageNumber;
        InputRasterSize = inputRasterSize;
        Regions = new ReadOnlyCollection<OcrTextRegion>(snapshot);
        AlignedVisual = alignedVisual;
        FullText = string.Join('\n', snapshot.Select(static region => region.Text));
        Confidence = OcrConfidenceStatistics.Create(snapshot.Select(static region => region.Confidence));
    }

    /// <summary>Gets the one-based source page number.</summary>
    public int PageNumber { get; }

    /// <summary>Gets the processor's original input-page raster dimensions.</summary>
    public OcrRasterSize InputRasterSize { get; }

    /// <summary>Gets the required coordinate space for every region.</summary>
    public OcrCoordinateSpace CoordinateSpace { get; }

    /// <summary>Gets a processor-returned visual aligned with the coordinate space, when available.</summary>
    public OcrPageVisual? AlignedVisual { get; }

    /// <summary>Gets recognized regions in reading order.</summary>
    public IReadOnlyList<OcrTextRegion> Regions { get; }

    /// <summary>Gets page text in reading order.</summary>
    public string FullText { get; }

    /// <summary>Gets statistics over reported confidence values only.</summary>
    public OcrConfidenceStatistics Confidence { get; }
}

/// <summary>Represents a complete provider-neutral text-recognition result.</summary>
public sealed record OcrRecognitionResult
{
    /// <summary>Creates and validates a recognition result.</summary>
    public OcrRecognitionResult(
        OcrProcessorDescriptor processor,
        IEnumerable<OcrRecognitionPage> pages,
        TimeSpan recognitionDuration,
        IEnumerable<OcrDocumentResource>? resources = null)
    {
        Processor = processor ?? throw new ArgumentNullException(nameof(processor));
        var recognitionCapabilities = processor.Capabilities.Recognition
            ?? throw new ArgumentException(
                "The result processor does not declare recognition capability.",
                nameof(processor));

        OcrResultValidation.ValidateDuration(recognitionDuration, nameof(recognitionDuration));
        var pageSnapshot = OcrResultValidation.SnapshotPages(pages, static page => page.PageNumber, nameof(pages));
        OcrResultValidation.ValidateElementCount(
            pageSnapshot.Sum(static page => (long)page.Regions.Count),
            nameof(pages));
        OcrResultValidation.ValidateTotalTextLength(
            pageSnapshot.SelectMany(static page => page.Regions).Select(static region => region.Text),
            OcrResultLimits.MaximumTextCharactersPerResult,
            nameof(pages));
        if (!recognitionCapabilities.ReturnsConfidence &&
            pageSnapshot.SelectMany(static page => page.Regions).Any(static region => region.Confidence is not null))
        {
            throw new ArgumentException(
                "The recognition result contains confidence that its processor does not declare.",
                nameof(pages));
        }

        if (!recognitionCapabilities.ReturnsAlignedPageVisuals &&
            pageSnapshot.Any(static page => page.AlignedVisual is not null))
        {
            throw new ArgumentException(
                "The recognition result contains aligned visuals that its processor does not declare.",
                nameof(pages));
        }

        var resourceSnapshot = OcrResultValidation.SnapshotResources(resources);
        OcrResultValidation.ValidatePageVisuals(
            pageSnapshot.Select(static page => page.AlignedVisual),
            resourceSnapshot);
        Pages = new ReadOnlyCollection<OcrRecognitionPage>(pageSnapshot);
        Resources = new ReadOnlyCollection<OcrDocumentResource>(resourceSnapshot);
        FullText = string.Join("\n\n", pageSnapshot.Select(static page => page.FullText));
        Confidence = OcrConfidenceStatistics.Create(
            pageSnapshot.SelectMany(static page => page.Regions).Select(static region => region.Confidence));
        RecognitionDuration = recognitionDuration;
    }

    /// <summary>Gets the processor that produced this result.</summary>
    public OcrProcessorDescriptor Processor { get; }

    /// <summary>Gets pages in source order.</summary>
    public IReadOnlyList<OcrRecognitionPage> Pages { get; }

    /// <summary>Gets safe binary resources whose bytes are excluded from JSON.</summary>
    public IReadOnlyList<OcrDocumentResource> Resources { get; }

    /// <summary>Gets plain text from every page.</summary>
    public string FullText { get; }

    /// <summary>Gets result-wide statistics over reported confidence values.</summary>
    public OcrConfidenceStatistics Confidence { get; }

    /// <summary>Gets connector-observed recognition duration.</summary>
    public TimeSpan RecognitionDuration { get; }
}
