using System.Reflection;
using AwesomeAssertions;
using Monica.Core.Modularity.Abstractions;
using Monica.Testing.Hosting;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;

namespace Test.Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;

public sealed class PaddleOcrModuleCompositionTests
{
    [Fact]
    public async Task PackageComposesThreeAdditiveProcessorsAndCoreDependency()
    {
        var factory = new PaddleOcrApplicationFactory();
        await using var application = await factory.CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = application.CreateScope(TestContext.Current.CancellationToken);

        scope.Resolve<IOcrProcessorCatalog>().Processors
            .Select(static processor => processor.Descriptor.Id)
            .Should().Equal(
                "paddle.paddleocr-vl-1.6",
                "paddle.pp-ocrv6",
                "paddle.pp-structure-v3");
        application.ModuleSnapshots.Select(static snapshot => snapshot.ModuleKey.Value).Should().Contain([
            ModuleOcr.ModuleKeyValue,
            ModulePaddleOcrV6.ModuleKeyValue,
            ModulePaddleStructureV3.ModuleKeyValue,
            ModulePaddleOcrVl16.ModuleKeyValue
        ]);
    }

    private sealed class PaddleOcrApplicationFactory : MonicaTestApplicationFactory<ModuleOcr>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
        [
            typeof(ModuleOcr).Assembly,
            typeof(ModulePaddleOcrV6).Assembly
        ];

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddOcr().AddPaddleOcrProcessors();
        }
    }
}
