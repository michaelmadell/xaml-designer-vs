using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.ApplicationModel.DynamicDependency;
using Windows.Foundation;
using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Protocol.Rpc;
using XamlDesigner.Protocol.Transport;

namespace XamlDesigner.WinUI3.DesignHost;

/// <summary>
/// Out-of-process WinUI 3 design-host JSON-RPC service implementing <see cref="IDesignHostRpc"/>.
/// Expects upstream <c>DesignXamlRewriter</c> to rewrite <c>&lt;Window&gt;</c> roots into a
/// <c>UIElement</c> container (such as <c>&lt;Grid&gt;</c>). All XAML parsing, <c>App.xaml</c>
/// resource loading, and WinUI runtime/rendering failures are caught and returned as structured
/// <see cref="DesignDiagnostic"/> entries so the host process remains alive for subsequent renders.
/// </summary>
public sealed class WinUI3DesignHostService : IDesignHostRpc, IDisposable
{
    private const string WinUI3FrameworkId = "winui3";
    private const string WinUI3XmlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const int DefaultFrameBufferCapacityBytes = 35 * 1024 * 1024;

    private static readonly Regex LinePositionRegex = new(
        @"(?:Line|line)\s*[:=]?\s*(?<line>\d+)\s*[,;]?\s*(?:Position|position|Column|column|Col|col)\s*[:=]?\s*(?<col>\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _defaultMmfName;
    private readonly Action? _onShutdownRequested;
    private readonly SemaphoreSlim _renderGate = new(1, 1);
    private readonly WinUI3StaDispatcher _dispatcher = new();

    private string _projectDirectory;
    private string? _appXamlPath;
    private string? _priPath;
    private string? _depsJsonPath;
    private string? _appResourcesXaml;
    private ResourceDictionary? _appliedAppDictionary;
    private bool _appResourcesAppliedToCurrentApp;
    private List<DesignDiagnostic> _initDiagnostics = new();

    private SharedFrameBuffer? _frameBuffer;
    private string? _frameBufferName;
    private int _frameBufferCapacityBytes;
    private long _frameSequence;
    private bool _disposed;

    public WinUI3DesignHostService(
        string defaultMmfName,
        string? projectDirectory = null,
        string? appXamlPath = null,
        string? priPath = null,
        Action? onShutdownRequested = null)
    {
        if (string.IsNullOrWhiteSpace(defaultMmfName))
        {
            throw new ArgumentException("Default shared frame buffer name must not be empty.", nameof(defaultMmfName));
        }

        _defaultMmfName = defaultMmfName;
        _projectDirectory = projectDirectory ?? string.Empty;
        _appXamlPath = appXamlPath;
        _priPath = priPath;
        _onShutdownRequested = onShutdownRequested;
    }

    public async Task<HostCapabilities> InitializeAsync(HostInitRequest request, CancellationToken ct)
    {
        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        await _renderGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();

            if (!string.IsNullOrWhiteSpace(request.ProjectDirectory))
            {
                _projectDirectory = request.ProjectDirectory;
            }

            if (!string.IsNullOrWhiteSpace(request.AppXamlPath))
            {
                _appXamlPath = request.AppXamlPath;
            }
            else if (string.IsNullOrWhiteSpace(_appXamlPath) && !string.IsNullOrWhiteSpace(_projectDirectory))
            {
                var candidate = Path.Combine(_projectDirectory, "App.xaml");
                if (File.Exists(candidate))
                {
                    _appXamlPath = candidate;
                }
            }

            if (!string.IsNullOrWhiteSpace(request.PriPath))
            {
                _priPath = request.PriPath;
            }

            if (!string.IsNullOrWhiteSpace(request.DepsJsonPath))
            {
                _depsJsonPath = request.DepsJsonPath;
            }

            _initDiagnostics = new List<DesignDiagnostic>();
            _appResourcesXaml = TryExtractAppResourcesXaml(_appXamlPath, _initDiagnostics);
            _appResourcesAppliedToCurrentApp = false;

            var runtimeVersion = typeof(FrameworkElement).Assembly.GetName().Version?.ToString() ?? "1.6.0.0";
            return new HostCapabilities(
                FrameworkId: WinUI3FrameworkId,
                RuntimeVersion: runtimeVersion,
                SupportsAppResources: true);
        }
        finally
        {
            _renderGate.Release();
        }
    }

