using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Models;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Models;

namespace Tairitsua.Monica.AI.OCR.PaddleOCR.Services;

internal static class PaddleResultMapper
{
    private const int MaximumResourceBytes = 32 * 1024 * 1024;
    private const int MaximumTableMarkupLength = OcrTable.MaximumTotalTextLength;
    private static ReadOnlySpan<byte> PngSignature => [137, 80, 78, 71, 13, 10, 26, 10];

    internal static OcrRecognitionResult MapRecognition(
        OcrProcessorDescriptor descriptor,
        PaddleJobExecutionResult execution,
        OcrConfidence? minimumConfidence)
    {
        try
        {
            var resources = new List<OcrDocumentResource>();
            var pages = execution.Result.Pages!
                .Select((page, index) => MapRecognitionPage(
                    page!,
                    index + 1,
                    resources,
                    minimumConfidence))
                .ToArray();
            return new OcrRecognitionResult(descriptor, pages, execution.Duration, resources);
        }
        catch (OcrException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is ArgumentException or FormatException or InvalidOperationException or OverflowException)
        {
            throw InvalidResponse(exception);
        }
    }

    internal static DocumentParsingResult MapDocumentParsing(
        OcrProcessorDescriptor descriptor,
        PaddleJobExecutionResult execution,
        bool includeConfidence,
        bool includeMarkdown,
        bool includeDocx,
        OcrConfidence? minimumConfidence,
        DocumentParsingFeatures requestedFeatures)
    {
        try
        {
            var resources = new List<OcrDocumentResource>();
            var pageMarkdown = new List<string>();
            var pages = execution.Result.Pages!
                .Select((page, index) =>
                {
                    var mapped = MapParsingPage(
                        page!,
                        index + 1,
                        includeConfidence,
                        includeMarkdown,
                        includeDocx,
                        minimumConfidence,
                        requestedFeatures,
                        resources);
                    if (mapped.Markdown is not null)
                    {
                        pageMarkdown.Add(mapped.Markdown);
                    }

                    return mapped;
                })
                .ToArray();
            var markdown = pageMarkdown.Count == 0 ? null : string.Join("\n\n", pageMarkdown);
            var retainedResources = RetainParsingResources(resources, pages, markdown);
            return new DocumentParsingResult(descriptor, pages, execution.Duration, retainedResources, markdown);
        }
        catch (OcrException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is ArgumentException or FormatException or InvalidOperationException or OverflowException)
        {
            throw InvalidResponse(exception);
        }
    }

    private static OcrRecognitionPage MapRecognitionPage(
        PaddlePageResult page,
        int expectedPageNumber,
        ICollection<OcrDocumentResource> resources,
        OcrConfidence? minimumConfidence)
    {
        var context = MapPageContext(page, expectedPageNumber, resources);
        var provider = RequireObject(page.ProviderResult);
        var texts = RequireArray(provider, "rec_texts");
        var scores = RequireArray(provider, "rec_scores");
        var polygons = RequireArray(provider, "rec_polys");
        if (texts.GetArrayLength() != scores.GetArrayLength() ||
            texts.GetArrayLength() != polygons.GetArrayLength())
        {
            throw InvalidResponse();
        }

        var regions = new List<OcrTextRegion>(texts.GetArrayLength());
        for (var index = 0; index < texts.GetArrayLength(); index++)
        {
            var text = texts[index].ValueKind == JsonValueKind.String ? texts[index].GetString() : null;
            if (string.IsNullOrWhiteSpace(text))
            {
                throw InvalidResponse();
            }

            var score = RequireRatio(scores[index]);
            if (minimumConfidence is not null && score < minimumConfidence.Value.Ratio)
            {
                continue;
            }

            regions.Add(new OcrTextRegion(
                $"page-{expectedPageNumber}-text-{index + 1}",
                text,
                MapPolygon(polygons[index]),
                OcrConfidence.FromRatio(score)));
        }

        return new OcrRecognitionPage(
            expectedPageNumber,
            context.InputRaster,
            context.CoordinateSpace,
            regions,
            context.Visual);
    }

