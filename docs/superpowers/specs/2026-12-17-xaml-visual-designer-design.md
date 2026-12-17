# Extensible XAML Visual Designer for Visual Studio — Design Document

**Date:** 2026-12-17
**Status:** Ready for Approval

---

## 1. Intent & Why

Modern Windows and cross-platform XAML frameworks (WinUI 3, WPF, Avalonia, etc.) lack the fluid, capable drag-and-drop visual designer experience that Windows Forms developers rely on in Visual Studio. WinUI 3 has no built-in visual designer in Visual Studio at all, and existing previewers for modern XAML stacks are largely passive rather than interactive authoring surfaces.

This project builds an **extensible Visual Studio extension** that brings **WinForms-caliber interactive drag-and-drop visual design** (Toolbox, visual surface manipulation, snaplines, resize handles, Properties window, Document Outline, and clean XAML round-tripping) to modern XAML applications and their associated control toolkits.

The architecture is **framework-agnostic at its core**, with **WinUI 3 (Windows App SDK)** built first as the Windows-native reference provider—proving the strict out-of-process rendering and plugin boundary from day one so WPF, Avalonia, and other XAML frameworks can plug in cleanly afterward.

---

## 2. Goals, Non-Goals, and Anti-Goals

### Goals
- **WinForms-caliber visual editing inside Visual Studio:** Interactive drag-and-drop from the VS Toolbox, direct selection and multi-selection, 8-point resize handles, visual snaplines, inline layout adorners, VS Properties window integration, Document Outline, and full VS undo/redo.
- **Hybrid XAML layout editing:** Layout-aware by default (`Grid`, `StackPanel`, `RelativePanel`, `Canvas`) so generated XAML stays clean, responsive, and idiomatic, combined with WinForms-style visual snaplines, direct drag-to-reposition, and clickable `Grid` row/column guides.
- **Bidirectional, formatting-preserving XAML round-tripping:** Split-view editor pairing the visual canvas with Visual Studio's native XAML text editor over the same `IVsTextBuffer`. Canvas edits make minimal, surgical XML edits preserving formatting, comments, bindings (`x:Bind`, `Binding`), and attribute order; hand-edits in XAML update the canvas automatically.
- **True native visual fidelity:** Controls, themes (Light/Dark/High Contrast), custom `ControlTemplate`s, user-defined `UserControl`s, and third-party toolkits render using the real target framework runtime—never emulated approximations.
- **Extensible framework and toolkit architecture:** Clean plugin contracts (`IXamlFrameworkProvider` and `IControlToolkitProvider`) so new XAML frameworks (WPF, Avalonia, etc.) and control suites (e.g., Windows Community Toolkit, vendor toolkits) can plug in without modifying the VS shell or core interaction engine.
- **WinUI 3 first:** Ship a complete, usable WinUI 3 designer provider as the reference implementation.