    public async Task<RenderResult> RenderXamlAsync(RenderXamlRequest request, CancellationToken ct)
    {
        if (request is null)
        {
            return RenderResult.Failure(new[]
            {
                new DesignDiagnostic(DiagnosticSeverity.Error, "RenderXamlRequest must not be null.", 0, 0)
            });
        }

        if (string.IsNullOrWhiteSpace(request.HostXaml))
        {
            return RenderResult.Failure(new[]
            {
                new DesignDiagnostic(DiagnosticSeverity.Error, "Host XAML content is empty.", 0, 0)
            });
        }

        if (double.IsNaN(request.ViewportWidth) || double.IsInfinity(request.ViewportWidth) || request.ViewportWidth <= 0 ||
            double.IsNaN(request.ViewportHeight) || double.IsInfinity(request.ViewportHeight) || request.ViewportHeight <= 0)
        {
            return RenderResult.Failure(new[]
            {
                new DesignDiagnostic(DiagnosticSeverity.Error, "Viewport width and height must be positive finite numbers.", 0, 0)
            });
        }

        var dpiScale = double.IsNaN(request.DpiScale) || double.IsInfinity(request.DpiScale) || request.DpiScale <= 0
            ? 1.0
            : request.DpiScale;

        await _renderGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();

            var diagnostics = new List<DesignDiagnostic>(_initDiagnostics);

            if (TryDetectUnsupportedWindowRoot(request.HostXaml, out var windowDiagnostic))
            {
                diagnostics.Add(windowDiagnostic!);
                return RenderResult.Failure(diagnostics);
            }

            var frameBufferName = string.IsNullOrWhiteSpace(request.FrameBufferName)
                ? _defaultMmfName
                : request.FrameBufferName;

            var pixelWidth = Math.Max(1, (int)Math.Round(request.ViewportWidth * dpiScale));
            var pixelHeight = Math.Max(1, (int)Math.Round(request.ViewportHeight * dpiScale));

            return await _dispatcher.InvokeAsync(
                () => RenderOnUiThreadAsync(request, frameBufferName, pixelWidth, pixelHeight, dpiScale, diagnostics),
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var diagnostics = new List<DesignDiagnostic>(_initDiagnostics)
            {
                ExtractDiagnosticFromException(ex)
            };
            return RenderResult.Failure(diagnostics);
        }
        finally
        {
            _renderGate.Release();
        }
    }

    public Task<ControlCatalogResult> DiscoverControlsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var controls = new[]
        {
            new ControlMetadata("Microsoft.UI.Xaml.Controls.Button", "Button", "Common", WinUI3XmlNamespace, "<Button Content=\"Button\" />"),
            new ControlMetadata("Microsoft.UI.Xaml.Controls.TextBlock", "TextBlock", "Common", WinUI3XmlNamespace, "<TextBlock Text=\"TextBlock\" />"),
            new ControlMetadata("Microsoft.UI.Xaml.Controls.TextBox", "TextBox", "Common", WinUI3XmlNamespace, "<TextBox PlaceholderText=\"Enter text\" />"),
            new ControlMetadata("Microsoft.UI.Xaml.Controls.CheckBox", "CheckBox", "Common", WinUI3XmlNamespace, "<CheckBox Content=\"CheckBox\" />"),
            new ControlMetadata("Microsoft.UI.Xaml.Controls.ComboBox", "ComboBox", "Common", WinUI3XmlNamespace, "<ComboBox PlaceholderText=\"Select item\" />"),
            new ControlMetadata("Microsoft.UI.Xaml.Controls.Grid", "Grid", "Layout", WinUI3XmlNamespace, "<Grid />", isContainer: true),
            new ControlMetadata("Microsoft.UI.Xaml.Controls.StackPanel", "StackPanel", "Layout", WinUI3XmlNamespace, "<StackPanel Orientation=\"Vertical\" />", isContainer: true),
            new ControlMetadata("Microsoft.UI.Xaml.Controls.Canvas", "Canvas", "Layout", WinUI3XmlNamespace, "<Canvas />", isContainer: true),
            new ControlMetadata("Microsoft.UI.Xaml.Controls.Border", "Border", "Layout", WinUI3XmlNamespace, "<Border BorderThickness=\"1\" />", isContainer: true),
            new ControlMetadata("Microsoft.UI.Xaml.Controls.RelativePanel", "RelativePanel", "Layout", WinUI3XmlNamespace, "<RelativePanel />", isContainer: true),
            new ControlMetadata("Microsoft.UI.Xaml.Controls.ListView", "ListView", "Collections", WinUI3XmlNamespace, "<ListView />", isContainer: true)
        };

