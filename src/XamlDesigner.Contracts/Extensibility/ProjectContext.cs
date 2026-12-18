namespace XamlDesigner.Contracts.Extensibility;

/// <summary>
/// Framework-agnostic snapshot of the Visual Studio project owning a XAML document.
/// </summary>
public sealed record ProjectContext
{
    public ProjectContext(
        string projectPath,
        string projectDirectory,
        string targetFramework,
        string outputAssemblyPath,
        bool isPackaged,
        bool useWinUI,
        IReadOnlyList<string>? packageReferences,
        string language)
    {
        ProjectPath = projectPath ?? throw new ArgumentNullException(nameof(projectPath));
        ProjectDirectory = projectDirectory ?? throw new ArgumentNullException(nameof(projectDirectory));
        TargetFramework = targetFramework ?? throw new ArgumentNullException(nameof(targetFramework));
        OutputAssemblyPath = outputAssemblyPath ?? throw new ArgumentNullException(nameof(outputAssemblyPath));
        IsPackaged = isPackaged;
        UseWinUI = useWinUI;
        PackageReferences = packageReferences ?? Array.Empty<string>();
        Language = language ?? throw new ArgumentNullException(nameof(language));
    }

    public string ProjectPath { get; }

    public string ProjectDirectory { get; }

    public string TargetFramework { get; }

    public string OutputAssemblyPath { get; }

    public bool IsPackaged { get; }

    public bool UseWinUI { get; }

    public IReadOnlyList<string> PackageReferences { get; }

    public string Language { get; }
}
