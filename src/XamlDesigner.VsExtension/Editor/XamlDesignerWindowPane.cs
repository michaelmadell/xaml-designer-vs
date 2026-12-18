using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Threading;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.VsExtension.UI;

namespace XamlDesigner.VsExtension.Editor;

/// <summary>
/// Split-view Visual Studio document window pane hosting the WPF <see cref="DesignerCanvasControl"/>
/// alongside the native Visual Studio XAML text editor sharing the same <see cref="IVsTextBuffer"/>.
/// </summary>
public sealed class XamlDesignerWindowPane : WindowPane, IVsTextLinesEvents
{
    private readonly DesignerViewModel _viewModel;
    private readonly DesignerCanvasControl _canvasControl;
    private readonly IVsTextLines? _textBuffer;
    private readonly IVsCodeWindow? _codeWindow;
    private readonly JoinableTaskFactory _joinableTaskFactory;
    private readonly Grid _rootGrid;

    private IConnectionPoint? _textLinesConnectionPoint;
    private uint _textLinesCookie;
    private bool _disposed;

    public XamlDesignerWindowPane(
        DesignerViewModel viewModel,
        IVsTextLines? textBuffer,
        IVsCodeWindow? codeWindow,
        JoinableTaskFactory? joinableTaskFactory = null)
        : base(provider: null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _textBuffer = textBuffer;
        _codeWindow = codeWindow;
        _joinableTaskFactory = joinableTaskFactory ?? ThreadHelper.JoinableTaskFactory;

        _canvasControl = new DesignerCanvasControl
        {
            ViewModel = _viewModel,
            JoinableTaskFactory = _joinableTaskFactory
        };
        _canvasControl.DiagnosticNavigationRequested += OnDiagnosticNavigationRequested;

        _rootGrid = BuildSplitLayout(_canvasControl, CreateNativeEditorHost(codeWindow));
        Content = _rootGrid;

        AttachBufferEvents();
    }

    public DesignerViewModel ViewModel => _viewModel;

    public DesignerCanvasControl CanvasControl => _canvasControl;

    protected override void Initialize()
    {
        base.Initialize();
        ThreadHelper.ThrowIfNotOnUIThread();
        TriggerRenderFromBuffer();
    }

    public void OnChangeLineText(TextLineChange[] pTextLineChange, int fLast)
    {
        if (_disposed || fLast == 0)
        {
            return;
        }

        ThreadHelper.ThrowIfNotOnUIThread();
        TriggerRenderFromBuffer();
    }

    public void OnChangeLineAttributes(int iFirstLine, int iLastLine)
    {
        // Attribute/colorizer changes do not alter XAML document text.
    }

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;

            if (disposing)
            {
                _canvasControl.DiagnosticNavigationRequested -= OnDiagnosticNavigationRequested;
                _joinableTaskFactory.RunAsync(async () =>
                {
                    await _joinableTaskFactory.SwitchToMainThreadAsync();
                    DetachBufferEvents();
                    CloseCodeWindow();
                }).FileAndForget("XamlDesigner/XamlDesignerWindowPane/Dispose");

                _ = _viewModel.DisposeAsync();
            }
        }

        base.Dispose(disposing);
    }

    private void CloseCodeWindow()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_codeWindow is IVsWindowPane codeWindowPane)
        {
            codeWindowPane.ClosePane();
        }
    }

    private void AttachBufferEvents()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_textBuffer is not IConnectionPointContainer connectionPointContainer)
        {
            return;
        }

        var eventInterfaceGuid = typeof(IVsTextLinesEvents).GUID;
        connectionPointContainer.FindConnectionPoint(ref eventInterfaceGuid, out var connectionPoint);
        if (connectionPoint is not null)
        {
            connectionPoint.Advise(this, out _textLinesCookie);
            _textLinesConnectionPoint = connectionPoint;
        }
    }

    private void DetachBufferEvents()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_textLinesConnectionPoint is not null && _textLinesCookie != 0)
        {
            _textLinesConnectionPoint.Unadvise(_textLinesCookie);
            _textLinesCookie = 0;
            _textLinesConnectionPoint = null;
        }
    }

    private void TriggerRenderFromBuffer()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var xaml = ReadBufferText();
        if (xaml is null)
        {
            return;
        }

        var width = _canvasControl.ActualWidth > 1 ? _canvasControl.ActualWidth : 800.0;
        var height = _canvasControl.ActualHeight > 1 ? _canvasControl.ActualHeight : 600.0;
        var dpiScale = VisualTreeHelper.GetDpi(_canvasControl).DpiScaleX;
        if (dpiScale <= 0)
        {
            dpiScale = 1.0;
        }

        _ = _viewModel.UpdateXamlAsync(xaml, width, height, dpiScale, "Light");
    }

    private string? ReadBufferText()
    {
        if (_textBuffer is null)
        {
            return null;
        }

        if (ErrorHandler.Failed(_textBuffer.GetLastLineIndex(out var lastLine, out var lastIndex)))
        {
            return null;
        }

        if (ErrorHandler.Failed(_textBuffer.GetLineText(0, 0, lastLine, lastIndex, out var text)))
        {
            return null;
        }

        return text ?? string.Empty;
    }

    private void OnDiagnosticNavigationRequested(object? sender, DesignDiagnostic diagnostic)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_codeWindow is null || diagnostic is null)
        {
            return;
        }

        if (ErrorHandler.Succeeded(_codeWindow.GetPrimaryView(out var textView)) && textView is not null)
        {
            var line = Math.Max(0, diagnostic.Line - 1);
            var column = Math.Max(0, diagnostic.Column - 1);
            textView.SetCaretPos(line, column);
            textView.CenterLines(line, 1);
            textView.SendExplicitFocus();
        }
    }

    private static Grid BuildSplitLayout(UIElement designerSurface, UIElement editorHost)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5, GridUnitType.Pixel) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });

        Grid.SetRow(designerSurface, 0);
        grid.Children.Add(designerSurface);

        var splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromRgb(0x3F, 0x3F, 0x46)),
            ResizeDirection = GridResizeDirection.Rows
        };
        Grid.SetRow(splitter, 1);
        grid.Children.Add(splitter);

        Grid.SetRow(editorHost, 2);
        grid.Children.Add(editorHost);

        return grid;
    }

    private static UIElement CreateNativeEditorHost(IVsCodeWindow? codeWindow)
    {
        if (codeWindow is not null)
        {
            // When hosted inside Visual Studio, IVsCodeWindow's primary view is an IWpfTextViewHost
            // accessible via IVsUserData (DefGuidList.guidIWpfTextViewHost).
            if (ErrorHandler.Succeeded(codeWindow.GetPrimaryView(out var textView)) &&
                textView is IVsUserData userData)
            {
                var wpfHostGuid = new Guid("8C40265E-9FDB-4F54-A0FD-EBB72B720478");
                if (ErrorHandler.Succeeded(userData.GetData(ref wpfHostGuid, out var hostObj)) &&
                    hostObj is not null)
                {
                    var hostControlProperty = hostObj.GetType().GetProperty("HostControl");
                    if (hostControlProperty?.GetValue(hostObj) is UIElement wpfControl)
                    {
                        return wpfControl;
                    }
                }
            }
        }

        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)),
            Child = new TextBlock
            {
                Text = "XAML Source Editor",
                Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0x9C, 0x9C)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }
}
