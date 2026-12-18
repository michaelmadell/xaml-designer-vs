using XamlDesigner.Contracts.Geometry;
using XamlDesigner.Core.Xaml;
using Xunit;

namespace XamlDesigner.Core.Tests;

public class XamlSurgicalEditorTests
{
    [Fact]
    public void SetAttribute_UpdatesExistingAttributeWithoutTouchingCommentsOrBindings()
    {
        var xaml = "<Grid>\r\n    <!-- keep comment -->\r\n    <Button Content=\"{x:Bind Title}\" Width=\"80\" />\r\n</Grid>";
        var edit = XamlSurgicalEditor.SetAttribute(xaml, "0.0", "Width", "120");
        var updated = edit.Apply(xaml);
        Assert.Contains("<!-- keep comment -->", updated);
        Assert.Contains("Content=\"{x:Bind Title}\"", updated);
        Assert.Contains("Width=\"120\"", updated);
        Assert.Single(edit.Changes);
    }

    [Fact]
    public void InsertChildElement_ExpandsSelfClosingParentPreservingLineEndingsAndIndentation()
    {
        // Review Focus #2
        var xaml = "<Grid>\r\n    <StackPanel Orientation=\"Vertical\" />\r\n</Grid>";
        var edit = XamlSurgicalEditor.InsertChildElement(xaml, "0.0", 0, "<Button Content=\"Click\" />");
        var updated = edit.Apply(xaml);
        Assert.Equal("<Grid>\r\n    <StackPanel Orientation=\"Vertical\">\r\n        <Button Content=\"Click\" />\r\n    </StackPanel>\r\n</Grid>", updated);
    }

    [Fact]
    public void InsertChildElement_InsertsAtExactIndexInExistingChildren()
    {
        var xaml = "<StackPanel>\n    <TextBlock Text=\"A\" />\n    <TextBlock Text=\"C\" />\n</StackPanel>";
        var edit = XamlSurgicalEditor.InsertChildElement(xaml, "0", 1, "<TextBlock Text=\"B\" />");
        var updated = edit.Apply(xaml);
        Assert.True(updated.IndexOf("Text=\"A\"") < updated.IndexOf("Text=\"B\""));
        Assert.True(updated.IndexOf("Text=\"B\"") < updated.IndexOf("Text=\"C\""));
        Assert.DoesNotContain("\r\n", updated);
    }

    [Fact]
    public void SetAttribute_AddsNewAttributeWhenAbsentOnSelfClosingAndOpenTags()
    {
        var selfClosing = "<Grid>\n    <Button Content=\"OK\" />\n</Grid>";
        var edit1 = XamlSurgicalEditor.SetAttribute(selfClosing, "0.0", "Width", "120");
        Assert.Equal("<Grid>\n    <Button Content=\"OK\" Width=\"120\" />\n</Grid>", edit1.Apply(selfClosing));
        Assert.Single(edit1.Changes);

        var noAttrs = "<Grid><Button /></Grid>";
        var edit2 = XamlSurgicalEditor.SetAttribute(noAttrs, "0.0", "Width", "120");
        Assert.Equal("<Grid><Button Width=\"120\" /></Grid>", edit2.Apply(noAttrs));

        var openTag = "<StackPanel>\n    <TextBlock Text=\"Hi\" />\n</StackPanel>";
        var edit3 = XamlSurgicalEditor.SetAttribute(openTag, "0", "Orientation", "Horizontal");
        Assert.Equal("<StackPanel Orientation=\"Horizontal\">\n    <TextBlock Text=\"Hi\" />\n</StackPanel>", edit3.Apply(openTag));
    }

    [Fact]
    public void SetAttribute_PreservesSingleQuotesAndEscapesXmlCharacters()
    {
        var xaml = "<Button Content='Old' />";
        var edit = XamlSurgicalEditor.SetAttribute(xaml, "0", "Content", "A & B < 'C'");
        Assert.Equal("<Button Content='A &amp; B &lt; &apos;C&apos;' />", edit.Apply(xaml));
    }

    [Fact]
    public void RemoveAttribute_RemovesAttributeCleanlyWithoutLeavingDoubleSpaces()
    {
        var xaml = "<Grid>\r\n    <Button Content=\"OK\" Width=\"80\" Height=\"40\" />\r\n</Grid>";

        var removeMiddle = XamlSurgicalEditor.RemoveAttribute(xaml, "0.0", "Width");
        Assert.Equal("<Grid>\r\n    <Button Content=\"OK\" Height=\"40\" />\r\n</Grid>", removeMiddle.Apply(xaml));

        var removeFirst = XamlSurgicalEditor.RemoveAttribute(xaml, "0.0", "Content");
        Assert.Equal("<Grid>\r\n    <Button Width=\"80\" Height=\"40\" />\r\n</Grid>", removeFirst.Apply(xaml));

        var removeLast = XamlSurgicalEditor.RemoveAttribute(xaml, "0.0", "Height");
        Assert.Equal("<Grid>\r\n    <Button Content=\"OK\" Width=\"80\" />\r\n</Grid>", removeLast.Apply(xaml));

        var singleAttr = "<Button Width=\"80\" />";
        var removeOnly = XamlSurgicalEditor.RemoveAttribute(singleAttr, "0", "Width");
        Assert.Equal("<Button />", removeOnly.Apply(singleAttr));
    }

    [Fact]
    public void RemoveAttribute_ReturnsEmptyChangesWhenAttributeAbsent()
    {
        var xaml = "<Button Content=\"OK\" />";
        var edit = XamlSurgicalEditor.RemoveAttribute(xaml, "0", "Width");
        Assert.Empty(edit.Changes);
        Assert.Equal(xaml, edit.Apply(xaml));
    }

