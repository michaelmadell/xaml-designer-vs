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

            var root = new VisualNodeInfo(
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
