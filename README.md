# ScreenPano

A Windows 11 panorama camera for your screen. Select any rectangular region on your primary display, scroll or pan the content underneath (vertically, horizontally, or diagonally), and ScreenPano continuously aligns and stitches the overlapping views into a single seamless PNG image.

## Key Features

- **Fixed virtual camera capture:** Press `Alt + Print Screen` (configurable in Settings), drag to select a screen rectangle, and scroll or pan naturally.
- **2D image registration & stitching:** Uses static-masked tile phase correlation and full-resolution integer refinement in OpenCvSharp—movement is inferred from actual screen pixels rather than mouse-wheel units.
- **Moving vs. static UI handling:** Automatically separates scrolling panes from fixed headers, input bars, sidebars, and floating overlays (e.g., `NEW UNREADS`), overwriting repeated overlays in the middle while keeping static elements once in place:
  - **Keep static UI (pin edges):** Expands only the moving pane and pins top/bottom/side static chrome once without repeating.
  - **Moving area only (crop):** Trims static headers, footers, and sidebars to export only the expanded scrolling content.
- **Whitespace seam alignment & local privacy:** Chooses clean low-difference seam rows/columns between text lines to avoid mid-character tears. All capture and stitching stay 100% local.

## Requirements & Platform Support

- **Operating system:** Windows 10 (2004+) / **Windows 11 x64 only** (uses WPF, Win32 `BitBlt`, `SetWindowDisplayAffinity`, `RegisterHotKey`, and `OpenCvSharp4.runtime.win`; not supported on Linux or macOS).
- **Development:** [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) (`net9.0-windows`).

## Quick Start (Source)

```powershell
# Run tests
dotnet test ScreenPano.Tests/ScreenPano.Tests.csproj

# Run app (Release)
dotnet run --project ScreenPano/ScreenPano.csproj -c Release

# Publish standalone Windows x64 .exe
dotnet publish ScreenPano/ScreenPano.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true -o artifacts/ScreenPano-win-x64-v4
```

## Documentation

- [ScreenPano.md](ScreenPano.md) — Concept and design overview
- [BUILD_PLAN.md](BUILD_PLAN.md) — Build phases, architecture notes, and testing checklist
- [ScreenPano/README.txt](ScreenPano/README.txt) — End-user quick-start notes
