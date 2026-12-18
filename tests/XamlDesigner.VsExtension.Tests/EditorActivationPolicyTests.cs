using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Providers.WinUI3;
using XamlDesigner.VsExtension.Editor;
using Xunit;

namespace XamlDesigner.VsExtension.Tests;

public sealed class EditorActivationPolicyTests
{
    [Fact]
    public void ResolveProvider_ReturnsWinUIProviderOnlyWhenEnabledAndSupported()
    {
        var providers = new IXamlFrameworkProvider[] { new WinUI3FrameworkProvider("host.exe") };
        var winuiCtx = new ProjectContext("App.csproj", "C:\\App", "net8.0-windows10.0.19041.0", "App.dll", true, true, Array.Empty<string>(), "C#");
        var wpfCtx = new ProjectContext("Wpf.csproj", "C:\\Wpf", "net8.0-windows", "Wpf.dll", false, false, Array.Empty<string>(), "C#");

        Assert.NotNull(EditorActivationPolicy.ResolveProvider(winuiCtx, enableDefaultDesigner: true, providers));
        Assert.Null(EditorActivationPolicy.ResolveProvider(winuiCtx, enableDefaultDesigner: false, providers));
        Assert.Null(EditorActivationPolicy.ResolveProvider(wpfCtx, enableDefaultDesigner: true, providers));
    }

    [Fact]
    public void ResolveProvider_ReturnsNullForCppWinUIAndNullInputs()
    {
        var providers = new IXamlFrameworkProvider[] { new WinUI3FrameworkProvider("host.exe") };
        var cppWinuiCtx = new ProjectContext("CppApp.vcxproj", "C:\\CppApp", "native", "CppApp.exe", true, true, Array.Empty<string>(), "C++");

        Assert.Null(EditorActivationPolicy.ResolveProvider(cppWinuiCtx, enableDefaultDesigner: true, providers));
        Assert.Null(EditorActivationPolicy.ResolveProvider(null!, enableDefaultDesigner: true, providers));
        Assert.Null(EditorActivationPolicy.ResolveProvider(cppWinuiCtx, enableDefaultDesigner: true, Array.Empty<IXamlFrameworkProvider>()));
    }
}
