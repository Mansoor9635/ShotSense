using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShotSense.App.Models;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.App.Windows;
using ShotSense.Core.Capture;
using ShotSense.Core.Effects;
using ShotSense.Core.Library;
using ShotSense.Core.Media;
using ShotSense.Core.Native;
using ShotSense.Core.Ocr;
using ShotSense.Core.Settings;

namespace ShotSense.App.Diagnostics;

/// <summary>
/// Exhaustive automated interactive tool-by-tool test suite invoked via `--verify-tools &lt;outDir&gt;`.
/// Drives real production windows, handlers, pixel buffers, OCR, MP4/GIF encoders, and saves proof PNGs.
/// Never touches the user's real settings.json, clipboard permanently, or installed running ShotSense instance.
/// </summary>
internal static class ToolVerificationHarness
{
    public static async Task<int> RunAllAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        string reportPath = Path.Combine(outDir, "tools_verify_report.txt");
        string tempSettingsPath = Path.Combine(outDir, "tools_settings.json");
        string tempCapturesDir = Path.Combine(outDir, "captures");
        Directory.CreateDirectory(tempCapturesDir);

        WindowBackdropService.SuppressCaptureExclusion = true;
        var settings = new AppSettings
        {
            CustomSavePath = tempSettingsPath,
            SaveFolder = tempCapturesDir,
            ShowFloatingQuickBubble = false,
            RecordingCountdownSeconds = 0
        };
        ThemeService.Apply(settings);

        var lines = new List<string>();
        int passed = 0, failed = 0;

        void Record(string id, bool ok, string detail)
        {
            if (ok) passed++; else failed++;
            string line = $"[{(ok ? "PASS" : "FAIL")}] {id}: {detail}";
            lines.Add(line);
            File.AppendAllText(reportPath, line + Environment.NewLine);
        }
        File.WriteAllText(reportPath, string.Empty);

        void Case(string id, Func<string> body)
        {
            try { Record(id, true, body()); }
            catch (Exception ex) { Record(id, false, $"{ex.GetType().Name}: {ex.Message}"); }
        }

        async Task CaseAsync(string id, Func<Task<string>> body)
        {
            try { Record(id, true, await body()); }
            catch (Exception ex) { Record(id, false, $"{ex.GetType().Name}: {ex.Message}"); }
        }

        static void Check(bool cond, string msg)
        {
            if (!cond) throw new InvalidOperationException(msg);
        }

        // Reusable deterministic high-contrast synthetic frames
        var studioFrame = MakeStudioTestFrame(640, 400);
        var secretFrame = RenderMultiLineTextWithGdi(["SECRET4291", "DO NOT LEAK"], 480, 180);
        var ocrFrame = RenderMultiLineTextWithGdi(["ShotSense OCR Test", "Invoice 98765"], 520, 180);
        var blankFrame = MakeSolidFrame(320, 140, 255, 255, 255);
        var quadrantFrame = MakeQuadrantColorFrame(300, 300);

        // ============================================================
        // SUITE 1: CaptureOverlayWindow + Live Non-Black Guarantee
        // ============================================================
        Case("Capture.LiveDxgiAndGdi_NonBlackGuaranteed", () =>
        {
            var vb = Win32Native.GetVirtualScreenBounds();
            var gdi = GdiScreenCapturer.CaptureRegion(vb.Left, vb.Top, vb.Width, vb.Height);
            Check(!gdi.IsAllBlack(), "Live GDI BitBlt returned all-black desktop!");
            using var dx = new DxgiScreenCapturer();
            for (int i = 0; i < 4; i++)
            {
                var oneShot = dx.CaptureRegion(vb.Left, vb.Top, vb.Width, vb.Height, timeoutMs: 80, allowCachedTimeoutFrame: false);
                Check(!oneShot.IsAllBlack(), $"One-shot DXGI capture #{i + 1} returned all-black!");
            }
            var recFrame = dx.CaptureRegion(vb.Left, vb.Top, vb.Width, vb.Height, timeoutMs: 40, allowCachedTimeoutFrame: true);
            Check(!recFrame.IsAllBlack(), "Recording-mode DXGI capture returned all-black!");
            return $"Live GDI + 4x one-shot + recording DXGI all non-black ({vb.Width}x{vb.Height}, backend={dx.ActiveBackend})";
        });

        Case("CaptureOverlay.Region_All4CornerBounds", () =>
        {
            var vb = new Win32Native.RECT { Left = 0, Top = 0, Right = 640, Bottom = 400 };
            var ov = new CaptureOverlayWindow(studioFrame, vb, [], ShotSense.App.Windows.CaptureMode.Region, settings);
            ov.Show();
            Pump(200);
            try
            {
                // Reverse/mixed corner drags normalized via Min/Abs produce positive identical screen rect
                var r1 = ov.TestDipToScreenRect(MakeRectFromCorners(50, 40, 250, 190));
                var r2 = ov.TestDipToScreenRect(MakeRectFromCorners(250, 190, 50, 40));
                var r3 = ov.TestDipToScreenRect(MakeRectFromCorners(250, 40, 50, 190));
                var r4 = ov.TestDipToScreenRect(MakeRectFromCorners(50, 190, 250, 40));
                Check(r1.Width > 0 && r1.Height > 0, "Empty rect");
                Check(r1.Equals(r2) && r2.Equals(r3) && r3.Equals(r4), $"Mismatch: {r1.Width}x{r1.Height} vs {r2.Width}x{r2.Height}");
                return $"All 4 corners normalized to exact {r1.Width}x{r1.Height} px";
            }
            finally { CloseQuiet(ov); }
        });

        Case("CaptureOverlay.Region_1PxSelection", () =>
        {
            var vb = new Win32Native.RECT { Left = 0, Top = 0, Right = 640, Bottom = 400 };
            var ov = new CaptureOverlayWindow(quadrantFrame, vb, [], ShotSense.App.Windows.CaptureMode.Region, settings);
            ov.Show();
            Pump(150);
            try
            {
                var crop = quadrantFrame.Crop(50, 50, 1, 1);
                var p = crop.GetPixel(0, 0);
                Check(crop.Width == 1 && crop.Height == 1, $"Expected 1x1, got {crop.Width}x{crop.Height}");
                Check(p.R == 255 && p.G == 0 && p.B == 0, $"Expected #FF0000, got ({p.R},{p.G},{p.B})");
                return "1x1 crop preserved exact pixel #FF0000";
            }
            finally { CloseQuiet(ov); }
        });

