using AwesomeAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.State;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.Support;

namespace Test.Tairitsua.Monica.AI.OCR.UI;

public sealed class OcrWorkbenchBrowserSessionTests
{
    [Fact]
    public async Task DisposeReleasesBothBrowserReferences()
    {
        var runtime = new ControlledJsRuntime();
        var browser = new OcrWorkbenchBrowserSession(runtime);
        await browser.InitializeAsync(
            default(ElementReference),
            TestContext.Current.CancellationToken);

        await browser.DisposeAsync();

        runtime.Module.DisposeCount.Should().Be(1);
        runtime.Session.DisposeCount.Should().Be(1);
        runtime.Session.DisposeInvocationCount.Should().Be(1);
        browser.IsReady.Should().BeFalse();
    }

    [Fact]
    public async Task LateImportIsObservedAndDisposedAfterComponentTeardown()
    {
        var runtime = new ControlledJsRuntime { PauseImport = true };
        var browser = new OcrWorkbenchBrowserSession(runtime);
        var initialization = browser.InitializeAsync(
            default(ElementReference),
            TestContext.Current.CancellationToken).AsTask();
        await runtime.ImportStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        var disposal = browser.DisposeAsync().AsTask();
        runtime.ReleaseImport.TrySetResult();
        await Task.WhenAll(initialization, disposal);

        runtime.Module.DisposeCount.Should().Be(1);
        runtime.Session.DisposeCount.Should().Be(0);
        browser.IsReady.Should().BeFalse();
    }

    [Fact]
    public async Task ClipboardPayloadLargerThanHubMessageLimitUsesAJsStreamReference()
    {
        var content = Enumerable.Range(0, 128 * 1024)
            .Select(static index => (byte)(index % 251))
            .ToArray();
        var runtime = new StreamingJsRuntime(content);
        await using var browser = new OcrWorkbenchBrowserSession(runtime);
        await browser.InitializeAsync(
            default(ElementReference),
            TestContext.Current.CancellationToken);

        var clipboard = await browser.ReadClipboardImageAsync(
            20 * 1024 * 1024,
            TestContext.Current.CancellationToken);

        clipboard.Should().NotBeNull();
        clipboard!.Outcome.Should().Be("success");
        clipboard.Content.Should().Equal(content);
        runtime.ContentReference.OpenCount.Should().Be(1);
        runtime.ContentReference.DisposeCount.Should().Be(1);
        runtime.ContentReference.OpenedStream.DisposeCount.Should().Be(1);
        runtime.Session.InvocationArguments["readClipboardImage"].Should().BeEmpty();
    }

    [Fact]
    public async Task ExportPayloadLargerThanHubMessageLimitUsesOneDotNetStreamReference()
    {
        var content = Enumerable.Range(0, 128 * 1024)
            .Select(static index => (byte)(index % 239))
            .ToArray();
        var runtime = new StreamingJsRuntime([]);
        await using var browser = new OcrWorkbenchBrowserSession(runtime);
        await browser.InitializeAsync(
            default(ElementReference),
            TestContext.Current.CancellationToken);
        var export = new OcrExportFile(
            "canonical-json",
            OcrExportKind.CanonicalJson,
            "result.json",
            "application/json",
            content);

        await browser.DownloadAsync(export, TestContext.Current.CancellationToken);

        runtime.Session.DownloadedContent.Should().Equal(content);
        var arguments = runtime.Session.InvocationArguments["download"];
        arguments.Should().HaveCount(3);
        arguments[0].Should().Be("result.json");
        arguments[1].Should().Be("application/json");
        arguments[2].Should().BeOfType<DotNetStreamReference>();
        arguments.Should().NotContain(static argument => argument is byte[]);
        ((DotNetStreamReference)arguments[2]!).Stream.CanRead.Should().BeFalse();
    }

    [Fact]
    public async Task OversizedClipboardStreamIsRejectedAndDisposedBeforeOpening()
    {
        var runtime = new StreamingJsRuntime(new byte[64 * 1024]);
        await using var browser = new OcrWorkbenchBrowserSession(runtime);
        await browser.InitializeAsync(
            default(ElementReference),
            TestContext.Current.CancellationToken);

        var clipboard = await browser.ReadClipboardImageAsync(
            32 * 1024,
            TestContext.Current.CancellationToken);

        clipboard.Should().NotBeNull();
        clipboard!.Outcome.Should().Be("too-large");
        clipboard.Content.Should().BeNull();
        runtime.ContentReference.OpenCount.Should().Be(0);
        runtime.ContentReference.DisposeCount.Should().Be(1);
    }

