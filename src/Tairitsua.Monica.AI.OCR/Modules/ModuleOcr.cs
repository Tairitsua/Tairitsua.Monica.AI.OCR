using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Annotations;
using Monica.Core.Modularity.Models;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Facades;
using Tairitsua.Monica.AI.OCR.Services;
using Tairitsua.Monica.AI.OCR.Services.Support;

namespace Tairitsua.Monica.AI.OCR.Modules;

/// <summary>Registers provider-neutral OCR services and presentation Facades.</summary>
[ModuleKey("Tairitsua.Monica.AI.OCR")]
public sealed class ModuleOcr(ModuleOcrOption option)
    : ModuleBase<ModuleOcr, ModuleOcrOption, ModuleOcrGuide>(option)
{
    /// <summary>Gets the stable ecosystem module key.</summary>
    public const string ModuleKeyValue = "Tairitsua.Monica.AI.OCR";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services)
    {
        services.AddOptions<ModuleOcrOption>()
            .Validate(
                static value => value.MaximumInputBytes is >= 1024 and <= 100 * 1024 * 1024,
                $"{nameof(ModuleOcrOption.MaximumInputBytes)} must be between 1 KiB and 100 MiB.")
            .Validate(
                static value => value.MaximumPageCount is >= 1 and <= 1000,
                $"{nameof(ModuleOcrOption.MaximumPageCount)} must be between 1 and 1000.")
            .ValidateOnStart();
        services.TryAddSingleton<IOcrProcessorCatalog, OcrProcessorCatalog>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<
                IValidateOptions<OcrProcessorCatalogValidationOptions>,
                OcrProcessorCatalogStartupValidator>());
        services.AddOptions<OcrProcessorCatalogValidationOptions>().ValidateOnStart();
        services.TryAddScoped<OcrProcessorResolver>();
        services.TryAddScoped<IOcrRecognitionService, OcrRecognitionService>();
        services.TryAddScoped<IDocumentParsingService, DocumentParsingService>();
        services.AddScoped<OcrRecognitionFacade>();
        services.AddScoped<DocumentParsingFacade>();
    }
}

/// <summary>Adds provider-neutral OCR to a Monica host.</summary>
public static class ModuleOcrBuilderExtensions
{
    /// <summary>Registers OCR abstractions and returns the additive processor guide.</summary>
    public static ModuleOcrGuide AddOcr(
        this IMonicaBuilder builder,
        Action<ModuleOcrOption>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddModule<ModuleOcr, ModuleOcrOption, ModuleOcrGuide>(configure);
    }
}

/// <summary>Configures additive OCR processors used by a host.</summary>
public sealed class ModuleOcrGuide : ModuleGuide<ModuleOcr, ModuleOcrOption, ModuleOcrGuide>
{
    /// <summary>Registers one processor without replacing existing processors.</summary>
    /// <typeparam name="TProcessor">Concrete processor implementation.</typeparam>
    /// <returns>The current guide.</returns>
    public ModuleOcrGuide AddProcessor<TProcessor>()
        where TProcessor : class, IOcrProcessor
    {
        ConfigureServices(
            context =>
            {
                context.Services.TryAddEnumerable(
                    ServiceDescriptor.Singleton<IOcrProcessor, TProcessor>());
            },
            secondKey: typeof(TProcessor).FullName);
        return this;
    }
}

/// <summary>Controls provider-neutral OCR input limits.</summary>
public sealed class ModuleOcrOption : ModuleOptions<ModuleOcr>
{
    /// <summary>Gets or sets the maximum accepted input size. The default is 20 MiB.</summary>
    public int MaximumInputBytes { get; set; } = 20 * 1024 * 1024;

    /// <summary>Gets or sets the maximum accepted result page count. The default is ten pages.</summary>
    public int MaximumPageCount { get; set; } = 10;
}
