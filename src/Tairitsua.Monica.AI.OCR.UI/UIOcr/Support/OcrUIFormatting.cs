using System.Globalization;
using Microsoft.Extensions.Localization;
using MudBlazor;
using Tairitsua.Monica.AI.OCR.UI.Localization;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

namespace Tairitsua.Monica.AI.OCR.UI.UIOcr.Support;

internal static class OcrUIFormatting
{
    internal static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB"];
        var value = (double)Math.Max(0, bytes);
        var unitIndex = 0;

        while (value >= 1024d && unitIndex < units.Length - 1)
        {
            value /= 1024d;
            unitIndex++;
        }

        var format = unitIndex == 0 ? "0" : "0.##";
        return $"{value.ToString(format, CultureInfo.CurrentCulture)} {units[unitIndex]}";
    }

    internal static string FormatPercentage(double? ratio) =>
        ratio is null ? "—" : ratio.Value.ToString("P1", CultureInfo.CurrentCulture);

    internal static string FormatWholePercentage(double ratio) =>
        ratio.ToString("P0", CultureInfo.CurrentCulture);

    internal static string FormatInteger(int value) =>
        value.ToString(CultureInfo.CurrentCulture);

    internal static string FormatInteger(long value) =>
        value.ToString("N0", CultureInfo.CurrentCulture);

    internal static string FormatLanguage(string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        try
        {
            return $"{CultureInfo.GetCultureInfo(tag).DisplayName} · {tag}";
        }
        catch (CultureNotFoundException)
        {
            return tag;
        }
    }

    internal static string FormatDuration(
        TimeSpan duration,
        IStringLocalizer<OcrUIResource> localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        if (duration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), duration, "Duration cannot be negative.");
        }

        if (duration.TotalMilliseconds < 1d)
        {
            return localizer["Metrics:DurationUnderOneMillisecond"];
        }

        var roundedMilliseconds = Math.Round(
            duration.TotalMilliseconds,
            MidpointRounding.AwayFromZero);
        if (roundedMilliseconds < 1000d)
        {
            return localizer[
                "Metrics:DurationMilliseconds",
                roundedMilliseconds.ToString("0", CultureInfo.CurrentCulture)];
        }

        var roundedSeconds = Math.Round(
            duration.TotalSeconds,
            1,
            MidpointRounding.AwayFromZero);
        if (roundedSeconds < 60d)
        {
            return localizer[
                "Metrics:DurationSeconds",
                roundedSeconds.ToString("0.0", CultureInfo.CurrentCulture)];
        }

        var roundedTotalSeconds = checked((long)Math.Round(
            duration.TotalSeconds,
            MidpointRounding.AwayFromZero));
        return localizer[
            "Metrics:DurationMinutes",
            (roundedTotalSeconds / 60).ToString("0", CultureInfo.CurrentCulture),
            (roundedTotalSeconds % 60).ToString("00", CultureInfo.CurrentCulture)];
    }

    internal static string FormatCoordinate(double value) =>
        value.ToString("0.##", CultureInfo.CurrentCulture);

    internal static string FormatPolygon(OcrReviewPolygon polygon) =>
        string.Join(
            ' ',
            polygon.Points.Select(static point =>
                FormattableString.Invariant($"{point.X:0.###},{point.Y:0.###}")));

    internal static string ResolveFeedback(
        OcrWorkbenchFeedback feedback,
        IStringLocalizer<OcrUIResource> localizer)
    {
        if (feedback.ResourceKey is null)
        {
            return string.Empty;
        }

        return feedback.Arguments.Length == 0
            ? localizer[feedback.ResourceKey]
            : localizer[feedback.ResourceKey, feedback.Arguments];
    }

    internal static Severity GetFeedbackSeverity(OcrWorkbenchFeedbackKind kind) => kind switch
    {
        OcrWorkbenchFeedbackKind.Success => Severity.Success,
        OcrWorkbenchFeedbackKind.Information or OcrWorkbenchFeedbackKind.Cancelled => Severity.Info,
        OcrWorkbenchFeedbackKind.Warning => Severity.Warning,
        OcrWorkbenchFeedbackKind.Error => Severity.Error,
        _ => Severity.Normal
    };

    internal static string GetElementIcon(OcrReviewElementKind kind) => kind switch
    {
        OcrReviewElementKind.Text => Icons.Material.Filled.Subject,
        OcrReviewElementKind.Table => Icons.Material.Filled.TableChart,
        OcrReviewElementKind.Formula => Icons.Material.Filled.Functions,
        OcrReviewElementKind.Chart => Icons.Material.Filled.InsertChart,
        OcrReviewElementKind.Seal => Icons.Material.Filled.Approval,
        OcrReviewElementKind.Image => Icons.Material.Filled.Image,
        OcrReviewElementKind.KeyValue => Icons.Material.Filled.Key,
        _ => Icons.Material.Filled.HelpOutline
    };

    internal static string GetElementLabel(
        OcrReviewElementKind kind,
        IStringLocalizer<OcrUIResource> localizer) => kind switch
    {
        OcrReviewElementKind.Text => localizer["Elements:Text"],
        OcrReviewElementKind.Table => localizer["Elements:Table"],
        OcrReviewElementKind.Formula => localizer["Elements:Formula"],
        OcrReviewElementKind.Chart => localizer["Elements:Chart"],
        OcrReviewElementKind.Seal => localizer["Elements:Seal"],
        OcrReviewElementKind.Image => localizer["Elements:Image"],
        OcrReviewElementKind.KeyValue => localizer["Elements:KeyValue"],
        _ => localizer["Elements:Unknown"]
    };

    internal static Color GetElementColor(OcrReviewElementKind kind) => kind switch
    {
        OcrReviewElementKind.Text => Color.Primary,
        OcrReviewElementKind.Table => Color.Info,
        OcrReviewElementKind.Formula => Color.Secondary,
        OcrReviewElementKind.Chart => Color.Success,
        OcrReviewElementKind.Seal => Color.Warning,
        OcrReviewElementKind.Image => Color.Tertiary,
        OcrReviewElementKind.KeyValue => Color.Info,
        _ => Color.Default
    };
}
