using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Services;

namespace Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;

/// <summary>Registers the PP-OCRv6 Medium recognition processor.</summary>
public sealed class ModulePaddleOcrV6 : MonicaModule<ModulePaddleOcrV6Option>, IModuleProvider
{
    /// <inheritdoc />
    public Type ProvidesFor => typeof(Tairitsua.Monica.AI.OCR.Modules.ModuleOcr);

    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<
            Tairitsua.Monica.AI.OCR.Modules.ModuleOcr,
            Tairitsua.Monica.AI.OCR.Modules.ModuleOcrOption>();
    }

    /// <inheritdoc />
    public override void ValidateOptions(ModulePaddleOcrV6Option options, string? profileName) =>
        PaddleModuleOptionValidator.Validate(options);

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModulePaddleOcrV6Option> context) =>
        PaddleModuleRegistration.Configure(context.Services);
}

/// <summary>Controls the PP-OCRv6 companion-service connection.</summary>
public sealed class ModulePaddleOcrV6Option : PaddleProcessorModuleOption<ModulePaddleOcrV6>
{
    /// <inheritdoc />
    public override Uri BaseAddress { get; set; } = new("http://127.0.0.1:8080/", UriKind.Absolute);
}

/// <summary>Registers the PP-StructureV3 structured-document parser.</summary>
public sealed class ModulePaddleStructureV3 : MonicaModule<ModulePaddleStructureV3Option>, IModuleProvider
{
    /// <inheritdoc />
    public Type ProvidesFor => typeof(Tairitsua.Monica.AI.OCR.Modules.ModuleOcr);

    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<
            Tairitsua.Monica.AI.OCR.Modules.ModuleOcr,
            Tairitsua.Monica.AI.OCR.Modules.ModuleOcrOption>();
    }

    /// <inheritdoc />
    public override void ValidateOptions(ModulePaddleStructureV3Option options, string? profileName) =>
        PaddleModuleOptionValidator.Validate(options);

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModulePaddleStructureV3Option> context) =>
        PaddleModuleRegistration.Configure(context.Services);
}

/// <summary>Controls the PP-StructureV3 companion-service connection.</summary>
public sealed class ModulePaddleStructureV3Option : PaddleProcessorModuleOption<ModulePaddleStructureV3>
{
    /// <inheritdoc />
    public override Uri BaseAddress { get; set; } = new("http://127.0.0.1:8082/", UriKind.Absolute);
}

/// <summary>Registers the PaddleOCR-VL-1.6 structured-document parser.</summary>
public sealed class ModulePaddleOcrVl16 : MonicaModule<ModulePaddleOcrVl16Option>, IModuleProvider
{
    /// <inheritdoc />
    public Type ProvidesFor => typeof(Tairitsua.Monica.AI.OCR.Modules.ModuleOcr);

    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<
            Tairitsua.Monica.AI.OCR.Modules.ModuleOcr,
            Tairitsua.Monica.AI.OCR.Modules.ModuleOcrOption>();
    }

    /// <inheritdoc />
    public override void ValidateOptions(ModulePaddleOcrVl16Option options, string? profileName)
    {
        PaddleModuleOptionValidator.Validate(options);

        if (options.Temperature is not null and (< 0d or > 2d))
        {
            throw new InvalidOperationException(
                "The PaddleOCR-VL temperature must be between zero and two.");
        }

        if (options.TopP is not null and (<= 0d or > 1d))
        {
            throw new InvalidOperationException(
                "The PaddleOCR-VL top-p value must be greater than zero and at most one.");
        }

        if (options.RepetitionPenalty is not null and (<= 0d or > 2d))
        {
            throw new InvalidOperationException(
                "The PaddleOCR-VL repetition penalty must be greater than zero and at most two.");
        }

        if (options.MaximumNewTokens is not null and (< 1 or > 8192))
        {
            throw new InvalidOperationException(
                "The PaddleOCR-VL output-token limit must be between one and 8192.");
        }
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModulePaddleOcrVl16Option> context) =>
        PaddleModuleRegistration.Configure(context.Services);
}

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

    /// <summary>Gets or sets the end-to-end job deadline. Defaults to 15 minutes.</summary>
    /// <remarks>
    /// Status and result GETs retry transport failures without an HTTP status at most twice,
    /// after 200 and 400 milliseconds, within this same deadline. Submission, cancellation,
    /// HTTP failures, and invalid responses are never retried by the connector.
    /// </remarks>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Gets or sets the health-probe deadline.</summary>
    public TimeSpan HealthCheckTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Gets or sets the job-status polling interval.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Gets or sets the maximum accepted JSON response size.</summary>
    public int MaximumResponseBytes { get; set; } = 128 * 1024 * 1024;
}

