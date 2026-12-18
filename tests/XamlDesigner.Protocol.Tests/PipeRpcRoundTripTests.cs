using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Contracts.Geometry;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Protocol.Rpc;
using XamlDesigner.Protocol.Transport;
using Xunit;

namespace XamlDesigner.Protocol.Tests;

public sealed class PipeRpcRoundTripTests
{
    [Fact]
    public async Task PipeClient_RoundTripsRpcAndFaultsCleanlyOnServerDisconnect()
    {
        // Review Focus #4
        var pipeName = $"xd_pipe_{Guid.NewGuid():N}";
        var server = new DesignHostPipeServer(pipeName, new FakeDesignHostRpc());
        var serverTask = server.RunAsync(CancellationToken.None);

        await using var client = await DesignHostPipeClient.ConnectAsync(pipeName, TimeSpan.FromSeconds(5), CancellationToken.None);
        var caps = await client.Rpc.InitializeAsync(new HostInitRequest("C:\\Proj", null, null, null), CancellationToken.None);
        Assert.Equal("winui3", caps.FrameworkId);
        Assert.Equal("1.6.0", caps.RuntimeVersion);
        Assert.True(caps.SupportsAppResources);

        server.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => client.Rpc.DiscoverControlsAsync(CancellationToken.None));
        await serverTask;
    }

    [Fact]
    public async Task PipeClient_RoundTripsRenderResultControlsAndShutdown()
    {
        var pipeName = $"xd_pipe_{Guid.NewGuid():N}";
        var fakeRpc = new FakeDesignHostRpc();
        using var server = new DesignHostPipeServer(pipeName, fakeRpc);
        var serverTask = server.RunAsync(CancellationToken.None);

        await using var client = await DesignHostPipeClient.ConnectAsync(pipeName, TimeSpan.FromSeconds(5), CancellationToken.None);

        var renderResult = await client.Rpc.RenderXamlAsync(
            new RenderXamlRequest("<Page><Button x:Name=\"SaveBtn\" /></Page>", 800, 600, 1.25, "Dark", "mmf_test"),
            CancellationToken.None);

        Assert.True(renderResult.Success);
        Assert.Equal(42, renderResult.FrameSequence);
        Assert.Equal(800, renderResult.PixelWidth);
        Assert.Equal(600, renderResult.PixelHeight);
        Assert.Equal(1.25, renderResult.DpiScale);
        Assert.NotNull(renderResult.RootNode);
        Assert.Equal("root-1", renderResult.RootNode!.DesignId);
        Assert.Equal(LayoutContainerKind.Grid, renderResult.RootNode.ContainerKind);
        Assert.Single(renderResult.RootNode.Children);
        Assert.Equal("SaveBtn", renderResult.RootNode.Children[0].Name);
        Assert.Single(renderResult.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Warning, renderResult.Diagnostics[0].Severity);

        var catalog = await client.Rpc.DiscoverControlsAsync(CancellationToken.None);
        Assert.Single(catalog.Controls);
        Assert.Equal("Microsoft.UI.Xaml.Controls.Button", catalog.Controls[0].TypeName);
        Assert.Single(catalog.Controls[0].Properties);

        await client.Rpc.ShutdownAsync(CancellationToken.None);
        Assert.True(fakeRpc.ShutdownCalled);

        server.Dispose();
        await serverTask;
    }

    [Fact]
    public async Task PipeServer_CompletesCleanlyWhenClientDisconnectsFirst()
    {
        var pipeName = $"xd_pipe_{Guid.NewGuid():N}";
        using var server = new DesignHostPipeServer(pipeName, new FakeDesignHostRpc());
        var serverTask = server.RunAsync(CancellationToken.None);

        var client = await DesignHostPipeClient.ConnectAsync(pipeName, TimeSpan.FromSeconds(5), CancellationToken.None);
        var caps = await client.Rpc.InitializeAsync(new HostInitRequest("C:\\Proj", null, null, null), CancellationToken.None);
        Assert.Equal("winui3", caps.FrameworkId);

        await client.DisposeAsync();
        await serverTask;
    }

    [Fact]
    public async Task PipeServer_DisposeBeforeRunAsync_ThrowsObjectDisposedException()
    {
        var pipeName = $"xd_pipe_{Guid.NewGuid():N}";
        var server = new DesignHostPipeServer(pipeName, new FakeDesignHostRpc());
        server.Dispose();

        var ex = await Assert.ThrowsAsync<ObjectDisposedException>(() => server.RunAsync(CancellationToken.None));
        Assert.Equal(nameof(DesignHostPipeServer), ex.ObjectName);
    }

    [Fact]
    public async Task PipeServer_DisposeWhileAwaitingConnection_CompletesCleanly()
    {
        var pipeName = $"xd_pipe_{Guid.NewGuid():N}";
        var server = new DesignHostPipeServer(pipeName, new FakeDesignHostRpc());
        var serverTask = server.RunAsync(CancellationToken.None);

        server.Dispose();
        await serverTask;
    }

    [Fact]
    public async Task PipeServer_RunAsyncCalledTwice_ThrowsInvalidOperationException()
    {
        var pipeName = $"xd_pipe_{Guid.NewGuid():N}";
        using var server = new DesignHostPipeServer(pipeName, new FakeDesignHostRpc());
        var serverTask = server.RunAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => server.RunAsync(CancellationToken.None));

        server.Dispose();
        await serverTask;
    }

    [Fact]
    public async Task PipeServer_ConcurrentRunAsyncAndDispose_NeverLeaksCancellationSourceDisposalRace()
    {
        for (int i = 0; i < 50; i++)
        {
            var pipeName = $"xd_pipe_race_{Guid.NewGuid():N}";
            var server = new DesignHostPipeServer(pipeName, new FakeDesignHostRpc());
            using var gate = new ManualResetEventSlim(false);

            var runTask = Task.Run(async () =>
            {
                gate.Wait();
                try
                {
                    await server.RunAsync(CancellationToken.None);
                }
                catch (ObjectDisposedException ex) when (ex.ObjectName == nameof(DesignHostPipeServer))
                {
                    // Expected only when Dispose() executes before RunAsync() acquires _syncLock.
                }
            });

            var disposeTask = Task.Run(() =>
            {
                gate.Wait();
                server.Dispose();
            });

            gate.Set();
            await Task.WhenAll(runTask, disposeTask);
        }
    }

    private sealed class FakeDesignHostRpc : IDesignHostRpc
    {
        public bool ShutdownCalled { get; private set; }

        public Task<HostCapabilities> InitializeAsync(HostInitRequest request, CancellationToken ct) =>
            Task.FromResult(new HostCapabilities("winui3", "1.6.0", SupportsAppResources: true));

        public Task<RenderResult> RenderXamlAsync(RenderXamlRequest request, CancellationToken ct)
        {
            var button = new VisualNodeInfo(
                designId: "btn-1",
                elementType: "Microsoft.UI.Xaml.Controls.Button",
                name: "SaveBtn",
                xamlSpan: new TextSpan(10, 25),
                bounds: new DesignRect(20, 30, 120, 40),
                containerKind: LayoutContainerKind.None);

            var root = new VisualNodeInfo(
                designId: "root-1",
                elementType: "Microsoft.UI.Xaml.Controls.Grid",
                name: null,
                xamlSpan: new TextSpan(0, 50),
                bounds: new DesignRect(0, 0, request.ViewportWidth, request.ViewportHeight),
                containerKind: LayoutContainerKind.Grid,
                children: new[] { button });

            var result = new RenderResult(
                success: true,
                frameSequence: 42,
                pixelWidth: (int)request.ViewportWidth,
                pixelHeight: (int)request.ViewportHeight,
                dpiScale: request.DpiScale,
                rootNode: root,
                diagnostics: new[] { new DesignDiagnostic(DiagnosticSeverity.Warning, "Test warning", 1, 5) });

            return Task.FromResult(result);
        }

        public Task<ControlCatalogResult> DiscoverControlsAsync(CancellationToken ct)
        {
            var control = new ControlMetadata(
                typeName: "Microsoft.UI.Xaml.Controls.Button",
                displayName: "Button",
                category: "Common Controls",
                xmlNamespace: "http://schemas.microsoft.com/winfx/2006/xaml/presentation",
                defaultXamlSnippet: "<Button Content=\"Button\" />",
                isContainer: false,
                properties: new[]
                {
                    new PropertyMetadataModel("Content", "System.Object", "Common", "Button")
                });

            return Task.FromResult(new ControlCatalogResult(new[] { control }));
        }

        public Task ShutdownAsync(CancellationToken ct)
        {
            ShutdownCalled = true;
            return Task.CompletedTask;
        }
    }
}
