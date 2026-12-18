using System.IO;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TextManager.Interop;
using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Core.Session;
using XamlDesigner.Providers.WinUI3;
using XamlDesigner.VsExtension.UI;
using IOleServiceProvider = Microsoft.VisualStudio.OLE.Interop.IServiceProvider;

namespace XamlDesigner.VsExtension.Editor;

/// <summary>
/// Visual Studio <see cref="IVsEditorFactory"/> for the split-view XAML visual designer.
/// Synchronously checks project compatibility via <see cref="EditorActivationPolicy"/> and returns
/// <see cref="VSConstants.VS_E_UNSUPPORTEDFORMAT"/> for unsupported projects or when disabled so VS's built-in editors remain untouched.
/// </summary>
[Guid(EditorFactoryGuidString)]
public sealed class XamlDesignerEditorFactory : IVsEditorFactory, IDisposable
{
    public const string EditorFactoryGuidString = "9E3B6C18-4D25-4A77-B3A1-6C5F8D2E1B44";
    public static readonly Guid EditorFactoryGuid = new(EditorFactoryGuidString);

    private readonly XamlDesignerPackage _package;
    private readonly IReadOnlyList<IXamlFrameworkProvider> _providers;
    private readonly IDesignHostProcessLauncher _launcher;
    private ServiceProvider? _vsServiceProvider;
    private bool _disposed;

    public XamlDesignerEditorFactory(
        XamlDesignerPackage package,
        IReadOnlyList<IXamlFrameworkProvider>? providers = null,
        IDesignHostProcessLauncher? launcher = null)
    {
        _package = package ?? throw new ArgumentNullException(nameof(package));
        _providers = providers ?? CreateDefaultProviders();
        _launcher = launcher ?? new ProcessDesignHostLauncher();
    }

    public int SetSite(IOleServiceProvider psp)
    {
        _vsServiceProvider?.Dispose();
        _vsServiceProvider = new ServiceProvider(psp);
        return VSConstants.S_OK;
    }

    public int Close()
    {
        Dispose();
        return VSConstants.S_OK;
    }

    public int MapLogicalView(ref Guid rguidLogicalView, out string? pbstrPhysicalView)
    {
        if (rguidLogicalView == VSConstants.LOGVIEWID_Primary ||
            rguidLogicalView == VSConstants.LOGVIEWID_Designer ||
            rguidLogicalView == VSConstants.LOGVIEWID_Code ||
            rguidLogicalView == VSConstants.LOGVIEWID_TextView)
        {
            pbstrPhysicalView = null;
            return VSConstants.S_OK;
        }

        pbstrPhysicalView = null;
        return VSConstants.E_NOTIMPL;
    }

    public int CreateEditorInstance(
        uint grfCreateDoc,
        string pszMkDocument,
        string pszPhysicalView,
        IVsHierarchy pvHier,
        uint itemid,
        IntPtr punkDocDataExisting,
        out IntPtr ppunkDocView,
        out IntPtr ppunkDocData,
        out string pbstrEditorCaption,
        out Guid pguidCmdUI,
        out int pgrfCDW)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        ppunkDocView = IntPtr.Zero;
        ppunkDocData = IntPtr.Zero;
        pbstrEditorCaption = string.Empty;
        pguidCmdUI = EditorFactoryGuid;
        pgrfCDW = 0;

        if ((grfCreateDoc & (VSConstants.CEF_OPENFILE | VSConstants.CEF_SILENT)) == 0)
        {
            return VSConstants.E_INVALIDARG;
        }

        var enableDefaultDesigner = _package.GetEnableDefaultDesigner();
        var projectContext = TryExtractProjectContext(pvHier);
        var provider = EditorActivationPolicy.ResolveProvider(projectContext, enableDefaultDesigner, _providers);
        if (provider is null || projectContext is null)
        {
            return VSConstants.VS_E_UNSUPPORTEDFORMAT;
        }

        IVsTextLines? textLines;
        if (punkDocDataExisting != IntPtr.Zero)
        {
            var existingObject = Marshal.GetObjectForIUnknown(punkDocDataExisting);
            textLines = existingObject as IVsTextLines;
            if (textLines is null)
            {
                return VSConstants.VS_E_INCOMPATIBLEDOCDATA;
            }
        }
        else
        {
            textLines = CreateVsTextBuffer();
            if (textLines is null)
            {
                return VSConstants.E_FAIL;
            }
        }

        var codeWindow = CreateVsCodeWindow(textLines);
        var sessionManager = new DesignHostSessionManager(provider, projectContext, _launcher);
        var viewModel = new DesignerViewModel(sessionManager);
        var windowPane = new XamlDesignerWindowPane(viewModel, textLines, codeWindow, _package.JoinableTaskFactory);

        ppunkDocView = Marshal.GetIUnknownForObject(windowPane);
        ppunkDocData = Marshal.GetIUnknownForObject(textLines);
        pbstrEditorCaption = " [Design]";
        pguidCmdUI = EditorFactoryGuid;
        pgrfCDW = 0;

