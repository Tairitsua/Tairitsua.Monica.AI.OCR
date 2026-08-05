namespace Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

/// <summary>Keeps the result explorer bounded while preserving direct geometry-to-result navigation.</summary>
internal sealed class OcrResultExplorerState
{
    internal const int LayoutPanelIndex = 1;
    internal const int MaximumRenderedElements = 100;

    private int _windowIndex;

    internal int ActivePanelIndex { get; private set; }

    internal int WindowNumber => _windowIndex + 1;

    internal static int GetWindowCount(int elementCount) => Math.Max(
        1,
        (elementCount + MaximumRenderedElements - 1) / MaximumRenderedElements);

    internal bool HasPreviousWindow => _windowIndex > 0;

    internal bool HasNextWindow(int elementCount) => _windowIndex < GetWindowCount(elementCount) - 1;

    internal void SetActivePanelIndex(int panelIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(panelIndex);
        ActivePanelIndex = panelIndex;
    }

    internal void ResetWindow() => _windowIndex = 0;

    internal void PreviousWindow()
    {
        if (HasPreviousWindow)
        {
            _windowIndex--;
        }
    }

    internal void NextWindow(int elementCount)
    {
        ClampWindow(elementCount);
        if (HasNextWindow(elementCount))
        {
            _windowIndex++;
        }
    }

    internal IReadOnlyList<OcrReviewElement> GetWindow(IReadOnlyList<OcrReviewElement> elements)
    {
        ArgumentNullException.ThrowIfNull(elements);
        ClampWindow(elements.Count);
        return elements
            .Skip(_windowIndex * MaximumRenderedElements)
            .Take(MaximumRenderedElements)
            .ToArray();
    }

    internal bool PrepareReveal(IReadOnlyList<OcrReviewElement> elements, string elementId)
    {
        ArgumentNullException.ThrowIfNull(elements);
        ArgumentException.ThrowIfNullOrWhiteSpace(elementId);
        var index = -1;
        for (var candidateIndex = 0; candidateIndex < elements.Count; candidateIndex++)
        {
            if (string.Equals(elements[candidateIndex].Id, elementId, StringComparison.Ordinal))
            {
                index = candidateIndex;
                break;
            }
        }

        if (index < 0)
        {
            return false;
        }

        ActivePanelIndex = LayoutPanelIndex;
        _windowIndex = index / MaximumRenderedElements;
        return true;
    }

    private void ClampWindow(int elementCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(elementCount);
        _windowIndex = Math.Min(_windowIndex, GetWindowCount(elementCount) - 1);
    }
}
