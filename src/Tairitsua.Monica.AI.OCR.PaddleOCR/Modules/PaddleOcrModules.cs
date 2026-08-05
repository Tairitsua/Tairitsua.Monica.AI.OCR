using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Annotations;
using Monica.Core.Modularity.Models;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Services;

namespace Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;

/// <summary>Registers the PP-OCRv6 Medium recognition processor.</summary>
[ModuleKey("Tairitsua.Monica.AI.OCR.PaddleOCR.PPOcrV6")]
public sealed class ModulePaddleOcrV6(ModulePaddleOcrV6Option option)
    : ModuleBase<ModulePaddleOcrV6, ModulePaddleOcrV6Option, ModulePaddleOcrV6Guide>(option), IModuleProvider
{
    /// <summary>Gets the package-owned Monica module key.</summary>
    public const string ModuleKeyValue = "Tairitsua.Monica.AI.OCR.PaddleOCR.PPOcrV6";

    /// <inheritdoc />
    public ModuleKey ProvidesFor => "Tairitsua.Monica.AI.OCR";

    /// <inheritdoc />
    public override void ClaimDependencies()
    {
        DependsOnModule<ModuleOcrGuide>().Register();
    }

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services) =>
        PaddleModuleRegistration.Configure<ModulePaddleOcrV6Option>(services);
}

/// <summary>Configures the PP-OCRv6 Medium module.</summary>
public sealed class ModulePaddleOcrV6Guide
    : ModuleGuide<ModulePaddleOcrV6, ModulePaddleOcrV6Option, ModulePaddleOcrV6Guide>;

/// <summary>Controls the PP-OCRv6 companion-service connection.</summary>
public sealed class ModulePaddleOcrV6Option : PaddleProcessorModuleOption<ModulePaddleOcrV6>
{
    /// <inheritdoc />
    public override Uri BaseAddress { get; set; } = new("http://127.0.0.1:8080/", UriKind.Absolute);
}

/// <summary>Registers the PP-StructureV3 structured-document parser.</summary>
[ModuleKey("Tairitsua.Monica.AI.OCR.PaddleOCR.PPStructureV3")]
public sealed class ModulePaddleStructureV3(ModulePaddleStructureV3Option option)
    : ModuleBase<ModulePaddleStructureV3, ModulePaddleStructureV3Option, ModulePaddleStructureV3Guide>(option), IModuleProvider
{
    /// <summary>Gets the package-owned Monica module key.</summary>
    public const string ModuleKeyValue = "Tairitsua.Monica.AI.OCR.PaddleOCR.PPStructureV3";

    /// <inheritdoc />
    public ModuleKey ProvidesFor => "Tairitsua.Monica.AI.OCR";

    /// <inheritdoc />
    public override void ClaimDependencies()
    {
        DependsOnModule<ModuleOcrGuide>().Register();
    }

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services) =>
        PaddleModuleRegistration.Configure<ModulePaddleStructureV3Option>(services);
}

/// <summary>Configures the PP-StructureV3 module.</summary>
public sealed class ModulePaddleStructureV3Guide
    : ModuleGuide<ModulePaddleStructureV3, ModulePaddleStructureV3Option, ModulePaddleStructureV3Guide>;

/// <summary>Controls the PP-StructureV3 companion-service connection.</summary>
public sealed class ModulePaddleStructureV3Option : PaddleProcessorModuleOption<ModulePaddleStructureV3>
{
    /// <inheritdoc />
    public override Uri BaseAddress { get; set; } = new("http://127.0.0.1:8082/", UriKind.Absolute);
}