        return VSConstants.S_OK;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _vsServiceProvider?.Dispose();
        _vsServiceProvider = null;
    }

    private IVsTextLines? CreateVsTextBuffer()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_vsServiceProvider?.GetService(typeof(SLocalRegistry)) is not ILocalRegistry localRegistry)
        {
            return null;
        }

        var bufferTypeGuid = typeof(VsTextBufferClass).GUID;
        var textLinesGuid = typeof(IVsTextLines).GUID;

        if (ErrorHandler.Failed(localRegistry.CreateInstance(
                bufferTypeGuid,
                null,
                ref textLinesGuid,
                (uint)CLSCTX.CLSCTX_INPROC_SERVER,
                out var bufferPtr)) ||
            bufferPtr == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var textLines = (IVsTextLines)Marshal.GetObjectForIUnknown(bufferPtr);
            if (textLines is IObjectWithSite objectWithSite &&
                _vsServiceProvider.GetService(typeof(IOleServiceProvider)) is IOleServiceProvider oleSp)
            {
                objectWithSite.SetSite(oleSp);
            }

            return textLines;
        }
        finally
        {
            Marshal.Release(bufferPtr);
        }
    }

    private IVsCodeWindow? CreateVsCodeWindow(IVsTextLines textLines)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_vsServiceProvider?.GetService(typeof(SLocalRegistry)) is not ILocalRegistry localRegistry)
        {
            return null;
        }

        var codeWindowTypeGuid = typeof(VsCodeWindowClass).GUID;
        var codeWindowGuid = typeof(IVsCodeWindow).GUID;

        if (ErrorHandler.Failed(localRegistry.CreateInstance(
                codeWindowTypeGuid,
                null,
                ref codeWindowGuid,
                (uint)CLSCTX.CLSCTX_INPROC_SERVER,
                out var windowPtr)) ||
            windowPtr == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var codeWindow = (IVsCodeWindow)Marshal.GetObjectForIUnknown(windowPtr);
            if (ErrorHandler.Failed(codeWindow.SetBuffer(textLines)))
            {
                return null;
            }

            return codeWindow;
        }
        finally
        {
            Marshal.Release(windowPtr);
        }
    }

    private static ProjectContext? TryExtractProjectContext(IVsHierarchy? hierarchy)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (hierarchy is null)
        {
            return null;
        }

        string? projectPath = null;
        if (hierarchy is IVsProject vsProject &&
            ErrorHandler.Succeeded(vsProject.GetMkDocument((uint)VSConstants.VSITEMID.Root, out var docPath)))
        {
            projectPath = docPath;
        }

        if (string.IsNullOrWhiteSpace(projectPath))
        {
            return null;
        }

        var projectDir = Path.GetDirectoryName(projectPath) ?? string.Empty;
        var language = InferLanguageFromProjectPath(projectPath!);

        var targetFramework = GetBuildProperty(hierarchy, "TargetFramework") ?? string.Empty;
        var outputAssemblyPath = GetBuildProperty(hierarchy, "TargetPath") ?? string.Empty;
        var useWinUIValue = GetBuildProperty(hierarchy, "UseWinUI");
        var packageTypeValue = GetBuildProperty(hierarchy, "WindowsPackageType");

        var useWinUI = string.Equals(useWinUIValue, "true", StringComparison.OrdinalIgnoreCase);
        var isPackaged = !string.Equals(packageTypeValue, "None", StringComparison.OrdinalIgnoreCase);
        var packageReferences = ReadPackageReferenceIds(projectPath!);

        return new ProjectContext(
            projectPath: projectPath!,
            projectDirectory: projectDir,
            targetFramework: targetFramework,
            outputAssemblyPath: outputAssemblyPath,
            isPackaged: isPackaged,
            useWinUI: useWinUI,
            packageReferences: packageReferences,
            language: language);
    }

    private static string? GetBuildProperty(IVsHierarchy hierarchy, string propertyName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (hierarchy is not IVsBuildPropertyStorage propertyStorage)
        {
            return null;
        }

        return ErrorHandler.Succeeded(propertyStorage.GetPropertyValue(
                   propertyName,
                   string.Empty,
                   (uint)_PersistStorageType.PST_PROJECT_FILE,
                   out var value))
            ? value
            : null;
    }

    private static string InferLanguageFromProjectPath(string projectPath)
    {
        var ext = Path.GetExtension(projectPath);
        if (string.Equals(ext, ".csproj", StringComparison.OrdinalIgnoreCase))
        {
            return "C#";
        }

        if (string.Equals(ext, ".vcxproj", StringComparison.OrdinalIgnoreCase))
        {
            return "C++";
        }

        if (string.Equals(ext, ".vbproj", StringComparison.OrdinalIgnoreCase))
        {
            return "VB";
        }

        return string.Empty;
    }

    private static IReadOnlyList<string> ReadPackageReferenceIds(string projectPath)
    {
        if (!File.Exists(projectPath))
        {
            return Array.Empty<string>();
        }

        try
        {
            var doc = XDocument.Load(projectPath);
            var ids = doc.Descendants()
                .Where(e => string.Equals(e.Name.LocalName, "PackageReference", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Attribute("Include")?.Value ?? e.Attribute("Update")?.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return ids;
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IReadOnlyList<IXamlFrameworkProvider> CreateDefaultProviders()
    {
        var extensionDir = Path.GetDirectoryName(typeof(XamlDesignerEditorFactory).Assembly.Location) ?? AppDomain.CurrentDomain.BaseDirectory;
        var hostExePath = Path.Combine(extensionDir, "DesignHost", "XamlDesigner.WinUI3.DesignHost.exe");
        return new IXamlFrameworkProvider[]
        {
            new WinUI3FrameworkProvider(hostExePath)
        };
    }
}
