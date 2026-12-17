using System.Globalization;
using Microsoft.Language.Xml;
using XamlDesigner.Contracts.Rendering;
using ContractTextSpan = XamlDesigner.Contracts.Geometry.TextSpan;

namespace XamlDesigner.Core.Xaml;

/// <summary>
/// Syntax-preserving XAML parser backed by Microsoft.Language.Xml that tolerates incomplete edits and assigns deterministic design IDs.
/// </summary>
public static class XamlSourceParser
{
    private const string BlendDesignNamespace = "http://schemas.microsoft.com/expression/blend/2008";

    /// <summary>
    /// Parses XAML source text without throwing on malformed input, returning AST spans, design dimensions, and diagnostics.
    /// </summary>
    public static XamlDocumentModel Parse(string xaml)
    {
        if (xaml is null)
        {
            throw new ArgumentNullException(nameof(xaml));
        }

        var documentSyntax = Parser.ParseText(xaml);
        var lineIndex = new LineOffsetIndex(xaml);
        var diagnostics = CollectDiagnostics(documentSyntax, lineIndex);

        XamlElementNode? rootNode = null;
        double? designWidth = null;
        double? designHeight = null;

        if (documentSyntax.RootSyntax is XmlElementSyntaxBase rootSyntax)
        {
            rootNode = BuildElementNode(rootSyntax, "0");
            (designWidth, designHeight) = ExtractDesignDimensions(rootSyntax);
        }

        return new XamlDocumentModel(xaml, rootNode, designWidth, designHeight, diagnostics);
    }

    internal static string GetQualifiedName(XmlNameSyntax? nameNode)
    {
        if (nameNode is null)
        {
            return string.Empty;
        }

        var local = nameNode.LocalName?.Text ?? string.Empty;
        var prefix = nameNode.Prefix?.Name?.Text;
        return string.IsNullOrEmpty(prefix) ? local : $"{prefix}:{local}";
    }

    internal static ContractTextSpan ToContractSpan(Microsoft.Language.Xml.TextSpan span)
    {
        var start = Math.Max(0, span.Start);
        var length = Math.Max(0, span.Length);
        return new ContractTextSpan(start, length);
    }

    private static XamlElementNode BuildElementNode(XmlElementSyntaxBase element, string designId)
    {
        var localName = element.NameNode?.LocalName?.Text ?? string.Empty;
        var rawPrefix = element.NameNode?.Prefix?.Name?.Text;
        var prefix = string.IsNullOrEmpty(rawPrefix) ? null : rawPrefix;

        var isSelfClosing = element is XmlEmptyElementSyntax;
        var fullSpan = ToContractSpan(element.Span);
        var startTagSpan = element is XmlElementSyntax fullElement
            ? ToContractSpan(fullElement.StartTag.Span)
            : fullSpan;

        var attributeSpans = new Dictionary<string, ContractTextSpan>(StringComparer.Ordinal);
        foreach (var attr in ((IXmlElementSyntax)element).Attributes)
        {
            var attrName = GetQualifiedName(attr.NameNode);
            if (!string.IsNullOrEmpty(attrName) && !attributeSpans.ContainsKey(attrName))
            {
                attributeSpans[attrName] = ToContractSpan(attr.Span);
            }
        }

        var children = new List<XamlElementNode>();
        var childIndex = 0;
        foreach (var childSyntax in ((IXmlElementSyntax)element).Elements)
        {
            if (childSyntax is XmlElementSyntaxBase childElement)
            {
                children.Add(BuildElementNode(childElement, $"{designId}.{childIndex}"));
                childIndex++;
            }
        }

        return new XamlElementNode(
            designId,
            localName,
            prefix,
            fullSpan,
            startTagSpan,
            isSelfClosing,
            attributeSpans,
            children);
    }

    private static (double? Width, double? Height) ExtractDesignDimensions(XmlElementSyntaxBase root)
    {
        var blendPrefixes = new List<string>();
        var overridesDefaultDPrefix = false;

        foreach (var attr in ((IXmlElementSyntax)root).Attributes)
        {
            var attrPrefix = attr.NameNode?.Prefix?.Name?.Text;
            var attrLocal = attr.NameNode?.LocalName?.Text;

            if (string.Equals(attrPrefix, "xmlns", StringComparison.Ordinal) && !string.IsNullOrEmpty(attrLocal))
            {
                if (string.Equals(attr.Value, BlendDesignNamespace, StringComparison.Ordinal))
                {
                    blendPrefixes.Add(attrLocal!);
                }
                else if (string.Equals(attrLocal, "d", StringComparison.Ordinal))
                {
                    overridesDefaultDPrefix = true;
                }
            }
        }

        if (!overridesDefaultDPrefix && !blendPrefixes.Contains("d"))
        {
            blendPrefixes.Add("d");
        }

        double? width = null;
        double? height = null;

        foreach (var attr in ((IXmlElementSyntax)root).Attributes)
        {
            var attrPrefix = attr.NameNode?.Prefix?.Name?.Text;
            var attrLocal = attr.NameNode?.LocalName?.Text;
            if (string.IsNullOrEmpty(attrPrefix) || !blendPrefixes.Contains(attrPrefix!))
            {
                continue;
            }

            if (string.Equals(attrLocal, "DesignWidth", StringComparison.Ordinal) &&
                TryParsePositiveDouble(attr.Value, out var w))
            {
                width = w;
            }
            else if (string.Equals(attrLocal, "DesignHeight", StringComparison.Ordinal) &&
                TryParsePositiveDouble(attr.Value, out var h))
            {
                height = h;
            }
        }

        return (width, height);
    }