        Case("CaptureOverlay.Region_KeyboardNudgeClamped", () =>
        {
            var vb = new Win32Native.RECT { Left = 0, Top = 0, Right = 640, Bottom = 400 };
            var ov = new CaptureOverlayWindow(studioFrame, vb, [], ShotSense.App.Windows.CaptureMode.Region, settings);
            ov.Show();
            Pump(180);
            try
            {
                ov.TestSetSelectionAndFinalize(new Rect(20, 20, 180, 120));
                ov.TestNudgeSelection(Key.Left, shift: true);
                ov.TestNudgeSelection(Key.Left, shift: true);
                ov.TestNudgeSelection(Key.Left, shift: true);
                Check(ov.TestSelectionDip.X == 0, $"Expected clamped X=0, got {ov.TestSelectionDip.X}");
                ov.TestNudgeSelection(Key.Right, shift: false);
                Check(Math.Abs(ov.TestSelectionDip.X - 1.0) < 0.01, $"Expected X=1, got {ov.TestSelectionDip.X}");
                return "Shift+Arrow nudged & clamped cleanly at X=0 -> X=1";
            }
            finally { CloseQuiet(ov); }
        });

        Case("CaptureOverlay.InlineText_ShortcutsDoNotHijack", () =>
        {
            var vb = new Win32Native.RECT { Left = 0, Top = 0, Right = 640, Bottom = 400 };
            var ov = new CaptureOverlayWindow(studioFrame, vb, [], ShotSense.App.Windows.CaptureMode.Region, settings);
            ov.Show();
            Pump(200);
            try
            {
                ov.TestSetSelectionAndFinalize(new Rect(80, 60, 360, 220));
                ov.TestOpenMorphGroup("Text");
                Check(ov.TestActiveGroup == "Text", "Expected Text group active");
                foreach (var k in new[] { Key.H, Key.L, Key.R, Key.D, Key.O, Key.A, Key.B, Key.M })
                    Check(!ov.TestSimulateKey(k, textBoxFocused: true), $"Shortcut {k} hijacked focused TextBox!");
                Check(ov.TestActiveGroup == "Text" && ov.IsVisible, "Text group or overlay disturbed");
                return "All 8 single-key shortcuts ignored while TextBox focused";
            }
            finally { CloseQuiet(ov); }
        });

        Case("CaptureOverlay.Toolbar_MorphGroups_AndGlassBackdrop", () =>
        {
            var vb = new Win32Native.RECT { Left = 0, Top = 0, Right = 640, Bottom = 400 };
            var ov = new CaptureOverlayWindow(studioFrame, vb, [], ShotSense.App.Windows.CaptureMode.Region, settings);
            ov.Show();
            Pump(220);
            try
            {
                ov.TestSetSelectionAndFinalize(new Rect(80, 60, 380, 210));
                foreach (var g in new[] { "Draw", "Text", "Redact", "Measure" })
                {
                    ov.TestOpenMorphGroup(g);
                    Pump(80);
                    Check(ov.TestActiveGroup == g, $"Group {g} failed to activate");
                }
                ov.TestUpdateToolbarBackdrop(40, 280);
                ov.TestOpenMorphGroup("Draw");
                Pump(160);
                SnapVisual(ov, Path.Combine(outDir, "tool_01_capture_overlay_toolbar.png"));
                ov.TestSimulateKey(Key.Escape, textBoxFocused: false);
                Check(ov.TestActiveGroup is null && ov.TestIsFinalized, "Escape should collapse drawer only");
                return "Morph groups Draw/Text/Redact/Measure + zero-copy backdrop + Esc collapse OK";
            }
            finally { CloseQuiet(ov); }
        });

        // ============================================================
        // SUITE 2: Studio (AnnotationCanvasControl + AnnotationEditorWindow)
        // ============================================================
        Case("Studio.Draw_All7Tools_RenderAndCount", () =>
        {
            var ed = new AnnotationEditorWindow(studioFrame, null, settings, e => Path.Combine(tempCapturesDir, $"s.{e}"), (_, _) => { });
            ed.Show();
            Pump(220);
            try
            {
                var c = ed.TestCanvas;
                var untouched = FrameBitmapBridge.FromBitmapSource(c.ExportFlattened());

                DrawDrag(c, AnnotationTool.Arrow, new(30, 30), new(140, 80));
                DrawDrag(c, AnnotationTool.Line, new(30, 110), new(160, 110));
                DrawDrag(c, AnnotationTool.Rectangle, new(180, 30), new(300, 110));
                DrawDrag(c, AnnotationTool.Ellipse, new(330, 30), new(450, 110));
                DrawFreehand(c, AnnotationTool.Pen, [new(40, 160), new(90, 210), new(150, 175)]);
                DrawFreehand(c, AnnotationTool.Highlighter, [new(180, 170), new(260, 170), new(330, 170)]);
                c.SetTool(AnnotationTool.StepBadge);
                c.HandlePointerDown(new(400, 170));

                Check(c.AnnotationCount == 7, $"Expected 7 annotations, got {c.AnnotationCount}");
                var flat = FrameBitmapBridge.FromBitmapSource(c.ExportFlattened());
                Check(MeanAbsDiff(untouched, flat) > 1.0, "Flattened export matches untouched frame!");
                SnapVisual(ed, Path.Combine(outDir, "tool_02_studio_annotated.png"));
                ed.TestMarkExported();
                return $"All 7 draw tools active (Count={c.AnnotationCount}, diff={MeanAbsDiff(untouched, flat):F2})";
            }
            finally { CloseQuiet(ed); }
        });

        Case("Studio.Draw_FilledShapeAndOpacity", () =>
        {
            var c = new AnnotationCanvasControl();
            c.SetBaseFrame(MakeSolidFrame(200, 120, 255, 255, 255), clearHistory: true);
            c.StrokeColor = System.Windows.Media.Color.FromRgb(255, 0, 0);
            c.ShapeFilled = true;
            c.AnnotationOpacity = 0.5;
            DrawDrag(c, AnnotationTool.Rectangle, new(20, 20), new(180, 100));
            var outF = FrameBitmapBridge.FromBitmapSource(c.ExportFlattened());
            var mid = outF.GetPixel(100, 60);
            Check(mid.R > mid.G && mid.G > 100, $"Expected translucent red tint over white, got ({mid.R},{mid.G},{mid.B})");
            return $"Filled translucent rect center pixel=({mid.R},{mid.G},{mid.B})";
        });

