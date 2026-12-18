using XamlDesigner.Contracts.Geometry;
using XamlDesigner.Contracts.Rendering;

namespace XamlDesigner.Core.Surface;

/// <summary>
/// Manages design surface viewport transforms (zoom/pan), visual tree hit-testing,
/// selection state, and viewport-space selection overlay geometry.
/// </summary>
public sealed class DesignSurfaceController
{
    public const double MinZoom = 0.25;
    public const double MaxZoom = 4.0;

    private readonly Dictionary<string, VisualNodeInfo> _nodesById = new(StringComparer.Ordinal);
    private readonly List<string> _selectedIds = new();
    private IReadOnlyList<string> _selectedIdsView = Array.Empty<string>();
    private VisualNodeInfo? _root;

    public double Zoom { get; private set; } = 1.0;

    public double PanX { get; private set; }

    public double PanY { get; private set; }

    public IReadOnlyList<string> SelectedIds => _selectedIdsView;

    /// <summary>
    /// Replaces the current visual tree snapshot and prunes any selected IDs that are no longer present.
    /// </summary>
    public void UpdateVisualTree(VisualNodeInfo? root)
    {
        _root = root;
        _nodesById.Clear();

        if (root is not null)
        {
            IndexTree(root, _nodesById);
        }

        if (_selectedIds.Count > 0)
        {
            var removedAny = false;
            for (var i = _selectedIds.Count - 1; i >= 0; i--)
            {
                if (!_nodesById.ContainsKey(_selectedIds[i]))
                {
                    _selectedIds.RemoveAt(i);
                    removedAny = true;
                }
            }

            if (removedAny)
            {
                RefreshSelectedIdsView();
            }
        }
    }

    /// <summary>
    /// Sets the viewport zoom factor, clamped to [<see cref="MinZoom"/>, <see cref="MaxZoom"/>].
    /// </summary>
    public void SetZoom(double zoom)
    {
        if (double.IsNaN(zoom))
        {
            throw new ArgumentOutOfRangeException(nameof(zoom), zoom, "Zoom must be a valid number.");
        }

        if (zoom < MinZoom)
        {
            Zoom = MinZoom;
        }
        else if (zoom > MaxZoom)
        {
            Zoom = MaxZoom;
        }
        else
        {
            Zoom = zoom;
        }
    }

    /// <summary>
    /// Sets the viewport pan offset in viewport pixels.
    /// </summary>
    public void SetPan(double panX, double panY)
    {
        if (double.IsNaN(panX))
        {
            throw new ArgumentOutOfRangeException(nameof(panX), panX, "PanX must be a valid number.");
        }

        if (double.IsNaN(panY))
        {
            throw new ArgumentOutOfRangeException(nameof(panY), panY, "PanY must be a valid number.");
        }

        PanX = panX;
        PanY = panY;
    }

    /// <summary>
    /// Converts a viewport-space coordinate to logical design-surface coordinates.
    /// </summary>
    public (double X, double Y) ViewportToLogical(double vx, double vy)
    {
        return ((vx - PanX) / Zoom, (vy - PanY) / Zoom);
    }

    /// <summary>
    /// Converts a logical design-surface coordinate to viewport-space coordinates.
    /// </summary>
    public (double X, double Y) LogicalToViewport(double lx, double ly)
    {
        return (lx * Zoom + PanX, ly * Zoom + PanY);
    }

    /// <summary>
    /// Hit-tests the current visual tree at the given viewport coordinate, returning the topmost
    /// non-collapsed element whose bounds contain the point.
    /// </summary>
    public VisualNodeInfo? HitTestViewport(double vx, double vy)
    {
        if (_root is null || double.IsNaN(vx) || double.IsNaN(vy))
        {
            return null;
        }

        var (lx, ly) = ViewportToLogical(vx, vy);
        return HitTestLogical(_root, lx, ly);
    }