### Non-Goals (v1)
- Supporting non-Visual Studio hosts (VS Code, JetBrains Rider, macOS/Linux IDEs).
- **Code-behind (`.xaml.cs`) mutation or event handler scaffolding** (v1 is strictly XAML-only; double-click event generation and the Properties window Events tab are deferred to a later version).
- **C++/WinRT projects** (v1 targets C# `.NET 8+` WinUI 3 projects; C++/WinRT is deferred).
- **Live `d:DataContext` / ViewModel instantiation** and standalone `ResourceDictionary` / `ControlTemplate` visual editing (v1 honors `d:DesignWidth`/`d:DesignHeight` and `mc:Ignorable`, and strips `x:Bind` / event attributes for design-time rendering).
- Blend-style animation timelines, Storyboard authoring, Visual State Manager editors, or 3D viewport tools.
- Executing live business logic, databases, or network calls inside the design surface.
- Replacing Visual Studio's built-in XAML IntelliSense, syntax highlighting, or compiler—we host VS's native XAML text view in split view.

### Anti-Goals (Failure Modes to Avoid)
- **Brittle absolute-only XAML:** Generating `Canvas`-only or hardcoded pixel-margin XAML that breaks as soon as a window resizes.
- **Visual Studio instability:** Allowing user control exceptions, infinite layout loops, or native runtime crashes to freeze or crash `devenv.exe`.
- **WinUI lock-in in the core:** Leaking WinRT, Windows App SDK, or WinUI-specific types into the core editor, XAML engine, or overlay layer so that adding WPF or Avalonia requires a rewrite.
- **Airspace glitches:** Broken z-order, clipped adorners, focus stealing, or blurry DPI scaling on the design surface.

---

## 3. Constraints

- **Host IDE (Proposed call):** Visual Studio 2022 (17.x, 64-bit) and newer via classic VSSDK (`.NET Framework 4.7.2` in-proc VSIX). Classic VSSDK is required because `VisualStudio.Extensibility` (out-of-proc) does not yet support full custom split-view design surfaces or native Toolbox/Property Grid hosting.
- **Runtime Boundary:** Visual Studio's in-proc VSIX host runs on `.NET Framework 4.7.2`, while modern WinUI 3, WPF, and Avalonia apps run on `.NET 8+`. Therefore, target framework rendering and user assembly loading **must** occur in an out-of-process `.NET 8+` child process (`DesignHost`).
- **Initial OS Target:** Windows 10/11 (x64, with ARM64 compatibility in mind).
- **Shared Core Target:** Core contracts, XAML AST engine, and IPC protocol target `netstandard2.0` so they can be shared seamlessly between the `.NET Framework 4.7.2` VSIX and `.NET 8+` `DesignHost` processes.

---

## 4. Architectural Approaches Considered

### Approach A: Classic VSSDK Shell + Out-of-Process Native Host with Surface Streaming *(Chosen)*
- **Summary:** The VSIX hosts a split-view editor (WPF visual canvas + native VS XAML text editor), native Toolbox, Properties window, and Document Outline. A separate `.NET 8+` `DesignHost` process—launched by the active `IXamlFrameworkProvider`—loads the user's project and referenced toolkits, renders the real native visual tree offscreen, and streams the rendered frame (via shared memory) plus element bounding boxes and visual tree metadata (via Named Pipe JSON-RPC) to VS. VS draws all selection boxes, resize handles, snaplines, Grid guides, and drag previews on a framework-agnostic WPF vector overlay on top of the frame.
- **Pros:** 100% native rendering fidelity for WinUI 3 and third-party toolkits; crash-isolated from VS; smooth pan/zoom and crisp vector adorners with zero Win32 airspace issues; identical VS shell and IPC contract for WinUI 3, WPF, and Avalonia.
- **Trade-offs:** Requires building and maintaining cross-process IPC, shared-memory frame transport, and host-to-build synchronization.

### Approach B: Classic VSSDK Shell + Out-of-Process Native Host via Embedded Child HWND *(Rejected)*
- **Summary:** Same out-of-process host, but embeds the host's native Win32/WinUI child HWND directly inside the VS editor pane (`HwndHost`), using a floating transparent overlay window for adorners.
- **Trade-offs:** Avoids frame copy, but suffers from well-known Win32/WPF airspace bugs (z-order flicker, focus stealing, broken zoom/pan, and multi-monitor DPI misalignment on floating overlays).

### Approach C: In-Process Emulated XAML Renderer *(Rejected)*
- **Summary:** Parse XAML and draw approximate controls inside VS using Skia or WPF without running the target framework.
- **Trade-offs:** Fast startup and no build step, but cannot accurately render real WinUI 3 themes, `ControlTemplate`s, custom `UserControl`s, or third-party toolkits—violating the core native fidelity and toolkit requirements.

**Decision:** Approach A was chosen because it is the only architecture that delivers both true native WinUI 3 / toolkit fidelity and a clean, glitch-free, framework-agnostic WinForms-style editing surface.

---

## 5. System Architecture & Key Design Decisions

### 5.1 Logical Architecture

```
+-------------------------------------------------------------------+
| Visual Studio (devenv.exe, .NET Framework 4.7.2)                  |
|                                                                   |
|  [Split-View Editor Pane]                                         |
|   ├── Visual Canvas (Pan/Zoom + Rendered Frame + Vector Adorners) |
|   └── Native VS XAML Text View (shared IVsTextBuffer)             |
|                                                                   |
|  [VS Tool Windows]                                                |
|   ├── Toolbox (framework + toolkit + user controls)               |
|   ├── Properties Window (IVsTrackSelectionEx)                     |
|   └── Document Outline (visual/logical XAML tree)                 |
|                                                                   |
|  [Core Engine (Framework-Agnostic)]                               |
|   ├── XAML Round-Trip Engine (syntax-preserving XML AST)          |
|   ├── Hybrid Layout & Snapline Interaction Engine                 |
|   └── MEF Plugin Host (IXamlFrameworkProvider / ToolkitMetadata)  |
+-----------------------------+-------------------------------------+
                              | Named Pipe (JSON-RPC) + Shared Memory (BGRA32 Frame)
+-----------------------------v-------------------------------------+
| Out-of-Process DesignHost (.NET 8+, per target project)           |
|  e.g., WinUI3.DesignHost.exe (Windows App SDK / XAML Islands)     |
|   ├── Loads user project output + NuGet toolkits                  |
|   ├── Instantiates XAML tree & applies design-time themes/sizing  |
|   ├── Captures rendered frame -> Shared Memory buffer             |
|   └── Extracts VisualTreeSnapshot (bounds, containers, metadata)  |
+-------------------------------------------------------------------+
```

### 5.2 Module Layout (Proposed Call)
- **`XamlDesigner.Contracts`** (`netstandard2.0`): Public extensibility SDK—`IXamlFrameworkProvider`, `IControlToolkitProvider`, `ControlMetadata`, `PropertyDescriptorModel`, `IDesignAdornerProvider`, and IPC DTOs.
- **`XamlDesigner.Core`** (`netstandard2.0`):
  - Syntax-preserving XAML parser and surgical text-span mutator (built on `Microsoft.Language.Xml`).
  - Hybrid layout interaction engine (hit-testing, snapline solver, resize/move geometry, layout-aware drop resolver for `Grid`, `StackPanel`, `Canvas`, `RelativePanel`, and generic `ContentControl`/`Panel` containers).
  - Design-surface selection and command/undo coordinator.
- **`XamlDesigner.Protocol`** (`netstandard2.0`): Typed JSON-RPC contract (`StreamJsonRpc`) over Named Pipes plus double-buffered Memory-Mapped File (MMF) frame transport.
- **`XamlDesigner.VsExtension`** (`.NET Framework 4.7.2` VSIX): Split-view `EditorFactory` / `WindowPane`, WPF vector overlay canvas, Toolbox provider, Properties window adapter (`ICustomTypeDescriptor`), Document Outline window, project/NuGet reference watcher, and MEF plugin loader.
- **`XamlDesigner.Providers.WinUI3`**:
  - VS-side provider plugin (`WinUI3FrameworkProvider`, `netstandard2.0` / `.NET Framework 4.7.2`) handling WinUI 3 project detection, default namespaces, and WinUI-specific layout conventions (`StackPanel.Spacing`, `Grid.RowDefinitions`, `x:Bind` handling).
  - Out-of-process `WinUI3.DesignHost` (`.NET 8` + Windows App SDK) hosting WinUI 3 XAML offscreen, capturing frames, resolving visual tree bounds, and reflecting WinRT/managed control metadata.

### 5.3 WinUI 3 Reference Provider Scope (User-Decided)
- **Project Matrix:** C# `.NET 8+` WinUI 3 projects, supporting **both Packaged (MSIX) and Unpackaged** configurations.
  - *Builder/Architecture call:* When a project is built, `WinUI3.DesignHost` resolves the project's own `.deps.json` / Windows App SDK runtime closure and MRT Core `.pri` resources (`ms-appx:///`) so packaged and unpackaged apps render with exact dependency and resource parity.
- **Supported XAML Roots & Resources:**
  - Renders `Window` (e.g., `MainWindow.xaml`, rewritten on the host side into a visual root container since WinUI 3 `Window` is not a `UIElement`), `Page`, and `UserControl`.
  - Loads merged dictionaries from `App.xaml` before instantiating the target XAML so `StaticResource` / `ThemeResource` lookups succeed.
  - Strips `x:Class`, `x:Bind`, and event handler attributes in the host's transient render copy (never mutating the user's buffer), while honoring `d:DesignWidth`, `d:DesignHeight`, and `mc:Ignorable`.

