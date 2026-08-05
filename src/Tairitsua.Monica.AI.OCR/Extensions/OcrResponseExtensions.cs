using System.Collections.Generic;
using System.Dynamic;
using System.Text.Json;
using Monica.Core.Results;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;

namespace Tairitsua.Monica.AI.OCR.Extensions;

/// <summary>Provides stable OCR failure metadata for Monica result envelopes.</summary>
public static class OcrResponseExtensions
{
    /// <summary>Gets the metadata key that carries an <see cref="OcrErrorCode"/> name.</summary>
    public const string ErrorCodeMetadataKey = "ocrErrorCode";

    /// <summary>Gets the metadata key that carries an <see cref="OcrLimitViolation"/>.</summary>
    public const string LimitViolationMetadataKey = "ocrLimitViolation";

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

    /// <summary>Attempts to read structured resource-limit details from a Monica result.</summary>
    public static bool TryGetOcrLimitViolation(this Res response, out OcrLimitViolation? limitViolation)
    {
        ArgumentNullException.ThrowIfNull(response);
        return TryGetOcrLimitViolation(response.Metadata, out limitViolation);
    }

    /// <summary>Attempts to read structured resource-limit details from a typed Monica result.</summary>
    public static bool TryGetOcrLimitViolation<T>(
        this Res<T> response,
        out OcrLimitViolation? limitViolation)
    {
        ArgumentNullException.ThrowIfNull(response);
        return TryGetOcrLimitViolation(response.Metadata, out limitViolation);
    }

    internal static Res<T> WithOcrFailure<T>(
        this Res<T> response,
        OcrErrorCode errorCode,
        OcrLimitViolation? limitViolation)
    {
        response.Metadata ??= new ExpandoObject();
        var metadata = (IDictionary<string, object?>)response.Metadata;
        metadata[ErrorCodeMetadataKey] = errorCode.ToString();
        if (limitViolation is not null)
        {
            IDictionary<string, object?> serialized = new ExpandoObject();
            serialized[nameof(OcrLimitViolation.Kind).ToLowerInvariant()] = limitViolation.Kind.ToString();
            serialized[nameof(OcrLimitViolation.Limit).ToLowerInvariant()] = limitViolation.Limit;
            if (limitViolation.Actual is { } actual)
            {
                serialized[nameof(OcrLimitViolation.Actual).ToLowerInvariant()] = actual;
            }

            metadata[LimitViolationMetadataKey] = serialized;
        }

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

    private static bool TryGetOcrLimitViolation(
        ExpandoObject? metadata,
        out OcrLimitViolation? limitViolation)
    {
        limitViolation = null;
        if (metadata is null ||
            !((IDictionary<string, object?>)metadata).TryGetValue(LimitViolationMetadataKey, out var value))
        {
            return false;
        }

        if (value is OcrLimitViolation typed)
        {
            limitViolation = typed;
            return true;
        }

        return value switch
        {
            JsonElement { ValueKind: JsonValueKind.Object } element =>
                TryParse(element, out limitViolation),
            IDictionary<string, object?> dictionary =>
                TryParse(dictionary, out limitViolation),
            _ => false
        };
    }

    private static bool TryParse(JsonElement element, out OcrLimitViolation? limitViolation)
    {
        limitViolation = null;
        if (!element.TryGetProperty("kind", out var kindElement) ||
            !element.TryGetProperty("limit", out var limitElement) ||
            !TryParseKind(kindElement, out var kind) ||
            !TryParseInteger(limitElement, out var limit) ||
            limit <= 0)
        {
            return false;
        }

        long? actual = null;
        if (element.TryGetProperty("actual", out var actualElement) &&
            actualElement.ValueKind != JsonValueKind.Null)
        {
            if (!TryParseInteger(actualElement, out var observed) || observed <= limit)
            {
                return false;
            }

            actual = observed;
        }

        limitViolation = new OcrLimitViolation(kind, limit, actual);
        return true;
    }

    private static bool TryParse(
        IDictionary<string, object?> dictionary,
        out OcrLimitViolation? limitViolation)
    {
        limitViolation = null;
        if (!dictionary.TryGetValue("kind", out var kindValue) ||
            !dictionary.TryGetValue("limit", out var limitValue) ||
            !TryParseKind(kindValue, out var kind) ||
            !TryParseInteger(limitValue, out var limit) ||
            limit <= 0)
        {
            return false;
        }

        long? actual = null;
        if (dictionary.TryGetValue("actual", out var actualValue) && actualValue is not null)
        {
            if (!TryParseInteger(actualValue, out var observed) || observed <= limit)
            {
                return false;
            }

            actual = observed;
        }

        limitViolation = new OcrLimitViolation(kind, limit, actual);
        return true;
    }

    private static bool TryParseKind(object? value, out OcrLimitKind kind)
    {
        kind = default;
        return value switch
        {
            OcrLimitKind typed when Enum.IsDefined(typed) => Assign(typed, out kind),
            string text => Enum.TryParse(text, ignoreCase: false, out kind) && Enum.IsDefined(kind),
            JsonElement { ValueKind: JsonValueKind.String } element =>
                Enum.TryParse(element.GetString(), ignoreCase: false, out kind) && Enum.IsDefined(kind),
            _ => false
        };
    }

    private static bool TryParseInteger(object? value, out long result)
    {
        result = default;
        return value switch
        {
            byte number => Assign(number, out result),
            short number => Assign(number, out result),
            int number => Assign(number, out result),
            long number => Assign(number, out result),
            JsonElement { ValueKind: JsonValueKind.Number } element => element.TryGetInt64(out result),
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

    private static bool Assign(OcrLimitKind value, out OcrLimitKind kind)
    {
        kind = value;
        return true;
    }

    private static bool Assign(long value, out long result)
    {
        result = value;
        return true;
    }
}
