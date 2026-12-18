using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Providers.WinUI3;
using Xunit;

namespace XamlDesigner.Providers.WinUI3.Tests;

public sealed class WinUI3FrameworkProviderTests
{
    [Fact]
    public void MetadataProperties_ReturnExpectedWinUI3Values()
    {
        var provider = new WinUI3FrameworkProvider("C:\\host\\WinUI3.DesignHost.exe");

        Assert.Equal("winui3", provider.FrameworkId);
        Assert.Equal("WinUI 3", provider.DisplayName);
        Assert.Equal("http://schemas.microsoft.com/winfx/2006/xaml/presentation", provider.DefaultXmlNamespace);
    }

    [Theory]
    [InlineData("C#", true, true, true)]   // Packaged MSIX C# WinUI 3
    [InlineData("C#", false, true, true)]  // Unpackaged C# WinUI 3
    [InlineData("C++", true, true, false)] // C++/WinRT deferred in v1
    [InlineData("C#", false, false, false)] // Plain WPF / non-WinUI
    public void CanHandleProject_MatchesOnlyCSharpWinUI3Projects(string lang, bool packaged, bool useWinUI, bool expected)
    {
        var provider = new WinUI3FrameworkProvider("C:\\host\\WinUI3.DesignHost.exe");
        var ctx = new ProjectContext("C:\\app\\App.csproj", "C:\\app", "net8.0-windows10.0.19041.0", "C:\\app\\bin\\App.dll", packaged, useWinUI, Array.Empty<string>(), lang);
        Assert.Equal(expected, provider.CanHandleProject(ctx));
    }

    [Fact]
    public void CanHandleProject_MatchesWhenWindowsAppSdkPackageReferencedEvenIfUseWinUIIsFalse()
    {
        var provider = new WinUI3FrameworkProvider("C:\\host\\WinUI3.DesignHost.exe");
        var ctx = new ProjectContext(
            "C:\\app\\App.csproj",
            "C:\\app",
            "net8.0-windows10.0.19041.0",
            "C:\\app\\bin\\App.dll",
            isPackaged: false,
            useWinUI: false,
            packageReferences: new[] { "Microsoft.WindowsAppSDK" },
            language: "C#");

        Assert.True(provider.CanHandleProject(ctx));
    }

    [Fact]
    public void CanHandleProject_RejectsCppEvenWhenWindowsAppSdkPackageReferenced()
    {
        var provider = new WinUI3FrameworkProvider("C:\\host\\WinUI3.DesignHost.exe");
        var ctx = new ProjectContext(
            "C:\\app\\App.vcxproj",
            "C:\\app",
            "native",
            "C:\\app\\bin\\App.exe",
            isPackaged: true,
            useWinUI: true,
            packageReferences: new[] { "Microsoft.WindowsAppSDK" },
            language: "C++");

        Assert.False(provider.CanHandleProject(ctx));
    }

    [Fact]
    public void GetHostLaunchSpec_SetsUnbuiltFallbackWhenOutputAssemblyMissing()
    {
        var provider = new WinUI3FrameworkProvider("C:\\host\\WinUI3.DesignHost.exe");
        var ctx = new ProjectContext("C:\\app\\App.csproj", "C:\\app", "net8.0-windows10.0.19041.0", "C:\\nonexistent\\App.dll", false, true, Array.Empty<string>(), "C#");
        var spec = provider.GetHostLaunchSpec(ctx, "pipe1", "mmf1");
        Assert.True(spec.IsUnbuiltFallback);
        Assert.Contains("--pipe pipe1", spec.Arguments);
        Assert.Contains("--mmf mmf1", spec.Arguments);
        Assert.Equal("C:\\host\\WinUI3.DesignHost.exe", spec.ExecutablePath);
    }

    [Fact]
    public void GetHostLaunchSpec_DisablesFallbackAndDiscoversAppXamlAndPriWhenBuilt()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "xd-winui3-test-" + Guid.NewGuid().ToString("N"));
        var binDir = Path.Combine(tempRoot, "bin");
        Directory.CreateDirectory(binDir);

        try
        {
            var appXamlPath = Path.Combine(tempRoot, "App.xaml");
            var outputDllPath = Path.Combine(binDir, "App.dll");
            var priPath = Path.Combine(binDir, "resources.pri");
            File.WriteAllText(appXamlPath, "<Application />");
            File.WriteAllBytes(outputDllPath, Array.Empty<byte>());
            File.WriteAllBytes(priPath, Array.Empty<byte>());

            var provider = new WinUI3FrameworkProvider("C:\\host\\WinUI3.DesignHost.exe");
            var ctx = new ProjectContext(
                Path.Combine(tempRoot, "App.csproj"),
                tempRoot,
                "net8.0-windows10.0.19041.0",
                outputDllPath,
                isPackaged: false,
                useWinUI: true,
                packageReferences: new[] { "Microsoft.WindowsAppSDK" },
                language: "C#");

            var spec = provider.GetHostLaunchSpec(ctx, "pipe2", "mmf2");

            Assert.False(spec.IsUnbuiltFallback);
            Assert.Contains("--pipe pipe2", spec.Arguments);
            Assert.Contains("--mmf mmf2", spec.Arguments);
            Assert.Contains("--project-dir", spec.Arguments);
            Assert.Contains("--app-xaml", spec.Arguments);
            Assert.Contains(appXamlPath, spec.Arguments);
            Assert.Contains("--pri", spec.Arguments);
            Assert.Contains(priPath, spec.Arguments);
            Assert.Equal(tempRoot, spec.WorkingDirectory);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void GetBuiltInControls_ContainsCoreWinUI3Controls()
    {
        var provider = new WinUI3FrameworkProvider("C:\\host\\WinUI3.DesignHost.exe");
        var controls = provider.GetBuiltInControls();

        var expectedNames = new[]
        {
            "Button",
            "TextBlock",
            "TextBox",
            "Grid",
            "StackPanel",
            "Canvas",
            "Border",
            "CheckBox",
            "ComboBox",
            "ListView"
        };

        foreach (var name in expectedNames)
        {
            Assert.Contains(controls, c => string.Equals(c.DisplayName, name, StringComparison.Ordinal));
        }

        Assert.All(controls, c =>
        {
            Assert.Equal(provider.DefaultXmlNamespace, c.XmlNamespace);
            Assert.False(string.IsNullOrWhiteSpace(c.DefaultXamlSnippet));
        });

        Assert.True(controls.Single(c => c.DisplayName == "Grid").IsContainer);
        Assert.True(controls.Single(c => c.DisplayName == "StackPanel").IsContainer);
        Assert.True(controls.Single(c => c.DisplayName == "Canvas").IsContainer);
        Assert.True(controls.Single(c => c.DisplayName == "Border").IsContainer);
        Assert.False(controls.Single(c => c.DisplayName == "Button").IsContainer);
    }
}
