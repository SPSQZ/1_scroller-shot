# ScreenPano

![Done](https://img.shields.io/badge/Done-100%25-brightgreen)
![Future Upgrade](https://img.shields.io/badge/Future%20Upgrade-Planned%20%28Standalone%29-blue)
![Project Scope](https://img.shields.io/badge/Scope-Standalone-blueviolet)
![Release](https://img.shields.io/badge/Release-v1.0.0-orange)
![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078d4)

**A Panorama Camera for Your Windows 11 Screen.**

Instead of taking a stack of overlapping screenshots and stitching them yourself, point a fixed capture window at any part of your screen, scroll or pan naturally underneath it—vertically, horizontally, or diagonally—and **ScreenPano** watches the pixels move to continuously weave everything into **one seamless, full-resolution PNG**.

```text
  Normal screenshots:        ScreenPano (virtual camera):
  ┌──────┐ ┌──────┐          ┌─────────────────────────┐
  │  A   │ │  B   │    =>    │  A  +  B  +  C  (1 PNG) │
  └──────┘ └──────┘          └─────────────────────────┘
```

---

## Why ScreenPano?

Most scrolling-screenshot tools assume *"mouse wheel down = N pixels vertical"*, which breaks on horizontal tables, custom canvases, maps, or apps with smooth/variable scrolling and sticky UI bars.

ScreenPano treats your selected rectangle like a **fixed camera sensor**:

1. **Pixels are the source of truth** — Every ~50 ms (up to 20 fps), ScreenPano measures actual visual displacement directly from screen frames rather than guessing from scroll-wheel events.
2. **Handles static UI without duplicating it** — Real apps (Discord, VS Code, browsers, spreadsheets) mix scrolling panes with fixed headers, input boxes, sidebars, and floating pills (`NEW UNREADS`, `Mark As Read`). ScreenPano separates **what is moving** from **what stays static**, overwrites repeated floating overlays once the real content scrolls past them, and keeps static bars pinned once in their proper place.
3. **2D movement out of the box** — Scroll down, up, sideways, or diagonally across wide spreadsheets, code, chat threads, docs, and diagrams.
4. **Crisp, seam-free text** — Full-resolution integer pixel refinement and whitespace seam placement avoid cutting through the middle of letters or leaving blurry double-blended overlaps.
5. **100% local & private** — Zero network calls, zero telemetry, zero cloud uploads.

---

## Two Static-UI Modes (Switch Anytime, Even After Capture)

When capturing an app window that has static sidebars, headers, or bottom bars around a scrolling pane, pick whichever result you want—and switch live on the preview right after clicking **Finish**:

| Mode | What it produces | Best for |
| :--- | :--- | :--- |
| **Keep static UI (pin edges)** | Expands only the moving pane; keeps the top header at the top, bottom bar/floating pill once at the bottom, and sidebars anchored once without repeating | Full app context (Discord chats, VS Code panels, browser pages with sticky headers) |
| **Moving area only (crop)** | Automatically trims static sidebars, headers, and footers to export **only** the stitched scrolling stream | Clean readable threads, code dumps, or pure document content |

---

## Quick Start (Users)

1. Download **`ScreenPano.exe`** (or **`ScreenPano-win-x64-v1.zip`**) from the [Latest Release](../../releases).
2. Run **`ScreenPano.exe`** — no .NET runtime installation required (self-contained Windows x64).
3. Press **`Alt + Print Screen`** (or click **Start panorama**; shortcut is customizable in **Settings**).
4. Drag a rectangle over the screen region you want to capture.
5. Scroll or pan the content inside that box.
   - Use the floating **Keep UI / Moving only** button during capture, or switch via the **Static UI** dropdown after finishing.
6. Click **Finish** (or press **`Alt + Print Screen`** again) to inspect the preview and **Save PNG**.

---

## How It Works Under the Hood

```text
ScreenCaptureService (Win32 BitBlt @ 50 ms)
        │
        ▼
FrameRegistrar (OpenCvSharp)
  ├─ Motion/texture block grid filters out static sidebars & isolated flickers
  ├─ Overlapping-tile + active-region phase correlation + vote clustering
  └─ Full-res masked MatchTemplate (±4 px) integer refinement
        │
        ▼
PanoramaBuilder
  ├─ Anchor-frame & pending-step tracking (preserves slow scrolls)
  ├─ Dominant contiguous moving-region segmentation + padding recovery
  ├─ Viewport-static overlay detection (erases repeated floating banners/pills)
  └─ Lowest-diff whitespace seam selection + 40 MP bounded PNG output
```

### Architecture

- [MainWindow.xaml.cs](ScreenPano/MainWindow.xaml.cs) — Capture session lifecycle, anchored frame tracking, live mode switching, preview & PNG export.
- [FrameRegistrar.cs](ScreenPano/FrameRegistrar.cs) — Static-masked tile phase correlation, cluster voting, and full-res integer refinement.
- [PanoramaBuilder.cs](ScreenPano/PanoramaBuilder.cs) — Moving vs. static segmentation, 3-state priority compositing, whitespace seam handoff, and static-margin pinning.
- [ScreenCaptureService.cs](ScreenPano/ScreenCaptureService.cs) — Primary-display region capture via Win32 `BitBlt`.
- [CaptureExclusion.cs](ScreenPano/CaptureExclusion.cs) & [CaptureRegionOverlay.cs](ScreenPano/CaptureRegionOverlay.cs) — Click-through blue region border excluded from screen capture (`SetWindowDisplayAffinity`).
- [HotkeyService.cs](ScreenPano/HotkeyService.cs) & [SettingsStore.cs](ScreenPano/SettingsStore.cs) — Global shortcut registration and local JSON settings (`%LocalAppData%\ScreenPano\settings.json`).

---

## Requirements & Platform Support

- **Operating System:** **Windows 11 x64** (also works on Windows 10 2004+ x64).
  - *Windows-only:* Uses WPF (`net9.0-windows`), Win32 `BitBlt`, `SetWindowDisplayAffinity`, `RegisterHotKey`, and `OpenCvSharp4.runtime.win`. Does not run on Linux or macOS.
- **Current Limits:**
  - Captures on the **primary display**.
  - Output is capped at **40 megapixels** to keep memory bounded.
  - Designed for scrolling and translational panning (not zooming or protected/DRM-blocked windows).

---

## Build & Test from Source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) on Windows:

```powershell
# Run the test suite (21 unit & static-UI regression tests)
dotnet test ScreenPano.Tests/ScreenPano.Tests.csproj

# Run in Release mode
dotnet run --project ScreenPano/ScreenPano.csproj -c Release

# Publish standalone single-file Windows x64 executable
dotnet publish ScreenPano/ScreenPano.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true -o artifacts/ScreenPano-win-x64-v1
```

---

## Roadmap / Future Ideas

- **Multi-part capture & combine** — Scroll multiple separate panels/regions and combine them into one expanded composite photo.
- **Multi-monitor region selection** — Capture across secondary displays and mixed DPI scales.
- **Global loop/drift reconciliation** — Improved stitching for long circular panning paths on maps and canvases.

---

## More Docs

- [ScreenPano.md](ScreenPano.md) — Core virtual-camera concept
- [BUILD_PLAN.md](BUILD_PLAN.md) — Detailed build phases and engineering notes
