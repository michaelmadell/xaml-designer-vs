using XamlDesigner.Contracts.Geometry;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Core.Xaml;
using Xunit;

namespace XamlDesigner.Core.Tests;

public class XamlSourceParserTests
{
    [Fact]
    public void Parse_AssignsDeterministicDesignIdsAndExtractsDesignDimensions()
    {
        var xaml = """
            <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                  xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                  mc:Ignorable="d" d:DesignWidth="800" d:DesignHeight="600">
                <Grid><Button Content="OK" /></Grid>
            </Page>
            """;
        var doc = XamlSourceParser.Parse(xaml);
        Assert.Empty(doc.Diagnostics);
        Assert.Equal(800, doc.DesignWidth);
        Assert.Equal(600, doc.DesignHeight);
        Assert.Equal("0", doc.Root!.DesignId);
        Assert.Equal("0.0", doc.Root.Children[0].DesignId);
        Assert.Equal("0.0.0", doc.Root.Children[0].Children[0].DesignId);
    }

    [Fact]
    public void Parse_MalformedXamlMidKeystroke_ReturnsDiagnosticsWithoutThrowing()
    {
        // Review Focus #1
        var malformed = "<Page><Grid><Button Content=\"Hello\" ";
        var doc = XamlSourceParser.Parse(malformed);
        Assert.NotEmpty(doc.Diagnostics);
        Assert.NotNull(doc.Root);
    }

    [Fact]
    public void Parse_PreservesExactSpansPrefixesAttributesAndSupportsFindById()
    {
        var xaml = """
            <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:controls="using:MyApp.Controls">
                <Grid x:Name="RootGrid">
                    <controls:Badge Text="New" />
                </Grid>
            </Page>
            """;

        var doc = XamlSourceParser.Parse(xaml);

        Assert.NotNull(doc.Root);
        Assert.Equal("Page", doc.Root!.LocalName);
        Assert.Null(doc.Root.Prefix);
        Assert.False(doc.Root.IsSelfClosing);

        var grid = doc.FindById("0.0");
        Assert.NotNull(grid);
        Assert.Equal("Grid", grid!.LocalName);
        Assert.False(grid.IsSelfClosing);
        Assert.True(grid.AttributeSpans.ContainsKey("x:Name"));
        Assert.StartsWith("<Grid", xaml.Substring(grid.StartTagSpan.Start, grid.StartTagSpan.Length));
        Assert.EndsWith("</Grid>", xaml.Substring(grid.FullSpan.Start, grid.FullSpan.Length));

        var badge = doc.FindById("0.0.0");
        Assert.NotNull(badge);
        Assert.Equal("Badge", badge!.LocalName);
        Assert.Equal("controls", badge.Prefix);
        Assert.True(badge.IsSelfClosing);
        Assert.Equal("Text=\"New\"", xaml.Substring(badge.AttributeSpans["Text"].Start, badge.AttributeSpans["Text"].Length));

        Assert.Null(doc.FindById("0.99"));
        Assert.Null(doc.FindById(""));
    }

    [Fact]
    public void Parse_EmptyOrWhitespace_ReturnsErrorDiagnosticWithoutRoot()
    {
        var doc = XamlSourceParser.Parse("   \r\n  ");
        Assert.Null(doc.Root);
        Assert.NotEmpty(doc.Diagnostics);
        Assert.Contains(doc.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Parse_MalformedXaml_MapsOneBasedLineAndColumnOnDiagnostics()
    {
        var xaml = "<Page>\n  <Grid>\n    <Button Content=\"unclosed\n  </Grid>\n</Page>";
        var doc = XamlSourceParser.Parse(xaml);

        Assert.NotEmpty(doc.Diagnostics);
        Assert.All(doc.Diagnostics, d =>
        {
            Assert.True(d.Line >= 1);
            Assert.True(d.Column >= 1);
        });
    }

    [Fact]
    public void Parse_ExtractsDesignDimensionsWithCustomBlendPrefix()
    {
        var xaml = """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:des="http://schemas.microsoft.com/expression/blend/2008"
                         xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
                         mc:Ignorable="des" des:DesignWidth="480.5" des:DesignHeight="320">
                <Grid />
            </UserControl>
            """;

        var doc = XamlSourceParser.Parse(xaml);
        Assert.Empty(doc.Diagnostics);
        Assert.Equal(480.5, doc.DesignWidth);
        Assert.Equal(320, doc.DesignHeight);
    }
}
