using Tairitsua.Monica.AI.OCR.Models;

namespace Tairitsua.Monica.AI.OCR.Abstractions;

/// <summary>Defines identity and health behavior shared by every OCR processor.</summary>
public interface IOcrProcessor
{
    /// <summary>Gets the processor identity and typed capabilities.</summary>
    OcrProcessorDescriptor Descriptor { get; }

    /// <summary>Checks whether the processor is ready to accept work.</summary>
    ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default);
}