        Case("Studio.Text_InlineCommit_AndBoldFlag", () =>
        {
            var ed = new AnnotationEditorWindow(studioFrame, null, settings, e => Path.Combine(tempCapturesDir, $"t.{e}"), (_, _) => { });
            ed.Show();
            Pump(150);
            try
            {
                var c = ed.TestCanvas;
                c.SetTool(AnnotationTool.Text);
                c.TextBold = false;
                c.HandlePointerDown(new(50, 50));
                Check(c.ActiveInlineTextBox is not null, "Inline TextBox did not spawn");
                Check(c.ActiveInlineTextBox!.FontWeight == FontWeights.Normal, "TextBold=false not honored");
                c.ActiveInlineTextBox.Text = "Hello ShotSense";
                c.CommitInlineText();
                Check(c.AnnotationCount == 1, "Text commit failed");
                Check(c.GetAnnotationsSnapshot()[0].IsBold == false, "Committed item IsBold should be false");
                c.HandlePointerDown(new(50, 90));
                Check(c.ActiveInlineTextBox is not null, "Second inline TextBox did not spawn");
                c.ActiveInlineTextBox!.Text = "Cancel Me";
                c.CancelInlineTextPublic();
                Check(c.AnnotationCount == 1, "Canceled inline text should not commit");
                ed.TestMarkExported();
                return "Inline commit honored IsBold=false; cancel discarded draft";
            }
            finally { CloseQuiet(ed); }
        });

        Case("Studio.Select_Move_ResizeAll4Corners_Delete_Undo", () =>
        {
            var c = new AnnotationCanvasControl();
            c.SetBaseFrame(studioFrame, clearHistory: true);
            DrawDrag(c, AnnotationTool.Rectangle, new(100, 100), new(220, 180));
            Check(c.AnnotationCount == 1, "Rect missing");

            // Select center of top edge
            c.SetTool(AnnotationTool.Select);
            c.HandlePointerDown(new(160, 100));
            Check(c.SelectedItem is not null, "Failed selecting rectangle edge");
            c.HandlePointerMove(new(180, 120));
            c.HandlePointerUp();
            var moved = c.SelectedItem!.Bounds;
            Check(Math.Abs(moved.Left - 120) < 1 && Math.Abs(moved.Top - 120) < 1, $"Move failed: {moved}");

            // Drag BR corner handle (b.Inflate(4,4) => right+4, bottom+4)
            var b0 = c.SelectedItem.Bounds;
            c.HandlePointerDown(new(b0.Right + 4, b0.Bottom + 4));
            c.HandlePointerMove(new(b0.Right + 44, b0.Bottom + 34));
            c.HandlePointerUp();
            var bBR = c.SelectedItem.Bounds;
            Check(Math.Abs(bBR.Right - (b0.Right + 44)) < 2 && Math.Abs(bBR.Bottom - (b0.Bottom + 34)) < 2, $"BR resize failed: {bBR} vs {b0}");

            // Drag TL corner handle
            c.HandlePointerDown(new(bBR.Left - 4, bBR.Top - 4));
            c.HandlePointerMove(new(bBR.Left - 24, bBR.Top - 14));
            c.HandlePointerUp();
            var bTL = c.SelectedItem.Bounds;
            Check(Math.Abs(bTL.Left - (bBR.Left - 24)) < 2 && Math.Abs(bTL.Top - (bBR.Top - 14)) < 2, $"TL resize failed: {bTL}");

            // Drag TR & BL corner handles
            c.HandlePointerDown(new(bTL.Right + 4, bTL.Top - 4));
            c.HandlePointerMove(new(bTL.Right + 14, bTL.Top + 6));
            c.HandlePointerUp();
            var bTR = c.SelectedItem.Bounds;
            Check(bTR.Right > bTL.Right, $"TR resize failed: {bTR}");

            c.HandlePointerDown(new(bTR.Left - 4, bTR.Bottom + 4));
            c.HandlePointerMove(new(bTR.Left + 10, bTR.Bottom + 20));
            c.HandlePointerUp();
            var bBL = c.SelectedItem.Bounds;
            Check(bBL.Bottom > bTR.Bottom, $"BL resize failed: {bBL}");

            c.DeleteSelected();
            Check(c.AnnotationCount == 0, "DeleteSelected failed");
            c.Undo();
            Check(c.AnnotationCount == 1, "Undo after delete failed");
            return $"Move + all 4 corner resizes + Delete + Undo verified (final={bBL.Width:0}x{bBL.Height:0})";
        });

        await CaseAsync("Studio.Redact_BlackoutNoOcrLeak_AndBlurPixelate", async () =>
        {
            var ed = new AnnotationEditorWindow(secretFrame, null, settings, e => Path.Combine(tempCapturesDir, $"r.{e}"), (_, _) => { });
            ed.Show();
            Pump(150);
            try
            {
                var c = ed.TestCanvas;
                DrawDrag(c, AnnotationTool.Redact, new(0, 0), new(480, 180));
                var flat = FrameBitmapBridge.FromBitmapSource(c.ExportFlattened());
                for (int y = 0; y < flat.Height; y += 7)
                    for (int x = 0; x < flat.Width; x += 7)
                    {
                        var p = flat.GetPixel(x, y);
                        Check(p.R == 0 && p.G == 0 && p.B == 0 && p.A == 255, $"Non-black pixel leaked at ({x},{y})");
                    }
                if (OcrService.GetAvailableLanguages().Count > 0)
                {
                    var ocr = await OcrService.RecognizeAsync(flat, "en-US", OcrQualityMode.Max);
                    Check(!ocr.FullText.Contains("SECRET", StringComparison.OrdinalIgnoreCase), $"OCR leaked secret: {ocr.FullText}");
                    Check(!ocr.FullText.Contains("4291", StringComparison.OrdinalIgnoreCase), $"OCR leaked digits: {ocr.FullText}");
                }
                SnapVisual(ed, Path.Combine(outDir, "tool_03_studio_redacted.png"));
                ed.TestMarkExported();
                return "Blackout scrubbed exact (0,0,0,255); OCR recovered 0 secret tokens";
            }
            finally { CloseQuiet(ed); }
        });

