using Microsoft.Extensions.DependencyInjection;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Annotations;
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
[ModuleKey("Tairitsua.Monica.AI.OCR.UI")]
public sealed class ModuleOcrUI(ModuleOcrUIOption option)
    : ModuleBase<ModuleOcrUI, ModuleOcrUIOption, ModuleOcrUIGuide>(option)
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<IOcrWorkbenchGateway, OcrWorkbenchGateway>();
        services.AddScoped<OcrWorkbenchStateFactory>();
    }

    /// <inheritdoc />
    public override void ClaimDependencies()
    {
        DependsOnModule<ModuleOcrGuide>().Register();
        DependsOnModule<ModuleLocalizationGuide>().Register()
            .AddResource<OcrUIResource>();

        if (Option.DisableWorkbenchPage)
        {
            return;
        }

        DependsOnModule<ModuleShellUIGuide>().Register()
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
        /// <returns>The OCR UI module guide.</returns>
        public ModuleOcrUIGuide AddOcrUI(Action<ModuleOcrUIOption>? action = null)
        {
            return builder.AddModule<ModuleOcrUI, ModuleOcrUIOption, ModuleOcrUIGuide>(action);
        }
    }
}

/// <summary>
/// Fluent configuration guide for the OCR UI module.
/// </summary>
public sealed class ModuleOcrUIGuide : ModuleGuide<ModuleOcrUI, ModuleOcrUIOption, ModuleOcrUIGuide>
{
}

/// <summary>
/// Controls OCR workbench page registration.
/// </summary>
public sealed class ModuleOcrUIOption : ModuleOptions<ModuleOcrUI>
{
    /// <summary>
    /// Gets or sets whether the workbench route and navigation entry are omitted.
    /// </summary>
    public bool DisableWorkbenchPage { get; set; }
}
