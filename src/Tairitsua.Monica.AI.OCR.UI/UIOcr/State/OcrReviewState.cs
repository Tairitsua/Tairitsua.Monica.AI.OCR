namespace Tairitsua.Monica.AI.OCR.UI.UIOcr.State;

internal sealed class OcrReviewState(Action notifyChanged)
{
    private const double MINIMUM_ZOOM = 0.25d;
    private const double MAXIMUM_ZOOM = 4d;
    private const double DRAG_START_THRESHOLD = 5d;
    private readonly HashSet<OcrReviewElementKind> _visibleKinds = Enum.GetValues<OcrReviewElementKind>().ToHashSet();
    private OcrReviewResult? _result;
    private int _pageIndex;
    private double _originX;
    private double _originY;
    private double _dragClientX;
    private double _dragClientY;
    private double _dragStartClientX;
    private double _dragStartClientY;
    private double _dragViewportWidth;
    private double _dragViewportHeight;
    private bool _isDragPending;
    private bool _isDragging;

    internal OcrReviewResult? Result => _result;

    internal OcrReviewPage? CurrentPage =>
        _result is { Pages.Count: > 0 } ? _result.Pages[_pageIndex] : null;

    internal int CurrentPageNumber => CurrentPage?.PageNumber ?? 0;

    internal int PageCount => _result?.Pages.Count ?? 0;

    internal bool HasPreviousPage => _pageIndex > 0;

    internal bool HasNextPage => _result is not null && _pageIndex < _result.Pages.Count - 1;

    internal double Zoom { get; private set; } = 1d;

    internal int ZoomPercentage => (int)Math.Round(Zoom * 100d, MidpointRounding.AwayFromZero);

    internal bool CanPan => HasAlignedVisual && Zoom > 1d;

    internal bool CanZoom => HasAlignedVisual;

    internal bool OverlayEnabled { get; private set; } = true;

    internal bool HasAlignedVisual => CurrentPage?.Visual is not null;

    internal bool CanShowOverlay => OverlayEnabled && HasAlignedVisual;

    internal string SearchText { get; private set; } = string.Empty;

    internal double MinimumDisplayedConfidence { get; private set; }

    internal string? HoveredElementId { get; private set; }

    internal string? PinnedElementId { get; private set; }

    internal string? ActiveElementId => PinnedElementId ?? HoveredElementId;

    internal IReadOnlySet<OcrReviewElementKind> VisibleKinds => _visibleKinds;

    internal IEnumerable<OcrReviewElement> VisibleElements =>
        CurrentPage?.Elements.Where(IsVisible) ?? [];

    internal string ViewBox
    {
        get
        {
            if (CurrentPage is not { } page)
            {
                return "0 0 1 1";
            }

            var width = page.CoordinateWidth / Zoom;
            var height = page.CoordinateHeight / Zoom;
            return FormattableString.Invariant($"{_originX:0.###} {_originY:0.###} {width:0.###} {height:0.###}");
        }
    }

    internal void SetResult(OcrReviewResult? result, bool notify = true)
    {
        _result = result;
        _pageIndex = 0;
        SearchText = string.Empty;
        MinimumDisplayedConfidence = 0d;
        OverlayEnabled = true;
        _visibleKinds.Clear();
        _visibleKinds.UnionWith(Enum.GetValues<OcrReviewElementKind>());
        ClearSelectionCore();
        ResetViewportCore();
        if (notify)
        {
            notifyChanged();
        }
    }

    internal void SetPage(int pageNumber)
    {
        if (_result is null)
        {
            return;
        }

        var index = -1;
        for (var candidateIndex = 0; candidateIndex < _result.Pages.Count; candidateIndex++)
        {
            if (_result.Pages[candidateIndex].PageNumber == pageNumber)
            {
                index = candidateIndex;
                break;
            }
        }
        if (index < 0 || index >= _result.Pages.Count || index == _pageIndex)
        {
            return;
        }

        _pageIndex = index;
        ClearSelectionCore();
        ResetViewportCore();
        notifyChanged();
    }

    internal void PreviousPage()
    {
        if (!HasPreviousPage)
        {
            return;
        }

        _pageIndex--;
        ClearSelectionCore();
        ResetViewportCore();
        notifyChanged();
    }

