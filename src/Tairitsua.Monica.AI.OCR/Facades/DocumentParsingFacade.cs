using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core.Results;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.Services;
using Tairitsua.Monica.AI.OCR.Services.Support;

namespace Tairitsua.Monica.AI.OCR.Facades;

/// <summary>Provides presentation-safe access to composed structured-document parsers.</summary>
public sealed partial class DocumentParsingFacade
{
    private readonly ILogger<DocumentParsingFacade> _logger;
    private readonly DocumentParsingService _service;

    /// <summary>Creates a document-parsing Facade.</summary>
    public DocumentParsingFacade(
        IOcrProcessorCatalog catalog,
        IOptions<ModuleOcrOption> options,
        ILogger<DocumentParsingFacade> logger)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _service = new DocumentParsingService(new OcrProcessorResolver(catalog, options));
    }

    /// <summary>Gets processors that implement structured-document parsing.</summary>
    public IReadOnlyList<OcrProcessorDescriptor> Processors => _service.Processors;

    /// <summary>Creates a trusted document from bytes and parses its structure.</summary>
    public Task<Res<DocumentParsingResult>> ParseAsync(
        string processorId,
        ReadOnlyMemory<byte> content,
        string fileName,
        DocumentParsingOptions? options = null,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            processorId,
            () => _service.ParseAsync(
                processorId,
                content,
                fileName,
                options,
                progress,
                cancellationToken),
            cancellationToken);

    /// <summary>Parses one trusted request through the selected processor.</summary>
    public Task<Res<DocumentParsingResult>> ParseAsync(
        string processorId,
        DocumentParsingRequest request,
        IProgress<OcrOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteAsync(
            processorId,
            () => _service.ParseAsync(processorId, request, progress, cancellationToken),
            cancellationToken);
    }

    /// <summary>Checks readiness of one document-parsing processor.</summary>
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
                "The document parser health check failed unexpectedly.",
                OcrErrorCode.ProcessorFailure);
        }
    }

    private async Task<Res<DocumentParsingResult>> ExecuteAsync(
        string processorId,
        Func<Task<DocumentParsingResult>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return new Res<DocumentParsingResult>(await operation().ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OcrException exception)
        {
            LogRejected(_logger, exception, processorId, "document parsing");
            return OcrFacadeSupport.Failure<DocumentParsingResult>(exception.Message, exception.ErrorCode);
        }
        catch (Exception exception)
        {
            LogUnexpected(_logger, exception, processorId, "document parsing");
            return OcrFacadeSupport.Failure<DocumentParsingResult>(
                "The document parser failed unexpectedly.",
                OcrErrorCode.ProcessorFailure);
        }
    }

    [LoggerMessage(1101, LogLevel.Warning, "OCR processor {ProcessorId} rejected a {Operation} operation.")]
    private static partial void LogRejected(
        ILogger logger,
        Exception exception,
        string processorId,
        string operation);

    [LoggerMessage(1102, LogLevel.Error, "OCR processor {ProcessorId} failed unexpectedly during {Operation}.")]
    private static partial void LogUnexpected(
        ILogger logger,
        Exception exception,
        string processorId,
        string operation);
}