    /// <summary>
    /// Selects a visual node by its design ID, replacing the current selection unless <paramref name="additive"/> is true.
    /// Unknown design IDs are ignored.
    /// </summary>
    public void Select(string designId, bool additive = false)
    {
        if (designId is null)
        {
            throw new ArgumentNullException(nameof(designId));
        }

        if (string.IsNullOrWhiteSpace(designId))
        {
            throw new ArgumentException("Design ID cannot be empty or whitespace.", nameof(designId));
        }

        if (!_nodesById.ContainsKey(designId))
        {
            return;
        }

        if (!additive)
        {
            _selectedIds.Clear();
            _selectedIds.Add(designId);
            RefreshSelectedIdsView();
            return;
        }

        if (!_selectedIds.Contains(designId, StringComparer.Ordinal))
        {
            _selectedIds.Add(designId);
            RefreshSelectedIdsView();
        }
    }

    /// <summary>
    /// Clears all selected design IDs.
    /// </summary>
    public void ClearSelection()
    {
        if (_selectedIds.Count == 0)
        {
            return;
        }

        _selectedIds.Clear();
        _selectedIdsView = Array.Empty<string>();
    }

    /// <summary>
    /// Computes viewport-space selection bounding boxes and eight resize handles for all selected nodes.
    /// </summary>
    public SelectionOverlayModel ComputeSelectionOverlay()
    {
        if (_selectedIds.Count == 0)
        {
            return new SelectionOverlayModel(Array.Empty<SelectionBoxModel>());
        }

        var boxes = new List<SelectionBoxModel>(_selectedIds.Count);
        foreach (var id in _selectedIds)
        {
            if (!_nodesById.TryGetValue(id, out var node))
            {
                continue;
            }

            var (vx, vy) = LogicalToViewport(node.Bounds.X, node.Bounds.Y);
            var vw = node.Bounds.Width * Zoom;
            var vh = node.Bounds.Height * Zoom;
            var viewportBounds = new DesignRect(vx, vy, vw, vh);

            boxes.Add(new SelectionBoxModel(id, viewportBounds, CreateHandles(viewportBounds)));
        }

        return new SelectionOverlayModel(boxes);
    }

    private void RefreshSelectedIdsView()
    {
        _selectedIdsView = _selectedIds.Count == 0
            ? Array.Empty<string>()
            : _selectedIds.ToArray();
    }

    private static void IndexTree(VisualNodeInfo node, Dictionary<string, VisualNodeInfo> index)
    {
        index[node.DesignId] = node;
        for (var i = 0; i < node.Children.Count; i++)
        {
            IndexTree(node.Children[i], index);
        }
    }

    private static VisualNodeInfo? HitTestLogical(VisualNodeInfo node, double lx, double ly)
    {
        // Reverse order visits later (front-most) siblings first.
        for (var i = node.Children.Count - 1; i >= 0; i--)
        {
            var hit = HitTestLogical(node.Children[i], lx, ly);
            if (hit is not null)
            {
                return hit;
            }
        }

        return node.Bounds.Contains(lx, ly) ? node : null;
    }

    private static IReadOnlyList<HandlePoint> CreateHandles(DesignRect bounds)
    {
        var left = bounds.X;
        var top = bounds.Y;
        var right = bounds.Right;
        var bottom = bounds.Bottom;
        var midX = left + bounds.Width / 2.0;
        var midY = top + bounds.Height / 2.0;

        return new[]
        {
            new HandlePoint(ResizeHandleKind.TopLeft, left, top),
            new HandlePoint(ResizeHandleKind.Top, midX, top),
            new HandlePoint(ResizeHandleKind.TopRight, right, top),
            new HandlePoint(ResizeHandleKind.Right, right, midY),
            new HandlePoint(ResizeHandleKind.BottomRight, right, bottom),
            new HandlePoint(ResizeHandleKind.Bottom, midX, bottom),
            new HandlePoint(ResizeHandleKind.BottomLeft, left, bottom),
            new HandlePoint(ResizeHandleKind.Left, left, midY)
        };
    }
}
