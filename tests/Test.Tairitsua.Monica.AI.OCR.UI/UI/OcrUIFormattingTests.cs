using AwesomeAssertions;
using Microsoft.Extensions.Localization;
using Tairitsua.Monica.AI.OCR.UI.Localization;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.Support;

namespace Test.Tairitsua.Monica.AI.OCR.UI;

public sealed class OcrUIFormattingTests
{
    [Fact]
    public void FormatDurationUsesLocalizedSubMillisecondValue()
    {
        OcrUIFormatting.FormatDuration(TimeSpan.Zero, new StubStringLocalizer()).Should()
            .Be("under-one-millisecond");
    }

    [Fact]
    public void FormatLanguageIncludesFriendlyNameAndCanonicalTag()
    {
        var formatted = OcrUIFormatting.FormatLanguage("zh-Hans");

        formatted.Should().Contain("zh-Hans");
        formatted.Should().Contain("·");
    }

    [Fact]
    public void FormatDurationPromotesRoundedMillisecondsToSeconds()
    {
        OcrUIFormatting.FormatDuration(TimeSpan.FromMilliseconds(999.6), new StubStringLocalizer()).Should()
            .Be("Metrics:DurationSeconds");
    }

    [Fact]
    public void FormatDurationPromotesRoundedSecondsToMinutes()
    {
        OcrUIFormatting.FormatDuration(TimeSpan.FromSeconds(59.999), new StubStringLocalizer()).Should()
            .Be("Metrics:DurationMinutes");
    }

    private sealed class StubStringLocalizer : IStringLocalizer<OcrUIResource>
    {
        public LocalizedString this[string name] => new(
            name,
            name == "Metrics:DurationUnderOneMillisecond" ? "under-one-millisecond" : name);

        public LocalizedString this[string name, params object[] arguments] => new(name, name);

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }
}
