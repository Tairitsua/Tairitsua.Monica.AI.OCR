using AwesomeAssertions;
using Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

namespace Test.Tairitsua.Monica.AI.OCR.UI;

public sealed class OcrResultExplorerStateTests
{
    [Fact]
    public void ResultWindowBoundsRenderedCardsAndRevealsAnOffscreenPolygonTarget()
    {
        var elements = Enumerable.Range(0, 250)
            .Select(CreateElement)
            .ToArray();
        var state = new OcrResultExplorerState();

        var firstWindow = state.GetWindow(elements);

        firstWindow.Should().HaveCount(OcrResultExplorerState.MaximumRenderedElements);
        firstWindow[0].Id.Should().Be("element-0");
        firstWindow[^1].Id.Should().Be("element-99");

        state.PrepareReveal(elements, "element-234").Should().BeTrue();
        state.ActivePanelIndex.Should().Be(OcrResultExplorerState.LayoutPanelIndex);
        state.WindowNumber.Should().Be(3);
        state.GetWindow(elements).Select(static element => element.Id).Should().Contain("element-234");
    }

    [Fact]
    public void UnknownPolygonTargetDoesNotChangeTheExplorer()
    {
        var state = new OcrResultExplorerState();
        var elements = new[] { CreateElement(0) };

        state.PrepareReveal(elements, "missing").Should().BeFalse();

        state.ActivePanelIndex.Should().Be(0);
        state.WindowNumber.Should().Be(1);
    }

    private static OcrReviewElement CreateElement(int index) => new(
        $"element-{index}",
        index + 1,
        OcrReviewElementKind.Text,
        $"Text {index}",
        null,
        null,
        new OcrReviewPolygon([
            new OcrReviewPoint(0, 0),
            new OcrReviewPoint(1, 0),
            new OcrReviewPoint(1, 1),
            new OcrReviewPoint(0, 1)
        ]));
}
