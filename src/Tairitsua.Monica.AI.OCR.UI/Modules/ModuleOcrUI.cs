using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using MudBlazor;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.UI.Localization;
using Tairitsua.Monica.AI.OCR.UI.Pages;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.State;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.Support;

namespace Tairitsua.Monica.AI.OCR.UI.Modules;

/// <summary>
/// Registers the localized OCR workbench with the Monica UI shell.
/// </summary>
public sealed class ModuleOcrUI : MonicaModule<ModuleOcrUIOption>, IUIModule
{
    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleOcrUIOption> context)
    {
        var services = context.Services;
        services.AddScoped<IOcrWorkbenchGateway, OcrWorkbenchGateway>();
        services.AddScoped<OcrWorkbenchStateFactory>();
    }

    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<
            Tairitsua.Monica.AI.OCR.Modules.ModuleOcr,
            Tairitsua.Monica.AI.OCR.Modules.ModuleOcrOption>();
        module.Require<ModuleLocalization, ModuleLocalizationOption>();
        module.Require<ModuleShellUI, ModuleShellUIOption>();
    }
}

/// <summary>
/// Adds the OCR workbench UI module to a Monica host.
/// </summary>
public static class ModuleOcrUIBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Registers the OCR workbench and its transitive provider-neutral OCR dependency.
        /// </summary>
        /// <param name="action">Optional workbench page configuration.</param>
        /// <returns>The host-bound OCR UI module registration.</returns>
        public ModuleRegistration<ModuleOcrUI, ModuleOcrUIOption> AddOcrUI(
            Action<ModuleOcrUIOption>? action = null)
        {
            var registration = builder.AddModule<ModuleOcrUI, ModuleOcrUIOption>(action);
            registration.Require<ModuleLocalization, ModuleLocalizationOption>()
                .AddResource<OcrUIResource>();
            registration.Require<ModuleShellUI, ModuleShellUIOption>()
                .RegisterUIComponents(registry =>
                {
                    var categoryId = registry.RegisterLocalizedCategory<OcrUIResource>(
                        "Tairitsua.Monica.AI.OCR",
                        "Navigation:Category",
                        order: 450);
                    registry.RegisterLocalizedPage<UIOcrPage, OcrUIResource>(
                        UIOcrPage.PAGE_URL,
                        "Navigation:Title",
                        Icons.Material.Filled.DocumentScanner,
                        categoryId: categoryId,
                        addToNav: true,
                        navOrder: 10);
                });
            return registration;
        }
    }
}

/// <summary>
/// Reserves host-owned OCR workbench configuration.
/// </summary>
public sealed class ModuleOcrUIOption : ModuleOptions<ModuleOcrUI>
{
}
