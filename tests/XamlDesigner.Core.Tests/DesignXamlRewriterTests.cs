using System.Xml.Linq;
using XamlDesigner.Core.Xaml;
using Xunit;

namespace XamlDesigner.Core.Tests;

public class DesignXamlRewriterTests
{
    [Fact]
    public void RewriteForHost_RewritesWindowRootAndStripsXClassXBindAndEvents()
    {
        // Review Focus #1
        var xaml = """
            <Window x:Class="MyApp.MainWindow"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid>
                    <Button Content="{x:Bind ViewModel.Title, Converter={StaticResource Conv}, Mode=TwoWay}" Click="OnClick" />
                </Grid>
            </Window>
            """;
        var rewritten = DesignXamlRewriter.RewriteForHost(xaml);
        Assert.Equal("Window", rewritten.OriginalRootType);
        Assert.DoesNotContain("<Window", rewritten.HostXaml);
        Assert.DoesNotContain("x:Class", rewritten.HostXaml);
        Assert.DoesNotContain("x:Bind", rewritten.HostXaml);
        Assert.DoesNotContain("Click=", rewritten.HostXaml);
        Assert.Contains("<Grid", rewritten.HostXaml);
        Assert.True(rewritten.DesignIdToSpan.ContainsKey("0.0.0"));
    }

    [Fact]
    public void RewriteForHost_PreservesPageAndUserControlRootsAndStripsXClass()
    {
        var pageXaml = """
            <Page x:Class="MyApp.HomePage"
                  xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <StackPanel Loaded="OnLoaded">
                    <TextBox Text="{x:Bind Name, Mode=OneWay}" TextChanged="OnTextChanged" />
                </StackPanel>
            </Page>
            """;

        var rewritten = DesignXamlRewriter.RewriteForHost(pageXaml);
        Assert.Equal("Page", rewritten.OriginalRootType);
        Assert.StartsWith("<Page", rewritten.HostXaml.TrimStart());
        Assert.EndsWith("</Page>", rewritten.HostXaml.TrimEnd());
        Assert.DoesNotContain("x:Class", rewritten.HostXaml);
        Assert.DoesNotContain("Loaded=", rewritten.HostXaml);
        Assert.DoesNotContain("x:Bind", rewritten.HostXaml);
        Assert.DoesNotContain("TextChanged=", rewritten.HostXaml);
        Assert.Contains("Tag=\"__xd:0.0\"", rewritten.HostXaml);
        Assert.Contains("Tag=\"__xd:0.0.0\"", rewritten.HostXaml);
    }

    [Fact]
    public void RewriteForHost_PreservesExistingTagAndDoesNotTagPropertyElementsOrDefinitions()
    {
        var xaml = """
            <UserControl x:Class="MyApp.CardView"
                         xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Grid>
                    <Grid.RowDefinitions>
                        <RowDefinition Height="Auto" />
                    </Grid.RowDefinitions>
                    <Button Tag="KeepMe" Content="Save" />
                    <TextBlock Text="Info" />
                </Grid>
            </UserControl>
            """;

        var rewritten = DesignXamlRewriter.RewriteForHost(xaml);
        Assert.Equal("UserControl", rewritten.OriginalRootType);
        Assert.Contains("Tag=\"KeepMe\"", rewritten.HostXaml);
        Assert.DoesNotContain("<Grid.RowDefinitions Tag=", rewritten.HostXaml);
        Assert.DoesNotContain("<RowDefinition Tag=", rewritten.HostXaml);
        Assert.Contains("Tag=\"__xd:0.0.2\"", rewritten.HostXaml);
    }

    [Fact]
    public void RewriteForHost_SelfClosingWindowRoot_RewritesToSelfClosingGrid()
    {
        var xaml = """
            <Window x:Class="MyApp.EmptyWindow"
                    Title="Empty"
                    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" />
            """;

        var rewritten = DesignXamlRewriter.RewriteForHost(xaml);
        Assert.Equal("Window", rewritten.OriginalRootType);
        Assert.DoesNotContain("<Window", rewritten.HostXaml);
        Assert.DoesNotContain("Title=", rewritten.HostXaml);
        Assert.Contains("<Grid", rewritten.HostXaml);
        Assert.EndsWith("/>", rewritten.HostXaml.TrimEnd());
        _ = XDocument.Parse(rewritten.HostXaml);
    }

    [Fact]
    public void RewriteForHost_MixedLineAttributeStripping_ProducesValidXmlAndPreservesComments()
    {
        var xaml = """
            <?xml version="1.0" encoding="utf-8"?>
            <!-- Header comment -->
            <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <StackPanel>
                    <Button
                      Click="OnClick" Loaded="OnLoaded" Tag="Keep" />
                    <TextBlock Text="{x:Bind, Mode=OneWay}" />
                </StackPanel>
            </Page>
            """;

        var rewritten = DesignXamlRewriter.RewriteForHost(xaml);
        Assert.Contains("<!-- Header comment -->", rewritten.HostXaml);
        Assert.Contains("Tag=\"Keep\"", rewritten.HostXaml);
        Assert.DoesNotContain("Click=", rewritten.HostXaml);
        Assert.DoesNotContain("Loaded=", rewritten.HostXaml);
        Assert.DoesNotContain("x:Bind", rewritten.HostXaml);

        var parsed = XDocument.Parse(rewritten.HostXaml);
        Assert.Equal("Page", parsed.Root!.Name.LocalName);
    }

    [Fact]
    public void RewriteForHost_CustomAttachedDesignTagAttribute_TagsNonFrameworkElementsToo()
    {
        var xaml = """
            <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:local="using:MyApp">
                <Grid>
                    <Grid.RowDefinitions>
                        <RowDefinition Height="*" />
                    </Grid.RowDefinitions>
                </Grid>
            </Page>
            """;

        var rewritten = DesignXamlRewriter.RewriteForHost(xaml, designTagAttribute: "local:Design.Id");
        Assert.Contains("local:Design.Id=\"__xd:0.0.0.0\"", rewritten.HostXaml);
        Assert.DoesNotContain("Grid.RowDefinitions local:Design.Id", rewritten.HostXaml);
        _ = XDocument.Parse(rewritten.HostXaml);
    }
}
