using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Services;
using Test.Tairitsua.Monica.AI.OCR.PaddleOCR.Support;

namespace Test.Tairitsua.Monica.AI.OCR.PaddleOCR.Provider;

public sealed class PaddleProcessorTests
{
    private const string JobId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly DateTimeOffset JobCreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2);
    private static readonly DateTimeOffset JobStartedAt = JobCreatedAt.AddSeconds(10);
    private static readonly DateTimeOffset JobCompletedAt = JobStartedAt.AddSeconds(10);
    private const string PagePng100 = "iVBORw0KGgoAAAANSUhEUgAAAGQAAABkCAYAAABw4pVUAAAAoElEQVR42u3RAQ0AAAzCMPybBhvP00lYU50qFgARECACAkRAgAgIEAERECACAkRAgAgIEAERECACAkRAgAgIEAERECACAkRAgAgIEAERECACAkRAgAgIEAERECACAkRAgAgIEAERECACAkRAgAgIEAERECACAkRAgAgIEAERECACAkRAgAgIEAERECACAkRAgAgIEAEBIiACAkRAgAjI9wb4K6zW/G8UbAAAAABJRU5ErkJggg==";

    private const string PagePng90x100 = "iVBORw0KGgoAAAANSUhEUgAAAFoAAABkCAYAAAAG2CffAAAAlUlEQVR42u3QQREAAAwCIPuX1ha7PSACKSeiQLRoRIsWjWjRiBYtGtGiES0a0aJFI1o0okWLRrRoRIsWjWjRiBYtGtGiRSNaNKJFi0a0aESLFo1o0YgWLRrRohEtWjSiRSNatGhEi0a0aNGIFo1o0aIRLRrRokUjWjSiRSNatGhEi0a0aNGIFo1o0aIRLRrRokUjWjSiRYtGtGhEixaNaNGIFi0a0aIRLVo0okUj+ocBeCMblcnXIB4AAAAASUVORK5CYII=";
    private static readonly int[] SharedImageBounds = [5, 5, 95, 95];

    [Fact]
    public void DescriptorsDistinguishRecognitionParsingLanguagesAndConfidence()
    {
        var factory = Factory(static (_, _) => throw new InvalidOperationException());
        var recognition = CreateRecognizer(factory).Descriptor;
        var structure = CreateStructure(factory).Descriptor;
        var visionLanguage = CreateVisionLanguage(factory).Descriptor;

        recognition.Id.Should().Be("paddle.pp-ocrv6");
        recognition.Capabilities.Recognition!.Languages.SupportedOutputLanguages.Should().HaveCount(50);
        recognition.Capabilities.Recognition.Languages.HintMode.Should().Be(OcrLanguageHintMode.Unavailable);
        recognition.Capabilities.Recognition.ReturnsConfidence.Should().BeTrue();
        recognition.Capabilities.Recognition.SupportsMinimumConfidenceFilter.Should().BeTrue();
        structure.Capabilities.DocumentParsing!.ReturnsConfidence.Should().BeTrue();
        structure.Capabilities.DocumentParsing.SupportsMinimumConfidenceFilter.Should().BeTrue();
        structure.Capabilities.DocumentParsing.SupportedExports.Should().Be(
            DocumentExportFormats.Markdown | DocumentExportFormats.Docx);
        visionLanguage.Id.Should().Be("paddle.paddleocr-vl-1.6");
        visionLanguage.Capabilities.DocumentParsing!.ReturnsConfidence.Should().BeFalse();
        visionLanguage.Capabilities.DocumentParsing.SupportsMinimumConfidenceFilter.Should().BeFalse();
        visionLanguage.Capabilities.DocumentParsing.SupportedPreprocessing.Should().Be(
            OcrPreprocessingFeatures.DocumentOrientationClassification |
            OcrPreprocessingFeatures.DocumentUnwarping);
        visionLanguage.Capabilities.Execution.AnalysisProgressUnit.Should().Be(OcrProgressUnit.Pages);
        visionLanguage.Capabilities.Execution.SupportsEstimatedRemainingTime.Should().BeTrue();
    }

    [Fact]
    public void RegisteredHttpHandlerDisablesAutomaticRedirects()
    {
        using var handler = PaddleModuleRegistration.CreatePrimaryHandler();

        handler.Should().BeOfType<SocketsHttpHandler>()
            .Which.AllowAutoRedirect.Should().BeFalse();
    }

    [Theory]
    [InlineData("status")]
    [InlineData("result")]
    public async Task JobReadsWhenTransportResetsShouldRetrySameJobWithoutResubmitting(string phase)
    {
        var uploads = 0;
        var failedReads = 0;
        var paths = new List<string>();
        var handler = new DelegateHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            paths.Add(path);
            if (request.Method == HttpMethod.Post)
            {
                uploads++;
                return Task.FromResult(Json(HttpStatusCode.Accepted, CreateJob));
            }

            var isResult = path.EndsWith("/result", StringComparison.Ordinal);
            if (isResult == (phase == "result") && ++failedReads <= 2)
                throw new HttpRequestException("Connection reset by peer");
            return Task.FromResult(Json(HttpStatusCode.OK,
                isResult ? RecognitionResult(1) : Status("succeeded", "completed", 1, 1)));
        });

        var result = await CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        uploads.Should().Be(1);
        failedReads.Should().Be(3);
        paths.Should().OnlyContain(path => path == "/v1/jobs" || path == $"/v1/jobs/{JobId}" || path == $"/v1/jobs/{JobId}/result");
        result.Pages[0].Regions[0].Text.Should().Be("Monica OCR");
    }

    [Theory]
    [InlineData("status")]
    [InlineData("result")]
    public async Task JobReadsWhenTransportRetriesExhaustShouldStopAfterThreeAttempts(string phase)
    {
        var uploads = 0;
        var failedReads = 0;
        var handler = new DelegateHttpMessageHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                uploads++;
                return Task.FromResult(Json(HttpStatusCode.Accepted, CreateJob));
            }
            if (request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal) == (phase == "result"))
            {
                failedReads++;
                throw new HttpRequestException("Connection reset by peer");
            }
            return Task.FromResult(Json(HttpStatusCode.OK, Status("succeeded", "completed", 1, 1)));
        });

        var act = () => CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<OcrException>()).Which.ErrorCode.Should().Be(OcrErrorCode.ProcessorUnavailable);
        uploads.Should().Be(1);
        failedReads.Should().Be(3);
    }

    [Fact]
    public async Task SubmissionWhenTransportResetsShouldNeverRetryUpload()
    {
        var attempts = 0;
        var handler = new DelegateHttpMessageHandler((request, _) =>
        {
            request.Method.Should().Be(HttpMethod.Post);
            attempts++;
            throw new HttpRequestException("Connection reset by peer");
        });
        var act = () => CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<OcrException>()).Which.ErrorCode.Should().Be(OcrErrorCode.ProcessorUnavailable);
        attempts.Should().Be(1);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("result")]
    public async Task JobReadBodyResetDisposesFailedResponseBeforeRetry(string phase)
    {
        var reads = 0;
        var uploads = 0;
        using var stream = new ResetReadStream();
        var handler = new DelegateHttpMessageHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                uploads++;
                return Task.FromResult(Json(HttpStatusCode.Accepted, CreateJob));
            }
            var isResult = request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal);
            if (isResult == (phase == "result"))
            {
                if (++reads == 1)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
                stream.WasDisposed.Should().BeTrue();
            }
            return Task.FromResult(Json(HttpStatusCode.OK,
                isResult ? RecognitionResult(1) : Status("succeeded", "completed", 1, 1)));
        });

        var result = await CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        uploads.Should().Be(1);
        reads.Should().Be(2);
        result.Pages[0].Regions[0].Text.Should().Be("Monica OCR");
    }

    [Theory]
    [InlineData("status", "http-response")]
    [InlineData("result", "http-response")]
    [InlineData("status", "status-bearing-exception")]
    [InlineData("result", "status-bearing-exception")]
    [InlineData("status", "json")]
    [InlineData("result", "json")]
    public async Task JobReadsWhenFailureIsNotTransportShouldNotRetryAndDisposeResponse(string phase, string failure)
    {
        var reads = 0;
        TrackedStringContent? content = null;
        var handler = new DelegateHttpMessageHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(HttpStatusCode.Accepted, CreateJob));
            if (request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal) != (phase == "result"))
                return Task.FromResult(Json(HttpStatusCode.OK, Status("succeeded", "completed", 1, 1)));
            reads++;
            if (failure == "status-bearing-exception")
                throw new HttpRequestException("HTTP failure", null, HttpStatusCode.ServiceUnavailable);
            content = new TrackedStringContent(failure == "json" ? "not-json" : "private server error");
            return Task.FromResult(new HttpResponseMessage(failure == "json" ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)
            {
                Content = content
            });
        });
        var act = () => CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(failure == "json" ? OcrErrorCode.InvalidProcessorResponse : OcrErrorCode.ProcessorUnavailable);
        reads.Should().Be(1);
        if (content is not null) content.WasDisposed.Should().BeTrue();
    }

    [Theory]
    [InlineData("status")]
    [InlineData("result")]
    public async Task JobReadsWhenHttpErrorBodyResetsShouldNotRetry(string phase)
    {
        var reads = 0;
        using var stream = new ResetReadStream();
        var handler = new DelegateHttpMessageHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(HttpStatusCode.Accepted, CreateJob));
            if (request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal) != (phase == "result"))
                return Task.FromResult(Json(HttpStatusCode.OK, Status("succeeded", "completed", 1, 1)));
            reads++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge)
            {
                Content = new StreamContent(stream)
            });
        });
        var act = () => CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<OcrException>()).Which.ErrorCode.Should().Be(OcrErrorCode.ProcessorUnavailable);
        reads.Should().Be(1);
        stream.WasDisposed.Should().BeTrue();
    }

    [Fact]
    public async Task JobReadsWhenCanceledDuringBackoffShouldStopReadsAndCancelJobOnlyOnce()
    {
        var firstFailure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var deletes = 0;
        var handler = new DelegateHttpMessageHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Post)
                return Task.FromResult(Json(HttpStatusCode.Accepted, CreateJob));
            if (request.Method == HttpMethod.Delete)
            {
                deletes++;
                throw new HttpRequestException("Cancellation transport failure");
            }
            reads++;
            firstFailure.TrySetResult();
            throw new HttpRequestException("Connection reset by peer");
        });
        using var cancellation = new CancellationTokenSource();
        var execution = CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: cancellation.Token);
        await firstFailure.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var act = async () => await execution;

        await act.Should().ThrowAsync<OperationCanceledException>();
        reads.Should().Be(1);
        deletes.Should().Be(1);
    }

    [Fact]
    public async Task JobReadsWhenDeadlineExpiresDuringBackoffShouldNotStartAnotherReadOrUpload()
    {
        var uploads = 0;
        var reads = 0;
        var deletes = 0;
        var handler = new DelegateHttpMessageHandler((request, _) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                uploads++;
                return Task.FromResult(Json(HttpStatusCode.Accepted, CreateJob));
            }
            if (request.Method == HttpMethod.Delete)
            {
                deletes++;
                return Task.FromResult(Json(HttpStatusCode.OK, "{}"));
            }
            reads++;
            throw new HttpRequestException("Connection reset by peer");
        });
        var act = () => CreateRecognizer(new TestHttpClientFactory(handler), requestTimeout: TimeSpan.FromMilliseconds(50))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<OcrException>()).Which.ErrorCode.Should().Be(OcrErrorCode.ProcessorTimeout);
        uploads.Should().Be(1);
        reads.Should().Be(1);
        deletes.Should().Be(1);
    }

    [Theory]
    [InlineData("inputBytes", OcrLimitKind.InputBytes)]
    [InlineData("pageCount", OcrLimitKind.PageCount)]
    [InlineData("pageDimension", OcrLimitKind.PageDimension)]
    [InlineData("pagePixels", OcrLimitKind.PagePixels)]
    [InlineData("documentPixels", OcrLimitKind.DocumentPixels)]
    public async Task StructuredGatewayLimitViolationsAreMappedWithoutServerProse(
        string wireKind,
        OcrLimitKind expectedKind)
    {
        const long limit = 100;
        const long actual = 101;
        var handler = new DelegateHttpMessageHandler((_, _) => Task.FromResult(Json(
            HttpStatusCode.RequestEntityTooLarge,
            JsonSerializer.Serialize(new
            {
                detail = new
                {
                    code = "ocrLimitExceeded",
                    kind = wireKind,
                    limit,
                    actual,
                    message = "secret server prose"
                }
            }))));

        var act = () => CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.PayloadTooLarge);
        error.Which.LimitViolation.Should().Be(new OcrLimitViolation(expectedKind, limit, actual));
        error.Which.Message.Should().NotContain("secret");
    }

    [Theory]
    [InlineData("{\"detail\":\"secret server prose\"}")]
    [InlineData("{\"detail\":{\"code\":\"unknown\",\"kind\":\"inputBytes\",\"limit\":100}}")]
    public async Task UnknownPayloadTooLargeResponsesUseGenericFallback(string payload)
    {
        var handler = new DelegateHttpMessageHandler((_, _) => Task.FromResult(Json(
            HttpStatusCode.RequestEntityTooLarge,
            payload)));

        var act = () => CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.PayloadTooLarge);
        error.Which.LimitViolation.Should().BeNull();
        error.Which.Message.Should().Be("The PaddleOCR companion service rejected the operation.");
        error.Which.Message.Should().NotContain("secret");
    }

    [Fact]
    public async Task OversizedPayloadTooLargeResponseIsBoundedAndUsesGenericFallback()
    {
        var responseStream = new CountingReadStream(
            new MemoryStream(Encoding.UTF8.GetBytes(
                $"{{\"detail\":\"secret-{new string('x', 1024 * 1024)}\"}}")));
        var handler = new DelegateHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(
            HttpStatusCode.RequestEntityTooLarge)
        {
            Content = new StreamContent(responseStream)
        }));

        var act = () => CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.PayloadTooLarge);
        error.Which.LimitViolation.Should().BeNull();
        error.Which.Message.Should().Be("The PaddleOCR companion service rejected the operation.");
        error.Which.Message.Should().NotContain("secret");
        responseStream.BytesRead.Should().BeLessThanOrEqualTo(16 * 1024 + 1);
    }

    [Theory]
    [InlineData("submit", 307)]
    [InlineData("status", 308)]
    [InlineData("result", 307)]
    public async Task JobProtocolRejectsRedirectsWithoutFollowingThem(string phase, int statusCode)
    {
        var observed = new ConcurrentQueue<Uri>();
        var handler = new DelegateHttpMessageHandler((request, _) =>
        {
            observed.Enqueue(request.RequestUri!);
            if (phase == "submit" && request.Method == HttpMethod.Post)
            {
                return Task.FromResult(Redirect((HttpStatusCode)statusCode));
            }

            if (request.Method == HttpMethod.Post)
            {
                return Task.FromResult(Json(HttpStatusCode.Accepted, CreateJob));
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                return Task.FromResult(phase == "result"
                    ? Redirect((HttpStatusCode)statusCode)
                    : Json(HttpStatusCode.OK, RecognitionResult(1)));
            }

            return Task.FromResult(phase == "status"
                ? Redirect((HttpStatusCode)statusCode)
                : Json(HttpStatusCode.OK, Status("succeeded", "completed", 1, 1)));
        });

        var act = () => CreateRecognizer(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.ProcessorFailure);
        observed.Should().OnlyContain(static uri => uri.Host == "127.0.0.1");
    }

    [Fact]
    public async Task RecognitionUsesJobProtocolAndMapsMeasuredProgressGeometryAndConfidence()
    {
        string? multipart = null;
        var statuses = new ConcurrentQueue<string>([
            Status("queued", "queued", 0, 2),
            Status("running", "analyzing", 0, 2),
            Status("running", "analyzing", 1, 2),
            Status("succeeded", "completed", 2, 2)
        ]);
        var handler = new DelegateHttpMessageHandler(async (request, cancellationToken) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                request.RequestUri!.AbsolutePath.Should().Be("/v1/jobs");
                multipart = await request.Content!.ReadAsStringAsync(cancellationToken);
                return Json(HttpStatusCode.Accepted, CreateJob);
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, Fixture("paddlex-3.7.0-pp-ocrv6.json"));
            }

            statuses.TryDequeue(out var status).Should().BeTrue();
            return Json(HttpStatusCode.OK, status!);
        });
        var progress = new InlineProgress();
        var recognizer = CreateRecognizer(new TestHttpClientFactory(handler), pollInterval: TimeSpan.FromMilliseconds(1));
        var request = new OcrRecognitionRequest(
            Jpeg(),
            new OcrRecognitionOptions(
                minimumConfidence: OcrConfidence.FromRatio(0.75),
                preprocessing: OcrPreprocessingFeatures.DocumentUnwarping));

        var result = await recognizer.RecognizeAsync(request, progress, TestContext.Current.CancellationToken);

        multipart.Should().Contain("\"useDocumentUnwarping\":true");
        multipart.Should().Contain("\"minimumConfidence\":0.75");
        result.Pages.Should().HaveCount(2);
        result.Pages[0].Regions[0].Text.Should().Be("Monica OCR");
        result.Pages[0].Regions[0].Confidence!.Value.Ratio.Should().Be(0.9875);
        result.Pages[0].Regions[0].Polygon.Points.Should().HaveCount(4);
        result.Pages[0].CoordinateSpace.Kind.Should().Be(OcrCoordinateSpaceKind.ProcessorAlignedPixels);
        result.Pages[0].AlignedVisual.Should().NotBeNull();
        result.Resources.Should().HaveCount(2);
        progress.Values.Should().Contain(value =>
            value.Stage == OcrOperationStage.Uploading && value.Accuracy == OcrProgressAccuracy.Measured);
        progress.Values.Should().Contain(value =>
            value.Stage == OcrOperationStage.Analyzing && value.CompletedUnits == 1 &&
            value.TotalUnits == 2 && value.EstimatedRemaining != null);
        progress.Values.Last().Stage.Should().Be(OcrOperationStage.Finalizing);
    }

    [Fact]
    public async Task SinglePageAnalysisRemainsIndeterminateUntilFinalizing()
    {
        var statuses = new ConcurrentQueue<string>([
            Status("running", "analyzing", 0, 1),
            Status("running", "analyzing", 1, 1),
            Status("succeeded", "completed", 1, 1)
        ]);
        var handler = JobHandler(statuses, RecognitionResult(1));
        var progress = new InlineProgress();

        await CreateRecognizer(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), progress, TestContext.Current.CancellationToken);

        progress.Values.Where(value => value.Stage == OcrOperationStage.Analyzing)
            .Should().OnlyContain(value => value.Accuracy == OcrProgressAccuracy.Indeterminate);
    }

    [Fact]
    public async Task FastFirstPageUsesGatewayStartTimeForNonZeroEta()
    {
        var statuses = new ConcurrentQueue<string>([
            Status("running", "analyzing", 1, 3),
            Status("succeeded", "completed", 3, 3)
        ]);
        var progress = new InlineProgress();

        await CreateRecognizer(
                new TestHttpClientFactory(JobHandler(statuses, RecognitionResult(3))),
                TimeSpan.FromMilliseconds(1))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), progress, TestContext.Current.CancellationToken);

        progress.Values.Should().Contain(value =>
            value.Stage == OcrOperationStage.Analyzing &&
            value.CompletedUnits == 1 &&
            value.EstimatedRemaining > TimeSpan.Zero);
    }

    [Fact]
    public async Task RecognitionMinimumConfidenceFiltersOnlyReportedScores()
    {
        var statuses = new ConcurrentQueue<string>([Status("succeeded", "completed", 2, 2)]);
        var handler = JobHandler(statuses, Fixture("paddlex-3.7.0-pp-ocrv6.json"));

        var result = await CreateRecognizer(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .RecognizeAsync(
                new OcrRecognitionRequest(
                    Jpeg(),
                    new OcrRecognitionOptions(minimumConfidence: OcrConfidence.FromRatio(0.95))),
                cancellationToken: TestContext.Current.CancellationToken);

        result.Pages[0].Regions.Should().ContainSingle();
        result.Pages[1].Regions.Should().BeEmpty();
    }

    [Fact]
    public async Task StructureMapsTypedBlocksSafeResourcesAndDocx()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 1, 1)
        ]);
        var handler = JobHandler(statuses, Fixture("paddlex-3.7.0-pp-structure-v3.json"));
        var parser = CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1));

        var result = await parser.ParseAsync(
            new DocumentParsingRequest(
                Jpeg(),
                new DocumentParsingOptions(
                    requestedFeatures: DocumentParsingFeatures.Text |
                                       DocumentParsingFeatures.Tables |
                                       DocumentParsingFeatures.Formulas |
                                       DocumentParsingFeatures.Charts |
                                       DocumentParsingFeatures.Seals |
                                       DocumentParsingFeatures.Images,
                    requestedExports: DocumentExportFormats.Markdown | DocumentExportFormats.Docx)),
            cancellationToken: TestContext.Current.CancellationToken);

        result.Pages[0].Blocks.Should().Contain(static block => block.GetType() == typeof(OcrTextBlock));
        result.Pages[0].Blocks.Should().Contain(static block => block.GetType() == typeof(OcrTableBlock));
        result.Pages[0].Blocks.Should().Contain(static block => block.GetType() == typeof(OcrFormulaBlock));
        result.Pages[0].Blocks.Should().Contain(static block => block.GetType() == typeof(OcrChartBlock));
        result.Pages[0].Blocks.Should().Contain(static block => block.GetType() == typeof(OcrSealBlock));
        result.Pages[0].Blocks.Should().Contain(static block => block.GetType() == typeof(OcrImageBlock));
        result.Pages[0].Blocks[0].Confidence.Should().NotBeNull();
        result.Pages[0].Blocks.OfType<OcrTableBlock>().Single().Confidence!.Value.Ratio.Should().Be(0.88);
        result.Resources.Select(static resource => resource.Kind).Should().Contain([
            OcrResourceKind.PageVisual,
            OcrResourceKind.ChartImage,
            OcrResourceKind.SealImage,
            OcrResourceKind.ExtractedImage,
            OcrResourceKind.Docx
        ]);
        result.Markdown.Should().Contain("Quarterly report");
        result.Markdown.Should().Contain("assets/page-1-img_in_chart_box_4_64_48_98.jpg");
        result.Resources.Select(static resource => resource.FileName).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task VisionLanguageNeverSynthesizesProviderConfidence()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.paddleocr-vl-1.6", "succeeded", "completed", 1, 1)
        ]);
        var handler = JobHandler(statuses, Fixture("paddlex-3.7.0-paddleocr-vl-1.6.json"));

        var result = await CreateVisionLanguage(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(new DocumentParsingRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        result.Confidence.SampleCount.Should().Be(0);
        result.Pages[0].Blocks.Should().OnlyContain(static block => block.Confidence == null);
    }

    [Fact]
    public async Task StructureMinimumConfidenceRetainsBlocksWithoutProviderConfidence()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 1, 1)
        ]);
        var handler = JobHandler(statuses, Fixture("paddlex-3.7.0-pp-structure-v3.json"));

        var result = await CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(
                new DocumentParsingRequest(
                    Jpeg(),
                    new DocumentParsingOptions(
                        minimumConfidence: OcrConfidence.FromRatio(0.90),
                        requestedFeatures: DocumentParsingFeatures.Text |
                                           DocumentParsingFeatures.Tables |
                                           DocumentParsingFeatures.Formulas)),
                cancellationToken: TestContext.Current.CancellationToken);

        result.Pages[0].Blocks.Should().ContainSingle(static block => block.GetType() == typeof(OcrTextBlock));
        result.Pages[0].Blocks.Should().NotContain(static block => block.GetType() == typeof(OcrTableBlock));
        result.Pages[0].Blocks.Should().ContainSingle(static block =>
            block.GetType() == typeof(OcrFormulaBlock) && block.Confidence == null);
    }

    [Fact]
    public async Task RequestedFeaturesFilterCanonicalOutputToTextOnly()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 1, 1)
        ]);
        var handler = JobHandler(statuses, Fixture("paddlex-3.7.0-pp-structure-v3.json"));

        var result = await CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(
                new DocumentParsingRequest(
                    Jpeg(),
                    new DocumentParsingOptions(requestedFeatures: DocumentParsingFeatures.Text)),
                cancellationToken: TestContext.Current.CancellationToken);

        result.Pages[0].Blocks.Should().OnlyContain(static block => block.GetType() == typeof(OcrTextBlock));
        result.Resources.Should().OnlyContain(static resource => resource.Kind == OcrResourceKind.PageVisual);
    }

    [Fact]
    public async Task UnknownProviderLabelsSurviveKnownFeatureSelection()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 1, 1)
        ]);
        var payload = ParsingResult("paddle.pp-structure-v3", includeConfidence: true)
            .Replace("\"block_label\":\"chart\"", "\"block_label\":\"future_widget\"", StringComparison.Ordinal);
        var handler = JobHandler(statuses, payload);

        var result = await CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(
                new DocumentParsingRequest(
                    Jpeg(),
                    new DocumentParsingOptions(requestedFeatures: DocumentParsingFeatures.Text)),
                cancellationToken: TestContext.Current.CancellationToken);

        result.Pages[0].Blocks.Should().ContainSingle(static block => block is OcrTextBlock);
        result.Pages[0].Blocks.Should().ContainSingle(static block => block is OcrUnknownBlock);
        result.Pages[0].Blocks.Should().OnlyContain(static block =>
            block.GetType() == typeof(OcrTextBlock) || block.GetType() == typeof(OcrUnknownBlock));
    }

    [Fact]
    public async Task TablesCanBeRequestedWithoutExposingLayoutBlocks()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 1, 1)
        ]);
        string? multipart = null;
        var handler = new DelegateHttpMessageHandler(async (request, cancellationToken) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                multipart = await request.Content!.ReadAsStringAsync(cancellationToken);
                return Json(HttpStatusCode.Accepted, CreateJob);
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, Fixture("paddlex-3.7.0-pp-structure-v3.json"));
            }

            statuses.TryDequeue(out var current).Should().BeTrue();
            return Json(HttpStatusCode.OK, current!);
        });

        var result = await CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(
                new DocumentParsingRequest(
                    Jpeg(),
                    new DocumentParsingOptions(requestedFeatures: DocumentParsingFeatures.Tables)),
                cancellationToken: TestContext.Current.CancellationToken);

        result.Pages[0].Blocks.Should().ContainSingle(static block => block.GetType() == typeof(OcrTableBlock));
        multipart.Should().Contain("\"useTableRecognition\":true");
        multipart.Should().Contain("\"useRegionDetection\":true");
    }

    [Fact]
    public async Task UnsupportedTypedFeatureFailsBeforeTransport()
    {
        var parser = CreateStructure(Factory(static (_, _) => throw new InvalidOperationException()));

        var act = () => parser.ParseAsync(
            new DocumentParsingRequest(
                Jpeg(),
                new DocumentParsingOptions(requestedFeatures: DocumentParsingFeatures.KeyValuePairs)),
            cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.InvalidInput);
    }

    [Theory]
    [InlineData(DocumentExportFormats.None, false, false)]
    [InlineData(DocumentExportFormats.Markdown, true, false)]
    [InlineData(DocumentExportFormats.Docx, false, true)]
    public async Task ParsingExportsRespectTheTypedRequest(
        DocumentExportFormats requestedExports,
        bool expectsMarkdown,
        bool expectsDocx)
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 1, 1)
        ]);
        var responsePayload = ParsingResult(
            "paddle.pp-structure-v3",
            includeConfidence: true,
            includeDocx: expectsDocx);
        string? multipart = null;
        var handler = new DelegateHttpMessageHandler(async (request, cancellationToken) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                multipart = await request.Content!.ReadAsStringAsync(cancellationToken);
                return Json(HttpStatusCode.Accepted, CreateJob);
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, responsePayload);
            }

            statuses.TryDequeue(out var current).Should().BeTrue();
            return Json(HttpStatusCode.OK, current!);
        });

        var result = await CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(
                new DocumentParsingRequest(
                    Jpeg(),
                    new DocumentParsingOptions(requestedExports: requestedExports)),
                cancellationToken: TestContext.Current.CancellationToken);

        (result.Markdown != null).Should().Be(expectsMarkdown);
        result.Pages.Should().OnlyContain(page => (page.Markdown != null) == expectsMarkdown);
        result.Resources.Any(static resource => resource.Kind == OcrResourceKind.Docx).Should().Be(expectsDocx);
        result.Resources.Should().Contain(resource => resource.Kind == OcrResourceKind.ExtractedImage);
        multipart.Should().Contain(expectsMarkdown ? "\"returnMarkdown\":true" : "\"returnMarkdown\":false");
        multipart.Should().Contain(expectsDocx ? "\"returnDocx\":true" : "\"returnDocx\":false");
    }

    [Fact]
    public async Task CancellationDeletesRunningJob()
    {
        var deleteObserved = false;
        var deleteResponseStream = new CountingReadStream(new MemoryStream(new byte[1024 * 1024]));
        var statusRequestStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new DelegateHttpMessageHandler(async (request, cancellationToken) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                return Json(HttpStatusCode.Accepted, CreateJob);
            }

            if (request.Method == HttpMethod.Delete)
            {
                deleteObserved = true;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(deleteResponseStream)
                };
            }

            statusRequestStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException();
        });
        using var cancellation = new CancellationTokenSource();

        var execution = CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: cancellation.Token);
        await statusRequestStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var act = async () => await execution;

        await act.Should().ThrowAsync<OperationCanceledException>();
        deleteObserved.Should().BeTrue();
        deleteResponseStream.BytesRead.Should().Be(0);
    }

    [Fact]
    public async Task CancellationDeleteRejectsRedirectWithoutFollowingIt()
    {
        var deleteCount = 0;
        var observed = new ConcurrentQueue<Uri>();
        var statusRequestStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new DelegateHttpMessageHandler(async (request, cancellationToken) =>
        {
            observed.Enqueue(request.RequestUri!);
            if (request.Method == HttpMethod.Post)
            {
                return Json(HttpStatusCode.Accepted, CreateJob);
            }

            if (request.Method == HttpMethod.Delete)
            {
                Interlocked.Increment(ref deleteCount);
                return Redirect(HttpStatusCode.PermanentRedirect);
            }

            statusRequestStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException();
        });
        using var cancellation = new CancellationTokenSource();

        var execution = CreateRecognizer(new TestHttpClientFactory(handler))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: cancellation.Token);
        await statusRequestStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var act = async () => await execution;

        await act.Should().ThrowAsync<OperationCanceledException>();
        deleteCount.Should().Be(1);
        observed.Should().OnlyContain(static uri => uri.Host == "127.0.0.1");
    }

    [Fact]
    public async Task ResultPageCountMustMatchTheCompletedStatus()
    {
        var statuses = new ConcurrentQueue<string>([Status("succeeded", "completed", 2, 2)]);
        var handler = JobHandler(statuses, RecognitionResult(1));

        var act = () => CreateRecognizer(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task InvalidPolygonBecomesPresentationSafeInvalidResponse()
    {
        var statuses = new ConcurrentQueue<string>([Status("succeeded", "completed", 1, 1)]);
        var malformed = RecognitionResult(1).Replace(
            "[[10,10],[90,10],[90,30],[10,30]]",
            "[[10,10],[90,10]]",
            StringComparison.Ordinal);
        var handler = JobHandler(statuses, malformed);

        var act = () => CreateRecognizer(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
        error.Which.Message.Should().NotContain("rec_polys");
    }

    [Fact]
    public async Task AlignedRasterMustMatchTheDeclaredCoordinateExtent()
    {
        var statuses = new ConcurrentQueue<string>([Status("succeeded", "completed", 1, 1)]);
        var malformed = RecognitionResult(1).Replace(
            $"\"data\":\"{PagePng100}\",\"width\":100,\"height\":100",
            $"\"data\":\"{PagePng100}\",\"width\":90,\"height\":100",
            StringComparison.Ordinal);
        var handler = JobHandler(statuses, malformed);

        var act = () => CreateRecognizer(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task RecognitionRetainsProcessorAlignedGeometryWhenTheAlignedRasterIsAbsent()
    {
        var statuses = new ConcurrentQueue<string>([Status("succeeded", "completed", 1, 1)]);
        var payload = JsonNode.Parse(RecognitionResult(1))!.AsObject();
        var page = payload["pages"]!.AsArray()[0]!.AsObject();
        page["coordinateWidth"] = 120;
        page.Remove("alignedPageImage").Should().BeTrue();
        var handler = JobHandler(statuses, payload.ToJsonString());

        var result = await CreateRecognizer(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        result.Pages.Should().ContainSingle();
        result.Pages[0].CoordinateSpace.Kind.Should().Be(OcrCoordinateSpaceKind.ProcessorAlignedPixels);
        result.Pages[0].CoordinateSpace.Extent.Should().Be(new OcrRasterSize(120, 100));
        result.Pages[0].AlignedVisual.Should().BeNull();
        result.Pages[0].Regions.Should().ContainSingle();
        result.Resources.Should().BeEmpty();
    }

    [Fact]
    public async Task ParsingRetainsProcessorAlignedGeometryWhenTheAlignedRasterIsAbsent()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 1, 1)
        ]);
        var payload = JsonNode.Parse(ParsingResult("paddle.pp-structure-v3", includeConfidence: true))!
            .AsObject();
        var page = payload["pages"]!.AsArray()[0]!.AsObject();
        page["coordinateWidth"] = 120;
        page.Remove("alignedPageImage").Should().BeTrue();
        var handler = JobHandler(statuses, payload.ToJsonString());

        var result = await CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(new DocumentParsingRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        result.Pages.Should().ContainSingle();
        result.Pages[0].CoordinateSpace.Kind.Should().Be(OcrCoordinateSpaceKind.ProcessorAlignedPixels);
        result.Pages[0].CoordinateSpace.Extent.Should().Be(new OcrRasterSize(120, 100));
        result.Pages[0].AlignedVisual.Should().BeNull();
        result.Pages[0].Blocks.Should().NotBeEmpty();
        result.Resources.Should().NotContain(static resource => resource.Kind == OcrResourceKind.PageVisual);
    }

    [Theory]
    [InlineData("AQ==")]
    [InlineData(PagePng90x100)]
    public async Task AlignedRasterRequiresAValidPngWithIntrinsicDimensions(string pageImage)
    {
        var statuses = new ConcurrentQueue<string>([Status("succeeded", "completed", 1, 1)]);
        var malformed = RecognitionResult(1).Replace(PagePng100, pageImage, StringComparison.Ordinal);
        var handler = JobHandler(statuses, malformed);

        var act = () => CreateRecognizer(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .RecognizeAsync(new OcrRecognitionRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task PathologicalTableSpansAreRejectedBeforeOccupancyExpansion()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 1, 1)
        ]);
        var malformed = ParsingResult("paddle.pp-structure-v3", includeConfidence: true).Replace(
            "<table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table>",
            "<table><tr><td rowspan=\"1001\">x</td></tr></table>",
            StringComparison.Ordinal);
        var handler = JobHandler(statuses, malformed);

        var act = () => CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(new DocumentParsingRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task OversizedDecodedResourceIsRejected()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 1, 1)
        ]);
        var oversizedBase64 = new string('A', 44_739_244);
        var malformed = ParsingResult("paddle.pp-structure-v3", includeConfidence: true).Replace(
            "\"data\":\"AQ==\"",
            $"\"data\":\"{oversizedBase64}\"",
            StringComparison.Ordinal);
        var handler = JobHandler(statuses, malformed);

        var act = () => CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(new DocumentParsingRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task ResourcePathsRejectTraversalInsteadOfNormalizingIt()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 1, 1)
        ]);
        var malformed = ParsingResult("paddle.pp-structure-v3", includeConfidence: true)
            .Replace("chart.png", "../chart.png", StringComparison.Ordinal);
        var handler = JobHandler(statuses, malformed);

        var act = () => CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(new DocumentParsingRequest(Jpeg()), cancellationToken: TestContext.Current.CancellationToken);

        var error = await act.Should().ThrowAsync<OcrException>();
        error.Which.ErrorCode.Should().Be(OcrErrorCode.InvalidProcessorResponse);
    }

    [Fact]
    public async Task SameLeafResourcesReceivePageUniqueFileNames()
    {
        var statuses = new ConcurrentQueue<string>([
            StatusFor("paddle.pp-structure-v3", "succeeded", "completed", 2, 2)
        ]);
        var handler = JobHandler(statuses, TwoPageImageResourceResult());

        var result = await CreateStructure(new TestHttpClientFactory(handler), TimeSpan.FromMilliseconds(1))
            .ParseAsync(
                new DocumentParsingRequest(
                    Jpeg(),
                    new DocumentParsingOptions(requestedFeatures: DocumentParsingFeatures.Images)),
                cancellationToken: TestContext.Current.CancellationToken);

        result.Resources.Select(static resource => resource.FileName).Should().OnlyHaveUniqueItems();
        result.Resources.Should().Contain(static resource => resource.FileName == "page-1-shared.png");
        result.Resources.Should().Contain(static resource => resource.FileName == "page-2-shared.png");
    }

    [Fact]
    public async Task HealthRequiresExactProcessorAndPaddleVersion()
    {
        var handler = new DelegateHttpMessageHandler((request, _) => Task.FromResult(Json(
            HttpStatusCode.OK,
            request.RequestUri!.AbsolutePath == "/health"
                ? "{\"status\":\"ready\",\"processorId\":\"paddle.pp-ocrv6\",\"providerVersion\":\"3.7.0\"}"
                : throw new InvalidOperationException())));

        var health = await CreateRecognizer(new TestHttpClientFactory(handler))
            .CheckHealthAsync(TestContext.Current.CancellationToken);

        health.IsAvailable.Should().BeTrue();
    }

    private static DelegateHttpMessageHandler JobHandler(ConcurrentQueue<string> statuses, string result) =>
        new((request, cancellationToken) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                return Task.FromResult(Json(HttpStatusCode.Accepted, CreateJob));
            }

            if (request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                return Task.FromResult(Json(HttpStatusCode.OK, result));
            }

            statuses.TryDequeue(out var current).Should().BeTrue();
            return Task.FromResult(Json(HttpStatusCode.OK, current!));
        });

    private static PaddleOcrV6Recognizer CreateRecognizer(
        IHttpClientFactory factory,
        TimeSpan? pollInterval = null,
        TimeSpan? requestTimeout = null) =>
        new(factory, Options.Create(new ModulePaddleOcrV6Option
        {
            BaseAddress = new Uri("http://127.0.0.1:8080/"),
            RequestTimeout = requestTimeout ?? TimeSpan.FromMinutes(15),
            PollInterval = pollInterval ?? TimeSpan.FromMilliseconds(100)
        }));

    private static PaddleStructureV3Parser CreateStructure(
        IHttpClientFactory factory,
        TimeSpan? pollInterval = null) =>
        new(factory, Options.Create(new ModulePaddleStructureV3Option
        {
            BaseAddress = new Uri("http://127.0.0.1:8082/"),
            PollInterval = pollInterval ?? TimeSpan.FromMilliseconds(100)
        }));

    private static PaddleOcrVl16Parser CreateVisionLanguage(
        IHttpClientFactory factory,
        TimeSpan? pollInterval = null) =>
        new(factory, Options.Create(new ModulePaddleOcrVl16Option
        {
            BaseAddress = new Uri("http://127.0.0.1:8084/"),
            PollInterval = pollInterval ?? TimeSpan.FromMilliseconds(100)
        }));

    private sealed class ResetReadStream : MemoryStream
    {
        public bool WasDisposed { get; private set; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new HttpRequestException("Connection reset by peer"));
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class TrackedStringContent(string text) : StringContent(text)
    {
        public bool WasDisposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }

    private static TestHttpClientFactory Factory(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) =>
        new(new DelegateHttpMessageHandler(handler));

    private static OcrDocument Jpeg() => OcrDocument.Create([0xFF, 0xD8, 0xFF, 0xE0], "sample.jpg");

    private static HttpResponseMessage Json(HttpStatusCode status, string value) => new(status)
    {
        Content = new StringContent(value, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage Redirect(HttpStatusCode status) => new(status)
    {
        Headers = { Location = new Uri("https://redirect.invalid/stolen-document") }
    };

    private static string Status(string state, string stage, int completed, int total) =>
        StatusFor("paddle.pp-ocrv6", state, stage, completed, total);

    private static string StatusFor(string processorId, string state, string stage, int completed, int total) =>
        JsonSerializer.Serialize(new
        {
            id = JobId,
            processorId,
            state,
            stage,
            completedPages = completed,
            totalPages = total,
            createdAt = JobCreatedAt,
            startedAt = state == "queued" || state == "canceled" && completed == 0
                ? (DateTimeOffset?)null
                : JobStartedAt,
            completedAt = state is "succeeded" or "failed" or "canceled"
                ? JobCompletedAt
                : (DateTimeOffset?)null
        });

    private const string CreateJob = $$"""
        {"id":"{{JobId}}","statusUrl":"/v1/jobs/{{JobId}}","resultUrl":"/v1/jobs/{{JobId}}/result"}
        """;

    private static string RecognitionResult(int pageCount)
    {
        var pages = Enumerable.Range(1, pageCount).Select(page => $$"""
            {
              "pageNumber":{{page}},"inputWidth":100,"inputHeight":100,
              "coordinateWidth":100,"coordinateHeight":100,
              "providerResult":{
                "rec_texts":["Monica OCR"],"rec_scores":[0.98],
                "rec_polys":[[[10,10],[90,10],[90,30],[10,30]]]
              },
              "alignedPageImage":{"mediaType":"image/png","data":"{{PagePng100}}","width":100,"height":100}
            }
            """);
        return $$"""
            {"processorId":"paddle.pp-ocrv6","providerVersion":"3.7.0","pages":[{{string.Join(',', pages)}}]}
            """;
    }

    private static string ParsingResult(string processorId, bool includeConfidence, bool includeDocx = true)
    {
        var score = includeConfidence ? ",\"score\":0.9" : string.Empty;
        var docx = includeDocx
            ? ",\"docx\":{\"mediaType\":\"application/vnd.openxmlformats-officedocument.wordprocessingml.document\",\"data\":\"BA==\",\"fileName\":\"page-1.docx\"}"
            : string.Empty;
        return $$"""
            {
              "processorId":"{{processorId}}","providerVersion":"3.7.0","pages":[{
                "pageNumber":1,"inputWidth":100,"inputHeight":100,
                "coordinateWidth":100,"coordinateHeight":100,
                "alignedPageImage":{"mediaType":"image/png","data":"{{PagePng100}}","width":100,"height":100},
                "providerResult":{"layout_det_res":{"boxes":[
                  {"label":"table","score":0.88,"coordinate":[5,20,95,35]}
                ]},"parsing_res_list":[
                  {"block_id":1,"block_label":"text","block_content":"Hello","block_bbox":[5,5,95,15]{{score}}},
                  {"block_id":2,"block_label":"table","block_content":"<table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table>","block_bbox":[5,20,95,35]},
                  {"block_id":3,"block_label":"formula","block_content":"x^2","block_bbox":[5,40,95,50]},
                  {"block_id":4,"block_label":"chart","block_content":"chart.png","block_bbox":[5,55,30,70]},
                  {"block_id":5,"block_label":"seal","block_content":"seal.png","block_bbox":[35,55,60,70]},
                  {"block_id":6,"block_label":"image","block_content":"","block_bbox":[65,55,95,70]}
                ]},
                "resources":{
                  "chart.png":{"mediaType":"image/png","data":"AQ==","fileName":"chart.png"},
                  "seal.png":{"mediaType":"image/png","data":"Ag==","fileName":"seal.png"},
                  "imgs/img_in_image_box_65_55_95_70.jpg":{"mediaType":"image/jpeg","data":"Aw==","fileName":"imgs/img_in_image_box_65_55_95_70.jpg"}
                },
                "markdown":{"text":"# Safe markdown"}{{docx}}
              }]
            }
            """;
    }

    private static string TwoPageImageResourceResult()
    {
        var pages = Enumerable.Range(1, 2).Select(page => new
        {
            pageNumber = page,
            inputWidth = 100,
            inputHeight = 100,
            coordinateWidth = 100,
            coordinateHeight = 100,
            alignedPageImage = new
            {
                mediaType = "image/png",
                data = PagePng100,
                width = 100,
                height = 100
            },
            providerResult = new
            {
                parsing_res_list = new[]
                {
                    new
                    {
                        block_id = 1,
                        block_label = "image",
                        block_content = "shared.png",
                        block_bbox = SharedImageBounds
                    }
                }
            },
            resources = new Dictionary<string, object>
            {
                ["shared.png"] = new
                {
                    mediaType = "image/png",
                    data = "AQ==",
                    fileName = "shared.png"
                }
            }
        });
        return JsonSerializer.Serialize(new
        {
            processorId = "paddle.pp-structure-v3",
            providerVersion = "3.7.0",
            pages
        });
    }

    private static string Fixture(string fileName) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName));

    private sealed class InlineProgress : IProgress<OcrOperationProgress>
    {
        internal List<OcrOperationProgress> Values { get; } = [];

        public void Report(OcrOperationProgress value) => Values.Add(value);
    }

    private sealed class CountingReadStream(Stream inner) : Stream
    {
        internal long BytesRead { get; private set; }

        public override bool CanRead => inner.CanRead;

        public override bool CanSeek => inner.CanSeek;

        public override bool CanWrite => false;

        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var read = inner.Read(buffer);
            BytesRead += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            BytesRead += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
