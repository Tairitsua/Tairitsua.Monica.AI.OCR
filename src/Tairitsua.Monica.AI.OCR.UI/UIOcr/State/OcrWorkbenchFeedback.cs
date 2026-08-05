namespace Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

internal enum OcrWorkbenchFeedbackKind
{
    None,
    Success,
    Information,
    Warning,
    Error,
    Cancelled
}

internal readonly record struct OcrWorkbenchFeedback(
    OcrWorkbenchFeedbackKind Kind,
    string? ResourceKey = null,
    params object[] Arguments)
{
    internal static OcrWorkbenchFeedback None => new(OcrWorkbenchFeedbackKind.None);
}
