using Monica.Core.Results;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Extensions;
using Tairitsua.Monica.AI.OCR.Models;

namespace Tairitsua.Monica.AI.OCR.Facades;

internal static class OcrFacadeSupport
{
    internal static Res<T> Failure<T>(
        string message,
        OcrErrorCode errorCode,
        OcrLimitViolation? limitViolation = null) =>
        new Res<T>(message, MapStatus(errorCode)).WithOcrFailure(errorCode, limitViolation);

    private static ResStatus MapStatus(OcrErrorCode errorCode) => errorCode switch
    {
        OcrErrorCode.InvalidInput or OcrErrorCode.OperationNotSupported => ResStatus.BadRequest,
        OcrErrorCode.PayloadTooLarge => ResStatus.PayloadTooLarge,
        OcrErrorCode.UnsupportedFormat => ResStatus.UnsupportedMediaType,
        OcrErrorCode.ProcessorNotFound => ResStatus.NotFound,
        OcrErrorCode.ProcessorUnavailable or
        OcrErrorCode.ProcessorTimeout or
        OcrErrorCode.InvalidProcessorResponse or
        OcrErrorCode.ProcessorFailure => ResStatus.InternalError,
        _ => ResStatus.InternalError
    };
}
