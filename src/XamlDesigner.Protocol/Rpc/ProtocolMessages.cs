using XamlDesigner.Contracts.Extensibility;

namespace XamlDesigner.Protocol.Rpc;

/// <summary>
/// Initialization parameters sent to the out-of-process design host upon startup.
/// </summary>
public sealed record HostInitRequest(
    string ProjectDirectory,
    string? AppXamlPath,
    string? PriPath,
    string? DepsJsonPath);

/// <summary>
/// Capabilities reported by the out-of-process design host after initialization.
/// </summary>
public sealed record HostCapabilities(
    string FrameworkId,
    string RuntimeVersion,
    bool SupportsAppResources);

/// <summary>
/// Request to render rewritten design-mode XAML into the named shared-memory frame buffer.
/// </summary>
public sealed record RenderXamlRequest(
    string HostXaml,
    double ViewportWidth,
    double ViewportHeight,
    double DpiScale,
    string Theme,
    string FrameBufferName);

/// <summary>
/// Catalog of controls discovered by the out-of-process design host.
/// </summary>
public sealed record ControlCatalogResult(
    IReadOnlyList<ControlMetadata> Controls);