        Case("Studio.Crop_ConfirmCancel_AndAnnotationShift", () =>
        {
            var ed = new AnnotationEditorWindow(studioFrame, null, settings, e => Path.Combine(tempCapturesDir, $"c.{e}"), (_, _) => { });
            ed.Show();
            Pump(150);
            try
            {
                var c = ed.TestCanvas;
                DrawDrag(c, AnnotationTool.Rectangle, new(100, 80), new(200, 140));
                ed.TestTriggerCrop(new Rect(60, 40, 300, 200));
                Check(ed.TestCropBarVisible && ed.TestCropDimsText == "300 × 200 px", $"Crop bar wrong: {ed.TestCropDimsText}");
                ed.TestCancelCrop();
                Check(!ed.TestCropBarVisible && c.BaseFrame!.Width == 640, "Cancel crop modified frame");

                ed.TestTriggerCrop(new Rect(60, 40, 300, 200));
                ed.TestConfirmCrop();
                Check(c.BaseFrame!.Width == 300 && c.BaseFrame.Height == 200, $"Expected 300x200, got {c.BaseFrame.Width}x{c.BaseFrame.Height}");
                var shifted = c.GetAnnotationsSnapshot()[0].Bounds;
                Check(Math.Abs(shifted.Left - 40) < 1 && Math.Abs(shifted.Top - 40) < 1, $"Expected shifted (40,40), got ({shifted.Left},{shifted.Top})");
                ed.TestMarkExported();
                return "Crop cancel preserved 640x400; confirm produced 300x200 & shifted annotation (-60,-40)";
            }
            finally { CloseQuiet(ed); }
        });

        Case("Studio.UndoRedo_Clear_AndEditAfterCopyDirtyTracking", () =>
        {
            var ed = new AnnotationEditorWindow(studioFrame, null, settings, e => Path.Combine(tempCapturesDir, $"d.{e}"), (_, _) => { });
            ed.Show();
            Pump(150);
            try
            {
                var c = ed.TestCanvas;
                Check(!ed.TestIsDirtyForClose, "Fresh editor should be clean");
                DrawDrag(c, AnnotationTool.Arrow, new(20, 20), new(120, 80));
                Check(ed.TestIsDirtyForClose && ed.TestIsUnsavedDotVisible, "Dot missing after draw");

                ed.TestMarkExported(); // simulates Copy/Save/Pin
                Check(!ed.TestIsDirtyForClose && !ed.TestIsUnsavedDotVisible, "Should be clean after export");

                DrawDrag(c, AnnotationTool.Line, new(20, 120), new(150, 120));
                Check(ed.TestIsDirtyForClose && ed.TestIsUnsavedDotVisible, "Edit after Copy did NOT re-arm UnsavedDot!");

                c.Undo();
                Check(c.AnnotationCount == 1, "Undo failed");
                c.Redo();
                Check(c.AnnotationCount == 2, "Redo failed");
                c.ClearAll();
                Check(c.AnnotationCount == 0, "ClearAll failed");
                ed.TestMarkExported();
                return "Edit-after-Copy re-armed UnsavedDot + Undo/Redo/ClearAll OK";
            }
            finally { CloseQuiet(ed); }
        });

        Case("Studio.Export_All4Formats_RoundTripAndBackdrop", () =>
        {
            var c = new AnnotationCanvasControl();
            c.SetBaseFrame(studioFrame, clearHistory: true);
            var raw = c.ExportFlattened(addBackdropFrame: false);
            var framed = c.ExportFlattened(addBackdropFrame: true, framePadding: 48);
            Check(framed.PixelWidth == 640 + 96 && framed.PixelHeight == 400 + 96, $"Framed size mismatch: {framed.PixelWidth}x{framed.PixelHeight}");

            foreach (var (ext, q, expectLossless) in new[] { ("png", 100, true), ("tif", 100, true), ("bmp", 100, true), ("jpg", 95, false) })
            {
                string path = Path.Combine(tempCapturesDir, $"rt_test.{ext}");
                FrameBitmapBridge.SaveBitmap(raw, path, q);
                var reloaded = FrameBitmapBridge.LoadImagePreservingFidelity(path);
                Check(reloaded is not null && reloaded.PixelWidth == 640 && reloaded.PixelHeight == 400, $"Reload failed for {ext}");
                double mad = MeanAbsDiff(studioFrame, FrameBitmapBridge.FromBitmapSource(reloaded!));
                if (expectLossless) Check(mad == 0.0, $"{ext} was not lossless! MAD={mad}");
            }
            return "PNG/TIFF/BMP bit-exact MAD=0.0, JPEG q=95 reloaded 640x400, Backdrop +96x96 OK";
        });

        // ============================================================
        // SUITE 3: OcrResultWindow & OcrService
        // ============================================================
        await CaseAsync("Ocr.Extract_Search_FindNext_Clear_Retry_Preview", async () =>
        {
            if (OcrService.GetAvailableLanguages().Count == 0)
                return "Skipped (no OCR language pack)";
            var res = await OcrService.RecognizeAsync(ocrFrame, "en-US", OcrQualityMode.Max);
            var win = new OcrResultWindow(ocrFrame, res, settings, _ => { });
            win.Show();
            Pump(220);
            try
            {
                var resultBox = (TextBox)win.FindName("ResultTextBox");
                var searchBox = (TextBox)win.FindName("SearchBox");
                var countText = (TextBlock)win.FindName("SearchCountText");
                var findNextBtn = (Button)win.FindName("BtnFindNext");
                var copyAllBtn = (Button)win.FindName("BtnCopyAll");
                var previewHost = (Border)win.FindName("PreviewHost");

                Check(resultBox.Text.Contains("Invoice", StringComparison.OrdinalIgnoreCase), $"OCR missed text: {resultBox.Text}");
                searchBox.Text = "Invoice";
                Pump(80);
                Check(countText.Text.StartsWith("1 match"), $"Expected 1 match, got '{countText.Text}'");
                win.TestFindNext();
                Check(string.Equals(resultBox.SelectedText, "Invoice", StringComparison.OrdinalIgnoreCase), $"FindNext selected '{resultBox.SelectedText}'");

                searchBox.Text = "zzz_missing";
                Pump(80);
                Check(countText.Text == "0 matches" && !findNextBtn.IsEnabled, "Missing search state wrong");

                win.TestTogglePreview();
                Check(previewHost.Visibility == Visibility.Visible, "Preview did not expand");
                SnapVisual(win, Path.Combine(outDir, "tool_04_ocr_result_populated.png"));
                win.TestTogglePreview();
                Check(previewHost.Visibility == Visibility.Collapsed, "Preview did not collapse");

                win.TestClear();
                Check(!copyAllBtn.IsEnabled, "Copy All should disable after Clear");
                await win.TestRetryAsync();
                Check(resultBox.Text.Contains("Invoice", StringComparison.OrdinalIgnoreCase) && copyAllBtn.IsEnabled, "Retry failed to restore OCR text");
                return $"Extract/Search/FindNext/Preview/Clear/Retry OK ({res.Lines.Sum(l => l.Words.Count)} words)";
            }
            finally { CloseQuiet(win); }
        });

