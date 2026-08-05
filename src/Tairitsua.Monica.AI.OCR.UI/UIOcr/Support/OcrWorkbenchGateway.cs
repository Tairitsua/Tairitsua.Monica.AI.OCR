using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Monica.Core.Results;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Extensions;
using Tairitsua.Monica.AI.OCR.Facades;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

namespace Tairitsua.Monica.AI.OCR.UI.UIOcr.Support;

internal sealed class OcrWorkbenchGateway : IOcrWorkbenchGateway
{
    private const int MAXIMUM_RENDERABLE_RESOURCE_BYTES = 8 * 1024 * 1024;
    private const int MAXIMUM_EXPORT_RESOURCE_BYTES = 16 * 1024 * 1024;
    private const long MAXIMUM_TOTAL_EXPORT_BYTES = 64L * 1024 * 1024;
    private static readonly JsonSerializerOptions JSON_OPTIONS = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly IOcrProcessorCatalog _catalog;
    private readonly OcrRecognitionFacade _recognitionFacade;
    private readonly DocumentParsingFacade _parsingFacade;

    public OcrWorkbenchGateway(
        IOcrProcessorCatalog catalog,
        OcrRecognitionFacade recognitionFacade,
        DocumentParsingFacade parsingFacade)
    {
        _catalog = catalog;
        _recognitionFacade = recognitionFacade;
        _parsingFacade = parsingFacade;
        Processors = catalog.Processors
            .Select(static processor => MapProcessor(processor.Descriptor))
            .ToArray();
    }

    public IReadOnlyList<OcrProcessorChoice> Processors { get; }

    public async Task<OcrReviewResult> ExecuteAsync(
        OcrWorkbenchRequest request,
        IProgress<OcrWorkbenchProgress> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        if (!_catalog.TryGetProcessor(request.ProcessorId, out var processor))
        {
            throw new OcrWorkbenchGatewayException("Messages:NoProcessor");
        }

        var descriptor = processor.Descriptor;
        var language = request.Language is null ? null : new OcrLanguage(request.Language);
        var preprocessing = GetPreprocessing(request);
        var adapter = new ProgressAdapter(progress);
        return request.Mode switch
        {
            OcrWorkbenchMode.Recognition => await RecognizeAsync(
                request,
                descriptor,
                language,
                preprocessing,
                adapter,
                cancellationToken),
            OcrWorkbenchMode.DocumentParsing => await ParseAsync(
                request,
                descriptor,
                language,
                preprocessing,
                adapter,
                cancellationToken),
            _ => throw new OcrWorkbenchGatewayException("Messages:OperationUnsupported")
        };
    }

    public async ValueTask<OcrProcessorHealthView> CheckHealthAsync(
        string processorId,
        CancellationToken cancellationToken)
    {
        if (!_catalog.TryGetProcessor(processorId, out var processor))
        {
            throw new OcrWorkbenchGatewayException("Messages:NoProcessor");
        }

        Res<OcrProcessorHealth> response = processor is IOcrRecognizer
            ? await _recognitionFacade.CheckHealthAsync(processorId, cancellationToken)
            : await _parsingFacade.CheckHealthAsync(processorId, cancellationToken);
        if (response.IsFailed(out var error, out var health))
        {
            throw CreateFailure(error);
        }

        return new OcrProcessorHealthView(
            health.Processor.Id,
            health.IsAvailable,
            health.Latency);
    }

    private async Task<OcrReviewResult> RecognizeAsync(
        OcrWorkbenchRequest request,
        OcrProcessorDescriptor descriptor,
        OcrLanguage? language,
        OcrPreprocessingFeatures preprocessing,
        IProgress<OcrOperationProgress> progress,
        CancellationToken cancellationToken)
    {
        if (descriptor.Capabilities.Recognition is not { } capabilities)
        {
            throw new OcrWorkbenchGatewayException("Messages:OperationUnsupported");
        }

        var options = new OcrRecognitionOptions(
            language,
            capabilities.SupportsMinimumConfidenceFilter && request.MinimumConfidence is { } minimumConfidence
                ? OcrConfidence.FromRatio(minimumConfidence)
                : null,
            preprocessing);
        var response = await _recognitionFacade.RecognizeAsync(
            descriptor.Id,
            request.Document.Content,
            request.Document.FileName,
            options,
            progress,
            cancellationToken);
        if (response.IsFailed(out var error, out var result))
        {
            throw CreateFailure(error);
        }

        return MapRecognitionResult(result, request.Document.FileName);
    }

