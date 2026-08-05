using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core.Results;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Extensions;
using Tairitsua.Monica.AI.OCR.Facades;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.Modules;
using Test.Tairitsua.Monica.AI.OCR.Support;

namespace Test.Tairitsua.Monica.AI.OCR.Facades;

public sealed class OcrRecognitionFacadeTests
{
    [Fact]
    public async Task RecognizeAsyncSelectsProcessorAndCompletesStageLocalProgress()
    {
        var processor = new StubRecognizer
        {
            ReportProgress = progress =>
            {
                progress.Report(new OcrOperationProgress(
                    OcrOperationStage.Uploading,
                    OcrProgressAccuracy.Measured,
                    TimeSpan.FromMilliseconds(10),
                    completedUnits: 3,
                    totalUnits: 3,
                    unit: OcrProgressUnit.Bytes));
                progress.Report(new OcrOperationProgress(
                    OcrOperationStage.Queued,
                    OcrProgressAccuracy.Indeterminate,
                    TimeSpan.FromMilliseconds(11)));
                progress.Report(new OcrOperationProgress(
                    OcrOperationStage.Analyzing,
                    OcrProgressAccuracy.Measured,
                    TimeSpan.FromMilliseconds(20),
                    completedUnits: 1,
                    totalUnits: 2,
                    unit: OcrProgressUnit.Pages,
                    estimatedRemaining: TimeSpan.FromMilliseconds(20)));
                progress.Report(new OcrOperationProgress(
                    OcrOperationStage.Analyzing,
                    OcrProgressAccuracy.Measured,
                    TimeSpan.FromMilliseconds(40),
                    completedUnits: 2,
                    totalUnits: 2,
                    unit: OcrProgressUnit.Pages));
            }
        };
        var progress = new RecordingProgress();
        var facade = CreateFacade(processor);

        var response = await facade.RecognizeAsync(
            processor.Descriptor.Id,
            OcrTestData.JpegDocument().ToArray(),
            "sample.jpg",
            progress: progress,
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.Ok);
        response.Data!.FullText.Should().Be("Hello");
        processor.CallCount.Should().Be(1);
        progress.Observations.Select(static item => item.Stage).Should().Equal(
            OcrOperationStage.Uploading,
            OcrOperationStage.Queued,
            OcrOperationStage.Analyzing,
            OcrOperationStage.Analyzing,
            OcrOperationStage.Completed);
    }

