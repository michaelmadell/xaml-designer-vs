using System.Text;
using Microsoft.Language.Xml;
using ContractTextSpan = XamlDesigner.Contracts.Geometry.TextSpan;

namespace XamlDesigner.Core.Xaml;

/// <summary>
/// Produces minimal, formatting-preserving span edits on XAML source text keyed by deterministic design IDs.
/// </summary>
public static class XamlSurgicalEditor
{
    private const string DefaultIndentUnit = "    ";

    /// <summary>
    /// Sets or updates an attribute on the element identified by <paramref name="designId"/>.
    /// </summary>
    public static XamlEditResult SetAttribute(string xaml, string designId, string attributeName, string value)
    {
        if (xaml is null)
        {
            throw new ArgumentNullException(nameof(xaml));
        }

        if (string.IsNullOrWhiteSpace(designId))
        {
            throw new ArgumentException("Design ID must not be empty.", nameof(designId));
        }

        if (string.IsNullOrWhiteSpace(attributeName))
        {
            throw new ArgumentException("Attribute name must not be empty.", nameof(attributeName));
        }

        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }

        var (doc, node, syntax) = ResolveElement(xaml, designId);

        if (node.AttributeSpans.TryGetValue(attributeName, out var attrSpan))
        {
            var change = CreateUpdateAttributeChange(doc.SourceText, attrSpan, attributeName, value);
            return new XamlEditResult(new[] { change });
        }

