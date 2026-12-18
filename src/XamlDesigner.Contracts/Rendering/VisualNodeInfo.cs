using XamlDesigner.Contracts.Geometry;

namespace XamlDesigner.Contracts.Rendering;

/// <summary>
/// Classifies the layout semantics of a visual element container for drag/drop and adorner behaviors.
/// </summary>
public enum LayoutContainerKind
{
    None = 0,
    Grid = 1,
    StackPanel = 2,
    Canvas = 3,
    RelativePanel = 4,
    SingleContent = 5,
    Panel = 6
}

/// <summary>
/// Immutable snapshot of a rendered visual tree node mapped back to its XAML source span.
/// </summary>
public sealed record VisualNodeInfo
{
    public VisualNodeInfo(
        string designId,
        string elementType,
        string? name,
        TextSpan xamlSpan,
        DesignRect bounds,
        LayoutContainerKind containerKind,
        IReadOnlyList<VisualNodeInfo>? children = null)
    {
        DesignId = designId ?? throw new ArgumentNullException(nameof(designId));
        ElementType = elementType ?? throw new ArgumentNullException(nameof(elementType));
        Name = name;
        XamlSpan = xamlSpan;
        Bounds = bounds;
        ContainerKind = containerKind;
        Children = children ?? Array.Empty<VisualNodeInfo>();
    }

    public string DesignId { get; }

    public string ElementType { get; }

    public string? Name { get; }

    public TextSpan XamlSpan { get; }

    public DesignRect Bounds { get; }

    public LayoutContainerKind ContainerKind { get; }

    public IReadOnlyList<VisualNodeInfo> Children { get; }
}
