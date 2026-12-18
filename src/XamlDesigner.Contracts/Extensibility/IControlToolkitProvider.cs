using XamlDesigner.Contracts.Rendering;

namespace XamlDesigner.Contracts.Extensibility;

/// <summary>
/// Out-of-process toolkit plugin contract providing control discovery and declarative adorners.
/// </summary>
public interface IControlToolkitProvider
{
    string ToolkitId { get; }

    string DisplayName { get; }

    IReadOnlyList<ControlMetadata> DiscoverControls(ProjectContext projectContext);

    IReadOnlyList<AdornerDescriptor> GetAdorners(VisualNodeInfo node);
}
