# ShotSense — Flagship Windows Screenshot, Redaction & Screen Toolkit

A self-contained, Liquid Glass Windows 10/11 replacement for the basic Windows Snipping Tool — built in **C# / .NET 8**, **WPF**, **Direct3D 11 + DXGI 1.2 Desktop Duplication**, **Windows Media Foundation**, **Windows.Media.Ocr**, and custom **zero-dependency image, shader, media, and physics engines**.

> **Signature twist:** Immediately after releasing a capture drag (or clicking a window), a **draggable, single-capsule Liquid Glass floating toolbar springs into place** with inline morphing options (`Draw`, `Text`, `Redact`, `OCR`, `Measure`) and instant `Pin`, `Save`, and `Copy`.

---

## Download

- **[Download ShotSense v1.1.0 Installer (Windows x64)](https://github.com/Mansoor9635/ShotSense/releases/download/v1.1.0/ShotSense-Setup-1.1.0.exe)** — `86.28 MB` · self-contained Inno Setup installer (no extra prerequisites)
- **[All Releases / Latest](https://github.com/Mansoor9635/ShotSense/releases/latest)**
- **[SHA-256 Checksum](https://github.com/Mansoor9635/ShotSense/releases/download/v1.1.0/ShotSense-Setup-1.1.0.exe.sha256):** `d1f28680d76449e8501bc4c77b491d4f6fc880b2cb24d42380f417b843710158`

---

## Distribution & In-App Updates

ShotSense ships **exclusively as a proper Windows installer** (`ShotSense-Setup-1.1.0.exe` via Inno Setup 6) — no separate portable build is maintained.

- **Built-in updater:** Checks GitHub Releases (`Mansoor9635/ShotSense`), downloads the verified Inno Setup installer, validates its PE signature and **SHA-256** checksum, and upgrades in place automatically.
- **No extra prerequisites:** Bundles the self-contained ReadyToRun .NET 8 x64 runtime, native `d3dcompiler_47.dll` HLSL shader compiler, `Segoe UI Variable`, and `Segoe Fluent Icons`.

---

## Features

| Feature | Highlights |
| --- | --- |
| **Lossless Native Capture** | Multi-adapter DXGI 1.2 Desktop Duplication (D3D11, output-index preserved across device reset) with **SDR-preserving FP16 HDR → sRGB LUT** (`1.0 → 255`, extended `> 1.0` clamped to SDR peak), GDI fallback, `PNG (lossless)`, `TIFF (uncompressed lossless)`, `BMP (uncompressed lossless)`, `JPEG (lossy q=75–100)`, EXIF-aware photo import, and dual DIB+PNG lossless clipboard copy |
| **Global & Per-Feature Quality Profiles** | Defaults to **Maximum Fidelity** (**`Native 1:1`** physical pixels — zero resampling — and lossless PNG), alongside **Balanced** and **Compact** presets with progressive-disclosure **Advanced per-feature controls** (optional `4K/2K/1080p` Catmull-Rom upscale presets labelled honestly, Capture Engine, resolution-scaled MP4 bitrate, GIF `255c · depth 8 · exact diff · native`, Scroll `32767 px`, OCR `3.5×` bicubic, Redaction, and Thumbnails) |
| **Liquid Glass & Custom Colour Palette** | Rounded pill-forward design tokens, native Windows 11 DWM Mica & Transient Acrylic, HLSL `ps_3_0` frosted blur, live **Liquid glass transparency slider (`0%` opaque → `100%` completely transparent)**, **Midnight Teal** default theme, **7 built-in presets**, and a **13-role Custom Colour Palette** with scrollable HSV/RGB/Hex picker, pinned **Apply & Save** bar, and WCAG readout |
| **Capture Overlay & Morphing Toolbar** | Sub-150 ms target snapshot (`DwmFlush()` + off-UI DXGI capture), segmented mode pill (`Region`, `Window`, `Full`, `Scroll`, `Record`, `OCR`), zero-alloc 15× loupe, draggable single-capsule morphing toolbar, and smart per-monitor work-area placement |
| **Studio Editor** | Mica shell, **Crop** tool, non-destructive vector annotations (Select, Arrow, Line, Rect, Ellipse, Pen, Highlighter, Step Badge, Inline Text), Undo/Redo, zoom/pan, presentation backdrop frame, and unsaved-edit close protection |
| **Flattened Redaction** | Pixel-aligned opaque **Blackout (recommended for secrets)** with fractional-edge gap protection and direct `(0,0,0,255)` buffer scrubbing prior to export, plus rounding-accurate 3-pass Gaussian Blur and Mosaic Pixelate (visual softening only) |
| **Scrolling Screenshots** | Off-UI background `ScrollStitcher` (overflow-safe growing `byte[]` + `Buffer.BlockCopy`), sticky header/footer masking, scrollbar exclusion, repeating-pattern ambiguity rejection, `SendInput` Auto-Scroll, and stitch-failure warning + Retry |
| **Offline OCR** | On-device `Windows.Media.Ocr` with transparent-PNG white-matte protection, invalid-language fallback, configurable **Catmull-Rom bicubic upscaling** (`Max 3.5×` / `High 2×` / `Native 1×`), selectable text, clickable word boxes, **Retry**, Copy all, and clear no-text empty state |
| **Pinned Captures** | Always-on-top pins with drag-corner resize, wheel zoom, opacity slider (`Ctrl+Wheel`), **click-through toggle** (unlock via `Ctrl+Alt+Shift+P` or tray menu), and `WDA_EXCLUDEFROMCAPTURE` |
| **Recording (lossy MP4 / GIF)** | 3-2-1 countdown, compact Acrylic HUD (`WDA_EXCLUDEFROMCAPTURE`), native **Media Foundation H.264 MP4** (High Profile + best-effort `ICodecAPI` quality tuning), pure C# **GIF89a** (Octree depth 8 + exact 24-bit cache + 64-bit dirty-rect diffing + LZW), Pause/Stop, and progress indicator |
| **Ruler, Caliper & Colour Inspector** | Draggable theme-synced H/V ruler + free-angle caliper with `Alt` edge snapping; mixed-DPI-safe `GetCursorPos` Colour Picker with HEX/RGB/HSL/HSV, pixel `(x, y)` coords, exact **WCAG 2.1 (`0.04045`) AA/AAA + large-text badges**, and clickable swatch history |
| **Live Quick Screen Menu & Floating Orb** | Minimal, rounded floating Quick Menu right over any live app — **no DWM glass square behind it**, sliding spring highlight pill, live contextual hint, and full keyboard navigation (`Ctrl+Alt+Shift+Q`, `Ctrl+Alt+Space`, `F9`, or draggable floating orb; works when orb is hidden; `WDA_EXCLUDEFROMCAPTURE`) |
| **Open Any External File** | Open `.png`, `.jpg`, `.bmp`, `.tif`, `.webp`, `.ico`, `.gif`, and `.mp4` via **Open File**, **Drag & Drop**, **`Ctrl+O`**, Quick Menu, tray, or CLI — works identically to ShotSense captures in Studio & Recent |
| **3D Studio UI & Next-Gen Motion** | Rotating hardware-accelerated WPF **`Viewport3D` prism** hero, scaled `54×54`/`46×46` dimensional icon badges, cursor-tracking 3D tile tilt, sliding tab indicator, and staggered spring cascades (Reduced Motion respected) |
| **Capture Recovery & Delete Undo** | 5-second countdown **Restore** banner appears **strictly after deleting a file** (staged safely and purged permanently at `0s`) |

---

## Unique Zero-Clash Global Shortcuts

Uses `Ctrl+Alt+Shift` chords to avoid clashes with Windows Snipping Tool (`Win+Shift+S`), browsers, VS Code, Office, Discord, and GPU overlays. All shortcuts are rebindable in **Settings** with live clash detection.

| Shortcut | Action |
| --- | --- |
| `Ctrl+Alt+Shift+S` | Region Capture (spring floating toolbar) |
| `Ctrl+Alt+Shift+W` | Window Capture (DWM shadow-free bounds) |
| `Ctrl+Alt+Shift+F` | Full Screen Capture (lossless) |
| `Ctrl+Alt+Shift+L` | Scrolling Screenshot Capture |
| `Ctrl+Alt+Shift+O` | OCR Text Snip |
| `Ctrl+Alt+Shift+R` | Record Screen to MP4 (lossy H.264) |
| `Ctrl+Alt+Shift+G` | Record Screen to GIF (lossy 8-bit) |
| `Ctrl+Alt+Shift+C` | Colour Picker & WCAG Inspector |
| `Ctrl+Alt+Shift+M` | Pixel Ruler & Caliper |
| `Ctrl+Alt+Shift+P` | Unlock Click-Through Pins |
| `Ctrl+Alt+Shift+Q` | Live Quick Screen Menu (popup at cursor) |

---

## Build, Test & Build Installer

```powershell
# Run full unit & native integration test suite
dotnet test ShotSense.sln -c Release

# Build the Windows Installer (outputs publish/ShotSense-Setup-1.1.0.exe + .sha256)
.\installer\build-installer.ps1

# Optional: run automated live UI & core self-verification suites
.\src\ShotSense.App\bin\Release\net8.0-windows10.0.19041.0\win-x64\ShotSense.exe --verify-core
.\src\ShotSense.App\bin\Release\net8.0-windows10.0.19041.0\win-x64\ShotSense.exe --verify-ui .\ui_verify
```
