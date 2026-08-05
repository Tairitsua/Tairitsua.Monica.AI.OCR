using Microsoft.Extensions.Options;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.Modules;

namespace Tairitsua.Monica.AI.OCR.Services.Support;

internal sealed class OcrProcessorResolver(
    IOcrProcessorCatalog catalog,
    IOptions<ModuleOcrOption> options)
{
    private readonly ModuleOcrOption _options = options.Value;

    public IReadOnlyList<OcrProcessorDescriptor> GetDescriptors<TProcessor>()
        where TProcessor : class, IOcrProcessor =>
        catalog.Processors
            .OfType<TProcessor>()
            .Select(static processor => processor.Descriptor)
            .ToArray();

    public TProcessor Resolve<TProcessor>(string processorId)
        where TProcessor : class, IOcrProcessor
    {
        if (!catalog.TryGetProcessor(processorId, out var processor))
        {
            throw new OcrException(
                OcrErrorCode.ProcessorNotFound,
                $"OCR processor '{processorId}' is not registered.");
        }

        return processor as TProcessor
            ?? throw new OcrException(
                OcrErrorCode.OperationNotSupported,
                $"OCR processor '{processor.Descriptor.Id}' does not support the requested operation.");
    }

    public OcrDocument CreateDocument(ReadOnlyMemory<byte> content, string fileName)
    {
        if (content.IsEmpty || string.IsNullOrWhiteSpace(fileName))
        {
            throw new OcrException(OcrErrorCode.InvalidInput, "Provide a non-empty OCR document and file name.");
        }

        ValidateInputLength(content.Length);
        try
        {
            return OcrDocument.Create(content.Span, fileName);
        }
        catch (ArgumentException exception)
        {
            throw new OcrException(
                OcrErrorCode.UnsupportedFormat,
                "The OCR document format is not supported.",
                exception);
        }
    }

    public void ValidateDocument(OcrDocument document) => ValidateInputLength(document.Length);

    public void ValidatePageCount(int pageCount)
    {
        if (pageCount > _options.MaximumPageCount)
        {
            throw new OcrException(
                OcrErrorCode.PayloadTooLarge,
                $"The OCR result exceeds the configured {_options.MaximumPageCount} page limit.",
                new OcrLimitViolation(
                    OcrLimitKind.PageCount,
                    _options.MaximumPageCount,
                    pageCount));
        }
    }

    public static void ValidateResultProcessor(
        OcrProcessorDescriptor expected,
        OcrProcessorDescriptor actual)
    {
        if (!ReferenceEquals(expected, actual))
        {
            throw new OcrException(
                OcrErrorCode.InvalidProcessorResponse,
                $"OCR processor '{expected.Id}' returned a result with an unregistered processor descriptor.");
        }
    }

    private void ValidateInputLength(int length)
    {
        if (length > _options.MaximumInputBytes)
        {
            throw new OcrException(
                OcrErrorCode.PayloadTooLarge,
                $"The OCR input exceeds the configured {_options.MaximumInputBytes} byte limit.",
                new OcrLimitViolation(
                    OcrLimitKind.InputBytes,
                    _options.MaximumInputBytes,
                    length));
        }
    }
}
