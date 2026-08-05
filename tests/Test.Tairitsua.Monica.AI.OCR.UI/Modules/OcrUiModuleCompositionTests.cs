using System.Reflection;
using AwesomeAssertions;
using Monica.Core.Modularity.Abstractions;
using Monica.Testing.Hosting;
using Monica.UI.Shell.Support;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.UI.Localization;
using Tairitsua.Monica.AI.OCR.UI.Modules;

namespace Test.Tairitsua.Monica.AI.OCR.UI.Modules;

public sealed class OcrUiModuleCompositionTests
{
    [Fact]
    public async Task UiPackageContributesPackageOwnedLocalizedNavigation()
    {
        var factory = new OcrUiApplicationFactory();
        await using var application = await factory.CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);

        var pageCatalog = scope.Resolve<IPageCatalog>();
        var page = pageCatalog.GetRegisteredPages().Should()
            .ContainSingle(page => page.Route == "ai-ocr").Subject;
        page.DisplayName.ResourceType.Should().Be(typeof(OcrUIResource));
        var category = pageCatalog.GetNavigationCategories().Should()
            .ContainSingle(category => category.Id.Value == "tairitsua.monica.ai.ocr").Subject;
        category.DisplayName.ResourceType.Should().Be(typeof(OcrUIResource));
        application.ModuleSnapshots.Select(static snapshot => snapshot.ModuleKey.Value).Should().Contain([
            "Tairitsua.Monica.AI.OCR",
            "Tairitsua.Monica.AI.OCR.UI"
        ]);
    }

    [Fact]
    public async Task DisableWorkbenchPageOmitsRouteAndNavigation()
    {
        var factory = new OcrUiDisabledApplicationFactory();
        await using var application = await factory.CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);

        var resolveCatalog = () => scope.Resolve<IPageCatalog>();

        resolveCatalog.Should().Throw<InvalidOperationException>();
    }

    private sealed class OcrUiApplicationFactory : MonicaTestApplicationFactory<ModuleOcr>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
        [
            typeof(ModuleOcr).Assembly,
            typeof(ModuleOcrUI).Assembly
        ];

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddOcr().AddProcessor<StubRecognizer>();
            builder.AddOcrUI();
        }
    }

    private sealed class OcrUiDisabledApplicationFactory : MonicaTestApplicationFactory<ModuleOcr>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
        [
            typeof(ModuleOcr).Assembly,
            typeof(ModuleOcrUI).Assembly
        ];

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddOcr().AddProcessor<StubRecognizer>();
            builder.AddOcrUI(options => options.DisableWorkbenchPage = true);
        }
    }

    public sealed class StubRecognizer : IOcrRecognizer
    {
        public OcrProcessorDescriptor Descriptor { get; } = new(
            "stub.recognizer",
            "Stub recognizer",
            new OcrProcessorCapabilities(
                new OcrExecutionCapabilities(supportsCancellation: true),
                recognition: new OcrRecognitionCapabilities(
                    [OcrDocumentFormat.Jpeg],
                    new OcrLanguageCapabilities())));

        public Task<OcrRecognitionResult> RecognizeAsync(
            OcrRecognitionRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The composition test does not execute OCR.");

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(Descriptor, true, null, TimeSpan.Zero));
    }
}