    private sealed class ControlledJsRuntime : IJSRuntime
    {
        public ControlledJsObjectReference Session { get; } = new();

        public ControlledJsObjectReference Module { get; }

        public bool PauseImport { get; init; }

        public TaskCompletionSource ImportStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseImport { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ControlledJsRuntime()
        {
            Module = new ControlledJsObjectReference(Session);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public async ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            identifier.Should().Be("import");
            ImportStarted.TrySetResult();
            if (PauseImport)
            {
                await ReleaseImport.Task.WaitAsync(cancellationToken);
            }

            return (TValue)(object)Module;
        }
    }

    private sealed class ControlledJsObjectReference(IJSObjectReference? createdSession = null)
        : IJSObjectReference
    {
        public int DisposeCount { get; private set; }

        public int DisposeInvocationCount { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            if (identifier == "dispose" && createdSession is null)
            {
                DisposeInvocationCount++;
                return ValueTask.FromResult(default(TValue)!);
            }

            identifier.Should().Be("create");
            createdSession.Should().NotBeNull();
            return ValueTask.FromResult((TValue)(object)createdSession!);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StreamingJsRuntime : IJSRuntime
    {
        public StreamingJsRuntime(byte[] clipboardContent)
        {
            ContentReference = new TrackingJsStreamReference(clipboardContent);
            Session = new StreamingJsObjectReference(ContentReference);
            Module = new StreamingJsObjectReference(createdSession: Session);
        }

        public StreamingJsObjectReference Module { get; }

        public StreamingJsObjectReference Session { get; }

        public TrackingJsStreamReference ContentReference { get; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            identifier.Should().Be("import");
            return ValueTask.FromResult((TValue)(object)Module);
        }
    }

    private sealed class StreamingJsObjectReference(
        TrackingJsStreamReference? clipboardContent = null,
        IJSObjectReference? createdSession = null) : IJSObjectReference
    {
        public Dictionary<string, object?[]> InvocationArguments { get; } = new(StringComparer.Ordinal);

        public byte[]? DownloadedContent { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? args)
        {
            var arguments = args ?? [];
            InvocationArguments[identifier] = arguments;
            return identifier switch
            {
                "create" when createdSession is not null =>
                    ValueTask.FromResult((TValue)(object)createdSession),
                "readClipboardImage" when clipboardContent is not null =>
                    ValueTask.FromResult((TValue)(object)new OcrClipboardImageTransfer(
                        "success",
                        "clipboard-image.png",
                        "image/png",
                        clipboardContent)),
                "download" => CompleteDownload<TValue>(arguments),
                "dispose" => ValueTask.FromResult(default(TValue)!),
                _ => throw new InvalidOperationException($"Unexpected JS invocation '{identifier}'.")
            };
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private ValueTask<TValue> CompleteDownload<TValue>(object?[] arguments)
        {
            var contentReference = arguments[2].Should().BeOfType<DotNetStreamReference>().Subject;
            using var destination = new MemoryStream();
            contentReference.Stream.CopyTo(destination);
            DownloadedContent = destination.ToArray();
            return ValueTask.FromResult(default(TValue)!);
        }
    }

    private sealed class TrackingJsStreamReference(byte[] content) : IJSStreamReference
    {
        public long Length => content.LongLength;

        public int OpenCount { get; private set; }

        public int DisposeCount { get; private set; }

        public TrackingMemoryStream OpenedStream { get; } = new(content);

        public ValueTask<Stream> OpenReadStreamAsync(
            long maxAllowedSize = 512_000,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxAllowedSize, Length);

            cancellationToken.ThrowIfCancellationRequested();
            OpenCount++;
            return ValueTask.FromResult<Stream>(OpenedStream);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TrackingMemoryStream(byte[] content) : MemoryStream(content, writable: false)
    {
        public int DisposeCount { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposeCount++;
            }

            base.Dispose(disposing);
        }
    }
}
