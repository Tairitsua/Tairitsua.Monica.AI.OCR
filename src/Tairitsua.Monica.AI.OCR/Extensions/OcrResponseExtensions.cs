using System.Collections.Generic;
using System.Dynamic;
using System.Text.Json;
using Monica.Core.Results;
using Tairitsua.Monica.AI.OCR.Abstractions;

namespace Tairitsua.Monica.AI.OCR.Extensions;

/// <summary>Provides stable OCR failure metadata for Monica result envelopes.</summary>
public static class OcrResponseExtensions
{
    /// <summary>Gets the metadata key that carries an <see cref="OcrErrorCode"/> name.</summary>
    public const string ErrorCodeMetadataKey = "ocrErrorCode";

    /// <summary>Attempts to read the stable OCR failure category from a Monica result.</summary>
    public static bool TryGetOcrErrorCode(this Res response, out OcrErrorCode errorCode)
    {
        ArgumentNullException.ThrowIfNull(response);
        return TryGetOcrErrorCode(response.Metadata, out errorCode);
    }

    /// <summary>Attempts to read the stable OCR failure category from a typed Monica result.</summary>
    public static bool TryGetOcrErrorCode<T>(this Res<T> response, out OcrErrorCode errorCode)
    {
        ArgumentNullException.ThrowIfNull(response);
        return TryGetOcrErrorCode(response.Metadata, out errorCode);
    }

    internal static Res<T> WithOcrErrorCode<T>(this Res<T> response, OcrErrorCode errorCode)
    {
        response.Metadata ??= new ExpandoObject();
        ((IDictionary<string, object?>)response.Metadata)[ErrorCodeMetadataKey] = errorCode.ToString();
        return response;
    }

    private static bool TryGetOcrErrorCode(ExpandoObject? metadata, out OcrErrorCode errorCode)
    {
        errorCode = default;
        if (metadata is null ||
            !((IDictionary<string, object?>)metadata).TryGetValue(ErrorCodeMetadataKey, out var value))
        {
            return false;
        }

        return value switch
        {
            OcrErrorCode code when Enum.IsDefined(code) => Assign(code, out errorCode),
            string text => TryParse(text, out errorCode),
            JsonElement { ValueKind: JsonValueKind.String } element =>
                TryParse(element.GetString(), out errorCode),
            JsonElement { ValueKind: JsonValueKind.Number } element when element.TryGetInt32(out var number) =>
                TryParse(number, out errorCode),
            int number => TryParse(number, out errorCode),
            _ => false
        };
    }

    private static bool TryParse(string? value, out OcrErrorCode errorCode)
    {
        return Enum.TryParse(value, ignoreCase: false, out errorCode) && Enum.IsDefined(errorCode);
    }

    private static bool TryParse(int value, out OcrErrorCode errorCode)
    {
        errorCode = (OcrErrorCode)value;
        return Enum.IsDefined(errorCode);
    }

    private static bool Assign(OcrErrorCode value, out OcrErrorCode errorCode)
    {
        errorCode = value;
        return true;
    }
}
