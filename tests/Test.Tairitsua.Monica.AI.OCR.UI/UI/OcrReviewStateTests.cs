using AwesomeAssertions;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

namespace Test.Tairitsua.Monica.AI.OCR.UI;

public sealed class OcrReviewStateTests
{
    [Fact]
    public void HoverFocusAndPinShareOneStableSelectionModel()
    {
        var notifications = 0;
        var review = new OcrReviewState(() => notifications++);
        review.SetResult(CreateResult());

        review.Hover("text-1");
        review.ActiveElementId.Should().Be("text-1");
        review.TogglePin("text-1");
        review.Hover("table-1");

        review.ActiveElementId.Should().Be("text-1");
        review.IsPinned("text-1").Should().BeTrue();

        review.TogglePin("text-1");
        review.ActiveElementId.Should().Be("table-1");
        review.ClearSelection();
        review.ActiveElementId.Should().BeNull();
        notifications.Should().BeGreaterThan(4);
    }

    [Fact]
    public void FiltersKeepUnscoredElementsAndClearHiddenSelection()
    {
        var review = new OcrReviewState(() => { });
        review.SetResult(CreateResult());
        review.TogglePin("text-1");

        review.SetMinimumDisplayedConfidence(0.8d);

        review.VisibleElements.Select(static element => element.Id).Should().Equal("table-1");
        review.PinnedElementId.Should().BeNull();

        review.SetSearchText("cell value");
        review.VisibleElements.Should().ContainSingle(element => element.Id == "table-1");
        review.ToggleKind(OcrReviewElementKind.Table, visible: false);
        review.VisibleElements.Should().BeEmpty();
    }

    [Fact]
    public void PageSwitchResetsViewportAndSelection()
    {
        var review = new OcrReviewState(() => { });
        review.SetResult(CreateResult());
        review.SetZoom(2d);
        review.Pan(0.3d, 0.2d);
        review.TogglePin("text-1");

        review.NextPage();

        review.CurrentPageNumber.Should().Be(2);
        review.Zoom.Should().Be(1d);
        review.ViewBox.Should().Be("0 0 100 100");
        review.ActiveElementId.Should().BeNull();
        review.HasPreviousPage.Should().BeTrue();
        review.HasNextPage.Should().BeFalse();
    }

    [Fact]
    public void ZoomAndPanRemainBoundedToTheCoordinateExtent()
    {
        var review = new OcrReviewState(() => { });
        review.SetResult(CreateResult());

        review.SetZoom(10d);
        review.Pan(100d, 100d);

        review.Zoom.Should().Be(4d);
        review.ViewBox.Should().Be("75 75 25 25");

        review.SetZoom(0d);
        review.Zoom.Should().Be(0.25d);
        review.ViewBox.Should().Be("-150 -150 400 400");
    }

    [Fact]
    public void CanvasBecomesPannableOnlyAboveFitZoom()
    {
        var review = new OcrReviewState(() => { });
        review.SetResult(CreateResult());

        review.CanPan.Should().BeFalse();
        review.SetZoom(1.25d);
        review.CanPan.Should().BeTrue();
        review.SetZoom(1d);
        review.CanPan.Should().BeFalse();
    }

    [Fact]
    public void PointerJitterRemainsAClickUntilDragIntentCrossesTheThreshold()
    {
        var review = new OcrReviewState(() => { });
        review.SetResult(CreateResult());
        review.SetZoom(2d);
        var initialViewBox = review.ViewBox;

        review.BeginDrag(100d, 100d, 500d, 500d);
        review.ContinueDrag(103d, 103d).Should().BeFalse();

        review.ViewBox.Should().Be(initialViewBox);
        review.EndDrag().Should().BeFalse();

        review.BeginDrag(100d, 100d, 500d, 500d);
        review.ContinueDrag(106d, 100d).Should().BeTrue();

        review.ViewBox.Should().NotBe(initialViewBox);
        review.EndDrag().Should().BeTrue();
    }

    [Fact]
    public void ResultActivationRevealsAnOffscreenPolygonWithoutChangingZoom()
    {
        var review = new OcrReviewState(() => { });
        review.SetResult(CreateResult());
        review.SetZoom(2d);
        review.Pan(-1d, 0d);
        review.ViewBox.Should().StartWith("0 ");

        review.ActivateFromResults("table-1");

        review.PinnedElementId.Should().Be("table-1");
        review.Zoom.Should().Be(2d);
        review.ViewBox.Should().StartWith("50 ");

        review.ActivateFromResults("table-1");
        review.PinnedElementId.Should().BeNull();
    }

    [Fact]
    public void OverlayCannotBeShownWithoutAnAlignedRaster()
    {
        var review = new OcrReviewState(() => { });
        review.SetResult(CreateResult(withVisual: false));

        review.HasAlignedVisual.Should().BeFalse();
        review.CanShowOverlay.Should().BeFalse();
        review.CanZoom.Should().BeFalse();
        review.CanPan.Should().BeFalse();

        review.SetZoom(2d);

        review.Zoom.Should().Be(1d);
    }

    private static OcrReviewResult CreateResult(bool withVisual = true)
    {
        var polygon = new OcrReviewPolygon([
            new OcrReviewPoint(10, 10),
            new OcrReviewPoint(40, 10),
            new OcrReviewPoint(40, 30),
            new OcrReviewPoint(10, 30)
        ]);
        var tablePolygon = new OcrReviewPolygon([
            new OcrReviewPoint(75, 70),
            new OcrReviewPoint(95, 70),
            new OcrReviewPoint(95, 90),
            new OcrReviewPoint(75, 90)
        ]);
        var visual = withVisual
            ? new OcrReviewVisual("image/png", "data:image/png;base64,AQ==", 100, 100)
            : null;
        return new OcrReviewResult(
            "test.processor",
            "Test processor",
            null,
            OcrWorkbenchMode.DocumentParsing,
            TimeSpan.FromSeconds(1),
            [
                new OcrReviewPage(
                    1,
                    100,
                    100,
                    visual,
                    [
                        new OcrReviewElement(
                            "text-1",
                            1,
                            OcrReviewElementKind.Text,
                            "low confidence",
                            null,
                            0.4d,
                            polygon),
                        new OcrReviewElement(
                            "table-1",
                            2,
                            OcrReviewElementKind.Table,
                            null,
                            "cell value",
                            null,
                            tablePolygon,
                            Table: new OcrReviewTable(1, [
                                new OcrReviewTableRow(0, [
                                    new OcrReviewTableCell(0, 0, "cell value")
                                ])
                            ]))
                    ]),
                new OcrReviewPage(
                    2,
                    100,
                    100,
                    visual,
                    [new OcrReviewElement(
                        "text-2",
                        1,
                        OcrReviewElementKind.Text,
                        "second page",
                        null,
                        0.9d,
                        polygon)])
            ],
            "{}",
            null,
            "# result",
            []);
    }
}