    private static DocumentParsingPage MapParsingPage(
        PaddlePageResult page,
        int expectedPageNumber,
        bool includeConfidence,
        bool includeMarkdown,
        bool includeDocx,
        OcrConfidence? minimumConfidence,
        DocumentParsingFeatures requestedFeatures,
        ICollection<OcrDocumentResource> resources)
    {
        var context = MapPageContext(page, expectedPageNumber, resources);
        var pageResources = AddPageResources(page.Resources, expectedPageNumber, resources);
        if (includeDocx)
        {
            AddDocxResource(page.Docx, expectedPageNumber, resources);
        }

        var provider = RequireObject(page.ProviderResult);
        var parsing = RequireArray(provider, "parsing_res_list");
        var layoutScores = includeConfidence ? ReadLayoutScores(provider) : Array.Empty<LayoutScore>();
        var blocks = new List<OcrDocumentBlock>(parsing.GetArrayLength());
        for (var index = 0; index < parsing.GetArrayLength(); index++)
        {
            var providerBlock = RequireObject(parsing[index]);
            var normalizedLabel = NormalizeLabel(
                GetOptionalString(providerBlock, "block_label")?.Trim().ToLowerInvariant() ?? "unknown");
            if (!IsRequestedProviderLabel(normalizedLabel, requestedFeatures))
            {
                continue;
            }

            var block = MapBlock(
                providerBlock,
                expectedPageNumber,
                index,
                includeConfidence,
                layoutScores,
                pageResources);
            if (!IsRequestedBlock(block, requestedFeatures))
            {
                continue;
            }

            if (minimumConfidence is not null &&
                block.Confidence is not null &&
                block.Confidence.Value.Ratio < minimumConfidence.Value.Ratio)
            {
                continue;
            }

            blocks.Add(block);
        }

        var markdown = includeMarkdown
            ? RewriteMarkdownResourceReferences(page.Markdown?.Text, pageResources)
            : null;

        return new DocumentParsingPage(
            expectedPageNumber,
            context.InputRaster,
            context.CoordinateSpace,
            blocks,
            markdown,
            context.Visual);
    }

    private static bool IsRequestedBlock(
        OcrDocumentBlock block,
        DocumentParsingFeatures requestedFeatures) => block switch
        {
            OcrTextBlock => requestedFeatures.HasFlag(DocumentParsingFeatures.Text),
            OcrTableBlock => requestedFeatures.HasFlag(DocumentParsingFeatures.Tables),
            OcrFormulaBlock => requestedFeatures.HasFlag(DocumentParsingFeatures.Formulas),
            OcrChartBlock => requestedFeatures.HasFlag(DocumentParsingFeatures.Charts),
            OcrSealBlock => requestedFeatures.HasFlag(DocumentParsingFeatures.Seals),
            OcrImageBlock => requestedFeatures.HasFlag(DocumentParsingFeatures.Images),
            // Unknown provider labels are lossless forward-compatibility data,
            // not a known feature that callers can safely opt out of.
            OcrUnknownBlock => true,
            _ => false
        };

    private static bool IsRequestedProviderLabel(
        string normalizedLabel,
        DocumentParsingFeatures requestedFeatures) => normalizedLabel switch
        {
            "text" => requestedFeatures.HasFlag(DocumentParsingFeatures.Text),
            "table" => requestedFeatures.HasFlag(DocumentParsingFeatures.Tables),
            "formula" => requestedFeatures.HasFlag(DocumentParsingFeatures.Formulas),
            "chart" => requestedFeatures.HasFlag(DocumentParsingFeatures.Charts),
            "seal" => requestedFeatures.HasFlag(DocumentParsingFeatures.Seals),
            "image" => requestedFeatures.HasFlag(DocumentParsingFeatures.Images),
            _ => true
        };

