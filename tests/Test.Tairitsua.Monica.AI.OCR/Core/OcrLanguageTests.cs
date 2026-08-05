using AwesomeAssertions;
using Tairitsua.Monica.AI.OCR.Models;

namespace Test.Tairitsua.Monica.AI.OCR.Core;

public sealed class OcrLanguageTests
{
    [Theory]
    [InlineData("zh-hans", "zh-Hans")]
    [InlineData("SR-latn", "sr-Latn")]
    [InlineData("en", "en")]
    public void ConstructorCanonicalizesBcp47Tag(string input, string expected)
    {
        new OcrLanguage(input).Tag.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not_a_language")]
    [InlineData("-")]
    public void ConstructorRejectsInvalidTag(string tag)
    {
        var act = () => new OcrLanguage(tag);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void CapabilitiesSeparateOutputCoverageFromSelectableHints()
    {
        var languages = new[] { new OcrLanguage("zh-Hans"), new OcrLanguage("en") };
        var capabilities = new OcrLanguageCapabilities(
            supportedOutputLanguages: languages,
            supportsAutomaticDetection: true);

        capabilities.SupportedOutputLanguages.Should().Equal(languages);
        capabilities.SelectableLanguageHints.Should().BeEmpty();
        capabilities.HintMode.Should().Be(OcrLanguageHintMode.Unavailable);
        capabilities.SupportsHint(null).Should().BeTrue();
        capabilities.SupportsHint(new OcrLanguage("en")).Should().BeFalse();
    }

    [Theory]
    [InlineData("en-US-u-ca-gregory", "en-US-u-ca-gregory")]
    [InlineData("sl-rozaj-biske-1994", "sl-rozaj-biske-1994")]
    [InlineData("x-ocr-private", "x-ocr-private")]
    public void ConstructorSupportsDeterministicBcp47Structure(string input, string expected)
    {
        new OcrLanguage(input).Tag.Should().Be(expected);
    }

    [Fact]
    public void CapabilitiesRequireAutomaticDetectionWhenHintIsOmitted()
    {
        var capabilities = new OcrLanguageCapabilities(
            supportsAutomaticDetection: false,
            hintMode: OcrLanguageHintMode.PerRequest,
            selectableLanguageHints: [new OcrLanguage("en")]);

        capabilities.SupportsHint(null).Should().BeFalse();
        capabilities.SupportsHint(new OcrLanguage("en")).Should().BeTrue();
    }

    [Fact]
    public void CapabilitiesRejectSelectableHintsWithoutAHintMode()
    {
        var act = () => new OcrLanguageCapabilities(
            selectableLanguageHints: [new OcrLanguage("en")]);

        act.Should().Throw<ArgumentException>();
    }
}
