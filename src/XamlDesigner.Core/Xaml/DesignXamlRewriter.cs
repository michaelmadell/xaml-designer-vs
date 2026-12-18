using System.Text;
using Microsoft.Language.Xml;
using XamlDesigner.Contracts.Rendering;
using ContractTextSpan = XamlDesigner.Contracts.Geometry.TextSpan;

namespace XamlDesigner.Core.Xaml;

/// <summary>
/// Result of rewriting user XAML into a transient design-host render copy while preserving source-span mappings.
/// </summary>
public sealed record RewrittenXamlResult
{
    public RewrittenXamlResult(
        string hostXaml,
        IReadOnlyDictionary<string, ContractTextSpan>? designIdToSpan,
        string originalRootType,
        IReadOnlyList<DesignDiagnostic>? diagnostics)
    {
        HostXaml = hostXaml ?? throw new ArgumentNullException(nameof(hostXaml));
        DesignIdToSpan = designIdToSpan ?? new Dictionary<string, ContractTextSpan>(StringComparer.Ordinal);
        OriginalRootType = originalRootType ?? string.Empty;
        Diagnostics = diagnostics ?? Array.Empty<DesignDiagnostic>();
    }

    public string HostXaml { get; }

    public IReadOnlyDictionary<string, ContractTextSpan> DesignIdToSpan { get; }

    public string OriginalRootType { get; }

    public IReadOnlyList<DesignDiagnostic> Diagnostics { get; }
}

/// <summary>
/// Produces a transient host-safe XAML copy for out-of-process rendering without mutating the user's source buffer.
/// </summary>
public static class DesignXamlRewriter
{
    private const string Xaml2006Namespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly HashSet<string> CommonEventAttributes = new(StringComparer.Ordinal)
    {
        "Click",
        "Loaded",
        "Unloaded",
        "Tapped",
        "DoubleTapped",
        "RightTapped",
        "Holding",
        "SelectionChanged",
        "TextChanged",
        "ValueChanged",
        "Checked",
        "Unchecked",
        "Indeterminate",
        "PointerPressed",
        "PointerReleased",
        "PointerMoved",
        "PointerEntered",
        "PointerExited",
        "PointerCanceled",
        "KeyDown",
        "KeyUp",
        "GotFocus",
        "LostFocus",
        "SizeChanged",
        "LayoutUpdated",
        "ItemClick",
        "Toggled",
        "DateChanged",
        "TimeChanged",
        "Activated",
        "Closed",
        "Closing"
    };

    private static readonly HashSet<string> NonFrameworkElementTypes = new(StringComparer.Ordinal)
    {
        "Application",
        "ResourceDictionary",
        "Style",
        "Setter",
        "RowDefinition",
        "ColumnDefinition",
        "VisualStateManager",
        "VisualStateGroup",
        "VisualState",
        "VisualTransition",
        "Storyboard",
        "DoubleAnimation",
        "ColorAnimation",
        "PointAnimation",
        "ObjectAnimationUsingKeyFrames",
        "DoubleAnimationUsingKeyFrames",
        "ColorAnimationUsingKeyFrames",
        "DiscreteObjectKeyFrame",
        "LinearDoubleKeyFrame",
        "SplineDoubleKeyFrame",
        "EasingDoubleKeyFrame",
        "DataTemplate",
        "ControlTemplate",
        "ItemsPanelTemplate",
        "SolidColorBrush",
        "LinearGradientBrush",
        "RadialGradientBrush",
        "GradientStop",
        "ImageBrush",
        "AcrylicBrush",
        "RotateTransform",
        "ScaleTransform",
        "TranslateTransform",
        "SkewTransform",
        "TransformGroup",
        "CompositeTransform",
        "Run",
        "Span",
        "LineBreak",
        "Bold",
        "Italic",
        "Underline",
        "Hyperlink",
        "InlineUIContainer",
        "MenuFlyout",
        "MenuFlyoutItem",
        "MenuFlyoutSeparator",
        "MenuFlyoutSubItem",
        "ToggleMenuFlyoutItem",
        "AdaptiveTrigger",
        "StateTrigger",
        "Binding",
        "StaticResource",
        "ThemeResource"
    };

    private static readonly HashSet<string> WindowOnlyAttributes = new(StringComparer.Ordinal)
    {
        "Title",
        "ExtendsContentIntoTitleBar"
    };

