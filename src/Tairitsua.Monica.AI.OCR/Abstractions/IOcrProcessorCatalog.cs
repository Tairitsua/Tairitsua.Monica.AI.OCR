using System.Diagnostics.CodeAnalysis;

namespace Tairitsua.Monica.AI.OCR.Abstractions;

/// <summary>Provides the immutable set of OCR processors composed into one host.</summary>
public interface IOcrProcessorCatalog
{
    /// <summary>Gets processors ordered by stable identifier.</summary>
    IReadOnlyList<IOcrProcessor> Processors { get; }

    /// <summary>Attempts to resolve a processor by its stable identifier.</summary>
    bool TryGetProcessor(
        string processorId,
        [NotNullWhen(true)] out IOcrProcessor? processor);
}
