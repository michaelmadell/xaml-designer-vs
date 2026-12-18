using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Contracts.Geometry;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Core.Xaml;
using XamlDesigner.Protocol.Rpc;

namespace XamlDesigner.Core.Session;

/// <summary>
/// Immutable snapshot of a render request outcome, retaining the last valid frame when a subsequent render fails.
/// </summary>
public sealed record DesignRenderSnapshot(
    RenderResult LatestResult,
    RenderResult? LastGoodResult,
    bool IsStale,
    bool IsUnbuiltFallback,
    string? FrameBufferName = null);

/// <summary>
/// Manages lazy per-project out-of-process DesignHost lifecycle, render debouncing,
/// last-good frame retention, bounded crash auto-restart, and build-triggered recycling.
/// </summary>
public sealed class DesignHostSessionManager : IAsyncDisposable
{
    public const int MaxConsecutiveCrashes = 3;
    public const long DefaultFrameBufferCapacityBytes = 35L * 1024 * 1024;
    private const int FrameHeaderSizeBytes = 32;

    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(2);

    private readonly IXamlFrameworkProvider _provider;
    private readonly ProjectContext _projectContext;
    private readonly IDesignHostProcessLauncher _launcher;
    private readonly int _debounceMs;
    private readonly object _requestLock = new();
    private readonly SemaphoreSlim _hostGate = new(1, 1);

    private CancellationTokenSource? _activeRequestCts;
    private IDesignHostProcess? _currentHost;
    private string _currentSessionToken = string.Empty;
    private string _currentFrameBufferName = string.Empty;
    private int _frameBufferVersion;
    private long _currentFrameBufferCapacityBytes;
    private bool _isUnbuiltFallback;
    private int _consecutiveCrashes;
    private RenderResult? _lastGoodResult;
    private bool _disposed;

