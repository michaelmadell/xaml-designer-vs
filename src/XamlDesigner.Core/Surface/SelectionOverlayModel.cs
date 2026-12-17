using XamlDesigner.Contracts.Geometry;

namespace XamlDesigner.Core.Surface;

/// <summary>
/// Viewport-space coordinate of an individual selection resize handle.
/// </summary>
public readonly record struct HandlePoint(ResizeHandleKind Kind, double X, double Y);

/// <summary>
/// Viewport-space selection box and eight resize handles for a selected visual node.
/// </summary>
public sealed record SelectionBoxModel
{
    public SelectionBoxModel(
        string designId,
        DesignRect viewportBounds,
        IReadOnlyList<HandlePoint>? handles)
    {
        DesignId = designId ?? throw new ArgumentNullException(nameof(designId));
        ViewportBounds = viewportBounds;
        Handles = handles ?? Array.Empty<HandlePoint>();
    }

    public string DesignId { get; }

    public DesignRect ViewportBounds { get; }

    public IReadOnlyList<HandlePoint> Handles { get; }
}

/// <summary>
/// Viewport-space selection overlay geometry for all currently selected visual nodes.
/// </summary>
public sealed record SelectionOverlayModel
{
    public SelectionOverlayModel(IReadOnlyList<SelectionBoxModel>? boxes)
    {
        Boxes = boxes ?? Array.Empty<SelectionBoxModel>();
    }

    public IReadOnlyList<SelectionBoxModel> Boxes { get; }
}
