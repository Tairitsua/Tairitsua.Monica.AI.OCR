using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Facades;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.State;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.Support;

namespace Test.Tairitsua.Monica.AI.OCR.UI;

public sealed class OcrWorkbenchGatewayTests
{
    [Theory]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("image/webp", true)]
    [InlineData("image/svg+xml", false)]
    public async Task OnlyBrowserSafeRasterResourcesBecomeRenderableVisuals(
        string mediaType,
        bool shouldRender)
    {
        var processor = new VisualRecognizer(mediaType);
        var gateway = CreateGateway(processor);

        var result = await gateway.ExecuteAsync(
            Request(processor.Descriptor.Id),
            new NullProgress(),
            TestContext.Current.CancellationToken);

        (result.Pages[0].Visual is not null).Should().Be(shouldRender);
        result.CanonicalJson.Should().NotContain(Convert.ToBase64String(processor.GetResourceBytes()));
    }

    [Fact]
    public async Task OversizedRasterIsNotMaterializedIntoTheBrowserView()
    {
        var processor = new VisualRecognizer("image/png", new byte[(8 * 1024 * 1024) + 1]);

        var result = await CreateGateway(processor).ExecuteAsync(
            Request(processor.Descriptor.Id),
            new NullProgress(),
            TestContext.Current.CancellationToken);

        result.Pages[0].Visual.Should().BeNull();
    }

    [Fact]
    public async Task AlignedPngWithMismatchedIntrinsicDimensionsIsNotRendered()
    {
        var processor = new VisualRecognizer(
            "image/png",
            CreatePngHeader(width: 2, height: 1));

        var result = await CreateGateway(processor).ExecuteAsync(
            Request(processor.Descriptor.Id),
            new NullProgress(),
            TestContext.Current.CancellationToken);

        result.Pages[0].Visual.Should().BeNull();
    }

    [Fact]
    public async Task ExtractedRasterBeyondRenderableDimensionLimitIsNotRendered()
    {
        var processor = new ExportingParser(CreatePngHeader(
            OcrResultLimits.MaximumRasterDimension + 1,
            1));

        var result = await CreateGateway(processor).ExecuteAsync(
            Request(processor.Descriptor.Id) with { Mode = OcrWorkbenchMode.DocumentParsing },
            new NullProgress(),
            TestContext.Current.CancellationToken);

        result.Pages[0].Elements.Should().ContainSingle();
        result.Pages[0].Elements[0].Resource.Should().BeNull();
    }

    [Theory]
    [InlineData("image/png")]
    [InlineData("image/jpeg")]
    [InlineData("image/webp")]
    public async Task MalformedRasterPayloadIsNotRenderedDespiteAllowedMediaType(string mediaType)
    {
        var processor = new VisualRecognizer(mediaType, "not-an-image"u8.ToArray());

        var result = await CreateGateway(processor).ExecuteAsync(
            Request(processor.Descriptor.Id),
            new NullProgress(),
            TestContext.Current.CancellationToken);

        result.Pages[0].Visual.Should().BeNull();
    }

    [Fact]
    public void ProcessorChoiceKeepsLanguageCoverageSeparateFromSelectableHints()
    {
        var processor = new VisualRecognizer("image/png");

        var choice = CreateGateway(processor).Processors.Should().ContainSingle().Subject;

        choice.Recognition.Should().NotBeNull();
        choice.Recognition!.SupportsLanguageSelection.Should().BeFalse();
        choice.Recognition.SupportedLanguages.Should().BeEmpty();
        choice.Recognition.SupportedOutputLanguages.Should().Equal("en", "zh-Hans");
        choice.Recognition.SupportsAutomaticLanguageDetection.Should().BeTrue();
        choice.Recognition.ReturnsConfidence.Should().BeTrue();
        choice.Recognition.SupportsMinimumConfidenceFilter.Should().BeFalse();
        choice.SupportsCancellation.Should().BeTrue();
        choice.AnalysisProgressAccuracy.Should().Be(OcrWorkbenchProgressAccuracy.Measured);
    }

    [Fact]
    public async Task StructuredLimitMetadataSurvivesTheFacadeBoundary()
    {
        var violation = new OcrLimitViolation(OcrLimitKind.PagePixels, 50_000_000, 60_000_000);
        var processor = new VisualRecognizer(
            "image/png",
            failure: new OcrException(
                OcrErrorCode.PayloadTooLarge,
                "The decoded page is too large.",
                violation));
        var gateway = CreateGateway(processor);

        Func<Task> act = async () => await gateway.ExecuteAsync(
            Request(processor.Descriptor.Id),
            new NullProgress(),
            TestContext.Current.CancellationToken);

        var assertion = await act.Should().ThrowAsync<OcrWorkbenchGatewayException>();
        assertion.Which.ResourceKey.Should().Be("Messages:ProcessorLimitExceeded");
        assertion.Which.LimitViolation.Should().Be(violation);
    }

    [Fact]
    public async Task MinimumConfidenceIsSentOnlyWhenTheProcessorSupportsRequestFiltering()
    {
        var unsupported = new VisualRecognizer("image/png");
        var supported = new VisualRecognizer("image/png", supportsMinimumConfidenceFilter: true);

        await CreateGateway(unsupported).ExecuteAsync(
            Request(unsupported.Descriptor.Id) with { MinimumConfidence = 0.75d },
            new NullProgress(),
            TestContext.Current.CancellationToken);
        await CreateGateway(supported).ExecuteAsync(
            Request(supported.Descriptor.Id) with { MinimumConfidence = 0.75d },
            new NullProgress(),
            TestContext.Current.CancellationToken);

        unsupported.LastRequest.Should().NotBeNull();
        unsupported.LastRequest!.Options.MinimumConfidence.Should().BeNull();
        supported.LastRequest.Should().NotBeNull();
        var minimumConfidence = supported.LastRequest!.Options.MinimumConfidence;
        minimumConfidence.Should().NotBeNull();
        if (!minimumConfidence.HasValue)
        {
            throw new InvalidOperationException("The supported request should carry a minimum confidence.");
        }

        minimumConfidence.Value.Ratio.Should().Be(0.75d);
    }

    [Theory]
    [InlineData("CON.jpg", "_CON.ocr.json", "_CON.txt")]
    [InlineData("invoice:2026?.jpg", "invoice_2026_.ocr.json", "invoice_2026_.txt")]
    public async Task ExportNamesArePortableAndPreserveTheirExtensions(
        string sourceFileName,
        string expectedJsonName,
        string expectedTextName)
    {
        var processor = new VisualRecognizer("image/png");
        var request = Request(processor.Descriptor.Id) with
        {
            Document = Request(processor.Descriptor.Id).Document with { FileName = sourceFileName }
        };

        var result = await CreateGateway(processor).ExecuteAsync(
            request,
            new NullProgress(),
            TestContext.Current.CancellationToken);

        result.Exports.Select(static export => export.FileName).Should().Equal(
            expectedJsonName,
            expectedTextName);
        result.Exports.Should().OnlyContain(static export =>
            OcrPortableFileName.IsSafeLeafName(export.FileName));
    }

    [Fact]
    public async Task EmptyRecognitionStillProvidesAnEmptyUtf8TextExport()
    {
        var processor = new VisualRecognizer("image/png", returnsEmptyPage: true);

        var result = await CreateGateway(processor).ExecuteAsync(
            Request(processor.Descriptor.Id),
            new NullProgress(),
            TestContext.Current.CancellationToken);

        result.PlainText.Should().BeEmpty();
        var textExport = result.Exports
            .Should().ContainSingle(static export => export.Kind == OcrExportKind.PlainText)
            .Subject;
        textExport.MediaType.Should().Be("text/plain; charset=utf-8");
        textExport.Content.Should().BeEmpty();
    }

    [Fact]
    public async Task MarkdownArchivePreservesPortableLinksAndEveryDocxHasAStableExportIdentity()
    {
        var processor = new ExportingParser();
        var request = Request(processor.Descriptor.Id) with
        {
            Mode = OcrWorkbenchMode.DocumentParsing,
            ParsingFeatures = DocumentParsingFeatures.Images,
            ParsingExports = DocumentExportFormats.Markdown | DocumentExportFormats.Docx
        };

        var result = await CreateGateway(processor).ExecuteAsync(
            request,
            new NullProgress(),
            TestContext.Current.CancellationToken);

        processor.LastRequest.Should().NotBeNull();
        processor.LastRequest!.Options.RequestedFeatures.Should().Be(DocumentParsingFeatures.Images);
        processor.LastRequest.Options.RequestedExports.Should().Be(
            DocumentExportFormats.Markdown | DocumentExportFormats.Docx);

        var markdownExport = result.Exports
            .Should().ContainSingle(static export => export.Kind == OcrExportKind.MarkdownArchive)
            .Subject;
        using var archiveStream = new MemoryStream(markdownExport.Content, writable: false);
        using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read);
        archive.Entries.Select(static entry => entry.FullName).Should().BeEquivalentTo(
            "document.md",
            "assets/page-1-image.png",
            "assets/page-2-image.png");
        using var markdownReader = new StreamReader(
            archive.GetEntry("document.md")!.Open(),
            Encoding.UTF8);
        var archivedMarkdown = markdownReader.ReadToEnd();
        archivedMarkdown.Should().Be(ExportingParser.Markdown);
        archivedMarkdown.Should().Contain("assets/page-1-image.png");
        archivedMarkdown.Should().Contain("assets/page-2-image.png");
        archive.GetEntry("assets/page-1-image.png").Should().NotBeNull();
        archive.GetEntry("assets/page-2-image.png").Should().NotBeNull();

        var docxExports = result.Exports
            .Where(static export => export.Kind == OcrExportKind.Docx)
            .ToArray();
        docxExports.Should().HaveCount(2);
        docxExports.Select(static export => export.Id).Should().OnlyHaveUniqueItems();
        docxExports.Select(static export => export.Id).Should().BeEquivalentTo(
            "docx:page-1-docx",
            "docx:page-2-docx");
        docxExports.Select(static export => export.FileName).Should().BeEquivalentTo(
            "page-1.docx",
            "page-2.docx");
    }

    [Fact]
    public async Task MalformedExtractedImageIsNeverConvertedIntoADataUrl()
    {
        var processor = new ExportingParser("not-a-png"u8.ToArray());

        var result = await CreateGateway(processor).ExecuteAsync(
            Request(processor.Descriptor.Id) with { Mode = OcrWorkbenchMode.DocumentParsing },
            new NullProgress(),
            TestContext.Current.CancellationToken);

        result.Pages[0].Elements.Should().ContainSingle();
        result.Pages[0].Elements[0].Resource.Should().BeNull();
    }

    [Fact]
    public async Task SharedRasterPreviewIsEncodedOnceAndReusedAcrossBlocks()
    {
        var processor = new StructuredParser();

        var result = await CreateGateway(processor).ExecuteAsync(
            Request(processor.Descriptor.Id) with { Mode = OcrWorkbenchMode.DocumentParsing },
            new NullProgress(),
            TestContext.Current.CancellationToken);

        var imageResources = result.Pages[0].Elements
            .Where(static element => element.Kind == OcrReviewElementKind.Image)
            .Select(static element => element.Resource)
            .ToArray();
        imageResources.Should().HaveCount(2);
        imageResources.All(static resource => resource is not null).Should().BeTrue();
        imageResources[0].Should().BeSameAs(imageResources[1]);
        imageResources[0]!.DataUrl.Should().StartWith("data:image/png;base64,");
    }

    [Fact]
    public async Task SparseTablePreservesDeclaredCoordinatesSpansAndColumnCount()
    {
        var processor = new StructuredParser();

        var result = await CreateGateway(processor).ExecuteAsync(
            Request(processor.Descriptor.Id) with { Mode = OcrWorkbenchMode.DocumentParsing },
            new NullProgress(),
            TestContext.Current.CancellationToken);

        var table = result.Pages[0].Elements
            .Should().ContainSingle(static element => element.Kind == OcrReviewElementKind.Table)
            .Subject.Table!;
        table.ColumnCount.Should().Be(4);
        table.Rows.Select(static row => row.Row).Should().Equal(0, 1, 2);
        table.Rows[0].Cells.Should().ContainSingle(static cell =>
            !cell.IsPlaceholder &&
            cell.Row == 0 &&
            cell.Column == 1 &&
            cell.ColumnSpan == 2);
        table.Rows[0].Cells.Should().Contain(static cell => cell.IsPlaceholder && cell.Column == 0);
        table.Rows[1].Cells.Should().ContainSingle(static cell =>
            !cell.IsPlaceholder &&
            cell.Column == 0 &&
            cell.RowSpan == 2);
        table.Rows[2].Cells.Should().NotContain(static cell => cell.Column == 0);
        table.Rows[2].Cells.Should().Contain(static cell => cell.IsPlaceholder && cell.Column == 1);
        table.Rows[2].Cells.Should().ContainSingle(static cell =>
            !cell.IsPlaceholder && cell.Column == 3 && cell.Text == "tail");
    }

    [Fact]
    public async Task ParserTextViewIsDerivedFromTypedBlocksWithoutMarkdownExport()
    {
        var processor = new StructuredParser();

        var result = await CreateGateway(processor).ExecuteAsync(
            Request(processor.Descriptor.Id) with { Mode = OcrWorkbenchMode.DocumentParsing },
            new NullProgress(),
            TestContext.Current.CancellationToken);

        result.Markdown.Should().BeNull();
        result.PlainText.Should().NotBeNull();
        result.PlainText.Should().Contain("heading");
        result.PlainText.Should().Contain("row header\tvalue");
        result.PlainText.Should().Contain("tail");
    }

    private static OcrWorkbenchGateway CreateGateway(IOcrProcessor processor)
    {
        var catalog = new TestCatalog(processor);
        var services = new TestOcrServices(catalog);
        return new OcrWorkbenchGateway(
            catalog,
            new OcrRecognitionFacade(
                services,
                NullLogger<OcrRecognitionFacade>.Instance),
            new DocumentParsingFacade(
                services,
                NullLogger<DocumentParsingFacade>.Instance));
    }

    private static OcrWorkbenchRequest Request(string processorId) => new(
        processorId,
        OcrWorkbenchMode.Recognition,
        new OcrWorkbenchDocument(
            "source.jpg",
            "image/jpeg",
            ".jpg",
            [0xff, 0xd8, 0xff],
            "data:image/jpeg;base64,/9j/"),
        MinimumConfidence: null,
        Language: null,
        UseDocumentOrientation: false,
        UseDocumentUnwarping: false,
        UseTextLineOrientation: false,
        ParsingFeatures: DocumentParsingFeatures.None,
        ParsingExports: DocumentExportFormats.None);

    private sealed class VisualRecognizer : IOcrRecognizer
    {
        private readonly string _mediaType;
        private readonly byte[] _resourceBytes;
        private readonly OcrRasterSize _rasterSize;
        private readonly bool _returnsEmptyPage;
        private readonly OcrException? _failure;

        public VisualRecognizer(
            string mediaType,
            byte[]? resourceBytes = null,
            bool supportsMinimumConfidenceFilter = false,
            OcrRasterSize? rasterSize = null,
            bool returnsEmptyPage = false,
            OcrException? failure = null)
        {
            _mediaType = mediaType;
            _resourceBytes = resourceBytes ?? CreateRaster(mediaType);
            _rasterSize = rasterSize ?? new OcrRasterSize(1, 1);
            _returnsEmptyPage = returnsEmptyPage;
            _failure = failure;
            Descriptor = new OcrProcessorDescriptor(
                "test.visual",
                "Visual recognizer",
                new OcrProcessorCapabilities(
                    new OcrExecutionCapabilities(
                        supportsCancellation: true,
                        OcrProgressAccuracy.Measured,
                        OcrProgressUnit.Pages,
                        supportsEstimatedRemainingTime: true),
                    recognition: new OcrRecognitionCapabilities(
                        [OcrDocumentFormat.Jpeg],
                        new OcrLanguageCapabilities(
                            [new OcrLanguage("en"), new OcrLanguage("zh-Hans")],
                            supportsAutomaticDetection: true),
                        returnsConfidence: true,
                        returnsAlignedPageVisuals: true,
                        supportsMinimumConfidenceFilter: supportsMinimumConfidenceFilter)),
                version: "1.0");
        }

        public OcrProcessorDescriptor Descriptor { get; }

        internal OcrRecognitionRequest? LastRequest { get; private set; }

        internal byte[] GetResourceBytes() => (byte[])_resourceBytes.Clone();

        public Task<OcrRecognitionResult> RecognizeAsync(
            OcrRecognitionRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (_failure is not null)
            {
                throw _failure;
            }

            LastRequest = request;
            var extent = _rasterSize;
            var resource = new OcrDocumentResource(
                "page-1",
                "page-1.resource",
                _mediaType,
                OcrResourceKind.PageVisual,
                _resourceBytes);
            var polygon = new OcrPolygon([
                new OcrPoint(0.1, 0.1),
                new OcrPoint(0.8, 0.1),
                new OcrPoint(0.8, 0.8),
                new OcrPoint(0.1, 0.8)
            ]);
            var page = new OcrRecognitionPage(
                1,
                extent,
                OcrCoordinateSpace.ProcessorAligned(extent),
                _returnsEmptyPage
                    ? []
                    : [new OcrTextRegion("region-1", "recognized", polygon, OcrConfidence.FromRatio(0.9d))],
                new OcrPageVisual(resource.Id, extent));
            return Task.FromResult(new OcrRecognitionResult(
                Descriptor,
                [page],
                TimeSpan.FromMilliseconds(25),
                [resource]));
        }

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(Descriptor, true, null, TimeSpan.Zero));
    }

    private sealed class ExportingParser : IDocumentParser
    {
        internal const string Markdown =
            "# Parsed document\n\n![Page one](assets/page-1-image.png)\n\n" +
            "![Page two](assets/page-2-image.png)";

        private readonly byte[] _firstImageContent;

        public ExportingParser(byte[]? firstImageContent = null)
        {
            _firstImageContent = firstImageContent ?? CreatePngHeader(1, 1);
            Descriptor = new OcrProcessorDescriptor(
                "test.exporting-parser",
                "Exporting parser",
                new OcrProcessorCapabilities(
                    new OcrExecutionCapabilities(
                        supportsCancellation: true,
                        OcrProgressAccuracy.Measured,
                        OcrProgressUnit.Pages,
                        supportsEstimatedRemainingTime: true),
                    documentParsing: new DocumentParsingCapabilities(
                        [OcrDocumentFormat.Jpeg],
                        new OcrLanguageCapabilities(
                            [new OcrLanguage("en")],
                            supportsAutomaticDetection: true),
                        DocumentParsingFeatures.Images,
                        supportedExports: DocumentExportFormats.Markdown | DocumentExportFormats.Docx)),
                version: "1.0");
        }

        public OcrProcessorDescriptor Descriptor { get; }

        internal DocumentParsingRequest? LastRequest { get; private set; }

        public Task<DocumentParsingResult> ParseAsync(
            DocumentParsingRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            var extent = new OcrRasterSize(1, 1);
            var polygon = new OcrPolygon([
                new OcrPoint(0.1, 0.1),
                new OcrPoint(0.8, 0.1),
                new OcrPoint(0.8, 0.8),
                new OcrPoint(0.1, 0.8)
            ]);
            var resources = new OcrDocumentResource[]
            {
                new(
                    "page-1-image",
                    "page-1-image.png",
                    "image/png",
                    OcrResourceKind.ExtractedImage,
                    _firstImageContent),
                new(
                    "page-2-image",
                    "page-2-image.png",
                    "image/png",
                    OcrResourceKind.ExtractedImage,
                    CreatePngHeader(1, 1)),
                new(
                    "page-1-docx",
                    "page-1.docx",
                    "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                    OcrResourceKind.Docx,
                    "docx-page-one"u8.ToArray()),
                new(
                    "page-2-docx",
                    "page-2.docx",
                    "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                    OcrResourceKind.Docx,
                    "docx-page-two"u8.ToArray())
            };
            var pages = new[]
            {
                new DocumentParsingPage(
                    1,
                    extent,
                    OcrCoordinateSpace.InputRaster(extent),
                    [new OcrImageBlock("image-1", "page-1-image", polygon)]),
                new DocumentParsingPage(
                    2,
                    extent,
                    OcrCoordinateSpace.InputRaster(extent),
                    [new OcrImageBlock("image-2", "page-2-image", polygon)])
            };
            return Task.FromResult(new DocumentParsingResult(
                Descriptor,
                pages,
                TimeSpan.FromMilliseconds(50),
                resources,
                Markdown));
        }

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(Descriptor, true, null, TimeSpan.Zero));
    }

    private sealed class StructuredParser : IDocumentParser
    {
        public StructuredParser()
        {
            Descriptor = new OcrProcessorDescriptor(
                "test.structured-parser",
                "Structured parser",
                new OcrProcessorCapabilities(
                    new OcrExecutionCapabilities(
                        supportsCancellation: true,
                        OcrProgressAccuracy.Measured,
                        OcrProgressUnit.Pages,
                        supportsEstimatedRemainingTime: true),
                    documentParsing: new DocumentParsingCapabilities(
                        [OcrDocumentFormat.Jpeg],
                        new OcrLanguageCapabilities(
                            [new OcrLanguage("en")],
                            supportsAutomaticDetection: true),
                        DocumentParsingFeatures.Tables | DocumentParsingFeatures.Images)),
                version: "1.0");
        }

        public OcrProcessorDescriptor Descriptor { get; }

        public Task<DocumentParsingResult> ParseAsync(
            DocumentParsingRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var extent = new OcrRasterSize(1, 1);
            var polygon = new OcrPolygon([
                new OcrPoint(0, 0),
                new OcrPoint(1, 0),
                new OcrPoint(1, 1),
                new OcrPoint(0, 1)
            ]);
            var table = new OcrTable(
                3,
                4,
                [
                    new OcrTableCell(0, 1, "heading", columnSpan: 2),
                    new OcrTableCell(1, 0, "row header", rowSpan: 2),
                    new OcrTableCell(1, 2, "value"),
                    new OcrTableCell(2, 3, "tail")
                ]);
            const string resourceId = "shared-image";
            var page = new DocumentParsingPage(
                1,
                extent,
                OcrCoordinateSpace.InputRaster(extent),
                [
                    new OcrTableBlock("table-1", table, polygon),
                    new OcrImageBlock("image-1", resourceId, polygon),
                    new OcrImageBlock("image-2", resourceId, polygon)
                ]);
            var resource = new OcrDocumentResource(
                resourceId,
                "shared-image.png",
                "image/png",
                OcrResourceKind.ExtractedImage,
                CreatePngHeader(1, 1));
            return Task.FromResult(new DocumentParsingResult(
                Descriptor,
                [page],
                TimeSpan.FromMilliseconds(20),
                [resource]));
        }

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(Descriptor, true, null, TimeSpan.Zero));
    }

    private static byte[] CreateRaster(string mediaType) => mediaType switch
    {
        "image/png" => CreatePngHeader(1, 1),
        "image/jpeg" =>
        [
            0xff, 0xd8, 0xff, 0xc0, 0x00, 0x08,
            0x08, 0x00, 0x01, 0x00, 0x01, 0x01
        ],
        "image/webp" =>
        [
            0x52, 0x49, 0x46, 0x46, 0x16, 0x00, 0x00, 0x00,
            0x57, 0x45, 0x42, 0x50, 0x56, 0x50, 0x38, 0x58,
            0x0a, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00
        ],
        _ => "<svg><script>alert(1)</script></svg>"u8.ToArray()
    };

    private static byte[] CreatePngHeader(int width, int height)
    {
        var content = new byte[33];
        byte[] prefix =
        [
            0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a,
            0x00, 0x00, 0x00, 0x0d, 0x49, 0x48, 0x44, 0x52
        ];
        prefix.CopyTo(content, 0);
        content[16] = (byte)(width >> 24);
        content[17] = (byte)(width >> 16);
        content[18] = (byte)(width >> 8);
        content[19] = (byte)width;
        content[20] = (byte)(height >> 24);
        content[21] = (byte)(height >> 16);
        content[22] = (byte)(height >> 8);
        content[23] = (byte)height;
        content[24] = 8;
        content[25] = 6;
        var crc = ComputePngCrc(content.AsSpan(12, 17));
        content[29] = (byte)(crc >> 24);
        content[30] = (byte)(crc >> 16);
        content[31] = (byte)(crc >> 8);
        content[32] = (byte)crc;
        return content;
    }

    private static uint ComputePngCrc(ReadOnlySpan<byte> content)
    {
        var crc = uint.MaxValue;
        foreach (var value in content)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : 0xedb88320u ^ (crc >> 1);
            }
        }

        return ~crc;
    }

    private sealed class TestCatalog(params IOcrProcessor[] processors) : IOcrProcessorCatalog
    {
        public IReadOnlyList<IOcrProcessor> Processors { get; } = processors;

        public bool TryGetProcessor(
            string processorId,
            [NotNullWhen(true)] out IOcrProcessor? processor)
        {
            processor = Processors.FirstOrDefault(candidate =>
                string.Equals(candidate.Descriptor.Id, processorId, StringComparison.OrdinalIgnoreCase));
            return processor is not null;
        }
    }

    private sealed class TestOcrServices(TestCatalog catalog)
        : IOcrRecognitionService, IDocumentParsingService
    {
        IReadOnlyList<OcrProcessorDescriptor> IOcrRecognitionService.Processors => catalog.Processors
            .OfType<IOcrRecognizer>()
            .Select(static processor => processor.Descriptor)
            .ToArray();

        IReadOnlyList<OcrProcessorDescriptor> IDocumentParsingService.Processors => catalog.Processors
            .OfType<IDocumentParser>()
            .Select(static processor => processor.Descriptor)
            .ToArray();

        public Task<OcrRecognitionResult> RecognizeAsync(
            string processorId,
            ReadOnlyMemory<byte> content,
            string fileName,
            OcrRecognitionOptions? options = null,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            RecognizeAsync(
                processorId,
                new OcrRecognitionRequest(OcrDocument.Create(content.Span, fileName), options),
                progress,
                cancellationToken);

        public Task<OcrRecognitionResult> RecognizeAsync(
            string processorId,
            OcrRecognitionRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Resolve<IOcrRecognizer>(processorId).RecognizeAsync(request, progress, cancellationToken);

        public Task<DocumentParsingResult> ParseAsync(
            string processorId,
            ReadOnlyMemory<byte> content,
            string fileName,
            DocumentParsingOptions? options = null,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            ParseAsync(
                processorId,
                new DocumentParsingRequest(OcrDocument.Create(content.Span, fileName), options),
                progress,
                cancellationToken);

        public Task<DocumentParsingResult> ParseAsync(
            string processorId,
            DocumentParsingRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Resolve<IDocumentParser>(processorId).ParseAsync(request, progress, cancellationToken);

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(
            string processorId,
            CancellationToken cancellationToken = default) =>
            Resolve<IOcrProcessor>(processorId).CheckHealthAsync(cancellationToken);

        private TProcessor Resolve<TProcessor>(string processorId)
            where TProcessor : class, IOcrProcessor
        {
            if (catalog.TryGetProcessor(processorId, out var processor) &&
                processor is TProcessor typed)
            {
                return typed;
            }

            throw new OcrException(
                OcrErrorCode.ProcessorNotFound,
                $"No test processor '{processorId}' implements {typeof(TProcessor).Name}.");
        }
    }

    private sealed class NullProgress : IProgress<OcrWorkbenchProgress>
    {
        public void Report(OcrWorkbenchProgress value)
        {
        }
    }
}
