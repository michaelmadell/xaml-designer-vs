using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Core.Session;
using XamlDesigner.Core.Surface;
using XamlDesigner.Protocol.Transport;

namespace XamlDesigner.VsExtension.UI;

/// <summary>
/// WPF design canvas hosting the BGRA32 shared-memory frame surface, pan/zoom controls,
/// vector selection overlay with 8 resize handles, and non-blocking diagnostic banners.
/// </summary>
public partial class DesignerCanvasControl : UserControl
{
    private const double HandleSize = 7.0;

    private static readonly Brush SelectionStrokeBrush = CreateFrozenBrush(Color.FromRgb(0x00, 0x7A, 0xCC));
    private static readonly Brush SelectionFillBrush = CreateFrozenBrush(Color.FromArgb(0x22, 0x00, 0x7A, 0xCC));
    private static readonly Brush HandleFillBrush = CreateFrozenBrush(Colors.White);

    private DesignerViewModel? _viewModel;
    private WriteableBitmap? _frameBitmap;
    private SharedFrameBuffer? _frameBufferReader;
    private string? _frameBufferName;
    private bool _isPanning;
    private Point _panStartPoint;
    private double _panStartX;
    private double _panStartY;

    public DesignerCanvasControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    /// <summary>
    /// Raised when the user clicks a diagnostic banner item to navigate to its XAML source line/column.
    /// </summary>
    public event EventHandler<DesignDiagnostic>? DiagnosticNavigationRequested;

    public DesignerViewModel? ViewModel
    {
        get => _viewModel;
        set => DataContext = value;
    }

    public JoinableTaskFactory? JoinableTaskFactory { get; set; }

    /// <summary>
    /// Reads the latest BGRA32 frame from a <see cref="SharedFrameBuffer"/> and updates the canvas bitmap.
    /// </summary>
    public bool TryUpdateFrame(SharedFrameBuffer buffer)
    {
        if (buffer is null)
        {
            throw new ArgumentNullException(nameof(buffer));
        }

        if (!buffer.TryReadFrame(out var header, out var pixels))
        {
            return false;
        }

        UpdateFrame(header, pixels);
        return true;
    }

    /// <summary>
    /// Copies a BGRA32 pixel frame into the backing <see cref="WriteableBitmap"/>.
    /// </summary>
    public void UpdateFrame(FrameHeader header, byte[] bgraPixels)
    {
        if (bgraPixels is null)
        {
            throw new ArgumentNullException(nameof(bgraPixels));
        }

        if (header.Width <= 0 || header.Height <= 0 || header.Stride < header.Width * 4)
        {
            return;
        }

        var dpi = header.DpiScale > 0 ? 96.0 * header.DpiScale : 96.0;
        if (_frameBitmap is null ||
            _frameBitmap.PixelWidth != header.Width ||
            _frameBitmap.PixelHeight != header.Height)
        {
            _frameBitmap = new WriteableBitmap(
                header.Width,
                header.Height,
                dpi,
                dpi,
                PixelFormats.Bgra32,
                palette: null);
            FrameImage.Source = _frameBitmap;
        }

        var rect = new Int32Rect(0, 0, header.Width, header.Height);
        _frameBitmap.WritePixels(rect, bgraPixels, header.Stride, 0);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.FrameReady -= OnViewModelFrameReady;
        }

        DisposeFrameBufferReader();

        _viewModel = e.NewValue as DesignerViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.FrameReady += OnViewModelFrameReady;
            SyncViewportTransform();
            RenderSelectionOverlay(_viewModel.SelectionOverlay);

