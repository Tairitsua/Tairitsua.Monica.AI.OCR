using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

namespace Tairitsua.Monica.AI.OCR.UI.UIOcr.Support;

internal sealed class OcrWorkbenchBrowserSession(IJSRuntime jsRuntime) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IJSObjectReference? _module;
    private IJSObjectReference? _session;
    private int _disposed;

    internal bool IsReady => Volatile.Read(ref _disposed) == 0 && _session is not null;

    internal async ValueTask InitializeAsync(
        ElementReference root,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_session is not null)
            {
                return;
            }

            var module = await jsRuntime.InvokeAsync<IJSObjectReference>(
                "import",
                CancellationToken.None,
                "./_content/Tairitsua.Monica.AI.OCR.UI/ocrWorkbench.js");
            if (Volatile.Read(ref _disposed) != 0)
            {
                await DisposeReferenceAsync(module);
                return;
            }

            IJSObjectReference session;
            try
            {
                session = await module.InvokeAsync<IJSObjectReference>(
                    "create",
                    CancellationToken.None,
                    root);
            }
            catch
            {
                await DisposeReferenceAsync(module);
                throw;
            }
            if (Volatile.Read(ref _disposed) != 0)
            {
                await DisposeReferenceAsync(session);
                await DisposeReferenceAsync(module);
                return;
            }

            _module = module;
            _session = session;
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async ValueTask<OcrClipboardImage?> ReadClipboardImageAsync(
        int maximumInputBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumInputBytes);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var session = _session ?? throw new InvalidOperationException(
                "The OCR browser session has not been initialized.");
            var transfer = await session.InvokeAsync<OcrClipboardImageTransfer?>(
                "readClipboardImage",
                cancellationToken);
            if (transfer?.Content is null)
            {
                return transfer is null
                    ? null
                    : new OcrClipboardImage(transfer.Outcome, transfer.FileName, transfer.MediaType, null);
            }

            await using var contentReference = transfer.Content;
            if (!string.Equals(transfer.Outcome, "success", StringComparison.Ordinal))
            {
                return new OcrClipboardImage(transfer.Outcome, transfer.FileName, transfer.MediaType, null);
            }

            if (contentReference.Length < 0)
            {
                return new OcrClipboardImage("failed", transfer.FileName, transfer.MediaType, null);
            }

            if (contentReference.Length > maximumInputBytes)
            {
                return new OcrClipboardImage("too-large", transfer.FileName, transfer.MediaType, null);
            }

            await using var source = await contentReference.OpenReadStreamAsync(
                maximumInputBytes,
                cancellationToken);
            using var destination = new MemoryStream(checked((int)contentReference.Length));
            await source.CopyToAsync(destination, cancellationToken);
            if (destination.Length != contentReference.Length)
            {
                return new OcrClipboardImage("failed", transfer.FileName, transfer.MediaType, null);
            }

            return new OcrClipboardImage(
                transfer.Outcome,
                transfer.FileName,
                transfer.MediaType,
                destination.ToArray());
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async ValueTask DownloadAsync(
        OcrExportFile export,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(export);
        using var content = new MemoryStream(export.Content, writable: false);
        using var contentReference = new DotNetStreamReference(content);
        await InvokeVoidAsync(
            "download",
            cancellationToken,
            export.FileName,
            export.MediaType,
            contentReference);
    }

    internal ValueTask ScrollToElementAsync(
        string elementId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(elementId);
        return InvokeVoidAsync("scrollToElement", cancellationToken, elementId);
    }

    internal ValueTask<OcrViewportMeasurement> MeasureAsync(
        ElementReference element,
        CancellationToken cancellationToken = default) =>
        InvokeAsync<OcrViewportMeasurement>("measure", cancellationToken, element);

    internal ValueTask CapturePointerAsync(
        ElementReference element,
        long pointerId,
        CancellationToken cancellationToken = default) =>
        InvokeVoidAsync("capturePointer", cancellationToken, element, pointerId);

    internal ValueTask ReleasePointerAsync(
        ElementReference element,
        long pointerId,
        CancellationToken cancellationToken = default) =>
        InvokeVoidAsync("releasePointer", cancellationToken, element, pointerId);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _gate.WaitAsync();
        try
        {
            var session = Interlocked.Exchange(ref _session, null);
            var module = Interlocked.Exchange(ref _module, null);
            await DisposeBrowserSessionAsync(session);
            await DisposeReferenceAsync(session);
            await DisposeReferenceAsync(module);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask<T> InvokeAsync<T>(
        string identifier,
        CancellationToken cancellationToken,
        params object?[] arguments)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var session = _session ?? throw new InvalidOperationException(
                "The OCR browser session has not been initialized.");
            return await session.InvokeAsync<T>(identifier, cancellationToken, arguments);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask InvokeVoidAsync(
        string identifier,
        CancellationToken cancellationToken,
        params object?[] arguments)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var session = _session ?? throw new InvalidOperationException(
                "The OCR browser session has not been initialized.");
            await session.InvokeVoidAsync(identifier, cancellationToken, arguments);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async ValueTask DisposeReferenceAsync(IJSObjectReference? reference)
    {
        if (reference is null)
        {
            return;
        }

        try
        {
            await reference.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The circuit already owns the disconnected browser-side resources.
        }
    }

    private static async ValueTask DisposeBrowserSessionAsync(IJSObjectReference? session)
    {
        if (session is null)
        {
            return;
        }

        try
        {
            await session.InvokeVoidAsync("dispose");
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or ObjectDisposedException)
        {
            // The disconnected circuit or disposed proxy already released browser resources.
        }
    }
}

internal sealed record OcrClipboardImage(
    string Outcome,
    string? FileName,
    string? MediaType,
    byte[]? Content);

internal sealed record OcrClipboardImageTransfer(
    string Outcome,
    string? FileName,
    string? MediaType,
    IJSStreamReference? Content);

internal readonly record struct OcrViewportMeasurement(double Width, double Height);