### 5.4 VS Editor Activation Model (User-Decided)
- **Default for supported projects:** Registers as the default editor for `.xaml` files in projects claimed by an active `IXamlFrameworkProvider` (e.g., WinUI 3 projects), opening the split-view designer automatically on double-click in Solution Explorer.
- **Safe fallback & opt-out:** Performs fast, synchronous project-capability detection and returns `VS_E_UNSUPPORTEDFORMAT` for unsupported projects (such as WPF, MAUI, or UWP until their providers are enabled) so Visual Studio's built-in editors are never disrupted. Includes a user setting to disable default takeover and revert to opt-in ("Open With…").

### 5.5 Hybrid Drag-and-Drop & Layout Interaction Model (User-Decided)
- **Layout-aware by default:**
  - Dropping onto a `StackPanel` displays an insertion indicator bar and inserts the element at the exact child index.
  - Dropping onto a `Grid` highlights the target cell, displays row/column guides, and sets `Grid.Row` / `Grid.Column` along with clean alignment and `Margin` values.
  - Dropping onto a `Canvas` sets `Canvas.Left` and `Canvas.Top`.
  - Dropping onto a single-content container (`Border`, `ScrollViewer`, `ContentControl`) sets its content (or prompts/highlights if occupied).
- **WinForms-caliber visual ergonomics:**
  - 8-point resize handles, corner/edge drag-to-resize, and arrow-key nudging (1px / grid-snap increments).
  - Real-time alignment snaplines (edges, centers, and consistent spacing to sibling controls and parent edges).
  - Interactive `Grid` adorner rails along the top/left edges of a selected `Grid` to click-to-add, resize (`*`, `Auto`, pixel), or delete rows and columns.
  - Multi-select bounding box with align/distribute actions.
