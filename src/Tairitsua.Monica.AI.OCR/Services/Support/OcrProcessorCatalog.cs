using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Options;
using Tairitsua.Monica.AI.OCR.Abstractions;

namespace Tairitsua.Monica.AI.OCR.Services.Support;

internal sealed class OcrProcessorCatalog : IOcrProcessorCatalog
{
    private readonly FrozenDictionary<string, IOcrProcessor> _processorsById;

    public OcrProcessorCatalog(IEnumerable<IOcrProcessor> processors)
    {
        ArgumentNullException.ThrowIfNull(processors);
        var snapshot = processors
            .OrderBy(static processor => processor.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var byId = new Dictionary<string, IOcrProcessor>(StringComparer.OrdinalIgnoreCase);
        foreach (var processor in snapshot)
        {
            ValidateInterfaceCapabilities(processor);
            if (!byId.TryAdd(processor.Descriptor.Id, processor))
            {
                throw new InvalidOperationException(
                    $"OCR processor ID '{processor.Descriptor.Id}' is registered more than once.");
            }
        }

        Processors = new ReadOnlyCollection<IOcrProcessor>(snapshot);
        _processorsById = byId.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<IOcrProcessor> Processors { get; }

    public bool TryGetProcessor(
        string processorId,
        [NotNullWhen(true)] out IOcrProcessor? processor)
    {
        if (string.IsNullOrWhiteSpace(processorId))
        {
            processor = null;
            return false;
        }

        return _processorsById.TryGetValue(processorId.Trim(), out processor);
    }

    private static void ValidateInterfaceCapabilities(IOcrProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        var recognizes = processor is IOcrRecognizer;
        var parses = processor is IDocumentParser;
        if (!recognizes && !parses)
        {
            throw new InvalidOperationException(
                $"OCR processor '{processor.Descriptor.Id}' must implement IOcrRecognizer, IDocumentParser, or both.");
        }

        if (recognizes != (processor.Descriptor.Capabilities.Recognition is not null) ||
            parses != (processor.Descriptor.Capabilities.DocumentParsing is not null))
        {
            throw new InvalidOperationException(
                $"OCR processor '{processor.Descriptor.Id}' interfaces do not match its declared capabilities.");
        }
    }
}

internal sealed class OcrProcessorCatalogValidationOptions;

internal sealed class OcrProcessorCatalogStartupValidator(IOcrProcessorCatalog catalog)
    : IValidateOptions<OcrProcessorCatalogValidationOptions>
{
    public ValidateOptionsResult Validate(string? name, OcrProcessorCatalogValidationOptions options)
    {
        _ = catalog.Processors;
        return ValidateOptionsResult.Success;
    }
}