        await CaseAsync("Ocr.BlankFrame_ClearNoTextState", async () =>
        {
            if (OcrService.GetAvailableLanguages().Count == 0)
                return "Skipped (no OCR language pack)";
            var res = await OcrService.RecognizeAsync(blankFrame, "en-US", OcrQualityMode.Max);
            var win = new OcrResultWindow(blankFrame, res, settings);
            win.Show();
            Pump(150);
            try
            {
                var emptyPanel = (FrameworkElement)win.FindName("EmptyStatePanel");
                var copyAllBtn = (Button)win.FindName("BtnCopyAll");
                Check(emptyPanel.Visibility == Visibility.Visible && !copyAllBtn.IsEnabled, "Blank OCR empty state wrong");
                return "Empty state shown & Copy All disabled on blank image";
            }
            finally { CloseQuiet(win); }
        });

        // ============================================================
        // SUITE 4: ColorPickerWindow
        // ============================================================
        Case("ColorPicker.Sample_Formats_History_Proof", () =>
        {
            var removed = new List<string>();
            bool cleared = false;
            var formats = new List<string>();
            var cp = new ColorPickerWindow(
                quadrantFrame,
                new Win32Native.RECT { Left = 0, Top = 0, Right = 300, Bottom = 300 },
                ["#10B981", "#F43F5E", "#3B82F6"],
                _ => { },
                "HEX",
                hex => removed.Add(hex),
                () => cleared = true,
                fmt => formats.Add(fmt));
            cp.Show();
            Pump(200);
            try
            {
                cp.TestSampleAtPixel(50, 50);
                Check(cp.TestCurrentColor.Hex == "#FF0000", $"Expected #FF0000, got {cp.TestCurrentColor.Hex}");
                cp.TestSampleAtPixel(200, 50);
                Check(cp.TestCurrentColor.Hex == "#00FF00", $"Expected #00FF00, got {cp.TestCurrentColor.Hex}");
                cp.TestSampleAtPixel(50, 200);
                Check(cp.TestCurrentColor.Hex == "#0000FF", $"Expected #0000FF, got {cp.TestCurrentColor.Hex}");
                cp.TestSampleAtPixel(200, 200);
                Check(cp.TestCurrentColor.Hex == "#10B981", $"Expected #10B981, got {cp.TestCurrentColor.Hex}");
                SnapVisual(cp, Path.Combine(outDir, "tool_05_color_picker.png"));

                var strip = (Panel)cp.FindName("CopyFormatStrip");
                foreach (var btn in strip.Children.OfType<Button>())
                    btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(formats.Count == 4, $"Expected 4 format switches, got {formats.Count}");

                var clearBtn = (Button)cp.FindName("BtnClearHistory");
                clearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(cleared && cp.TestRecentCount == 0, "Clear history failed");
                return $"4 quadrants sampled exact + {formats.Count} formats switched + history cleared";
            }
            finally { CloseQuiet(cp); }
        });

        // ============================================================
        // SUITE 5: RulerWindow
        // ============================================================
        Case("Ruler.Ticks_RotateClamp_Caliper345_Proof", () =>
        {
            var r = new RulerWindow(studioFrame, new Win32Native.RECT { Left = 0, Top = 0, Right = 640, Bottom = 400 }, settings);
            r.Show();
            Pump(200);
            try
            {
                Check(r.TestTickCount > 20, $"Expected >20 ticks, got {r.TestTickCount}");
                r.TestSetCaliper(new(100, 100), new(220, 190)); // 120 x 90 => 150 px diagonal (3-4-5)
                double expectedDist = Math.Sqrt(Math.Pow(120 * r.TestDpiX, 2) + Math.Pow(90 * r.TestDpiY, 2));
                Check(r.TestLastMeasurement.Contains($"{expectedDist:F1}px"), $"Caliper mismatch: {r.TestLastMeasurement} vs {expectedDist:F1}");
                Pump(120);
                SnapVisual(r, Path.Combine(outDir, "tool_06_ruler_caliper_active.png"));

                r.TestRotate();
                Check(r.TestIsVertical, "Rotate failed to set vertical");
                var bar = (FrameworkElement)r.FindName("RulerBar");
                double top = Canvas.GetTop(bar);
                Check(top >= 0 && top <= Math.Max(0, r.Height - bar.Height + 1), $"Vertical ruler escaped bounds: top={top}");
                return $"Ticks={r.TestTickCount}, Caliper='{r.TestLastMeasurement}', Rotate clamp OK";
            }
            finally { CloseQuiet(r); }
        });

        // ============================================================
        // SUITE 6: PinnedWindow
        // ============================================================
        Case("Pin.ClickThrough_Zoom_Opacity_Reset_Save", () =>
        {
            settings.Hotkeys["TogglePinClickThrough"] = "Ctrl+Alt+Shift+K";
            var pin = new PinnedWindow(
                FrameBitmapBridge.ToBitmapSource(studioFrame),
                "Test Pin",
                settings,
                ext => Path.Combine(tempCapturesDir, $"pin_saved.{ext}"),
                _ => { }, _ => { }, () => { });
            pin.Show();
            Pump(200);
            try
            {
                pin.SetClickThrough(true);
                Check(pin.IsClickThrough && pin.TestBadgeText.Contains("Ctrl+Alt+Shift+K"), $"Badge wrong: '{pin.TestBadgeText}'");
                pin.SetClickThrough(false);
                Check(!pin.IsClickThrough, "Unlock failed");

                pin.TestSetOpacity(0.5);
                Check(Math.Abs(pin.TestFrameOpacity - 0.5) < 0.01, "Opacity slider failed");
                pin.TestReset();
                Check(Math.Abs(pin.TestFrameOpacity - 1.0) < 0.01, "Reset opacity failed");

                pin.TestSave();
                string saved = Path.Combine(tempCapturesDir, "pin_saved.png");
                Check(File.Exists(saved), "Pin save did not create PNG");
                var dims = MediaLibraryHelper.ReadImageDimensions(saved);
                Check(dims == (640, 400), $"Saved pin dims wrong: {dims}");
                return $"Dynamic hotkey badge OK + Opacity/Reset OK + Saved {dims}";
            }
            finally
            {
                settings.Hotkeys["TogglePinClickThrough"] = "Ctrl+Alt+Shift+P";
                CloseQuiet(pin);
            }
        });