- **Clean XAML Round-Tripping:**
  - Every visual action produces minimal text-span edits on the shared `IVsTextBuffer` wrapped in a single VS undo transaction—never re-serializing the whole document.
  - Design-time instrumentation uses stable element-to-span mapping (via XAML source spans / temporary design-time tags stripped or injected only in the host copy, never polluting the user's `.xaml` file).

### 5.6 Out-of-Process Host Lifecycle & Resilience (Proposed Call)
- **Lazy, per-project host:** Spawned when a supported `.xaml` file is opened in the designer; scoped to the project's target framework and platform (`x64`/`ARM64`).
- **Unbuilt / broken-build fallback *(Our call)*:** If the project has not been built yet (or currently has C# compile errors), the designer falls back to a bundled WinUI 3 host mode so standard WinUI 3 controls still render immediately, while unresolved local `UserControl`s or compiled `.pri` resources render as labeled placeholders alongside a non-blocking "Build project to load custom controls & resources" banner.
- **Build synchronization:** Watches project build completion events in VS. When a build succeeds, the host reloads updated user assemblies (recycling the process cleanly if assemblies are locked) so custom `UserControl`s and modified styles appear immediately.
- **Graceful error handling:** If the XAML has syntax errors, missing types, or throws a runtime exception in user code, the host stays alive (or auto-restarts on fatal crash), keeps the last good rendered frame dimmed on the canvas, and displays a non-blocking diagnostic banner with a clickable link to the offending XAML line.

### 5.7 Extensibility Model: Frameworks & Toolkits (Proposed Call)
- **Framework Plugins (`IXamlFrameworkProvider`):**
  - Discovered via MEF / extension plugin directory.
  - Responsible for: detecting whether a VS project belongs to the framework, launching/connecting to its `DesignHost`, supplying framework-specific XAML namespace & layout rules, and providing built-in standard controls metadata.
- **Control Toolkits (Two-Tier Discovery):**
  1. **Zero-config automatic discovery:** The host inspects the project's compiled output, project references, and NuGet packages (e.g., `CommunityToolkit.WinUI`, third-party suites, and the user's own `UserControl`s) to discover public visual controls and their dependency/CLR properties automatically—populating the Toolbox and Properties window with no author effort.
  2. **Rich `.Design` metadata plugins (`IControlToolkitProvider`) *(Our call — declarative/out-of-proc boundary)*:** Optional metadata plugins execute **out-of-process inside `DesignHost`** and communicate **declarative, serializable descriptors** over IPC (custom Toolbox categories/icons, default XAML snippets on drop, curated property metadata/editors, and declarative canvas adorner specs rendered by VS's vector overlay). Arbitrary NuGet `.Design` assemblies are **never** loaded in-process into `devenv.exe`, preserving the `netstandard2.0` contract boundary, avoiding `.NET Framework 4.7.2` vs. `.NET 8+` conflicts, and protecting Visual Studio stability.

### 5.8 Phased Delivery Plan (Proposed Call)
1. **Phase 1 — Core Engine, IPC Protocol & WinUI 3 Vertical Slice:** Solution structure, `XamlDesigner.Contracts`, `XamlDesigner.Protocol` (Named Pipe JSON-RPC + MMF frames), syntax-preserving XAML engine, `WinUI3.DesignHost` rendering a WinUI 3 page + visual tree bounds, and a minimal VS split-view editor displaying the live frame with basic selection overlay.
2. **Phase 2 — WinForms-Caliber Interactive Editing:** Hybrid drag-and-drop from Toolbox (`Grid`, `StackPanel`, `Canvas`), resize handles, snaplines, interactive `Grid` row/column adorners, VS Properties window integration, Document Outline, and full undo/redo.
3. **Phase 3 — Toolkits, Custom Controls & Build Sync:** Automatic NuGet/project control discovery (`CommunityToolkit.WinUI` + user `UserControl`s), automatic host reload on build, graceful error recovery, and the `.Design` metadata plugin API.
4. **Phase 4 — Extensibility Validation:** Document the plugin SDK and validate framework-agnosticism with a lightweight second framework provider prototype (e.g., WPF or Avalonia) to ensure zero WinUI leakage in the core.

---

## 6. What's Left to the Builder

- Exact JSON-RPC method names, payload schemas, and MMF synchronization/ring-buffer mechanics.
- Specific NuGet package versions (`Microsoft.Language.Xml`, `StreamJsonRpc`, `Microsoft.WindowsAppSDK`, `Microsoft.VisualStudio.SDK`, etc.).
- Internal data structures for snapline spatial indexing, hit-testing, and span-to-element correlation.
- Visual styling details of canvas adorners, selection handles, zoom toolbar, and error banners.
- Unit and integration test harness architecture (e.g., testing XAML round-tripping and layout math in isolation, plus headless IPC tests against `WinUI3.DesignHost`).