/// <summary>Registers the PaddleOCR-VL-1.6 structured-document parser.</summary>
[ModuleKey("Tairitsua.Monica.AI.OCR.PaddleOCR.PaddleOcrVl16")]
public sealed class ModulePaddleOcrVl16(ModulePaddleOcrVl16Option option)
    : ModuleBase<ModulePaddleOcrVl16, ModulePaddleOcrVl16Option, ModulePaddleOcrVl16Guide>(option), IModuleProvider
{
    /// <summary>Gets the package-owned Monica module key.</summary>
    public const string ModuleKeyValue = "Tairitsua.Monica.AI.OCR.PaddleOCR.PaddleOcrVl16";

    /// <inheritdoc />
    public ModuleKey ProvidesFor => "Tairitsua.Monica.AI.OCR";

    /// <inheritdoc />
    public override void ClaimDependencies()
    {
        DependsOnModule<ModuleOcrGuide>().Register();
    }

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services)
    {
        PaddleModuleRegistration.Configure<ModulePaddleOcrVl16Option>(services);
        services.AddOptions<ModulePaddleOcrVl16Option>()
            .Validate(
                static value => value.Temperature is null or >= 0d and <= 2d,
                "The PaddleOCR-VL temperature must be between zero and two.")
            .Validate(
                static value => value.TopP is null or > 0d and <= 1d,
                "The PaddleOCR-VL top-p value must be greater than zero and at most one.")
            .Validate(
                static value => value.RepetitionPenalty is null or > 0d and <= 2d,
                "The PaddleOCR-VL repetition penalty must be greater than zero and at most two.")
            .Validate(
                static value => value.MaximumNewTokens is null or >= 1 and <= 8192,
                "The PaddleOCR-VL output-token limit must be between one and 8192.")
            .ValidateOnStart();
    }
}

/// <summary>Configures the PaddleOCR-VL-1.6 module.</summary>
public sealed class ModulePaddleOcrVl16Guide
    : ModuleGuide<ModulePaddleOcrVl16, ModulePaddleOcrVl16Option, ModulePaddleOcrVl16Guide>;

/// <summary>Controls the PaddleOCR-VL-1.6 companion-service connection and generation defaults.</summary>
public sealed class ModulePaddleOcrVl16Option : PaddleProcessorModuleOption<ModulePaddleOcrVl16>
{
    /// <inheritdoc />
    public override Uri BaseAddress { get; set; } = new("http://127.0.0.1:8084/", UriKind.Absolute);

    /// <summary>Gets or sets the optional VLM sampling temperature.</summary>
    public double? Temperature { get; set; }

    /// <summary>Gets or sets the optional nucleus-sampling probability.</summary>
    public double? TopP { get; set; }

    /// <summary>Gets or sets the optional repetition penalty.</summary>
    public double? RepetitionPenalty { get; set; }

    /// <summary>Gets or sets the optional output-token limit.</summary>
    public int? MaximumNewTokens { get; set; }
}

/// <summary>Provides common, validated companion-service transport controls.</summary>
public abstract class PaddleProcessorModuleOption<TModule> : ModuleOptions<TModule>, IPaddleJobClientOptions
    where TModule : IModule
{
    /// <summary>Gets or sets the absolute companion-service root URI.</summary>
    public abstract Uri BaseAddress { get; set; }

    /// <summary>Gets or sets the end-to-end job deadline.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Gets or sets the health-probe deadline.</summary>
    public TimeSpan HealthCheckTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Gets or sets the job-status polling interval.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Gets or sets the maximum accepted JSON response size.</summary>
    public int MaximumResponseBytes { get; set; } = 128 * 1024 * 1024;
}

/// <summary>Adds one or all PaddleOCR processors to the provider-neutral OCR guide.</summary>
public static class PaddleOcrGuideExtensions
{
    /// <summary>Adds PP-OCRv6 Medium recognition.</summary>
    public static ModuleOcrGuide AddPaddleOcrV6(
        this ModuleOcrGuide guide,
        Action<ModulePaddleOcrV6Option>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(guide);
        guide.AddModule<ModulePaddleOcrV6, ModulePaddleOcrV6Option, ModulePaddleOcrV6Guide>(configure);
        return guide.AddProcessor<PaddleOcrV6Recognizer>();
    }