    private static bool TryParsePositiveDouble(string? raw, out double value)
    {
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            !double.IsNaN(value) &&
            !double.IsInfinity(value) &&
            value > 0)
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static List<DesignDiagnostic> CollectDiagnostics(XmlDocumentSyntax documentSyntax, LineOffsetIndex lineIndex)
    {
        var diagnostics = new List<DesignDiagnostic>();

        if (documentSyntax.RootSyntax is null)
        {
            diagnostics.Add(CreateDiagnostic("Missing root XAML element.", 0, lineIndex));
            return diagnostics;
        }

        WalkForDiagnostics(documentSyntax, lineIndex, diagnostics);
        return diagnostics;
    }

    private static void WalkForDiagnostics(SyntaxNode node, LineOffsetIndex lineIndex, List<DesignDiagnostic> diagnostics)
    {
        if (node is SkippedTokensTriviaSyntax skipped)
        {
            var text = skipped.ToFullString().Trim();
            diagnostics.Add(CreateDiagnostic($"Unexpected XAML tokens '{text}'.", skipped.Span.Start, lineIndex));
            return;
        }

        if (node is BadTokenSyntax badToken)
        {
            var text = badToken.ToFullString().Trim();
            diagnostics.Add(CreateDiagnostic($"Unexpected token '{text}'.", badToken.Span.Start, lineIndex));
            return;
        }

        if (node is XmlElementSyntax element)
        {
            WalkForDiagnostics(element.StartTag, lineIndex, diagnostics);

            if (element.Content is not null)
            {
                WalkForDiagnostics(element.Content, lineIndex, diagnostics);
            }

            if (element.EndTag is not null)
            {
                if (element.EndTag.Width == 0)
                {
                    var tagName = GetQualifiedName(element.StartTag.NameNode);
                    diagnostics.Add(CreateDiagnostic($"Missing closing tag for '<{tagName}>'.", element.EndTag.Span.Start, lineIndex));
                    return;
                }

                var startName = GetQualifiedName(element.StartTag.NameNode);
                var endName = GetQualifiedName(element.EndTag.NameNode);
                if (!string.IsNullOrEmpty(endName) && !string.Equals(startName, endName, StringComparison.Ordinal))
                {
                    diagnostics.Add(CreateDiagnostic(
                        $"Closing tag '</{endName}>' does not match opening tag '<{startName}>'.",
                        element.EndTag.NameNode.Span.Start,
                        lineIndex));
                }

                WalkForDiagnostics(element.EndTag, lineIndex, diagnostics);
            }

            return;
        }

        if (node is XmlStringSyntax xmlString)
        {
            var hasMissingQuote = false;
            var slotCount = xmlString.GetSlotCountIncludingTrivia();
            for (var i = 0; i < slotCount; i++)
            {
                var slot = xmlString.GetSlotIncludingTrivia(i);
                if (slot is not null && slot.IsToken && slot.Width == 0 &&
                    (slot.Kind == SyntaxKind.DoubleQuoteToken || slot.Kind == SyntaxKind.SingleQuoteToken))
                {
                    hasMissingQuote = true;
                }
            }

            if (hasMissingQuote)
            {
                diagnostics.Add(CreateDiagnostic("Attribute value has a missing or unterminated quote.", xmlString.Span.Start, lineIndex));
                return;
            }
        }

        if (node.IsToken)
        {
            if (node.Width == 0 && node.Kind != SyntaxKind.EndOfFileToken)
            {
                diagnostics.Add(CreateDiagnostic(DescribeMissingToken(node.Kind), node.Span.Start, lineIndex));
            }
        }

        var count = node.GetSlotCountIncludingTrivia();
        for (var i = 0; i < count; i++)
        {
            var child = node.GetSlotIncludingTrivia(i);
            if (child is not null)
            {
                WalkForDiagnostics(child, lineIndex, diagnostics);
            }
        }
    }

    private static string DescribeMissingToken(SyntaxKind kind) => kind switch
    {
        SyntaxKind.GreaterThanToken => "Expected '>' to close tag.",
        SyntaxKind.SlashGreaterThanToken => "Expected '/>' to close self-closing tag.",
        SyntaxKind.EqualsToken => "Expected '=' in attribute declaration.",
        SyntaxKind.XmlNameToken => "Expected element or attribute name.",
        _ => $"Missing expected XAML syntax token ({kind})."
    };

    private static DesignDiagnostic CreateDiagnostic(string message, int offset, LineOffsetIndex lineIndex)
    {
        var (line, column) = lineIndex.GetLineAndColumn(offset);
        return new DesignDiagnostic(DiagnosticSeverity.Error, message, line, column);
    }

    private sealed class LineOffsetIndex
    {
        private readonly int[] _lineStarts;
        private readonly int _textLength;

        public LineOffsetIndex(string text)
        {
            _textLength = text.Length;
            var starts = new List<int> { 0 };

            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }

                    starts.Add(i + 1);
                }
                else if (text[i] == '\n')
                {
                    starts.Add(i + 1);
                }
            }

            _lineStarts = starts.ToArray();
        }

        public (int Line, int Column) GetLineAndColumn(int offset)
        {
            var clamped = Math.Max(0, Math.Min(offset, _textLength));
            var idx = Array.BinarySearch(_lineStarts, clamped);
            var lineZeroBased = idx >= 0 ? idx : (~idx) - 1;
            var columnZeroBased = clamped - _lineStarts[lineZeroBased];
            return (lineZeroBased + 1, columnZeroBased + 1);
        }
    }
}
