using XamlDesigner.Contracts.Rendering;

namespace XamlDesigner.Core.Xaml;

/// <summary>
/// Parsed representation of a XAML source document with deterministic element IDs, design dimensions, and diagnostics.
/// </summary>
public sealed record XamlDocumentModel
{
    private readonly Dictionary<string, XamlElementNode> _nodesById;

    public XamlDocumentModel(
        string sourceText,
        XamlElementNode? root,
        double? designWidth,
        double? designHeight,
        IReadOnlyList<DesignDiagnostic>? diagnostics)
    {
        SourceText = sourceText ?? throw new ArgumentNullException(nameof(sourceText));
        Root = root;
        DesignWidth = designWidth;
        DesignHeight = designHeight;
        Diagnostics = diagnostics ?? Array.Empty<DesignDiagnostic>();
        _nodesById = new Dictionary<string, XamlElementNode>(StringComparer.Ordinal);

        if (root is not null)
        {
            IndexTree(root, _nodesById);
        }
    }

    public string SourceText { get; }

    public XamlElementNode? Root { get; }

    public double? DesignWidth { get; }

    public double? DesignHeight { get; }

    public IReadOnlyList<DesignDiagnostic> Diagnostics { get; }

    /// <summary>
    /// Looks up a parsed XAML element by its deterministic design ID (e.g. "0", "0.0.1").
    /// </summary>
    public XamlElementNode? FindById(string designId)
    {
        if (string.IsNullOrEmpty(designId))
        {
            return null;
        }

        return _nodesById.TryGetValue(designId, out var node) ? node : null;
    }

    private static void IndexTree(XamlElementNode node, Dictionary<string, XamlElementNode> index)
    {
        index[node.DesignId] = node;
        foreach (var child in node.Children)
        {
            IndexTree(child, index);
        }
    }
}
