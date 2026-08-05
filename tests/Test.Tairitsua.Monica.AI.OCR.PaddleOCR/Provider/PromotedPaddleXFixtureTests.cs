using System.Text.Json;
using AwesomeAssertions;

namespace Test.Tairitsua.Monica.AI.OCR.PaddleOCR.Provider;

public sealed class PromotedPaddleXFixtureTests
{
    private const string PaddleXCommit = "e0068ce0bfe75b2992e5b38d06a0393c70f887f7";
    private const string PaddleOcrCommit = "b03f46425e8ff4442b268ce449e3eef758146cd4";
    private const string DetachedBinaryPlaceholder = "AA==";
    private static readonly string[] ExactFixtureNames =
    [
        "paddlex-3.7.0-live-pp-ocrv6.json",
        "paddlex-3.7.0-live-pp-structure-v3.json",
        "paddlex-3.7.0-live-paddleocr-vl-1.6.json"
    ];
    private static readonly string FixtureDirectory =
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "Exact");

    public static TheoryData<string, string, string> ExactFixtures => new()
    {
        {
            "paddlex-3.7.0-live-pp-ocrv6.json",
            "paddle.pp-ocrv6",
            "recognition"
        },
        {
            "paddlex-3.7.0-live-pp-structure-v3.json",
            "paddle.pp-structure-v3",
            "documentParsing"
        },
        {
            "paddlex-3.7.0-live-paddleocr-vl-1.6.json",
            "paddle.paddleocr-vl-1.6",
            "documentParsing"
        }
    };

    [Fact]
    public void ExactFixtureSetContainsEveryProcessorAndNoUnverifiedJson()
    {
        Directory.Exists(FixtureDirectory).Should().BeTrue(
            "the exact live PaddleX fixtures must be promoted before provider tests run");
        var actual = Directory.GetFiles(FixtureDirectory, "*.json")
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var expected = ExactFixtureNames
            .Order(StringComparer.Ordinal)
            .ToArray();

        actual.Should().Equal(expected);
    }

    [Theory]
    [MemberData(nameof(ExactFixtures))]
    public void ExactFixtureRetainsProviderShapeProvenanceBinaryEvidenceAndMapperProof(
        string fileName,
        string processorId,
        string operation)
    {
        using var document = JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(FixtureDirectory, fileName)));
        var fixture = document.RootElement;

        fixture.GetProperty("schemaVersion").GetInt32().Should().Be(1);
        fixture.GetProperty("fixtureKind").GetString().Should().Be("paddlex-live-gateway-result");
        fixture.GetProperty("processorId").GetString().Should().Be(processorId);
        var provider = fixture.GetProperty("provider");
        provider.GetProperty("paddleXVersion").GetString().Should().Be("3.7.0");
        provider.GetProperty("paddleOcrVersion").GetString().Should().Be("3.7.0");
        provider.GetProperty("paddleXCommit").GetString().Should().Be(PaddleXCommit);
        provider.GetProperty("paddleOcrCommit").GetString().Should().Be(PaddleOcrCommit);

        var result = fixture.GetProperty("gatewayResult");
        result.GetProperty("processorId").GetString().Should().Be(processorId);
        result.GetProperty("providerVersion").GetString().Should().Be("3.7.0");
        var pages = result.GetProperty("pages");
        pages.GetArrayLength().Should().BeGreaterThan(0);
        for (var pageIndex = 0; pageIndex < pages.GetArrayLength(); pageIndex++)
        {
            var page = pages[pageIndex];
            page.GetProperty("pageNumber").GetInt32().Should().Be(pageIndex + 1);
            var providerResult = page.GetProperty("providerResult");
            if (processorId == "paddle.pp-ocrv6")
            {
                var texts = providerResult.GetProperty("rec_texts");
                texts.GetArrayLength().Should().BeGreaterThan(0);
                providerResult.GetProperty("rec_scores").GetArrayLength().Should().Be(texts.GetArrayLength());
                providerResult.GetProperty("rec_polys").GetArrayLength().Should().Be(texts.GetArrayLength());
            }
            else
            {
                providerResult.GetProperty("parsing_res_list").GetArrayLength().Should().BeGreaterThan(0);
            }
        }

        var proof = fixture.GetProperty("mapperProof");
        proof.GetProperty("processorId").GetString().Should().Be(processorId);
        proof.GetProperty("providerVersion").GetString().Should().Be("3.7.0");
        proof.GetProperty("operation").GetString().Should().Be(operation);
        proof.GetProperty("pageCount").GetInt32().Should().Be(pages.GetArrayLength());
        proof.GetProperty("expectedPages").GetInt32().Should().Be(pages.GetArrayLength());
        proof.GetProperty("elementCount").GetInt32().Should().BeGreaterThan(0);
        proof.GetProperty("polygonVertexCount").GetInt32().Should().BeGreaterThanOrEqualTo(3);
        proof.GetProperty("alignedPageCount").GetInt32().Should().Be(pages.GetArrayLength());
        proof.GetProperty("resourceCount").GetInt32().Should().BeGreaterThan(0);
        proof.GetProperty("resourceBytes").GetInt32().Should().BeGreaterThan(0);
        var confidenceCount = proof.GetProperty("reportedConfidenceCount").GetInt32();
        confidenceCount.Should().BeGreaterThanOrEqualTo(0);
        confidenceCount.Should().BeLessThanOrEqualTo(proof.GetProperty("elementCount").GetInt32());
        if (processorId == "paddle.paddleocr-vl-1.6")
        {
            confidenceCount.Should().Be(0, "VL output must not receive synthesized confidence");
        }
        else if (processorId == "paddle.pp-ocrv6")
        {
            confidenceCount.Should().BeGreaterThan(0, "PP-OCRv6 reports confidence for recognized regions");
        }

        var binaryEvidence = fixture.GetProperty("binaryPayloads");
        binaryEvidence.GetArrayLength().Should().BeGreaterThanOrEqualTo(pages.GetArrayLength());
        var pointers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var evidence in binaryEvidence.EnumerateArray())
        {
            var pointer = evidence.GetProperty("jsonPointer").GetString();
            pointer.Should().NotBeNullOrWhiteSpace();
            pointers.Add(pointer!).Should().BeTrue("binary evidence pointers must be unique");
            evidence.GetProperty("decodedBytes").GetInt64().Should().BeGreaterThan(0);
            evidence.GetProperty("sha256").GetString().Should().MatchRegex("^[0-9a-f]{64}$");
            ResolveJsonPointer(result, pointer!).GetString().Should().Be(DetachedBinaryPlaceholder);
        }

        var provenance = fixture.GetProperty("provenance");
        provenance.GetProperty("modelProvenanceLockSha256").GetString()
            .Should().MatchRegex("^[0-9a-f]{64}$");
        provenance.GetProperty("mapperProofCaptureSha256").GetString()
            .Should().MatchRegex("^[0-9a-f]{64}$");
        provenance.GetProperty("mapperProofCanonicalSha256").GetString()
            .Should().MatchRegex("^[0-9a-f]{64}$");
        provenance.GetProperty("gatewayCapture").GetProperty("rawResultSha256").GetString()
            .Should().MatchRegex("^[0-9a-f]{64}$");
    }

    private static JsonElement ResolveJsonPointer(JsonElement root, string pointer)
    {
        var current = root;
        foreach (var rawPart in pointer.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = rawPart.Replace("~1", "/", StringComparison.Ordinal)
                .Replace("~0", "~", StringComparison.Ordinal);
            current = current.ValueKind == JsonValueKind.Array
                ? current[int.Parse(part, System.Globalization.CultureInfo.InvariantCulture)]
                : current.GetProperty(part);
        }

        return current;
    }
}
