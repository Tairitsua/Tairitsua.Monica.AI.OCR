using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Results;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.Services;
using Tairitsua.Monica.AI.OCR.Services.Support;

namespace Tairitsua.Monica.AI.OCR.Facades;

/// <summary>Provides presentation-safe access to composed text-recognition processors.</summary>
public sealed partial class OcrRecognitionFacade
{
    private readonly ILogger<OcrRecognitionFacade> _logger;
    private readonly OcrRecognitionService _service;

    /// <summary>Creates a text-recognition Facade.</summary>
    public OcrRecognitionFacade(
        IOcrProcessorCatalog catalog,
        IOptions<ModuleOcrOption> options,
        ILogger<OcrRecognitionFacade> logger)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _service = new OcrRecognitionService(new OcrProcessorResolver(catalog, options));
    }

    /// <summary>Gets processors that implement text recognition.</summary>
    public IReadOnlyList<OcrProcessorDescriptor> Processors => _service.Processors;

    /// <summary>Creates a trusted document from bytes and recognizes its text.</summary>
    public Task<Res<OcrRecognitionResult>> RecognizeAsync(
        string processorId,
        ReadOnlyMemory<byte> content,
        string fileName,
        OcrRecognitionOptions? options = null,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            processorId,
            () => _service.RecognizeAsync(
                processorId,
                content,
                fileName,
                options,
                progress,
                cancellationToken),
            cancellationToken);

    /// <summary>Recognizes one trusted request through the selected processor.</summary>
    public Task<Res<OcrRecognitionResult>> RecognizeAsync(
        string processorId,
        OcrRecognitionRequest request,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteAsync(
            processorId,
            () => _service.RecognizeAsync(processorId, request, progress, cancellationToken),
            cancellationToken);
    }

    /// <summary>Checks readiness of one recognition processor.</summary>
    public async ValueTask<Res<OcrProcessorHealth>> CheckHealthAsync(
        string processorId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return new Res<OcrProcessorHealth>(
                await _service.CheckHealthAsync(processorId, cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OcrException exception)
        {
            LogRejected(_logger, exception, processorId, "health check");
            return OcrFacadeSupport.Failure<OcrProcessorHealth>(exception.Message, exception.ErrorCode);
        }
        catch (Exception exception)
        {
            LogUnexpected(_logger, exception, processorId, "health check");
            return OcrFacadeSupport.Failure<OcrProcessorHealth>(
                "The OCR processor health check failed unexpectedly.",
                OcrErrorCode.ProcessorFailure);
        }
    }

    private async Task<Res<OcrRecognitionResult>> ExecuteAsync(
        string processorId,
        Func<Task<OcrRecognitionResult>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return new Res<OcrRecognitionResult>(await operation().ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OcrException exception)
        {
            LogRejected(_logger, exception, processorId, "recognition");
            return OcrFacadeSupport.Failure<OcrRecognitionResult>(exception.Message, exception.ErrorCode);
        }
        catch (Exception exception)
        {
            LogUnexpected(_logger, exception, processorId, "recognition");
            return OcrFacadeSupport.Failure<OcrRecognitionResult>(
                "The OCR processor failed unexpectedly.",
                OcrErrorCode.ProcessorFailure);
        }
    }

    [LoggerMessage(1001, LogLevel.Warning, "OCR processor {ProcessorId} rejected a {Operation} operation.")]
    private static partial void LogRejected(
        ILogger logger,
        Exception exception,
        string processorId,
        string operation);

    [LoggerMessage(1002, LogLevel.Error, "OCR processor {ProcessorId} failed unexpectedly during {Operation}.")]
    private static partial void LogUnexpected(
        ILogger logger,
        Exception exception,
        string processorId,
        string operation);
}
