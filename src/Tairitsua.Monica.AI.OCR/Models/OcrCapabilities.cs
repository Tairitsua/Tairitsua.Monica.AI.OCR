using System.Collections.Frozen;
using System.Collections.ObjectModel;

namespace Tairitsua.Monica.AI.OCR.Models;

/// <summary>Identifies optional preprocessing operations a processor can apply.</summary>
[Flags]
public enum OcrPreprocessingFeatures
{
    /// <summary>No optional preprocessing is requested.</summary>
    None = 0,

    /// <summary>Classify and correct whole-document orientation.</summary>
    DocumentOrientationClassification = 1 << 0,

    /// <summary>Correct perspective or curved-page distortion.</summary>
    DocumentUnwarping = 1 << 1,

    /// <summary>Classify individual text-line orientation.</summary>
    TextLineOrientation = 1 << 2
}

/// <summary>Identifies structured content a document parser can return.</summary>
[Flags]
public enum DocumentParsingFeatures
{
    /// <summary>Use the processor's default feature set.</summary>
    None = 0,

    /// <summary>Ordered text and headings.</summary>
    Text = 1 << 0,

    /// <summary>Typed tables.</summary>
    Tables = 1 << 1,

    /// <summary>Mathematical formulas.</summary>
    Formulas = 1 << 2,

    /// <summary>Charts and chart data.</summary>
    Charts = 1 << 3,

    /// <summary>Seals and stamps.</summary>
    Seals = 1 << 4,

    /// <summary>Embedded images.</summary>
    Images = 1 << 5,

    /// <summary>Key-value structures.</summary>
    KeyValuePairs = 1 << 6,

    /// <summary>Every currently defined parsing feature.</summary>
    All = Text | Tables | Formulas | Charts | Seals | Images | KeyValuePairs
}

/// <summary>Identifies provider-generated document exports.</summary>
[Flags]
public enum DocumentExportFormats
{
    /// <summary>No provider-generated export is requested.</summary>
    None = 0,

    /// <summary>Markdown plus referenced assets.</summary>
    Markdown = 1 << 0,

    /// <summary>Office Open XML word-processing document.</summary>
    Docx = 1 << 1
}

/// <summary>Describes whether a language hint can be selected for each request.</summary>
public enum OcrLanguageHintMode
{
    /// <summary>The processor does not accept a language hint.</summary>
    Unavailable,

    /// <summary>The hint expresses document intent without selecting a different model.</summary>
    Advisory,

    /// <summary>The processor applies the selected language independently for each request.</summary>
    PerRequest
}

/// <summary>Describes language coverage separately from selectable request hints.</summary>
public sealed class OcrLanguageCapabilities
{
    private readonly FrozenSet<OcrLanguage> _selectableLanguageHintSet;

    /// <summary>Creates a validated language capability set.</summary>
    public OcrLanguageCapabilities(
        IEnumerable<OcrLanguage>? supportedOutputLanguages = null,
        bool supportsAutomaticDetection = true,
        OcrLanguageHintMode hintMode = OcrLanguageHintMode.Unavailable,
        IEnumerable<OcrLanguage>? selectableLanguageHints = null)
    {
        if (!Enum.IsDefined(hintMode))
        {
            throw new ArgumentOutOfRangeException(nameof(hintMode), hintMode, "The OCR language-hint mode is invalid.");
        }

        var outputLanguages = SnapshotLanguages(supportedOutputLanguages, nameof(supportedOutputLanguages));
        var hints = SnapshotLanguages(selectableLanguageHints, nameof(selectableLanguageHints));
        if ((hintMode == OcrLanguageHintMode.Unavailable) != (hints.Length == 0))
        {
            throw new ArgumentException(
                "Selectable language hints require an available hint mode, and unavailable hints must be empty.",
                nameof(selectableLanguageHints));
        }

        SupportedOutputLanguages = new ReadOnlyCollection<OcrLanguage>(outputLanguages);
        SelectableLanguageHints = new ReadOnlyCollection<OcrLanguage>(hints);
        _selectableLanguageHintSet = hints.ToFrozenSet();
        SupportsAutomaticDetection = supportsAutomaticDetection;
        HintMode = hintMode;
    }

    /// <summary>Gets languages the processor can emit, independently from request-time selection.</summary>
    public IReadOnlyList<OcrLanguage> SupportedOutputLanguages { get; }