        var insertOffset = GetNewAttributeInsertionOffset(node, syntax);
        var escaped = EscapeAttributeValue(value, '"');
        return new XamlEditResult(new[]
        {
            new TextSpanChange(new ContractTextSpan(insertOffset, 0), $" {attributeName}=\"{escaped}\"")
        });
    }

    /// <summary>
    /// Removes an attribute from the element identified by <paramref name="designId"/>, if present.
    /// </summary>
    public static XamlEditResult RemoveAttribute(string xaml, string designId, string attributeName)
    {
        if (xaml is null)
        {
            throw new ArgumentNullException(nameof(xaml));
        }

        if (string.IsNullOrWhiteSpace(designId))
        {
            throw new ArgumentException("Design ID must not be empty.", nameof(designId));
        }

        if (string.IsNullOrWhiteSpace(attributeName))
        {
            throw new ArgumentException("Attribute name must not be empty.", nameof(attributeName));
        }

        var (doc, node, _) = ResolveElement(xaml, designId);

        if (!node.AttributeSpans.TryGetValue(attributeName, out var attrSpan))
        {
            return new XamlEditResult(Array.Empty<TextSpanChange>());
        }

        var removalSpan = ComputeAttributeRemovalSpan(doc.SourceText, attrSpan);
        return new XamlEditResult(new[]
        {
            new TextSpanChange(removalSpan, string.Empty)
        });
    }

    /// <summary>
    /// Inserts <paramref name="elementXaml"/> as a child of <paramref name="parentDesignId"/> at <paramref name="insertIndex"/>,
    /// expanding self-closing parents and preserving document newlines and indentation.
    /// </summary>
    public static XamlEditResult InsertChildElement(string xaml, string parentDesignId, int insertIndex, string elementXaml)
    {
        if (xaml is null)
        {
            throw new ArgumentNullException(nameof(xaml));
        }

        if (string.IsNullOrWhiteSpace(parentDesignId))
        {
            throw new ArgumentException("Parent design ID must not be empty.", nameof(parentDesignId));
        }

        if (string.IsNullOrWhiteSpace(elementXaml))
        {
            throw new ArgumentException("Element XAML must not be empty.", nameof(elementXaml));
        }

        var (doc, parentNode, parentSyntax) = ResolveElement(xaml, parentDesignId);

        if (insertIndex < 0 || insertIndex > parentNode.Children.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(insertIndex),
                insertIndex,
                $"Insert index must be between 0 and {parentNode.Children.Count}.");
        }

        var source = doc.SourceText;
        var newline = DetectNewline(source);
        var parentIndent = GetLineLeadingIndent(source, parentNode.FullSpan.Start);
        var childIndent = DetermineChildIndent(source, doc.Root, parentNode, parentIndent);
        var formattedChild = FormatElementBlock(elementXaml, childIndent, newline);

        if (parentNode.IsSelfClosing)
        {
            var change = CreateExpandSelfClosingChange(source, parentNode, parentSyntax, formattedChild, parentIndent, newline);
            return new XamlEditResult(new[] { change });
        }

        if (parentNode.Children.Count == 0)
        {
            var change = CreateInsertIntoEmptyOpenCloseChange(source, parentNode, parentSyntax, formattedChild, parentIndent, newline);
            return new XamlEditResult(new[] { change });
        }

        var insertChange = CreateInsertAmongChildrenChange(source, parentNode, insertIndex, formattedChild, parentIndent, childIndent, newline);
        return new XamlEditResult(new[] { insertChange });
    }

    /// <summary>
    /// Removes the element identified by <paramref name="designId"/> and cleans up its line if it occupies its own line.
    /// </summary>
    public static XamlEditResult RemoveElement(string xaml, string designId)
    {
        if (xaml is null)
        {
            throw new ArgumentNullException(nameof(xaml));
        }

        if (string.IsNullOrWhiteSpace(designId))
        {
            throw new ArgumentException("Design ID must not be empty.", nameof(designId));
        }

        var (doc, node, _) = ResolveElement(xaml, designId);
        var removalSpan = ComputeElementRemovalSpan(doc.SourceText, node.FullSpan);
        return new XamlEditResult(new[]
        {
            new TextSpanChange(removalSpan, string.Empty)
        });
    }

    private static (XamlDocumentModel Document, XamlElementNode Node, XmlElementSyntaxBase Syntax) ResolveElement(
        string xaml,
        string designId)
    {
        var doc = XamlSourceParser.Parse(xaml);
        var node = doc.FindById(designId);
        if (node is null)
        {
            throw new KeyNotFoundException($"No XAML element found with design ID '{designId}'.");
        }

        var syntaxDoc = Parser.ParseText(xaml);
        var syntax = FindSyntaxByDesignId(syntaxDoc.RootSyntax as XmlElementSyntaxBase, designId);
        if (syntax is null)
        {
            throw new KeyNotFoundException($"No XAML syntax node found with design ID '{designId}'.");
        }

        return (doc, node, syntax);
    }

    private static XmlElementSyntaxBase? FindSyntaxByDesignId(XmlElementSyntaxBase? root, string designId)
    {
        if (root is null)
        {
            return null;
        }

        var segments = designId.Split('.');
        if (segments.Length == 0 || segments[0] != "0")
        {
            return null;
        }

        var current = root;
        for (var i = 1; i < segments.Length; i++)
        {
            if (!int.TryParse(segments[i], out var targetIndex) || targetIndex < 0)
            {
                return null;
            }

            XmlElementSyntaxBase? next = null;
            var childIndex = 0;
            foreach (var childSyntax in ((IXmlElementSyntax)current).Elements)
            {
                if (childSyntax is XmlElementSyntaxBase childElement)
                {
                    if (childIndex == targetIndex)
                    {
                        next = childElement;
                        break;
                    }

                    childIndex++;
                }
            }

            if (next is null)
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    private static TextSpanChange CreateUpdateAttributeChange(
        string source,
        ContractTextSpan attrSpan,
        string attributeName,
        string value)
    {
        var equalsIndex = source.IndexOf('=', attrSpan.Start, attrSpan.Length);
        if (equalsIndex >= 0)
        {
            var valueStart = equalsIndex + 1;
            while (valueStart < attrSpan.End && char.IsWhiteSpace(source[valueStart]))
            {
                valueStart++;
            }

            if (valueStart < attrSpan.End - 1)
            {
                var quote = source[valueStart];
                if ((quote == '"' || quote == '\'') && source[attrSpan.End - 1] == quote)
                {
                    var innerStart = valueStart + 1;
                    var innerLength = (attrSpan.End - 1) - innerStart;
                    return new TextSpanChange(
                        new ContractTextSpan(innerStart, innerLength),
                        EscapeAttributeValue(value, quote));
                }
            }
        }

        var escaped = EscapeAttributeValue(value, '"');
        return new TextSpanChange(attrSpan, $"{attributeName}=\"{escaped}\"");
    }

    private static int GetNewAttributeInsertionOffset(XamlElementNode node, XmlElementSyntaxBase syntax)
    {
        XmlAttributeSyntax? lastAttr = null;
        foreach (var attr in ((IXmlElementSyntax)syntax).Attributes)
        {
            lastAttr = attr;
        }

        if (lastAttr is not null)
        {
            return lastAttr.Span.End;
        }

        if (syntax.NameNode is { Width: > 0 } nameNode)
        {
            return nameNode.Span.End;
        }

        var qualifiedNameLength = string.IsNullOrEmpty(node.Prefix)
            ? node.LocalName.Length
            : node.Prefix!.Length + 1 + node.LocalName.Length;
        return Math.Min(node.StartTagSpan.End, node.StartTagSpan.Start + 1 + qualifiedNameLength);
    }

    private static ContractTextSpan ComputeAttributeRemovalSpan(string source, ContractTextSpan attrSpan)
    {
        var lineStart = FindLineStart(source, attrSpan.Start);
        var wsStart = attrSpan.Start;
        while (wsStart > lineStart && IsHorizontalWhitespace(source[wsStart - 1]))
        {
            wsStart--;
        }

        if (wsStart == lineStart && lineStart > 0)
        {
            var beforeNewline = StripPrecedingNewline(source, lineStart);
            return new ContractTextSpan(beforeNewline, attrSpan.End - beforeNewline);
        }

        if (wsStart < attrSpan.Start &&
            (attrSpan.End >= source.Length ||
             char.IsWhiteSpace(source[attrSpan.End]) ||
             source[attrSpan.End] == '>' ||
             source[attrSpan.End] == '/'))
        {
            return new ContractTextSpan(wsStart, attrSpan.End - wsStart);
        }

        var wsEnd = attrSpan.End;
        while (wsEnd < source.Length && IsHorizontalWhitespace(source[wsEnd]))
        {
            wsEnd++;
        }

        return new ContractTextSpan(attrSpan.Start, wsEnd - attrSpan.Start);
    }

    private static TextSpanChange CreateExpandSelfClosingChange(
        string source,
        XamlElementNode parentNode,
        XmlElementSyntaxBase parentSyntax,
        string formattedChild,
        string parentIndent,
        string newline)
    {
        var closingEnd = parentNode.StartTagSpan.End;
        var closingStart = parentSyntax is XmlEmptyElementSyntax { SlashGreaterThanToken.Width: > 0 } emptyElement
            ? emptyElement.SlashGreaterThanToken.Span.Start
            : Math.Max(parentNode.StartTagSpan.Start, closingEnd - 2);

        var lineStart = FindLineStart(source, closingStart);
        while (closingStart > lineStart && IsHorizontalWhitespace(source[closingStart - 1]))
        {
            closingStart--;
        }

        var qualifiedName = GetQualifiedElementName(parentNode);
        var replacement = $">{newline}{formattedChild}{newline}{parentIndent}</{qualifiedName}>";
        return new TextSpanChange(new ContractTextSpan(closingStart, closingEnd - closingStart), replacement);
    }

    private static TextSpanChange CreateInsertIntoEmptyOpenCloseChange(
        string source,
        XamlElementNode parentNode,
        XmlElementSyntaxBase parentSyntax,
        string formattedChild,
        string parentIndent,
        string newline)
    {
        if (parentSyntax is not XmlElementSyntax fullElement ||
            fullElement.EndTag is not { Width: > 0 } endTag)
        {
            var qualifiedName = GetQualifiedElementName(parentNode);
            var fallbackReplacement = $"{newline}{formattedChild}{newline}{parentIndent}</{qualifiedName}>";
            return new TextSpanChange(new ContractTextSpan(parentNode.StartTagSpan.End, 0), fallbackReplacement);
        }

        var contentStart = parentNode.StartTagSpan.End;
        var endTagStart = endTag.Span.Start;
        var isWhitespaceOnly = IsWhitespaceRange(source, contentStart, endTagStart);

        if (isWhitespaceOnly)
        {
            var replacement = $"{newline}{formattedChild}{newline}{parentIndent}";
            return new TextSpanChange(new ContractTextSpan(contentStart, endTagStart - contentStart), replacement);
        }

        var endTagLineStart = FindLineStart(source, endTagStart);
        if (endTagLineStart > 0 && IsWhitespaceRange(source, endTagLineStart, endTagStart))
        {
            var beforeEndTagLineNewline = StripPrecedingNewline(source, endTagLineStart);
            return new TextSpanChange(new ContractTextSpan(beforeEndTagLineNewline, 0), $"{newline}{formattedChild}");
        }

        return new TextSpanChange(
            new ContractTextSpan(endTagStart, 0),
            $"{newline}{formattedChild}{newline}{parentIndent}");
    }

    private static TextSpanChange CreateInsertAmongChildrenChange(
        string source,
        XamlElementNode parentNode,
        int insertIndex,
        string formattedChild,
        string parentIndent,
        string childIndent,
        string newline)
    {
        if (insertIndex == 0)
        {
            var firstChild = parentNode.Children[0];
            var firstLineStart = FindLineStart(source, firstChild.FullSpan.Start);
            if (IsWhitespaceRange(source, firstLineStart, firstChild.FullSpan.Start))
            {
                return new TextSpanChange(new ContractTextSpan(firstLineStart, 0), $"{formattedChild}{newline}");
            }

            return new TextSpanChange(
                new ContractTextSpan(firstChild.FullSpan.Start, 0),
                $"{newline}{formattedChild}{newline}{childIndent}");
        }

        var previousChild = parentNode.Children[insertIndex - 1];
        var anchorOffset = previousChild.FullSpan.End;
        if (IsFollowedByNewlineOnLine(source, anchorOffset))
        {
            return new TextSpanChange(new ContractTextSpan(anchorOffset, 0), $"{newline}{formattedChild}");
        }

        var trailingIndent = insertIndex == parentNode.Children.Count ? parentIndent : childIndent;
        return new TextSpanChange(
            new ContractTextSpan(anchorOffset, 0),
            $"{newline}{formattedChild}{newline}{trailingIndent}");
    }

    private static ContractTextSpan ComputeElementRemovalSpan(string source, ContractTextSpan fullSpan)
    {
        var lineStart = FindLineStart(source, fullSpan.Start);
        var lineEnd = FindLineEnd(source, fullSpan.End);

        var onlyWsBefore = IsHorizontalWhitespaceRange(source, lineStart, fullSpan.Start);
        var onlyWsAfter = IsHorizontalWhitespaceRange(source, fullSpan.End, lineEnd);

        if (onlyWsBefore && onlyWsAfter)
        {
            var afterNewline = AdvancePastNewline(source, lineEnd);
            if (afterNewline > lineEnd)
            {
                return new ContractTextSpan(lineStart, afterNewline - lineStart);
            }

            if (lineStart > 0)
            {
                var beforeNewline = StripPrecedingNewline(source, lineStart);
                return new ContractTextSpan(beforeNewline, lineEnd - beforeNewline);
            }

            return new ContractTextSpan(lineStart, lineEnd - lineStart);
        }

        return fullSpan;
    }

    private static string DetectNewline(string source)
    {
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] == '\r')
            {
                if (i + 1 < source.Length && source[i + 1] == '\n')
                {
                    return "\r\n";
                }
            }
            else if (source[i] == '\n')
            {
                return "\n";
            }
        }

        return "\r\n";
    }

    private static string DetermineChildIndent(
        string source,
        XamlElementNode? root,
        XamlElementNode parentNode,
        string parentIndent)
    {
        if (parentNode.Children.Count > 0)
        {
            var firstChild = parentNode.Children[0];
            var childLineStart = FindLineStart(source, firstChild.FullSpan.Start);
            if (IsHorizontalWhitespaceRange(source, childLineStart, firstChild.FullSpan.Start))
            {
                var existingIndent = source.Substring(childLineStart, firstChild.FullSpan.Start - childLineStart);
                if (existingIndent.Length > parentIndent.Length)
                {
                    return existingIndent;
                }
            }
        }

        var indentUnit = InferIndentUnit(source, root, parentIndent);
        return parentIndent + indentUnit;
    }

    private static string InferIndentUnit(string source, XamlElementNode? root, string parentIndent)
    {
        if (parentIndent.IndexOf('\t') >= 0)
        {
            return "\t";
        }

        if (root is not null)
        {
            var detected = FindElementIndentDelta(source, root);
            if (detected is not null)
            {
                return detected;
            }
        }

        return DefaultIndentUnit;
    }

    private static string? FindElementIndentDelta(string source, XamlElementNode node)
    {
        var nodeLineStart = FindLineStart(source, node.FullSpan.Start);
        if (IsHorizontalWhitespaceRange(source, nodeLineStart, node.FullSpan.Start))
        {
            var nodeIndent = source.Substring(nodeLineStart, node.FullSpan.Start - nodeLineStart);
            foreach (var child in node.Children)
            {
                var childLineStart = FindLineStart(source, child.FullSpan.Start);
                if (IsHorizontalWhitespaceRange(source, childLineStart, child.FullSpan.Start))
                {
                    var childIndent = source.Substring(childLineStart, child.FullSpan.Start - childLineStart);
                    if (childIndent.Length > nodeIndent.Length &&
                        childIndent.StartsWith(nodeIndent, StringComparison.Ordinal))
                    {
                        return childIndent.Substring(nodeIndent.Length);
                    }
                }
            }
        }

        foreach (var child in node.Children)
        {
            var delta = FindElementIndentDelta(source, child);
            if (delta is not null)
            {
                return delta;
            }
        }

        return null;
    }

    private static string FormatElementBlock(string elementXaml, string childIndent, string newline)
    {
        var lines = SplitLines(elementXaml);

        var firstNonEmpty = 0;
        while (firstNonEmpty < lines.Count && string.IsNullOrWhiteSpace(lines[firstNonEmpty]))
        {
            firstNonEmpty++;
        }

        var lastNonEmpty = lines.Count - 1;
        while (lastNonEmpty >= firstNonEmpty && string.IsNullOrWhiteSpace(lines[lastNonEmpty]))
        {
            lastNonEmpty--;
        }

        if (firstNonEmpty > lastNonEmpty)
        {
            return childIndent;
        }

        var baseIndent = GetLeadingHorizontalWhitespace(lines[firstNonEmpty]);
        var sb = new StringBuilder();

        for (var i = firstNonEmpty; i <= lastNonEmpty; i++)
        {
            if (i > firstNonEmpty)
            {
                sb.Append(newline);
            }

            var line = lines[i];
            if (line.Length == 0 || string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (baseIndent.Length > 0 && line.StartsWith(baseIndent, StringComparison.Ordinal))
            {
                line = line.Substring(baseIndent.Length);
            }

            sb.Append(childIndent);
            sb.Append(line);
        }

        return sb.ToString();
    }

    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        var lineStart = 0;

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                lines.Add(text.Substring(lineStart, i - lineStart));
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                lineStart = i + 1;
            }
            else if (text[i] == '\n')
            {
                lines.Add(text.Substring(lineStart, i - lineStart));
                lineStart = i + 1;
            }
        }

        lines.Add(text.Substring(lineStart));
        return lines;
    }

    private static string GetQualifiedElementName(XamlElementNode node) =>
        string.IsNullOrEmpty(node.Prefix) ? node.LocalName : $"{node.Prefix}:{node.LocalName}";

    private static string EscapeAttributeValue(string value, char quoteChar)
    {
        if (value.IndexOfAny(new[] { '&', '<', quoteChar }) < 0)
        {
            return value;
        }

        var sb = new StringBuilder(value.Length + 8);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '"' when quoteChar == '"':
                    sb.Append("&quot;");
                    break;
                case '\'' when quoteChar == '\'':
                    sb.Append("&apos;");
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        return sb.ToString();
    }

    private static string GetLineLeadingIndent(string source, int offset)
    {
        var lineStart = FindLineStart(source, offset);
        var indentEnd = lineStart;
        while (indentEnd < offset && IsHorizontalWhitespace(source[indentEnd]))
        {
            indentEnd++;
        }

        return source.Substring(lineStart, indentEnd - lineStart);
    }

    private static string GetLeadingHorizontalWhitespace(string line)
    {
        var end = 0;
        while (end < line.Length && IsHorizontalWhitespace(line[end]))
        {
            end++;
        }

        return line.Substring(0, end);
    }

    private static int FindLineStart(string source, int offset)
    {
        var i = Math.Min(offset, source.Length);
        while (i > 0 && source[i - 1] != '\n' && source[i - 1] != '\r')
        {
            i--;
        }

        return i;
    }

    private static int FindLineEnd(string source, int offset)
    {
        var i = Math.Max(0, offset);
        while (i < source.Length && source[i] != '\r' && source[i] != '\n')
        {
            i++;
        }

        return i;
    }

    private static int StripPrecedingNewline(string source, int lineStart)
    {
        if (lineStart <= 0)
        {
            return 0;
        }

        if (source[lineStart - 1] == '\n')
        {
            return lineStart >= 2 && source[lineStart - 2] == '\r'
                ? lineStart - 2
                : lineStart - 1;
        }

        if (source[lineStart - 1] == '\r')
        {
            return lineStart - 1;
        }

        return lineStart;
    }

    private static int AdvancePastNewline(string source, int index)
    {
        if (index < source.Length && source[index] == '\r')
        {
            index++;
        }

        if (index < source.Length && source[index] == '\n')
        {
            index++;
        }

        return index;
    }

    private static bool IsFollowedByNewlineOnLine(string source, int offset)
    {
        var i = offset;
        while (i < source.Length && IsHorizontalWhitespace(source[i]))
        {
            i++;
        }

        return i < source.Length && (source[i] == '\r' || source[i] == '\n');
    }

    private static bool IsHorizontalWhitespace(char ch) => ch == ' ' || ch == '\t';

    private static bool IsHorizontalWhitespaceRange(string source, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (!IsHorizontalWhitespace(source[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsWhitespaceRange(string source, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (!char.IsWhiteSpace(source[i]))
            {
                return false;
            }
        }

        return true;
    }
}
