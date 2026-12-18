using System.IO;
using System.Threading;
using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Contracts.Geometry;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Core.Session;
using XamlDesigner.Core.Surface;
using XamlDesigner.Protocol.Rpc;
using XamlDesigner.Protocol.Transport;
using XamlDesigner.Providers.WinUI3;
using XamlDesigner.VsExtension.UI;
using Xunit;

namespace XamlDesigner.VsExtension.Tests;

public sealed class DesignerViewModelTests
{
    [Fact]
    public async Task UpdateXamlAsync_UpdatesDiagnosticsAndSelectionOverlay()
    {
        var warning = new DesignDiagnostic(DiagnosticSeverity.Warning, "Implicit style fallback", 2, 5);
        var buttonNode = new VisualNodeInfo(
            "btn1",
            "Button",
            "SubmitButton",
            new TextSpan(20, 30),
            new DesignRect(10, 20, 120, 40),
            LayoutContainerKind.None);
        var rootNode = new VisualNodeInfo(
            "root",
            "Grid",
            null,
            new TextSpan(0, 80),
            new DesignRect(0, 0, 800, 600),
            LayoutContainerKind.Grid,
            new[] { buttonNode });

        var launcher = new FakeLauncher(_ => new RenderResult(
            success: true,
            frameSequence: 1,
            pixelWidth: 800,
            pixelHeight: 600,
            dpiScale: 1.0,
            rootNode: rootNode,
            diagnostics: new[] { warning }));

        await using var session = CreateSession(launcher, outputAssemblyPath: typeof(DesignerViewModelTests).Assembly.Location);
        var vm = new DesignerViewModel(session);

        var changedProperties = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not null)
            {
                changedProperties.Add(e.PropertyName);
            }
        };

        await vm.UpdateXamlAsync("<Grid><Button Content=\"OK\" /></Grid>");

        Assert.False(vm.IsStale);
        Assert.False(vm.IsUnbuiltFallback);
        var diag = Assert.Single(vm.Diagnostics);
        Assert.Equal("Implicit style fallback", diag.Message);
        Assert.Contains(nameof(DesignerViewModel.Diagnostics), changedProperties);
        Assert.Contains(nameof(DesignerViewModel.SelectionOverlay), changedProperties);

        // Selecting a node and re-rendering with updated bounds updates SelectionOverlay.
        var hit = vm.HandleCanvasClick(25, 35);
        Assert.NotNull(hit);
        Assert.Equal("btn1", hit!.DesignId);
        var box = Assert.Single(vm.SelectionOverlay.Boxes);
        Assert.Equal("btn1", box.DesignId);
        Assert.Equal(new DesignRect(10, 20, 120, 40), box.ViewportBounds);
        Assert.Equal(8, box.Handles.Count);
    }

    [Fact]
    public async Task UpdateXamlAsync_RetainsStaleBannerAndLastGoodTreeWhenRenderFails()
    {
        var buttonNode = new VisualNodeInfo(
            "btn1",
            "Button",
            "OkButton",
            new TextSpan(10, 25),
            new DesignRect(50, 50, 100, 32),
            LayoutContainerKind.None);
        var rootNode = new VisualNodeInfo(
            "root",
            "Grid",
            null,
            new TextSpan(0, 50),
            new DesignRect(0, 0, 800, 600),
            LayoutContainerKind.Grid,
            new[] { buttonNode });

        var callCount = 0;
        var launcher = new FakeLauncher(_ =>
        {
            callCount++;
            if (callCount == 1)
            {
                return new RenderResult(true, 1, 800, 600, 1.0, rootNode);
            }

            return RenderResult.Failure(new[]
            {
                new DesignDiagnostic(DiagnosticSeverity.Error, "Unknown property 'Foo'", 3, 12)
            });
        });

        await using var session = CreateSession(launcher, outputAssemblyPath: typeof(DesignerViewModelTests).Assembly.Location);
        var vm = new DesignerViewModel(session);

        await vm.UpdateXamlAsync("<Grid><Button Content=\"OK\" /></Grid>");
        Assert.False(vm.IsStale);

        var clicked = vm.HandleCanvasClick(60, 60);
        Assert.Equal("btn1", clicked?.DesignId);

        await vm.UpdateXamlAsync("<Grid><Button Foo=\"Bar\" /></Grid>");

        Assert.True(vm.IsStale);
        var error = Assert.Single(vm.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Foo", error.Message);

        // Last-good visual tree and selection overlay remain intact while stale.
        var box = Assert.Single(vm.SelectionOverlay.Boxes);
        Assert.Equal("btn1", box.DesignId);
    }

    [Fact]
    public async Task UpdateXamlAsync_SetsUnbuiltFallbackBannerWhenOutputAssemblyMissing()
    {
        var rootNode = new VisualNodeInfo(
            "root",
            "Grid",
            null,
            new TextSpan(0, 10),
            new DesignRect(0, 0, 800, 600),
            LayoutContainerKind.Grid);

        var launcher = new FakeLauncher(_ => new RenderResult(true, 1, 800, 600, 1.0, rootNode));

        await using var session = CreateSession(launcher, outputAssemblyPath: @"C:\DoesNotExist\UnbuiltApp.dll");
        var vm = new DesignerViewModel(session);

        await vm.UpdateXamlAsync("<Grid />");

        Assert.True(vm.IsUnbuiltFallback);
        Assert.False(vm.IsStale);
    }

    [Fact]
    public async Task HandleCanvasClick_RespectsZoomAndClearsSelectionOnEmptyHit()
    {
        var buttonNode = new VisualNodeInfo(
            "btn1",
            "Button",
            "ActionBtn",
            new TextSpan(10, 20),
            new DesignRect(20, 30, 80, 40),
            LayoutContainerKind.None);
        var rootNode = new VisualNodeInfo(
            "root",
            "Grid",
            null,
            new TextSpan(0, 40),
            new DesignRect(0, 0, 200, 200),
            LayoutContainerKind.Grid,
            new[] { buttonNode });

        var launcher = new FakeLauncher(_ => new RenderResult(true, 1, 200, 200, 1.0, rootNode));

        await using var session = CreateSession(launcher, outputAssemblyPath: typeof(DesignerViewModelTests).Assembly.Location);
        var vm = new DesignerViewModel(session);

        await vm.UpdateXamlAsync("<Grid><Button /></Grid>");
        vm.Zoom = 2.0;

        // Logical (20,30)-(100,70) at 2x zoom is viewport (40,60)-(200,140).
        var hit = vm.HandleCanvasClick(50, 70);
        Assert.Equal("btn1", hit?.DesignId);
        var box = Assert.Single(vm.SelectionOverlay.Boxes);
        Assert.Equal(new DesignRect(40, 60, 160, 80), box.ViewportBounds);

        // Clicking outside the root clears selection.
        var miss = vm.HandleCanvasClick(900, 900);
        Assert.Null(miss);
        Assert.Empty(vm.SelectionOverlay.Boxes);
    }

    [Fact]
    public async Task UpdateXamlAsync_SurfacesFrameBufferNameAndRaisesFrameReady()
    {
        var rootNode = new VisualNodeInfo(
            "root",
            "Grid",
            null,
            new TextSpan(0, 10),
            new DesignRect(0, 0, 2, 2),
            LayoutContainerKind.Grid);

        SharedFrameBuffer? hostWriter = null;
        var launcher = new FakeLauncher(req =>
        {
            hostWriter ??= SharedFrameBuffer.CreateWriter(req.FrameBufferName, 1024);
            var pixels = new byte[2 * 2 * 4];
            pixels[0] = 0xAA;
            pixels[3] = 0xFF;
            hostWriter.WriteFrame(1, 2, 2, 1.0, pixels);
            return new RenderResult(true, 1, 2, 2, 1.0, rootNode);
        });

        try
        {
            await using var session = CreateSession(launcher, outputAssemblyPath: typeof(DesignerViewModelTests).Assembly.Location);
            var vm = new DesignerViewModel(session);

            DesignRenderSnapshot? readySnapshot = null;
            vm.FrameReady += (_, snapshot) => readySnapshot = snapshot;

            await vm.UpdateXamlAsync("<Grid />", width: 2, height: 2);

            Assert.False(string.IsNullOrWhiteSpace(vm.FrameBufferName));
            Assert.NotNull(vm.LatestSnapshot);
            Assert.Equal(vm.FrameBufferName, vm.LatestSnapshot!.FrameBufferName);
            Assert.NotNull(readySnapshot);
            Assert.Equal(vm.FrameBufferName, readySnapshot!.FrameBufferName);

            using var reader = SharedFrameBuffer.OpenReader(vm.FrameBufferName!);
            Assert.True(reader.TryReadFrame(out var header, out var readPixels));
            Assert.Equal(2, header.Width);
            Assert.Equal(2, header.Height);
            Assert.Equal(0xAA, readPixels[0]);
            Assert.Equal(0xFF, readPixels[3]);
        }
        finally
        {
            hostWriter?.Dispose();
        }
    }

    [Fact]
    public async Task UpdateXamlAsync_AppliesSnapshotOnCallerSynchronizationContext()
    {
        var rootNode = new VisualNodeInfo(
            "root",
            "Grid",
            null,
            new TextSpan(0, 10),
            new DesignRect(0, 0, 100, 100),
            LayoutContainerKind.Grid);

        var launcher = new FakeLauncher(_ => new RenderResult(true, 1, 100, 100, 1.0, rootNode));
        await using var session = CreateSession(launcher, outputAssemblyPath: typeof(DesignerViewModelTests).Assembly.Location);
        var vm = new DesignerViewModel(session);

        var previousContext = SynchronizationContext.Current;
        var capturingContext = new TrackingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(capturingContext);
        try
        {
            var propertyChangedOnContext = false;
            var frameReadyOnContext = false;

            vm.PropertyChanged += (_, _) =>
            {
                if (SynchronizationContext.Current == capturingContext)
                {
                    propertyChangedOnContext = true;
                }
            };
            vm.FrameReady += (_, _) =>
            {
                if (SynchronizationContext.Current == capturingContext)
                {
                    frameReadyOnContext = true;
                }
            };

            await vm.UpdateXamlAsync("<Grid />");

            Assert.True(propertyChangedOnContext);
            Assert.True(frameReadyOnContext);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private sealed class TrackingSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                d(state);
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    private static DesignHostSessionManager CreateSession(FakeLauncher launcher, string outputAssemblyPath)
    {
        var provider = new WinUI3FrameworkProvider("host.exe");
        var context = new ProjectContext(
            "App.csproj",
            Path.GetDirectoryName(outputAssemblyPath) ?? "C:\\App",
            "net8.0-windows10.0.19041.0",
            outputAssemblyPath,
            isPackaged: true,
            useWinUI: true,
            packageReferences: Array.Empty<string>(),
            language: "C#");

        return new DesignHostSessionManager(provider, context, launcher, debounceMs: 0);
    }

    private sealed class FakeLauncher : IDesignHostProcessLauncher
    {
        private readonly Func<RenderXamlRequest, RenderResult> _renderHandler;

        public FakeLauncher(Func<RenderXamlRequest, RenderResult> renderHandler)
        {
            _renderHandler = renderHandler;
        }

        public Task<IDesignHostProcess> LaunchAsync(HostLaunchSpec spec, string pipeName, CancellationToken ct)
        {
            IDesignHostProcess process = new FakeHostProcess(new FakeRpc(_renderHandler));
            return Task.FromResult(process);
        }
    }

    private sealed class FakeHostProcess : IDesignHostProcess
    {
        public FakeHostProcess(IDesignHostRpc rpc)
        {
            Rpc = rpc;
        }

        public IDesignHostRpc Rpc { get; }

        public bool HasExited { get; private set; }

        public event EventHandler? Exited;

        public ValueTask DisposeAsync()
        {
            HasExited = true;
            Exited?.Invoke(this, EventArgs.Empty);
            return default;
        }
    }

    private sealed class FakeRpc : IDesignHostRpc
    {
        private readonly Func<RenderXamlRequest, RenderResult> _renderHandler;

        public FakeRpc(Func<RenderXamlRequest, RenderResult> renderHandler)
        {
            _renderHandler = renderHandler;
        }

        public Task<HostCapabilities> InitializeAsync(HostInitRequest request, CancellationToken ct) =>
            Task.FromResult(new HostCapabilities("winui3", "8.0", true));

        public Task<RenderResult> RenderXamlAsync(RenderXamlRequest request, CancellationToken ct) =>
            Task.FromResult(_renderHandler(request));

        public Task<ControlCatalogResult> DiscoverControlsAsync(CancellationToken ct) =>
            Task.FromResult(new ControlCatalogResult(Array.Empty<ControlMetadata>()));

        public Task ShutdownAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