    /// <summary>
    /// Rewrites user XAML for design-host rendering: converts Window roots to Grid, strips x:Class, {x:Bind ...},
    /// and common event attributes, injects __xd:&lt;DesignId&gt; tags where safe, and maps DesignId to original source spans.
    /// </summary>
    public static RewrittenXamlResult RewriteForHost(string xaml, string designTagAttribute = "Tag")
    {
        if (xaml is null)
        {
            throw new ArgumentNullException(nameof(xaml));
        }

        if (string.IsNullOrWhiteSpace(designTagAttribute))
        {
            throw new ArgumentException("Design tag attribute name must not be empty.", nameof(designTagAttribute));
        }

        var parsedModel = XamlSourceParser.Parse(xaml);
        if (parsedModel.Root is null)
        {
            return new RewrittenXamlResult(
                xaml,
                new Dictionary<string, ContractTextSpan>(StringComparer.Ordinal),
                string.Empty,
                parsedModel.Diagnostics);
        }

        var documentSyntax = Parser.ParseText(xaml);
        var rootSyntax = documentSyntax.RootSyntax as XmlElementSyntaxBase;
        if (rootSyntax is null)
        {
            return new RewrittenXamlResult(
                xaml,
                new Dictionary<string, ContractTextSpan>(StringComparer.Ordinal),
                parsedModel.Root.LocalName,
                parsedModel.Diagnostics);
        }

        var xamlPrefixes = CollectXamlPrefixes(rootSyntax);
        var originalRootType = parsedModel.Root.LocalName;
        var isWindowRoot = string.Equals(originalRootType, "Window", StringComparison.Ordinal) &&
                           string.IsNullOrEmpty(parsedModel.Root.Prefix);

        var designIdToSpan = new Dictionary<string, ContractTextSpan>(StringComparer.Ordinal);
        var edits = new List<TextEdit>();

        CollectElementRewrites(
            rootSyntax,
            parsedModel.Root,
            isRoot: true,
            isWindowRoot,
            xamlPrefixes,
            designTagAttribute,
            designIdToSpan,
            edits);

        var hostXaml = ApplyEdits(xaml, edits);
        return new RewrittenXamlResult(hostXaml, designIdToSpan, originalRootType, parsedModel.Diagnostics);
    }

    private static HashSet<string> CollectXamlPrefixes(XmlElementSyntaxBase root)
    {
        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        var overridesDefaultX = false;

        foreach (var attr in ((IXmlElementSyntax)root).Attributes)
        {
            var prefix = attr.NameNode?.Prefix?.Name?.Text;
            var local = attr.NameNode?.LocalName?.Text;

            if (string.Equals(prefix, "xmlns", StringComparison.Ordinal) && !string.IsNullOrEmpty(local))
            {
                if (string.Equals(attr.Value, Xaml2006Namespace, StringComparison.Ordinal))
                {
                    prefixes.Add(local!);
                }
                else if (string.Equals(local, "x", StringComparison.Ordinal))
                {
                    overridesDefaultX = true;
                }
            }
        }

        if (!overridesDefaultX)
        {
            prefixes.Add("x");
        }

        return prefixes;
    }

    private static void CollectElementRewrites(
        XmlElementSyntaxBase elementSyntax,
        XamlElementNode node,
        bool isRoot,
        bool isWindowRoot,
        HashSet<string> xamlPrefixes,
        string designTagAttribute,
        Dictionary<string, ContractTextSpan> designIdToSpan,
        List<TextEdit> edits)
    {
        designIdToSpan[node.DesignId] = node.FullSpan;

        var rewriteWindowName = isRoot && isWindowRoot;
        if (rewriteWindowName && elementSyntax.NameNode is { Width: > 0 } startNameNode)
        {
            edits.Add(new TextEdit(startNameNode.Span.Start, startNameNode.Span.Length, "Grid", isTagInjection: false));
        }

        var hasExistingDesignTag = false;
        foreach (var attr in ((IXmlElementSyntax)elementSyntax).Attributes)
        {
            var attrName = XamlSourceParser.GetQualifiedName(attr.NameNode);
            if (ShouldStripAttribute(attr, isRoot && isWindowRoot, xamlPrefixes))
            {
                edits.Add(new TextEdit(attr.FullSpan.Start, attr.FullSpan.Length, string.Empty, isTagInjection: false));
            }
            else if (string.Equals(attrName, designTagAttribute, StringComparison.Ordinal))
            {
                hasExistingDesignTag = true;
            }
        }

        if (!hasExistingDesignTag && CanInjectDesignTag(elementSyntax, node, designTagAttribute))
        {
            var closingToken = elementSyntax is XmlElementSyntax fullEl
                ? fullEl.StartTag.GreaterThanToken
                : ((XmlEmptyElementSyntax)elementSyntax).SlashGreaterThanToken;

            if (closingToken is { Width: > 0 })
            {
                edits.Add(new TextEdit(
                    closingToken.Span.Start,
                    0,
                    $"{designTagAttribute}=\"__xd:{node.DesignId}\"",
                    isTagInjection: true));
            }
        }

        var childIndex = 0;
        foreach (var childSyntax in ((IXmlElementSyntax)elementSyntax).Elements)
        {
            if (childSyntax is XmlElementSyntaxBase childElement && childIndex < node.Children.Count)
            {
                CollectElementRewrites(
                    childElement,
                    node.Children[childIndex],
                    isRoot: false,
                    isWindowRoot: false,
                    xamlPrefixes,
                    designTagAttribute,
                    designIdToSpan,
                    edits);
                childIndex++;
            }
        }

        if (rewriteWindowName &&
            elementSyntax is XmlElementSyntax rootFullElement &&
            rootFullElement.EndTag is { Width: > 0, NameNode.Width: > 0 } endTag)
        {
            edits.Add(new TextEdit(endTag.NameNode.Span.Start, endTag.NameNode.Span.Length, "Grid", isTagInjection: false));
        }
    }