    private async Task<OcrReviewResult> ParseAsync(
        OcrWorkbenchRequest request,
        OcrProcessorDescriptor descriptor,
        OcrLanguage? language,
        OcrPreprocessingFeatures preprocessing,
        IProgress<OcrOperationProgress> progress,
        CancellationToken cancellationToken)
    {
        if (descriptor.Capabilities.DocumentParsing is not { } capabilities)
        {
            throw new OcrWorkbenchGatewayException("Messages:OperationUnsupported");
        }

        var options = new DocumentParsingOptions(
            language,
            capabilities.SupportsMinimumConfidenceFilter && request.MinimumConfidence is { } minimumConfidence
                ? OcrConfidence.FromRatio(minimumConfidence)
                : null,
            preprocessing,
            request.ParsingFeatures,
            request.ParsingExports);
        var response = await _parsingFacade.ParseAsync(
            descriptor.Id,
            request.Document.Content,
            request.Document.FileName,
            options,
            progress,
            cancellationToken);
        if (response.IsFailed(out var error, out var result))
        {
            throw CreateFailure(error);
        }

        return MapParsingResult(result, request.Document.FileName);
    }

    private static OcrProcessorChoice MapProcessor(OcrProcessorDescriptor descriptor)
    {
        var execution = descriptor.Capabilities.Execution;
        return new OcrProcessorChoice(
            descriptor.Id,
            descriptor.DisplayName,
            descriptor.Version,
            descriptor.Capabilities.Recognition is { } recognition
                ? MapOperation(
                    recognition.SupportedDocumentFormats,
                    recognition.SupportedPreprocessing,
                    recognition.Languages,
                    recognition.ReturnsConfidence,
                    recognition.SupportsMinimumConfidenceFilter,
                    DocumentParsingFeatures.None,
                    DocumentExportFormats.None)
                : null,
            descriptor.Capabilities.DocumentParsing is { } parsing
                ? MapOperation(
                    parsing.SupportedDocumentFormats,
                    parsing.SupportedPreprocessing,
                    parsing.Languages,
                    parsing.ReturnsConfidence,
                    parsing.SupportsMinimumConfidenceFilter,
                    parsing.SupportedFeatures,
                    parsing.SupportedExports)
                : null,
            execution.SupportsCancellation,
            MapProgressAccuracy(execution.AnalysisProgressAccuracy));
    }

    private static OcrProcessorOperationChoice MapOperation(
        IReadOnlySet<OcrDocumentFormat> formats,
        OcrPreprocessingFeatures preprocessing,
        OcrLanguageCapabilities languages,
        bool returnsConfidence,
        bool supportsMinimumConfidenceFilter,
        DocumentParsingFeatures supportedFeatures,
        DocumentExportFormats supportedExports) =>
        new(
            formats.SelectMany(GetExtensions).ToHashSet(StringComparer.OrdinalIgnoreCase),
            preprocessing.HasFlag(OcrPreprocessingFeatures.DocumentOrientationClassification),
            preprocessing.HasFlag(OcrPreprocessingFeatures.DocumentUnwarping),
            preprocessing.HasFlag(OcrPreprocessingFeatures.TextLineOrientation),
            languages.HintMode is not OcrLanguageHintMode.Unavailable &&
            languages.SelectableLanguageHints.Count > 0,
            languages.SelectableLanguageHints.Select(static language => language.Tag).ToArray(),
            languages.SupportedOutputLanguages.Select(static language => language.Tag).ToArray(),
            languages.SupportsAutomaticDetection,
            returnsConfidence,
            supportsMinimumConfidenceFilter,
            supportedFeatures,
            supportedExports);

