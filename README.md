# ShotSense — Advanced Screenshot & Screen Toolkit

A standalone, zero-prerequisite Windows 10/11 desktop app built in **C# / .NET 8**, **WPF**, **Direct3D 11 + DXGI Desktop Duplication**, **Windows Media Foundation**, **Windows.Media.Ocr**, and custom **zero-dependency image/media/physics engines**.

> **Signature twist:** Immediately after releasing a capture drag (or clicking a window), a **floating editing toolbar springs into place** driven by a real semi-implicit damped harmonic oscillator (`SpringSolver`), with cascading button springs, inline real-pixel blur/pixelate redaction, one-click OCR, and pinning.

---

## Features

| Feature | Implementation Highlights |
| --- | --- |
| **Region & Window Capture** | Multi-monitor Per-Monitor DPI v2 overlay, live Z-order `DWMWA_EXTENDED_FRAME_BOUNDS` shadow-free window detection, 15× pixel loupe with live HEX/coords, arrow-key 1 px nudging, `Shift` square lock |
| **Spring Floating Toolbar** | Immediately pops in after selection with symplectic damped harmonic spring physics (`Stiffness=420, Damping=26`), staggered icon springs, hover springs, and contextual color/size pill |
| **Quick Annotation & Studio Editor** | Arrow, Line, Rectangle, Ellipse, Freehand Pen, Highlighter, Auto-incrementing Step Badges, Inline Text, Select/Move, Undo/Redo, zoom/pan, and optional rounded-corner **Studio Backdrop Frame** |
| **Blur Sensitive Info** | Live **3-pass separable Gaussian box blur** ($O(N)$), **Mosaic / Pixelate**, and **Solid Blackout** redaction kernels operating directly on BGRA32 buffers |
| **Scrolling Screenshots** | Real-time `ScrollStitcher` using row luminance + horizontal-edge gradient SAD correlation with automatic sticky header/footer masking & scrollbar exclusion, plus optional `SendInput` **Auto-Scroll** |
| **Offline OCR Text Extraction** | On-device `Windows.Media.Ocr` with automatic upscaling for small fonts, interactive clickable word bounding-box overlays, language switcher, and clipboard copy |
| **Pin Above Windows** | Frameless always-on-top floating pins with spring pop-in, drag-to-move, mouse-wheel zoom, `Ctrl+Wheel` opacity (22%–100%), hover action bar, and right-click context menu |
| **Screen Recording (MP4)** | Zero-ffmpeg native **H.264 MP4** encoding via Windows **Media Foundation `IMFSinkWriter`** COM interop with hardware transform preference and DXGI/GDI capture |
| **GIF Creation** | Built-in pure C# **GIF89a** encoder: adaptive **Octree color quantization**, **dirty-rect frame diffing**, optional **Floyd-Steinberg dithering**, variable-width **LZW compression**, and Netscape 2.0 infinite looping |
| **Measurement Ruler** | Floating horizontal/vertical pixel ruler + **Free-Angle Caliper** (`Δx`, `Δy`, Euclidean `d`, angle `°`) and `Alt`-held luminance-edge snapping |
| **Color Picker** | Full-screen 15× zoomed pixel grid loupe displaying HEX, RGB, HSL, HSV, CMYK, and WCAG contrast ratio against white/black, plus recent swatch history |
| **Global Tray & Hotkeys** | Background `NotifyIcon` tray app with system-wide Win32 `RegisterHotKey` shortcuts and `WDA_EXCLUDEFROMCAPTURE` HUDs so recording/scroll overlays never leak into captures |

---

## Architecture

```mermaid
flowchart LR
    UI["ShotSense.App (WPF + Tray)"] --> Bridge["FrameBitmapBridge & AnnotationCanvas"]
    UI --> Spring["SpringAnimator (CompositionTarget)"]
    Spring --> Solver["SpringSolver (Core.Physics)"]
    UI --> Core["ShotSense.Core (.NET 8 x64)"]
    Core --> DXGI["DxgiScreenCapturer (D3D11 + DXGI 1.2)"]
    Core --> GDI["GdiScreenCapturer (BitBlt + DWM)"]
    Core --> Scroll["ScrollStitcher (Edge-SAD + Sticky Mask)"]
    Core --> Effects["PixelEffects (3-Pass Blur / Mosaic / Color)"]
    Core --> OCR["OcrService (Windows.Media.Ocr)"]
    Core --> MP4["Mp4Recorder (IMFSinkWriter H.264)"]
    Core --> GIF["GifEncoder (Octree + Dirty-Rect LZW)"]
```

---

## Global Keyboard Shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+Shift+S` | Region Capture (with Spring Floating Toolbar) |
| `Ctrl+Shift+W` | Window Capture (DWM shadow-free bounds) |
| `Ctrl+Shift+L` | Scrolling Screenshot Capture |
| `Ctrl+Shift+O` | Instant OCR Text Snip |
| `Ctrl+Shift+R` | Record Screen to H.264 MP4 |
| `Ctrl+Shift+C` | Color Picker & Contrast Inspector |
| `Ctrl+Shift+M` | Pixel Measurement Ruler & Caliper |

---

## Build, Test & Publish Standalone `.exe`

```powershell
# Run unit & native integration tests
dotnet test ShotSense.sln -c Release

# Publish standalone single-file executable (zero runtime prerequisites)
dotnet publish src/ShotSense.App/ShotSense.App.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -o publish/ShotSense

# Build the Windows Installer (Inno Setup 6) -> publish/ShotSense-Setup-1.0.0.exe
.\installer\build-installer.ps1
```

Headless core self-verification:

```powershell
.\publish\ShotSense\ShotSense.exe --verify-core .\verify_out
```

---

## Project Layout

- `src/ShotSense.Core/Native/` — Zero-dependency Win32, Direct3D 11 / DXGI 1.2, and Media Foundation COM vtable bindings
- `src/ShotSense.Core/Capture/` — `CaptureFrame`, `DxgiScreenCapturer`, `GdiScreenCapturer`, `WindowEnumerator`, `ScrollStitcher`
- `src/ShotSense.Core/Effects/` — `PixelEffects` & `ColorInfo` (Gaussian blur, pixelate, redact, HSL/HSV/CMYK, WCAG contrast, edge snapping)
- `src/ShotSense.Core/Ocr/` — `OcrService` (`Windows.Media.Ocr`)
- `src/ShotSense.Core/Media/` — `GifEncoder`, `Mp4Recorder`, `ScreenRecorder`
- `src/ShotSense.Core/Physics/` — `SpringSolver` & spring presets
- `src/ShotSense.App/` — WPF windows, spring animation driver, annotation engine, custom theme & icons, system tray controller
- `tests/ShotSense.Core.Tests/` — xUnit test suite covering physics, pixel effects, scroll stitching, GIF89a, H.264 MP4, OCR, and settings
