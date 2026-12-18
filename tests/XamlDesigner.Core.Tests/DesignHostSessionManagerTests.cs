using System.IO;
using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Contracts.Geometry;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Core.Session;
using XamlDesigner.Protocol.Rpc;
using Xunit;

namespace XamlDesigner.Core.Tests;

public sealed class DesignHostSessionManagerTests
{
    [Fact]
    public async Task RequestRenderAsync_RetainsLastGoodFrameWhenSubsequentRenderFails()
    {
        var launcher = new FakeHostLauncher();
        await using var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 10);

        var ok = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.True(ok.LatestResult.Success);
        Assert.False(ok.IsStale);

        launcher.NextRenderFails = true;
        var failed = await manager.RequestRenderAsync("<Page><Broken /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.False(failed.LatestResult.Success);
        Assert.True(failed.IsStale);
        Assert.Equal(ok.LatestResult.FrameSequence, failed.LastGoodResult!.FrameSequence);
    }

    [Fact]
    public async Task RequestRenderAsync_AutoRestartsHostAfterCrashAndRespectsBuildRecycle()
    {
        // Review Focus #4
        var launcher = new FakeHostLauncher();
        await using var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 10);

        await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.Equal(1, launcher.LaunchCount);

        launcher.SimulateHostCrash();
        var recovered = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.True(recovered.LatestResult.Success);
        Assert.Equal(2, launcher.LaunchCount);