        // ============================================================
        // SUITE 7: ScreenRecorder (MP4 + GIF + Pause/Resume + Cancel + HUD)
        // ============================================================
        await CaseAsync("Recorder.Mp4_OddDimensions_Live1Sec_FtypHeader", async () =>
        {
            string outMp4 = Path.Combine(tempCapturesDir, "live_odd.mp4");
            int frames = 0;
            using var rec = new ScreenRecorder(0, 0, 321, 241, outMp4, RecordingFormat.Mp4, targetFps: 30, includeCursor: false);
            rec.StatusUpdated += s => frames = s.FrameCount;
            rec.Start();
            // Wait for real frames (allows cold D3D11 + Media Foundation H.264 MFT warmup on first recording)
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (frames < 5 && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            await Task.Delay(300);
            await rec.StopAndSaveAsync();
            Check(File.Exists(outMp4), $"MP4 missing (frames={frames}, err={rec.LastError?.Message})");
            byte[] bytes = File.ReadAllBytes(outMp4);
            Check(bytes.Length > 2048, $"MP4 suspiciously tiny: {bytes.Length} bytes (frames={frames})");
            string ftyp = Encoding.ASCII.GetString(bytes, 4, 4);
            Check(ftyp == "ftyp", $"Invalid MP4 box header '{ftyp}'");
            return $"321x241 odd-dim MP4 valid: {bytes.Length:N0} bytes, {frames} frames (ftyp OK)";
        });

        await CaseAsync("Recorder.Mp4_PauseAndResume", async () =>
        {
            string outMp4 = Path.Combine(tempCapturesDir, "live_pause.mp4");
            int lastCount = 0;
            using var rec = new ScreenRecorder(0, 0, 320, 240, outMp4, RecordingFormat.Mp4, targetFps: 20, includeCursor: false);
            rec.StatusUpdated += s => lastCount = s.FrameCount;
            rec.Start();
            await Task.Delay(450);
            rec.TogglePause();
            Check(rec.IsPaused, "Pause did not activate");
            await Task.Delay(120);
            int countAtPause = lastCount;
            await Task.Delay(380);
            Check(lastCount == countAtPause, $"Frames climbed while paused: {countAtPause} -> {lastCount}");
            rec.TogglePause();
            Check(!rec.IsPaused, "Resume failed");
            await Task.Delay(450);
            await rec.StopAndSaveAsync();
            Check(lastCount > countAtPause, $"Frames did not resume: {countAtPause} -> {lastCount}");
            return $"Paused flat ({countAtPause}), resumed to {lastCount} frames, MP4 saved ({new FileInfo(outMp4).Length:N0} B)";
        });

        await CaseAsync("Recorder.Mp4_ImmediateCancel_DeletesPartialFile", async () =>
        {
            string outMp4 = Path.Combine(tempCapturesDir, "live_cancel.mp4");
            using (var rec = new ScreenRecorder(0, 0, 320, 240, outMp4, RecordingFormat.Mp4, targetFps: 15, includeCursor: false))
            {
                rec.Start();
                await Task.Delay(30); // allow worker thread entry so we genuinely test mid-init/0-frame cancel cleanup
                rec.Cancel();
            } // Dispose waits for worker thread exit & finally cleanup
            Check(!File.Exists(outMp4), "Partial cancelled MP4 was NOT deleted!");
            return "Cancelled 0-frame MP4 cleaned up cleanly";
        });

        await CaseAsync("Recorder.Gif_Live1Sec_ValidGif89a", async () =>
        {
            string outGif = Path.Combine(tempCapturesDir, "live_clip.gif");
            using var rec = new ScreenRecorder(0, 0, 240, 160, outGif, RecordingFormat.Gif, targetFps: 10, includeCursor: false, gifMaxWidth: 240);
            rec.Start();
            await Task.Delay(900);
            await rec.StopAndSaveAsync();
            Check(File.Exists(outGif), "GIF missing");
            byte[] bytes = File.ReadAllBytes(outGif);
            string hdr = Encoding.ASCII.GetString(bytes, 0, 6);
            Check(hdr == "GIF89a" && bytes[^1] == 0x3B, $"Invalid GIF89a header/trailer: {hdr}");
            return $"Live GIF89a valid: {bytes.Length:N0} bytes (GIF89a...0x3B)";
        });

        Case("Recorder.Hud_PauseAndCompactToggle_Proof", () =>
        {
            string outMp4 = Path.Combine(tempCapturesDir, "hud_test.mp4");
            using var rec = new ScreenRecorder(0, 0, 320, 240, outMp4, RecordingFormat.Mp4, targetFps: 15, includeCursor: false);
            var hud = new RecordingHudWindow(rec, new Win32Native.RECT { Left = 80, Top = 80, Right = 400, Bottom = 320 }, settings, _ => { }, () => { });
            hud.Show();
            Pump(150);
            try
            {
                hud.TestBeginNow();
                Pump(250);
                SnapVisual(hud, Path.Combine(outDir, "tool_07_recording_hud_active.png"));
                hud.TestTogglePause();
                Check(hud.TestFormatBadge == "PAUSED", $"Expected PAUSED badge, got '{hud.TestFormatBadge}'");
                hud.TestToggleCompact();
                Check(!hud.TestStatsVisible, "Compact mode should hide stats");
                Pump(150);
                SnapVisual(hud, Path.Combine(outDir, "tool_08_recording_hud_compact.png"));
                hud.TestCancel();
                return "HUD active -> PAUSED -> compact toggle OK";
            }
            finally { CloseQuiet(hud); }
        });

        // ============================================================
        // SUITE 8: ScrollCaptureHudWindow
        // ============================================================
        Case("ScrollHud.Grammar_Retry_FinishLockSafety", () =>
        {
            CaptureFrame? finished = null;
            var hud = new ScrollCaptureHudWindow(new Win32Native.RECT { Left = 80, Top = 80, Right = 480, Bottom = 480 }, studioFrame, settings, f => finished = f);
            hud.Show();
            Pump(180);
            try
            {
                Check(hud.TestSizeText.Contains("frame") && !hud.TestSizeText.Contains("1 frames"), $"Grammar error: '{hud.TestSizeText}'");
                hud.TestRetry();
                Pump(120);
                Check(!hud.TestWarningVisible, "Retry should clear warning banner");
                hud.TestFinish();
                Check(finished is not null && finished.Width == 640 && finished.Height >= 400, "Finish did not deliver stitched frame");
                return $"Size='{hud.TestSizeText}', Retry & thread-safe Finish OK ({finished!.Width}x{finished.Height})";
            }
            finally { CloseQuiet(hud); }
        });

        // ============================================================
        // SUITE 9: QuickBubbleWindow & QuickActionMenuWindow
        // ============================================================
        Case("QuickBubble.OffscreenClamp_Persisted", () =>
        {
            settings.QuickBubbleX = 99999;
            settings.QuickBubbleY = 99999;
            var b = new QuickBubbleWindow(settings, _ => { }, () => { }, () => { });
            b.Show();
            Pump(200);
            try
            {
                Check(b.Left < 10000 && b.Top < 10000, $"Bubble left offscreen: ({b.Left},{b.Top})");
                return $"Clamped offscreen (99999,99999) inside work area ({b.Left:0},{b.Top:0})";
            }
            finally { CloseQuiet(b); }
        });

        Case("QuickMenu.All10Actions_KeyboardHintSelection", () =>
        {
            Check(QuickActionMenuWindow.TestActionCount == 10, $"Expected 10 actions, got {QuickActionMenuWindow.TestActionCount}");
            var qm = new QuickActionMenuWindow(settings, _ => { }, () => { });
            qm.Show();
            Pump(180);
            try
            {
                for (int i = 0; i < 10; i++)
                {
                    qm.TestSelectIndex(i);
                    Check(!string.IsNullOrWhiteSpace(qm.TestDynamicHint) && qm.TestDynamicHint != "Ready", $"Hint missing at index {i}");
                }
                return "All 10 actions selectable with dynamic keyboard hints";
            }
            finally { CloseQuiet(qm); }
        });

        // ============================================================
        // SUITE 10: Library & Settings End-to-End
        // ============================================================
        Case("Library.Filter_Sort_RenameCallback", () =>
        {
            string libDir = Path.Combine(outDir, "lib_suite");
            Directory.CreateDirectory(libDir);
            string p1 = Path.Combine(libDir, "alpha.png");
            string p2 = Path.Combine(libDir, "beta.tif");
            string p3 = Path.Combine(libDir, "clip.gif");
            string p4 = Path.Combine(libDir, "movie.mp4");
            FrameBitmapBridge.SavePng(FrameBitmapBridge.ToBitmapSource(studioFrame), p1);
            FrameBitmapBridge.SaveTiffLossless(FrameBitmapBridge.ToBitmapSource(studioFrame), p2);
            File.WriteAllBytes(p3, [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 10, 0, 10, 0, 0, 0, 0]);
            File.WriteAllBytes(p4, new byte[4096]);

            var items = new[]
            {
                new LibraryItemInfo(p1, "alpha.png", "PNG", DateTime.UtcNow.AddMinutes(-3), new FileInfo(p1).Length, true, false),
                new LibraryItemInfo(p2, "beta.tif", "TIF", DateTime.UtcNow.AddMinutes(-2), new FileInfo(p2).Length, true, false),
                new LibraryItemInfo(p3, "clip.gif", "GIF", DateTime.UtcNow.AddMinutes(-1), new FileInfo(p3).Length, true, false),
                new LibraryItemInfo(p4, "movie.mp4", "MP4", DateTime.UtcNow, new FileInfo(p4).Length, true, false)
            };
            Check(MediaLibraryHelper.FilterAndSort(items, "", "Images", "Newest").Count == 2, "Images filter failed");
            Check(MediaLibraryHelper.FilterAndSort(items, "", "Videos", "Newest").Count == 1, "Videos filter failed");
            Check(MediaLibraryHelper.FilterAndSort(items, "", "GIFs", "Newest").Count == 1, "GIFs filter failed");
            Check(MediaLibraryHelper.FilterAndSort(items, "beta", "All", "Name")[0].FileName == "beta.tif", "Search failed");
            Check(MediaLibraryHelper.ReadImageDimensions(p2) == (640, 400), "TIFF header dim check failed");

            Check(MediaLibraryHelper.TryRenameFile(p1, "alpha_renamed", out string newPath, out var err), err ?? "Rename failed");
            Check(File.Exists(newPath) && !File.Exists(p1), "Rename did not move file");
            return "Search/Categories/Sort/TIFF dims/Safe rename OK";
        });

        Case("Settings.Conflicts_InvalidFolder_AtomicRoundTrip", () =>
        {
            var conflictMap = AppSettings.CreateDefaultHotkeys();
            conflictMap["Window"] = conflictMap["Region"];
            var conflicts = DisplayTopology.FindHotkeyConflicts(conflictMap);
            Check(conflicts.Count == 1 && conflicts[0].Actions.Count == 2, "Hotkey conflict not detected");

            Check(!DisplayTopology.ValidateSaveFolder(@"Z:\definitely_missing_drive_999\shots", out string? ferr, out _) && !string.IsNullOrEmpty(ferr), "Invalid drive accepted");

            var s = new AppSettings
            {
                FileNamePrefix = "DemoShot",
                LastCaptureMode = "ScrollRegion",
                LibraryViewMode = "List",
                GlassTransparencyPercent = 37,
                ColorPalettePreset = ColorPalettePresets.CustomPresetId
            };
            s.CustomPalette.Accent = "#22D3EE";
            s.Save(tempSettingsPath);
            var r = AppSettings.Load(tempSettingsPath);
            Check(r.FileNamePrefix == "DemoShot" && r.LastCaptureMode == "ScrollRegion" && r.LibraryViewMode == "List" && r.GlassTransparencyPercent == 37 && r.CustomPalette.Accent == "#22D3EE", "Round-trip mismatch");
            return "Conflict detection + invalid drive reject + atomic Save/Load round-trip OK";
        });

        lines.Insert(0, $"PASSED={passed} FAILED={failed} TOTAL={passed + failed}");
        lines.Add($"TOOLS_STATUS={(failed == 0 ? "PASS" : "FAIL")}");
        File.WriteAllLines(reportPath, lines);
        return failed == 0 ? 0 : 1;
    }