    internal void NextPage()
    {
        if (!HasNextPage)
        {
            return;
        }

        _pageIndex++;
        ClearSelectionCore();
        ResetViewportCore();
        notifyChanged();
    }

    internal void SetSearchText(string? value)
    {
        SearchText = value?.Trim() ?? string.Empty;
        ClearInvisibleSelection();
        notifyChanged();
    }

    internal void SetMinimumDisplayedConfidence(double value)
    {
        MinimumDisplayedConfidence = Math.Clamp(value, 0d, 1d);
        ClearInvisibleSelection();
        notifyChanged();
    }

    internal void SetOverlayEnabled(bool value)
    {
        OverlayEnabled = value;
        if (!value)
        {
            ClearSelectionCore();
        }

        notifyChanged();
    }

    internal void ToggleKind(OcrReviewElementKind kind, bool visible)
    {
        if (visible)
        {
            _visibleKinds.Add(kind);
        }
        else
        {
            _visibleKinds.Remove(kind);
        }

        ClearInvisibleSelection();

        notifyChanged();
    }

    internal void Hover(string? elementId)
    {
        HoveredElementId = elementId;
        notifyChanged();
    }

    internal void TogglePin(string elementId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(elementId);
        PinnedElementId = PinnedElementId == elementId ? null : elementId;
        notifyChanged();
    }

    internal void ActivateFromResults(string elementId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(elementId);
        if (CurrentPage?.Elements.FirstOrDefault(element => element.Id == elementId) is not { } element ||
            !IsVisible(element))
        {
            return;
        }

        var isNewPin = PinnedElementId != elementId;
        PinnedElementId = isNewPin ? elementId : null;
        if (isNewPin)
        {
            RevealElement(element);
        }

        notifyChanged();
    }

    internal void ClearSelection()
    {
        ClearSelectionCore();
        notifyChanged();
    }

    internal void SetZoom(double value)
    {
        if (!CanZoom)
        {
            return;
        }

        var previousZoom = Zoom;
        Zoom = Math.Clamp(value, MINIMUM_ZOOM, MAXIMUM_ZOOM);
        if (Math.Abs(previousZoom - Zoom) < 0.001d)
        {
            return;
        }

        CenterViewport(previousZoom);
        ClampOrigin();
        notifyChanged();
    }

    internal void ZoomIn() => SetZoom(Zoom + 0.25d);

    internal void ZoomOut() => SetZoom(Zoom - 0.25d);

    internal void ResetViewport()
    {
        ResetViewportCore();
        notifyChanged();
    }

    internal void Pan(double horizontalFraction, double verticalFraction)
    {
        if (CurrentPage is not { } page || !CanPan)
        {
            return;
        }

        _originX += page.CoordinateWidth / Zoom * horizontalFraction;
        _originY += page.CoordinateHeight / Zoom * verticalFraction;
        ClampOrigin();
        notifyChanged();
    }

    internal void BeginDrag(double clientX, double clientY, double viewportWidth, double viewportHeight)
    {
        if (!CanPan || viewportWidth <= 0d || viewportHeight <= 0d)
        {
            ResetDragCore();
            return;
        }

        _dragStartClientX = clientX;
        _dragStartClientY = clientY;
        _dragClientX = clientX;
        _dragClientY = clientY;
        _dragViewportWidth = viewportWidth;
        _dragViewportHeight = viewportHeight;
        _isDragPending = true;
        _isDragging = false;
    }

    internal bool ContinueDrag(double clientX, double clientY)
    {
        if (!_isDragPending || CurrentPage is not { } page)
        {
            return false;
        }

        if (!_isDragging)
        {
            var horizontalDistance = clientX - _dragStartClientX;
            var verticalDistance = clientY - _dragStartClientY;
            if (Math.Sqrt(
                    horizontalDistance * horizontalDistance +
                    verticalDistance * verticalDistance) < DRAG_START_THRESHOLD)
            {
                return false;
            }

            _isDragging = true;
        }

        var visibleWidth = page.CoordinateWidth / Zoom;
        var visibleHeight = page.CoordinateHeight / Zoom;
        _originX -= (clientX - _dragClientX) / _dragViewportWidth * visibleWidth;
        _originY -= (clientY - _dragClientY) / _dragViewportHeight * visibleHeight;
        _dragClientX = clientX;
        _dragClientY = clientY;
        ClampOrigin();
        notifyChanged();
        return true;
    }

