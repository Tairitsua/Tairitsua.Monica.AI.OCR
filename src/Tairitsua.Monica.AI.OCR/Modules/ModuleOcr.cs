using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Facades;
using Tairitsua.Monica.AI.OCR.Services;
using Tairitsua.Monica.AI.OCR.Services.Support;

namespace Tairitsua.Monica.AI.OCR.Modules;

/// <summary>Registers provider-neutral OCR services and presentation Facades.</summary>
public sealed class ModuleOcr : MonicaModule<ModuleOcrOption>
{
    /// <inheritdoc />
    public override void ValidateOptions(ModuleOcrOption options, string? profileName)
    {
        if (options.MaximumInputBytes is < 1024 or > 100 * 1024 * 1024)
        {
            throw new InvalidOperationException(
                $"{nameof(ModuleOcrOption.MaximumInputBytes)} must be between 1 KiB and 100 MiB.");
        }

        if (options.MaximumPageCount is < 1 or > 1000)
        {
            throw new InvalidOperationException(
                $"{nameof(ModuleOcrOption.MaximumPageCount)} must be between 1 and 1000.");
        }
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleOcrOption> context)
    {
        var services = context.Services;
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
    /// <summary>Registers OCR abstractions and returns the host-bound module registration.</summary>
    public static ModuleRegistration<ModuleOcr, ModuleOcrOption> AddOcr(
        this IMonicaBuilder builder,
        Action<ModuleOcrOption>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddModule<ModuleOcr, ModuleOcrOption>(configure);
    }
}

/// <summary>Adds processor implementations to a host-bound OCR registration.</summary>
public static class ModuleOcrRegistrationExtensions
{
    /// <summary>Registers one processor without replacing existing processors.</summary>
    /// <typeparam name="TProcessor">Concrete processor implementation.</typeparam>
    /// <returns>The current OCR registration.</returns>
    public static ModuleRegistration<ModuleOcr, ModuleOcrOption> AddProcessor<TProcessor>(
        this ModuleRegistration<ModuleOcr, ModuleOcrOption> registration)
        where TProcessor : class, IOcrProcessor
    {
        ArgumentNullException.ThrowIfNull(registration);
        return registration.ConfigureServices(context =>
            context.Services.TryAddEnumerable(
                ServiceDescriptor.Singleton<IOcrProcessor, TProcessor>()));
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
