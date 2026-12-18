using System.ComponentModel.Design;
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
public sealed class XamlDesignerWindowPane
    : WindowPane,
      IVsTextLinesEvents,
      IVsTextBufferDataEvents,
      IOleCommandTarget,
      IVsUpdateSolutionEvents
{
    private readonly DesignerViewModel _viewModel;
    private readonly DesignerCanvasControl _canvasControl;
    private readonly IVsTextLines? _textBuffer;
    private readonly IVsCodeWindow? _codeWindow;
    private readonly JoinableTaskFactory _joinableTaskFactory;
    private readonly Grid _rootGrid;

    private IConnectionPoint? _textLinesConnectionPoint;
    private uint _textLinesCookie;
    private IConnectionPoint? _textBufferDataConnectionPoint;
    private uint _textBufferDataCookie;
    private IVsSolutionBuildManager? _solutionBuildManager;
    private uint _solutionBuildCookie;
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
        _canvasControl.SizeChanged += OnCanvasSizeChanged;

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
        AttachSolutionBuildEvents();

        var initialText = ReadBufferText();
        if (!string.IsNullOrWhiteSpace(initialText))
        {
            TriggerRenderFromBuffer();
        }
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

    public void OnFileChanged(uint grfChange, uint dwFileAttrs)
    {
        // Reloads invoke OnLoadCompleted; file metadata changes alone do not require re-rendering.
    }

    public int OnLoadCompleted(int fReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_disposed)
        {
            return VSConstants.S_OK;
        }

        TriggerRenderFromBuffer();
        return VSConstants.S_OK;
    }

    int IOleCommandTarget.QueryStatus(ref Guid pguidCmdGroup, uint cCmds, OLECMD[] prgCmds, IntPtr pCmdText)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (TryGetPrimaryViewCommandTarget() is IOleCommandTarget viewTarget)
        {
            var hr = viewTarget.QueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);
            if (hr != (int)Microsoft.VisualStudio.OLE.Interop.Constants.OLECMDERR_E_NOTSUPPORTED &&
                hr != (int)Microsoft.VisualStudio.OLE.Interop.Constants.OLECMDERR_E_UNKNOWNGROUP)
            {
                return hr;
            }
        }

        if (GetService(typeof(IMenuCommandService)) is IOleCommandTarget menuTarget)
        {
            return menuTarget.QueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);
        }

        return (int)Microsoft.VisualStudio.OLE.Interop.Constants.OLECMDERR_E_NOTSUPPORTED;
    }

    int IOleCommandTarget.Exec(ref Guid pguidCmdGroup, uint nCmdID, uint nCmdexecopt, IntPtr pvaIn, IntPtr pvaOut)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (TryGetPrimaryViewCommandTarget() is IOleCommandTarget viewTarget)
        {
            var hr = viewTarget.Exec(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut);
            if (hr != (int)Microsoft.VisualStudio.OLE.Interop.Constants.OLECMDERR_E_NOTSUPPORTED &&
                hr != (int)Microsoft.VisualStudio.OLE.Interop.Constants.OLECMDERR_E_UNKNOWNGROUP)
            {
                return hr;
            }
        }

        if (GetService(typeof(IMenuCommandService)) is IOleCommandTarget menuTarget)
        {
            return menuTarget.Exec(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut);
        }

        return (int)Microsoft.VisualStudio.OLE.Interop.Constants.OLECMDERR_E_NOTSUPPORTED;
    }

    public int UpdateSolution_Begin(ref int pfCancelUpdate) => VSConstants.S_OK;

    public int UpdateSolution_Done(int fSucceeded, int fModified, int fCancelCommand)
    {
        if (_disposed || fSucceeded == 0 || fCancelCommand != 0)
        {
            return VSConstants.S_OK;
        }

        _joinableTaskFactory.RunAsync(async () =>
        {
            await _viewModel.NotifyProjectBuiltAsync();
            await _joinableTaskFactory.SwitchToMainThreadAsync();
            if (!_disposed)
            {
                TriggerRenderFromBuffer();
            }
        }).FileAndForget("XamlDesigner/XamlDesignerWindowPane/UpdateSolutionDone");

        return VSConstants.S_OK;
    }

    public int UpdateSolution_StartUpdate(ref int pfCancelUpdate) => VSConstants.S_OK;

    public int UpdateSolution_Cancel() => VSConstants.S_OK;

    public int OnActiveProjectCfgChange(IVsHierarchy pIVsHierarchy) => VSConstants.S_OK;

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;

            if (disposing)
            {
                _canvasControl.DiagnosticNavigationRequested -= OnDiagnosticNavigationRequested;
                _canvasControl.SizeChanged -= OnCanvasSizeChanged;

                if (ThreadHelper.CheckAccess())
                {
                    DetachSolutionBuildEvents();
                    DetachBufferEvents();
                    CloseCodeWindow();
                }
                else
                {
                    _joinableTaskFactory.RunAsync(async () =>
                    {
                        await _joinableTaskFactory.SwitchToMainThreadAsync();
                        DetachSolutionBuildEvents();
                        DetachBufferEvents();
                        CloseCodeWindow();
                    }).FileAndForget("XamlDesigner/XamlDesignerWindowPane/DisposeComSinks");
                }

                _joinableTaskFactory.RunAsync(async () =>
                {
                    await _viewModel.DisposeAsync();
                }).FileAndForget("XamlDesigner/XamlDesignerWindowPane/DisposeViewModel");
            }
        }

        base.Dispose(disposing);
    }

    private IOleCommandTarget? TryGetPrimaryViewCommandTarget()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_codeWindow is not null &&
            ErrorHandler.Succeeded(_codeWindow.GetPrimaryView(out var textView)) &&
            textView is IOleCommandTarget commandTarget)
        {
            return commandTarget;
        }

        return null;
    }

    private void AttachSolutionBuildEvents()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (GetService(typeof(SVsSolutionBuildManager)) is IVsSolutionBuildManager buildManager &&
            ErrorHandler.Succeeded(buildManager.AdviseUpdateSolutionEvents(this, out var cookie)))
        {
            _solutionBuildManager = buildManager;
            _solutionBuildCookie = cookie;
        }
    }

    private void DetachSolutionBuildEvents()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_solutionBuildManager is not null && _solutionBuildCookie != 0)
        {
            _solutionBuildManager.UnadviseUpdateSolutionEvents(_solutionBuildCookie);
            _solutionBuildCookie = 0;
            _solutionBuildManager = null;
        }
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

        var textLinesGuid = typeof(IVsTextLinesEvents).GUID;
        connectionPointContainer.FindConnectionPoint(ref textLinesGuid, out var textLinesConnectionPoint);
        if (textLinesConnectionPoint is not null)
        {
            textLinesConnectionPoint.Advise(this, out _textLinesCookie);
            _textLinesConnectionPoint = textLinesConnectionPoint;
        }

        var bufferDataGuid = typeof(IVsTextBufferDataEvents).GUID;
        connectionPointContainer.FindConnectionPoint(ref bufferDataGuid, out var bufferDataConnectionPoint);
        if (bufferDataConnectionPoint is not null)
        {
            bufferDataConnectionPoint.Advise(this, out _textBufferDataCookie);
            _textBufferDataConnectionPoint = bufferDataConnectionPoint;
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

        if (_textBufferDataConnectionPoint is not null && _textBufferDataCookie != 0)
        {
            _textBufferDataConnectionPoint.Unadvise(_textBufferDataCookie);
            _textBufferDataCookie = 0;
            _textBufferDataConnectionPoint = null;
        }
    }

    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed || e.NewSize.Width <= 1 || e.NewSize.Height <= 1)
        {
            return;
        }

        ThreadHelper.ThrowIfNotOnUIThread();
        var text = ReadBufferText();
        if (!string.IsNullOrWhiteSpace(text))
        {
            TriggerRenderFromBuffer();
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

        _joinableTaskFactory.RunAsync(async () =>
        {
            await _viewModel.UpdateXamlAsync(xaml, width, height, dpiScale, "Light");
        }).FileAndForget("XamlDesigner/XamlDesignerWindowPane/TriggerRenderFromBuffer");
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