    /// <summary>Gets language hints users may explicitly select.</summary>
    public IReadOnlyList<OcrLanguage> SelectableLanguageHints { get; }

    /// <summary>Gets whether the processor can detect language without an explicit hint.</summary>
    public bool SupportsAutomaticDetection { get; }

    /// <summary>Gets how request-time language hints are applied.</summary>
    public OcrLanguageHintMode HintMode { get; }

    /// <summary>Returns whether the processor accepts the supplied language hint.</summary>
    public bool SupportsHint(OcrLanguage? languageHint) =>
        languageHint is null
            ? SupportsAutomaticDetection
            : _selectableLanguageHintSet.Contains(languageHint);

    private static OcrLanguage[] SnapshotLanguages(
        IEnumerable<OcrLanguage>? languages,
        string parameterName)
    {
        var snapshot = languages?.ToArray() ?? [];
        if (snapshot.Any(static language => language is null) ||
            snapshot.Distinct().Count() != snapshot.Length)
        {
            throw new ArgumentException("OCR languages must be non-null and unique.", parameterName);
        }

        return snapshot;
    }
}

/// <summary>Describes execution progress and cancellation behavior.</summary>
public sealed record OcrExecutionCapabilities
{
    /// <summary>Creates validated execution capabilities.</summary>
    public OcrExecutionCapabilities(
        bool supportsCancellation,
        OcrProgressAccuracy analysisProgressAccuracy = OcrProgressAccuracy.Indeterminate,
        OcrProgressUnit? analysisProgressUnit = null,
        bool supportsEstimatedRemainingTime = false)
    {
        if (!Enum.IsDefined(analysisProgressAccuracy))
        {
            throw new ArgumentOutOfRangeException(
                nameof(analysisProgressAccuracy),
                analysisProgressAccuracy,
                "The OCR progress accuracy is invalid.");
        }

        if (analysisProgressUnit is { } unit && !Enum.IsDefined(unit))
        {
            throw new ArgumentOutOfRangeException(
                nameof(analysisProgressUnit),
                unit,
                "The OCR progress unit is invalid.");
        }

        if (analysisProgressAccuracy == OcrProgressAccuracy.Indeterminate && analysisProgressUnit is not null)
        {
            throw new ArgumentException(
                "Indeterminate analysis progress cannot declare a measurable unit.",
                nameof(analysisProgressUnit));
        }

        if (analysisProgressAccuracy != OcrProgressAccuracy.Indeterminate && analysisProgressUnit is null)
        {
            throw new ArgumentException(
                "Measured or estimated analysis progress must declare its unit.",
                nameof(analysisProgressUnit));
        }

        if (supportsEstimatedRemainingTime && analysisProgressUnit is null)
        {
            throw new ArgumentException(
                "Remaining-time estimates require a measurable analysis unit.",
                nameof(supportsEstimatedRemainingTime));
        }

        SupportsCancellation = supportsCancellation;
        AnalysisProgressAccuracy = analysisProgressAccuracy;
        AnalysisProgressUnit = analysisProgressUnit;
        SupportsEstimatedRemainingTime = supportsEstimatedRemainingTime;
    }

    /// <summary>Gets whether a running operation accepts cancellation.</summary>
    public bool SupportsCancellation { get; }

    /// <summary>Gets the declared accuracy of analysis progress.</summary>
    public OcrProgressAccuracy AnalysisProgressAccuracy { get; }

    /// <summary>Gets the unit used for analysis progress, when measurable.</summary>
    public OcrProgressUnit? AnalysisProgressUnit { get; }

    /// <summary>Gets whether current-job remaining time can be estimated.</summary>
    public bool SupportsEstimatedRemainingTime { get; }
}

/// <summary>Describes text-recognition inputs and outputs.</summary>
public sealed class OcrRecognitionCapabilities
{
    private readonly FrozenSet<OcrDocumentFormat> _supportedDocumentFormatSet;

