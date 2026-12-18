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

    /// <summary>
    /// Builds a <see cref="ProjectContext"/> from project file metadata and optional VS build property overrides,
    /// resolving built output assemblies from MSBuild output paths when evaluated <c>TargetPath</c> is unavailable.
    /// </summary>
    public static ProjectContext BuildProjectContext(
        string projectPath,
        string? targetFrameworkOverride = null,
        string? outputAssemblyPathOverride = null,
        string? outputPathOverride = null,
        bool? useWinUIOverride = null,
        bool? isPackagedOverride = null,
        string? activeConfiguration = null)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            throw new ArgumentException("Project path must not be empty.", nameof(projectPath));
        }

        var projectDir = Path.GetDirectoryName(projectPath) ?? string.Empty;
        var language = InferLanguageFromProjectPath(projectPath);
        var projectMeta = ReadProjectFileMetadata(projectPath);

        var targetFramework = !string.IsNullOrWhiteSpace(targetFrameworkOverride)
            ? targetFrameworkOverride!
            : projectMeta.TargetFramework;

        var useWinUI = useWinUIOverride ?? projectMeta.UseWinUI;
        var isPackaged = isPackagedOverride ?? projectMeta.IsPackaged;

        var outputAssemblyPath = ResolveOutputAssemblyPath(
            projectPath,
            projectDir,
            targetFramework,
            projectMeta.AssemblyName,
            outputAssemblyPathOverride,
            outputPathOverride ?? projectMeta.OutputPath,
            activeConfiguration);

        return new ProjectContext(
            projectPath: projectPath,
            projectDirectory: projectDir,
            targetFramework: targetFramework,
            outputAssemblyPath: outputAssemblyPath,
            isPackaged: isPackaged,
            useWinUI: useWinUI,
            packageReferences: projectMeta.PackageReferences,
            language: language);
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
            if (codeWindow is IObjectWithSite objectWithSite &&
                _vsServiceProvider.GetService(typeof(IOleServiceProvider)) is IOleServiceProvider oleSp)
            {
                objectWithSite.SetSite(oleSp);
            }

            if (ErrorHandler.Failed(codeWindow.SetBuffer(textLines)))
            {
                return null;
            }

            if (codeWindow is IVsCodeWindowEx codeWindowEx)
            {
                var initView = new INITVIEW[1];
                initView[0].fSelectionMargin = 1;
                initView[0].fWidgetMargin = 1;
                initView[0].fVirtualSpace = 0;
                initView[0].fDragDropMove = 1;

                codeWindowEx.Initialize(
                    (uint)_codewindowbehaviorflags.CWB_DEFAULT,
                    VSUSERCONTEXTATTRIBUTEUSAGE.VSUC_Usage_Filter,
                    string.Empty,
                    string.Empty,
                    0,
                    initView);
            }

            return codeWindow;
        }
        finally
        {
            Marshal.Release(windowPtr);
        }
    }

    private ProjectContext? TryExtractProjectContext(IVsHierarchy? hierarchy)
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

        var activeConfigName = TryGetActiveConfigurationName(hierarchy);
        var targetFramework = GetBuildProperty(hierarchy, "TargetFramework", activeConfigName);
        var outputAssemblyPath = GetBuildProperty(hierarchy, "TargetPath", activeConfigName);
        var outputPath = GetBuildProperty(hierarchy, "OutputPath", activeConfigName);
        var useWinUIValue = GetBuildProperty(hierarchy, "UseWinUI", activeConfigName);
        var packageTypeValue = GetBuildProperty(hierarchy, "WindowsPackageType", activeConfigName);

        bool? useWinUI = !string.IsNullOrWhiteSpace(useWinUIValue)
            ? string.Equals(useWinUIValue, "true", StringComparison.OrdinalIgnoreCase)
            : null;
        bool? isPackaged = !string.IsNullOrWhiteSpace(packageTypeValue)
            ? !string.Equals(packageTypeValue, "None", StringComparison.OrdinalIgnoreCase)
            : null;

        return BuildProjectContext(
            projectPath!,
            targetFrameworkOverride: targetFramework,
            outputAssemblyPathOverride: outputAssemblyPath,
            outputPathOverride: outputPath,
            useWinUIOverride: useWinUI,
            isPackagedOverride: isPackaged,
            activeConfiguration: activeConfigName);
    }

    private string? TryGetActiveConfigurationName(IVsHierarchy hierarchy)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_vsServiceProvider?.GetService(typeof(SVsSolutionBuildManager)) is not IVsSolutionBuildManager buildManager)
        {
            return null;
        }

        var cfgArray = new IVsProjectCfg[1];
        if (ErrorHandler.Succeeded(buildManager.FindActiveProjectCfg(IntPtr.Zero, IntPtr.Zero, hierarchy, cfgArray)) &&
            cfgArray[0] is not null &&
            ErrorHandler.Succeeded(cfgArray[0].get_CanonicalName(out var canonicalName)) &&
            !string.IsNullOrWhiteSpace(canonicalName))
        {
            return canonicalName;
        }

        return null;
    }

    private static string? GetBuildProperty(IVsHierarchy hierarchy, string propertyName, string? activeConfigName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (hierarchy is not IVsBuildPropertyStorage propertyStorage)
        {
            return null;
        }

        // Try active configuration first, then unconditioned project/user properties.
        if (!string.IsNullOrWhiteSpace(activeConfigName) &&
            ErrorHandler.Succeeded(propertyStorage.GetPropertyValue(
                propertyName,
                activeConfigName,
                (uint)_PersistStorageType.PST_PROJECT_FILE,
                out var configValue)) &&
            !string.IsNullOrWhiteSpace(configValue))
        {
            return configValue;
        }

        if (ErrorHandler.Succeeded(propertyStorage.GetPropertyValue(
                propertyName,
                string.Empty,
                (uint)_PersistStorageType.PST_PROJECT_FILE,
                out var projectValue)) &&
            !string.IsNullOrWhiteSpace(projectValue))
        {
            return projectValue;
        }

        if (ErrorHandler.Succeeded(propertyStorage.GetPropertyValue(
                propertyName,
                activeConfigName ?? string.Empty,
                (uint)_PersistStorageType.PST_USER_FILE,
                out var userValue)) &&
            !string.IsNullOrWhiteSpace(userValue))
        {
            return userValue;
        }

        return null;
    }

    private static string ResolveOutputAssemblyPath(
        string projectPath,
        string projectDir,
        string targetFramework,
        string? assemblyName,
        string? targetPathOverride,
        string? outputPath,
        string? activeConfiguration)
    {
        if (!string.IsNullOrWhiteSpace(targetPathOverride))
        {
            var candidate = Path.IsPathRooted(targetPathOverride)
                ? targetPathOverride!
                : Path.Combine(projectDir, targetPathOverride!);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var effectiveAssemblyName = !string.IsNullOrWhiteSpace(assemblyName)
            ? assemblyName!
            : Path.GetFileNameWithoutExtension(projectPath);

        if (string.IsNullOrWhiteSpace(effectiveAssemblyName) || string.IsNullOrWhiteSpace(projectDir))
        {
            return targetPathOverride ?? string.Empty;
        }

        var dllFileName = effectiveAssemblyName + ".dll";

        // 1. Check explicit OutputPath if provided.
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            var outputBase = Path.IsPathRooted(outputPath)
                ? outputPath!
                : Path.Combine(projectDir, outputPath!);
            var direct = Path.Combine(outputBase, dllFileName);
            if (File.Exists(direct))
            {
                return direct;
            }

            if (!string.IsNullOrWhiteSpace(targetFramework))
            {
                var withTfm = Path.Combine(outputBase, targetFramework, dllFileName);
                if (File.Exists(withTfm))
                {
                    return withTfm;
                }
            }
        }

        // 2. Probe standard MSBuild bin output layouts (including WinUI 3 platform & RID folders).
        ParseConfigurationAndPlatform(activeConfiguration, out var preferredConfig, out var preferredPlatform);

        var configs = preferredConfig is not null
            ? new[] { preferredConfig, "Debug", "Release" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : new[] { "Debug", "Release" };

        var platforms = preferredPlatform is not null
            ? new[] { preferredPlatform, string.Empty, "x64", "ARM64", "x86" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : new[] { string.Empty, "x64", "ARM64", "x86" };

        var rids = new[] { string.Empty, "win-x64", "win-arm64", "win-x86" };

        var binDir = Path.Combine(projectDir, "bin");
        if (Directory.Exists(binDir))
        {
            foreach (var config in configs)
            {
                foreach (var platform in platforms)
                {
                    var baseDir = string.IsNullOrEmpty(platform)
                        ? Path.Combine(binDir, config)
                        : Path.Combine(binDir, platform, config);

                    if (!string.IsNullOrWhiteSpace(targetFramework))
                    {
                        foreach (var rid in rids)
                        {
                            var probe = string.IsNullOrEmpty(rid)
                                ? Path.Combine(baseDir, targetFramework, dllFileName)
                                : Path.Combine(baseDir, targetFramework, rid, dllFileName);
                            if (File.Exists(probe))
                            {
                                return probe;
                            }
                        }
                    }

                    var flatProbe = Path.Combine(baseDir, dllFileName);
                    if (File.Exists(flatProbe))
                    {
                        return flatProbe;
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(targetPathOverride))
        {
            return targetPathOverride!;
        }

        return !string.IsNullOrWhiteSpace(targetFramework)
            ? Path.Combine(binDir, configs[0], targetFramework, dllFileName)
            : Path.Combine(binDir, configs[0], dllFileName);
    }

    private static void ParseConfigurationAndPlatform(
        string? canonicalConfig,
        out string? configuration,
        out string? platform)
    {
        configuration = null;
        platform = null;
        if (string.IsNullOrWhiteSpace(canonicalConfig))
        {
            return;
        }

        var parts = canonicalConfig!.Split('|');
        if (parts.Length >= 1 && !string.IsNullOrWhiteSpace(parts[0]))
        {
            configuration = parts[0].Trim();
        }

        if (parts.Length >= 2 &&
            !string.IsNullOrWhiteSpace(parts[1]) &&
            !string.Equals(parts[1].Trim(), "AnyCPU", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parts[1].Trim(), "Any CPU", StringComparison.OrdinalIgnoreCase))
        {
            platform = parts[1].Trim();
        }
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

    private static ProjectFileMetadata ReadProjectFileMetadata(string projectPath)
    {
        if (!File.Exists(projectPath))
        {
            return ProjectFileMetadata.Empty;
        }

        try
        {
            var doc = XDocument.Load(projectPath);
            var targetFramework = FindFirstProperty(doc, "TargetFramework");
            if (string.IsNullOrWhiteSpace(targetFramework))
            {
                var targetFrameworks = FindFirstProperty(doc, "TargetFrameworks");
                if (!string.IsNullOrWhiteSpace(targetFrameworks))
                {
                    targetFramework = targetFrameworks!
                        .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                        .FirstOrDefault()?.Trim() ?? string.Empty;
                }
            }

            var assemblyName = FindFirstProperty(doc, "AssemblyName");
            var outputPath = FindFirstProperty(doc, "OutputPath");
            var useWinUI = string.Equals(FindFirstProperty(doc, "UseWinUI"), "true", StringComparison.OrdinalIgnoreCase);
            var isPackaged = !string.Equals(FindFirstProperty(doc, "WindowsPackageType"), "None", StringComparison.OrdinalIgnoreCase);

            var packageRefs = doc.Descendants()
                .Where(e => string.Equals(e.Name.LocalName, "PackageReference", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Attribute("Include")?.Value ?? e.Attribute("Update")?.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return new ProjectFileMetadata(
                targetFramework ?? string.Empty,
                assemblyName,
                outputPath,
                useWinUI,
                isPackaged,
                packageRefs);
        }
        catch
        {
            return ProjectFileMetadata.Empty;
        }
    }

    private static string? FindFirstProperty(XDocument doc, string propertyName) =>
        doc.Descendants()
            .Where(e => string.Equals(e.Name.LocalName, propertyName, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Value?.Trim())
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static IReadOnlyList<IXamlFrameworkProvider> CreateDefaultProviders()
    {
        var extensionDir = Path.GetDirectoryName(typeof(XamlDesignerEditorFactory).Assembly.Location) ?? AppDomain.CurrentDomain.BaseDirectory;
        var hostExePath = Path.Combine(extensionDir, "DesignHost", "XamlDesigner.WinUI3.DesignHost.exe");
        return new IXamlFrameworkProvider[]
        {
            new WinUI3FrameworkProvider(hostExePath)
        };
    }

    private sealed class ProjectFileMetadata
    {
        public static readonly ProjectFileMetadata Empty = new(
            string.Empty,
            null,
            null,
            false,
            true,
            Array.Empty<string>());

        public ProjectFileMetadata(
            string targetFramework,
            string? assemblyName,
            string? outputPath,
            bool useWinUI,
            bool isPackaged,
            IReadOnlyList<string> packageReferences)
        {
            TargetFramework = targetFramework;
            AssemblyName = assemblyName;
            OutputPath = outputPath;
            UseWinUI = useWinUI;
            IsPackaged = isPackaged;
            PackageReferences = packageReferences;
        }

        public string TargetFramework { get; }
        public string? AssemblyName { get; }
        public string? OutputPath { get; }
        public bool UseWinUI { get; }
        public bool IsPackaged { get; }
        public IReadOnlyList<string> PackageReferences { get; }
    }
}
