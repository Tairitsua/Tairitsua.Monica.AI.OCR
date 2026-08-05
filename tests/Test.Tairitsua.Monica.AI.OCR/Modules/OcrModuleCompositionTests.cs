using System.Reflection;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Monica.Core.Modularity.Abstractions;
using Monica.Testing.Hosting;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Facades;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.Modules;
using Test.Tairitsua.Monica.AI.OCR.Support;

namespace Test.Tairitsua.Monica.AI.OCR.Modules;

public sealed class OcrModuleCompositionTests
{
    [Fact]
    public async Task CoreModuleComposesAdditiveProcessorsAndBothFacades()
    {
        var factory = new OcrApplicationFactory();
        await using var application = await factory.CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);

        var catalog = scope.Resolve<IOcrProcessorCatalog>();

        catalog.Processors.Select(static processor => processor.Descriptor.Id).Should().Equal(
            "test.parser",
            "test.recognizer");
        catalog.TryGetProcessor("TEST.RECOGNIZER", out var recognizer).Should().BeTrue();
        recognizer.Should().BeAssignableTo<IOcrRecognizer>();
        scope.Resolve<IOcrRecognitionService>().Processors.Should().ContainSingle();
        scope.Resolve<IDocumentParsingService>().Processors.Should().ContainSingle();
        scope.Resolve<OcrRecognitionFacade>().Processors.Should().ContainSingle();
        scope.Resolve<DocumentParsingFacade>().Processors.Should().ContainSingle();
        application.ModuleSnapshots.Should().ContainSingle(snapshot =>
            snapshot.ModuleKey.Value == ModuleOcr.ModuleKeyValue);
    }

    [Fact]
    public async Task CatalogIsOwnedAndIsolatedByEachHost()
    {
        var factory = new OcrApplicationFactory();
        await using var firstApplication = await factory.CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        await using var secondApplication = await factory.CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        await using var firstScope = firstApplication.CreateScope(TestContext.Current.CancellationToken);
        await using var secondScope = secondApplication.CreateScope(TestContext.Current.CancellationToken);

        firstScope.Resolve<IOcrProcessorCatalog>()
            .Should().NotBeSameAs(secondScope.Resolve<IOcrProcessorCatalog>());
    }

    [Fact]
    public async Task DuplicateProcessorIdsFailDuringHostStartup()
    {
        var factory = new DuplicateProcessorApplicationFactory();

        var act = async () =>
        {
            await using var application = await factory.CreateAsync(
                cancellationToken: TestContext.Current.CancellationToken);
        };

        await act.Should().ThrowAsync<Exception>().WithMessage("*registered more than once*");
    }

    private sealed class OcrApplicationFactory : MonicaTestApplicationFactory<ModuleOcr>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies => [typeof(ModuleOcr).Assembly];

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddOcr()
                .AddProcessor<StubRecognizer>()
                .AddProcessor<StubParser>();
        }
    }

    private sealed class DuplicateProcessorApplicationFactory : MonicaTestApplicationFactory<ModuleOcr>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies => [typeof(ModuleOcr).Assembly];

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddOcr()
                .AddProcessor<DuplicateRecognizerOne>()
                .AddProcessor<DuplicateRecognizerTwo>();
        }
    }

    public sealed class StubRecognizer : IOcrRecognizer
    {
        public OcrProcessorDescriptor Descriptor { get; } = OcrTestData.RecognitionDescriptor();

        public Task<OcrRecognitionResult> RecognizeAsync(
            OcrRecognitionRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OcrTestData.RecognitionResult(Descriptor));

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(Descriptor, true, null, TimeSpan.Zero));
    }

    public sealed class StubParser : IDocumentParser
    {
        public OcrProcessorDescriptor Descriptor { get; } = OcrTestData.ParsingDescriptor();

        public Task<DocumentParsingResult> ParseAsync(
            DocumentParsingRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OcrTestData.ParsingResult(Descriptor));

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(Descriptor, true, null, TimeSpan.Zero));
    }

    public sealed class DuplicateRecognizerOne : IOcrRecognizer
    {
        public OcrProcessorDescriptor Descriptor { get; } = OcrTestData.RecognitionDescriptor("duplicate.processor");

        public Task<OcrRecognitionResult> RecognizeAsync(
            OcrRecognitionRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OcrTestData.RecognitionResult(Descriptor));

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(Descriptor, true, null, TimeSpan.Zero));
    }

    public sealed class DuplicateRecognizerTwo : IOcrRecognizer
    {
        public OcrProcessorDescriptor Descriptor { get; } = OcrTestData.RecognitionDescriptor("DUPLICATE.processor".ToLowerInvariant());

        public Task<OcrRecognitionResult> RecognizeAsync(
            OcrRecognitionRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OcrTestData.RecognitionResult(Descriptor));

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(Descriptor, true, null, TimeSpan.Zero));
    }
}
