using XamlDesigner.Contracts.Geometry;
using XamlDesigner.Contracts.Rendering;
using XamlDesigner.Core.Surface;
using Xunit;

namespace XamlDesigner.Core.Tests;

public class DesignSurfaceControllerTests
{
    [Fact]
    public void HitTestViewport_OverlappingSiblingsSelectsLastSiblingAndSkipsCollapsed()
    {
        // Review Focus #3
        var back = new VisualNodeInfo("0.0", "Border", null, new TextSpan(0, 1), new DesignRect(0, 0, 100, 100), LayoutContainerKind.SingleContent, Array.Empty<VisualNodeInfo>());
        var front = new VisualNodeInfo("0.1", "Button", null, new TextSpan(1, 1), new DesignRect(20, 20, 60, 40), LayoutContainerKind.None, Array.Empty<VisualNodeInfo>());
        var collapsed = new VisualNodeInfo("0.2", "Button", null, new TextSpan(2, 1), new DesignRect(20, 20, 0, 0), LayoutContainerKind.None, Array.Empty<VisualNodeInfo>());
        var root = new VisualNodeInfo("0", "Grid", null, new TextSpan(0, 10), new DesignRect(0, 0, 200, 200), LayoutContainerKind.Grid, new[] { back, front, collapsed });

        var controller = new DesignSurfaceController();
        controller.UpdateVisualTree(root);
        controller.SetZoom(2.0);
        controller.SetPan(10, 20);

        // Logical (30, 30) -> Viewport (30*2 + 10 = 70, 30*2 + 20 = 80)
        var hit = controller.HitTestViewport(70, 80);
        Assert.Equal("0.1", hit?.DesignId);
    }

    [Fact]
    public void HitTestViewport_DeepestChildWinsAndMissOutsideRootReturnsNull()
    {
        var leaf = new VisualNodeInfo("0.0.0", "TextBlock", null, new TextSpan(3, 1), new DesignRect(30, 30, 40, 20), LayoutContainerKind.None, Array.Empty<VisualNodeInfo>());
        var panel = new VisualNodeInfo("0.0", "Border", null, new TextSpan(1, 1), new DesignRect(10, 10, 100, 100), LayoutContainerKind.SingleContent, new[] { leaf });
        var root = new VisualNodeInfo("0", "Grid", null, new TextSpan(0, 10), new DesignRect(0, 0, 200, 200), LayoutContainerKind.Grid, new[] { panel });

        var controller = new DesignSurfaceController();
        controller.UpdateVisualTree(root);

        Assert.Equal("0.0.0", controller.HitTestViewport(50, 40)?.DesignId);
        Assert.Equal("0.0", controller.HitTestViewport(15, 15)?.DesignId);
        Assert.Equal("0", controller.HitTestViewport(180, 180)?.DesignId);
        Assert.Null(controller.HitTestViewport(250, 250));
    }

    [Fact]
    public void HitTestViewport_EmptyTreeReturnsNull()
    {
        var controller = new DesignSurfaceController();

        Assert.Null(controller.HitTestViewport(10, 10));
    }

    [Fact]
    public void ComputeSelectionOverlay_ProducesEightResizeHandlesInViewportSpace()
    {
        var child = new VisualNodeInfo("0.0", "Button", null, new TextSpan(0, 1), new DesignRect(10, 20, 100, 40), LayoutContainerKind.None, Array.Empty<VisualNodeInfo>());
        var root = new VisualNodeInfo("0", "Grid", null, new TextSpan(0, 10), new DesignRect(0, 0, 200, 200), LayoutContainerKind.Grid, new[] { child });

        var controller = new DesignSurfaceController();
        controller.UpdateVisualTree(root);
        controller.Select("0.0");

        var overlay = controller.ComputeSelectionOverlay();
        Assert.Single(overlay.Boxes);
        Assert.Equal(8, overlay.Boxes[0].Handles.Count);
        Assert.Equal(new DesignRect(10, 20, 100, 40), overlay.Boxes[0].ViewportBounds);

        var handles = overlay.Boxes[0].Handles;
        Assert.Equal(new HandlePoint(ResizeHandleKind.TopLeft, 10, 20), handles[0]);
        Assert.Equal(new HandlePoint(ResizeHandleKind.Top, 60, 20), handles[1]);
        Assert.Equal(new HandlePoint(ResizeHandleKind.TopRight, 110, 20), handles[2]);
        Assert.Equal(new HandlePoint(ResizeHandleKind.Right, 110, 40), handles[3]);
        Assert.Equal(new HandlePoint(ResizeHandleKind.BottomRight, 110, 60), handles[4]);
        Assert.Equal(new HandlePoint(ResizeHandleKind.Bottom, 60, 60), handles[5]);
        Assert.Equal(new HandlePoint(ResizeHandleKind.BottomLeft, 10, 60), handles[6]);
        Assert.Equal(new HandlePoint(ResizeHandleKind.Left, 10, 40), handles[7]);
    }

