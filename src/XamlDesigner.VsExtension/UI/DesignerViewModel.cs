using System.ComponentModel;
using System.Runtime.CompilerServices;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Core.Session;
using XamlDesigner.Core.Surface;

namespace XamlDesigner.VsExtension.UI;

/// <summary>
/// Presentation model coordinating out-of-process XAML rendering, selection hit-testing,
/// zoom/pan transforms, and non-blocking diagnostic/unbuilt banners.
/// </summary>
public sealed class DesignerViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly DesignHostSessionManager _sessionManager;
    private readonly DesignSurfaceController _surfaceController;

    private bool _isStale;
    private bool _isUnbuiltFallback;
    private IReadOnlyList<DesignDiagnostic> _diagnostics = Array.Empty<DesignDiagnostic>();
    private SelectionOverlayModel _selectionOverlay = new(Array.Empty<SelectionBoxModel>());
    private DesignRenderSnapshot? _latestSnapshot;
    private string? _frameBufferName;
    private RenderResult? _latestResult;
    private RenderResult? _lastGoodResult;

    public DesignerViewModel(
        DesignHostSessionManager sessionManager,
        DesignSurfaceController? surfaceController = null)
    {
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _surfaceController = surfaceController ?? new DesignSurfaceController();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Raised when a render pass succeeds and a shared-memory pixel frame is available to read.
    /// </summary>
    public event EventHandler<DesignRenderSnapshot>? FrameReady;

    public double Zoom
    {
        get => _surfaceController.Zoom;
        set
        {
            var previous = _surfaceController.Zoom;
            _surfaceController.SetZoom(value);
            if (Math.Abs(_surfaceController.Zoom - previous) > double.Epsilon)
            {
                OnPropertyChanged();
                OnPropertyChanged(nameof(ZoomPercentText));
                RefreshSelectionOverlay();
            }
        }
    }

    public string ZoomPercentText => $"{Math.Round(Zoom * 100.0):0}%";

    public double PanX => _surfaceController.PanX;

    public double PanY => _surfaceController.PanY;

    public bool IsStale
    {
        get => _isStale;
        private set
        {
            if (_isStale != value)
            {
                _isStale = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasDiagnosticsOrStale));
            }
        }
    }

    public bool IsUnbuiltFallback
    {
        get => _isUnbuiltFallback;
        private set
        {
            if (_isUnbuiltFallback != value)
            {
                _isUnbuiltFallback = value;
                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<DesignDiagnostic> Diagnostics
    {
        get => _diagnostics;
        private set
        {
            _diagnostics = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasDiagnosticsOrStale));
        }
    }

    public bool HasDiagnosticsOrStale => IsStale || Diagnostics.Count > 0;

    public SelectionOverlayModel SelectionOverlay
    {
        get => _selectionOverlay;
        private set
        {
            _selectionOverlay = value;
            OnPropertyChanged();
        }
    }

    public DesignRenderSnapshot? LatestSnapshot
    {
        get => _latestSnapshot;
        private set
        {
            _latestSnapshot = value;
            OnPropertyChanged();
        }
    }

    public string? FrameBufferName
    {
        get => _frameBufferName;
        private set
        {
            if (!string.Equals(_frameBufferName, value, StringComparison.Ordinal))
            {
                _frameBufferName = value;
                OnPropertyChanged();
            }
        }
    }

    public RenderResult? LatestResult
    {
        get => _latestResult;
        private set
        {
            _latestResult = value;
            OnPropertyChanged();
        }
    }

    public RenderResult? LastGoodResult
    {
        get => _lastGoodResult;
        private set
        {
            _lastGoodResult = value;
            OnPropertyChanged();
        }
    }

    public void SetPan(double panX, double panY)
    {
        var prevX = _surfaceController.PanX;
        var prevY = _surfaceController.PanY;
        _surfaceController.SetPan(panX, panY);

        if (Math.Abs(_surfaceController.PanX - prevX) > double.Epsilon)
        {
            OnPropertyChanged(nameof(PanX));
        }

        if (Math.Abs(_surfaceController.PanY - prevY) > double.Epsilon)
        {
            OnPropertyChanged(nameof(PanY));
        }

        RefreshSelectionOverlay();
    }

    public void ZoomIn() => Zoom = Math.Min(DesignSurfaceController.MaxZoom, Zoom * 1.25);

    public void ZoomOut() => Zoom = Math.Max(DesignSurfaceController.MinZoom, Zoom / 1.25);

    public void ResetZoom()
    {
        Zoom = 1.0;
        SetPan(0.0, 0.0);
    }

    /// <summary>
    /// Submits updated XAML to the out-of-process design host session and applies the resulting snapshot.
    /// Returns <see langword="null"/> if superseded/canceled.
    /// </summary>
    public async Task<DesignRenderSnapshot?> UpdateXamlAsync(
        string xaml,
        double width = 800,
        double height = 600,
        double dpiScale = 1.0,
        string theme = "Light",
        CancellationToken ct = default)
    {
        DesignRenderSnapshot snapshot;
        try
        {
            snapshot = await _sessionManager
                .RequestRenderAsync(xaml, width, height, dpiScale, theme, ct);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        ApplySnapshot(snapshot);
        return snapshot;
    }

    /// <summary>
    /// Hit-tests the visual tree at the given viewport coordinate, updates selection, and recomputes the overlay.
    /// </summary>
    public VisualNodeInfo? HandleCanvasClick(double vx, double vy, bool additive = false)
    {
        var hit = _surfaceController.HitTestViewport(vx, vy);
        if (hit is not null)
        {
            _surfaceController.Select(hit.DesignId, additive);
        }
        else if (!additive)
        {
            _surfaceController.ClearSelection();
        }

        RefreshSelectionOverlay();
        return hit;
    }

    public Task NotifyProjectBuiltAsync(CancellationToken ct = default) =>
        _sessionManager.NotifyProjectBuiltAsync(ct);

    public ValueTask DisposeAsync() => _sessionManager.DisposeAsync();

    private void ApplySnapshot(DesignRenderSnapshot snapshot)
    {
        LatestSnapshot = snapshot;
        FrameBufferName = snapshot.FrameBufferName;
        LatestResult = snapshot.LatestResult;
        LastGoodResult = snapshot.LastGoodResult;
        IsStale = snapshot.IsStale;
        IsUnbuiltFallback = snapshot.IsUnbuiltFallback;
        Diagnostics = snapshot.LatestResult.Diagnostics;

        if (snapshot.LatestResult.Success)
        {
            _surfaceController.UpdateVisualTree(snapshot.LatestResult.RootNode);
        }
        else if (!snapshot.IsStale)
        {
            _surfaceController.UpdateVisualTree(null);
        }

        RefreshSelectionOverlay();

        if (snapshot.LatestResult.Success && !string.IsNullOrWhiteSpace(snapshot.FrameBufferName))
        {
            FrameReady?.Invoke(this, snapshot);
        }
    }

    private void RefreshSelectionOverlay()
    {
        SelectionOverlay = _surfaceController.ComputeSelectionOverlay();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