    private static OcrDocumentResource[] RetainParsingResources(
        IEnumerable<OcrDocumentResource> resources,
        IReadOnlyList<DocumentParsingPage> pages,
        string? markdown)
    {
        var retainedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            if (page.AlignedVisual is not null)
            {
                retainedIds.Add(page.AlignedVisual.ResourceId);
            }

            foreach (var block in page.Blocks)
            {
                switch (block)
                {
                    case OcrChartBlock { ResourceId: not null } chart:
                        retainedIds.Add(chart.ResourceId);
                        break;
                    case OcrSealBlock { ResourceId: not null } seal:
                        retainedIds.Add(seal.ResourceId);
                        break;
                    case OcrImageBlock image:
                        retainedIds.Add(image.ResourceId);
                        break;
                }
            }
        }

        return resources.Where(resource =>
            resource.Kind == OcrResourceKind.Docx ||
            retainedIds.Contains(resource.Id) ||
            markdown?.Contains($"assets/{resource.FileName}", StringComparison.Ordinal) == true).ToArray();
    }

    private static OcrDocumentBlock MapBlock(
        JsonElement block,
        int pageNumber,
        int index,
        bool includeConfidence,
        IReadOnlyList<LayoutScore> layoutScores,
        IReadOnlyDictionary<string, MappedResource> resources)
    {
        var label = GetOptionalString(block, "block_label")?.Trim().ToLowerInvariant() ?? "unknown";
        var content = GetOptionalString(block, "block_content") ?? string.Empty;
        var polygon = block.TryGetProperty("block_polygon_points", out var polygonValue) &&
                      polygonValue.ValueKind == JsonValueKind.Array
            ? MapPolygon(polygonValue)
            : MapBoundingBox(RequireProperty(block, "block_bbox"));
        var id = $"page-{pageNumber}-block-{GetStableBlockSuffix(block, index)}";
        var confidence = includeConfidence
            ? GetOptionalConfidence(block) ?? MatchLayoutConfidence(label, polygon.Bounds, layoutScores)
            : null;
        var resource = FindResource(content, resources) ?? FindResource(label, polygon.Bounds, resources);

        return NormalizeLabel(label) switch
        {
            "table" => new OcrTableBlock(id, ParseTable(content), polygon, confidence: confidence),
            "formula" => string.IsNullOrWhiteSpace(content)
                ? new OcrUnknownBlock(id, content, polygon, confidence)
                : new OcrFormulaBlock(id, content, polygon, confidence),
            "chart" => !string.IsNullOrWhiteSpace(content) || resource?.Kind == OcrResourceKind.ChartImage
                ? new OcrChartBlock(
                    id,
                    polygon,
                    summary: string.IsNullOrWhiteSpace(content) ? null : content,
                    resourceId: resource?.Kind == OcrResourceKind.ChartImage ? resource.Id : null,
                    confidence: confidence)
                : new OcrUnknownBlock(id, content, polygon, confidence),
            "seal" => !string.IsNullOrWhiteSpace(content) || resource?.Kind == OcrResourceKind.SealImage
                ? new OcrSealBlock(
                    id,
                    polygon,
                    text: string.IsNullOrWhiteSpace(content) ? null : content,
                    resourceId: resource?.Kind == OcrResourceKind.SealImage ? resource.Id : null,
                    confidence: confidence)
                : new OcrUnknownBlock(id, content, polygon, confidence),
            "image" when resource?.Kind == OcrResourceKind.ExtractedImage =>
                new OcrImageBlock(id, resource.Id, polygon, confidence: confidence),
            "text" when !string.IsNullOrWhiteSpace(content) => new OcrTextBlock(id, content, polygon, confidence),
            _ => new OcrUnknownBlock(id, content, polygon, confidence)
        };
    }

    private static PageContext MapPageContext(
        PaddlePageResult page,
        int expectedPageNumber,
        ICollection<OcrDocumentResource> resources)
    {
        if (page.PageNumber != expectedPageNumber ||
            page.InputWidth is not > 0 || page.InputHeight is not > 0 ||
            page.CoordinateWidth is not > 0 || page.CoordinateHeight is not > 0)
        {
            throw InvalidResponse();
        }

        var input = new OcrRasterSize(page.InputWidth.Value, page.InputHeight.Value);
        var extent = new OcrRasterSize(page.CoordinateWidth.Value, page.CoordinateHeight.Value);
        if (page.AlignedPageImage is null)
        {
            var coordinateSpace = input == extent
                ? OcrCoordinateSpace.InputRaster(input)
                : OcrCoordinateSpace.ProcessorAligned(extent);
            return new PageContext(input, coordinateSpace, null);
        }

        if (page.AlignedPageImage.Width != extent.Width || page.AlignedPageImage.Height != extent.Height)
        {
            throw InvalidResponse();
        }

        var resourceId = $"page-{expectedPageNumber}-visual";
        var visualResource = CreateResource(
            page.AlignedPageImage,
            resourceId,
            $"page-{expectedPageNumber}.png",
            OcrResourceKind.PageVisual,
            $"page-{expectedPageNumber}.png");
        ValidateAlignedPng(visualResource, extent);
        resources.Add(visualResource);
        return new PageContext(
            input,
            OcrCoordinateSpace.ProcessorAligned(extent),
            new OcrPageVisual(resourceId, extent));
    }

    private static void ValidateAlignedPng(OcrDocumentResource resource, OcrRasterSize expectedExtent)
    {
        if (!string.Equals(resource.MediaType, "image/png", StringComparison.OrdinalIgnoreCase))
        {
            throw InvalidResponse();
        }

        var value = resource.ToArray();
        if (value.Length < 33 ||
            !value.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature) ||
            BinaryPrimitives.ReadUInt32BigEndian(value.AsSpan(8, 4)) != 13 ||
            !value.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(value.AsSpan(16, 4)) != (uint)expectedExtent.Width ||
            BinaryPrimitives.ReadUInt32BigEndian(value.AsSpan(20, 4)) != (uint)expectedExtent.Height)
        {
            throw InvalidResponse();
        }
    }

    private static Dictionary<string, MappedResource> AddPageResources(
        IReadOnlyDictionary<string, PaddleBinaryPayload?>? providerResources,
        int pageNumber,
        ICollection<OcrDocumentResource> resources)
    {
        var mapped = new Dictionary<string, MappedResource>(StringComparer.Ordinal);
        if (providerResources is null)
        {
            return mapped;
        }

        var index = 0;
        var usedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (providerName, payload) in providerResources.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            if (payload is null || string.IsNullOrWhiteSpace(providerName))
            {
                throw InvalidResponse();
            }

            ValidateResourceReference(providerName);
            if (payload.FileName is not null)
            {
                ValidateResourceReference(payload.FileName);
            }

            index++;
            var kind = ClassifyResourceKind(providerName, payload.MediaType);
            var id = $"page-{pageNumber}-asset-{index}";
            var uniqueFileName = CreatePageUniqueFileName(pageNumber, payload.FileName ?? providerName);
            if (!usedFileNames.Add(uniqueFileName))
            {
                uniqueFileName = CreatePageUniqueFileName(
                    pageNumber,
                    $"{index}-{SanitizeFileName(payload.FileName ?? providerName)}");
                if (!usedFileNames.Add(uniqueFileName))
                {
                    throw InvalidResponse();
                }
            }
            var resource = CreateResource(payload, id, providerName, kind, uniqueFileName);
            resources.Add(resource);
            var value = new MappedResource(id, kind, resource.FileName);
            mapped[NormalizeResourceReference(providerName)] = value;
            mapped[NormalizeResourceReference(resource.FileName)] = value;
            if (payload.FileName is not null)
            {
                mapped[NormalizeResourceReference(payload.FileName)] = value;
            }
        }

        return mapped;
    }

    private static void AddDocxResource(
        PaddleBinaryPayload? payload,
        int pageNumber,
        ICollection<OcrDocumentResource> resources)
    {
        if (payload is null)
        {
            return;
        }

        resources.Add(CreateResource(
            payload,
            $"page-{pageNumber}-docx",
            $"page-{pageNumber}.docx",
            OcrResourceKind.Docx,
            $"page-{pageNumber}.docx"));
    }

    private static OcrDocumentResource CreateResource(
        PaddleBinaryPayload payload,
        string id,
        string fallbackFileName,
        OcrResourceKind kind,
        string? fileNameOverride = null)
    {
        if (string.IsNullOrWhiteSpace(payload.MediaType) || string.IsNullOrWhiteSpace(payload.Data))
        {
            throw InvalidResponse();
        }

        return new OcrDocumentResource(
            id,
            SanitizeFileName(fileNameOverride ?? payload.FileName ?? fallbackFileName),
            payload.MediaType,
            kind,
            Decode(payload.Data));
    }

    private static OcrResourceKind ClassifyResourceKind(string name, string? mediaType)
    {
        if (mediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
        {
            return OcrResourceKind.Attachment;
        }

        var normalized = name.ToLowerInvariant();
        if (normalized.Contains("chart", StringComparison.Ordinal))
        {
            return OcrResourceKind.ChartImage;
        }

        if (normalized.Contains("seal", StringComparison.Ordinal))
        {
            return OcrResourceKind.SealImage;
        }

        return OcrResourceKind.ExtractedImage;
    }

    private static MappedResource? FindResource(
        string content,
        IReadOnlyDictionary<string, MappedResource> resources)
    {
        var reference = NormalizeResourceReference(content);
        if (resources.TryGetValue(reference, out var exact))
        {
            return exact;
        }

        return resources
            .Where(pair => !string.IsNullOrEmpty(pair.Key) && content.Contains(pair.Key, StringComparison.Ordinal))
            .Select(static pair => pair.Value)
            .FirstOrDefault();
    }

    private static MappedResource? FindResource(
        string label,
        OcrBoundingBox bounds,
        IReadOnlyDictionary<string, MappedResource> resources)
    {
        var left = (long)Math.Truncate(bounds.X);
        var top = (long)Math.Truncate(bounds.Y);
        var right = (long)Math.Truncate(bounds.X + bounds.Width);
        var bottom = (long)Math.Truncate(bounds.Y + bounds.Height);
        var expected = FormattableString.Invariant(
            $"imgs/img_in_{label}_box_{left}_{top}_{right}_{bottom}.jpg");
        return resources.TryGetValue(expected, out var resource) ? resource : null;
    }

    private static OcrPolygon MapPolygon(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() < 3)
        {
            throw InvalidResponse();
        }

        var points = new OcrPoint[value.GetArrayLength()];
        for (var index = 0; index < points.Length; index++)
        {
            var point = value[index];
            if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() != 2)
            {
                throw InvalidResponse();
            }

            points[index] = new OcrPoint(RequireFiniteNumber(point[0]), RequireFiniteNumber(point[1]));
        }

        return new OcrPolygon(points);
    }

    private static OcrPolygon MapBoundingBox(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 4)
        {
            throw InvalidResponse();
        }

        var left = RequireFiniteNumber(value[0]);
        var top = RequireFiniteNumber(value[1]);
        var right = RequireFiniteNumber(value[2]);
        var bottom = RequireFiniteNumber(value[3]);
        return new OcrPolygon([
            new OcrPoint(left, top),
            new OcrPoint(right, top),
            new OcrPoint(right, bottom),
            new OcrPoint(left, bottom)
        ]);
    }

    private static OcrTable ParseTable(string content)
    {
        if (content.Length > MaximumTableMarkupLength)
        {
            throw InvalidResponse();
        }

        try
        {
            var root = XElement.Parse(
                "<root>" + content.Replace("&nbsp;", "&#160;", StringComparison.OrdinalIgnoreCase) + "</root>",
                LoadOptions.PreserveWhitespace);
            var rows = root.Descendants().Where(static element =>
                string.Equals(element.Name.LocalName, "tr", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (rows.Length == 0)
            {
                return FallbackTable(content);
            }

            if (rows.Length > OcrTable.MaximumRowCount)
            {
                throw InvalidResponse();
            }

            var cells = new List<OcrTableCell>();
            var occupied = new HashSet<(int Row, int Column)>();
            var columnCount = 0;
            long totalTextLength = 0;
            for (var row = 0; row < rows.Length; row++)
            {
                var column = 0;
                foreach (var element in rows[row].Elements().Where(static element =>
                             string.Equals(element.Name.LocalName, "td", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(element.Name.LocalName, "th", StringComparison.OrdinalIgnoreCase)))
                {
                    while (occupied.Contains((row, column)))
                    {
                        column++;
                        if (column >= OcrTable.MaximumColumnCount)
                        {
                            throw InvalidResponse();
                        }
                    }

                    var rowSpan = ReadSpan(element, "rowspan");
                    var columnSpan = ReadSpan(element, "colspan");
                    var text = NormalizePlainText(string.Concat(element.DescendantNodes().OfType<XText>().Select(static node => node.Value)));
                    if (cells.Count >= OcrTable.MaximumCellCount ||
                        text.Length > OcrTable.MaximumCellTextLength)
                    {
                        throw InvalidResponse();
                    }

                    totalTextLength += text.Length;
                    var rowEnd = (long)row + rowSpan;
                    var columnEnd = (long)column + columnSpan;
                    var spanArea = (long)rowSpan * columnSpan;
                    if (totalTextLength > OcrTable.MaximumTotalTextLength ||
                        rowEnd > OcrTable.MaximumRowCount ||
                        columnEnd > OcrTable.MaximumColumnCount ||
                        spanArea > OcrTable.MaximumCellCount - occupied.Count)
                    {
                        throw InvalidResponse();
                    }

                    cells.Add(new OcrTableCell(row, column, text, rowSpan, columnSpan));
                    for (var occupiedRow = row; occupiedRow < row + rowSpan; occupiedRow++)
                    {
                        for (var occupiedColumn = column; occupiedColumn < column + columnSpan; occupiedColumn++)
                        {
                            if (!occupied.Add((occupiedRow, occupiedColumn)))
                            {
                                throw InvalidResponse();
                            }
                        }
                    }

                    column += columnSpan;
                    columnCount = Math.Max(columnCount, column);
                }
            }

            var rowCount = Math.Max(rows.Length, occupied.Count == 0 ? rows.Length : occupied.Max(static cell => cell.Row) + 1);
            return cells.Count == 0 || columnCount == 0
                ? FallbackTable(content)
                : new OcrTable(rowCount, columnCount, cells);
        }
        catch (Exception exception) when (exception is System.Xml.XmlException)
        {
            return FallbackTable(content);
        }
    }

    private static OcrTable FallbackTable(string content)
    {
        var text = StripMarkup(content);
        if (text.Length > OcrTable.MaximumCellTextLength)
        {
            throw InvalidResponse();
        }

        return new OcrTable(1, 1, [new OcrTableCell(0, 0, text)]);
    }

    private static int ReadSpan(XElement element, string name)
    {
        var attribute = element.Attribute(name);
        if (attribute is null)
        {
            return 1;
        }

        if (!int.TryParse(attribute.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 1)
        {
            throw InvalidResponse();
        }

        return value;
    }

    private static string StripMarkup(string value)
    {
        var output = new StringBuilder(value.Length);
        var insideTag = false;
        foreach (var character in value)
        {
            if (character == '<')
            {
                insideTag = true;
            }
            else if (character == '>')
            {
                insideTag = false;
            }
            else if (!insideTag)
            {
                output.Append(character);
            }
        }

        return NormalizePlainText(WebUtility.HtmlDecode(output.ToString()));
    }

    private static string NormalizePlainText(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? RewriteMarkdownResourceReferences(
        string? markdown,
        IReadOnlyDictionary<string, MappedResource> resources)
    {
        if (markdown is null)
        {
            return null;
        }

        foreach (var (reference, resource) in resources
                     .Where(static pair => !string.IsNullOrWhiteSpace(pair.Key))
                     .OrderByDescending(static pair => pair.Key.Length))
        {
            var target = $"assets/{resource.FileName}";
            markdown = markdown
                .Replace($"({reference})", $"({target})", StringComparison.Ordinal)
                .Replace($"({reference} ", $"({target} ", StringComparison.Ordinal)
                .Replace($"src=\"{reference}\"", $"src=\"{target}\"", StringComparison.Ordinal)
                .Replace($"src='{reference}'", $"src='{target}'", StringComparison.Ordinal);
        }

        return markdown;
    }

    private static int GetStableBlockSuffix(JsonElement block, int index)
    {
        if (block.TryGetProperty("block_id", out var id) && id.TryGetInt32(out var numeric) && numeric >= 0)
        {
            return numeric;
        }

        if (block.TryGetProperty("block_order", out var order) && order.TryGetInt32(out numeric) && numeric >= 0)
        {
            return numeric;
        }

        return index + 1;
    }

    private static OcrConfidence? GetOptionalConfidence(JsonElement block)
    {
        foreach (var name in new[] { "confidence", "score" })
        {
            if (block.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number)
            {
                return OcrConfidence.FromRatio(RequireRatio(value));
            }
        }

        return null;
    }

    private static LayoutScore[] ReadLayoutScores(JsonElement provider)
    {
        if (!provider.TryGetProperty("layout_det_res", out var layout) ||
            layout.ValueKind != JsonValueKind.Object ||
            !layout.TryGetProperty("boxes", out var boxes) ||
            boxes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var scores = new List<LayoutScore>(boxes.GetArrayLength());
        foreach (var value in boxes.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Object ||
                GetOptionalString(value, "label") is not { } label ||
                !value.TryGetProperty("score", out var scoreValue) ||
                !value.TryGetProperty("coordinate", out var coordinate) ||
                coordinate.ValueKind != JsonValueKind.Array || coordinate.GetArrayLength() != 4)
            {
                continue;
            }

            var left = RequireFiniteNumber(coordinate[0]);
            var top = RequireFiniteNumber(coordinate[1]);
            var right = RequireFiniteNumber(coordinate[2]);
            var bottom = RequireFiniteNumber(coordinate[3]);
            if (right <= left || bottom <= top)
            {
                continue;
            }

            scores.Add(new LayoutScore(
                NormalizeLabel(label.Trim().ToLowerInvariant()),
                new OcrBoundingBox(left, top, right - left, bottom - top),
                OcrConfidence.FromRatio(RequireRatio(scoreValue))));
        }

        return scores.ToArray();
    }

    private static OcrConfidence? MatchLayoutConfidence(
        string label,
        OcrBoundingBox block,
        IReadOnlyList<LayoutScore> scores)
    {
        var normalizedLabel = NormalizeLabel(label);
        var match = scores
            .Where(score => score.Label == normalizedLabel)
            .Select(score => new { Score = score, Overlap = IntersectionOverUnion(block, score.Bounds) })
            .Where(static candidate => candidate.Overlap >= 0.5d)
            .MaxBy(static candidate => candidate.Overlap);
        return match?.Score.Confidence;
    }

    private static double IntersectionOverUnion(OcrBoundingBox first, OcrBoundingBox second)
    {
        var intersectionWidth = Math.Max(
            0d,
            Math.Min(first.X + first.Width, second.X + second.Width) - Math.Max(first.X, second.X));
        var intersectionHeight = Math.Max(
            0d,
            Math.Min(first.Y + first.Height, second.Y + second.Height) - Math.Max(first.Y, second.Y));
        var intersection = intersectionWidth * intersectionHeight;
        var union = (first.Width * first.Height) + (second.Width * second.Height) - intersection;
        return union <= 0d ? 0d : intersection / union;
    }

    private static string NormalizeLabel(string label)
    {
        var normalized = label.Replace('-', '_').Replace(' ', '_');
        if (normalized == "table")
        {
            return "table";
        }

        if (normalized is "formula" or "equation" or "inline_formula" or "display_formula")
        {
            return "formula";
        }

        if (normalized is "chart" or "flowchart")
        {
            return "chart";
        }

        if (normalized is "seal" or "stamp")
        {
            return "seal";
        }

        if (normalized is "image" or "figure")
        {
            return "image";
        }

        return normalized is "text" or "ocr" or "vertical_text" or "spotting" or "paragraph" or
            "content" or "title" or "doc_title" or "paragraph_title" or "abstract_title" or
            "reference_title" or "refer_title" or "content_title" or "table_title" or "chart_title" or
            "figure_title" or "figure_table_chart_title" or "abstract" or "reference" or
            "reference_content" or "algorithm" or "aside_text" or "number" or "formula_number" or
            "footnote" or "vision_footnote" or "header" or "header_image" or "footer" or "footer_image"
            ? "text"
            : "unknown";
    }

    private static JsonElement RequireObject(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw InvalidResponse();
        }

        return value;
    }

    private static JsonElement RequireArray(JsonElement value, string name)
    {
        var property = RequireProperty(value, name);
        return property.ValueKind == JsonValueKind.Array ? property : throw InvalidResponse();
    }

    private static JsonElement RequireProperty(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) ? property : throw InvalidResponse();

    private static string? GetOptionalString(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static double RequireRatio(JsonElement value)
    {
        var ratio = RequireFiniteNumber(value);
        return ratio is >= 0d and <= 1d ? ratio : throw InvalidResponse();
    }

    private static double RequireFiniteNumber(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number))
        {
            throw InvalidResponse();
        }

        return number;
    }

    private static byte[] Decode(string value)
    {
        var maximumDecodedLength = checked((value.Length / 4 + 1) * 3);
        if (maximumDecodedLength > MaximumResourceBytes)
        {
            throw InvalidResponse();
        }

        var buffer = new byte[maximumDecodedLength];
        if (!Convert.TryFromBase64String(value, buffer, out var bytesWritten) || bytesWritten == 0)
        {
            throw InvalidResponse();
        }

        return buffer.AsSpan(0, bytesWritten).ToArray();
    }

    private static string SanitizeFileName(string value)
    {
        var leaf = value.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "resource.bin";
        var invalid = "<>:\"/\\|?*";
        var sanitized = new string(leaf.Select(character =>
            char.IsControl(character) || invalid.Contains(character) ? '_' : character).ToArray());
        return string.IsNullOrWhiteSpace(sanitized) || sanitized is "." or ".."
            ? "resource.bin"
            : sanitized.Length <= 128 ? sanitized : sanitized[^128..];
    }

    private static string CreatePageUniqueFileName(int pageNumber, string value)
    {
        var prefix = $"page-{pageNumber}-";
        var leaf = SanitizeFileName(value);
        var maximumLeafLength = 128 - prefix.Length;
        return prefix + (leaf.Length <= maximumLeafLength ? leaf : leaf[^maximumLeafLength..]);
    }

    private static void ValidateResourceReference(string value)
    {
        var normalized = value.Replace('\\', '/');
        if (normalized.StartsWith('/') ||
            Uri.TryCreate(normalized, UriKind.Absolute, out _) ||
            normalized.Split('/').Any(static part => string.IsNullOrWhiteSpace(part) || part is "." or ".."))
        {
            throw InvalidResponse();
        }
    }

    private static string NormalizeResourceReference(string value) =>
        value.Replace('\\', '/').Trim().TrimStart('/');

    private static OcrException InvalidResponse(Exception? exception = null) => exception is null
        ? new OcrException(
            OcrErrorCode.InvalidProcessorResponse,
            "The PaddleOCR companion service returned an invalid result.")
        : new OcrException(
            OcrErrorCode.InvalidProcessorResponse,
            "The PaddleOCR companion service returned an invalid result.",
            exception);

    private sealed record PageContext(
        OcrRasterSize InputRaster,
        OcrCoordinateSpace CoordinateSpace,
        OcrPageVisual? Visual);

    private sealed record MappedResource(string Id, OcrResourceKind Kind, string FileName);

    private sealed record LayoutScore(string Label, OcrBoundingBox Bounds, OcrConfidence Confidence);
}
