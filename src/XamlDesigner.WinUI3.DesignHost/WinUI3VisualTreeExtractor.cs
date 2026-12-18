using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using XamlDesigner.Contracts.Geometry;
using XamlDesigner.Contracts.Rendering;

namespace XamlDesigner.WinUI3.DesignHost;

/// <summary>
/// Extracts a serializable <see cref="VisualNodeInfo"/> tree from a live WinUI 3 visual tree,
/// mapping <c>__xd:&lt;DesignId&gt;</c> tags and element bounds relative to the root visual.
/// </summary>
public static class WinUI3VisualTreeExtractor
{
    public const string DesignTagPrefix = "__xd:";

    public static VisualNodeInfo Extract(UIElement rootElement)
    {
        if (rootElement is null)
        {
            throw new ArgumentNullException(nameof(rootElement));
        }

        var rootDesignId = TryGetDesignId(rootElement) ?? "__root";
        var children = new List<VisualNodeInfo>();
        CollectTaggedDescendants(rootElement, rootElement, children);

        return new VisualNodeInfo(
            designId: rootDesignId,
            elementType: rootElement.GetType().Name,
            name: TryGetElementName(rootElement),
            xamlSpan: new TextSpan(0, 0),
            bounds: ComputeBounds(rootElement, rootElement),
            containerKind: ClassifyContainer(rootElement),
            children: children);
    }

    public static string? TryGetDesignId(DependencyObject element)
    {
        if (element is FrameworkElement fe &&
            fe.Tag is string tag &&
            tag.StartsWith(DesignTagPrefix, StringComparison.Ordinal) &&
            tag.Length > DesignTagPrefix.Length)
        {
            return tag.Substring(DesignTagPrefix.Length);
        }

        return null;
    }

    public static LayoutContainerKind ClassifyContainer(DependencyObject element) =>
        element switch
        {
            Grid => LayoutContainerKind.Grid,
            StackPanel => LayoutContainerKind.StackPanel,
            Canvas => LayoutContainerKind.Canvas,
            RelativePanel => LayoutContainerKind.RelativePanel,
            Panel => LayoutContainerKind.Panel,
            ContentControl => LayoutContainerKind.SingleContent,
            Border => LayoutContainerKind.SingleContent,
            Viewbox => LayoutContainerKind.SingleContent,
            _ => LayoutContainerKind.None
        };

    private static void CollectTaggedDescendants(
        DependencyObject parent,
        UIElement rootVisual,
        List<VisualNodeInfo> targetList)
    {
        var childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < childCount; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is null)
            {
                continue;
            }

            var designId = TryGetDesignId(child);
            if (designId is not null)
            {
                var grandChildren = new List<VisualNodeInfo>();
                CollectTaggedDescendants(child, rootVisual, grandChildren);

                var bounds = child is UIElement uiChild
                    ? ComputeBounds(uiChild, rootVisual)
                    : DesignRect.Empty;

                targetList.Add(new VisualNodeInfo(
                    designId: designId,
                    elementType: child.GetType().Name,
                    name: TryGetElementName(child),
                    xamlSpan: new TextSpan(0, 0),
                    bounds: bounds,
                    containerKind: ClassifyContainer(child),
                    children: grandChildren));
            }
            else
            {
                // Skip untagged internal template parts while still collecting any tagged descendants.
                CollectTaggedDescendants(child, rootVisual, targetList);
            }
        }
    }

    private static string? TryGetElementName(DependencyObject element) =>
        element is FrameworkElement fe && !string.IsNullOrEmpty(fe.Name)
            ? fe.Name
            : null;

    private static DesignRect ComputeBounds(UIElement element, UIElement rootVisual)
    {
        double x = 0;
        double y = 0;

        if (!ReferenceEquals(element, rootVisual))
        {
            try
            {
                var transform = element.TransformToVisual(rootVisual);
                var origin = transform.TransformPoint(new Point(0, 0));
                if (!double.IsNaN(origin.X) && !double.IsInfinity(origin.X))
                {
                    x = origin.X;
                }

                if (!double.IsNaN(origin.Y) && !double.IsInfinity(origin.Y))
                {
                    y = origin.Y;
                }
            }
            catch (Exception)
            {
                // Element may not yet be connected to a live visual tree; keep (0, 0) fallback.
            }
        }

        double width = 0;
        double height = 0;

        if (element is FrameworkElement fe)
        {
            width = fe.ActualWidth;
            height = fe.ActualHeight;
        }

        if (width <= 0 || double.IsNaN(width))
        {
            var renderWidth = element.RenderSize.Width;
            width = double.IsNaN(renderWidth) || renderWidth < 0 ? 0 : renderWidth;
        }

        if (height <= 0 || double.IsNaN(height))
        {
            var renderHeight = element.RenderSize.Height;
            height = double.IsNaN(renderHeight) || renderHeight < 0 ? 0 : renderHeight;
        }

        return new DesignRect(x, y, width, height);
    }
}