        await manager.NotifyProjectBuiltAsync(CancellationToken.None);
        await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.Equal(3, launcher.LaunchCount);
    }

    [Fact]
    public async Task RequestRenderAsync_StopsAfterThreeConsecutiveCrashesAndRecoversAfterBuild()
    {
        var launcher = new FakeHostLauncher();
        await using var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 10);

        var ok = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.True(ok.LatestResult.Success);
        Assert.Equal(1, launcher.LaunchCount);

        launcher.CrashOnRender = true;
        launcher.SimulateHostCrash();

        var crashed = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.False(crashed.LatestResult.Success);
        Assert.True(crashed.IsStale);
        Assert.Equal(ok.LatestResult.FrameSequence, crashed.LastGoodResult!.FrameSequence);
        Assert.Contains(crashed.LatestResult.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.IndexOf("crash", StringComparison.OrdinalIgnoreCase) >= 0);

        var launchCountAfterLimit = launcher.LaunchCount;
        Assert.Equal(3, launchCountAfterLimit);

        // Subsequent render before a rebuild must not spin-loop launching hosts.
        var stillBlocked = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.False(stillBlocked.LatestResult.Success);
        Assert.Equal(launchCountAfterLimit, launcher.LaunchCount);

        // Rebuilding resets the crash counter and allows recovery.
        launcher.CrashOnRender = false;
        await manager.NotifyProjectBuiltAsync(CancellationToken.None);
        var recovered = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.True(recovered.LatestResult.Success);
        Assert.False(recovered.IsStale);
        Assert.Equal(4, launcher.LaunchCount);
    }

    [Fact]
    public async Task RequestRenderAsync_DebouncesRapidEditsAndCancelsSupersededRender()
    {
        var launcher = new FakeHostLauncher();
        await using var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 80);

        var supersededTask = manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        var latestTask = manager.RequestRenderAsync("<Page><Button Content=\"OK\" /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => supersededTask);
        var latest = await latestTask;

        Assert.True(latest.LatestResult.Success);
        Assert.Equal(1, launcher.RenderCount);
        Assert.NotNull(launcher.LastRenderRequest);
        Assert.Contains("Button", launcher.LastRenderRequest!.HostXaml);
        Assert.Contains("__xd:", launcher.LastRenderRequest.HostXaml);
    }

    [Fact]
    public async Task RequestRenderAsync_LazilyLaunchesHostAndPropagatesUnbuiltFallback()
    {
        var provider = new FakeProvider { IsUnbuiltFallback = true };
        var launcher = new FakeHostLauncher();
        await using var manager = new DesignHostSessionManager(provider, TestProjectContext(), launcher, debounceMs: 10);

        Assert.Equal(0, launcher.LaunchCount);

        var first = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.True(first.LatestResult.Success);
        Assert.True(first.IsUnbuiltFallback);
        Assert.Equal(1, launcher.LaunchCount);

        var second = await manager.RequestRenderAsync("<Page><StackPanel /></Page>", 800, 600, 1.0, "Light", CancellationToken.None);
        Assert.True(second.LatestResult.Success);
        Assert.Equal(1, launcher.LaunchCount);
        Assert.Equal(2, launcher.RenderCount);

        provider.IsUnbuiltFallback = false;
        await manager.NotifyProjectBuiltAsync(CancellationToken.None);

        var third = await manager.RequestRenderAsync("<Page><StackPanel /></Page>", 800, 600, 1.0, "Light", CancellationToken.None);
        Assert.True(third.LatestResult.Success);
        Assert.False(third.IsUnbuiltFallback);
        Assert.Equal(2, launcher.LaunchCount);
    }

    [Fact]
    public async Task RequestRenderAsync_SyntaxErrorShortCircuitsAndRetainsLastGoodFrame()
    {
        var launcher = new FakeHostLauncher();
        await using var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 10);

        var ok = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.True(ok.LatestResult.Success);
        Assert.Equal(1, launcher.RenderCount);

        var syntaxError = await manager.RequestRenderAsync("<Page><Unclosed", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.False(syntaxError.LatestResult.Success);
        Assert.True(syntaxError.IsStale);
        Assert.NotEmpty(syntaxError.LatestResult.Diagnostics);
        Assert.Equal(ok.LatestResult.FrameSequence, syntaxError.LastGoodResult!.FrameSequence);
        Assert.Equal(1, launcher.RenderCount);
    }

    [Fact]
    public async Task DisposeAsync_ShutsDownHostAndRejectsSubsequentRenders()
    {
        var launcher = new FakeHostLauncher();
        var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 10);

        await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        var host = launcher.CurrentHost!;

        await manager.DisposeAsync();

        Assert.True(host.ShutdownCalled);
        Assert.True(host.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None));
    }

    [Fact]
    public async Task RequestRenderAsync_CancellingInFlightRenderDoesNotRestartHost()
    {
        var launcher = new FakeHostLauncher { RenderDelayMs = 120 };
        await using var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 0);

        using var cts = new CancellationTokenSource(30);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", cts.Token));

        launcher.RenderDelayMs = 0;
        var next = await manager.RequestRenderAsync("<Page><Button /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
        Assert.True(next.LatestResult.Success);
        Assert.Equal(1, launcher.LaunchCount);
    }

    [Fact]
    public async Task RequestRenderAsync_PopulatesFrameBufferNameMatchingHostRequest()
    {
        var launcher = new FakeHostLauncher();
        var provider = new FakeProvider();
        await using var manager = new DesignHostSessionManager(provider, TestProjectContext(), launcher, debounceMs: 0);

        var snapshot = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Light", CancellationToken.None);

        Assert.True(snapshot.LatestResult.Success);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.FrameBufferName));
        Assert.Equal(launcher.LastRenderRequest?.FrameBufferName, snapshot.FrameBufferName);
    }

    [Fact]
    public async Task RequestRenderAsync_RotatesVersionedFrameBufferNameWhenViewportGrows()
    {
        var launcher = new FakeHostLauncher();
        await using var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 0);

        var initial = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Light", CancellationToken.None);
        Assert.True(initial.LatestResult.Success);
        Assert.False(string.IsNullOrWhiteSpace(initial.FrameBufferName));
        Assert.DoesNotContain("-v", initial.FrameBufferName!, StringComparison.Ordinal);

        // 4096 * 2500 * 4 + 32 = 40,960,032 bytes (> 35 MiB default capacity)
        var grownOnce = await manager.RequestRenderAsync("<Page><Grid /></Page>", 4096, 2500, 1.0, "Light", CancellationToken.None);
        Assert.True(grownOnce.LatestResult.Success);
        Assert.Equal($"{initial.FrameBufferName}-v1", grownOnce.FrameBufferName);
        Assert.Equal(grownOnce.FrameBufferName, launcher.LastRenderRequest?.FrameBufferName);

        // 5000 * 3000 * 4 + 32 = 60,000,032 bytes (> previous 40,960,032 capacity)
        var grownTwice = await manager.RequestRenderAsync("<Page><Grid /></Page>", 5000, 3000, 1.0, "Light", CancellationToken.None);
        Assert.True(grownTwice.LatestResult.Success);
        Assert.Equal($"{initial.FrameBufferName}-v2", grownTwice.FrameBufferName);
        Assert.Equal(grownTwice.FrameBufferName, launcher.LastRenderRequest?.FrameBufferName);

        // Shrinking back within current capacity keeps the active versioned segment.
        var shrunk = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Light", CancellationToken.None);
        Assert.True(shrunk.LatestResult.Success);
        Assert.Equal(grownTwice.FrameBufferName, shrunk.FrameBufferName);
    }

    [Fact]
    public async Task RequestRenderAsync_HonorsDesignWidthAndDesignHeightOverrides()
    {
        var launcher = new FakeHostLauncher();
        await using var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 0);

        const string xamlWithDesignDims =
            "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\" " +
            "d:DesignWidth=\"1280\" d:DesignHeight=\"720\"><Grid /></Page>";

        var snapshot = await manager.RequestRenderAsync(xamlWithDesignDims, 800, 600, 1.0, "Light", CancellationToken.None);

        Assert.True(snapshot.LatestResult.Success);
        Assert.NotNull(launcher.LastRenderRequest);
        Assert.Equal(1280, launcher.LastRenderRequest!.ViewportWidth);
        Assert.Equal(720, launcher.LastRenderRequest.ViewportHeight);

        const string xamlWithWidthOnly =
            "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            "xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\" " +
            "d:DesignWidth=\"1024\"><Grid /></Page>";

        var partial = await manager.RequestRenderAsync(xamlWithWidthOnly, 800, 600, 1.0, "Light", CancellationToken.None);

        Assert.True(partial.LatestResult.Success);
        Assert.Equal(1024, launcher.LastRenderRequest!.ViewportWidth);
        Assert.Equal(600, launcher.LastRenderRequest.ViewportHeight);
    }

    [Fact]
    public async Task RequestRenderAsync_HydratesVisualNodeInfoXamlSpansRecursively()
    {
        var fallbackSpan = new TextSpan(99, 5);
        var launcher = new FakeHostLauncher
        {
            CustomRootNodeFactory = request => new VisualNodeInfo(
                "0",
                "Page",
                null,
                new TextSpan(0, 0),
                new DesignRect(0, 0, request.ViewportWidth, request.ViewportHeight),
                LayoutContainerKind.SingleContent,
                new[]
                {
                    new VisualNodeInfo(
                        "0.0",
                        "Grid",
                        "RootGrid",
                        new TextSpan(0, 0),
                        new DesignRect(0, 0, 400, 300),
                        LayoutContainerKind.Grid,
                        new[]
                        {
                            new VisualNodeInfo(
                                "0.0.0",
                                "Button",
                                "OkBtn",
                                new TextSpan(0, 0),
                                new DesignRect(10, 10, 80, 32),
                                LayoutContainerKind.SingleContent,
                                Array.Empty<VisualNodeInfo>()),
                            new VisualNodeInfo(
                                "unmapped-node",
                                "Border",
                                null,
                                fallbackSpan,
                                new DesignRect(0, 0, 10, 10),
                                LayoutContainerKind.SingleContent,
                                Array.Empty<VisualNodeInfo>())
                        })
                })
        };

        await using var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 0);

        const string xaml = "<Page><Grid x:Name=\"RootGrid\"><Button x:Name=\"OkBtn\" Content=\"Go\" /></Grid></Page>";
        var snapshot = await manager.RequestRenderAsync(xaml, 800, 600, 1.0, "Light", CancellationToken.None);

        Assert.True(snapshot.LatestResult.Success);
        var root = snapshot.LatestResult.RootNode;
        Assert.NotNull(root);
        Assert.Equal(xaml, xaml.Substring(root!.XamlSpan.Start, root.XamlSpan.Length));

        var grid = Assert.Single(root.Children);
        Assert.Equal("<Grid x:Name=\"RootGrid\"><Button x:Name=\"OkBtn\" Content=\"Go\" /></Grid>", xaml.Substring(grid.XamlSpan.Start, grid.XamlSpan.Length));

        Assert.Equal(2, grid.Children.Count);
        var button = grid.Children[0];
        Assert.Equal("<Button x:Name=\"OkBtn\" Content=\"Go\" />", xaml.Substring(button.XamlSpan.Start, button.XamlSpan.Length));

        var unmapped = grid.Children[1];
        Assert.Equal(fallbackSpan, unmapped.XamlSpan);
    }

    private static ProjectContext TestProjectContext() =>
        new(
            projectPath: @"C:\temp\App\App.csproj",
            projectDirectory: @"C:\temp\App",
            targetFramework: "net8.0-windows10.0.19041.0",
            outputAssemblyPath: @"C:\temp\App\bin\Debug\App.dll",
            isPackaged: false,
            useWinUI: true,
            packageReferences: new[] { "Microsoft.WindowsAppSDK" },
            language: "C#");

    private sealed class FakeProvider : IXamlFrameworkProvider
    {
        public bool IsUnbuiltFallback { get; set; }

        public string FrameworkId => "fake";
        public string DisplayName => "Fake";
        public string DefaultXmlNamespace => "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        public bool CanHandleProject(ProjectContext projectContext) => true;

        public HostLaunchSpec GetHostLaunchSpec(ProjectContext projectContext, string pipeName, string mmfName) =>
            new("FakeHost.exe", $"--pipe {pipeName} --mmf {mmfName}", projectContext.ProjectDirectory, IsUnbuiltFallback);

        public IReadOnlyList<ControlMetadata> GetBuiltInControls() => Array.Empty<ControlMetadata>();
    }

    private sealed class FakeHostLauncher : IDesignHostProcessLauncher
    {
        private long _nextFrameSequence;

        public int LaunchCount { get; private set; }
        public int RenderCount { get; private set; }
        public bool NextRenderFails { get; set; }
        public bool CrashOnRender { get; set; }
        public int RenderDelayMs { get; set; }
        public Func<RenderXamlRequest, VisualNodeInfo>? CustomRootNodeFactory { get; set; }
        public RenderXamlRequest? LastRenderRequest { get; private set; }
        public FakeHostProcess? CurrentHost { get; private set; }

        public Task<IDesignHostProcess> LaunchAsync(HostLaunchSpec spec, string pipeName, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            LaunchCount++;
            var host = new FakeHostProcess(this);
            CurrentHost = host;
            return Task.FromResult<IDesignHostProcess>(host);
        }

        public void SimulateHostCrash()
        {
            CurrentHost?.Crash();
        }

        internal long NextFrameSequence() => Interlocked.Increment(ref _nextFrameSequence);

        internal void RecordRender(RenderXamlRequest request)
        {
            RenderCount++;
            LastRenderRequest = request;
        }
    }

    private sealed class FakeHostProcess : IDesignHostProcess, IDesignHostRpc
    {
        private readonly FakeHostLauncher _owner;

        public FakeHostProcess(FakeHostLauncher owner)
        {
            _owner = owner;
        }

        public IDesignHostRpc Rpc => this;
        public bool HasExited { get; private set; }
        public bool ShutdownCalled { get; private set; }
        public bool Disposed { get; private set; }

        public event EventHandler? Exited;

        public void Crash()
        {
            if (HasExited)
            {
                return;
            }

            HasExited = true;
            Exited?.Invoke(this, EventArgs.Empty);
        }

        public Task<HostCapabilities> InitializeAsync(HostInitRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HostCapabilities("fake", "1.0.0", SupportsAppResources: true));
        }

        public async Task<RenderResult> RenderXamlAsync(RenderXamlRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (_owner.RenderDelayMs > 0)
            {
                await Task.Delay(_owner.RenderDelayMs, ct);
            }

            _owner.RecordRender(request);

            if (_owner.CrashOnRender)
            {
                Crash();
                throw new IOException("Simulated host pipe crash.");
            }

            if (_owner.NextRenderFails)
            {
                _owner.NextRenderFails = false;
                return RenderResult.Failure(new[]
                {
                    new DesignDiagnostic(DiagnosticSeverity.Error, "Simulated XAML render failure.", 1, 1)
                });
            }

            var root = _owner.CustomRootNodeFactory is not null
                ? _owner.CustomRootNodeFactory(request)
                : new VisualNodeInfo(
                    "0",
                    "Grid",
                    null,
                    new TextSpan(0, 10),
                    new DesignRect(0, 0, request.ViewportWidth, request.ViewportHeight),
                    LayoutContainerKind.Grid,
                    Array.Empty<VisualNodeInfo>());

            return new RenderResult(
                success: true,
                frameSequence: _owner.NextFrameSequence(),
                pixelWidth: (int)(request.ViewportWidth * request.DpiScale),
                pixelHeight: (int)(request.ViewportHeight * request.DpiScale),
                dpiScale: request.DpiScale,
                rootNode: root);
        }

        public Task<ControlCatalogResult> DiscoverControlsAsync(CancellationToken ct) =>
            Task.FromResult(new ControlCatalogResult(Array.Empty<ControlMetadata>()));

        public Task ShutdownAsync(CancellationToken ct)
        {
            ShutdownCalled = true;
            HasExited = true;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            HasExited = true;
            return default;
        }
    }
}