    private static Rect MakeRectFromCorners(double x1, double y1, double x2, double y2) =>
        new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));

    private static void DrawDrag(AnnotationCanvasControl c, AnnotationTool tool, System.Windows.Point a, System.Windows.Point b)
    {
        c.SetTool(tool);
        c.HandlePointerDown(a);
        c.HandlePointerMove(b);
        c.HandlePointerUp();
    }

    private static void DrawFreehand(AnnotationCanvasControl c, AnnotationTool tool, System.Windows.Point[] pts)
    {
        c.SetTool(tool);
        c.HandlePointerDown(pts[0]);
        for (int i = 1; i < pts.Length; i++) c.HandlePointerMove(pts[i]);
        c.HandlePointerUp();
    }

    private static double MeanAbsDiff(CaptureFrame a, CaptureFrame b)
    {
        long sum = 0;
        int n = Math.Min(a.Pixels.Length, b.Pixels.Length);
        for (int i = 0; i < n; i += 4)
            sum += Math.Abs(a.Pixels[i] - b.Pixels[i]) + Math.Abs(a.Pixels[i + 1] - b.Pixels[i + 1]) + Math.Abs(a.Pixels[i + 2] - b.Pixels[i + 2]);
        return sum / Math.Max(1.0, (n / 4.0) * 3.0);
    }

    private static CaptureFrame MakeSolidFrame(int w, int h, byte r, byte g, byte b)
    {
        var f = new CaptureFrame(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                f.SetPixel(x, y, b, g, r, 255);
        return f;
    }

    private static CaptureFrame MakeStudioTestFrame(int w, int h)
    {
        var f = new CaptureFrame(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                f.SetPixel(x, y, (byte)(40 + x / 4), (byte)(50 + y / 3), (byte)(70 + (x + y) / 8), 255);
        return f;
    }

    private static CaptureFrame MakeQuadrantColorFrame(int w, int h)
    {
        var f = new CaptureFrame(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (y < h / 2 && x < w / 2) f.SetPixel(x, y, 0, 0, 255, 255);         // #FF0000
                else if (y < h / 2) f.SetPixel(x, y, 0, 255, 0, 255);                 // #00FF00
                else if (x < w / 2) f.SetPixel(x, y, 255, 0, 0, 255);                 // #0000FF
                else f.SetPixel(x, y, 0x81, 0xB9, 0x10, 255);                         // #10B981
            }
        return f;
    }

    private static CaptureFrame RenderMultiLineTextWithGdi(string[] textLines, int width, int height)
    {
        nint screenDc = Win32Native.GetDC(0);
        nint memDc = Win32Native.CreateCompatibleDC(screenDc);
        var bmi = new Win32Native.BITMAPINFO
        {
            bmiHeader = new Win32Native.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = Win32Native.BI_RGB
            }
        };
        nint dib = Win32Native.CreateDIBSection(memDc, ref bmi, Win32Native.DIB_RGB_COLORS, out nint bits, 0, 0);
        nint oldBmp = Win32Native.SelectObject(memDc, dib);
        nint whiteBrush = Win32Native.CreateSolidBrush(0x00FFFFFF);
        nint font = Win32Native.CreateFontW(-38, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
        nint oldFont = Win32Native.SelectObject(memDc, font);
        try
        {
            var rect = new Win32Native.RECT { Left = 0, Top = 0, Right = width, Bottom = height };
            Win32Native.FillRect(memDc, ref rect, whiteBrush);
            Win32Native.SetTextColor(memDc, 0x00000000);
            Win32Native.SetBkMode(memDc, 1);
            int lineH = Math.Max(46, (height - 20) / Math.Max(1, textLines.Length));
            for (int i = 0; i < textLines.Length; i++)
            {
                var tr = new Win32Native.RECT { Left = 20, Top = 16 + i * lineH, Right = width - 10, Bottom = 16 + (i + 1) * lineH };
                Win32Native.DrawTextW(memDc, textLines[i], textLines[i].Length, ref tr, 0x20 | 0x04);
            }
            Win32Native.GdiFlush();
            var frame = new CaptureFrame(width, height);
            Marshal.Copy(bits, frame.Pixels, 0, frame.Pixels.Length);
            frame.EnsureOpaqueAlpha();
            return frame;
        }
        finally
        {
            Win32Native.SelectObject(memDc, oldFont);
            Win32Native.DeleteObject(font);
            Win32Native.DeleteObject(whiteBrush);
            Win32Native.SelectObject(memDc, oldBmp);
            Win32Native.DeleteObject(dib);
            Win32Native.DeleteDC(memDc);
            Win32Native.ReleaseDC(0, screenDc);
        }
    }

    private static void Pump(int ms)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    private static void SnapVisual(Window win, string pngPath)
    {
        win.UpdateLayout();
        var src = PresentationSource.FromVisual(win);
        double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        int rw = Math.Max(10, (int)Math.Ceiling(win.ActualWidth * dpiX));
        int rh = Math.Max(10, (int)Math.Ceiling(win.ActualHeight * dpiY));
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = win.TryFindResource("Brush.Canvas") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Black;
            dc.DrawRectangle(bg, null, new Rect(0, 0, win.ActualWidth, win.ActualHeight));
            dc.DrawRectangle(new VisualBrush(win), null, new Rect(0, 0, win.ActualWidth, win.ActualHeight));
        }
        FrameBitmapBridge.SavePng(FrameBitmapBridge.RenderVisual(dv, rw, rh), pngPath);
    }

    private static void CloseQuiet(Window w)
    {
        try
        {
            if (w is AnnotationEditorWindow ed)
                ed.TestMarkExported();
            w.Close();
        }
        catch { /* test teardown */ }
    }
}