    [Fact]
    public void InsertChildElement_PreservesPrefixOnExpandedSelfClosingParent()
    {
        var xaml = "<Page>\n    <controls:Panel x:Name=\"Host\" />\n</Page>";
        var edit = XamlSurgicalEditor.InsertChildElement(xaml, "0.0", 0, "<TextBlock Text=\"Hi\" />");
        Assert.Equal("<Page>\n    <controls:Panel x:Name=\"Host\">\n        <TextBlock Text=\"Hi\" />\n    </controls:Panel>\n</Page>", edit.Apply(xaml));
    }

    [Fact]
    public void InsertChildElement_InsertsAtStartEndAndIntoEmptyOpenCloseParent()
    {
        var withChildren = "<StackPanel>\n    <TextBlock Text=\"B\" />\n</StackPanel>";
        var atStart = XamlSurgicalEditor.InsertChildElement(withChildren, "0", 0, "<TextBlock Text=\"A\" />");
        Assert.Equal("<StackPanel>\n    <TextBlock Text=\"A\" />\n    <TextBlock Text=\"B\" />\n</StackPanel>", atStart.Apply(withChildren));

        var atEnd = XamlSurgicalEditor.InsertChildElement(withChildren, "0", 1, "<TextBlock Text=\"C\" />");
        Assert.Equal("<StackPanel>\n    <TextBlock Text=\"B\" />\n    <TextBlock Text=\"C\" />\n</StackPanel>", atEnd.Apply(withChildren));

        var emptyInline = "<StackPanel></StackPanel>";
        var intoInline = XamlSurgicalEditor.InsertChildElement(emptyInline, "0", 0, "<TextBlock Text=\"A\" />");
        Assert.Equal("<StackPanel>\r\n    <TextBlock Text=\"A\" />\r\n</StackPanel>", intoInline.Apply(emptyInline));

        var emptyWithComment = "<StackPanel>\n    <!-- keep comment -->\n</StackPanel>";
        var intoCommented = XamlSurgicalEditor.InsertChildElement(emptyWithComment, "0", 0, "<TextBlock Text=\"A\" />");
        Assert.Equal("<StackPanel>\n    <!-- keep comment -->\n    <TextBlock Text=\"A\" />\n</StackPanel>", intoCommented.Apply(emptyWithComment));

        var alignedAttributes = "<UserControl xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n</UserControl>";
        var intoAligned = XamlSurgicalEditor.InsertChildElement(alignedAttributes, "0", 0, "<Grid />");
        Assert.Equal("<UserControl xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n             xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n    <Grid />\n</UserControl>", intoAligned.Apply(alignedAttributes));
    }

    [Fact]
    public void RemoveElement_RemovesOwnLineElementWithoutLeavingBlankLineOrTouchingComments()
    {
        var xaml = "<Grid>\r\n    <!-- keep comment -->\r\n    <Button Content=\"Remove\" />\r\n    <TextBlock Text=\"Keep\" />\r\n</Grid>";
        var edit = XamlSurgicalEditor.RemoveElement(xaml, "0.0");
        var updated = edit.Apply(xaml);
        Assert.Equal("<Grid>\r\n    <!-- keep comment -->\r\n    <TextBlock Text=\"Keep\" />\r\n</Grid>", updated);
    }

    [Fact]
    public void RemoveElement_RemovesInlineElementWithoutTouchingSiblings()
    {
        var xaml = "<Grid><Button Content=\"A\" /><Button Content=\"B\" /></Grid>";
        var edit = XamlSurgicalEditor.RemoveElement(xaml, "0.0");
        Assert.Equal("<Grid><Button Content=\"B\" /></Grid>", edit.Apply(xaml));
    }

    [Fact]
    public void XamlEditResult_ApplyHandlesMultipleChangesAndValidatesOverlapsAndBounds()
    {
        var original = "abcdef";
        var result = new XamlEditResult(new[]
        {
            new TextSpanChange(new TextSpan(4, 2), "EF"),
            new TextSpanChange(new TextSpan(0, 2), "AB")
        });
        Assert.Equal("ABcdEF", result.Apply(original));

        var overlapping = new XamlEditResult(new[]
        {
            new TextSpanChange(new TextSpan(0, 3), "X"),
            new TextSpanChange(new TextSpan(2, 2), "Y")
        });
        Assert.Throws<InvalidOperationException>(() => overlapping.Apply(original));

        var outOfRange = new XamlEditResult(new[]
        {
            new TextSpanChange(new TextSpan(5, 3), "X")
        });
        Assert.Throws<ArgumentOutOfRangeException>(() => outOfRange.Apply(original));
    }

    [Fact]
    public void EditorMethods_ThrowOnUnknownDesignIdOrInvalidInsertIndex()
    {
        var xaml = "<Grid><Button /></Grid>";
        Assert.Throws<KeyNotFoundException>(() => XamlSurgicalEditor.SetAttribute(xaml, "0.9", "Width", "10"));
        Assert.Throws<KeyNotFoundException>(() => XamlSurgicalEditor.RemoveAttribute(xaml, "0.9", "Width"));
        Assert.Throws<KeyNotFoundException>(() => XamlSurgicalEditor.InsertChildElement(xaml, "0.9", 0, "<TextBlock />"));
        Assert.Throws<KeyNotFoundException>(() => XamlSurgicalEditor.RemoveElement(xaml, "0.9"));
        Assert.Throws<ArgumentOutOfRangeException>(() => XamlSurgicalEditor.InsertChildElement(xaml, "0", 2, "<TextBlock />"));
    }
}
