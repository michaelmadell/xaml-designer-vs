using System.IO;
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

    [Fact]
    public void BuildProjectContext_ResolvesBuiltWinUIAssemblyWhenTargetPathMissing()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "xd-ctx-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            var csprojPath = Path.Combine(tempRoot, "SampleApp.csproj");
            File.WriteAllText(
                csprojPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
                    <UseWinUI>true</UseWinUI>
                    <WindowsPackageType>None</WindowsPackageType>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Microsoft.WindowsAppSDK" Version="1.6.240923002" />
                  </ItemGroup>
                </Project>
                """);

            var outputDir = Path.Combine(tempRoot, "bin", "x64", "Debug", "net8.0-windows10.0.19041.0", "win-x64");
            Directory.CreateDirectory(outputDir);
            var builtDll = Path.Combine(outputDir, "SampleApp.dll");
            File.WriteAllBytes(builtDll, Array.Empty<byte>());

            var context = XamlDesignerEditorFactory.BuildProjectContext(
                csprojPath,
                activeConfiguration: "Debug|x64");

            Assert.Equal("C#", context.Language);
            Assert.True(context.UseWinUI);
            Assert.False(context.IsPackaged);
            Assert.Equal("net8.0-windows10.0.19041.0", context.TargetFramework);
            Assert.Equal(builtDll, context.OutputAssemblyPath);
            Assert.Contains("Microsoft.WindowsAppSDK", context.PackageReferences);

            var provider = new WinUI3FrameworkProvider("host.exe");
            var spec = provider.GetHostLaunchSpec(context, "pipe", "mmf");
            Assert.False(spec.IsUnbuiltFallback);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
