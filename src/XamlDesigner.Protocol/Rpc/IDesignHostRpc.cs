using XamlDesigner.Contracts.Rendering;

namespace XamlDesigner.Protocol.Rpc;

/// <summary>
/// JSON-RPC contract implemented by out-of-process framework design hosts.
/// </summary>
public interface IDesignHostRpc
{
    Task<HostCapabilities> InitializeAsync(HostInitRequest request, CancellationToken ct);

    Task<RenderResult> RenderXamlAsync(RenderXamlRequest request, CancellationToken ct);

    Task<ControlCatalogResult> DiscoverControlsAsync(CancellationToken ct);

    Task ShutdownAsync(CancellationToken ct);
}