    /// <summary>Creates validated recognition capabilities.</summary>
    public OcrRecognitionCapabilities(
        IEnumerable<OcrDocumentFormat> supportedDocumentFormats,
        OcrLanguageCapabilities languages,
        OcrPreprocessingFeatures supportedPreprocessing = OcrPreprocessingFeatures.None,
        bool returnsConfidence = true,
        bool returnsAlignedPageVisuals = false,
        bool supportsMinimumConfidenceFilter = false)
    {
        _supportedDocumentFormatSet = OcrCapabilityValidation.SnapshotFormats(supportedDocumentFormats);
        OcrCapabilityValidation.ValidateFlags(supportedPreprocessing, OcrPreprocessingFeatures.DocumentOrientationClassification |
            OcrPreprocessingFeatures.DocumentUnwarping | OcrPreprocessingFeatures.TextLineOrientation,
            nameof(supportedPreprocessing));
        Languages = languages ?? throw new ArgumentNullException(nameof(languages));
        SupportedDocumentFormats = _supportedDocumentFormatSet;
        SupportedPreprocessing = supportedPreprocessing;
        ReturnsConfidence = returnsConfidence;
        ReturnsAlignedPageVisuals = returnsAlignedPageVisuals;
        SupportsMinimumConfidenceFilter = supportsMinimumConfidenceFilter;
    }

    /// <summary>Gets accepted input formats.</summary>
    public IReadOnlySet<OcrDocumentFormat> SupportedDocumentFormats { get; }

    /// <summary>Gets output-language coverage and request-time hint support.</summary>
    public OcrLanguageCapabilities Languages { get; }

    /// <summary>Gets supported preprocessing operations.</summary>
    public OcrPreprocessingFeatures SupportedPreprocessing { get; }

    /// <summary>Gets whether recognized text can carry provider-reported confidence.</summary>
    public bool ReturnsConfidence { get; }

    /// <summary>Gets whether the processor can return page visuals aligned with its geometry.</summary>
    public bool ReturnsAlignedPageVisuals { get; }

    /// <summary>
    /// Gets whether requests may filter elements that carry provider-reported confidence.
    /// Elements without a reported confidence remain in the result.
    /// </summary>
    public bool SupportsMinimumConfidenceFilter { get; }

    /// <summary>Returns whether a recognition request is supported.</summary>
    public bool Supports(OcrRecognitionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _supportedDocumentFormatSet.Contains(request.Document.Format) &&
               Languages.SupportsHint(request.Options.LanguageHint) &&
               (request.Options.Preprocessing & ~SupportedPreprocessing) == 0 &&
               (request.Options.MinimumConfidence is null || SupportsMinimumConfidenceFilter);
    }
}

/// <summary>Describes structured-document parsing inputs and outputs.</summary>
public sealed class DocumentParsingCapabilities
{
    private readonly FrozenSet<OcrDocumentFormat> _supportedDocumentFormatSet;

    /// <summary>Creates validated parsing capabilities.</summary>
    public DocumentParsingCapabilities(
        IEnumerable<OcrDocumentFormat> supportedDocumentFormats,
        OcrLanguageCapabilities languages,
        DocumentParsingFeatures supportedFeatures,
        OcrPreprocessingFeatures supportedPreprocessing = OcrPreprocessingFeatures.None,
        DocumentExportFormats supportedExports = DocumentExportFormats.None,
        bool returnsConfidence = false,
        bool returnsAlignedPageVisuals = false,
        bool supportsMinimumConfidenceFilter = false)
    {
        _supportedDocumentFormatSet = OcrCapabilityValidation.SnapshotFormats(supportedDocumentFormats);
        OcrCapabilityValidation.ValidateFlags(supportedFeatures, DocumentParsingFeatures.All, nameof(supportedFeatures));
        if (supportedFeatures == DocumentParsingFeatures.None)
        {
            throw new ArgumentException("A document parser must support at least one parsing feature.", nameof(supportedFeatures));
        }

        OcrCapabilityValidation.ValidateFlags(supportedPreprocessing, OcrPreprocessingFeatures.DocumentOrientationClassification |
            OcrPreprocessingFeatures.DocumentUnwarping | OcrPreprocessingFeatures.TextLineOrientation,
            nameof(supportedPreprocessing));
        OcrCapabilityValidation.ValidateFlags(
            supportedExports,
            DocumentExportFormats.Markdown | DocumentExportFormats.Docx,
            nameof(supportedExports));
        Languages = languages ?? throw new ArgumentNullException(nameof(languages));
        SupportedDocumentFormats = _supportedDocumentFormatSet;
        SupportedFeatures = supportedFeatures;
        SupportedPreprocessing = supportedPreprocessing;
        SupportedExports = supportedExports;
        ReturnsConfidence = returnsConfidence;
        ReturnsAlignedPageVisuals = returnsAlignedPageVisuals;
        SupportsMinimumConfidenceFilter = supportsMinimumConfidenceFilter;
    }

