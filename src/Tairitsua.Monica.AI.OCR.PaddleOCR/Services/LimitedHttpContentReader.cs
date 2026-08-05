using Tairitsua.Monica.AI.OCR.Abstractions;

namespace Tairitsua.Monica.AI.OCR.PaddleOCR.Services;

internal static class LimitedHttpContentReader
{
    public static async Task<byte[]> ReadAsync(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is { } declaredLength && declaredLength > maximumBytes)
        {
            throw InvalidResponse();
        }

        await using var source = await content.ReadAsStreamAsync(cancellationToken);
        using var destination = new MemoryStream(Math.Min(maximumBytes, 64 * 1024));
        var buffer = new byte[16 * 1024];

        while (true)
        {
            var remaining = maximumBytes - checked((int)destination.Length);
            var read = await source.ReadAsync(
                buffer.AsMemory(0, remaining >= buffer.Length ? buffer.Length : remaining + 1),
                cancellationToken);
            if (read == 0)
            {
                return destination.ToArray();
            }

            if (destination.Length + read > maximumBytes)
            {
                throw InvalidResponse();
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    private static OcrException InvalidResponse() => new(
        OcrErrorCode.InvalidProcessorResponse,
        "The PaddleOCR service response exceeded the configured safety limit.");
}
