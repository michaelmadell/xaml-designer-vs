using System.Text;
using XamlDesigner.Contracts.Extensibility;

namespace XamlDesigner.Providers.WinUI3;

/// <summary>
/// Framework provider plugin for C# WinUI 3 (.NET 8+ Packaged MSIX and Unpackaged) projects.
/// </summary>
public sealed class WinUI3FrameworkProvider : IXamlFrameworkProvider
{
    public const string WinUI3FrameworkId = "winui3";
    public const string WinUI3XmlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string WindowsAppSdkPackageId = "Microsoft.WindowsAppSDK";

    private static readonly IReadOnlyList<ControlMetadata> BuiltInControls = CreateBuiltInControls();

    private readonly string _hostExecutablePath;

    public WinUI3FrameworkProvider(string hostExecutablePath)
    {
        if (string.IsNullOrWhiteSpace(hostExecutablePath))
        {
            throw new ArgumentException("Host executable path must not be empty.", nameof(hostExecutablePath));
        }

        _hostExecutablePath = hostExecutablePath;
    }

    public string FrameworkId => WinUI3FrameworkId;

    public string DisplayName => "WinUI 3";

    public string DefaultXmlNamespace => WinUI3XmlNamespace;

    public bool CanHandleProject(ProjectContext projectContext)
    {
        if (projectContext is null)
        {
            throw new ArgumentNullException(nameof(projectContext));
        }

        if (!IsCSharpLanguage(projectContext.Language))
        {
            return false;
        }

        if (projectContext.UseWinUI)
        {
            return true;
        }

        foreach (var packageRef in projectContext.PackageReferences)
        {
            if (string.Equals(packageRef, WindowsAppSdkPackageId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public HostLaunchSpec GetHostLaunchSpec(ProjectContext projectContext, string pipeName, string mmfName)
    {
        if (projectContext is null)
        {
            throw new ArgumentNullException(nameof(projectContext));
        }

        if (string.IsNullOrWhiteSpace(pipeName))
        {
            throw new ArgumentException("Pipe name must not be empty.", nameof(pipeName));
        }

        if (string.IsNullOrWhiteSpace(mmfName))
        {
            throw new ArgumentException("Shared frame buffer name must not be empty.", nameof(mmfName));
        }

        var isUnbuiltFallback = string.IsNullOrWhiteSpace(projectContext.OutputAssemblyPath) ||
                                !File.Exists(projectContext.OutputAssemblyPath);

        var args = new StringBuilder();
        args.Append("--pipe ").Append(FormatArgument(pipeName));
        args.Append(" --mmf ").Append(FormatArgument(mmfName));

        if (!string.IsNullOrWhiteSpace(projectContext.ProjectDirectory))
        {
            args.Append(" --project-dir ").Append(FormatArgument(projectContext.ProjectDirectory));

            var appXamlPath = Path.Combine(projectContext.ProjectDirectory, "App.xaml");
            if (File.Exists(appXamlPath))
            {
                args.Append(" --app-xaml ").Append(FormatArgument(appXamlPath));
            }
        }

        if (!isUnbuiltFallback)
        {
            var priPath = TryDiscoverPriFile(projectContext.OutputAssemblyPath);
            if (priPath is not null)
            {
                args.Append(" --pri ").Append(FormatArgument(priPath));
            }
        }

        var workingDirectory = !string.IsNullOrWhiteSpace(projectContext.ProjectDirectory)
            ? projectContext.ProjectDirectory
            : Path.GetDirectoryName(_hostExecutablePath) ?? string.Empty;

        return new HostLaunchSpec(
            executablePath: _hostExecutablePath,
            arguments: args.ToString(),
            workingDirectory: workingDirectory,
            isUnbuiltFallback: isUnbuiltFallback);
    }

    public IReadOnlyList<ControlMetadata> GetBuiltInControls() => BuiltInControls;

    private static bool IsCSharpLanguage(string language) =>
        string.Equals(language, "C#", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(language, "CSharp", StringComparison.OrdinalIgnoreCase);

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

    private static string FormatArgument(string value)
    {
        var needsQuotes = false;
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsWhiteSpace(value[i]) || value[i] == '"')
            {
                needsQuotes = true;
                break;
            }
        }

        if (!needsQuotes)
        {
            return value;
        }

        var escaped = value.Replace("\"", "\\\"");
        if (escaped.EndsWith("\\", StringComparison.Ordinal))
        {
            escaped += "\\";
        }

        return "\"" + escaped + "\"";
    }

    private static IReadOnlyList<ControlMetadata> CreateBuiltInControls()
    {
        var layoutProps = new[]
        {
            new PropertyMetadataModel("Width", "Double", "Layout", "NaN"),
            new PropertyMetadataModel("Height", "Double", "Layout", "NaN"),
            new PropertyMetadataModel("Margin", "Thickness", "Layout", "0"),
            new PropertyMetadataModel("HorizontalAlignment", "HorizontalAlignment", "Layout", "Stretch"),
            new PropertyMetadataModel("VerticalAlignment", "VerticalAlignment", "Layout", "Stretch")
        };

        return new[]
        {
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.Button",
                "Button",
                "Common",
                WinUI3XmlNamespace,
                "<Button Content=\"Button\" />",
                isContainer: false,
                properties: new[]
                {
                    new PropertyMetadataModel("Content", "Object", "Common", "Button"),
                    new PropertyMetadataModel("IsEnabled", "Boolean", "Common", "True")
                }.Concat(layoutProps).ToArray()),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.TextBlock",
                "TextBlock",
                "Common",
                WinUI3XmlNamespace,
                "<TextBlock Text=\"TextBlock\" />",
                isContainer: false,
                properties: new[]
                {
                    new PropertyMetadataModel("Text", "String", "Common", "TextBlock"),
                    new PropertyMetadataModel("FontSize", "Double", "Text", "14")
                }.Concat(layoutProps).ToArray()),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.TextBox",
                "TextBox",
                "Common",
                WinUI3XmlNamespace,
                "<TextBox PlaceholderText=\"Enter text\" />",
                isContainer: false,
                properties: new[]
                {
                    new PropertyMetadataModel("Text", "String", "Common", ""),
                    new PropertyMetadataModel("PlaceholderText", "String", "Common", "")
                }.Concat(layoutProps).ToArray()),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.CheckBox",
                "CheckBox",
                "Common",
                WinUI3XmlNamespace,
                "<CheckBox Content=\"CheckBox\" />",
                isContainer: false,
                properties: new[]
                {
                    new PropertyMetadataModel("Content", "Object", "Common", "CheckBox"),
                    new PropertyMetadataModel("IsChecked", "Nullable<Boolean>", "Common", "False")
                }.Concat(layoutProps).ToArray()),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.ComboBox",
                "ComboBox",
                "Common",
                WinUI3XmlNamespace,
                "<ComboBox PlaceholderText=\"Select item\" />",
                isContainer: false,
                properties: new[]
                {
                    new PropertyMetadataModel("PlaceholderText", "String", "Common", ""),
                    new PropertyMetadataModel("SelectedIndex", "Int32", "Common", "-1")
                }.Concat(layoutProps).ToArray()),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.Grid",
                "Grid",
                "Layout",
                WinUI3XmlNamespace,
                "<Grid />",
                isContainer: true,
                properties: new[]
                {
                    new PropertyMetadataModel("RowSpacing", "Double", "Layout", "0"),
                    new PropertyMetadataModel("ColumnSpacing", "Double", "Layout", "0")
                }.Concat(layoutProps).ToArray()),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.StackPanel",
                "StackPanel",
                "Layout",
                WinUI3XmlNamespace,
                "<StackPanel Orientation=\"Vertical\" />",
                isContainer: true,
                properties: new[]
                {
                    new PropertyMetadataModel("Orientation", "Orientation", "Layout", "Vertical"),
                    new PropertyMetadataModel("Spacing", "Double", "Layout", "0")
                }.Concat(layoutProps).ToArray()),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.Canvas",
                "Canvas",
                "Layout",
                WinUI3XmlNamespace,
                "<Canvas />",
                isContainer: true,
                properties: layoutProps),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.Border",
                "Border",
                "Layout",
                WinUI3XmlNamespace,
                "<Border BorderThickness=\"1\" />",
                isContainer: true,
                properties: new[]
                {
                    new PropertyMetadataModel("BorderThickness", "Thickness", "Appearance", "0"),
                    new PropertyMetadataModel("CornerRadius", "CornerRadius", "Appearance", "0"),
                    new PropertyMetadataModel("Padding", "Thickness", "Layout", "0")
                }.Concat(layoutProps).ToArray()),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.RelativePanel",
                "RelativePanel",
                "Layout",
                WinUI3XmlNamespace,
                "<RelativePanel />",
                isContainer: true,
                properties: layoutProps),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.ScrollViewer",
                "ScrollViewer",
                "Layout",
                WinUI3XmlNamespace,
                "<ScrollViewer />",
                isContainer: true,
                properties: layoutProps),
            new ControlMetadata(
                "Microsoft.UI.Xaml.Controls.ListView",
                "ListView",
                "Collections",
                WinUI3XmlNamespace,
                "<ListView />",
                isContainer: true,
                properties: new[]
                {
                    new PropertyMetadataModel("SelectionMode", "ListViewSelectionMode", "Common", "Single")
                }.Concat(layoutProps).ToArray())
        };
    }
}
