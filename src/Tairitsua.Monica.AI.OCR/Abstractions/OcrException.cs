using Tairitsua.Monica.AI.OCR.Models;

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

    /// <summary>Creates an OCR exception for a structured resource-limit violation.</summary>
    public OcrException(
        OcrErrorCode errorCode,
        string message,
        OcrLimitViolation limitViolation)
        : base(message)
    {
        EnsureLimitError(errorCode);
        ErrorCode = errorCode;
        LimitViolation = limitViolation ?? throw new ArgumentNullException(nameof(limitViolation));
    }

    /// <summary>Creates an OCR exception while retaining an internal cause.</summary>
    public OcrException(OcrErrorCode errorCode, string message, Exception innerException)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    /// <summary>Creates an OCR exception for a structured resource-limit violation while retaining an internal cause.</summary>
    public OcrException(
        OcrErrorCode errorCode,
        string message,
        OcrLimitViolation limitViolation,
        Exception innerException)
        : base(message, innerException)
    {
        EnsureLimitError(errorCode);
        ErrorCode = errorCode;
        LimitViolation = limitViolation ?? throw new ArgumentNullException(nameof(limitViolation));
    }

    /// <summary>Gets the stable failure category.</summary>
    public OcrErrorCode ErrorCode { get; }

    /// <summary>Gets structured resource-limit details when <see cref="ErrorCode"/> is <see cref="OcrErrorCode.PayloadTooLarge"/>.</summary>
    public OcrLimitViolation? LimitViolation { get; }

    private static void EnsureLimitError(OcrErrorCode errorCode)
    {
        if (errorCode != OcrErrorCode.PayloadTooLarge)
        {
            throw new ArgumentException(
                "A limit violation can only accompany a payload-too-large OCR error.",
                nameof(errorCode));
        }
    }
}
