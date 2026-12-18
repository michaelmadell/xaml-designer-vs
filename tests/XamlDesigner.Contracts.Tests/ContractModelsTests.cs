using XamlDesigner.Contracts.Extensibility;
using XamlDesigner.Contracts.Geometry;
using XamlDesigner.Contracts.Rendering;
using Xunit;

namespace XamlDesigner.Contracts.Tests;

public class ContractModelsTests
{
    [Fact]
    public void DesignRect_Contains_IncludesBoundsAndExcludesEmptyRect()
    {
        var rect = new DesignRect(10, 20, 100, 50);
        Assert.True(rect.Contains(10, 20));
        Assert.True(rect.Contains(110, 70));
        Assert.False(rect.Contains(111, 70));
        Assert.False(new DesignRect(10, 20, 0, 50).Contains(10, 20));
    }

    [Fact]
    public void DesignRect_IsEmpty_DetectsNonPositiveAndNaNDimensions()
    {
        Assert.True(DesignRect.Empty.IsEmpty);
        Assert.True(new DesignRect(0, 0, -5, 10).IsEmpty);
        Assert.True(new DesignRect(0, 0, double.NaN, 10).IsEmpty);
        Assert.False(new DesignRect(0, 0, double.NaN, 10).Contains(0, 0));
        Assert.Equal(new DesignRect(10, 20, 30, 40), new DesignRect(10, 20, 30, 40));
    }

    [Fact]
    public void TextSpan_RejectsNegativeStartOrLength()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextSpan(-1, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextSpan(0, -1));
        Assert.Equal(15, new TextSpan(10, 5).End);
    }

    [Fact]
    public void RenderResult_DefaultsEmptyDiagnostics()
    {
        var result = RenderResult.Failure(new[] { new DesignDiagnostic(DiagnosticSeverity.Error, "Parse error", 3, 5) });
        Assert.False(result.Success);
        Assert.Single(result.Diagnostics);
        Assert.Equal(3, result.Diagnostics[0].Line);

        var emptyFailure = RenderResult.Failure(null);
        Assert.Empty(emptyFailure.Diagnostics);
        Assert.Null(emptyFailure.RootNode);

        var success = new RenderResult(true, 1, 800, 600, 1.0, null, null);
        Assert.Empty(success.Diagnostics);
    }

    [Fact]
    public void VisualNodeInfo_And_ExtensibilityModels_DefaultCollectionsToEmpty()
    {
        var node = new VisualNodeInfo("0", "Grid", null, new TextSpan(0, 10), new DesignRect(0, 0, 800, 600), LayoutContainerKind.Grid, null);
        Assert.Empty(node.Children);

        var ctx = new ProjectContext("App.csproj", "C:\\App", "net8.0-windows10.0.19041.0", "App.dll", true, true, null, "C#");
        Assert.Empty(ctx.PackageReferences);

        var control = new ControlMetadata("Button", "Button", "Common", "http://schemas.microsoft.com/winfx/2006/xaml/presentation", "<Button />");
        Assert.Empty(control.Properties);
        Assert.False(control.IsContainer);

        var adorner = new AdornerDescriptor("a1", "Badge", "Grid", new DesignRect(0, 0, 20, 20));
        Assert.Null(adorner.CommandName);
    }
}