    private static OcrWorkbenchProgressAccuracy MapProgressAccuracy(OcrProgressAccuracy accuracy) => accuracy switch
    {
        OcrProgressAccuracy.Measured => OcrWorkbenchProgressAccuracy.Measured,
        OcrProgressAccuracy.Estimated => OcrWorkbenchProgressAccuracy.Estimated,
        _ => OcrWorkbenchProgressAccuracy.Indeterminate
    };

    private static OcrReviewResult MapRecognitionResult(
        OcrRecognitionResult result,
        string sourceFileName)
    {
        var resources = result.Resources.ToDictionary(static resource => resource.Id, StringComparer.Ordinal);
        var pages = result.Pages.Select(page => new OcrReviewPage(
            page.PageNumber,
            page.CoordinateSpace.Extent.Width,
            page.CoordinateSpace.Extent.Height,
            MapVisual(page.AlignedVisual, resources),
            page.Regions.Select((region, index) => new OcrReviewElement(
                region.Id,
                index + 1,
                OcrReviewElementKind.Text,
                region.Text,
                null,
                region.Confidence?.Ratio,
                MapPolygon(region.Polygon))).ToArray())).ToArray();
        var canonicalJson = JsonSerializer.Serialize(result, JSON_OPTIONS);
        var exports = new List<OcrExportFile>
        {
            CreateTextExport(
                "canonical-json",
                OcrExportKind.CanonicalJson,
                GetExportFileName(sourceFileName, ".ocr.json"),
                "application/json",
                canonicalJson)
        };
        exports.Add(CreateTextExport(
            "plain-text",
            OcrExportKind.PlainText,
            GetExportFileName(sourceFileName, ".txt"),
            "text/plain; charset=utf-8",
            result.FullText));

        return new OcrReviewResult(
            result.Processor.Id,
            result.Processor.DisplayName,
            result.Processor.Version,
            OcrWorkbenchMode.Recognition,
            result.RecognitionDuration,
            pages,
            canonicalJson,
            result.FullText,
            null,
            exports);
    }

    private static OcrReviewResult MapParsingResult(
        DocumentParsingResult result,
        string sourceFileName)
    {
        ValidateExportResources(result.Resources);
        var resources = result.Resources.ToDictionary(static resource => resource.Id, StringComparer.Ordinal);
        var previewResources = new Dictionary<string, OcrReviewResource?>(StringComparer.Ordinal);
        var pages = result.Pages.Select(page => new OcrReviewPage(
            page.PageNumber,
            page.CoordinateSpace.Extent.Width,
            page.CoordinateSpace.Extent.Height,
            MapVisual(page.AlignedVisual, resources),
            page.Blocks.Select((block, index) =>
                MapBlock(block, index + 1, resources, previewResources)).ToArray())).ToArray();
        var plainText = BuildParsingPlainText(pages);
        var canonicalJson = JsonSerializer.Serialize(result, JSON_OPTIONS);
        var markdown = result.Markdown ?? JoinPageMarkdown(result.Pages);
        var exports = new List<OcrExportFile>
        {
            CreateTextExport(
                "canonical-json",
                OcrExportKind.CanonicalJson,
                GetExportFileName(sourceFileName, ".ocr.json"),
                "application/json",
                canonicalJson)
        };
        if (!string.IsNullOrWhiteSpace(markdown))
        {
            exports.Add(new OcrExportFile(
                "markdown-archive",
                OcrExportKind.MarkdownArchive,
                GetExportFileName(sourceFileName, ".markdown.zip"),
                "application/zip",
                CreateMarkdownArchive(markdown, result.Resources)));
        }

        exports.AddRange(result.Resources
            .Where(static resource => resource.Kind is OcrResourceKind.Docx)
            .Select(resource => new OcrExportFile(
                $"docx:{resource.Id}",
                OcrExportKind.Docx,
                resource.FileName,
                resource.MediaType,
                resource.ToArray())));

        return new OcrReviewResult(
            result.Processor.Id,
            result.Processor.DisplayName,
            result.Processor.Version,
            OcrWorkbenchMode.DocumentParsing,
            result.ParsingDuration,
            pages,
            canonicalJson,
            plainText,
            markdown,
            exports);
    }