    public DesignHostSessionManager(
        IXamlFrameworkProvider provider,
        ProjectContext projectContext,
        IDesignHostProcessLauncher launcher,
        int debounceMs = 150)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _projectContext = projectContext ?? throw new ArgumentNullException(nameof(projectContext));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));

        if (debounceMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(debounceMs), debounceMs, "Debounce delay must be non-negative.");
        }

        _debounceMs = debounceMs;
    }

    /// <summary>
    /// Debounces rapid XAML edits, cancels superseded requests, rewrites XAML for design-host rendering,
    /// lazily spawns/recovers the host process, and returns a snapshot retaining any last-good frame.
    /// </summary>
    public async Task<DesignRenderSnapshot> RequestRenderAsync(
        string xaml,
        double width,
        double height,
        double dpiScale,
        string theme,
        CancellationToken ct)
    {
        if (xaml is null)
        {
            throw new ArgumentNullException(nameof(xaml));
        }

        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "Viewport width must be a positive finite number.");
        }

        if (double.IsNaN(height) || double.IsInfinity(height) || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "Viewport height must be a positive finite number.");
        }

        if (double.IsNaN(dpiScale) || double.IsInfinity(dpiScale) || dpiScale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dpiScale), dpiScale, "DPI scale must be a positive finite number.");
        }

        if (string.IsNullOrWhiteSpace(theme))
        {
            throw new ArgumentException("Theme must not be empty.", nameof(theme));
        }

        ct.ThrowIfCancellationRequested();

        var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_requestLock)
        {
            ThrowIfDisposed();
            var previous = _activeRequestCts;
            _activeRequestCts = requestCts;
            previous?.Cancel();
        }

        try
        {
            var token = requestCts.Token;
            if (_debounceMs > 0)
            {
                await Task.Delay(_debounceMs, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();

            var parsedModel = XamlSourceParser.Parse(xaml);
            var effectiveWidth = parsedModel.DesignWidth is > 0 ? parsedModel.DesignWidth.Value : width;
            var effectiveHeight = parsedModel.DesignHeight is > 0 ? parsedModel.DesignHeight.Value : height;

            var rewritten = DesignXamlRewriter.RewriteForHost(xaml);
            var hasSyntaxErrors = HasErrorDiagnostic(rewritten.Diagnostics) || string.IsNullOrWhiteSpace(rewritten.HostXaml);

            await _hostGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ThrowIfDisposed();
                token.ThrowIfCancellationRequested();

                if (hasSyntaxErrors)
                {
                    var syntaxDiagnostics = rewritten.Diagnostics.Count > 0
                        ? rewritten.Diagnostics
                        : new[] { new DesignDiagnostic(DiagnosticSeverity.Error, "XAML document is empty.", 1, 1) };
                    return CreateFailureSnapshot(RenderResult.Failure(syntaxDiagnostics));
                }

                return await RenderWithRecoveryAsync(
                        rewritten.HostXaml,
                        rewritten.DesignIdToSpan,
                        effectiveWidth,
                        effectiveHeight,
                        dpiScale,
                        theme,
                        token)
                    .ConfigureAwait(false);
            }
            finally
            {
                _hostGate.Release();
            }
        }
        finally
        {
            lock (_requestLock)
            {
                if (ReferenceEquals(_activeRequestCts, requestCts))
                {
                    _activeRequestCts = null;
                }
            }

            requestCts.Dispose();
        }
    }

    /// <summary>
    /// Cleanly recycles the active design host process after a project build and resets the consecutive crash counter.
    /// </summary>
    public async Task NotifyProjectBuiltAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        await _hostGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await DisposeCurrentHostAsync(sendShutdown: true, ct).ConfigureAwait(false);
            _consecutiveCrashes = 0;
        }
        finally
        {
            _hostGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_requestLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _activeRequestCts?.Cancel();
        }

        await _hostGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisposeCurrentHostAsync(sendShutdown: true, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _hostGate.Release();
            _hostGate.Dispose();
        }
    }

    private async Task<DesignRenderSnapshot> RenderWithRecoveryAsync(
        string hostXaml,
        IReadOnlyDictionary<string, TextSpan> designIdToSpan,
        double width,
        double height,
        double dpiScale,
        string theme,
        CancellationToken ct)
    {
        if (_consecutiveCrashes >= MaxConsecutiveCrashes)
        {
            return CreateCrashLimitSnapshot();
        }

        while (_consecutiveCrashes < MaxConsecutiveCrashes)
        {
            ct.ThrowIfCancellationRequested();

            if (_currentHost is not null && _currentHost.HasExited)
            {
                await DisposeCurrentHostAsync(sendShutdown: false, ct).ConfigureAwait(false);
                _consecutiveCrashes++;
                if (_consecutiveCrashes >= MaxConsecutiveCrashes)
                {
                    return CreateCrashLimitSnapshot();
                }
            }

            try
            {
                if (_currentHost is null)
                {
                    await LaunchAndInitializeHostAsync(ct).ConfigureAwait(false);
                }

                EnsureFrameBufferCapacity(width, height, dpiScale);

                var request = new RenderXamlRequest(
                    hostXaml,
                    width,
                    height,
                    dpiScale,
                    theme,
                    _currentFrameBufferName);

                var result = await _currentHost!.Rpc.RenderXamlAsync(request, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                if (result is null)
                {
                    result = RenderResult.Failure(new[]
                    {
                        new DesignDiagnostic(DiagnosticSeverity.Error, "Design host returned a null render result.", 0, 0)
                    });
                }

                _consecutiveCrashes = 0;

                if (result.Success)
                {
                    if (result.RootNode is not null)
                    {
                        var hydratedRoot = HydrateVisualNodeSpans(result.RootNode, designIdToSpan);
                        result = new RenderResult(
                            success: result.Success,
                            frameSequence: result.FrameSequence,
                            pixelWidth: result.PixelWidth,
                            pixelHeight: result.PixelHeight,
                            dpiScale: result.DpiScale,
                            rootNode: hydratedRoot,
                            diagnostics: result.Diagnostics);
                    }

                    _lastGoodResult = result;
                    return new DesignRenderSnapshot(
                        LatestResult: result,
                        LastGoodResult: result,
                        IsStale: false,
                        IsUnbuiltFallback: _isUnbuiltFallback,
                        FrameBufferName: string.IsNullOrEmpty(_currentFrameBufferName) ? null : _currentFrameBufferName);
                }

                return CreateFailureSnapshot(result);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                await DisposeCurrentHostAsync(sendShutdown: false, CancellationToken.None).ConfigureAwait(false);
                _consecutiveCrashes++;

                if (_consecutiveCrashes >= MaxConsecutiveCrashes)
                {
                    return CreateCrashLimitSnapshot(ex.Message);
                }
            }
        }

        return CreateCrashLimitSnapshot();
    }

    private async Task LaunchAndInitializeHostAsync(CancellationToken ct)
    {
        var token = Guid.NewGuid().ToString("N");
        var pipeName = $"xd-pipe-{token}";
        var mmfName = $"xd-mmf-{token}";

        var spec = _provider.GetHostLaunchSpec(_projectContext, pipeName, mmfName);
        var host = await _launcher.LaunchAsync(spec, pipeName, ct).ConfigureAwait(false);

        try
        {
            var initRequest = CreateHostInitRequest();
            await host.Rpc.InitializeAsync(initRequest, ct).ConfigureAwait(false);
        }
        catch
        {
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _currentHost = host;
        _currentSessionToken = token;
        _frameBufferVersion = 0;
        _currentFrameBufferName = mmfName;
        _currentFrameBufferCapacityBytes = DefaultFrameBufferCapacityBytes;
        _isUnbuiltFallback = spec.IsUnbuiltFallback;
    }

    private void EnsureFrameBufferCapacity(double width, double height, double dpiScale)
    {
        var pixelWidth = Math.Max(1, (int)Math.Ceiling(width * dpiScale));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(height * dpiScale));
        var requiredBytes = checked((long)pixelWidth * pixelHeight * 4) + FrameHeaderSizeBytes;

        if (requiredBytes > _currentFrameBufferCapacityBytes)
        {
            _frameBufferVersion++;
            _currentFrameBufferName = $"xd-mmf-{_currentSessionToken}-v{_frameBufferVersion}";
            _currentFrameBufferCapacityBytes = requiredBytes;
        }
    }

    private static VisualNodeInfo HydrateVisualNodeSpans(
        VisualNodeInfo node,
        IReadOnlyDictionary<string, TextSpan> designIdToSpan)
    {
        var span = designIdToSpan.TryGetValue(node.DesignId, out var mappedSpan)
            ? mappedSpan
            : node.XamlSpan;

        IReadOnlyList<VisualNodeInfo> hydratedChildren;
        if (node.Children.Count == 0)
        {
            hydratedChildren = node.Children;
        }
        else
        {
            var children = new VisualNodeInfo[node.Children.Count];
            for (var i = 0; i < node.Children.Count; i++)
            {
                children[i] = HydrateVisualNodeSpans(node.Children[i], designIdToSpan);
            }

            hydratedChildren = children;
        }

        return new VisualNodeInfo(
            node.DesignId,
            node.ElementType,
            node.Name,
            span,
            node.Bounds,
            node.ContainerKind,
            hydratedChildren);
    }

    private HostInitRequest CreateHostInitRequest()
    {
        var projectDir = _projectContext.ProjectDirectory;
        string? appXamlPath = null;
        if (!string.IsNullOrWhiteSpace(projectDir))
        {
            var candidate = Path.Combine(projectDir, "App.xaml");
            if (File.Exists(candidate))
            {
                appXamlPath = candidate;
            }
        }

        string? priPath = null;
        string? depsJsonPath = null;
        if (!string.IsNullOrWhiteSpace(_projectContext.OutputAssemblyPath))
        {
            priPath = TryDiscoverPriFile(_projectContext.OutputAssemblyPath);

            var candidateDeps = Path.ChangeExtension(_projectContext.OutputAssemblyPath, ".deps.json");
            if (!string.IsNullOrWhiteSpace(candidateDeps) && File.Exists(candidateDeps))
            {
                depsJsonPath = candidateDeps;
            }
        }

        return new HostInitRequest(
            projectDir,
            appXamlPath,
            priPath,
            depsJsonPath);
    }

    private async Task DisposeCurrentHostAsync(bool sendShutdown, CancellationToken ct)
    {
        var host = _currentHost;
        if (host is null)
        {
            return;
        }

        _currentHost = null;
        _currentSessionToken = string.Empty;
        _currentFrameBufferName = string.Empty;
        _frameBufferVersion = 0;
        _currentFrameBufferCapacityBytes = 0;

        if (sendShutdown && !host.HasExited)
        {
            try
            {
                using var shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                shutdownCts.CancelAfter(ShutdownTimeout);
                await host.Rpc.ShutdownAsync(shutdownCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort graceful shutdown before disposing the host process.
            }
        }

        try
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Ignore disposal failures during cleanup.
        }
    }

    private DesignRenderSnapshot CreateCrashLimitSnapshot(string? detail = null)
    {
        var message = string.IsNullOrWhiteSpace(detail)
            ? $"Design host crashed {MaxConsecutiveCrashes} consecutive times and will not be restarted until the project is rebuilt."
            : $"Design host crashed {MaxConsecutiveCrashes} consecutive times ({detail}) and will not be restarted until the project is rebuilt.";

        var failure = RenderResult.Failure(new[]
        {
            new DesignDiagnostic(DiagnosticSeverity.Error, message, 0, 0)
        });

        return CreateFailureSnapshot(failure);
    }

    private DesignRenderSnapshot CreateFailureSnapshot(RenderResult failureResult) =>
        new(
            LatestResult: failureResult,
            LastGoodResult: _lastGoodResult,
            IsStale: _lastGoodResult is not null,
            IsUnbuiltFallback: _isUnbuiltFallback,
            FrameBufferName: string.IsNullOrEmpty(_currentFrameBufferName) ? null : _currentFrameBufferName);

    private static bool HasErrorDiagnostic(IReadOnlyList<DesignDiagnostic> diagnostics)
    {
        for (var i = 0; i < diagnostics.Count; i++)
        {
            if (diagnostics[i].Severity == DiagnosticSeverity.Error)
            {
                return true;
            }
        }

        return false;
    }

    private static string? TryDiscoverPriFile(string outputAssemblyPath)
    {
        var outputDir = Path.GetDirectoryName(outputAssemblyPath);
        if (string.IsNullOrWhiteSpace(outputDir) || !Directory.Exists(outputDir))
        {
            return null;
        }

        var resourcesPri = Path.Combine(outputDir, "resources.pri");
        if (File.Exists(resourcesPri))
        {
            return resourcesPri;
        }

        var assemblyName = Path.GetFileNameWithoutExtension(outputAssemblyPath);
        if (!string.IsNullOrWhiteSpace(assemblyName))
        {
            var assemblyPri = Path.Combine(outputDir, assemblyName + ".pri");
            if (File.Exists(assemblyPri))
            {
                return assemblyPri;
            }
        }

        var priFiles = Directory.GetFiles(outputDir, "*.pri");
        if (priFiles.Length > 0)
        {
            Array.Sort(priFiles, StringComparer.OrdinalIgnoreCase);
            return priFiles[0];
        }

        return null;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(DesignHostSessionManager));
        }
    }
}