    internal bool EndDrag()
    {
        var wasDragging = _isDragging;
        ResetDragCore();
        return wasDragging;
    }

    internal bool IsActive(string elementId) => ActiveElementId == elementId;

    internal bool IsPinned(string elementId) => PinnedElementId == elementId;

    private bool IsVisible(OcrReviewElement element)
    {
        if (!_visibleKinds.Contains(element.Kind) ||
            element.Confidence is { } confidence && confidence < MinimumDisplayedConfidence)
        {
            return false;
        }

        if (SearchText.Length == 0)
        {
            return true;
        }

        return Contains(element.Text, SearchText) ||
               Contains(element.Markdown, SearchText) ||
               element.KeyValues?.Any(pair =>
                   Contains(pair.Key, SearchText) || Contains(pair.Value, SearchText)) is true;
    }

    private static bool Contains(string? source, string search) =>
        source?.Contains(search, StringComparison.CurrentCultureIgnoreCase) is true;

    private void CenterViewport(double previousZoom)
    {
        if (CurrentPage is not { } page)
        {
            return;
        }

        var oldWidth = page.CoordinateWidth / previousZoom;
        var oldHeight = page.CoordinateHeight / previousZoom;
        var newWidth = page.CoordinateWidth / Zoom;
        var newHeight = page.CoordinateHeight / Zoom;
        _originX += (oldWidth - newWidth) / 2d;
        _originY += (oldHeight - newHeight) / 2d;
    }

    private void RevealElement(OcrReviewElement element)
    {
        if (CurrentPage is not { } page)
        {
            return;
        }

        var visibleWidth = page.CoordinateWidth / Zoom;
        var visibleHeight = page.CoordinateHeight / Zoom;
        var minimumX = element.Polygon.Points.Min(static point => point.X);
        var maximumX = element.Polygon.Points.Max(static point => point.X);
        var minimumY = element.Polygon.Points.Min(static point => point.Y);
        var maximumY = element.Polygon.Points.Max(static point => point.Y);
        var horizontalPadding = visibleWidth * 0.08d;
        var verticalPadding = visibleHeight * 0.08d;
        var isOutsideViewport =
            minimumX - horizontalPadding < _originX ||
            maximumX + horizontalPadding > _originX + visibleWidth ||
            minimumY - verticalPadding < _originY ||
            maximumY + verticalPadding > _originY + visibleHeight;
        if (!isOutsideViewport)
        {
            return;
        }

        _originX = (minimumX + maximumX - visibleWidth) / 2d;
        _originY = (minimumY + maximumY - visibleHeight) / 2d;
        ClampOrigin();
    }

    private void ClampOrigin()
    {
        if (CurrentPage is not { } page)
        {
            _originX = 0d;
            _originY = 0d;
            return;
        }

        var visibleWidth = page.CoordinateWidth / Zoom;
        var visibleHeight = page.CoordinateHeight / Zoom;
        _originX = ClampOrCenter(_originX, page.CoordinateWidth, visibleWidth);
        _originY = ClampOrCenter(_originY, page.CoordinateHeight, visibleHeight);
    }

    private static double ClampOrCenter(double origin, double extent, double visibleExtent) =>
        visibleExtent >= extent
            ? (extent - visibleExtent) / 2d
            : Math.Clamp(origin, 0d, extent - visibleExtent);

    private void ResetViewportCore()
    {
        Zoom = 1d;
        _originX = 0d;
        _originY = 0d;
        ResetDragCore();
    }

    private void ResetDragCore()
    {
        _isDragPending = false;
        _isDragging = false;
    }

    private void ClearSelectionCore()
    {
        HoveredElementId = null;
        PinnedElementId = null;
    }

    private void ClearInvisibleSelection()
    {
        if (ActiveElementId is { } activeId && !VisibleElements.Any(element => element.Id == activeId))
        {
            ClearSelectionCore();
        }
    }
}
