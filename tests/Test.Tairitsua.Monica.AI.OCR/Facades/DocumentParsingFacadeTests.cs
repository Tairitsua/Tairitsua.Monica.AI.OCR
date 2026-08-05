using System.Diagnostics.CodeAnalysis;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core.Results;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Extensions;
using Tairitsua.Monica.AI.OCR.Facades;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.Modules;
using Test.Tairitsua.Monica.AI.OCR.Support;

namespace Test.Tairitsua.Monica.AI.OCR.Facades;

public sealed class DocumentParsingFacadeTests
{
    [Fact]
    public async Task ParseAsyncReturnsTypedResultFromSelectedParser()
    {
        var parser = new StubParser();
        var facade = CreateFacade(parser);

        var response = await facade.ParseAsync(
            parser.Descriptor.Id,
            new DocumentParsingRequest(
                OcrTestData.JpegDocument(),
                new DocumentParsingOptions(requestedFeatures: DocumentParsingFeatures.Text)),
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.Ok);
        response.Data!.Pages.Should().ContainSingle();
        response.Data!.Pages[0].Blocks.Should().ContainSingle().Which.Should().BeOfType<OcrTextBlock>();
    }

    [Fact]
    public async Task ParseAsyncRejectsUnsupportedExportBeforeCallingParser()
    {
        var descriptor = new OcrProcessorDescriptor(
            "test.no-docx",
            "No DOCX parser",
            new OcrProcessorCapabilities(
                new OcrExecutionCapabilities(false),
                documentParsing: new DocumentParsingCapabilities(
                    [OcrDocumentFormat.Jpeg],
                    OcrTestData.AutomaticLanguages(),
                    DocumentParsingFeatures.Text,
                    supportedExports: DocumentExportFormats.Markdown)));
        var parser = new StubParser(descriptor);
        var facade = CreateFacade(parser);

        var response = await facade.ParseAsync(
            descriptor.Id,
            new DocumentParsingRequest(
                OcrTestData.JpegDocument(),
                new DocumentParsingOptions(requestedExports: DocumentExportFormats.Docx)),
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.BadRequest);
        parser.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task ParseAsyncPreservesStableProcessorFailureCode()
    {
        var parser = new StubParser
        {
            Failure = new OcrException(OcrErrorCode.ProcessorTimeout, "Timed out.")
        };
        var facade = CreateFacade(parser);

        var response = await facade.ParseAsync(
            parser.Descriptor.Id,
            new DocumentParsingRequest(OcrTestData.JpegDocument()),
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.InternalError);
        response.TryGetOcrErrorCode(out var errorCode).Should().BeTrue();
        errorCode.Should().Be(OcrErrorCode.ProcessorTimeout);
    }

    [Fact]
    public async Task ParseAsyncReturnsStructuredPageCountViolation()
    {
        var parser = new StubParser
        {
            ResultFactory = descriptor => new DocumentParsingResult(
                descriptor,
                [
                    CreatePage(1),
                    CreatePage(2)
                ],
                TimeSpan.Zero)
        };
        var facade = CreateFacade(parser, new ModuleOcrOption { MaximumPageCount = 1 });

        var response = await facade.ParseAsync(
            parser.Descriptor.Id,
            new DocumentParsingRequest(OcrTestData.JpegDocument()),
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.PayloadTooLarge);
        response.TryGetOcrLimitViolation(out var violation).Should().BeTrue();
        violation.Should().Be(new OcrLimitViolation(OcrLimitKind.PageCount, 1, 2));
        parser.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task ParseAsyncRejectsBlocksOutsideRequestedFeatureSet()
    {
        var parser = new StubParser
        {
            ResultFactory = descriptor => new DocumentParsingResult(
                descriptor,
                [
                    new DocumentParsingPage(
                        1,
                        new OcrRasterSize(100, 100),
                        OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
                        [
                            new OcrTableBlock(
                                "table-1",
                                new OcrTable(1, 1, [new OcrTableCell(0, 0, "unexpected")]),
                                OcrTestData.Rectangle())
                        ])
                ],
                TimeSpan.Zero)
        };
        var facade = CreateFacade(parser);

        var response = await facade.ParseAsync(
            parser.Descriptor.Id,
            new DocumentParsingRequest(
                OcrTestData.JpegDocument(),
                new DocumentParsingOptions(requestedFeatures: DocumentParsingFeatures.Text)),
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.InternalError);
        response.TryGetOcrErrorCode(out var errorCode).Should().BeTrue();
        errorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task ParseAsyncDoesNotExposeUnexpectedExceptionDetails()
    {
        var parser = new StubParser
        {
            Failure = new InvalidOperationException("secret endpoint and local path")
        };
        var facade = CreateFacade(parser);

        var response = await facade.ParseAsync(
            parser.Descriptor.Id,
            new DocumentParsingRequest(OcrTestData.JpegDocument()),
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.InternalError);
        response.Message.Should().Be("The document parser failed unexpectedly.");
        response.Message.Should().NotContain("secret");
    }

    private static DocumentParsingFacade CreateFacade(
        IOcrProcessor processor,
        ModuleOcrOption? options = null)
    {
        var configuredOptions = options ?? new ModuleOcrOption();
        var services = new ServiceCollection();
        services.AddSingleton<IOcrProcessorCatalog>(new TestCatalog(processor));
        services.AddSingleton(Options.Create(configuredOptions));
        new ModuleOcr(configuredOptions).ConfigureServices(services);
        var service = services
            .BuildServiceProvider()
            .GetRequiredService<IDocumentParsingService>();
        return new DocumentParsingFacade(service, NullLogger<DocumentParsingFacade>.Instance);
    }

    private static DocumentParsingPage CreatePage(int pageNumber) =>
        new(
            pageNumber,
            new OcrRasterSize(100, 100),
            OcrCoordinateSpace.InputRaster(new OcrRasterSize(100, 100)),
            [new OcrTextBlock($"block-{pageNumber}", "Hello", OcrTestData.Rectangle())]);

    private sealed class StubParser : IDocumentParser
    {
        public StubParser(OcrProcessorDescriptor? descriptor = null)
        {
            Descriptor = descriptor ?? OcrTestData.ParsingDescriptor();
        }

        public OcrProcessorDescriptor Descriptor { get; }

        public Exception? Failure { get; init; }

        public Func<OcrProcessorDescriptor, DocumentParsingResult>? ResultFactory { get; init; }

        public int CallCount { get; private set; }

        public Task<DocumentParsingResult> ParseAsync(
            DocumentParsingRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (Failure is not null)
            {
                throw Failure;
            }

            return Task.FromResult(
                ResultFactory?.Invoke(Descriptor) ?? OcrTestData.ParsingResult(Descriptor));
        }

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(Descriptor, true, null, TimeSpan.Zero));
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
}
