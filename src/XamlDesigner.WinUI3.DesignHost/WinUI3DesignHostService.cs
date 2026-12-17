using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Protocol.Rpc;
using XamlDesigner.Protocol.Transport;

namespace XamlDesigner.WinUI3.DesignHost;

/// <summary>
/// Out-of-process WinUI 3 design-host JSON-RPC service implementing <see cref="IDesignHostRpc"/>.
/// All XAML parsing, App.xaml resource loading, and rendering failures are caught and returned as
/// structured <see cref="DesignDiagnostic"/> entries so the host process remains alive for subsequent renders.
/// </summary>
public sealed class WinUI3DesignHostService : IDesignHostRpc, IDisposable
{
    private const string WinUI3FrameworkId = "winui3";
    private const string WinUI3XmlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const int DefaultFrameBufferCapacityBytes = 4096 * 2160 * 4;

    private static readonly Regex LinePositionRegex = new(
        @"(?:Line|line)\s*[:=]?\s*(?<line>\d+)\s*[,;]?\s*(?:Position|position|Column|column|Col|col)\s*[:=]?\s*(?<col>\d+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _defaultMmfName;
    private readonly Action? _onShutdownRequested;
    private readonly SemaphoreSlim _renderGate = new(1, 1);

    private string _projectDirectory;
    private string? _appXamlPath;
    private string? _priPath;
    private string? _depsJsonPath;
    private string? _appResourcesXaml;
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
            var frameBufferName = string.IsNullOrWhiteSpace(request.FrameBufferName)
                ? _defaultMmfName
                : request.FrameBufferName;

            var pixelWidth = Math.Max(1, (int)Math.Round(request.ViewportWidth * dpiScale));
            var pixelHeight = Math.Max(1, (int)Math.Round(request.ViewportHeight * dpiScale));

            UIElement rootElement;
            try
            {
                var parsed = XamlReader.Load(request.HostXaml);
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

                ApplyAppResourcesIfAvailable(hostContainer, diagnostics);
                ApplyTheme(hostContainer, request.Theme);

                hostContainer.Children.Add(rootElement);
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
            catch (Exception ex)
            {
                diagnostics.Add(ExtractDiagnosticFromException(ex));
                return RenderResult.Failure(diagnostics);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return RenderResult.Failure(new[] { ExtractDiagnosticFromException(ex) });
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
        if (effective is System.Xml.XmlException xmlEx)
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

    private static string? TryExtractAppResourcesXaml(string? appXamlPath, List<DesignDiagnostic> diagnostics)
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
            var appResourcesElement = document.Root?
                .Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "Application.Resources", StringComparison.Ordinal));

            if (appResourcesElement is null)
            {
                return null;
            }

            var resourceDictionaryElement = appResourcesElement
                .Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "ResourceDictionary", StringComparison.Ordinal));

            if (resourceDictionaryElement is not null)
            {
                return resourceDictionaryElement.ToString(SaveOptions.DisableFormatting);
            }

            if (appResourcesElement.HasElements)
            {
                XNamespace presentationNs = WinUI3XmlNamespace;
                var wrapped = new XElement(presentationNs + "ResourceDictionary", appResourcesElement.Elements());
                return wrapped.ToString(SaveOptions.DisableFormatting);
            }

            return null;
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

    private void ApplyAppResourcesIfAvailable(FrameworkElement hostContainer, List<DesignDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(_appResourcesXaml))
        {
            return;
        }

        try
        {
            if (XamlReader.Load(_appResourcesXaml) is ResourceDictionary appDictionary)
            {
                hostContainer.Resources.MergedDictionaries.Add(appDictionary);
            }
        }
        catch (Exception ex)
        {
            var diagnostic = ExtractDiagnosticFromException(ex);
            diagnostics.Add(new DesignDiagnostic(
                DiagnosticSeverity.Warning,
                $"Failed to apply App.xaml resources: {diagnostic.Message}",
                diagnostic.Line,
                diagnostic.Column));
        }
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
        _frameBuffer?.Dispose();
        _frameBuffer = null;
        _renderGate.Dispose();
    }
}