    /// <summary>Gets accepted input formats.</summary>
    public IReadOnlySet<OcrDocumentFormat> SupportedDocumentFormats { get; }

    /// <summary>Gets output-language coverage and request-time hint support.</summary>
    public OcrLanguageCapabilities Languages { get; }

    /// <summary>Gets typed structures the parser can return.</summary>
    public DocumentParsingFeatures SupportedFeatures { get; }

    /// <summary>Gets supported preprocessing operations.</summary>
    public OcrPreprocessingFeatures SupportedPreprocessing { get; }

    /// <summary>Gets provider-generated export formats.</summary>
    public DocumentExportFormats SupportedExports { get; }

    /// <summary>Gets whether blocks can carry provider-reported confidence.</summary>
    public bool ReturnsConfidence { get; }

    /// <summary>Gets whether the parser can return page visuals aligned with its geometry.</summary>
    public bool ReturnsAlignedPageVisuals { get; }

    /// <summary>
    /// Gets whether requests may filter blocks that carry provider-reported confidence.
    /// Blocks without a reported confidence remain in the result.
    /// </summary>
    public bool SupportsMinimumConfidenceFilter { get; }

    /// <summary>Returns whether a parsing request is supported.</summary>
    public bool Supports(DocumentParsingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _supportedDocumentFormatSet.Contains(request.Document.Format) &&
               Languages.SupportsHint(request.Options.LanguageHint) &&
               (request.Options.Preprocessing & ~SupportedPreprocessing) == 0 &&
               (request.Options.RequestedFeatures & ~SupportedFeatures) == 0 &&
               (request.Options.RequestedExports & ~SupportedExports) == 0 &&
               (request.Options.MinimumConfidence is null || SupportsMinimumConfidenceFilter);
    }
}

/// <summary>Collects operation-specific capabilities for one processor.</summary>
public sealed class OcrProcessorCapabilities
{
    /// <summary>Creates a validated processor capability set.</summary>
    public OcrProcessorCapabilities(
        OcrExecutionCapabilities execution,
        OcrRecognitionCapabilities? recognition = null,
        DocumentParsingCapabilities? documentParsing = null)
    {
        if (recognition is null && documentParsing is null)
        {
            throw new ArgumentException("An OCR processor must implement recognition, document parsing, or both.");
        }

        Execution = execution ?? throw new ArgumentNullException(nameof(execution));
        Recognition = recognition;
        DocumentParsing = documentParsing;
    }

    /// <summary>Gets progress and cancellation behavior.</summary>
    public OcrExecutionCapabilities Execution { get; }

    /// <summary>Gets recognition capabilities, or null when recognition is unsupported.</summary>
    public OcrRecognitionCapabilities? Recognition { get; }

    /// <summary>Gets document-parsing capabilities, or null when parsing is unsupported.</summary>
    public DocumentParsingCapabilities? DocumentParsing { get; }
}

internal static class OcrCapabilityValidation
{
    internal static FrozenSet<OcrDocumentFormat> SnapshotFormats(
        IEnumerable<OcrDocumentFormat> supportedDocumentFormats)
    {
        ArgumentNullException.ThrowIfNull(supportedDocumentFormats);
        var formats = supportedDocumentFormats.ToFrozenSet();
        if (formats.Count == 0 || formats.Any(static format => !Enum.IsDefined(format)))
        {
            throw new ArgumentException(
                "An OCR processor must declare at least one valid document format.",
                nameof(supportedDocumentFormats));
        }

        return formats;
    }

    internal static void ValidateFlags<TEnum>(TEnum value, TEnum allowed, string parameterName)
        where TEnum : struct, Enum
    {
        var rawValue = Convert.ToUInt64(value, System.Globalization.CultureInfo.InvariantCulture);
        var rawAllowed = Convert.ToUInt64(allowed, System.Globalization.CultureInfo.InvariantCulture);
        if ((rawValue & ~rawAllowed) != 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, value, "The value contains unsupported flags.");
        }
    }
}