    /// <summary>Adds PP-StructureV3 document parsing.</summary>
    public static ModuleOcrGuide AddPaddleStructureV3(
        this ModuleOcrGuide guide,
        Action<ModulePaddleStructureV3Option>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(guide);
        guide.AddModule<ModulePaddleStructureV3, ModulePaddleStructureV3Option, ModulePaddleStructureV3Guide>(configure);
        return guide.AddProcessor<PaddleStructureV3Parser>();
    }

    /// <summary>Adds PaddleOCR-VL-1.6 document parsing.</summary>
    public static ModuleOcrGuide AddPaddleOcrVl16(
        this ModuleOcrGuide guide,
        Action<ModulePaddleOcrVl16Option>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(guide);
        guide.AddModule<ModulePaddleOcrVl16, ModulePaddleOcrVl16Option, ModulePaddleOcrVl16Guide>(configure);
        return guide.AddProcessor<PaddleOcrVl16Parser>();
    }

    /// <summary>Adds all three PaddleOCR processors with their default endpoints.</summary>
    public static ModuleOcrGuide AddPaddleOcrProcessors(this ModuleOcrGuide guide)
    {
        ArgumentNullException.ThrowIfNull(guide);
        return guide
            .AddPaddleOcrV6()
            .AddPaddleStructureV3()
            .AddPaddleOcrVl16();
    }
}

/// <summary>Exposes the validated transport settings shared by PaddleOCR connector modules.</summary>
public interface IPaddleJobClientOptions
{
    /// <summary>Gets the companion-service root URI.</summary>
    Uri BaseAddress { get; }

    /// <summary>Gets the end-to-end operation timeout.</summary>
    TimeSpan RequestTimeout { get; }

    /// <summary>Gets the health-probe timeout.</summary>
    TimeSpan HealthCheckTimeout { get; }

    /// <summary>Gets the job-status polling interval.</summary>
    TimeSpan PollInterval { get; }

    /// <summary>Gets the maximum accepted response size.</summary>
    int MaximumResponseBytes { get; }
}

internal static class PaddleModuleRegistration
{
    internal static void Configure<TOptions>(IServiceCollection services)
        where TOptions : class, IPaddleJobClientOptions
    {
        services.AddOptions<TOptions>()
            .Validate(
                static value => value.BaseAddress.IsAbsoluteUri &&
                                value.BaseAddress.Scheme is "http" or "https" &&
                                value.BaseAddress.AbsolutePath is "" or "/",
                "The PaddleOCR service address must be an absolute HTTP(S) root URI.")
            .Validate(
                static value => value.RequestTimeout >= TimeSpan.FromSeconds(1) &&
                                value.RequestTimeout <= TimeSpan.FromMinutes(30),
                "The PaddleOCR request timeout must be between one second and 30 minutes.")
            .Validate(
                static value => value.HealthCheckTimeout >= TimeSpan.FromSeconds(1) &&
                                value.HealthCheckTimeout <= TimeSpan.FromSeconds(30),
                "The PaddleOCR health timeout must be between one and 30 seconds.")
            .Validate(
                static value => value.PollInterval >= TimeSpan.FromMilliseconds(100) &&
                                value.PollInterval <= TimeSpan.FromSeconds(5),
                "The PaddleOCR polling interval must be between 100 milliseconds and five seconds.")
            .Validate(
                static value => value.MaximumResponseBytes is >= 1024 and <= 256 * 1024 * 1024,
                "The PaddleOCR response limit must be between 1 KiB and 256 MiB.")
            .ValidateOnStart();
        services.AddHttpClient(PaddleJobClient.HttpClientName, static client =>
        {
            client.Timeout = Timeout.InfiniteTimeSpan;
        }).ConfigurePrimaryHttpMessageHandler(CreatePrimaryHandler);
    }

    internal static HttpMessageHandler CreatePrimaryHandler() => new SocketsHttpHandler
    {
        // Never resend uploaded document bytes to a redirect target. Companion
        // endpoints are fixed by the validated module BaseAddress.
        AllowAutoRedirect = false
    };
}