    [Fact]
    public void ComputeSelectionOverlay_AppliesZoomAndPanToBoundsAndHandles()
    {
        var child = new VisualNodeInfo("0.0", "Button", null, new TextSpan(0, 1), new DesignRect(10, 20, 100, 40), LayoutContainerKind.None, Array.Empty<VisualNodeInfo>());
        var root = new VisualNodeInfo("0", "Grid", null, new TextSpan(0, 10), new DesignRect(0, 0, 200, 200), LayoutContainerKind.Grid, new[] { child });

        var controller = new DesignSurfaceController();
        controller.UpdateVisualTree(root);
        controller.SetZoom(2.0);
        controller.SetPan(10, 5);
        controller.Select("0.0");

        var overlay = controller.ComputeSelectionOverlay();
        var box = Assert.Single(overlay.Boxes);
        Assert.Equal("0.0", box.DesignId);
        Assert.Equal(new DesignRect(30, 45, 200, 80), box.ViewportBounds);
        Assert.Equal(new HandlePoint(ResizeHandleKind.TopLeft, 30, 45), box.Handles[0]);
        Assert.Equal(new HandlePoint(ResizeHandleKind.BottomRight, 230, 125), box.Handles[4]);
    }

    [Fact]
    public void SetZoom_ClampsBetweenQuarterAndFour()
    {
        var controller = new DesignSurfaceController();
        Assert.Equal(1.0, controller.Zoom);

        controller.SetZoom(0.1);
        Assert.Equal(0.25, controller.Zoom);

        controller.SetZoom(8.0);
        Assert.Equal(4.0, controller.Zoom);

        controller.SetZoom(1.5);
        Assert.Equal(1.5, controller.Zoom);

        Assert.Throws<ArgumentOutOfRangeException>(() => controller.SetZoom(double.NaN));
    }

    [Fact]
    public void CoordinateTransforms_RoundTripWithZoomAndPan()
    {
        var controller = new DesignSurfaceController();
        controller.SetZoom(1.5);
        controller.SetPan(-30, 45);

        var viewport = controller.LogicalToViewport(20, 40);
        Assert.Equal((0.0, 105.0), viewport);

        var logical = controller.ViewportToLogical(viewport.X, viewport.Y);
        Assert.Equal(20.0, logical.X, precision: 6);
        Assert.Equal(40.0, logical.Y, precision: 6);
    }

    [Fact]
    public void Select_AdditiveMultiSelectDeduplicatesAndClearSelectionEmpties()
    {
        var first = new VisualNodeInfo("0.0", "Button", null, new TextSpan(0, 1), new DesignRect(0, 0, 50, 30), LayoutContainerKind.None, Array.Empty<VisualNodeInfo>());
        var second = new VisualNodeInfo("0.1", "TextBlock", null, new TextSpan(1, 1), new DesignRect(60, 0, 50, 30), LayoutContainerKind.None, Array.Empty<VisualNodeInfo>());
        var root = new VisualNodeInfo("0", "Grid", null, new TextSpan(0, 10), new DesignRect(0, 0, 200, 200), LayoutContainerKind.Grid, new[] { first, second });

        var controller = new DesignSurfaceController();
        controller.UpdateVisualTree(root);

        controller.Select("0.0");
        Assert.Equal(new[] { "0.0" }, controller.SelectedIds);

        controller.Select("0.1", additive: true);
        controller.Select("0.1", additive: true);
        Assert.Equal(new[] { "0.0", "0.1" }, controller.SelectedIds);

        controller.Select("0.1", additive: false);
        Assert.Equal(new[] { "0.1" }, controller.SelectedIds);

        controller.Select("missing", additive: true);
        Assert.Equal(new[] { "0.1" }, controller.SelectedIds);

        controller.ClearSelection();
        Assert.Empty(controller.SelectedIds);
        Assert.Empty(controller.ComputeSelectionOverlay().Boxes);
    }

    [Fact]
    public void UpdateVisualTree_PrunesStaleSelectedIdsAndPreservesRemaining()
    {
        var first = new VisualNodeInfo("0.0", "Button", null, new TextSpan(0, 1), new DesignRect(0, 0, 50, 30), LayoutContainerKind.None, Array.Empty<VisualNodeInfo>());
        var second = new VisualNodeInfo("0.1", "TextBlock", null, new TextSpan(1, 1), new DesignRect(60, 0, 50, 30), LayoutContainerKind.None, Array.Empty<VisualNodeInfo>());
        var initialRoot = new VisualNodeInfo("0", "Grid", null, new TextSpan(0, 10), new DesignRect(0, 0, 200, 200), LayoutContainerKind.Grid, new[] { first, second });

        var controller = new DesignSurfaceController();
        controller.UpdateVisualTree(initialRoot);
        controller.Select("0.0");
        controller.Select("0.1", additive: true);

        var updatedRoot = new VisualNodeInfo("0", "Grid", null, new TextSpan(0, 10), new DesignRect(0, 0, 200, 200), LayoutContainerKind.Grid, new[] { second });
        controller.UpdateVisualTree(updatedRoot);

        Assert.Equal(new[] { "0.1" }, controller.SelectedIds);

        controller.UpdateVisualTree(null);
        Assert.Empty(controller.SelectedIds);
    }
}
