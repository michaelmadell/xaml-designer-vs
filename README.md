# XAML Visual Designer for Visual Studio

An extensible Visual Studio 2022+ extension bringing **WinForms-caliber interactive drag-and-drop visual design** to modern Windows and cross-platform XAML frameworks—starting with **WinUI 3 (Windows App SDK)**—with a framework-agnostic core designed for **WPF**, **Avalonia**, and third-party control toolkits to plug in cleanly.

---

## Architecture

To achieve 100% native rendering fidelity without crashing or freezing Visual Studio (`devenv.exe`, `.NET Framework 4.7.2`), the designer separates the Visual Studio shell from out-of-process framework render hosts:

| Project | Target | Responsibility |
|---------|--------|----------------|
| `src/XamlDesigner.Contracts` | `netstandard2.0` | Public extensibility SDK (`IXamlFrameworkProvider`, `IControlToolkitProvider`, geometry, rendering, and declarative adorner/metadata contracts) |
| `src/XamlDesigner.Core` | `netstandard2.0` | Syntax-preserving XAML parser (`Microsoft.Language.Xml`), transient host rewriter, surgical formatting-preserving round-trip editor, hit-testing/selection geometry, and host lifecycle session manager |
| `src/XamlDesigner.Protocol` | `netstandard2.0` | Named Pipe JSON-RPC (`StreamJsonRpc`) and double-buffered BGRA32 shared-memory (`MemoryMappedFile`) frame transport |
| `src/XamlDesigner.Providers.WinUI3` | `netstandard2.0` | WinUI 3 project detector (C# `.NET 8+` Packaged MSIX & Unpackaged) and host launch resolver |
| `src/XamlDesigner.WinUI3.DesignHost` | `net8.0-windows10.0.19041.0` | Out-of-process Windows App SDK render host (`DesktopWindowXamlSource` + `VisualTreeHelper` + `RenderTargetBitmap`) |
| `src/XamlDesigner.VsExtension` | `net472` | Visual Studio 2022+ split-view editor (`EditorFactory`, `WindowPane`, WPF vector overlay canvas, `WriteableBitmap` frame surface, options page) |

See the full design specification in [docs/superpowers/specs/2026-12-17-xaml-visual-designer-design.md](docs/superpowers/specs/2026-12-17-xaml-visual-designer-design.md).

---

## Prerequisites

- **OS:** Windows 10 (1809+) or Windows 11 (`x64`)
- **IDE:** Visual Studio 2022 (17.x) or newer (64-bit) with the following workloads:
  - **.NET desktop development**
  - **Visual Studio extension development** *(required to package, install, or F5-debug the VSIX)*
  - **Windows application development** (Windows 10/11 SDK `10.0.19041.0` or newer)
- **SDKs & Runtimes:**
  - [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (or newer)
  - .NET Framework 4.7.2 Developer Pack
  - [Windows App SDK 1.6+ Runtime](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads) *(for live WinUI 3 rendering)*

---

## Building & Running Tests (CLI)

From the repository root:

```powershell
# Restore NuGet packages
dotnet restore XamlDesigner.sln

# Build all projects (also stages WinUI3.DesignHost into the extension's DesignHost\ folder)
dotnet build XamlDesigner.sln

# Run all unit and integration tests
dotnet test XamlDesigner.sln
```

---

## Installing & Running in Visual Studio 2022+

### Option 1: Run in the Visual Studio Experimental Instance (Recommended for Development)
1. Open `XamlDesigner.sln` in **Visual Studio 2022+** (64-bit).
2. Set **`XamlDesigner.VsExtension`** as the Startup Project.
3. Press **F5** (or **Ctrl+F5**) to launch the Visual Studio Experimental Instance with the extension loaded.
4. Open any C# `.NET 8+` **WinUI 3** project (Packaged MSIX or Unpackaged) and double-click a `Window`, `Page`, or `UserControl` `.xaml` file to open the split-view visual designer.

### Option 2: Build & Install a `.vsix` Package
> **Note (Phase 1 status):** Under `dotnet build`, VSIX archive generation is disabled so CLI builds and tests succeed without requiring Visual Studio's full MSBuild. When packaging a distributable `.vsix` in Visual Studio, ensure `Microsoft.VSSDK.BuildTools` is referenced in `src/XamlDesigner.VsExtension/XamlDesigner.VsExtension.csproj` and include `DesignHost\**` as `VSIXSourceItem` entries, then build `XamlDesigner.VsExtension` in **Release** mode in Visual Studio and double-click the resulting `.vsix` in `src/XamlDesigner.VsExtension/bin/Release/net472/`.

### Disabling Default `.xaml` Activation
For unsupported project types (WPF, MAUI, UWP, C++), the extension automatically returns `VS_E_UNSUPPORTEDFORMAT` so Visual Studio's built-in editors open normally. To opt out for WinUI 3 projects as well, go to:

**Tools → Options → XAML Visual Designer → Enable Default Designer** (`false`)

---

## Roadmap

- [x] **Phase 1 — Foundation & WinUI 3 Vertical Slice:** Shared contracts, syntax-preserving XAML round-trip engine, Named Pipe JSON-RPC + shared-memory frame protocol, out-of-process `WinUI3.DesignHost`, and Visual Studio split-view VSIX shell.
- [ ] **Phase 2 — WinForms-Caliber Interactive Editing:** Hybrid drag-and-drop (`Grid`, `StackPanel`, `Canvas`), 8-point resize handles, snaplines, interactive Grid row/column rails, VS Toolbox, Properties window, Document Outline, and undo/redo.
- [ ] **Phase 3 — Toolkits, Custom Controls & Build Sync:** Automatic NuGet/project control discovery (`CommunityToolkit.WinUI` + user `UserControl`s), full packaged `.pri`/assembly loading, and declarative out-of-proc `.Design` metadata plugins.
- [ ] **Phase 4 — Extensibility Validation & VSIX Packaging:** Plugin SDK packaging/docs, distributable `.vsix` pipeline, and a second framework provider (WPF or Avalonia).
