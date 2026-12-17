# Extensible XAML Visual Designer (Phase 1: Foundation & WinUI 3 Vertical Slice) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build the end-to-end Phase 1 vertical slice of the extensible Visual Studio XAML Visual Designer: shared contracts, syntax-preserving XAML round-trip engine, selection/hit-test core, Named Pipe JSON-RPC + shared-memory frame protocol, out-of-process WinUI 3 `DesignHost` + provider plugin, host lifecycle manager, and the Visual Studio 2022+ split-view VSIX editor shell.

**Architecture:** A classic VSSDK (`.NET Framework 4.7.2`) Visual Studio extension hosts a split-view editor (WPF visual canvas + native VS XAML text editor over a shared `IVsTextBuffer`) and loads framework plugins via `netstandard2.0` contracts. When a supported WinUI 3 `.xaml` file opens, a session manager spawns an out-of-process `.NET 8+` `WinUI3.DesignHost` that renders the real WinUI 3 visual tree offscreen into a double-buffered Memory-Mapped File (BGRA32) and returns element bounding boxes and diagnostics over Named Pipe JSON-RPC, while VS renders a framework-agnostic vector selection overlay on top.

**Tech Stack:** C# 12, `.NET Standard 2.0` (Contracts/Core/Protocol), `.NET Framework 4.7.2` (VSSDK VSIX), `.NET 8` (`net8.0-windows10.0.19041.0` + `Microsoft.WindowsAppSDK`), `Microsoft.Language.Xml`, `StreamJsonRpc`, xUnit.