    private static bool ShouldStripAttribute(
        XmlAttributeSyntax attr,
        bool isRewrittenWindowRoot,
        HashSet<string> xamlPrefixes)
    {
        var prefix = attr.NameNode?.Prefix?.Name?.Text;
        var local = attr.NameNode?.LocalName?.Text ?? string.Empty;

        if (!string.IsNullOrEmpty(prefix) &&
            xamlPrefixes.Contains(prefix!) &&
            string.Equals(local, "Class", StringComparison.Ordinal))
        {
            return true;
        }

        if (isRewrittenWindowRoot &&
            string.IsNullOrEmpty(prefix) &&
            WindowOnlyAttributes.Contains(local))
        {
            return true;
        }

        if (string.IsNullOrEmpty(prefix) && CommonEventAttributes.Contains(local))
        {
            return true;
        }

        return IsXBindExpression(attr.Value);
    }

    private static bool IsXBindExpression(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value!.TrimStart();
        if (!trimmed.StartsWith("{x:Bind", StringComparison.Ordinal))
        {
            return false;
        }

        if (trimmed.Length == "{x:Bind".Length)
        {
            return true;
        }

        var nextChar = trimmed["{x:Bind".Length];
        return char.IsWhiteSpace(nextChar) || nextChar == '}' || nextChar == ',';
    }

    private static bool CanInjectDesignTag(XmlElementSyntaxBase elementSyntax, XamlElementNode node, string designTagAttribute)
    {
        if (string.IsNullOrEmpty(node.LocalName) || node.LocalName.Contains("."))
        {
            return false;
        }

        var isAttachedTag = designTagAttribute.Contains(".");
        if (!isAttachedTag && NonFrameworkElementTypes.Contains(node.LocalName))
        {
            return false;
        }

        return elementSyntax switch
        {
            XmlElementSyntax el => el.StartTag.GreaterThanToken is { Width: > 0 },
            XmlEmptyElementSyntax empty => empty.SlashGreaterThanToken is { Width: > 0 },
            _ => false
        };
    }

    private static string ApplyEdits(string source, List<TextEdit> edits)
    {
        if (edits.Count == 0)
        {
            return source;
        }

        edits.Sort(static (a, b) =>
        {
            var startCompare = a.Start.CompareTo(b.Start);
            return startCompare != 0 ? startCompare : a.Length.CompareTo(b.Length);
        });

        var sb = new StringBuilder(source.Length + 128);
        var cursor = 0;
        var pendingAttributeSeparator = false;

        foreach (var edit in edits)
        {
            if (edit.Start < cursor)
            {
                continue;
            }

            if (edit.Start > cursor)
            {
                if (pendingAttributeSeparator &&
                    NeedsAttributeSeparator(sb, source[cursor]))
                {
                    sb.Append(' ');
                }

                pendingAttributeSeparator = false;
                sb.Append(source, cursor, edit.Start - cursor);
            }

            if (edit.IsTagInjection)
            {
                pendingAttributeSeparator = false;
                if (sb.Length > 0 && !char.IsWhiteSpace(sb[sb.Length - 1]))
                {
                    sb.Append(' ');
                }

                sb.Append(edit.Replacement);

                if (edit.Start < source.Length && source[edit.Start] == '/')
                {
                    sb.Append(' ');
                }
            }
            else
            {
                if (edit.Replacement.Length == 0)
                {
                    pendingAttributeSeparator = true;
                }
                else
                {
                    pendingAttributeSeparator = false;
                    sb.Append(edit.Replacement);
                }
            }

            cursor = edit.Start + edit.Length;
        }

        if (cursor < source.Length)
        {
            if (pendingAttributeSeparator &&
                NeedsAttributeSeparator(sb, source[cursor]))
            {
                sb.Append(' ');
            }

            sb.Append(source, cursor, source.Length - cursor);
        }

        return sb.ToString();
    }

    private static bool NeedsAttributeSeparator(StringBuilder sb, char nextChar) =>
        sb.Length > 0 &&
        !char.IsWhiteSpace(sb[sb.Length - 1]) &&
        !char.IsWhiteSpace(nextChar) &&
        nextChar != '>' &&
        nextChar != '/';

    private readonly struct TextEdit
    {
        public TextEdit(int start, int length, string replacement, bool isTagInjection)
        {
            Start = start;
            Length = length;
            Replacement = replacement;
            IsTagInjection = isTagInjection;
        }

        public int Start { get; }
        public int Length { get; }
        public string Replacement { get; }
        public bool IsTagInjection { get; }
    }
}