            if (!string.IsNullOrWhiteSpace(_viewModel.FrameBufferName))
            {
                TryLoadFrameFromNamedBuffer(_viewModel.FrameBufferName!);
            }
        }
        else
        {
            SelectionOverlayCanvas.Children.Clear();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DisposeFrameBufferReader();
    }

    private void OnViewModelFrameReady(object? sender, DesignRenderSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.FrameBufferName))
        {
            return;
        }

        var bufferName = snapshot.FrameBufferName!;
        if (!Dispatcher.CheckAccess())
        {
            var jtf = JoinableTaskFactory ?? ThreadHelper.JoinableTaskFactory;
            jtf.RunAsync(async () =>
            {
                await jtf.SwitchToMainThreadAsync();
                TryLoadFrameFromNamedBuffer(bufferName);
            }).FileAndForget("XamlDesigner/DesignerCanvasControl/OnViewModelFrameReady");
            return;
        }

        TryLoadFrameFromNamedBuffer(bufferName);
    }

    private void TryLoadFrameFromNamedBuffer(string bufferName)
    {
        try
        {
            if (_frameBufferReader is null || !string.Equals(_frameBufferName, bufferName, StringComparison.Ordinal))
            {
                DisposeFrameBufferReader();
                _frameBufferReader = SharedFrameBuffer.OpenReader(bufferName);
                _frameBufferName = bufferName;
            }

            TryUpdateFrame(_frameBufferReader);
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or InvalidDataException or ObjectDisposedException)
        {
            // Host may not have created the MMF yet or may have recycled; reset reader for next frame.
            DisposeFrameBufferReader();
        }
    }

    private void DisposeFrameBufferReader()
    {
        _frameBufferReader?.Dispose();
        _frameBufferReader = null;
        _frameBufferName = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            var propertyName = e.PropertyName;
            var jtf = JoinableTaskFactory ?? ThreadHelper.JoinableTaskFactory;
            jtf.RunAsync(async () =>
            {
                await jtf.SwitchToMainThreadAsync();
                HandleViewModelPropertyChanged(propertyName);
            }).FileAndForget("XamlDesigner/DesignerCanvasControl/OnViewModelPropertyChanged");
            return;
        }

        HandleViewModelPropertyChanged(e.PropertyName);
    }

    private void HandleViewModelPropertyChanged(string? propertyName)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (propertyName is nameof(DesignerViewModel.Zoom) or nameof(DesignerViewModel.PanX) or nameof(DesignerViewModel.PanY))
        {
            SyncViewportTransform();
        }

        if (propertyName is nameof(DesignerViewModel.SelectionOverlay) or nameof(DesignerViewModel.Zoom) or nameof(DesignerViewModel.PanX) or nameof(DesignerViewModel.PanY))
        {
            RenderSelectionOverlay(_viewModel.SelectionOverlay);
        }
    }

    private void SyncViewportTransform()
    {
        if (_viewModel is null)
        {
            return;
        }

        FrameScaleTransform.ScaleX = _viewModel.Zoom;
        FrameScaleTransform.ScaleY = _viewModel.Zoom;
        FrameTranslateTransform.X = _viewModel.PanX;
        FrameTranslateTransform.Y = _viewModel.PanY;
    }

    private void RenderSelectionOverlay(SelectionOverlayModel overlay)
    {
        SelectionOverlayCanvas.Children.Clear();

        if (overlay is null || overlay.Boxes.Count == 0)
        {
            return;
        }

        var halfHandle = HandleSize / 2.0;

        for (var i = 0; i < overlay.Boxes.Count; i++)
        {
            var box = overlay.Boxes[i];
            var rect = new Rectangle
            {
                Width = Math.Max(0, box.ViewportBounds.Width),
                Height = Math.Max(0, box.ViewportBounds.Height),
                Stroke = SelectionStrokeBrush,
                StrokeThickness = 1.5,
                Fill = SelectionFillBrush
            };

            Canvas.SetLeft(rect, box.ViewportBounds.X);
            Canvas.SetTop(rect, box.ViewportBounds.Y);
            SelectionOverlayCanvas.Children.Add(rect);

            for (var h = 0; h < box.Handles.Count; h++)
            {
                var handle = box.Handles[h];
                var handleRect = new Rectangle
                {
                    Width = HandleSize,
                    Height = HandleSize,
                    Stroke = SelectionStrokeBrush,
                    StrokeThickness = 1.0,
                    Fill = HandleFillBrush
                };

                Canvas.SetLeft(handleRect, handle.X - halfHandle);
                Canvas.SetTop(handleRect, handle.Y - halfHandle);
                SelectionOverlayCanvas.Children.Add(handleRect);
            }
        }
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) => _viewModel?.ZoomIn();

    private void OnZoomOutClick(object sender, RoutedEventArgs e) => _viewModel?.ZoomOut();

    private void OnResetZoomClick(object sender, RoutedEventArgs e) => _viewModel?.ResetZoom();

    private void OnDiagnosticItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DesignDiagnostic diagnostic })
        {
            DiagnosticNavigationRequested?.Invoke(this, diagnostic);
        }
    }

    private void OnViewportMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        Focus();
        var position = e.GetPosition(ViewportHost);
        var additive = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != ModifierKeys.None;
        _viewModel.HandleCanvasClick(position.X, position.Y, additive);
        e.Handled = true;
    }

    private void OnViewportMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel is null || e.ChangedButton != MouseButton.Middle)
        {
            return;
        }

        _isPanning = true;
        _panStartPoint = e.GetPosition(ViewportHost);
        _panStartX = _viewModel.PanX;
        _panStartY = _viewModel.PanY;
        ViewportHost.CaptureMouse();
        e.Handled = true;
    }

    private void OnViewportMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning || _viewModel is null)
        {
            return;
        }

        var current = e.GetPosition(ViewportHost);
        var deltaX = current.X - _panStartPoint.X;
        var deltaY = current.Y - _panStartPoint.Y;
        _viewModel.SetPan(_panStartX + deltaX, _panStartY + deltaY);
    }

    private void OnViewportMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning || e.ChangedButton != MouseButton.Middle)
        {
            return;
        }

        _isPanning = false;
        ViewportHost.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnViewportMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (e.Delta > 0)
        {
            _viewModel.ZoomIn();
        }
        else if (e.Delta < 0)
        {
            _viewModel.ZoomOut();
        }

        e.Handled = true;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
