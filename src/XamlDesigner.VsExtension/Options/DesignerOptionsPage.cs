using System.ComponentModel;
using Microsoft.VisualStudio.Shell;

namespace XamlDesigner.VsExtension.Options;

/// <summary>
/// Tools &gt; Options page controlling default XAML Visual Designer activation.
/// </summary>
public sealed class DesignerOptionsPage : DialogPage
{
    [Category("General")]
    [DisplayName("Enable Default XAML Visual Designer")]
    [Description("When enabled, opens supported XAML files (e.g. C# WinUI 3) in the split-view visual designer by default. Unsupported projects always fall back to Visual Studio's built-in editor.")]
    public bool EnableDefaultDesigner { get; set; } = true;
}
