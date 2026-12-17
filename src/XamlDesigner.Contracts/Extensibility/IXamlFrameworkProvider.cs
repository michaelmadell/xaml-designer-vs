namespace XamlDesigner.Contracts.Extensibility;

/// <summary>
/// Extensibility entry point for a XAML UI framework (e.g., WinUI 3, WPF, Avalonia).
/// </summary>
public interface IXamlFrameworkProvider
{
    string FrameworkId { get; }

    string DisplayName { get; }

    string DefaultXmlNamespace { get; }

    bool CanHandleProject(ProjectContext projectContext);

    HostLaunchSpec GetHostLaunchSpec(ProjectContext projectContext, string pipeName, string mmfName);

    IReadOnlyList<ControlMetadata> GetBuiltInControls();
}