    private static string? BuildParsingPlainText(IEnumerable<OcrReviewPage> pages)
    {
        var values = pages
            .OrderBy(static page => page.PageNumber)
            .SelectMany(static page => page.Elements.OrderBy(static element => element.Sequence))
            .Select(BuildElementPlainText)
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .ToArray();
        return values.Length == 0 ? null : string.Join("\n\n", values);
    }

    private static string? BuildElementPlainText(OcrReviewElement element)
    {
        var values = new List<string>();
        if (!string.IsNullOrWhiteSpace(element.Text))
        {
            values.Add(element.Text);
        }

        if (element.Table is { } table)
        {
            values.Add(string.Join("\n", table.Rows.Select(static row =>
                string.Join("\t", row.Cells
                    .Where(static cell => !cell.IsPlaceholder)
                    .OrderBy(static cell => cell.Column)
                    .Select(static cell => cell.Text)))));
        }

        if (element.KeyValues is { Count: > 0 } entries)
        {
            values.Add(string.Join("\n", entries.Select(static entry => $"{entry.Key}: {entry.Value}")));
        }

        return values.Count == 0 ? null : string.Join("\n", values);
    }

    private static OcrReviewElement MapBlock(
        OcrDocumentBlock block,
        int sequence,
        Dictionary<string, OcrDocumentResource> resources,
        Dictionary<string, OcrReviewResource?> previewResources)
    {
        var polygon = MapPolygon(block.Polygon);
        var confidence = block.Confidence?.Ratio;
        return block switch
        {
            OcrTextBlock text => new OcrReviewElement(
                text.Id, sequence, OcrReviewElementKind.Text, text.Text, null, confidence, polygon),
            OcrTableBlock table => new OcrReviewElement(
                table.Id, sequence, OcrReviewElementKind.Table, null, table.Markdown, confidence, polygon,
                Table: MapTable(table.Table)),
            OcrFormulaBlock formula => new OcrReviewElement(
                formula.Id, sequence, OcrReviewElementKind.Formula, formula.Latex, null, confidence, polygon),
            OcrChartBlock chart => new OcrReviewElement(
                chart.Id,
                sequence,
                OcrReviewElementKind.Chart,
                JoinText(chart.Title, chart.Summary),
                null,
                confidence,
                polygon,
                Table: chart.Data is null ? null : MapTable(chart.Data),
                Resource: MapResource(chart.ResourceId, resources, previewResources)),
            OcrSealBlock seal => new OcrReviewElement(
                seal.Id,
                sequence,
                OcrReviewElementKind.Seal,
                seal.Text,
                null,
                confidence,
                polygon,
                Resource: MapResource(seal.ResourceId, resources, previewResources)),
            OcrImageBlock image => new OcrReviewElement(
                image.Id,
                sequence,
                OcrReviewElementKind.Image,
                image.AlternativeText,
                null,
                confidence,
                polygon,
                Resource: MapResource(image.ResourceId, resources, previewResources)),
            OcrKeyValueBlock keyValue => new OcrReviewElement(
                keyValue.Id,
                sequence,
                OcrReviewElementKind.KeyValue,
                null,
                null,
                confidence,
                polygon,
                KeyValues: keyValue.Entries
                    .Select(static entry => new OcrReviewKeyValue(entry.Key, entry.Value))
                    .ToArray()),
            OcrUnknownBlock unknown => new OcrReviewElement(
                unknown.Id, sequence, OcrReviewElementKind.Unknown, unknown.Text, null, confidence, polygon),
            _ => new OcrReviewElement(
                block.Id, sequence, OcrReviewElementKind.Unknown, block.Kind.ToString(), null, confidence, polygon)
        };
    }