**Spec:** [2026-12-17-xaml-visual-designer-design.md](file:///c:/Users/monke/source/repos/visual-designer-xaml/docs/superpowers/specs/2026-12-17-xaml-visual-designer-design.md) *(Note: Phases 2–4 from Section 5.8 will each get their own plan after Phase 1 is verified.)*

## Global Constraints

- **Host IDE:** Visual Studio 2022+ (64-bit, `devenv.exe`, `.NET Framework 4.7.2`) using classic VSSDK.
- **Runtime Boundary:** `XamlDesigner.Contracts`, `XamlDesigner.Core`, and `XamlDesigner.Protocol` MUST target `netstandard2.0` with zero WinUI/WinRT/WPF dependencies.
- **Zero WinUI Lock-In:** No WinUI 3 or Windows App SDK types may appear outside `XamlDesigner.Providers.WinUI3` and `XamlDesigner.WinUI3.DesignHost`.
- **XAML-Only v1:** No `.xaml.cs` code-behind parsing or mutation.
- **WinUI 3 v1 Matrix:** C# `.NET 8+` Packaged (MSIX) and Unpackaged projects; supports `Window`, `Page`, and `UserControl` roots with `App.xaml` merged dictionaries; honors `d:DesignWidth`/`d:DesignHeight` and strips `x:Class`, `x:Bind`, and event attributes only in the transient host copy.
- **VS Stability:** Arbitrary NuGet `.Design` assemblies are NEVER loaded in-process into `devenv.exe`; all plugin metadata/adorners cross IPC as serializable descriptors.
- **Default Activation Safety:** `EditorFactory` returns `VS_E_UNSUPPORTEDFORMAT` for unsupported projects (WPF, MAUI, UWP, C++) or when disabled by user setting.

## Review Focus

1. **Malformed XAML mid-keystroke:** Unclosed tags, partial attributes, and complex `{x:Bind Path, Converter=..., Mode=TwoWay}` expressions must parse and rewrite cleanly without throwing exceptions, returning structured diagnostics (pinned in Task 2).
2. **Self-closing element expansion & formatting preservation:** Inserting a child into `<StackPanel />` must expand to `<StackPanel>...</StackPanel>` while preserving CRLF/LF line endings, indentation, comments, and untouched attributes (pinned in Task 3).
3. **Overlapping & collapsed elements in hit-testing:** Overlapping siblings must select the top-most (last-rendered) sibling, and zero-size/collapsed elements (`Width == 0 || Height == 0`) must be skipped (pinned in Task 4).
4. **Viewport growth & abrupt host crash on IPC:** Growing the rendered viewport past initial MMF capacity must safely resize/reopen the shared frame buffer without tearing, and an unexpected host crash must fault pending RPC calls cleanly without hanging (pinned in Task 5 & Task 7).
5. **Broken `App.xaml` / XAML runtime error recovery:** Missing `App.xaml` or invalid `StaticResource` must return a structured `DesignDiagnostic` without terminating `WinUI3.DesignHost`, and subsequent valid renders on the same host must succeed (pinned in Task 6).

---

## File Structure

- `XamlDesigner.sln`, `Directory.Build.props`, `.gitignore` — Solution root & shared build settings.
- `src/XamlDesigner.Contracts/` — `netstandard2.0` extensibility interfaces & immutable DTOs (`DesignRect`, `TextSpan`, `VisualNodeInfo`, `RenderResult`, `DesignDiagnostic`, `ControlMetadata`, `AdornerDescriptor`, `IXamlFrameworkProvider`, `IControlToolkitProvider`).
- `src/XamlDesigner.Core/` — `netstandard2.0` XAML parser & transient rewriter (`XamlSourceParser`, `DesignXamlRewriter`), surgical round-trip editor (`XamlSurgicalEditor`), design surface geometry & hit-testing (`DesignSurfaceController`), and host lifecycle manager (`DesignHostSessionManager`).
- `src/XamlDesigner.Protocol/` — `netstandard2.0` `IDesignHostRpc`, `SharedFrameBuffer` (MMF BGRA32 transport), `DesignHostPipeServer`, `DesignHostPipeClient`.
- `src/XamlDesigner.Providers.WinUI3/` — `netstandard2.0` `WinUI3FrameworkProvider` (project detection, packaged/unpackaged + unbuilt launch specs).
- `src/XamlDesigner.WinUI3.DesignHost/` — `net8.0-windows10.0.19041.0` out-of-process Windows App SDK render host executable.
- `src/XamlDesigner.VsExtension/` — `net472` VSSDK VSIX package, `EditorFactory`, split-view `WindowPane`, WPF `DesignerCanvasControl` + overlay, `EditorActivationPolicy`, `DesignerViewModel`.
- `tests/*` — xUnit test projects matching each library.

---

### Task 1: Solution Scaffold & `XamlDesigner.Contracts`

**Files:**
- Create: `.gitignore`, `Directory.Build.props`, `XamlDesigner.sln`
- Create: `src/XamlDesigner.Contracts/XamlDesigner.Contracts.csproj`
- Create: `src/XamlDesigner.Contracts/Geometry/DesignRect.cs`
- Create: `src/XamlDesigner.Contracts/Geometry/TextSpan.cs`
- Create: `src/XamlDesigner.Contracts/Rendering/VisualNodeInfo.cs`
- Create: `src/XamlDesigner.Contracts/Rendering/RenderResult.cs`
- Create: `src/XamlDesigner.Contracts/Extensibility/ProjectContext.cs`
- Create: `src/XamlDesigner.Contracts/Extensibility/HostLaunchSpec.cs`
- Create: `src/XamlDesigner.Contracts/Extensibility/ControlMetadata.cs`
- Create: `src/XamlDesigner.Contracts/Extensibility/IXamlFrameworkProvider.cs`
- Create: `src/XamlDesigner.Contracts/Extensibility/IControlToolkitProvider.cs`
- Test: `tests/XamlDesigner.Contracts.Tests/XamlDesigner.Contracts.Tests.csproj`
- Test: `tests/XamlDesigner.Contracts.Tests/ContractModelsTests.cs`

**Interfaces:**
- Consumes: None
- Produces:
  - `DesignRect(double X, double Y, double Width, double Height)` with `Contains(double x, double y) -> bool` and `IsEmpty -> bool`
  - `TextSpan(int Start, int Length)` with `End -> int`
  - `enum LayoutContainerKind { None, Grid, StackPanel, Canvas, RelativePanel, SingleContent, Panel }`
  - `enum DiagnosticSeverity { Info, Warning, Error }`
  - `DesignDiagnostic(DiagnosticSeverity Severity, string Message, int Line, int Column)`
  - `VisualNodeInfo(string DesignId, string ElementType, string? Name, TextSpan XamlSpan, DesignRect Bounds, LayoutContainerKind ContainerKind, IReadOnlyList<VisualNodeInfo> Children)`
  - `RenderResult(bool Success, long FrameSequence, int PixelWidth, int PixelHeight, double DpiScale, VisualNodeInfo? RootNode, IReadOnlyList<DesignDiagnostic> Diagnostics)`
  - `ProjectContext(string ProjectPath, string ProjectDirectory, string TargetFramework, string OutputAssemblyPath, bool IsPackaged, bool UseWinUI, IReadOnlyList<string> PackageReferences, string Language)`
  - `HostLaunchSpec(string ExecutablePath, string Arguments, string WorkingDirectory, bool IsUnbuiltFallback)`
  - `ControlMetadata`, `PropertyMetadataModel`, `AdornerDescriptor`
  - `IXamlFrameworkProvider` (`FrameworkId`, `DisplayName`, `DefaultXmlNamespace`, `CanHandleProject(ProjectContext)`, `GetHostLaunchSpec(ProjectContext, string pipeName, string mmfName)`, `GetBuiltInControls()`)
  - `IControlToolkitProvider` (`ToolkitId`, `DisplayName`, `DiscoverControls(ProjectContext)`, `GetAdorners(VisualNodeInfo)`)

- [ ] **Step 1: Initialize git repo, `.gitignore`, `Directory.Build.props`, and solution/test projects**

Initialize git (`git init`), add standard `.NET`/`VS` `.gitignore`, create `Directory.Build.props` (`LangVersion` = `latest`, `Nullable` = `enable`, `ImplicitUsings` = `enable`), and create `XamlDesigner.sln`, `src/XamlDesigner.Contracts/XamlDesigner.Contracts.csproj` (`netstandard2.0`), and `tests/XamlDesigner.Contracts.Tests/XamlDesigner.Contracts.Tests.csproj` (`net8.0`, xUnit).

- [ ] **Step 2: Write the failing tests in `tests/XamlDesigner.Contracts.Tests/ContractModelsTests.cs`**

```csharp
[Fact]
public void DesignRect_Contains_IncludesBoundsAndExcludesEmptyRect()
{
    var rect = new DesignRect(10, 20, 100, 50);
    Assert.True(rect.Contains(10, 20));
    Assert.True(rect.Contains(110, 70));
    Assert.False(rect.Contains(111, 70));
    Assert.False(new DesignRect(10, 20, 0, 50).Contains(10, 20));
}

[Fact]
public void TextSpan_RejectsNegativeStartOrLength()
{
    Assert.Throws<ArgumentOutOfRangeException>(() => new TextSpan(-1, 5));
    Assert.Throws<ArgumentOutOfRangeException>(() => new TextSpan(0, -1));
    Assert.Equal(15, new TextSpan(10, 5).End);
}

[Fact]
public void RenderResult_DefaultsEmptyDiagnostics()
{
    var result = RenderResult.Failure(new[] { new DesignDiagnostic(DiagnosticSeverity.Error, "Parse error", 3, 5) });
    Assert.False(result.Success);
    Assert.Single(result.Diagnostics);
    Assert.Equal(3, result.Diagnostics[0].Line);
}
```

- [ ] **Step 3: Run tests to verify they fail**

Run: `dotnet test tests/XamlDesigner.Contracts.Tests/XamlDesigner.Contracts.Tests.csproj`
Expected: FAIL with missing types `DesignRect`, `TextSpan`, `RenderResult`.

- [ ] **Step 4: Implement all contract types and interfaces in `src/XamlDesigner.Contracts/`**

Implement immutable classes/structs (note: `netstandard2.0` compatibility—provide clean constructors and `IsExternalInit` shim if using `init`/`record`, or plain immutable classes) for all types listed in `Interfaces.Produces`.

- [ ] **Step 5: Run tests to verify they pass**

Run: `dotnet test tests/XamlDesigner.Contracts.Tests/XamlDesigner.Contracts.Tests.csproj`
Expected: PASS (all tests green).

- [ ] **Step 6: Commit**

```powershell
git add .gitignore Directory.Build.props XamlDesigner.sln src/XamlDesigner.Contracts tests/XamlDesigner.Contracts.Tests
git commit -m "feat: scaffold solution and define XamlDesigner.Contracts"
```

---

### Task 2: Syntax-Preserving XAML Parser & Transient Host Rewriter (`XamlDesigner.Core`)

**Files:**
- Create: `src/XamlDesigner.Core/XamlDesigner.Core.csproj` (`netstandard2.0`, `Microsoft.Language.Xml` package, references `XamlDesigner.Contracts`)
- Create: `src/XamlDesigner.Core/Xaml/XamlElementNode.cs`
- Create: `src/XamlDesigner.Core/Xaml/XamlDocumentModel.cs`
- Create: `src/XamlDesigner.Core/Xaml/XamlSourceParser.cs`
- Create: `src/XamlDesigner.Core/Xaml/DesignXamlRewriter.cs`
- Test: `tests/XamlDesigner.Core.Tests/XamlDesigner.Core.Tests.csproj` (`net8.0`, xUnit)
- Test: `tests/XamlDesigner.Core.Tests/XamlSourceParserTests.cs`
- Test: `tests/XamlDesigner.Core.Tests/DesignXamlRewriterTests.cs`

**Interfaces:**
- Consumes: `TextSpan`, `DesignDiagnostic`, `DiagnosticSeverity` from Task 1
- Produces:
  - `XamlElementNode(string DesignId, string LocalName, string? Prefix, TextSpan FullSpan, TextSpan StartTagSpan, bool IsSelfClosing, IReadOnlyDictionary<string, TextSpan> AttributeSpans, IReadOnlyList<XamlElementNode> Children)`
  - `XamlDocumentModel(string SourceText, XamlElementNode? Root, double? DesignWidth, double? DesignHeight, IReadOnlyList<DesignDiagnostic> Diagnostics)` with `FindById(string designId) -> XamlElementNode?`
  - `XamlSourceParser.Parse(string xaml) -> XamlDocumentModel`
  - `RewrittenXamlResult(string HostXaml, IReadOnlyDictionary<string, TextSpan> DesignIdToSpan, string OriginalRootType, IReadOnlyList<DesignDiagnostic> Diagnostics)`
  - `DesignXamlRewriter.RewriteForHost(string xaml, string designTagAttribute = "Tag") -> RewrittenXamlResult`

- [ ] **Step 1: Create `XamlDesigner.Core` and `XamlDesigner.Core.Tests` projects and add to `XamlDesigner.sln`**

Add `Microsoft.Language.Xml` NuGet reference to `XamlDesigner.Core.csproj`.

- [ ] **Step 2: Write failing tests in `XamlSourceParserTests.cs` and `DesignXamlRewriterTests.cs`**

```csharp
[Fact]
public void Parse_AssignsDeterministicDesignIdsAndExtractsDesignDimensions()
{
    var xaml = """
        <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
              xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
              mc:Ignorable="d" d:DesignWidth="800" d:DesignHeight="600">
            <Grid><Button Content="OK" /></Grid>
        </Page>
        """;
    var doc = XamlSourceParser.Parse(xaml);
    Assert.Empty(doc.Diagnostics);
    Assert.Equal(800, doc.DesignWidth);
    Assert.Equal(600, doc.DesignHeight);
    Assert.Equal("0", doc.Root!.DesignId);
    Assert.Equal("0.0", doc.Root.Children[0].DesignId);
    Assert.Equal("0.0.0", doc.Root.Children[0].Children[0].DesignId);
}

[Fact]
public void Parse_MalformedXamlMidKeystroke_ReturnsDiagnosticsWithoutThrowing()
{
    // Review Focus #1
    var malformed = "<Page><Grid><Button Content=\"Hello\" ";
    var doc = XamlSourceParser.Parse(malformed);
    Assert.NotEmpty(doc.Diagnostics);
    Assert.NotNull(doc.Root);
}

[Fact]
public void RewriteForHost_RewritesWindowRootAndStripsXClassXBindAndEvents()
{
    // Review Focus #1
    var xaml = """
        <Window x:Class="MyApp.MainWindow"
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Grid>
                <Button Content="{x:Bind ViewModel.Title, Converter={StaticResource Conv}, Mode=TwoWay}" Click="OnClick" />
            </Grid>
        </Window>
        """;
    var rewritten = DesignXamlRewriter.RewriteForHost(xaml);
    Assert.Equal("Window", rewritten.OriginalRootType);
    Assert.DoesNotContain("<Window", rewritten.HostXaml);
    Assert.DoesNotContain("x:Class", rewritten.HostXaml);
    Assert.DoesNotContain("x:Bind", rewritten.HostXaml);
    Assert.DoesNotContain("Click=", rewritten.HostXaml);
    Assert.Contains("<Grid", rewritten.HostXaml);
    Assert.True(rewritten.DesignIdToSpan.ContainsKey("0.0.0"));
}
```

- [ ] **Step 3: Run tests to verify they fail**

Run: `dotnet test tests/XamlDesigner.Core.Tests/XamlDesigner.Core.Tests.csproj`
Expected: FAIL with missing `XamlSourceParser` and `DesignXamlRewriter`.

- [ ] **Step 4: Implement `XamlSourceParser` and `DesignXamlRewriter`**

Use `Microsoft.Language.Xml.Parser.ParseText(xaml)` to build `XamlDocumentModel` with exact spans and diagnostic line/column mapping. In `DesignXamlRewriter`, transform `<Window ...>...</Window>` into `<Grid ...>...</Grid>`, strip `x:Class`, `{x:Bind ...}` attribute assignments, and common event attributes (`Click`, `Loaded`, `Unloaded`, `Tapped`, `DoubleTapped`, `SelectionChanged`, `TextChanged`, `ValueChanged`, `Checked`, `Unchecked`, `PointerPressed`, `PointerReleased`, `KeyDown`, `KeyUp`), and inject a transient `__xd:<DesignId>` marker into `Tag` (or preserve existing `Tag` by encoding only when absent / via attached property fallback) while recording `DesignId -> TextSpan`.

- [ ] **Step 5: Run tests to verify they pass**

Run: `dotnet test tests/XamlDesigner.Core.Tests/XamlDesigner.Core.Tests.csproj`
Expected: PASS.

- [ ] **Step 6: Commit**

```powershell
git add XamlDesigner.sln src/XamlDesigner.Core tests/XamlDesigner.Core.Tests
git commit -m "feat: add syntax-preserving XAML parser and host rewriter"
```

---

### Task 3: Surgical XAML Round-Trip Mutator (`XamlDesigner.Core`)

**Files:**
- Create: `src/XamlDesigner.Core/Xaml/TextSpanChange.cs`
- Create: `src/XamlDesigner.Core/Xaml/XamlSurgicalEditor.cs`
- Test: `tests/XamlDesigner.Core.Tests/XamlSurgicalEditorTests.cs`

**Interfaces:**
- Consumes: `XamlSourceParser`, `XamlDocumentModel`, `TextSpan` from Tasks 1–2
- Produces:
  - `TextSpanChange(TextSpan Span, string Replacement)`
  - `XamlEditResult(IReadOnlyList<TextSpanChange> Changes)` with `Apply(string original) -> string`
  - `XamlSurgicalEditor`:
    - `SetAttribute(string xaml, string designId, string attributeName, string value) -> XamlEditResult`
    - `RemoveAttribute(string xaml, string designId, string attributeName) -> XamlEditResult`
    - `InsertChildElement(string xaml, string parentDesignId, int insertIndex, string elementXaml) -> XamlEditResult`
    - `RemoveElement(string xaml, string designId) -> XamlEditResult`

- [ ] **Step 1: Write failing tests in `tests/XamlDesigner.Core.Tests/XamlSurgicalEditorTests.cs`**

```csharp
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
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/XamlDesigner.Core.Tests/XamlDesigner.Core.Tests.csproj --filter XamlSurgicalEditorTests`
Expected: FAIL with missing `XamlSurgicalEditor`.

- [ ] **Step 3: Implement `TextSpanChange`, `XamlEditResult`, and `XamlSurgicalEditor`**

Detect document newline (`\r\n` vs `\n`) and parent element indentation from `SourceText`. Apply minimal span replacements so untouched text, comments, and attribute order remain byte-for-byte identical.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/XamlDesigner.Core.Tests/XamlDesigner.Core.Tests.csproj --filter XamlSurgicalEditorTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/XamlDesigner.Core/Xaml/TextSpanChange.cs src/XamlDesigner.Core/Xaml/XamlSurgicalEditor.cs tests/XamlDesigner.Core.Tests/XamlSurgicalEditorTests.cs
git commit -m "feat: add surgical formatting-preserving XAML round-trip editor"
```

---

### Task 4: Design Surface Hit-Testing, Selection & Geometry Engine (`XamlDesigner.Core`)

**Files:**
- Create: `src/XamlDesigner.Core/Surface/ResizeHandleKind.cs`
- Create: `src/XamlDesigner.Core/Surface/SelectionOverlayModel.cs`
- Create: `src/XamlDesigner.Core/Surface/DesignSurfaceController.cs`
- Test: `tests/XamlDesigner.Core.Tests/DesignSurfaceControllerTests.cs`

**Interfaces:**
- Consumes: `DesignRect`, `VisualNodeInfo` from Task 1
- Produces:
  - `enum ResizeHandleKind { TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left }`
  - `HandlePoint(ResizeHandleKind Kind, double X, double Y)`
  - `SelectionBoxModel(string DesignId, DesignRect ViewportBounds, IReadOnlyList<HandlePoint> Handles)`
  - `SelectionOverlayModel(IReadOnlyList<SelectionBoxModel> Boxes)`
  - `DesignSurfaceController`:
    - Properties: `double Zoom`, `double PanX`, `double PanY`, `IReadOnlyList<string> SelectedIds`
    - `UpdateVisualTree(VisualNodeInfo? root)`
    - `SetZoom(double zoom)` (clamped to `[0.25, 4.0]`)
    - `SetPan(double panX, double panY)`
    - `ViewportToLogical(double vx, double vy) -> (double X, double Y)`
    - `LogicalToViewport(double lx, double ly) -> (double X, double Y)`
    - `HitTestViewport(double vx, double vy) -> VisualNodeInfo?`
    - `Select(string designId, bool additive = false)`
    - `ClearSelection()`
    - `ComputeSelectionOverlay() -> SelectionOverlayModel`

- [ ] **Step 1: Write failing tests in `tests/XamlDesigner.Core.Tests/DesignSurfaceControllerTests.cs`**

```csharp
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
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/XamlDesigner.Core.Tests/XamlDesigner.Core.Tests.csproj --filter DesignSurfaceControllerTests`
Expected: FAIL with missing `DesignSurfaceController`.

- [ ] **Step 3: Implement `ResizeHandleKind`, `SelectionOverlayModel`, and `DesignSurfaceController`**

Walk children in reverse order (topmost z-order first), skip `Bounds.IsEmpty`, and prune stale `SelectedIds` if a node disappears on tree update.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/XamlDesigner.Core.Tests/XamlDesigner.Core.Tests.csproj --filter DesignSurfaceControllerTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/XamlDesigner.Core/Surface tests/XamlDesigner.Core.Tests/DesignSurfaceControllerTests.cs
git commit -m "feat: add design surface hit-testing and selection overlay geometry"
```

---

### Task 5: Out-of-Process IPC & Shared-Memory Frame Transport (`XamlDesigner.Protocol`)

**Files:**
- Create: `src/XamlDesigner.Protocol/XamlDesigner.Protocol.csproj` (`netstandard2.0`, `StreamJsonRpc`, references `XamlDesigner.Contracts`)
- Create: `src/XamlDesigner.Protocol/Rpc/IDesignHostRpc.cs`
- Create: `src/XamlDesigner.Protocol/Rpc/ProtocolMessages.cs`
- Create: `src/XamlDesigner.Protocol/Transport/SharedFrameBuffer.cs`
- Create: `src/XamlDesigner.Protocol/Transport/DesignHostPipeServer.cs`
- Create: `src/XamlDesigner.Protocol/Transport/DesignHostPipeClient.cs`
- Test: `tests/XamlDesigner.Protocol.Tests/XamlDesigner.Protocol.Tests.csproj` (`net8.0`, xUnit)
- Test: `tests/XamlDesigner.Protocol.Tests/SharedFrameBufferTests.cs`
- Test: `tests/XamlDesigner.Protocol.Tests/PipeRpcRoundTripTests.cs`

**Interfaces:**
- Consumes: `RenderResult`, `ControlMetadata`, `DesignDiagnostic` from Task 1
- Produces:
  - `HostInitRequest(string ProjectDirectory, string? AppXamlPath, string? PriPath, string? DepsJsonPath)`
  - `HostCapabilities(string FrameworkId, string RuntimeVersion, bool SupportsAppResources)`
  - `RenderXamlRequest(string HostXaml, double ViewportWidth, double ViewportHeight, double DpiScale, string Theme, string FrameBufferName)`
  - `ControlCatalogResult(IReadOnlyList<ControlMetadata> Controls)`
  - `IDesignHostRpc`:
    - `Task<HostCapabilities> InitializeAsync(HostInitRequest request, CancellationToken ct)`
    - `Task<RenderResult> RenderXamlAsync(RenderXamlRequest request, CancellationToken ct)`
    - `Task<ControlCatalogResult> DiscoverControlsAsync(CancellationToken ct)`
    - `Task ShutdownAsync(CancellationToken ct)`
  - `FrameHeader(long Sequence, int Width, int Height, int Stride, double DpiScale)`
  - `SharedFrameBuffer` (`CreateWriter(string name, int initialCapacityBytes)`, `OpenReader(string name)`, `WriteFrame(long sequence, int width, int height, double dpiScale, ReadOnlySpan<byte> bgraPixels)`, `TryReadFrame(out FrameHeader header, out byte[] pixels)`)
  - `DesignHostPipeServer(string pipeName, IDesignHostRpc target)` and `DesignHostPipeClient.ConnectAsync(string pipeName, TimeSpan timeout, CancellationToken ct)`

- [ ] **Step 1: Create `XamlDesigner.Protocol` and `XamlDesigner.Protocol.Tests` projects and add to `XamlDesigner.sln`**

- [ ] **Step 2: Write failing tests in `SharedFrameBufferTests.cs` and `PipeRpcRoundTripTests.cs`**

```csharp
[Fact]
public void SharedFrameBuffer_WritesAndReadsFrameAndHandlesViewportGrowth()
{
    // Review Focus #4
    var name = $"xd_test_{Guid.NewGuid():N}";
    using var writer = SharedFrameBuffer.CreateWriter(name, initialCapacityBytes: 1024);
    var smallPixels = new byte[4 * 4 * 4]; // 4x4 BGRA
    smallPixels[0] = 0xAA;
    writer.WriteFrame(1, 4, 4, 1.0, smallPixels);

    using var reader = SharedFrameBuffer.OpenReader(name);
    Assert.True(reader.TryReadFrame(out var h1, out var p1));
    Assert.Equal(1, h1.Sequence);
    Assert.Equal(0xAA, p1[0]);

    // Grow beyond initial 1024-byte capacity using versioned buffer name
    var grownName = $"{name}_v2";
    using var writer2 = SharedFrameBuffer.CreateWriter(grownName, initialCapacityBytes: 64 * 64 * 4);
    var largePixels = new byte[64 * 64 * 4];
    largePixels[^1] = 0x55;
    writer2.WriteFrame(2, 64, 64, 1.5, largePixels);

    using var reader2 = SharedFrameBuffer.OpenReader(grownName);
    Assert.True(reader2.TryReadFrame(out var h2, out var p2));
    Assert.Equal(64, h2.Width);
    Assert.Equal(0x55, p2[^1]);
}

[Fact]
public async Task PipeClient_RoundTripsRpcAndFaultsCleanlyOnServerDisconnect()
{
    // Review Focus #4
    var pipeName = $"xd_pipe_{Guid.NewGuid():N}";
    var server = new DesignHostPipeServer(pipeName, new FakeDesignHostRpc());
    var serverTask = server.RunAsync(CancellationToken.None);

    await using var client = await DesignHostPipeClient.ConnectAsync(pipeName, TimeSpan.FromSeconds(5), CancellationToken.None);
    var caps = await client.Rpc.InitializeAsync(new HostInitRequest("C:\\Proj", null, null, null), CancellationToken.None);
    Assert.Equal("winui3", caps.FrameworkId);

    server.Dispose();
    await Assert.ThrowsAnyAsync<Exception>(() => client.Rpc.DiscoverControlsAsync(CancellationToken.None));
}
```

- [ ] **Step 3: Run tests to verify they fail**

Run: `dotnet test tests/XamlDesigner.Protocol.Tests/XamlDesigner.Protocol.Tests.csproj`
Expected: FAIL with missing `SharedFrameBuffer` and `DesignHostPipeClient`.

- [ ] **Step 4: Implement `IDesignHostRpc`, `SharedFrameBuffer`, `DesignHostPipeServer`, and `DesignHostPipeClient`**

Use `MemoryMappedFile.CreateOrOpen` with a 32-byte header (`Sequence`, `Width`, `Height`, `Stride`, `DpiScale`) and `StreamJsonRpc.JsonRpc.Attach<IDesignHostRpc>(pipeStream)`.

- [ ] **Step 5: Run tests to verify they pass**

Run: `dotnet test tests/XamlDesigner.Protocol.Tests/XamlDesigner.Protocol.Tests.csproj`
Expected: PASS.

- [ ] **Step 6: Commit**

```powershell
git add XamlDesigner.sln src/XamlDesigner.Protocol tests/XamlDesigner.Protocol.Tests
git commit -m "feat: add Named Pipe JSON-RPC and shared-memory frame transport"
```

---

### Task 6: WinUI 3 Provider Plugin & Out-of-Process `WinUI3.DesignHost`

**Files:**
- Create: `src/XamlDesigner.Providers.WinUI3/XamlDesigner.Providers.WinUI3.csproj` (`netstandard2.0`, references `XamlDesigner.Contracts`)
- Create: `src/XamlDesigner.Providers.WinUI3/WinUI3FrameworkProvider.cs`
- Create: `src/XamlDesigner.WinUI3.DesignHost/XamlDesigner.WinUI3.DesignHost.csproj` (`net8.0-windows10.0.19041.0`, `Microsoft.WindowsAppSDK`, references `XamlDesigner.Contracts`, `XamlDesigner.Protocol`)
- Create: `src/XamlDesigner.WinUI3.DesignHost/Program.cs`
- Create: `src/XamlDesigner.WinUI3.DesignHost/WinUI3DesignHostService.cs`
- Create: `src/XamlDesigner.WinUI3.DesignHost/WinUI3VisualTreeExtractor.cs`
- Test: `tests/XamlDesigner.Providers.WinUI3.Tests/XamlDesigner.Providers.WinUI3.Tests.csproj` (`net8.0`, xUnit)
- Test: `tests/XamlDesigner.Providers.WinUI3.Tests/WinUI3FrameworkProviderTests.cs`

**Interfaces:**
- Consumes: `IXamlFrameworkProvider`, `ProjectContext`, `HostLaunchSpec`, `VisualNodeInfo`, `RenderResult` (Task 1); `IDesignHostRpc`, `SharedFrameBuffer`, `DesignHostPipeServer` (Task 5)
- Produces:
  - `WinUI3FrameworkProvider : IXamlFrameworkProvider` (`FrameworkId = "winui3"`)
  - `WinUI3.DesignHost.exe` CLI: `--pipe <pipeName> --mmf <mmfName> [--project-dir <dir>] [--app-xaml <path>] [--pri <path>]`
  - `WinUI3DesignHostService : IDesignHostRpc`

- [ ] **Step 1: Create `XamlDesigner.Providers.WinUI3`, `XamlDesigner.WinUI3.DesignHost`, and `XamlDesigner.Providers.WinUI3.Tests` projects and add to `XamlDesigner.sln`**

- [ ] **Step 2: Write failing tests in `WinUI3FrameworkProviderTests.cs`**

```csharp
[Theory]
[InlineData("C#", true, true, true)]   // Packaged MSIX C# WinUI 3
[InlineData("C#", false, true, true)]  // Unpackaged C# WinUI 3
[InlineData("C++", true, true, false)] // C++/WinRT deferred in v1
[InlineData("C#", false, false, false)] // Plain WPF / non-WinUI
public void CanHandleProject_MatchesOnlyCSharpWinUI3Projects(string lang, bool packaged, bool useWinUI, bool expected)
{
    var provider = new WinUI3FrameworkProvider("C:\\host\\WinUI3.DesignHost.exe");
    var ctx = new ProjectContext("C:\\app\\App.csproj", "C:\\app", "net8.0-windows10.0.19041.0", "C:\\app\\bin\\App.dll", packaged, useWinUI, Array.Empty<string>(), lang);
    Assert.Equal(expected, provider.CanHandleProject(ctx));
}

[Fact]
public void GetHostLaunchSpec_SetsUnbuiltFallbackWhenOutputAssemblyMissing()
{
    var provider = new WinUI3FrameworkProvider("C:\\host\\WinUI3.DesignHost.exe");
    var ctx = new ProjectContext("C:\\app\\App.csproj", "C:\\app", "net8.0-windows10.0.19041.0", "C:\\nonexistent\\App.dll", false, true, Array.Empty<string>(), "C#");
    var spec = provider.GetHostLaunchSpec(ctx, "pipe1", "mmf1");
    Assert.True(spec.IsUnbuiltFallback);
    Assert.Contains("--pipe pipe1", spec.Arguments);
    Assert.Contains("--mmf mmf1", spec.Arguments);
}
```

- [ ] **Step 3: Run tests to verify they fail**

Run: `dotnet test tests/XamlDesigner.Providers.WinUI3.Tests/XamlDesigner.Providers.WinUI3.Tests.csproj`
Expected: FAIL with missing `WinUI3FrameworkProvider`.

- [ ] **Step 4: Implement `WinUI3FrameworkProvider` and `WinUI3.DesignHost`**

- `WinUI3FrameworkProvider`: validates `Language == "C#"` and `(UseWinUI || PackageReferences.Contains("Microsoft.WindowsAppSDK"))`; returns built-in WinUI 3 starter `ControlMetadata` (`Button`, `TextBlock`, `TextBox`, `Grid`, `StackPanel`, `Canvas`, `Border`, `CheckBox`, `ComboBox`, `ListView`); resolves `.pri` / `.deps.json` when `OutputAssemblyPath` exists, otherwise marks `IsUnbuiltFallback = true`.
- `WinUI3.DesignHost`: initializes Windows App SDK runtime on an STA dispatcher thread, loads `App.xaml` merged dictionaries inside a guarded `try/catch` (returning `DesignDiagnostic` on broken `App.xaml` without crashing—Review Focus #5), loads XAML via `XamlReader.Load`, measures/arranges to requested viewport, captures BGRA32 pixels into `SharedFrameBuffer`, and walks `VisualTreeHelper` in `WinUI3VisualTreeExtractor` to map `__xd:<DesignId>` tags back to `VisualNodeInfo` with `TransformToVisual` bounds and `LayoutContainerKind`.

- [ ] **Step 5: Build `WinUI3.DesignHost` and run provider tests**

Run: `dotnet build src/XamlDesigner.WinUI3.DesignHost/XamlDesigner.WinUI3.DesignHost.csproj`
Run: `dotnet test tests/XamlDesigner.Providers.WinUI3.Tests/XamlDesigner.Providers.WinUI3.Tests.csproj`
Expected: Both build and tests PASS.

- [ ] **Step 6: Commit**

```powershell
git add XamlDesigner.sln src/XamlDesigner.Providers.WinUI3 src/XamlDesigner.WinUI3.DesignHost tests/XamlDesigner.Providers.WinUI3.Tests
git commit -m "feat: add WinUI 3 framework provider and out-of-process DesignHost"
```

---

### Task 7: Host Process Lifecycle Manager (`XamlDesigner.Core`)

**Files:**
- Create: `src/XamlDesigner.Core/Session/IDesignHostProcess.cs`
- Create: `src/XamlDesigner.Core/Session/DesignHostSessionManager.cs`
- Test: `tests/XamlDesigner.Core.Tests/DesignHostSessionManagerTests.cs`

**Interfaces:**
- Consumes: `IXamlFrameworkProvider`, `ProjectContext`, `RenderResult` (Task 1); `XamlSourceParser`, `DesignXamlRewriter` (Task 2); `IDesignHostRpc`, `RenderXamlRequest` (Task 5)
- Produces:
  - `IDesignHostProcess : IAsyncDisposable` (`IDesignHostRpc Rpc`, `bool HasExited`, `event EventHandler Exited`)
  - `IDesignHostProcessLauncher` (`Task<IDesignHostProcess> LaunchAsync(HostLaunchSpec spec, string pipeName, CancellationToken ct)`)
  - `DesignRenderSnapshot(RenderResult LatestResult, RenderResult? LastGoodResult, bool IsStale, bool IsUnbuiltFallback)`
  - `DesignHostSessionManager`:
    - `Task<DesignRenderSnapshot> RequestRenderAsync(string xaml, double width, double height, double dpiScale, string theme, CancellationToken ct)` (debounces rapid edits by configurable delay, default 150ms)
    - `Task NotifyProjectBuiltAsync(CancellationToken ct)` (recycles host cleanly)
    - `DisposeAsync()`

- [ ] **Step 1: Write failing tests in `tests/XamlDesigner.Core.Tests/DesignHostSessionManagerTests.cs`**

```csharp
[Fact]
public async Task RequestRenderAsync_RetainsLastGoodFrameWhenSubsequentRenderFails()
{
    var launcher = new FakeHostLauncher();
    var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 10);

    var ok = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
    Assert.True(ok.LatestResult.Success);
    Assert.False(ok.IsStale);

    launcher.NextRenderFails = true;
    var failed = await manager.RequestRenderAsync("<Page><Broken /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
    Assert.False(failed.LatestResult.Success);
    Assert.True(failed.IsStale);
    Assert.Equal(ok.LatestResult.FrameSequence, failed.LastGoodResult!.FrameSequence);
}

[Fact]
public async Task RequestRenderAsync_AutoRestartsHostAfterCrashAndRespectsBuildRecycle()
{
    // Review Focus #4
    var launcher = new FakeHostLauncher();
    var manager = new DesignHostSessionManager(new FakeProvider(), TestProjectContext(), launcher, debounceMs: 10);

    await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
    Assert.Equal(1, launcher.LaunchCount);

    launcher.SimulateHostCrash();
    var recovered = await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
    Assert.True(recovered.LatestResult.Success);
    Assert.Equal(2, launcher.LaunchCount);

    await manager.NotifyProjectBuiltAsync(CancellationToken.None);
    await manager.RequestRenderAsync("<Page><Grid /></Page>", 800, 600, 1.0, "Dark", CancellationToken.None);
    Assert.Equal(3, launcher.LaunchCount);
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/XamlDesigner.Core.Tests/XamlDesigner.Core.Tests.csproj --filter DesignHostSessionManagerTests`
Expected: FAIL with missing `DesignHostSessionManager`.

- [ ] **Step 3: Implement `IDesignHostProcess`, `IDesignHostProcessLauncher`, and `DesignHostSessionManager`**

Add `XamlDesigner.Protocol` project reference to `XamlDesigner.Core.csproj` (both are `netstandard2.0`). Implement debounced render scheduling, `DesignXamlRewriter` pre-processing, bounded auto-restart (max 3 consecutive crashes before surfacing host-crashed diagnostic), last-good-frame retention, and clean recycle on `NotifyProjectBuiltAsync`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/XamlDesigner.Core.Tests/XamlDesigner.Core.Tests.csproj --filter DesignHostSessionManagerTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```powershell
git add src/XamlDesigner.Core tests/XamlDesigner.Core.Tests/DesignHostSessionManagerTests.cs
git commit -m "feat: add out-of-process DesignHost session lifecycle manager"
```

---

### Task 8: Visual Studio 2022+ Split-View VSIX Shell (`XamlDesigner.VsExtension`)

**Files:**
- Create: `src/XamlDesigner.VsExtension/XamlDesigner.VsExtension.csproj` (`net472`, `Microsoft.VisualStudio.SDK`, `Microsoft.VSSDK.BuildTools`, references `Contracts`, `Core`, `Protocol`, `Providers.WinUI3`)
- Create: `src/XamlDesigner.VsExtension/source.extension.vsixmanifest`
- Create: `src/XamlDesigner.VsExtension/Options/DesignerOptionsPage.cs`
- Create: `src/XamlDesigner.VsExtension/Editor/EditorActivationPolicy.cs`
- Create: `src/XamlDesigner.VsExtension/Editor/XamlDesignerEditorFactory.cs`
- Create: `src/XamlDesigner.VsExtension/Editor/XamlDesignerWindowPane.cs`
- Create: `src/XamlDesigner.VsExtension/UI/DesignerViewModel.cs`
- Create: `src/XamlDesigner.VsExtension/UI/DesignerCanvasControl.xaml`
- Create: `src/XamlDesigner.VsExtension/UI/DesignerCanvasControl.xaml.cs`
- Create: `src/XamlDesigner.VsExtension/XamlDesignerPackage.cs`
- Test: `tests/XamlDesigner.VsExtension.Tests/XamlDesigner.VsExtension.Tests.csproj` (`net8.0-windows` or `net472`, xUnit)
- Test: `tests/XamlDesigner.VsExtension.Tests/EditorActivationPolicyTests.cs`

**Interfaces:**
- Consumes: `IXamlFrameworkProvider` (Task 1), `DesignSurfaceController` (Task 4), `SharedFrameBuffer` (Task 5), `WinUI3FrameworkProvider` (Task 6), `DesignHostSessionManager` (Task 7)
- Produces:
  - `EditorActivationPolicy.ResolveProvider(ProjectContext context, bool enableDefaultDesigner, IReadOnlyList<IXamlFrameworkProvider> providers) -> IXamlFrameworkProvider?`
  - `XamlDesignerPackage` + `XamlDesignerEditorFactory` (`VS_E_UNSUPPORTEDFORMAT` fallback when `ResolveProvider` returns `null`)
  - `DesignerCanvasControl` (WPF split-view visual canvas with `WriteableBitmap` frame surface, zoom/pan, vector selection box + 8 resize handles overlay, diagnostic & unbuilt-project banners)

- [ ] **Step 1: Create `XamlDesigner.VsExtension` and `XamlDesigner.VsExtension.Tests` projects and add to `XamlDesigner.sln`**

- [ ] **Step 2: Write failing tests in `tests/XamlDesigner.VsExtension.Tests/EditorActivationPolicyTests.cs`**

```csharp
[Fact]
public void ResolveProvider_ReturnsWinUIProviderOnlyWhenEnabledAndSupported()
{
    var providers = new IXamlFrameworkProvider[] { new WinUI3FrameworkProvider("host.exe") };
    var winuiCtx = new ProjectContext("App.csproj", "C:\\App", "net8.0-windows10.0.19041.0", "App.dll", true, true, Array.Empty<string>(), "C#");
    var wpfCtx = new ProjectContext("Wpf.csproj", "C:\\Wpf", "net8.0-windows", "Wpf.dll", false, false, Array.Empty<string>(), "C#");

    Assert.NotNull(EditorActivationPolicy.ResolveProvider(winuiCtx, enableDefaultDesigner: true, providers));
    Assert.Null(EditorActivationPolicy.ResolveProvider(winuiCtx, enableDefaultDesigner: false, providers));
    Assert.Null(EditorActivationPolicy.ResolveProvider(wpfCtx, enableDefaultDesigner: true, providers));
}
```

- [ ] **Step 3: Run tests to verify they fail**

Run: `dotnet test tests/XamlDesigner.VsExtension.Tests/XamlDesigner.VsExtension.Tests.csproj`
Expected: FAIL with missing `EditorActivationPolicy`.

- [ ] **Step 4: Implement `EditorActivationPolicy`, `DesignerOptionsPage`, `XamlDesignerEditorFactory`, `XamlDesignerWindowPane`, `DesignerViewModel`, `DesignerCanvasControl`, and `XamlDesignerPackage`**

- `XamlDesignerEditorFactory.CreateEditorInstance` inspects project context synchronously, calls `EditorActivationPolicy.ResolveProvider(...)`, and returns `VSConstants.VS_E_UNSUPPORTEDFORMAT` if `null`.
- `XamlDesignerWindowPane` hosts a `Grid` splitter with `DesignerCanvasControl` on top/left and VS's native `IVsCodeWindow` / `IVsTextView` bound to the shared `IVsTextBuffer` on bottom/right.
- `DesignerCanvasControl` renders the BGRA32 frame from `SharedFrameBuffer` into a `WriteableBitmap`, forwards pointer clicks to `DesignSurfaceController.HitTestViewport`, draws crisp vector selection boxes + 8 handles on an overlay `Canvas`, and displays a non-blocking banner for unbuilt fallback or XAML diagnostics (clicking a diagnostic jumps the XAML text view to `Line`/`Column`).

- [ ] **Step 5: Run full solution build and test suite**

Run: `dotnet test XamlDesigner.sln`
Expected: All projects compile and all unit/integration tests PASS.

- [ ] **Step 6: Commit**

```powershell
git add XamlDesigner.sln src/XamlDesigner.VsExtension tests/XamlDesigner.VsExtension.Tests
git commit -m "feat: add Visual Studio 2022+ split-view VSIX editor shell"
```

---

## Next Plans (After Phase 1 Verification)

- **Phase 2 Plan:** WinForms-caliber interactive editing (hybrid drag-and-drop for `Grid`/`StackPanel`/`Canvas`, resize handles & snaplines, interactive Grid row/col rails, VS Toolbox, Properties window, Document Outline, undo/redo).
- **Phase 3 Plan:** Automatic NuGet/project control discovery (`CommunityToolkit.WinUI` + user `UserControl`s), VS build-event watcher, and declarative out-of-proc `.Design` metadata plugins.
- **Phase 4 Plan:** Plugin SDK packaging/docs + second framework provider stub (WPF or Avalonia) validating zero WinUI coupling.