    [Fact]
    public async Task RecognizeAsyncMapsWithinStageProgressRegressionToInvalidResponse()
    {
        var processor = new StubRecognizer
        {
            ReportProgress = progress =>
            {
                progress.Report(new OcrOperationProgress(
                    OcrOperationStage.Analyzing,
                    OcrProgressAccuracy.Measured,
                    TimeSpan.FromSeconds(1),
                    completedUnits: 2,
                    totalUnits: 3,
                    unit: OcrProgressUnit.Pages));
                progress.Report(new OcrOperationProgress(
                    OcrOperationStage.Analyzing,
                    OcrProgressAccuracy.Measured,
                    TimeSpan.FromSeconds(2),
                    completedUnits: 1,
                    totalUnits: 3,
                    unit: OcrProgressUnit.Pages));
            }
        };
        var facade = CreateFacade(processor);

        var response = await facade.RecognizeAsync(
            processor.Descriptor.Id,
            new OcrRecognitionRequest(OcrTestData.JpegDocument()),
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.InternalError);
        response.TryGetOcrErrorCode(out var errorCode).Should().BeTrue();
        errorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task RecognizeAsyncRejectsProgressBeyondRegisteredCapabilities()
    {
        var descriptor = CreateRecognitionDescriptor(
            new OcrExecutionCapabilities(
                supportsCancellation: true,
                OcrProgressAccuracy.Measured,
                OcrProgressUnit.Pages,
                supportsEstimatedRemainingTime: false));
        var processor = new StubRecognizer(descriptor)
        {
            ReportProgress = progress => progress.Report(new OcrOperationProgress(
                OcrOperationStage.Analyzing,
                OcrProgressAccuracy.Measured,
                TimeSpan.FromSeconds(1),
                completedUnits: 1,
                totalUnits: 2,
                unit: OcrProgressUnit.Pages,
                estimatedRemaining: TimeSpan.FromSeconds(1)))
        };

        var response = await CreateFacade(processor).RecognizeAsync(
            descriptor.Id,
            new OcrRecognitionRequest(OcrTestData.JpegDocument()),
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.InternalError);
        response.TryGetOcrErrorCode(out var errorCode).Should().BeTrue();
        errorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task RecognizeAsyncRejectsSameIdDescriptorSubstitution()
    {
        var registered = OcrTestData.RecognitionDescriptor(returnsConfidence: false);
        var substituted = OcrTestData.RecognitionDescriptor(registered.Id, returnsConfidence: true);
        var processor = new StubRecognizer(registered) { ResultDescriptor = substituted };

        var response = await CreateFacade(processor).RecognizeAsync(
            registered.Id,
            new OcrRecognitionRequest(OcrTestData.JpegDocument()),
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.InternalError);
        response.TryGetOcrErrorCode(out var errorCode).Should().BeTrue();
        errorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task HealthCheckRejectsSameIdDescriptorSubstitution()
    {
        var registered = OcrTestData.RecognitionDescriptor();
        var processor = new StubRecognizer(registered)
        {
            HealthDescriptor = OcrTestData.RecognitionDescriptor(registered.Id)
        };

        var response = await CreateFacade(processor).CheckHealthAsync(
            registered.Id,
            TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.InternalError);
        response.TryGetOcrErrorCode(out var errorCode).Should().BeTrue();
        errorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task RecognizeAsyncRejectsUnknownAndParsingOnlyProcessors()
    {
        var parser = new StubParser();
        var facade = CreateFacade(parser);

        var unknown = await facade.RecognizeAsync(
            "missing.processor",
            new OcrRecognitionRequest(OcrTestData.JpegDocument()),
            cancellationToken: TestContext.Current.CancellationToken);
        var wrongOperation = await facade.RecognizeAsync(
            parser.Descriptor.Id,
            new OcrRecognitionRequest(OcrTestData.JpegDocument()),
            cancellationToken: TestContext.Current.CancellationToken);

        unknown.Status.Should().Be(ResStatus.NotFound);
        wrongOperation.Status.Should().Be(ResStatus.BadRequest);
    }

    [Fact]
    public async Task RecognizeAsyncEnforcesInputLimitBeforeCallingProcessor()
    {
        var processor = new StubRecognizer();
        var facade = CreateFacade(processor, new ModuleOcrOption { MaximumInputBytes = 1024 });
        var content = new byte[1025];
        content[0] = 0xFF;
        content[1] = 0xD8;
        content[2] = 0xFF;

        var response = await facade.RecognizeAsync(
            processor.Descriptor.Id,
            content,
            "large.jpg",
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.PayloadTooLarge);
        response.TryGetOcrLimitViolation(out var violation).Should().BeTrue();
        violation.Should().Be(new OcrLimitViolation(OcrLimitKind.InputBytes, 1024, 1025));
        processor.CallCount.Should().Be(0);

        var serialized = JsonSerializer.Serialize(response.Metadata);
        var roundTripped = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(serialized)!;
        var metadata = (IDictionary<string, object?>)response.Metadata!;
        metadata.Clear();
        foreach (var item in roundTripped)
        {
            metadata[item.Key] = item.Value;
        }

        response.TryGetOcrLimitViolation(out violation).Should().BeTrue();
        violation.Should().Be(new OcrLimitViolation(OcrLimitKind.InputBytes, 1024, 1025));
    }

    [Fact]
    public async Task RecognizeAsyncPropagatesCallerCancellation()
    {
        var processor = new StubRecognizer { WaitForCancellation = true };
        var facade = CreateFacade(processor);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var act = () => facade.RecognizeAsync(
            processor.Descriptor.Id,
            new OcrRecognitionRequest(OcrTestData.JpegDocument()),
            cancellationToken: cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task RecognizeAsyncDoesNotExposeUnexpectedExceptionDetails()
    {
        var processor = new StubRecognizer
        {
            Failure = new InvalidOperationException("secret endpoint and local path")
        };
        var facade = CreateFacade(processor);

        var response = await facade.RecognizeAsync(
            processor.Descriptor.Id,
            new OcrRecognitionRequest(OcrTestData.JpegDocument()),
            cancellationToken: TestContext.Current.CancellationToken);

        response.Status.Should().Be(ResStatus.InternalError);
        response.Message.Should().Be("The OCR processor failed unexpectedly.");
        response.Message.Should().NotContain("secret");
    }

    private static OcrRecognitionFacade CreateFacade(
        IOcrProcessor processor,
        ModuleOcrOption? options = null)
    {
        var configuredOptions = options ?? new ModuleOcrOption();
        var services = new ServiceCollection();
        services.AddSingleton<IOcrProcessorCatalog>(new TestCatalog(processor));
        services.AddSingleton(Options.Create(configuredOptions));
        new ModuleOcr(configuredOptions).ConfigureServices(services);
        var service = services
            .BuildServiceProvider()
            .GetRequiredService<IOcrRecognitionService>();
        return new OcrRecognitionFacade(service, NullLogger<OcrRecognitionFacade>.Instance);
    }

    private static OcrProcessorDescriptor CreateRecognitionDescriptor(OcrExecutionCapabilities execution) =>
        new(
            "test.recognizer",
            "Test recognizer",
            new OcrProcessorCapabilities(
                execution,
                recognition: new OcrRecognitionCapabilities(
                    [OcrDocumentFormat.Jpeg],
                    OcrTestData.AutomaticLanguages())));

    private sealed class RecordingProgress : IProgress<OcrOperationProgress>
    {
        public List<OcrOperationProgress> Observations { get; } = [];

        public void Report(OcrOperationProgress value) => Observations.Add(value);
    }

    private sealed class StubRecognizer : IOcrRecognizer
    {
        public StubRecognizer(OcrProcessorDescriptor? descriptor = null)
        {
            Descriptor = descriptor ?? OcrTestData.RecognitionDescriptor();
        }

        public OcrProcessorDescriptor Descriptor { get; }

        public OcrProcessorDescriptor? ResultDescriptor { get; init; }

        public OcrProcessorDescriptor? HealthDescriptor { get; init; }

        public Action<IProgress<OcrOperationProgress>>? ReportProgress { get; init; }

        public bool WaitForCancellation { get; init; }

        public Exception? Failure { get; init; }

        public int CallCount { get; private set; }

        public async Task<OcrRecognitionResult> RecognizeAsync(
            OcrRecognitionRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (Failure is not null)
            {
                throw Failure;
            }

            if (WaitForCancellation)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            if (progress is not null)
            {
                ReportProgress?.Invoke(progress);
            }

            return OcrTestData.RecognitionResult(ResultDescriptor ?? Descriptor);
        }

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(HealthDescriptor ?? Descriptor, true, null, TimeSpan.Zero));
    }

    private sealed class StubParser : IDocumentParser
    {
        public OcrProcessorDescriptor Descriptor { get; } = OcrTestData.ParsingDescriptor();

        public Task<DocumentParsingResult> ParseAsync(
            DocumentParsingRequest request,
            IProgress<OcrOperationProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(OcrTestData.ParsingResult(Descriptor));

        public ValueTask<OcrProcessorHealth> CheckHealthAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new OcrProcessorHealth(Descriptor, true, null, TimeSpan.Zero));
    }

    private sealed class TestCatalog(params IOcrProcessor[] processors) : IOcrProcessorCatalog
    {
        public IReadOnlyList<IOcrProcessor> Processors { get; } = processors;

        public bool TryGetProcessor(
            string processorId,
            [NotNullWhen(true)] out IOcrProcessor? processor)
        {
            processor = Processors.FirstOrDefault(candidate =>
                string.Equals(candidate.Descriptor.Id, processorId, StringComparison.OrdinalIgnoreCase));
            return processor is not null;
        }
    }
}