    private static OcrReviewTable MapTable(OcrTable table)
    {
        var cellsByPosition = table.Cells.ToDictionary(
            static cell => (cell.Row, cell.Column));
        var occupied = new bool[table.RowCount, table.ColumnCount];
        foreach (var cell in table.Cells)
        {
            for (var row = cell.Row; row < cell.Row + cell.RowSpan; row++)
            {
                for (var column = cell.Column; column < cell.Column + cell.ColumnSpan; column++)
                {
                    occupied[row, column] = true;
                }
            }
        }

        var rows = new OcrReviewTableRow[table.RowCount];
        for (var row = 0; row < table.RowCount; row++)
        {
            var reviewCells = new List<OcrReviewTableCell>();
            for (var column = 0; column < table.ColumnCount;)
            {
                if (cellsByPosition.TryGetValue((row, column), out var cell))
                {
                    reviewCells.Add(new OcrReviewTableCell(
                        cell.Row,
                        cell.Column,
                        cell.Text,
                        cell.RowSpan,
                        cell.ColumnSpan));
                    column += cell.ColumnSpan;
                }
                else if (occupied[row, column])
                {
                    column++;
                }
                else
                {
                    reviewCells.Add(new OcrReviewTableCell(
                        row,
                        column,
                        string.Empty,
                        IsPlaceholder: true));
                    column++;
                }
            }

            rows[row] = new OcrReviewTableRow(row, reviewCells);
        }

        return new OcrReviewTable(table.ColumnCount, rows);
    }

    private static OcrReviewPolygon MapPolygon(OcrPolygon polygon) =>
        new(polygon.Points.Select(static point => new OcrReviewPoint(point.X, point.Y)));

    private static OcrReviewVisual? MapVisual(
        OcrPageVisual? visual,
        Dictionary<string, OcrDocumentResource> resources)
    {
        if (visual is null ||
            !resources.TryGetValue(visual.ResourceId, out var resource) ||
            !TryGetRenderableRaster(resource, visual.RasterSize, out var content))
        {
            return null;
        }

        return new OcrReviewVisual(
            resource.MediaType,
            $"data:{resource.MediaType};base64,{Convert.ToBase64String(content)}",
            visual.RasterSize.Width,
            visual.RasterSize.Height);
    }

    private static OcrReviewResource? MapResource(
        string? resourceId,
        Dictionary<string, OcrDocumentResource> resources,
        Dictionary<string, OcrReviewResource?> previewResources)
    {
        if (resourceId is null)
        {
            return null;
        }

        if (previewResources.TryGetValue(resourceId, out var cached))
        {
            return cached;
        }

        if (!resources.TryGetValue(resourceId, out var resource) ||
            !TryGetRenderableRaster(resource, expectedSize: null, out var content))
        {
            previewResources.Add(resourceId, null);
            return null;
        }

        var mapped = new OcrReviewResource(
            resource.FileName,
            resource.MediaType,
            $"data:{resource.MediaType};base64,{Convert.ToBase64String(content)}");
        previewResources.Add(resourceId, mapped);
        return mapped;
    }

    private static byte[] CreateMarkdownArchive(
        string markdown,
        IReadOnlyList<OcrDocumentResource> resources)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var markdownEntry = archive.CreateEntry("document.md", CompressionLevel.SmallestSize);
            using (var writer = new StreamWriter(markdownEntry.Open(), new UTF8Encoding(false)))
            {
                writer.Write(markdown);
            }