        return Task.FromResult(new ControlCatalogResult(controls));
    }

    public Task ShutdownAsync(CancellationToken ct)
    {
        _onShutdownRequested?.Invoke();
        return Task.CompletedTask;
    }

    public static DesignDiagnostic ExtractDiagnosticFromException(Exception exception)
    {
        if (exception is null)
        {
            return new DesignDiagnostic(DiagnosticSeverity.Error, "Unknown design host error.", 0, 0);
        }

        var effective = UnwrapException(exception);
        var message = string.IsNullOrWhiteSpace(effective.Message)
            ? effective.GetType().Name
            : effective.Message;

        var line = 0;
        var column = 0;
        if (effective is XmlException xmlEx)
        {
            line = xmlEx.LineNumber;
            column = xmlEx.LinePosition;
        }
        else
        {
            var match = LinePositionRegex.Match(message);
            if (match.Success)
            {
                int.TryParse(match.Groups["line"].Value, out line);
                int.TryParse(match.Groups["col"].Value, out column);
            }
        }

        if (effective is COMException comEx && !message.Contains("0x", StringComparison.OrdinalIgnoreCase))
        {
            message = $"{message} (HRESULT: 0x{comEx.HResult:X8})";
        }

        return new DesignDiagnostic(DiagnosticSeverity.Error, message, line, column);
    }

    internal static string? TryExtractAppResourcesXaml(string? appXamlPath, List<DesignDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(appXamlPath))
        {
            return null;
        }

        if (!File.Exists(appXamlPath))
        {
            diagnostics.Add(new DesignDiagnostic(
                DiagnosticSeverity.Warning,
                $"App.xaml was not found at '{appXamlPath}'. Rendering with default WinUI 3 resources.",
                0,
                0));
            return null;
        }

        try
        {
            var document = XDocument.Load(appXamlPath, LoadOptions.SetLineInfo);
            var appRoot = document.Root;
            var appResourcesElement = appRoot?
                .Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Application.Resources", StringComparison.Ordinal));

            if (appRoot is null || appResourcesElement is null)
            {
                return null;
            }

            var resourceDictionaryElement = appResourcesElement
                .Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "ResourceDictionary", StringComparison.Ordinal));

            XElement extracted;
            if (resourceDictionaryElement is not null)
            {
                extracted = new XElement(resourceDictionaryElement);
            }
            else if (appResourcesElement.HasElements)
            {
                XNamespace presentationNs = WinUI3XmlNamespace;
                extracted = new XElement(presentationNs + "ResourceDictionary", appResourcesElement.Elements());
            }
            else
            {
                return null;
            }

            CopyMissingNamespaceDeclarations(appRoot, extracted);
            return extracted.ToString(SaveOptions.DisableFormatting);
        }
        catch (Exception ex)
        {
            var diagnostic = ExtractDiagnosticFromException(ex);
            diagnostics.Add(new DesignDiagnostic(
                DiagnosticSeverity.Warning,
                $"Failed to parse App.xaml resources at '{appXamlPath}': {diagnostic.Message}",
                diagnostic.Line,
                diagnostic.Column));
            return null;
        }
    }

    internal static string PrepareHostXamlWithAppResources(string hostXaml, string? appResourcesXaml)
    {
        if (string.IsNullOrWhiteSpace(hostXaml) || string.IsNullOrWhiteSpace(appResourcesXaml))
        {
            return hostXaml;
        }

        try
        {
            var hostDoc = XDocument.Parse(hostXaml, LoadOptions.PreserveWhitespace);
            var hostRoot = hostDoc.Root;
            if (hostRoot is null)
            {
                return hostXaml;
            }

            var appDictionary = XElement.Parse(appResourcesXaml);
            var rootNs = hostRoot.Name.Namespace;
            var resourcesPropertyName = hostRoot.Name.LocalName + ".Resources";

            var existingResourcesProp = hostRoot
                .Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, resourcesPropertyName, StringComparison.Ordinal));

            if (existingResourcesProp is null)
            {
                var resourcesProp = new XElement(rootNs + resourcesPropertyName, appDictionary);
                hostRoot.AddFirst(resourcesProp);
                return hostDoc.ToString(SaveOptions.DisableFormatting);
            }

            var existingDict = existingResourcesProp
                .Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "ResourceDictionary", StringComparison.Ordinal));

            if (existingDict is not null)
            {
                var dictNs = existingDict.Name.Namespace;
                var mergedProp = existingDict
                    .Elements()
                    .FirstOrDefault(e => string.Equals(e.Name.LocalName, "ResourceDictionary.MergedDictionaries", StringComparison.Ordinal));

                if (mergedProp is null)
                {
                    mergedProp = new XElement(dictNs + "ResourceDictionary.MergedDictionaries", appDictionary);
                    existingDict.AddFirst(mergedProp);
                }
                else
                {
                    mergedProp.AddFirst(appDictionary);
                }
            }
            else
            {
                XNamespace presentationNs = string.IsNullOrEmpty(rootNs.NamespaceName)
                    ? WinUI3XmlNamespace
                    : rootNs.NamespaceName;
                var existingEntries = existingResourcesProp.Elements().ToList();
                existingResourcesProp.RemoveNodes();

                var wrapperDict = new XElement(
                    presentationNs + "ResourceDictionary",
                    new XElement(presentationNs + "ResourceDictionary.MergedDictionaries", appDictionary),
                    existingEntries);

                existingResourcesProp.Add(wrapperDict);
            }

            return hostDoc.ToString(SaveOptions.DisableFormatting);
        }
        catch (Exception)
        {
            // Leave hostXaml unmodified so XamlReader.Load reports the original XAML syntax error.
            return hostXaml;
        }
    }

    internal static bool TryDetectUnsupportedWindowRoot(string hostXaml, out DesignDiagnostic? diagnostic)
    {
        diagnostic = null;
        try
        {
            var doc = XDocument.Parse(hostXaml, LoadOptions.SetLineInfo);
            if (doc.Root is { } root && string.Equals(root.Name.LocalName, "Window", StringComparison.Ordinal))
            {
                var lineInfo = (IXmlLineInfo)root;
                var line = lineInfo.HasLineInfo() ? lineInfo.LineNumber : 1;
                var col = lineInfo.HasLineInfo() ? lineInfo.LinePosition : 1;
                diagnostic = new DesignDiagnostic(
                    DiagnosticSeverity.Error,
                    "Raw <Window> XAML roots cannot be loaded directly by WinUI3.DesignHost; rewrite <Window> to a UIElement container (e.g., via DesignXamlRewriter) before rendering.",
                    line,
                    col);
                return true;
            }
        }
        catch (Exception)
        {
            // Non-XML or malformed XAML will be diagnosed by XamlReader.Load.
        }

        return false;
    }

    private async Task<RenderResult> RenderOnUiThreadAsync(
        RenderXamlRequest request,
        string frameBufferName,
        int pixelWidth,
        int pixelHeight,
        double dpiScale,
        List<DesignDiagnostic> diagnostics)
    {
        // Apply App.xaml resources BEFORE XamlReader.Load so {StaticResource} lookups succeed.
        var appliedToCurrentApp = TryApplyAppResourcesToApplication(diagnostics);
        var xamlToLoad = appliedToCurrentApp
            ? request.HostXaml
            : PrepareHostXamlWithAppResources(request.HostXaml, _appResourcesXaml);

        UIElement rootElement;
        try
        {
            var parsed = XamlReader.Load(xamlToLoad);
            if (parsed is not UIElement uiElement)
            {
                diagnostics.Add(new DesignDiagnostic(
                    DiagnosticSeverity.Error,
                    $"XAML root must derive from Microsoft.UI.Xaml.UIElement, but was '{parsed?.GetType().FullName ?? "null"}'.",
                    1,
                    1));
                return RenderResult.Failure(diagnostics);
            }

            rootElement = uiElement;
        }
        catch (Exception ex)
        {
            diagnostics.Add(ExtractDiagnosticFromException(ex));
            return RenderResult.Failure(diagnostics);
        }

        try
        {
            var hostContainer = new Grid
            {
                Width = request.ViewportWidth,
                Height = request.ViewportHeight
            };

            ApplyTheme(hostContainer, request.Theme);

            hostContainer.Children.Add(rootElement);

            var rootHost = _dispatcher.RootHostGrid;
            if (rootHost is not null)
            {
                rootHost.Width = request.ViewportWidth;
                rootHost.Height = request.ViewportHeight;
                rootHost.Children.Clear();
                rootHost.Children.Add(hostContainer);
            }

            try
            {
                hostContainer.Measure(new Size(request.ViewportWidth, request.ViewportHeight));
                hostContainer.Arrange(new Rect(0, 0, request.ViewportWidth, request.ViewportHeight));
                hostContainer.UpdateLayout();

                var rootNode = WinUI3VisualTreeExtractor.Extract(rootElement);

                var renderTarget = new RenderTargetBitmap();
                await renderTarget.RenderAsync(hostContainer, pixelWidth, pixelHeight);
                var pixelBuffer = await renderTarget.GetPixelsAsync();

                var renderedWidth = renderTarget.PixelWidth > 0 ? renderTarget.PixelWidth : pixelWidth;
                var renderedHeight = renderTarget.PixelHeight > 0 ? renderTarget.PixelHeight : pixelHeight;
                var bgraBytes = pixelBuffer.ToArray();

                var writer = EnsureFrameBufferWriter(frameBufferName, checked(renderedWidth * renderedHeight * 4));
                var sequence = Interlocked.Increment(ref _frameSequence);
                writer.WriteFrame(sequence, renderedWidth, renderedHeight, dpiScale, bgraBytes);

                return new RenderResult(
                    success: true,
                    frameSequence: sequence,
                    pixelWidth: renderedWidth,
                    pixelHeight: renderedHeight,
                    dpiScale: dpiScale,
                    rootNode: rootNode,
                    diagnostics: diagnostics);
            }
            finally
            {
                rootHost?.Children.Remove(hostContainer);
            }
        }
        catch (Exception ex)
        {
            diagnostics.Add(ExtractDiagnosticFromException(ex));
            return RenderResult.Failure(diagnostics);
        }
    }

    private bool TryApplyAppResourcesToApplication(List<DesignDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(_appResourcesXaml))
        {
            return true;
        }

        try
        {
            var currentApp = Application.Current;
            if (currentApp?.Resources is null)
            {
                return false;
            }

            if (_appResourcesAppliedToCurrentApp)
            {
                return true;
            }

            if (_appliedAppDictionary is not null)
            {
                currentApp.Resources.MergedDictionaries.Remove(_appliedAppDictionary);
                _appliedAppDictionary = null;
            }

            if (XamlReader.Load(_appResourcesXaml) is ResourceDictionary appDictionary)
            {
                currentApp.Resources.MergedDictionaries.Add(appDictionary);
                _appliedAppDictionary = appDictionary;
                _appResourcesAppliedToCurrentApp = true;
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            var diagnostic = ExtractDiagnosticFromException(ex);
            diagnostics.Add(new DesignDiagnostic(
                DiagnosticSeverity.Warning,
                $"Failed to apply App.xaml resources: {diagnostic.Message}",
                diagnostic.Line,
                diagnostic.Column));
            return false;
        }
    }

    private static void CopyMissingNamespaceDeclarations(XElement source, XElement target)
    {
        foreach (var attr in source.Attributes())
        {
            if (!attr.IsNamespaceDeclaration)
            {
                continue;
            }

            if (target.Attribute(attr.Name) is null)
            {
                target.SetAttributeValue(attr.Name, attr.Value);
            }
        }
    }

    private static Exception UnwrapException(Exception ex)
    {
        while (ex is AggregateException agg && agg.InnerExceptions.Count == 1)
        {
            ex = agg.InnerExceptions[0];
        }

        if (ex is System.Reflection.TargetInvocationException tie && tie.InnerException is not null)
        {
            return tie.InnerException;
        }

        return ex;
    }

    private static void ApplyTheme(FrameworkElement element, string? theme)
    {
        if (string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase))
        {
            element.RequestedTheme = ElementTheme.Dark;
        }
        else if (string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase))
        {
            element.RequestedTheme = ElementTheme.Light;
        }
        else
        {
            element.RequestedTheme = ElementTheme.Default;
        }
    }

    private SharedFrameBuffer EnsureFrameBufferWriter(string name, int requiredBytes)
    {
        if (_frameBuffer is not null &&
            string.Equals(_frameBufferName, name, StringComparison.Ordinal) &&
            _frameBufferCapacityBytes >= requiredBytes)
        {
            return _frameBuffer;
        }

        _frameBuffer?.Dispose();
        var capacity = Math.Max(requiredBytes, DefaultFrameBufferCapacityBytes);
        _frameBuffer = SharedFrameBuffer.CreateWriter(name, capacity);
        _frameBufferName = name;
        _frameBufferCapacityBytes = capacity;
        return _frameBuffer;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WinUI3DesignHostService));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _dispatcher.Dispose();
        _frameBuffer?.Dispose();
        _frameBuffer = null;
        _renderGate.Dispose();
    }

    /// <summary>
    /// Dedicated STA UI-thread dispatcher backed by WinUI 3 <see cref="DispatcherQueueController"/>,
    /// <see cref="WindowsXamlManager"/>, and an offscreen <see cref="DesktopWindowXamlSource"/> visual root.
    /// Fails gracefully in headless environments where the Windows App SDK runtime is not bootstrapped.
    /// </summary>
    private sealed class WinUI3StaDispatcher : IDisposable
    {
        private const uint WsPopup = 0x80000000;
        private const uint WsExToolWindow = 0x00000080;
        private const uint WsExNoActivate = 0x08000000;

        private readonly object _initLock = new();
        private bool _initialized;
        private bool _bootstrapped;
        private bool _disposed;
        private DispatcherQueueController? _controller;
        private DispatcherQueue? _queue;
        private WindowsXamlManager? _xamlManager;
        private DesktopWindowXamlSource? _xamlSource;
        private Grid? _rootHostGrid;
        private nint _hostHwnd;
        private Exception? _bootstrapError;

        public Grid? RootHostGrid => _rootHostGrid;

        public async Task<T> InvokeAsync<T>(Func<Task<T>> action, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            EnsureInitialized();

            if (_bootstrapError is not null || _queue is null)
            {
                throw new InvalidOperationException(
                    $"WinUI 3 STA DispatcherQueue is unavailable: {_bootstrapError?.Message ?? "runtime not bootstrapped."}",
                    _bootstrapError);
            }

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancelReg = ct.Register(() => tcs.TrySetCanceled(ct));

            var enqueued = _queue.TryEnqueue(async () =>
            {
                if (ct.IsCancellationRequested)
                {
                    tcs.TrySetCanceled(ct);
                    return;
                }

                try
                {
                    var result = await action();
                    tcs.TrySetResult(result);
                }
                catch (OperationCanceledException oce)
                {
                    tcs.TrySetCanceled(oce.CancellationToken);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });

            if (!enqueued)
            {
                throw new InvalidOperationException("Failed to enqueue render work onto the WinUI 3 DispatcherQueue.");
            }

            return await tcs.Task.ConfigureAwait(false);
        }

        private void EnsureInitialized()
        {
            if (_initialized)
            {
                return;
            }

            lock (_initLock)
            {
                if (_initialized)
                {
                    return;
                }

                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(WinUI3StaDispatcher));
                }

                try
                {
                    if (!Bootstrap.TryInitialize(0x00010006, string.Empty, new PackageVersion(), Bootstrap.InitializeOptions.None, out var hr))
                    {
                        _bootstrapError = new COMException(
                            $"Windows App SDK 1.6 runtime is not available (HRESULT: 0x{hr:X8}).",
                            hr);
                        return;
                    }

                    _bootstrapped = true;
                    _controller = DispatcherQueueController.CreateOnDedicatedThread();
                    _queue = _controller.DispatcherQueue;

                    InitializeXamlRuntimeOnStaThread(_queue);
                }
                catch (Exception ex)
                {
                    _bootstrapError = ex;
                }
                finally
                {
                    _initialized = true;
                }
            }
        }

        private void InitializeXamlRuntimeOnStaThread(DispatcherQueue queue)
        {
            using var ready = new ManualResetEventSlim(false);
            Exception? staInitError = null;

            var enqueued = queue.TryEnqueue(() =>
            {
                try
                {
                    _xamlManager = WindowsXamlManager.InitializeForCurrentThread();

                    _hostHwnd = CreateWindowExW(
                        WsExToolWindow | WsExNoActivate,
                        "STATIC",
                        "XamlDesignerOffscreenHost",
                        WsPopup,
                        -32000,
                        -32000,
                        1,
                        1,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        IntPtr.Zero);

                    if (_hostHwnd == IntPtr.Zero)
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create offscreen Win32 host window for WinUI 3 DesktopWindowXamlSource.");
                    }

                    var windowId = Win32Interop.GetWindowIdFromWindow(_hostHwnd);
                    _xamlSource = new DesktopWindowXamlSource();
                    _xamlSource.Initialize(windowId);

                    var rootGrid = new Grid();
                    rootGrid.Resources.MergedDictionaries.Add(new XamlControlsResources());
                    _xamlSource.Content = rootGrid;
                    _rootHostGrid = rootGrid;
                }
                catch (Exception ex)
                {
                    staInitError = ex;
                    CleanupXamlRuntimeOnStaThread();
                }
                finally
                {
                    ready.Set();
                }
            });

            if (!enqueued)
            {
                throw new InvalidOperationException("Failed to enqueue WinUI 3 XAML runtime initialization onto the STA DispatcherQueue.");
            }

            if (!ready.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("Timed out waiting for WinUI 3 XAML runtime initialization on the STA thread.");
            }

            if (staInitError is not null)
            {
                throw staInitError;
            }
        }

        private void CleanupXamlRuntimeOnStaThread()
        {
            try
            {
                if (_rootHostGrid is not null)
                {
                    _rootHostGrid.Children.Clear();
                    _rootHostGrid = null;
                }
            }
            catch (Exception)
            {
                _rootHostGrid = null;
            }

            try
            {
                _xamlSource?.Dispose();
            }
            catch (Exception)
            {
                // Ignore teardown failures during host shutdown.
            }
            finally
            {
                _xamlSource = null;
            }

            try
            {
                _xamlManager?.Dispose();
            }
            catch (Exception)
            {
                // Ignore teardown failures during host shutdown.
            }
            finally
            {
                _xamlManager = null;
            }

            if (_hostHwnd != IntPtr.Zero)
            {
                try
                {
                    DestroyWindow(_hostHwnd);
                }
                catch (Exception)
                {
                    // Ignore Win32 window destroy failures during host shutdown.
                }
                finally
                {
                    _hostHwnd = IntPtr.Zero;
                }
            }
        }

        public void Dispose()
        {
            DispatcherQueueController? controller;
            DispatcherQueue? queue;
            bool shouldShutdownBootstrap;
            lock (_initLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                controller = _controller;
                queue = _queue;
                _controller = null;
                _queue = null;
                shouldShutdownBootstrap = _bootstrapped;
                _bootstrapped = false;
            }

            if (queue is not null)
            {
                try
                {
                    using var cleanedUp = new ManualResetEventSlim(false);
                    if (queue.TryEnqueue(() =>
                    {
                        try
                        {
                            CleanupXamlRuntimeOnStaThread();
                        }
                        finally
                        {
                            cleanedUp.Set();
                        }
                    }))
                    {
                        cleanedUp.Wait(TimeSpan.FromSeconds(2));
                    }
                }
                catch (Exception)
                {
                    // Ignore STA teardown failures during host shutdown.
                }
            }

            if (controller is not null)
            {
                try
                {
                    controller.ShutdownQueueAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
                }
                catch (Exception)
                {
                    // Ignore shutdown failures during host teardown.
                }
            }

            if (shouldShutdownBootstrap)
            {
                try
                {
                    Bootstrap.Shutdown();
                }
                catch (Exception)
                {
                    // Ignore bootstrap shutdown failures during host teardown.
                }
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern nint CreateWindowExW(
            uint dwExStyle,
            string lpClassName,
            string lpWindowName,
            uint dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            nint hWndParent,
            nint hMenu,
            nint hInstance,
            nint lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(nint hWnd);
    }
}
