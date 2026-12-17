using XamlDesigner.Contracts.Geometry;

namespace XamlDesigner.Core.Xaml;

/// <summary>
/// Immutable AST node representing a XAML element with deterministic design identity and exact source spans.
/// </summary>
public sealed record XamlElementNode
{
    public XamlElementNode(
        string designId,
        string localName,
        string? prefix,
        TextSpan fullSpan,
        TextSpan startTagSpan,
        bool isSelfClosing,
        IReadOnlyDictionary<string, TextSpan>? attributeSpans,
        IReadOnlyList<XamlElementNode>? children)
    {
        DesignId = designId ?? throw new ArgumentNullException(nameof(designId));
        LocalName = localName ?? throw new ArgumentNullException(nameof(localName));
        Prefix = prefix;
        FullSpan = fullSpan;
        StartTagSpan = startTagSpan;
        IsSelfClosing = isSelfClosing;
        AttributeSpans = attributeSpans ?? new Dictionary<string, TextSpan>(StringComparer.Ordinal);
        Children = children ?? Array.Empty<XamlElementNode>();
    }

    public string DesignId { get; }

    public string LocalName { get; }

    public string? Prefix { get; }

    public TextSpan FullSpan { get; }

    public TextSpan StartTagSpan { get; }

    public bool IsSelfClosing { get; }

    public IReadOnlyDictionary<string, TextSpan> AttributeSpans { get; }

    public IReadOnlyList<XamlElementNode> Children { get; }
}