            foreach (var resource in resources.Where(static resource =>
                         resource.Kind is not OcrResourceKind.PageVisual and not OcrResourceKind.Docx))
            {
                var entry = archive.CreateEntry($"assets/{resource.FileName}", CompressionLevel.SmallestSize);
                using var destination = entry.Open();
                using var source = resource.OpenRead();
                source.CopyTo(destination);
            }
        }

        return stream.ToArray();
    }

    private static void ValidateExportResources(IReadOnlyList<OcrDocumentResource> resources)
    {
        var exportResources = resources
            .Where(static resource => resource.Kind is not OcrResourceKind.PageVisual)
            .ToArray();
        if (exportResources
            .Select(static resource => resource.FileName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count() != exportResources.Length)
        {
            throw new OcrWorkbenchGatewayException("Messages:InvalidProcessorResponse");
        }

        if (exportResources.Any(static resource => resource.Length > MAXIMUM_EXPORT_RESOURCE_BYTES) ||
            exportResources.Sum(static resource => (long)resource.Length) > MAXIMUM_TOTAL_EXPORT_BYTES)
        {
            throw new OcrWorkbenchGatewayException("Messages:ResultResourcesTooLarge");
        }
    }

    private static OcrWorkbenchGatewayException CreateFailure(Res error)
    {
        var hasOcrErrorCode = error.TryGetOcrErrorCode(out var errorCode);
        OcrLimitViolation? limitViolation = null;
        if (hasOcrErrorCode && errorCode == OcrErrorCode.PayloadTooLarge)
        {
            _ = error.TryGetOcrLimitViolation(out limitViolation);
        }

        var key = hasOcrErrorCode ? errorCode switch
        {
            OcrErrorCode.InvalidInput => "Messages:InvalidRequest",
            OcrErrorCode.PayloadTooLarge => "Messages:ProcessorLimitExceeded",
            OcrErrorCode.UnsupportedFormat => "Messages:ProcessorUnsupportedInput",
            OcrErrorCode.ProcessorNotFound => "Messages:NoProcessor",
            OcrErrorCode.OperationNotSupported => "Messages:OperationUnsupported",
            OcrErrorCode.ProcessorUnavailable => "Messages:ProcessorUnavailable",
            OcrErrorCode.ProcessorTimeout => "Messages:ProcessorTimeout",
            OcrErrorCode.InvalidProcessorResponse => "Messages:InvalidProcessorResponse",
            OcrErrorCode.ProcessorFailure => "Messages:OperationFailed",
            _ => "Messages:OperationFailed"
        } : "Messages:OperationFailed";
        return new OcrWorkbenchGatewayException(key, limitViolation);
    }

    private static OcrPreprocessingFeatures GetPreprocessing(OcrWorkbenchRequest request)
    {
        var value = OcrPreprocessingFeatures.None;
        if (request.UseDocumentOrientation)
        {
            value |= OcrPreprocessingFeatures.DocumentOrientationClassification;
        }

        if (request.UseDocumentUnwarping)
        {
            value |= OcrPreprocessingFeatures.DocumentUnwarping;
        }

        if (request.UseTextLineOrientation)
        {
            value |= OcrPreprocessingFeatures.TextLineOrientation;
        }

        return value;
    }

    private static IEnumerable<string> GetExtensions(OcrDocumentFormat format) => format switch
    {
        OcrDocumentFormat.Png => [".png"],
        OcrDocumentFormat.Jpeg => [".jpg", ".jpeg"],
        OcrDocumentFormat.WebP => [".webp"],
        OcrDocumentFormat.Bmp => [".bmp"],
        OcrDocumentFormat.Tiff => [".tif", ".tiff"],
        OcrDocumentFormat.Pdf => [".pdf"],
        _ => []
    };

    private static OcrExportFile CreateTextExport(
        string id,
        OcrExportKind kind,
        string fileName,
        string mediaType,
        string text) =>
        new(id, kind, fileName, mediaType, new UTF8Encoding(false).GetBytes(text));

    private static string GetExportFileName(string sourceFileName, string extension)
    {
        var sourceBaseName = Path.GetFileNameWithoutExtension(Path.GetFileName(sourceFileName));
        return OcrPortableFileName.SanitizeLeafName(
            $"{sourceBaseName}{extension}",
            $"ocr-result{extension}");
    }

    private static string? JoinText(string? first, string? second)
    {
        var values = new[] { first, second }.Where(static value => !string.IsNullOrWhiteSpace(value));
        var result = string.Join(Environment.NewLine, values);
        return result.Length == 0 ? null : result;
    }

    private static string? JoinPageMarkdown(IReadOnlyList<DocumentParsingPage> pages)
    {
        var result = string.Join(
            $"{Environment.NewLine}{Environment.NewLine}",
            pages.Select(static page => page.Markdown)
                .Where(static markdown => !string.IsNullOrWhiteSpace(markdown)));
        return result.Length == 0 ? null : result;
    }

    private static bool TryGetRenderableRaster(
        OcrDocumentResource resource,
        OcrRasterSize? expectedSize,
        out byte[] content)
    {
        content = [];
        if (resource.Length > MAXIMUM_RENDERABLE_RESOURCE_BYTES ||
            !IsBrowserSafeRaster(resource.MediaType))
        {
            return false;
        }

        var candidate = resource.ToArray();
        if (!TryReadRasterSize(resource.MediaType, candidate, out var actualSize) ||
            expectedSize is { } expected && actualSize != expected)
        {
            return false;
        }

        content = candidate;
        return true;
    }

    private static bool TryReadRasterSize(
        string mediaType,
        ReadOnlySpan<byte> content,
        out OcrRasterSize size)
    {
        var dimensions = mediaType.ToLowerInvariant() switch
        {
            "image/png" => TryReadPngSize(content),
            "image/jpeg" => TryReadJpegSize(content),
            "image/webp" => TryReadWebPSize(content),
            _ => null
        };
        if (dimensions is not { Width: > 0, Height: > 0 } value ||
            !IsRenderableRasterSize(value.Width, value.Height))
        {
            size = default;
            return false;
        }

        size = new OcrRasterSize(value.Width, value.Height);
        return true;
    }

    private static (int Width, int Height)? TryReadPngSize(ReadOnlySpan<byte> content)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        if (content.Length < 33 ||
            !content[..signature.Length].SequenceEqual(signature) ||
            BinaryPrimitives.ReadUInt32BigEndian(content.Slice(8, 4)) != 13 ||
            !content.Slice(12, 4).SequenceEqual("IHDR"u8) ||
            !IsValidPngColorEncoding(content[24], content[25]) ||
            content[26] != 0 ||
            content[27] != 0 ||
            content[28] > 1 ||
            BinaryPrimitives.ReadUInt32BigEndian(content.Slice(29, 4)) != ComputePngCrc(content.Slice(12, 17)))
        {
            return null;
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(content.Slice(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(content.Slice(20, 4));
        return width is 0 or > int.MaxValue || height is 0 or > int.MaxValue
            ? null
            : ((int)width, (int)height);
    }

    private static bool IsValidPngColorEncoding(byte bitDepth, byte colorType) => colorType switch
    {
        0 => bitDepth is 1 or 2 or 4 or 8 or 16,
        2 or 4 or 6 => bitDepth is 8 or 16,
        3 => bitDepth is 1 or 2 or 4 or 8,
        _ => false
    };

    private static uint ComputePngCrc(ReadOnlySpan<byte> content)
    {
        var crc = uint.MaxValue;
        foreach (var value in content)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : 0xedb88320u ^ (crc >> 1);
            }
        }

        return ~crc;
    }

    private static (int Width, int Height)? TryReadJpegSize(ReadOnlySpan<byte> content)
    {
        if (content.Length < 4 ||
            content[0] != 0xff ||
            content[1] != 0xd8 ||
            content[2] != 0xff)
        {
            return null;
        }

        var offset = 2;
        while (offset < content.Length)
        {
            while (offset < content.Length && content[offset] == 0xff)
            {
                offset++;
            }

            if (offset >= content.Length)
            {
                return null;
            }

            var marker = content[offset++];
            if (marker is 0xd8 or 0x01 || marker is >= 0xd0 and <= 0xd7)
            {
                continue;
            }

            if (marker is 0xd9 or 0xda || offset + 2 > content.Length)
            {
                return null;
            }

            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(content.Slice(offset, 2));
            if (segmentLength < 2 || offset + segmentLength > content.Length)
            {
                return null;
            }

            if (IsJpegStartOfFrame(marker) && segmentLength >= 7)
            {
                var height = BinaryPrimitives.ReadUInt16BigEndian(content.Slice(offset + 3, 2));
                var width = BinaryPrimitives.ReadUInt16BigEndian(content.Slice(offset + 5, 2));
                return width == 0 || height == 0 ? null : (width, height);
            }

            offset += segmentLength;
        }

        return null;
    }

    private static bool IsJpegStartOfFrame(byte marker) => marker is
        0xc0 or 0xc1 or 0xc2 or 0xc3 or
        0xc5 or 0xc6 or 0xc7 or
        0xc9 or 0xca or 0xcb or
        0xcd or 0xce or 0xcf;

    private static (int Width, int Height)? TryReadWebPSize(ReadOnlySpan<byte> content)
    {
        if (content.Length < 20 ||
            !content[..4].SequenceEqual("RIFF"u8) ||
            !content.Slice(8, 4).SequenceEqual("WEBP"u8) ||
            (long)BinaryPrimitives.ReadUInt32LittleEndian(content.Slice(4, 4)) + 8 > content.Length)
        {
            return null;
        }

        var format = content.Slice(12, 4);
        if (format.SequenceEqual("VP8X"u8) && content.Length >= 30)
        {
            return (
                ReadUInt24LittleEndian(content.Slice(24, 3)) + 1,
                ReadUInt24LittleEndian(content.Slice(27, 3)) + 1);
        }

        if (format.SequenceEqual("VP8L"u8) && content.Length >= 25 && content[20] == 0x2f)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(content.Slice(21, 4));
            return ((int)(bits & 0x3fff) + 1, (int)((bits >> 14) & 0x3fff) + 1);
        }

        if (format.SequenceEqual("VP8 "u8) &&
            content.Length >= 30 &&
            content[23] == 0x9d &&
            content[24] == 0x01 &&
            content[25] == 0x2a)
        {
            return (
                BinaryPrimitives.ReadUInt16LittleEndian(content.Slice(26, 2)) & 0x3fff,
                BinaryPrimitives.ReadUInt16LittleEndian(content.Slice(28, 2)) & 0x3fff);
        }

        return null;
    }

    private static int ReadUInt24LittleEndian(ReadOnlySpan<byte> value) =>
        value[0] | (value[1] << 8) | (value[2] << 16);

    private static bool IsRenderableRasterSize(int width, int height) =>
        width <= OcrResultLimits.MaximumRasterDimension &&
        height <= OcrResultLimits.MaximumRasterDimension &&
        (long)width * height <= OcrResultLimits.MaximumRasterPixels;

    private static bool IsBrowserSafeRaster(string mediaType) => mediaType.ToLowerInvariant() switch
    {
        "image/png" or "image/jpeg" or "image/webp" => true,
        _ => false
    };

    private sealed class ProgressAdapter(IProgress<OcrWorkbenchProgress> target) : IProgress<OcrOperationProgress>
    {
        public void Report(OcrOperationProgress value)
        {
            ArgumentNullException.ThrowIfNull(value);
            target.Report(new OcrWorkbenchProgress(
                value.Stage switch
                {
                    OcrOperationStage.Uploading => OcrWorkbenchProgressStage.Uploading,
                    OcrOperationStage.Queued => OcrWorkbenchProgressStage.Queued,
                    OcrOperationStage.Analyzing => OcrWorkbenchProgressStage.Analyzing,
                    OcrOperationStage.Finalizing => OcrWorkbenchProgressStage.Finalizing,
                    OcrOperationStage.Completed => OcrWorkbenchProgressStage.Completed,
                    _ => OcrWorkbenchProgressStage.Analyzing
                },
                MapProgressAccuracy(value.Accuracy),
                value.Fraction,
                value.CompletedUnits,
                value.TotalUnits,
                value.Unit switch
                {
                    OcrProgressUnit.Bytes => "Bytes",
                    OcrProgressUnit.Pages => "Pages",
                    OcrProgressUnit.Blocks => "Blocks",
                    _ => null
                },
                value.Elapsed,
                value.EstimatedRemaining));
        }
    }
}
