using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Snapline
{
    internal static class CaptureTests
    {
        private static byte[] Pixels(BitmapSource source)
        {
            var image = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[image.PixelWidth * image.PixelHeight * 4]; image.CopyPixels(pixels, image.PixelWidth * 4, 0); return pixels;
        }
        private static System.Collections.Generic.IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T) yield return (T)root;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
        }
        internal static void Run(string root, string artifacts, Action<bool, string> check)
        {
            VerifyClipboardRetry(check);
            VerifyMaskUpdates(check);
            BitmapSource original = App.DemoImage(0);
            var canvas = new InkCanvas { Width = original.PixelWidth, Height = original.PixelHeight, Background = new ImageBrush(original) { Stretch = Stretch.Fill } };
            var tools = new AnnotationTools(canvas, original);
            byte[] baseline = Pixels(Preview.RenderAnnotation(canvas));
            foreach (AnnotationTool tool in new[] { AnnotationTool.Rectangle, AnnotationTool.Ellipse, AnnotationTool.Line, AnnotationTool.Arrow })
            {
                tools.AddMark(tool, new Point(50, 50), new Point(200, 140));
                check(!Pixels(Preview.RenderAnnotation(canvas)).SequenceEqual(baseline), "annotation renders " + tool + " in original pixels");
                tools.Undo(); check(Pixels(Preview.RenderAnnotation(canvas)).SequenceEqual(baseline), "undo removes " + tool + " completely");
                tools.Redo(); check(tools.HasAnnotations, "redo restores " + tool); tools.Undo();
            }
            tools.AddMark(AnnotationTool.Rectangle, new Point(10, 10), new Point(130, 60), true);
            var square = (System.Windows.Shapes.Path)canvas.Children[0];
            check(square.Data.Bounds.Width == square.Data.Bounds.Height, "Shift constrains rectangle to square"); tools.Undo();
            tools.AddText(new Point(30, 80), "中文标注\n第二行");
            check(canvas.Children.OfType<TextBlock>().Single().Text.Contains("第二行") && !Pixels(Preview.RenderAnnotation(canvas)).SequenceEqual(baseline), "Chinese multiline text commits and renders");
            tools.Undo(); check(!tools.HasAnnotations, "undo text uses shared annotation history");
            tools.AddText(new Point(20, 30), "   "); check(!tools.HasAnnotations, "empty text creates no annotation");
            tools.AddMark(AnnotationTool.Rectangle, new Point(50, 50), new Point(200, 140));
            tools.Undo(); tools.AddMark(AnnotationTool.Arrow, new Point(50, 50), new Point(200, 140)); tools.Redo();
            check(canvas.Children.Count == 1, "new edit after undo discards redo branch"); tools.Undo();
            // A high frequency pattern makes pixelation measurable rather than relying on a flat demo background.
            byte[] pattern = new byte[96 * 96 * 4];
            for (int y = 0; y < 96; y++) for (int x = 0; x < 96; x++)
            { int offset = (y * 96 + x) * 4; pattern[offset] = (byte)(x * 2); pattern[offset + 1] = (byte)(y * 2); pattern[offset + 2] = (byte)((x + y) % 2 * 255); pattern[offset + 3] = 255; }
            var sample = BitmapSource.Create(96, 96, 96, 96, PixelFormats.Bgra32, null, pattern, 384); sample.Freeze();
            var mosaicCanvas = new InkCanvas { Width = 96, Height = 96, Background = new ImageBrush(sample) };
            var mosaic = new AnnotationTools(mosaicCanvas, sample);
            byte[] mosaicBefore = Pixels(Preview.RenderAnnotation(mosaicCanvas));
            mosaicCanvas.LayoutTransform = new ScaleTransform(2, 2);
            mosaic.AddMark(AnnotationTool.Mosaic, new Point(12, 12), new Point(72, 72));
            mosaicCanvas.LayoutTransform = Transform.Identity;
            byte[] mosaicAfter = Pixels(Preview.RenderAnnotation(mosaicCanvas));
            check(!mosaicAfter.SequenceEqual(mosaicBefore) && mosaicAfter.Take(96 * 12 * 4).SequenceEqual(mosaicBefore.Take(96 * 12 * 4)), "mosaic pixelates only its region even when preview was zoomed");
            mosaic.Undo(); check(Pixels(Preview.RenderAnnotation(mosaicCanvas)).SequenceEqual(mosaicBefore), "mosaic undo restores every original pixel");
            mosaic.Redo(); check(!Pixels(Preview.RenderAnnotation(mosaicCanvas)).SequenceEqual(mosaicBefore), "mosaic redo restores redaction");
            mosaic.AddText(new Point(0, 0), "中文");
            mosaic.AddMark(AnnotationTool.Line, new Point(4, 32), new Point(88, 32));
            mosaicCanvas.Strokes.Add(new System.Windows.Ink.Stroke(new StylusPointCollection(new[] { new StylusPoint(6, 18), new StylusPoint(75, 57) })));
            var region = new Int32Rect(9, 6, 59, 70);
            var reference = new CroppedBitmap(Preview.RenderAnnotation(mosaicCanvas), region);
            check(Pixels(Preview.RenderAnnotation(mosaicCanvas, region)).SequenceEqual(Pixels(reference)),
                "mosaic region matches the full composite including earlier text, shapes, ink and mosaic");
            var positioned = new Canvas { Width = 320, Height = 240 };
            positioned.Children.Add(mosaicCanvas); Canvas.SetLeft(mosaicCanvas, 70); Canvas.SetTop(mosaicCanvas, 40);
            positioned.Measure(new Size(320, 240)); positioned.Arrange(new Rect(0, 0, 320, 240)); positioned.UpdateLayout();
            mosaic.AddMark(AnnotationTool.Mosaic, new Point(20, 20), new Point(60, 60));
            Vector layoutOffset = VisualTreeHelper.GetOffset(mosaicCanvas);
            check(layoutOffset.X == 70 && layoutOffset.Y == 40, "mosaic rendering restores the live selection offset in its parent canvas");
            Preview.RenderAnnotation(mosaicCanvas); layoutOffset = VisualTreeHelper.GetOffset(mosaicCanvas);
            check(layoutOffset.X == 70 && layoutOffset.Y == 40, "saving annotation leaves live canvas position unchanged");
            var previewPixels = new byte[320 * 240 * 4];
            for (int y = 0; y < 240; y++) for (int x = 0; x < 320; x++)
            {
                int offset = (y * 320 + x) * 4;
                previewPixels[offset] = (byte)x; previewPixels[offset + 1] = (byte)y;
                previewPixels[offset + 2] = 160; previewPixels[offset + 3] = 255;
            }
            var previewSource = BitmapSource.Create(320, 240, 192, 144, PixelFormats.Bgra32, null, previewPixels, 320 * 4);
            var previewScreen = new ScreenCapture { Image = previewSource, Bounds = new System.Drawing.Rectangle(-320, -240, 320, 240) };
            previewScreen.Windows.Add(new CaptureTarget(IntPtr.Zero, new Rect(90, 80, 120, 100)));
            var previewCapture = new CaptureWindow(previewScreen, delegate { return Task.FromResult(true); });
            try
            {
                previewCapture.Lens.Visibility = Visibility.Collapsed;
                Func<BitmapSource> renderPreview = delegate
                {
                    var surface = (FrameworkElement)previewCapture.Content;
                    surface.Measure(new Size(320, 240)); surface.Arrange(new Rect(0, 0, 320, 240)); surface.UpdateLayout();
                    var image = new RenderTargetBitmap(320, 240, 96, 96, PixelFormats.Pbgra32); image.Render(surface); return image;
                };
                previewCapture.UpdateHover(new Point(120, 110));
                var previewRender = renderPreview(); var shownPixels = Pixels(previewRender);
                int inside = (110 * 320 + 120) * 4, outside = (170 * 320 + 40) * 4;
                check(shownPixels[inside] == 120 && shownPixels[inside + 1] == 110 && shownPixels[inside + 2] == 160,
                    "revealed capture preview preserves exact source pixels with non-square bitmap DPI");
                check(shownPixels[outside] == 20 && shownPixels[outside + 1] == 83 && shownPixels[outside + 2] == 78 && shownPixels[outside + 3] == 255,
                    "capture mask stays opaque over the desktop and preserves the dimming strength");
                File.WriteAllBytes(Path.Combine(artifacts, "capture-preview-mask.png"), Store.Encode(previewRender));
                Func<int, int, int> red = (x, y) => shownPixels[(y * 320 + x) * 4 + 2];
                check(red(127, 127) == 160 && red(128, 128) == 160 && red(127, 200) == 78 && red(128, 200) == 78
                    && red(270, 127) == 78 && red(270, 128) == 78,
                    "mask tiles meet without seams inside and outside the selection");
                previewCapture.UpdateHover(new Point(300, 200)); shownPixels = Pixels(renderPreview());
                check(shownPixels[outside + 2] == 160, "full-screen selection removes fully covered mask tiles");
                previewScreen.Windows.Clear(); previewScreen.Windows.Add(new CaptureTarget(IntPtr.Zero, new Rect(160, 100, 100, 100)));
                previewCapture.UpdateHover(new Point(180, 120)); shownPixels = Pixels(renderPreview());
                check(shownPixels[inside] == 59 && shownPixels[inside + 1] == 54 && shownPixels[inside + 2] == 78,
                    "moving the revealed capture region restores the mask over the old area");
            }
            finally { previewCapture.Close(); }
            var clipped = ScreenCapture.PixelRect(new Rect(-8.5, 20.2, 100, 1000), 640, 400);
            check(clipped.X == 0 && clipped.Y == 20 && clipped.Width == 92 && clipped.Height == 380, "physical-pixel crop rounds outward and clips desktop boundaries");
            check(ScreenCapture.PixelRect(Rect.Empty, 640, 400).Width == 0, "empty selection produces no crop");
            var screen = new ScreenCapture { Image = original, Bounds = new System.Drawing.Rectangle(-640, -100, 640, 400) };
            int completions = 0;
            var capture = new CaptureWindow(screen, delegate { completions++; return Task.FromResult(true); });
            try
            {
                capture.SetSelection(new Rect(15.5, 25.5, 300, 200));
                var image = capture.RenderSelection();
                var expected = new CroppedBitmap(original, new Int32Rect(15, 25, 301, 201));
                check(image.PixelWidth == 301 && image.PixelHeight == 201 && Pixels(image).SequenceEqual(Pixels(expected)), "capture crop preserves source pixels with negative desktop origin");
                capture.Annotations.AddMark(AnnotationTool.Arrow, new Point(20, 20), new Point(150, 100));
                var annotated = capture.RenderSelection();
                check(annotated.PixelWidth == 301 && !Pixels(annotated).SequenceEqual(Pixels(expected)), "capture exports annotations without dim mask border or toolbar");
                File.WriteAllBytes(Path.Combine(artifacts, "capture-annotation.png"), Store.Encode(annotated));
                var editor = capture.Annotations;
                editor.Undo();
                capture.SetSelection(new Rect(68, 78, 301, 201));
                editor.Redo();
                var moved = capture.RenderSelection();
                check(ReferenceEquals(editor, capture.Annotations) && !editor.HasAnnotations && !(moved is CroppedBitmap)
                    && Pixels(moved).SequenceEqual(Pixels(new CroppedBitmap(original, new Int32Rect(68, 78, 301, 201)))),
                    "moving an unmarked selection resets redo and exports only the new pixels without retaining the desktop");
                capture.SetSelection(new Rect(30, 55, 240, 160));
                editor.AddMark(AnnotationTool.Line, new Point(8, 8), new Point(100, 8));
                var resized = capture.RenderSelection();
                check(resized.PixelWidth == 240 && resized.PixelHeight == 160 && Pixels(resized).Skip(240 * 4 * 25).SequenceEqual(
                    Pixels(new CroppedBitmap(original, new Int32Rect(30, 80, 240, 135)))),
                    "resizing refreshes the export brush under new annotations");
                editor.Undo();
                capture.SetSelection(new Rect(0, 0, original.PixelWidth, original.PixelHeight));
                check(ReferenceEquals(original, capture.RenderSelection()), "clean full-screen capture reuses the frozen source");
                check(completions == 0, "selection and annotation do not save or change clipboard before completion");
            }
            finally { capture.Close(); }
            VerifyCaptureCommands(root, artifacts, original, check);
            VerifyReplayInput(root, artifacts, original, check);
            VerifyCompactToolbar(original, artifacts, check);
            VerifyImageText(check);
            var settings = new Store(Path.Combine(root, "capture-settings"), false);
            settings.Settings.CaptureHotkey = "Ctrl+Alt+A"; settings.SaveSettings();
            check(new Store(settings.Root, false).Settings.CaptureHotkey == "Ctrl+Alt+A", "custom capture shortcut persists independently of collection settings");
            var probe = new Window { Width = 64, Height = 64, ShowActivated = false, ShowInTaskbar = false };
            new WindowInteropHelper(probe).EnsureHandle();
            try
            {
                int fired = 0;
                using (var hotkey = new CaptureHotkey(probe, delegate { fired++; }))
                {
                    // These uncommon combinations avoid reserving the user's F1 or app shortcuts in tests.
                    check(hotkey.Register("Ctrl+Alt+Shift+F23"), "native capture shortcut registers on an isolated window");
                    IntPtr handle = new WindowInteropHelper(probe).Handle;
                    Native.SendMessage(handle, 0x0312, new IntPtr(2), IntPtr.Zero);
                    check(fired == 1, "WM_HOTKEY routes to capture callback");
                    bool conflict = Native.RegisterHotKey(handle, 8, 0x4007, 0x87); // Ctrl+Alt+Shift+F24
                    try
                    {
                        check(conflict && !hotkey.Register("Ctrl+Alt+Shift+F24") && hotkey.Registered && hotkey.Gesture == "Ctrl+Alt+Shift+F23", "occupied replacement preserves original capture shortcut");
                    }
                    finally { if (conflict) Native.UnregisterHotKey(handle, 8); }
                    check(!hotkey.Register("A") && hotkey.Registered, "invalid bare-letter shortcut cannot replace working binding");
                    check(hotkey.Register("Ctrl+Alt+Shift+F24"), "shortcut can change after conflict is released");
                    Native.SendMessage(handle, 0x0312, new IntPtr(2), IntPtr.Zero);
                    check(fired == 1, "stale shortcut id is ignored after replacement");
                    Native.SendMessage(handle, 0x0312, new IntPtr(3), IntPtr.Zero);
                    check(fired == 2, "replacement shortcut routes new native id");
                }
                check(Native.RegisterHotKey(new WindowInteropHelper(probe).Handle, 9, 0x4007, 0x87), "disposing capture shortcut releases native registration");
                Native.UnregisterHotKey(new WindowInteropHelper(probe).Handle, 9);
            }
            finally { probe.Close(); }
            using (var source = CaptureHotkey.CreateMessageSource())
            {
                int fired = 0;
                int updates = 0;
                bool listening = source.ListenForClipboard(delegate { updates++; });
                Native.SendMessage(source.Handle, 0x031D, IntPtr.Zero, IntPtr.Zero);
                check(listening && updates == 1, "resident window routes clipboard updates without reading or replacing clipboard contents");
                using (var hotkey = new CaptureHotkey(source, delegate { fired++; }))
                {
                    bool registered = hotkey.Register("Ctrl+Alt+Shift+F23");
                    Native.SendMessage(source.Handle, 0x0312, new IntPtr(2), IntPtr.Zero);
                    check(registered && fired == 1, "native hotkey works before creating any shelf window");
                }
            }
        }
        private static void VerifyMaskUpdates(Action<bool, string> check)
        {
            const int width = 207, height = 151;
            var mask = new CaptureMask(width, height);
            mask.Measure(new Size(width, height)); mask.Arrange(new Rect(0, 0, width, height));
            var pixels = new byte[width * height * 4];
            foreach (Rect rect in new[] { new Rect(10, 8, 180, 130), new Rect(11, 8, 180, 130), new Rect(64, 64, 64, 64),
                new Rect(128, 0, 79, 64), new Rect(32, 35, 0, 4), new Rect(0, 0, width, height), Rect.Empty })
            {
                mask.Reveal(rect);
                var render = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                render.Render(mask); render.CopyPixels(pixels, width * 4, 0);
                for (int y = 0; y < height; ++y)
                    for (int x = 0; x < width; ++x)
                        if (pixels[(y * width + x) * 4 + 3] != (rect.Contains(x + .5, y + .5) ? 0 : 130))
                            throw new InvalidOperationException("mask mismatch at " + x + "," + y + " for " + rect);
            }
            check(true, "mask pixel coverage after one-pixel moves, resize, touching edges, disjoint, empty and full selections");
        }
        private static void VerifyClipboardRetry(Action<bool, string> check)
        {
            const int cannotOpenClipboard = unchecked((int)0x800401D0);
            int attempts = 0;
            Task<bool> recovered = ClipboardImages.TryCopyAsync(delegate
            {
                if (++attempts < 3) throw new COMException("simulated busy clipboard", cannotOpenClipboard);
            });
            CollectionTests.Wait(recovered);
            check(recovered.Result && attempts == 3, "capture copy succeeds after the clipboard becomes available");

            attempts = 0;
            Task<bool> exhausted = ClipboardImages.TryCopyAsync(delegate
            {
                attempts++;
                throw new COMException("simulated busy clipboard", cannotOpenClipboard);
            });
            CollectionTests.Wait(exhausted);
            check(!exhausted.Result && attempts == 3, "capture copy reports failure after two clipboard retries");

            attempts = 0;
            Task<bool> failed = ClipboardImages.TryCopyAsync(delegate
            {
                attempts++;
                throw new UnauthorizedAccessException();
            });
            CollectionTests.Wait(failed);
            check(!failed.Result && attempts == 1, "capture copy reports clipboard access denial without retries");

            int publishes = 0, flushes = 0;
            var flushRecovered = ClipboardImages.TryCopyAsync(delegate { publishes++; }, delegate
            {
                if (++flushes < 3) throw new COMException("simulated busy clipboard after publishing", cannotOpenClipboard);
            });
            CollectionTests.Wait(flushRecovered);
            check(flushRecovered.Result && publishes == 1 && flushes == 3,
                "capture retries clipboard persistence without overwriting the published clipboard image");

            publishes = 0; flushes = 0;
            var pasteable = ClipboardImages.TryCopyAsync(delegate { publishes++; }, delegate
            {
                flushes++; throw new COMException("simulated busy clipboard after publishing", cannotOpenClipboard);
            });
            CollectionTests.Wait(pasteable);
            check(pasteable.Result && publishes == 1 && flushes == 3,
                "capture is reported as pasteable after publishing even if clipboard persistence remains busy");
        }
        private static void VerifyImageText(Action<bool, string> check)
        {
            Func<double, double, double, double, double[][]> box = (left, top, right, bottom) => new[] {
                new[] { left, top }, new[] { right, top }, new[] { right, bottom }, new[] { left, bottom }
            };
            var overlay = new ImageText(200, 100);
            overlay.SetLines(new[]
            {
                new RecognitionLine { Text = "截图 细节", Box = box(10, 10, 170, 30), Glyphs = new[]
                {
                    new RecognitionGlyph { Text = "截", Box = box(15, 10, 35, 30) },
                    new RecognitionGlyph { Text = "图", Box = box(40, 10, 66, 30) },
                    new RecognitionGlyph { Text = "细", Box = box(100, 10, 123, 30) },
                    new RecognitionGlyph { Text = "节", Box = box(125, 10, 150, 30) }
                } },
                new RecognitionLine { Text = "ABC 012", Box = box(10, 45, 157, 65) }
            });
            bool started = overlay.BeginSelection(new Point(38, 20));
            overlay.ExtendSelection(new Point(124, 20));
            check(started && overlay.SelectedText() == "图 细", "OCR selects only the glyphs dragged across on the screenshot, including spaces");
            string copied = null;
            CollectionTests.Wait(overlay.CopySelectionAsync(value => copied = value));
            check(copied == "图 细", "the OCR copy action publishes the dragged text rather than the complete recognition result");
            overlay.BeginSelection(new Point(73, 55));
            overlay.ExtendSelection(new Point(38, 20));
            check(overlay.SelectedText() == "图 细节" + Environment.NewLine + "ABC", "OCR reverse selection across lines retains their reading order");
            overlay.BeginSelection(new Point(10, 55));
            overlay.ExtendSelection(new Point(190, 55));
            check(overlay.SelectedText() == "ABC 012", "dragging past a short OCR line clips to its end rather than the longer line above");
            overlay.SelectAll();
            check(overlay.SelectedText() == "截图 细节" + Environment.NewLine + "ABC 012", "OCR select all includes every recognized line");
            check(!overlay.BeginSelection(new Point(171, 100)) && overlay.SelectedText() == "", "clicking a blank part of the screenshot clears its OCR selection");
        }

        internal static async Task VerifyBundledOcr()
        {
            var engine = Recognition.Find();
            if (engine == null) throw new InvalidOperationException("文字识别版缺少内置组件。");
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 620, 240));
                var text = new FormattedText("Snapline Capture", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Arial"), 46, Brushes.Black, 1.0);
                drawing.DrawText(text, new Point(32, 40));
            }
            var image = new RenderTargetBitmap(620, 240, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            image.Freeze();
            var lines = await engine.ReadAsync(image, System.Threading.CancellationToken.None);
            if (!lines.Any(line => string.Equals(line.Text.Replace(" ", ""), "SnaplineCapture", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("内置组件识别测试图片的结果为 [" + string.Join(" | ", lines.Select(line => line.Text)) + "]。");
        }

        private static void VerifyCaptureCommands(string root, string artifacts, BitmapSource original, Action<bool, string> check)
        {
            var bounds = new System.Drawing.Rectangle(0, 0, 640, 400);
            var screen = new ScreenCapture { Bounds = bounds, Image = original };
            var window = new Rect(20, 20, 590, 240);
            screen.Windows.Add(new CaptureTarget(new IntPtr(1), window));
            var history = new CaptureHistory();
            var capture = new CaptureWindow(screen, delegate { return Task.FromResult(true); }, history: history);
            var leaf = new Rect(310, 110, 120, 45);
            int lookups = 0;
            capture.LookupControls = delegate
            {
                System.Threading.Interlocked.Increment(ref lookups);
                return new System.Collections.Generic.List<Rect> { leaf, window };
            };
            var surface = (Canvas)capture.Content;
            try
            {
                var p = new Point(350, 130);
                capture.UpdateLens(p); capture.UpdateHover(p);
                WaitForHover(delegate { return capture.Hover == leaf; });
                check(capture.Hover == leaf, "control detection starts enabled");
                capture.CaptureCommand(Key.Tab, ModifierKeys.None, false);
                capture.UpdateHover(new Point(356, 130));
                CollectionTests.Wait(Task.Delay(60));
                check(capture.Hover == window && lookups == 1, "Tab selects whole windows and stops control lookups");
                capture.CaptureCommand(Key.Tab, ModifierKeys.None, false);
                WaitForHover(delegate { return capture.Hover == leaf; });
                check(capture.Hover == leaf && lookups == 2, "Tab immediately resumes element lookup at the same point");
                surface.Measure(new Size(640, 400)); surface.Arrange(new Rect(0, 0, 640, 400)); surface.UpdateLayout();
                var help = surface.Children.OfType<Border>().Single(b => Equals(b.Tag, "shortcut-help") && b.Visibility == Visibility.Visible);
                check(help.Opacity == 1 && help.TransformToAncestor(surface).Transform(new Point(0, help.ActualHeight)) == new Point(0, 400) &&
                    ShortcutRows(help) == 6 && Descendants<Button>(help).Count() == 3,
                    "six shortcut rows include clickable history and cursor commands in the lower left corner");
                var render = new RenderTargetBitmap(640, 400, 96, 96, PixelFormats.Pbgra32); render.Render(surface);
                File.WriteAllBytes(Path.Combine(artifacts, "capture-shortcuts.png"), Store.Encode(render));
                capture.UpdateLens(new Point(10, 390));
                check(help.Opacity == 0 && !help.IsHitTestVisible, "the non-button area gets out of the pointer's way");
                capture.UpdateLens(new Point(170, 375));
                check(help.Opacity == 1 && help.IsHitTestVisible, "the actions remain visible under the mouse");
                capture.UpdateLens(p);
                capture.CaptureCommand(Key.R, ModifierKeys.None, false);
                check(capture.Selection.IsEmpty, "empty history cannot create a selection");
                var all = new Rect(0, 0, 4480, 1440); var monitor = new Rect(1920, 0, 2560, 1440);
                check(CaptureWindow.SelectScreen(monitor, all, Rect.Empty) == monitor &&
                    CaptureWindow.SelectScreen(monitor, all, monitor) == all && CaptureWindow.SelectScreen(monitor, all, all) == monitor,
                    "Ctrl+A alternates between the pointer monitor and all monitors");
                capture.CaptureCommand(Key.A, ModifierKeys.Control, false);
                check(capture.Selection == new Rect(0, 0, 640, 400) && ReferenceEquals(original, capture.RenderSelection()),
                    "Ctrl+A exports only original screen pixels without the shortcut overlay");

                var first = new Rect(20, 20, 80, 40);
                var second = new Rect(160, 110, 80, 40);
                var previous = new CroppedBitmap(original, new Int32Rect(10, 10, 80, 40)); previous.Freeze();
                var store = new Store(Path.Combine(root, "command-history"), false);
                capture.SetSelection(first);
                CollectionTests.Wait(store.AddAsync(delegate { return previous; }, stored: capture.Remember));
                capture.SetSelection(second);
                CollectionTests.Wait(store.AddAsync(delegate { return previous; }, stored: capture.Remember));
                CollectionTests.Wait(store.StopAsync());
                check(history.Count == 2 && store.Items.Count == 1, "successful duplicate captures keep both areas while sharing one PNG");
                capture.CaptureCommand(Key.R, ModifierKeys.None, false);
                check(capture.Selection == second, "R restores the latest capture rectangle");
                capture.CaptureCommand(Key.R, ModifierKeys.None, false);
                check(capture.Selection == first, "R cycles older capture areas");
                capture.CaptureCommand(Key.R, ModifierKeys.Shift, false);
                check(capture.Selection == second, "Shift+R cycles toward newer areas");
                capture.SetSelection(leaf);
                capture.CaptureCommand(Key.OemComma, ModifierKeys.None, false);
                WaitForHover(delegate { return capture.Selection == second; });
                check(capture.Selection == second && Pixels(capture.RenderSelection()).SequenceEqual(Pixels(previous)),
                    "comma loads the exported image, not today's pixels inside the old rectangle");
                capture.CaptureCommand(Key.OemComma, ModifierKeys.None, false);
                WaitForHover(delegate { return capture.Selection == first; });
                check(capture.Selection == first, "comma steps backward in screenshot history");
                capture.CaptureCommand(Key.OemPeriod, ModifierKeys.None, false);
                WaitForHover(delegate { return capture.Selection == second; });
                check(capture.Selection == second, "period steps forward in screenshot history");
                capture.CaptureCommand(Key.OemPeriod, ModifierKeys.None, false);
                check(capture.Selection == leaf, "period restores the live selection after the newest record");

                screen.CursorPatch = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgr32, null, new byte[] { 10, 20, 30, 0, 40, 50, 60, 0 }, 8);
                screen.CursorPatch.Freeze(); screen.CursorBounds = new Int32Rect(309, 110, 2, 1);
                var clean = Pixels(capture.RenderSelection());
                capture.CaptureCommand(Key.Oem3, ModifierKeys.None, false);
                var shown = Pixels(capture.RenderSelection());
                check(shown.Take(4).SequenceEqual(new byte[] { 40, 50, 60, 255 }) && shown.Skip(4).SequenceEqual(clean.Skip(4)),
                    "backtick composites only the clipped cursor patch at its captured location");
                capture.CaptureCommand(Key.D1, ModifierKeys.Shift, false);
                check(Pixels(capture.RenderSelection()).SequenceEqual(clean), "exclamation restores exact cursor-free pixels");
                capture.Annotations.AddMark(AnnotationTool.Rectangle, new Point(5, 5), new Point(30, 30));
                capture.CaptureCommand(Key.R, ModifierKeys.None, false);
                capture.CaptureCommand(Key.A, ModifierKeys.Control, false);
                check(capture.Selection == leaf && capture.Annotations.HasAnnotations, "history and full-screen keys protect unfinished annotations");
            }
            finally { capture.Close(); }
        }

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        private static extern bool PostKey(IntPtr target, uint message, IntPtr key, IntPtr state);

        private static int ShortcutRows(Border help)
        {
            return ((StackPanel)help.Child).Children.OfType<StackPanel>()
                .Where(group => group.Visibility == Visibility.Visible).Sum(group => group.Children.Count);
        }

        private static void VerifyReplayInput(string root, string artifacts, BitmapSource original, Action<bool, string> check)
        {
            string path = Path.Combine(root, "replay-input");
            var seed = new Store(path, false);
            var large = new TransformedBitmap(original, new ScaleTransform(2, 2)); large.Freeze();
            seed.Add(large);
            var small = new CroppedBitmap(original, new Int32Rect(35, 40, 160, 100)); small.Freeze();
            seed.Add(small);
            File.SetLastWriteTimeUtc(seed.Items[1].Path, DateTime.UtcNow.AddMinutes(-5));
            var store = new Store(path, deferHistory: true);
            var screen = new ScreenCapture { Bounds = new System.Drawing.Rectangle(90, 80, 640, 400), Image = original,
                CursorBounds = new Int32Rect(221, 100, 12, 20) };
            screen.CursorPatch = BitmapSource.Create(12, 20, 96, 96, PixelFormats.Bgr32, null, new byte[12 * 20 * 4], 12 * 4);
            screen.CursorPatch.Freeze();
            var capture = new CaptureWindow(screen, delegate { return Task.FromResult(true); }, history: new CaptureHistory(store));
            capture.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler(delegate(object sender, MouseEventArgs e) { e.Handled = true; }));
            var surface = (Canvas)capture.Content;
            try
            {
                capture.Show(); capture.UpdateLayout(); CollectionTests.Wait(Task.Delay(100));
                var handle = new WindowInteropHelper(capture).Handle;
                // Send only to the isolated overlay. Exercise WPF input routing, never global input.
                Action<int> press = vk =>
                {
                    if (!PostKey(handle, 0x100, (IntPtr)vk, (IntPtr)1) || !PostKey(handle, 0x101, (IntPtr)vk, (IntPtr)(-1073741823)))
                        throw new InvalidOperationException("无法向隔离测试窗口发送按键。");
                    CollectionTests.Wait(Task.Delay(40));
                };
                Action<string> snapshot = name =>
                {
                    capture.UpdateLayout();
                    var bitmap = new RenderTargetBitmap(640, 400, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(surface);
                    File.WriteAllBytes(Path.Combine(artifacts, name + ".png"), Store.Encode(bitmap));
                };
                capture.UpdateLens(new Point(310, 150));
                var help = surface.Children.OfType<Border>().Single(b => Equals(b.Tag, "shortcut-help") && b.Visibility == Visibility.Visible);
                var toggle = Descendants<Button>(help).Single(b => Equals(b.Content, "显示捕获的鼠标指针"));
                var older = Descendants<Button>(help).Single(b => Equals(b.Content, "上一张"));
                var newer = Descendants<Button>(help).Single(b => Equals(b.Content, "下一张"));
                Func<Button, bool> reachable = button =>
                {
                    capture.UpdateLayout();
                    var center = button.TransformToAncestor(surface).Transform(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                    capture.UpdateLens(center);
                    capture.UpdateLayout();
                    var target = surface.InputHitTest(center) as DependencyObject;
                    return help.IsVisible && help.Opacity == 1 && target != null && (target == button || button.IsAncestorOf(target));
                };
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(Equals(toggle.Content, "隐藏捕获的鼠标指针") && store.Items.Count == 0, "mouse toggle enables the frozen pointer without scanning history");
                snapshot("capture-pointer-on");
                press(0xc0);
                check(Equals(toggle.Content, "显示捕获的鼠标指针"), "native key for backtick toggles the same cursor state as the button");
                var area = new Rect(190, 70, 220, 140);
                capture.SetSelection(area);
                var baseline = Pixels(capture.RenderSelection());
                check(ShortcutRows(help) == 2 && reachable(older) && reachable(newer) && reachable(toggle),
                    "selected actions stay clickable on a small screen without overlapping the toolbar");
                snapshot("capture-selected-compact");
                toggle.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseDownEvent });
                check(capture.Selection == area && !surface.IsMouseCaptured, "pressing a shortcut button never starts a new selection drag");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(Equals(toggle.Content, "隐藏捕获的鼠标指针") && capture.Selection == area && !Pixels(capture.RenderSelection()).SequenceEqual(baseline),
                    "selected actions toggle the frozen cursor in exported pixels without changing the selection");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(Pixels(capture.RenderSelection()).SequenceEqual(baseline), "selected cursor button restores the original pixels");
                press(0xc0);
                byte[] shown = Pixels(capture.RenderSelection());
                int start = (30 * 220 + 31) * 4;
                check(!shown.SequenceEqual(baseline) && shown[start] == 0 && shown[start + 1] == 0 && shown[start + 2] == 0,
                    "native key inserts the frozen pointer into an already selected capture");
                press(0xc0);
                check(Pixels(capture.RenderSelection()).SequenceEqual(baseline), "native key restores a pixel-identical export without cursor, ring or feedback");
                press(0xbc);
                WaitForHover(delegate { return capture.Selection != area; });
                check(capture.Selection.Width == 160 && Pixels(capture.RenderSelection()).SequenceEqual(Pixels(small)) &&
                    store.Items.Count == 2 && store.Items.All(s => s.Image == null), "native key replays a saved PNG across restarts without decoding shelf thumbnails");
                snapshot("capture-replay");
                press(0xbc);
                WaitForHover(delegate { return capture.Selection.Width != 160; });
                check(capture.Selection.Width < large.PixelWidth && Pixels(capture.RenderSelection()).SequenceEqual(Pixels(large)),
                    "visible overlay history fits a large image but exports every original pixel");
                press(0xbe);
                WaitForHover(delegate { return capture.Selection.Width == 160; });
                check(capture.Selection.Width == 160, "native key for period navigates to the newer capture");
                var back = Descendants<Button>(surface).Single(b => Equals(b.Content, "返回截屏"));
                back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(capture.Selection == area && Pixels(capture.RenderSelection()).SequenceEqual(baseline),
                    "return button restores the live selection and its original pixels");
                check(reachable(older), "selected actions return with the live capture");
                older.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitForHover(delegate { return capture.Selection.Width == 160; });
                check(capture.Selection.Width == 160 && !help.IsVisible && back.IsVisible &&
                    Pixels(capture.RenderSelection()).SequenceEqual(Pixels(small)), "selected history button opens the original PNG with replay navigation");
                press(0x1b);
                check(capture.Selection == area && reachable(toggle), "Esc restores both selection and selected cursor button");
                capture.SetSelection(new Rect(0, 0, 640, 400));
                check(ShortcutRows(help) == 2 && reachable(older) && reachable(newer) && reachable(toggle) &&
                    Pixels(capture.RenderSelection()).SequenceEqual(Pixels(original)), "full-screen selection keeps both action rows clickable but outside the export");
                snapshot("capture-selected-full");
            }
            finally { capture.Close(); CollectionTests.Wait(store.StopAsync()); }
        }

        private static void WaitForHover(Func<bool> ready)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && clock.ElapsedMilliseconds < 3000) CollectionTests.Wait(Task.Delay(15));
        }

        private static void VerifyCompactToolbar(BitmapSource original, string artifacts, Action<bool, string> check)
        {
            foreach (int width in new[] { 1280, 320 })
            {
                var image = new TransformedBitmap(original, new ScaleTransform(width / (double)original.PixelWidth, 800.0 / original.PixelHeight)); image.Freeze();
                var screen = new ScreenCapture { Image = image, Bounds = new System.Drawing.Rectangle(0, 0, width, 800) };
                var capture = new CaptureWindow(screen, delegate { return Task.FromResult(true); }, delegate { }, delegate { });
                try
                {
                    capture.SetSelection(new Rect(width == 1280 ? 250 : 40, 180, width == 1280 ? 760 : 200, 200));
                    var surface = (Canvas)capture.Content;
                    surface.Measure(new Size(width, 800)); surface.Arrange(new Rect(0, 0, width, 800)); surface.UpdateLayout();
                    var toolbar = surface.Children.OfType<Border>().Single(border => Equals(border.Tag, "capture-toolbar"));
                    var buttons = Descendants<Button>(toolbar).Where(button => button.Visibility == Visibility.Visible).ToArray();
                    string[] expected = { "shapes", "arrows", "marker", "hand", "pen", "rectangle", "ellipse", "line", "arrow", "text", "mosaic", "eraser", "undo", "redo", "color", "width", "picker", "reselect", "save", "pin", "close", "check" };
                    if (Recognition.Included) expected = expected.Concat(new[] { "ocr" }).ToArray();
                    check(buttons.Length == expected.Length && expected.All(tag => buttons.Count(button => Equals(button.Tag, tag)) == 1)
                        && buttons.All(button => button.Content is System.Windows.Shapes.Path && !string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(button))),
                        "compact capture toolbar retains every action as an accessible vector button at " + width);
                    var rows = (StackPanel)toolbar.Child;
                    var main = Descendants<Button>(rows.Children[0]).Where(b => b.Visibility == Visibility.Visible).ToArray();
                    string[] order = { "shapes", "arrows", "pen", "marker", "mosaic", "text", "eraser", "undo", "redo" };
                    if (Recognition.Included) order = order.Concat(new[] { "ocr" }).ToArray();
                    check(main.Select(b => (string)b.Tag).SequenceEqual(order.Concat(new[] { "close", "pin", "save", "check" })) &&
                        rows.Children[1].Visibility == Visibility.Collapsed, "capture main row uses grouped drawing tools followed by history and output actions");
                    Func<Button, bool> fits = button =>
                    {
                        Rect bounds = button.TransformToAncestor(toolbar).TransformBounds(new Rect(button.RenderSize));
                        return bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= toolbar.ActualWidth + .1 && bounds.Bottom <= toolbar.ActualHeight + .1 && bounds.Width >= 31 && bounds.Height >= 31;
                    };
                    check(main.All(fits), "compact capture buttons stay inside the toolbar with 32px hit areas at " + width);
                    if (width == 1280) check(toolbar.ActualHeight == 34 && toolbar.ActualWidth == (Recognition.Included ? 460 : 428), "desktop capture toolbar has a 34px single row with two dividers");
                    var render = new RenderTargetBitmap(width, 800, 96, 96, PixelFormats.Pbgra32); render.Render(surface);
                    Point location = toolbar.TransformToAncestor(surface).Transform(new Point());
                    check(location.X >= 0 && location.Y >= 0 && location.X + toolbar.ActualWidth <= width && location.Y + toolbar.ActualHeight <= 800,
                        "translated toolbar stays within the monitor at " + width);
                    var crop = new CroppedBitmap(render, new Int32Rect((int)location.X, (int)location.Y, (int)Math.Ceiling(toolbar.ActualWidth), (int)Math.Ceiling(toolbar.ActualHeight)));
                    File.WriteAllBytes(Path.Combine(artifacts, "capture-toolbar-" + width + ".png"), Store.Encode(crop));
                    var help = surface.Children.OfType<Border>().Single(b => Equals(b.Tag, "shortcut-help"));
                    var box = help.TransformToAncestor(surface).TransformBounds(new Rect(help.RenderSize));
                    // The synthetic desktop can extend past the runner's primary monitor.
                    var monitor = System.Windows.Forms.Screen.FromPoint(System.Drawing.Point.Empty).Bounds;
                    int right = Math.Min(width, monitor.Right), bottom = Math.Min(800, monitor.Bottom);
                    check(help.Opacity == 1 && ShortcutRows(help) == 8 && box.Left == 0 && Math.Abs(box.Bottom - bottom) < 1 &&
                        box.Right <= right + .1 && Descendants<Button>(help).Count() == 3,
                        "selected actions appear below the original six editing shortcuts at " + width);
                    if (width == 1280)
                    {
                        File.WriteAllBytes(Path.Combine(artifacts, "capture-selected.png"), Store.Encode(render));
                        var legend = new CroppedBitmap(render, new Int32Rect((int)box.Left, (int)box.Top, (int)box.Width, (int)box.Height));
                        File.WriteAllBytes(Path.Combine(artifacts, "capture-selected-actions.png"), Store.Encode(legend));
                        var originalArea = capture.Selection;
                        capture.SetSelection(new Rect(0, 600, 400, 200)); surface.UpdateLayout();
                        var moved = help.TransformToAncestor(surface).TransformBounds(new Rect(help.RenderSize));
                        check(help.Opacity == 1 && moved.Right == right && moved.Bottom == bottom && !moved.IntersectsWith(capture.Selection) &&
                            !moved.IntersectsWith(toolbar.TransformToAncestor(surface).TransformBounds(new Rect(toolbar.RenderSize))),
                            "a bottom-left selection moves the complete legend away from both the selection and toolbar");
                        capture.SetSelection(originalArea); surface.UpdateLayout();
                    }
                    Action<string> click = tag => buttons.Single(button => Equals(button.Tag, tag)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    click("shapes"); surface.UpdateLayout();
                    check(capture.Annotations.Tool == AnnotationTool.Rectangle && rows.Children[1].Visibility == Visibility.Visible &&
                        buttons.All(fits), "all expanded capture controls have 32px hit areas, including on narrow screens at " + width);
                    if (width == 1280)
                    {
                        render.Clear(); render.Render(surface);
                        var expanded = new CroppedBitmap(render, new Int32Rect((int)location.X, (int)location.Y, (int)toolbar.ActualWidth, (int)toolbar.ActualHeight));
                        File.WriteAllBytes(Path.Combine(artifacts, "capture-tools.png"), Store.Encode(expanded));
                    }
                    click("ellipse"); check(capture.Annotations.Tool == AnnotationTool.Ellipse, "shape options can switch to ellipse");
                    click("arrows"); check(capture.Annotations.Tool == AnnotationTool.Arrow, "arrow group starts with arrow");
                    click("line"); check(capture.Annotations.Tool == AnnotationTool.Line, "arrow options can switch to a plain line");
                    click("marker");
                    var ink = Descendants<InkCanvas>(surface).Single();
                    check(ink.DefaultDrawingAttributes.IsHighlighter && ink.DefaultDrawingAttributes.Height > 3 &&
                        ink.EditingMode == InkCanvasEditingMode.Ink, "marker uses a broad translucent ink stroke");
                    var start = new StylusPointCollection { new StylusPoint(15, 20), new StylusPoint(110, 20) };
                    byte[] clean = Pixels(capture.RenderSelection());
                    ink.Strokes.Add(new System.Windows.Ink.Stroke(start, ink.DefaultDrawingAttributes.Clone()));
                    var marked = Pixels(capture.RenderSelection());
                    int spot = (20 * (int)ink.Width + 70) * 4;
                    check(marked[spot] > 0 && marked[spot] < clean[spot] && marked[spot + 3] == 255,
                        "highlighted pixels retain the original background through the marker");
                    ink.Strokes.Clear();
                    click("pen");
                    check(!ink.DefaultDrawingAttributes.IsHighlighter && ink.DefaultDrawingAttributes.Height == 3 &&
                        ink.DefaultDrawingAttributes.Color == Colors.OrangeRed, "pen restores its own color and width after highlighting");
                    if (width == 1280)
                    {
                        capture.Show(); capture.UpdateLayout();
                        var colorButton = buttons.Single(button => Equals(button.Tag, "color"));
                        colorButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); CollectionTests.Wait(Task.Delay(60));
                        var swatches = PresentationSource.CurrentSources.OfType<HwndSource>().Where(source => source.RootVisual != null)
                            .Select(source => Descendants<Button>(source.RootVisual).Where(button => Equals(button.Tag, "color")).ToArray())
                            .Single(group => group.Length == 6);
                        swatches.Single(button => Equals(button.ToolTip, "标注颜色：蓝色")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        check(ink.DefaultDrawingAttributes.Color == Colors.DodgerBlue, "compact color popup preserves all six swatches and applies the selected color");
                        var widths = buttons.Single(button => Equals(button.Tag, "width"));
                        widths.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); CollectionTests.Wait(Task.Delay(30));
                        var menu = PresentationSource.CurrentSources.OfType<HwndSource>().Where(source => source.RootVisual != null)
                            .SelectMany(source => Descendants<ContextMenu>(source.RootVisual)).Single(context => context.Items.OfType<MenuItem>().Count() == 4);
                        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, 8.0)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); menu.IsOpen = false;
                        check(ink.DefaultDrawingAttributes.Width == 8 && menu.Items.OfType<MenuItem>().Select(item => (double)item.Tag).SequenceEqual(new[] { 2.0, 3, 5, 8 }),
                            "compact stroke-width button preserves every existing width option");
                        click("pen");
                        check(capture.Annotations.Tool == AnnotationTool.Hand && rows.Children[1].Visibility == Visibility.Collapsed, "clicking the active drawing tool again collapses options and restores selection mode");
                        capture.SetSelection(new Rect(180, 95, 550, 300)); capture.UpdateLayout();
                        check(!ink.IsVisible, "idle hand tool does not move a full transparent ink surface");
                        buttons.Single(button => Equals(button.Tag, "pen")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        capture.UpdateLayout();
                        var target = surface.InputHitTest(new Point(210, 110)) as DependencyObject;
                        check(ink.IsVisible && ink.TransformToAncestor(surface).Transform(new Point()) == new Point(180, 95)
                            && target != null && (target == ink || ink.IsAncestorOf(target)),
                            "selecting a pen makes the relocated canvas receive input over the new selection");
                    }
                }
                finally { capture.Close(); }
            }
        }
        internal static void VerifyDesktopPixels()
        {
            var fixture = new Window { Title = "Snapline 截图像素验证", Width = 160, Height = 160, Left = 200, Top = 200,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Topmost = true, ShowInTaskbar = false, ShowActivated = false };
            var bands = new Grid();
            bands.RowDefinitions.Add(new RowDefinition()); bands.RowDefinitions.Add(new RowDefinition());
            var upper = new Border { Background = new SolidColorBrush(Color.FromRgb(37, 128, 219)) };
            var lower = new Border { Background = new SolidColorBrush(Color.FromRgb(210, 64, 20)) };
            Grid.SetRow(lower, 1); bands.Children.Add(upper); bands.Children.Add(lower); fixture.Content = bands;
            try
            {
                fixture.Show(); fixture.UpdateLayout();
                CollectionTests.Wait(Task.Delay(250));
                Native.Rect bounds; Native.GetWindowRect(new WindowInteropHelper(fixture).Handle, out bounds);
                // Read only a small patch of this opaque synthetic test window.
                var patch = new System.Drawing.Rectangle(bounds.Left + 30, (bounds.Top + bounds.Bottom) / 2 - 8, 16, 16);
                var prepared = Task.Run(delegate { return ScreenCapture.CapturePixels(patch); });
                CollectionTests.Wait(prepared);
                var image = prepared.Result;
                byte[] pixels = Pixels(image);
                int lastRow = 15 * 16 * 4;
                if (!image.IsFrozen || image.PixelWidth != 16 || image.PixelHeight != 16
                    || pixels[0] != 219 || pixels[1] != 128 || pixels[2] != 37 || pixels[3] != 255
                    || pixels[lastRow] != 20 || pixels[lastRow + 1] != 64 || pixels[lastRow + 2] != 210 || pixels[lastRow + 3] != 255)
                    throw new InvalidOperationException("原生桌面截图的像素、透明度或物理尺寸不正确。");
            }
            finally { fixture.Close(); }
        }
    }
}