/// <summary>Selects one or all PaddleOCR providers for a host-bound OCR registration.</summary>
public static class PaddleOcrRegistrationExtensions
{
    /// <summary>Selects the PP-OCRv6 Medium recognition provider.</summary>
    public static ModuleRegistration<ModulePaddleOcrV6, ModulePaddleOcrV6Option> UsePaddleOcrV6Provider(
        this ModuleRegistration<ModuleOcr, ModuleOcrOption> target,
        Action<ModulePaddleOcrV6Option>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var provider = target.Include<ModulePaddleOcrV6, ModulePaddleOcrV6Option>(configure);
        target.AddProcessor<PaddleOcrV6Recognizer>();
        return provider;
    }

    /// <summary>Selects the PP-StructureV3 document-parsing provider.</summary>
    public static ModuleRegistration<ModulePaddleStructureV3, ModulePaddleStructureV3Option> UsePaddleStructureV3Provider(
        this ModuleRegistration<ModuleOcr, ModuleOcrOption> target,
        Action<ModulePaddleStructureV3Option>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var provider = target.Include<ModulePaddleStructureV3, ModulePaddleStructureV3Option>(configure);
        target.AddProcessor<PaddleStructureV3Parser>();
        return provider;
    }

    /// <summary>Selects the PaddleOCR-VL-1.6 document-parsing provider.</summary>
    public static ModuleRegistration<ModulePaddleOcrVl16, ModulePaddleOcrVl16Option> UsePaddleOcrVl16Provider(
        this ModuleRegistration<ModuleOcr, ModuleOcrOption> target,
        Action<ModulePaddleOcrVl16Option>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        var provider = target.Include<ModulePaddleOcrVl16, ModulePaddleOcrVl16Option>(configure);
        target.AddProcessor<PaddleOcrVl16Parser>();
        return provider;
    }

    /// <summary>Selects all three PaddleOCR providers with their default endpoints.</summary>
    public static ModuleRegistration<ModuleOcr, ModuleOcrOption> UsePaddleOcrProviders(
        this ModuleRegistration<ModuleOcr, ModuleOcrOption> target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.UsePaddleOcrV6Provider();
        target.UsePaddleStructureV3Provider();
        target.UsePaddleOcrVl16Provider();
        return target;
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
    internal static void Configure(IServiceCollection services)
    {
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

internal static class PaddleModuleOptionValidator
{
    internal static void Validate(IPaddleJobClientOptions options)
    {
        if (!options.BaseAddress.IsAbsoluteUri ||
            options.BaseAddress.Scheme is not ("http" or "https") ||
            options.BaseAddress.AbsolutePath is not ("" or "/"))
        {
            throw new InvalidOperationException(
                "The PaddleOCR service address must be an absolute HTTP(S) root URI.");
        }

        if (options.RequestTimeout < TimeSpan.FromSeconds(1) ||
            options.RequestTimeout > TimeSpan.FromMinutes(30))
        {
            throw new InvalidOperationException(
                "The PaddleOCR request timeout must be between one second and 30 minutes.");
        }

        if (options.HealthCheckTimeout < TimeSpan.FromSeconds(1) ||
            options.HealthCheckTimeout > TimeSpan.FromSeconds(30))
        {
            throw new InvalidOperationException(
                "The PaddleOCR health timeout must be between one and 30 seconds.");
        }

        if (options.PollInterval < TimeSpan.FromMilliseconds(100) ||
            options.PollInterval > TimeSpan.FromSeconds(5))
        {
            throw new InvalidOperationException(
                "The PaddleOCR polling interval must be between 100 milliseconds and five seconds.");
        }

        if (options.MaximumResponseBytes is < 1024 or > 256 * 1024 * 1024)
        {
            throw new InvalidOperationException(
                "The PaddleOCR response limit must be between 1 KiB and 256 MiB.");
        }
    }
}
