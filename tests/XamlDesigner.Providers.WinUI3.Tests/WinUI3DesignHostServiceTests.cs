using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Protocol.Rpc;
using XamlDesigner.WinUI3.DesignHost;
using Xunit;

namespace XamlDesigner.Providers.WinUI3.Tests;

public sealed class WinUI3DesignHostServiceTests
{
    [Fact]
    public void TryExtractAppResourcesXaml_PreservesApplicationRootXmlnsPrefixes()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), "xd-app-" + Guid.NewGuid().ToString("N") + ".xaml");
        try
        {
            const string appXaml = """
                <Application
                    x:Class="MyApp.App"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:local="using:MyApp.Controls">
                    <Application.Resources>
                        <ResourceDictionary>
                            <Style x:Key="CustomStyle" TargetType="local:MyControl" />
                        </ResourceDictionary>
                    </Application.Resources>
                </Application>
                """;
            File.WriteAllText(tempFile, appXaml);

            var diagnostics = new List<DesignDiagnostic>();
            var extracted = WinUI3DesignHostService.TryExtractAppResourcesXaml(tempFile, diagnostics);

            Assert.Empty(diagnostics);
            Assert.NotNull(extracted);

            var parsed = XElement.Parse(extracted!);
            Assert.Equal("ResourceDictionary", parsed.Name.LocalName);
            Assert.Equal("using:MyApp.Controls", parsed.GetNamespaceOfPrefix("local")?.NamespaceName);
            Assert.Equal("http://schemas.microsoft.com/winfx/2006/xaml", parsed.GetNamespaceOfPrefix("x")?.NamespaceName);
            Assert.Contains("TargetType=\"local:MyControl\"", extracted, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void TryExtractAppResourcesXaml_MissingOrMalformedFile_ReturnsNullWithWarningDiagnostic()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), "xd-missing-" + Guid.NewGuid().ToString("N") + ".xaml");
        var missingDiags = new List<DesignDiagnostic>();
        Assert.Null(WinUI3DesignHostService.TryExtractAppResourcesXaml(missingPath, missingDiags));
        Assert.Single(missingDiags);
        Assert.Equal(DiagnosticSeverity.Warning, missingDiags[0].Severity);

        var malformedPath = Path.Combine(Path.GetTempPath(), "xd-bad-" + Guid.NewGuid().ToString("N") + ".xaml");
        try
        {
            File.WriteAllText(malformedPath, "<Application><Application.Resources><Broken></Application>");
            var badDiags = new List<DesignDiagnostic>();
            Assert.Null(WinUI3DesignHostService.TryExtractAppResourcesXaml(malformedPath, badDiags));
            Assert.Single(badDiags);
            Assert.Equal(DiagnosticSeverity.Warning, badDiags[0].Severity);
            Assert.True(badDiags[0].Line > 0);
        }
        finally
        {
            if (File.Exists(malformedPath))
            {
                File.Delete(malformedPath);
            }
        }
    }

    [Fact]
    public void PrepareHostXamlWithAppResources_InjectsResourcesBeforeXamlLoad()
    {
        const string appDict = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <SolidColorBrush x:Key="BrandBrush" Color="CornflowerBlue" />
            </ResourceDictionary>
            """;

        const string hostXamlNoResources = """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Button Background="{StaticResource BrandBrush}" Content="Click" />
            </Grid>
            """;

        var injected = WinUI3DesignHostService.PrepareHostXamlWithAppResources(hostXamlNoResources, appDict);
        var doc = XDocument.Parse(injected);
        var firstChild = doc.Root!.Elements().First();
        Assert.Equal("Grid.Resources", firstChild.Name.LocalName);
        Assert.Contains("BrandBrush", injected, StringComparison.Ordinal);

        const string hostXamlWithExistingResources = """
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid.Resources>
                    <SolidColorBrush x:Key="LocalBrush" Color="Red" />
                </Grid.Resources>
                <Button Background="{StaticResource BrandBrush}" Foreground="{StaticResource LocalBrush}" />
            </Grid>
            """;

        var merged = WinUI3DesignHostService.PrepareHostXamlWithAppResources(hostXamlWithExistingResources, appDict);
        Assert.Contains("ResourceDictionary.MergedDictionaries", merged, StringComparison.Ordinal);
        Assert.Contains("BrandBrush", merged, StringComparison.Ordinal);
        Assert.Contains("LocalBrush", merged, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractDiagnosticFromException_ExtractsLineAndColumnFromXmlAndComExceptions()
    {
        var xmlEx = new XmlException("Unexpected end of file.", null, lineNumber: 14, linePosition: 9);
        var xmlDiag = WinUI3DesignHostService.ExtractDiagnosticFromException(xmlEx);
        Assert.Equal(DiagnosticSeverity.Error, xmlDiag.Severity);
        Assert.Equal(14, xmlDiag.Line);
        Assert.Equal(9, xmlDiag.Column);

        var comEx = new COMException("XAML parsing failed: Cannot find resource [Line: 12 Position: 5]", unchecked((int)0x802B000A));
        var comDiag = WinUI3DesignHostService.ExtractDiagnosticFromException(comEx);
        Assert.Equal(DiagnosticSeverity.Error, comDiag.Severity);
        Assert.Equal(12, comDiag.Line);
        Assert.Equal(5, comDiag.Column);
        Assert.Contains("0x802B000A", comDiag.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Program_TryParseArguments_ParsesValidAndRejectsInvalidCliArgs()
    {
        var ok = Program.TryParseArguments(
            new[] { "--pipe", "pipe-1", "--mmf", "mmf-1", "--project-dir", "C:\\app", "--app-xaml", "C:\\app\\App.xaml", "--pri", "C:\\app\\resources.pri" },
            out var opts,
            out var err);

        Assert.True(ok);
        Assert.Equal(string.Empty, err);
        Assert.Equal("pipe-1", opts.PipeName);
        Assert.Equal("mmf-1", opts.MmfName);
        Assert.Equal("C:\\app", opts.ProjectDirectory);
        Assert.Equal("C:\\app\\App.xaml", opts.AppXamlPath);
        Assert.Equal("C:\\app\\resources.pri", opts.PriPath);

        Assert.False(Program.TryParseArguments(new[] { "--mmf", "mmf-1" }, out _, out var missingPipeErr));
        Assert.Contains("--pipe", missingPipeErr, StringComparison.Ordinal);

        Assert.False(Program.TryParseArguments(new[] { "--pipe", "pipe-1" }, out _, out var missingMmfErr));
        Assert.Contains("--mmf", missingMmfErr, StringComparison.Ordinal);

        Assert.False(Program.TryParseArguments(new[] { "--pipe", "pipe-1", "--mmf" }, out _, out var danglingErr));
        Assert.Contains("--mmf", danglingErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resilience_BrokenAppXamlAndConsecutiveRenderCalls_ReturnDiagnosticsWithoutCrashingHost()
    {
        var shutdownInvoked = false;
        using var service = new WinUI3DesignHostService(
            defaultMmfName: "xd-test-mmf-" + Guid.NewGuid().ToString("N"),
            onShutdownRequested: () => shutdownInvoked = true);

        var missingAppXaml = Path.Combine(Path.GetTempPath(), "xd-nonexistent-" + Guid.NewGuid().ToString("N") + ".xaml");
        var caps = await service.InitializeAsync(
            new HostInitRequest("C:\\temp", missingAppXaml, null, null),
            CancellationToken.None);

        Assert.Equal("winui3", caps.FrameworkId);
        Assert.True(caps.SupportsAppResources);

        // 1. Raw <Window> root should return a clear diagnostic without throwing.
        var windowResult = await service.RenderXamlAsync(
            new RenderXamlRequest("<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Grid /></Window>", 800, 600, 1.0, "Dark", "mmf-a"),
            CancellationToken.None);
        Assert.False(windowResult.Success);
        Assert.Contains(windowResult.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("<Window>", StringComparison.Ordinal));
        Assert.Contains(windowResult.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);

        // 2. Empty XAML returns a structured diagnostic without crashing.
        var emptyResult = await service.RenderXamlAsync(
            new RenderXamlRequest("   ", 800, 600, 1.0, "Dark", "mmf-a"),
            CancellationToken.None);
        Assert.False(emptyResult.Success);
        Assert.Contains(emptyResult.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        // 3. Subsequent render call with valid <Grid> XAML does not throw even if WinUI runtime is unavailable in headless CI.
        var gridResult = await service.RenderXamlAsync(
            new RenderXamlRequest("<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Button Content=\"Hi\" /></Grid>", 800, 600, 1.0, "Light", "mmf-a"),
            CancellationToken.None);
        if (!gridResult.Success)
        {
            Assert.NotEmpty(gridResult.Diagnostics);
            Assert.Contains(gridResult.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        }

        // 4. Service remains alive and responsive for DiscoverControlsAsync and ShutdownAsync.
        var catalog = await service.DiscoverControlsAsync(CancellationToken.None);
        Assert.NotEmpty(catalog.Controls);

        await service.ShutdownAsync(CancellationToken.None);
        Assert.True(shutdownInvoked);
    }
}
