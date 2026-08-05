namespace Tairitsua.Monica.AI.OCR.Abstractions;

/// <summary>Identifies stable OCR failure categories independent of a concrete processor.</summary>
public enum OcrErrorCode
{
    /// <summary>The input or request options are invalid.</summary>
    InvalidInput,

    /// <summary>The input exceeds the configured size limit.</summary>
    PayloadTooLarge,

    /// <summary>The input format is not supported.</summary>
    UnsupportedFormat,

    /// <summary>The selected processor was not registered in the current host.</summary>
    ProcessorNotFound,

    /// <summary>The selected processor does not implement the requested operation.</summary>
    OperationNotSupported,

    /// <summary>The processor is not currently reachable or ready.</summary>
    ProcessorUnavailable,

    /// <summary>The processor did not finish before its configured deadline.</summary>
    ProcessorTimeout,

    /// <summary>The processor returned a response or progress sequence that violates its contract.</summary>
    InvalidProcessorResponse,

    /// <summary>The processor rejected or failed the operation.</summary>
    ProcessorFailure
}

/// <summary>Represents a presentation-safe OCR failure.</summary>
public sealed class OcrException : Exception
{
    /// <summary>Creates an OCR exception.</summary>
    public OcrException(OcrErrorCode errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    /// <summary>Creates an OCR exception while retaining an internal cause.</summary>
    public OcrException(OcrErrorCode errorCode, string message, Exception innerException)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    /// <summary>Gets the stable failure category.</summary>
    public OcrErrorCode ErrorCode { get; }
}
