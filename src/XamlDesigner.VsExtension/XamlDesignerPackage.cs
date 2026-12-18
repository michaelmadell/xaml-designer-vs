using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using XamlDesigner.VsExtension.Editor;
using XamlDesigner.VsExtension.Options;

namespace XamlDesigner.VsExtension;

/// <summary>
/// Visual Studio 2022+ AsyncPackage registering the split-view XAML Visual Designer editor factory
/// and Tools &gt; Options page.
/// </summary>
[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[Guid(PackageGuidString)]
[ProvideEditorExtension(typeof(XamlDesignerEditorFactory), ".xaml", 50, NameResourceID = 100)]
[ProvideEditorLogicalView(typeof(XamlDesignerEditorFactory), LogicalViewID.Designer)]
[ProvideOptionPage(typeof(DesignerOptionsPage), "XAML Visual Designer", "General", 0, 0, true)]
public sealed class XamlDesignerPackage : AsyncPackage
{
    public const string PackageGuidString = "7A9D4E20-6F3B-4C8D-9E1A-2B5C8D7F0A11";

    private XamlDesignerEditorFactory? _editorFactory;

    protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

        _editorFactory = new XamlDesignerEditorFactory(this);
        RegisterEditorFactory(_editorFactory);
    }

    public bool GetEnableDefaultDesigner()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            return GetDialogPage(typeof(DesignerOptionsPage)) is DesignerOptionsPage page
                ? page.EnableDefaultDesigner
                : true;
        }
        catch
        {
            return true;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _editorFactory?.Dispose();
            _editorFactory = null;
        }

        base.Dispose(disposing);
    }
}
