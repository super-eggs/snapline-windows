using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Snapline
{
    internal sealed partial class CaptureWindow : Window
    {
        private ScreenCapture screen;
        private readonly Canvas stage;
        private readonly Canvas selectionLayer = new Canvas();
        private readonly CaptureMask mask;
        private Rect revealed = Rect.Empty;
        private readonly System.Windows.Shapes.Rectangle[] outline = new System.Windows.Shapes.Rectangle[4];
        private readonly Border toolbar;
        private readonly Button colorPickerButton;
        private readonly Button ocrButton, ocrCopyButton;
        private readonly TextBlock hint;
        private ImageText imageText;
        private string ocrNotice;
        private InkCanvas ink;
        private AnnotationTools annotations;
        private readonly WrapPanel annotationHost = new WrapPanel();
        private readonly WrapPanel annotationOptions = new WrapPanel();
        private readonly WrapPanel options = new WrapPanel { Visibility = Visibility.Collapsed };
        private readonly Func<BitmapSource, Task<bool>> saveAndCopy;
        private readonly Action<string> copyColor;
        private readonly Action<BitmapSource> pinImage;
        private readonly PixelLens lens = new PixelLens { Visibility = Visibility.Collapsed };
        private Point pointer;
        private bool pickingColor;
        private readonly DispatcherTimer hoverTimer = new DispatcherTimer(DispatcherPriority.Input);
        private readonly System.Diagnostics.Stopwatch hoverClock = new System.Diagnostics.Stopwatch();
        internal ControlLookup LookupControls = ControlDetector.Find;
        private CaptureTarget hoverTarget;
        private List<Rect> hoverCandidates = new List<Rect>();
        private Point hoverPoint, lookupPoint;
        private volatile int hoverVersion;
        private int hoverLevel, activeLookups;
        private bool hoverQueued, detecting, hoverComplete, closed;
        internal PixelLens Lens { get { return lens; } }
        internal Rect Hover { get { return hover; } }
        internal int HoverLevels { get { return hoverCandidates.Count; } }
        private Rect selection = Rect.Empty, hover = Rect.Empty, before;
        private Point origin;
        private bool dragging, selected, finishing;
        private int hit;
        private readonly System.Windows.Shapes.Rectangle[] handles = new System.Windows.Shapes.Rectangle[8];
        internal Rect Selection { get { return selection; } }
        internal AnnotationTools Annotations { get { return annotations; } }
        internal CaptureWindow(ScreenCapture screen, Func<BitmapSource, Task<bool>> saveAndCopy, Action<string> copyColor = null, Action<BitmapSource> pinImage = null, CaptureHistory history = null)
        {
            this.history = history ?? new CaptureHistory();
            this.screen = screen; this.saveAndCopy = saveAndCopy;
            this.copyColor = copyColor; this.pinImage = pinImage;
            Title = "Snapline 截图"; Icon = AppIcon.WindowImage();
            // Punctuation is a shortcut outside a text annotation, even with an IME active.
            InputMethod.SetIsInputMethodEnabled(this, false);
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
            Topmost = true; Background = Brushes.Black; FontFamily = Ui.Font; Ui.StyleToolTips(this, true);
            Left = screen.Bounds.Left; Top = screen.Bounds.Top; Width = screen.Bounds.Width; Height = screen.Bounds.Height;
            stage = new Canvas { Width = screen.Image.PixelWidth, Height = screen.Image.PixelHeight, ClipToBounds = true, Background = Brushes.Black };
            var desktop = new Image { Source = screen.Image, Width = stage.Width, Height = stage.Height, Stretch = Stretch.Fill, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(desktop, BitmapScalingMode.NearestNeighbor);
            stage.Children.Add(desktop);
            stage.Children.Add(cursorLayer);
            mask = new CaptureMask(screen.Image.PixelWidth, screen.Image.PixelHeight);
            stage.Children.Add(mask);
            stage.Children.Add(selectionLayer);
            for (int i = 0; i < outline.Length; i++)
            {
                outline[i] = new System.Windows.Shapes.Rectangle { Fill = CaptureUi.Blue, IsHitTestVisible = false };
                stage.Children.Add(outline[i]);
            }
            for (int i = 0; i < handles.Length; i++)
            {
                handles[i] = new System.Windows.Shapes.Rectangle { Width = 7, Height = 7, Fill = Brushes.White, Stroke = CaptureUi.Blue, StrokeThickness = 1, IsHitTestVisible = false };
                stage.Children.Add(handles[i]);
            }
            cursorToggle = CaptureUi.CommandButton("显示捕获的鼠标指针", "切换截屏瞬间的指针（反引号 / Shift+1 / Ctrl+M）", ToggleCursor);
            shortcuts = new CaptureUi.ShortcutHelp(cursorToggle, delegate { Replay(1); }, delegate { Replay(-1); });
            stage.Children.Add(shortcuts);
            hint = new TextBlock { Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(194, 25, 25, 25)), Padding = new Thickness(6, 3, 6, 3), FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = Math.Max(1, stage.Width - 8), IsHitTestVisible = false };
            stage.Children.Add(hint);
            var tools = new WrapPanel(); tools.Children.Add(annotationHost);
            RoutedEventHandler toolClicked = delegate
            {
                EndTextSelection(); SetColorPicking(false); Redraw();
            };
            annotationHost.AddHandler(Button.ClickEvent, toolClicked);
            annotationOptions.AddHandler(Button.ClickEvent, toolClicked);
            var actions = new WrapPanel(); actions.Children.Add(CaptureUi.Divider());
            options.Children.Add(annotationOptions);
            options.Children.Add(CaptureUi.Divider());
            colorPickerButton = AddAction(options, "picker", "取色器：点击选区或按 C 复制原图颜色，Esc 退出取色", ToggleColorPicker);
            AddAction(options, "reselect", "重新框选（右键）", Reset);
            colorPickerButton.IsEnabled = false;
            if (Recognition.Included)
            {
                ocrButton = AddAction(actions, "ocr", "提取文字（在原图拖选）", RecognizeSelection);
                ocrCopyButton = AddAction(actions, "ocrCopy", "复制选中的文字（Ctrl+C）", delegate { if (imageText != null) imageText.CopySelection(); }, true);
                ocrCopyButton.Visibility = Visibility.Collapsed;
            }
            AddAction(actions, "close", "取消截图（Esc）", Close);
            if (pinImage != null) AddAction(actions, "pin", "贴到屏幕（Ctrl+T）", PinSelection);
            AddAction(actions, "save", "另存为 PNG（Ctrl+S）", SaveAs);
            AddAction(actions, "check", "复制并收集（Enter / Ctrl+C / 双击选区）", Finish);
            tools.Children.Add(actions);
            var rows = new StackPanel(); rows.Children.Add(tools); rows.Children.Add(options);
            toolbar = new Border { Tag = "capture-toolbar", Child = rows, Background = CaptureUi.Paper, BorderBrush = CaptureUi.Blue, BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true, Visibility = Visibility.Collapsed };
            stage.Children.Add(toolbar); stage.Children.Add(lens); Content = stage;
            SetupFeedback();
            SourceInitialized += delegate
            {
                HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(Hook); Position();
            };
            Loaded += delegate
            {
                Position(); Activate(); Keyboard.Focus(this);
                Native.Point cursor;
                if (Native.GetCursorPos(out cursor))
                {
                    Point point = Clamp(stage.PointFromScreen(new Point(cursor.X, cursor.Y)));
                    UpdateLens(point); UpdateHover(point);
                }
            };
            stage.PreviewMouseLeftButtonDown += Down;
            stage.PreviewMouseMove += Move;
            stage.PreviewMouseLeftButtonUp += Up;
            stage.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                if (!selected && !dragging && e.Delta != 0) { ChangeHoverLevel(e.Delta > 0 ? 1 : -1); e.Handled = true; }
            };
            stage.LostMouseCapture += delegate { if (dragging) { dragging = false; if (selected) SetSelection(before); else Reset(); } };
            stage.PreviewMouseRightButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (toolbar.IsMouseOver && annotations != null)
                {
                    annotationOptions.Visibility = annotationOptions.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                    Redraw();
                }
                else if (imageText != null) EndTextSelection();
                else if (pickingColor) SetColorPicking(false);
                else if (annotations != null && annotations.IsTextEditing) annotations.DiscardText();
                else if (selected && annotations.Tool != AnnotationTool.Hand) { annotations.Select(AnnotationTool.Hand); Redraw(); }
                else if (selected) Reset(); else Close(); e.Handled = true;
            };
            PreviewKeyDown += KeyDownCapture;
            Deactivated += delegate { SetColorPicking(false); };
            hoverTimer.Tick += delegate { DetectHover(); };
            Closed += delegate
            {
                closed = true; feedbackTimer.Stop(); CancelHover(); EndTextSelection(); SetColorPicking(false);
                bool largeCapture = (long)this.screen.Image.PixelWidth * this.screen.Image.PixelHeight >= 1280 * 720;
                desktop.Source = null;
                selectionLayer.Children.Clear(); annotationHost.Children.Clear(); annotationOptions.Children.Clear();
                cursorLayer.Source = null; replayImage = null;
                ink = null; annotations = null; this.screen = null;
                // The released WPF bitmaps mostly hold native memory, so the managed heap can stay small
                // even after several large captures. Reclaim them off the interaction path.
                if (largeCapture && !Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
                    {
                        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
                    }));
            };
            Redraw();
        }
        private static Button AddAction(Panel panel, string icon, string tip, Action action, bool primary = false)
        {
            var button = CaptureUi.Button(icon, tip, action); panel.Children.Add(button);
            if (primary) CaptureUi.Select(button, true);
            return button;
        }
        private void ToggleColorPicker()
        {
            if (!selected || dragging) return;
            EndTextSelection();
            SetColorPicking(!pickingColor);
        }
        private void SetColorPicking(bool enabled)
        {
            if (pickingColor == enabled) return;
            if (enabled)
            {
                annotations.Select(AnnotationTool.Hand);
                lens.SetImage(replayImage ?? screen.Image);
            }
            else { lens.Visibility = Visibility.Collapsed; lens.Clear(); }
            pickingColor = enabled; CaptureUi.Select(colorPickerButton, enabled);
            if (!closed) Redraw();
            UpdateLens(pointer);
        }
        private void CopyPickedColor()
        {
            try { if (copyColor != null) copyColor(lens.ColorText); hint.Text = "已复制 " + lens.ColorText + " · 可继续取色，Esc 退出取色器"; }
            catch (System.Runtime.InteropServices.ExternalException) { hint.Text = "剪贴板正被占用，请重试取色"; }
        }
        private IntPtr Hook(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam, ref bool handled)
        {
            if (message == 0x02E0) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Position));
            return IntPtr.Zero;
        }
        private void Position()
        {
            if (closed) return;
            var source = PresentationSource.FromVisual(this);
            if (source == null) return;
            Matrix dpi = source.CompositionTarget.TransformToDevice;
            stage.LayoutTransform = new ScaleTransform(1 / dpi.M11, 1 / dpi.M22);
            toolbar.LayoutTransform = new ScaleTransform(dpi.M11, dpi.M22);
            hint.LayoutTransform = new ScaleTransform(dpi.M11, dpi.M22);
            helpScale = dpi.M11; placedMonitor = Rect.Empty;
            feedback.LayoutTransform = navigation.LayoutTransform = new ScaleTransform(dpi.M11, dpi.M22);
            lens.LayoutTransform = new ScaleTransform(dpi.M11, dpi.M22); UpdateLens(pointer);
            Native.SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1), screen.Bounds.Left, screen.Bounds.Top, screen.Bounds.Width, screen.Bounds.Height, 0x0010);
        }
        private Point Clamp(Point point) { return new Point(Math.Max(0, Math.Min(stage.Width, point.X)), Math.Max(0, Math.Min(stage.Height, point.Y))); }
        private int Hit(Point point)
        {
            if (!selected) return 0;
            Point[] points = HandlePoints();
            for (int i = 0; i < points.Length; i++) if ((points[i] - point).Length < 9) return i + 1;
            return selection.Contains(point) ? 9 : 0;
        }
        internal void PrepareHover()
        {
            // Overlap the initial lookup with creating and laying out the overlay.
            // Loaded checks the cursor again in case it moved in the meantime.
            Native.Point cursor;
            if (!Native.GetCursorPos(out cursor)) return;
            UpdateHover(Clamp(new Point(cursor.X - screen.Bounds.Left, cursor.Y - screen.Bounds.Top)));
            if (hoverQueued) DetectHover();
        }
        internal void UpdateHover(Point point)
        {
            if (selected || dragging || closed) return;
            if (hoverCandidates.Count > 0 && point == hoverPoint) return;
            hoverPoint = point;
            CaptureTarget target = null;
            foreach (CaptureTarget window in screen.Windows) if (window.Bounds.Contains(point)) { target = window; break; }
            bool sameWindow = target == hoverTarget;
            bool inside = sameWindow && hoverCandidates.Count > 1 && hoverCandidates[0].Contains(point);
            // Keep a nearby in-flight hit alive through small mouse movements. Only a
            // rectangle containing the latest pointer can be displayed.
            if (detecting && sameWindow && (inside || hoverCandidates.Count == 1) &&
                (point - lookupPoint).LengthSquared <= 36) return;
            if (detecting) { hoverVersion++; detecting = false; }
            hoverTarget = target;
            if (!inside)
            {
                if (!sameWindow || hoverCandidates.Count != 1 || hoverComplete) hoverLevel = 0;
                hoverComplete = windowOnly || target == null || target.Handle == IntPtr.Zero;
                Rect next = target == null ? new Rect(0, 0, stage.Width, stage.Height) : target.Bounds;
                if (hover != next || hoverCandidates.Count != 1)
                {
                    hover = next;
                    hoverCandidates = new List<Rect> { next };
                    Redraw();
                }
            }
            if (windowOnly || target == null || target.Handle == IntPtr.Zero) { CancelHover(); return; }
            hoverQueued = true;
            // An outstanding check inside a known container must not delay a new control.
            if (!inside && hoverTimer.IsEnabled && hoverTimer.Interval.TotalMilliseconds > 16) hoverTimer.Stop();
            ScheduleHover();
        }
        private void CancelHover()
        {
            hoverVersion++;
            hoverQueued = detecting = false;
            hoverTimer.Stop();
        }
        private void ScheduleHover()
        {
            // A blocked MSAA call cannot be interrupted. Keep one spare worker for
            // a new target and only one queued position, even on a high-rate mouse.
            if (!hoverQueued || activeLookups >= 2 || hoverTimer.IsEnabled) return;
            int interval = hoverCandidates.Count > 1 ? 40 : 16;
            hoverTimer.Interval = TimeSpan.FromMilliseconds(hoverClock.IsRunning ?
                Math.Max(0, interval - hoverClock.ElapsedMilliseconds) : 0);
            hoverTimer.Start();
        }
        private async void DetectHover()
        {
            hoverTimer.Stop();
            if (!hoverQueued || selected || dragging || closed) return;
            hoverQueued = false;
            int version = ++hoverVersion;
            CaptureTarget target = hoverTarget; Point point = lookupPoint = hoverPoint;
            var bounds = screen.Bounds;
            Rect known = hoverComplete && hoverCandidates.Count > 1 ? hoverCandidates[0] : Rect.Empty;
            detecting = true; activeLookups++; hoverClock.Restart();
            try
            {
                Func<Rect, bool> needParents = delegate(Rect leaf)
                {
                    // Rechecking inside a container only needs a parent walk if the
                    // leaf changed. The captured desktop and known hierarchy are fixed.
                    if (version != hoverVersion || leaf == known) return false;
                    Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(delegate
                    {
                        if (version != hoverVersion || !detecting || !leaf.Contains(hoverPoint)) return;
                        if (hoverCandidates.Count > 1 && hoverCandidates[0] == leaf) return;
                        ApplyHover(new List<Rect> { leaf, target.Bounds }, false);
                    }));
                    return true;
                };
                var candidates = await Task.Run(delegate
                {
                    return LookupControls(target, point, bounds, needParents, delegate { return version != hoverVersion; });
                });
                if (version != hoverVersion) return;
                detecting = false;
                if (point != hoverPoint) hoverQueued = true;
                if (candidates != null && candidates[0].Contains(hoverPoint)) ApplyHover(candidates, true);
            }
            finally
            {
                activeLookups--;
                ScheduleHover();
            }
        }
        private void ApplyHover(List<Rect> candidates, bool complete)
        {
            if (hoverCandidates.Count > 1 && hoverCandidates[0] != candidates[0]) hoverLevel = 0;
            hoverComplete = complete;
            int index = Math.Min(hoverLevel, candidates.Count - 1);
            if (complete) hoverLevel = index;
            bool redraw = hover != candidates[index] || hoverCandidates.Count != candidates.Count;
            hoverCandidates = candidates; hover = candidates[index];
            if (redraw) Redraw();
        }
        internal void ChangeHoverLevel(int direction)
        {
            if (selected || dragging || hoverCandidates.Count == 0) return;
            int max = hoverComplete ? hoverCandidates.Count - 1 : 32;
            hoverLevel = Math.Max(0, Math.Min(max, hoverLevel + direction));
            hover = hoverCandidates[Math.Min(hoverLevel, hoverCandidates.Count - 1)]; Redraw();
        }
        private void Down(object sender, MouseButtonEventArgs e)
        {
            if (navigation.IsMouseOver || IsCommandButton(e.OriginalSource as DependencyObject)) return;
            replayVersion++;
            if (finishing || toolbar.IsMouseOver || annotations != null && annotations.IsTextEditing) return;
            Point point = Clamp(e.GetPosition(stage));
            if (imageText != null)
            {
                if (!selection.Contains(point)) { EndTextSelection(); e.Handled = true; }
                return;
            }
            if (pickingColor)
            {
                if (selection.Contains(point)) { UpdateLens(point); CopyPickedColor(); }
                e.Handled = true; return;
            }
            DismissFeedback();
            if (!selected) UpdateHover(point);
            if (selected && selection.Contains(point) && (annotations.Tool != AnnotationTool.Hand || annotations.HasTextAt(e.GetPosition(ink)))) return;
            if (selected && e.ClickCount == 2 && selection.Contains(point)) { Finish(); e.Handled = true; return; }
            hit = Hit(point);
            if (selected && (annotations.HasAnnotations || replayImage != null)) return;
            if (selected && hit == 0) { Reset(); }
            CancelHover();
            origin = point; before = selection; dragging = stage.CaptureMouse();
            toolbar.Visibility = Visibility.Collapsed; e.Handled = true;
        }
        private void Move(object sender, MouseEventArgs e)
        {
            if (imageText != null) return;
            Point point = Clamp(e.GetPosition(stage));
            UpdateLens(point);
            if (!dragging)
            {
                if (pickingColor) { stage.Cursor = Cursors.Cross; return; }
                if (!selected)
                {
                    UpdateHover(point);
                }
                int target = Hit(point);
                stage.Cursor = selected && annotations.Tool != AnnotationTool.Hand && selection.Contains(point) ? Cursors.Cross : target == 9 ? Cursors.SizeAll : target == 2 || target == 6 ? Cursors.SizeNS : target == 4 || target == 8 ? Cursors.SizeWE : target == 1 || target == 5 ? Cursors.SizeNWSE : target == 3 || target == 7 ? Cursors.SizeNESW : Cursors.Cross;
                return;
            }
            if (hit == 9)
            {
                selection = new Rect(Math.Max(0, Math.Min(stage.Width - before.Width, before.X + point.X - origin.X)), Math.Max(0, Math.Min(stage.Height - before.Height, before.Y + point.Y - origin.Y)), before.Width, before.Height);
            }
            else if (hit > 0)
            {
                double left = before.Left, top = before.Top, right = before.Right, bottom = before.Bottom;
                if (hit == 1 || hit == 7 || hit == 8) left = Math.Min(point.X, right - 1);
                if (hit == 1 || hit == 2 || hit == 3) top = Math.Min(point.Y, bottom - 1);
                if (hit == 3 || hit == 4 || hit == 5) right = Math.Max(point.X, left + 1);
                if (hit == 5 || hit == 6 || hit == 7) bottom = Math.Max(point.Y, top + 1);
                selection = new Rect(new Point(left, top), new Point(right, bottom));
            }
            else selection = new Rect(origin, point);
            Redraw(); e.Handled = true;
        }
        private void Up(object sender, MouseButtonEventArgs e)
        {
            if (!dragging) return;
            Move(sender, e); dragging = false; stage.ReleaseMouseCapture();
            if (!selected && (selection.Width < 3 || selection.Height < 3)) selection = hover;
            SetSelection(selection); e.Handled = true;
        }
        internal void UpdateLens(Point point)
        {
            pointer = point;
            UpdateHelp();
            lens.Visibility = pickingColor && selected && !dragging && selection.Contains(point) && !toolbar.IsMouseOver
                && !annotations.IsTextEditing ? Visibility.Visible : Visibility.Collapsed;
            if (lens.Visibility != Visibility.Visible) return;
            lens.Sample(replayImage == null ? point : new Point((point.X - selection.Left) * replayImage.PixelWidth / selection.Width,
                (point.Y - selection.Top) * replayImage.PixelHeight / selection.Height));
            lens.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var monitor = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(screen.Bounds.Left + (int)point.X, screen.Bounds.Top + (int)point.Y)).Bounds;
            double left = Math.Max(0, monitor.Left - screen.Bounds.Left), top = Math.Max(0, monitor.Top - screen.Bounds.Top);
            double right = Math.Min(stage.Width, monitor.Right - screen.Bounds.Left), bottom = Math.Min(stage.Height, monitor.Bottom - screen.Bounds.Top);
            if (right - left < lens.DesiredSize.Width || bottom - top < lens.DesiredSize.Height) { left = top = 0; right = stage.Width; bottom = stage.Height; }
            double x = point.X + 24, y = point.Y + 24;
            if (x + lens.DesiredSize.Width > right) x = point.X - lens.DesiredSize.Width - 24;
            if (y + lens.DesiredSize.Height > bottom) y = point.Y - lens.DesiredSize.Height - 24;
            Place(lens, Math.Max(left, Math.Min(right - lens.DesiredSize.Width, x)),
                Math.Max(top, Math.Min(bottom - lens.DesiredSize.Height, y)));
        }
        internal void SetSelection(Rect value)
        {
            replayVersion++;
            EndTextSelection();
            SetColorPicking(false);
            CancelHover();
            var rect = ScreenCapture.PixelRect(value, screen.Image.PixelWidth, screen.Image.PixelHeight);
            if (rect.Width < 1 || rect.Height < 1) { Reset(); return; }
            if ((long)rect.Width * rect.Height > 40000000) { MessageBox.Show(this, "选区超过 4000 万像素，请缩小选区。", "Snapline 截图"); Reset(); return; }
            bool reset = ink == null || ink.Width != rect.Width || ink.Height != rect.Height || !annotations.HasAnnotations;
            selection = new Rect(rect.X, rect.Y, rect.Width, rect.Height); selected = true;
            colorPickerButton.IsEnabled = true;
            if (reset)
            {
                BitmapSource crop = replayImage ?? screen.Crop(rect, includeCursor);
                if (ink == null)
                {
                    ink = new InkCanvas { Background = Brushes.Transparent };
                    RenderOptions.SetBitmapScalingMode(ink, BitmapScalingMode.NearestNeighbor);
                    annotations = new AnnotationTools(ink, crop, new ImageBrush(crop) { Stretch = Stretch.Fill }, annotationOptions);
                    annotations.Changed += Redraw;
                    selectionLayer.Children.Add(ink);
                    annotationHost.Children.Add(annotations.Toolbar);
                }
                else
                {
                    // Keep the live controls and their templates across arrow-key nudges.
                    annotations.ResetImage(crop);
                    if (annotations.Tool != AnnotationTool.Hand) annotations.Select(AnnotationTool.Hand);
                }
                ink.Width = crop.PixelWidth; ink.Height = crop.PixelHeight;
                if (replayImage != null) ink.LayoutTransform = ReplayScale();
            }
            Redraw();
            UpdateLens(pointer);
        }
        private Point[] HandlePoints()
        {
            double l = selection.Left, r = selection.Right, t = selection.Top, b = selection.Bottom, x = (l + r) / 2, y = (t + b) / 2;
            return new[] { new Point(l, t), new Point(x, t), new Point(r, t), new Point(r, y), new Point(r, b), new Point(x, b), new Point(l, b), new Point(l, y) };
        }
        private void UpdateInkLayer()
        {
            // Even translating an invisible InkCanvas can dirty the entire selection
            // in software rendering. The stage handles all unmarked hand-tool drags.
            if (ink == null || dragging) return;
            bool editing = annotations.Tool != AnnotationTool.Hand || annotations.HasAnnotations;
            ink.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            if (editing) Place(ink, selection.Left, selection.Top);
        }
        private void Redraw()
        {
            if (closed) return;
            Rect shown = selected || dragging ? selection : hover;
            if (shown != revealed)
            {
                revealed = shown;
                // Preserve the interior of a large selection when only its edges move.
                mask.Reveal(shown);
                foreach (var edge in outline) edge.Visibility = shown.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
                if (!shown.IsEmpty)
                {
                    SetOutlineEdge(outline[0], shown.Left, shown.Top, shown.Width, 1);
                    SetOutlineEdge(outline[1], shown.Left, Math.Max(shown.Top, shown.Bottom - 1), shown.Width, 1);
                    SetOutlineEdge(outline[2], shown.Left, shown.Top, 1, shown.Height);
                    SetOutlineEdge(outline[3], Math.Max(shown.Left, shown.Right - 1), shown.Top, 1, shown.Height);
                }
            }
            bool showHandles = selected && imageText == null && !pickingColor && !annotations.HasAnnotations && replayImage == null;
            Point[] handlePoints = showHandles ? HandlePoints() : null;
            for (int i = 0; i < handles.Length; i++)
            {
                handles[i].Visibility = showHandles ? Visibility.Visible : Visibility.Collapsed;
                if (showHandles) Place(handles[i], handlePoints[i].X - 3, handlePoints[i].Y - 3);
            }
            UpdateInkLayer();
            if (imageText != null) Place(imageText, selection.Left, selection.Top);
            selectionLayer.Visibility = dragging ? Visibility.Collapsed : Visibility.Visible;
            string detail = selected ? replayImage != null ? "回放" : ""
                : windowOnly ? "窗口" : hoverCandidates.Count > 1 ? string.Format("层级 {0}/{1} · 滚轮切换", Math.Min(hoverLevel + 1, hoverCandidates.Count), hoverCandidates.Count) : "";
            hint.Text = pickingColor ? "点击或 C 复制颜色 · Shift 切换格式 · Esc 退出取色器" : shown.IsEmpty ? "" :
                string.Format("{0:0} × {1:0} px", shown.Width, shown.Height) + (detail.Length == 0 ? "" : "   " + detail);
            if (includeCursor && replayImage == null && !shown.IsEmpty && !pickingColor)
                hint.Text += selected && !shown.IntersectsWith(CursorArea) ? "   指针在选区外" : "   已显示指针";
            if (imageText != null) hint.Text = imageText.Status;
            else if (ocrNotice != null) hint.Text = ocrNotice;
            hint.Visibility = hint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            // Canvas measures its children unconstrained. Match that constraint so
            // a positional adjustment reuses text and toolbar layout.
            hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double hintLeft = Math.Max(4, Math.Min(stage.Width - hint.DesiredSize.Width - 4, shown.IsEmpty ? 20 : shown.Left));
            double hintTop = shown.IsEmpty ? 20 : shown.Top >= hint.DesiredSize.Height + 8 ? shown.Top - hint.DesiredSize.Height - 8 : shown.Bottom + 8;
            if (hintTop + hint.DesiredSize.Height > stage.Height - 4) hintTop = Math.Max(4, shown.Top + 6);
            hintTop = Math.Max(4, Math.Min(stage.Height - hint.DesiredSize.Height - 4, hintTop));
            Place(hint, hintLeft, hintTop);
            if (selected && !dragging)
            {
                var monitor = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(screen.Bounds.Left + (int)selection.Right - 1, screen.Bounds.Top + (int)selection.Bottom - 1)).Bounds;
                var area = new Rect(monitor.Left - screen.Bounds.Left, monitor.Top - screen.Bounds.Top, monitor.Width, monitor.Height);
                area.Intersect(new Rect(0, 0, stage.Width, stage.Height));
                if (area.IsEmpty || area.Width < 32 || area.Height < 32) area = new Rect(0, 0, stage.Width, stage.Height);
                options.Visibility = annotationOptions.Visibility;
                toolbar.Visibility = Visibility.Visible; toolbar.MaxWidth = Math.Max(1, area.Width - 16);
                toolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double left = Math.Max(area.Left + 8, Math.Min(area.Right - toolbar.DesiredSize.Width - 8, selection.Right - toolbar.DesiredSize.Width));
                double below = selection.Bottom + 7;
                double top = below + toolbar.DesiredSize.Height < area.Bottom ? below : selection.Top - area.Top > toolbar.DesiredSize.Height + 8 ? selection.Top - toolbar.DesiredSize.Height - 7 : Math.Max(area.Top + 8, area.Bottom - toolbar.DesiredSize.Height - 8);
                Place(toolbar, left, top);
                toolbarRect = new Rect(left, top, toolbar.DesiredSize.Width, toolbar.DesiredSize.Height);
                if (toolbarRect.IntersectsWith(new Rect(hintLeft, hintTop, hint.DesiredSize.Width, hint.DesiredSize.Height)))
                    Place(hint, hintLeft, Math.Max(area.Top, top - hint.DesiredSize.Height - 3));
            }
            UpdateNavigation();
            UpdateHelp();
        }
        private static void Place(UIElement item, double x, double y)
        {
            // Canvas.Left/Top invalidates arrangement of all siblings on every move.
            var offset = item.RenderTransform as TranslateTransform;
            if (offset == null) item.RenderTransform = offset = new TranslateTransform();
            offset.X = x; offset.Y = y;
        }
        private static void SetOutlineEdge(System.Windows.Shapes.Rectangle edge, double left, double top, double width, double height)
        {
            Place(edge, left, top);
            edge.Width = width; edge.Height = height;
        }
        private void Reset()
        {
            if (finishing) return;
            EndTextSelection();
            SetColorPicking(false); colorPickerButton.IsEnabled = false;
            selected = false; selection = Rect.Empty; annotations = null; ink = null; selectionLayer.Children.Clear(); annotationHost.Children.Clear(); annotationOptions.Children.Clear();
            ClearReplay();
            toolbar.Visibility = Visibility.Collapsed; hoverCandidates.Clear(); UpdateHover(pointer);
            UpdateLens(pointer);
        }
        internal BitmapSource RenderSelection()
        {
            return annotations.Render();
        }
        private async void RecognizeSelection()
        {
            if (!selected || finishing || dragging || annotations.IsTextEditing) return;
            if (imageText != null) { EndTextSelection(); return; }
            SetColorPicking(false);
            var engine = Recognition.Find();
            ocrNotice = engine == null ? Recognition.MissingComponent : null;
            if (engine == null) { Redraw(); return; }
            BitmapSource image = RenderSelection();
            var layer = new ImageText(image.PixelWidth, image.PixelHeight);
            if (replayImage != null) layer.LayoutTransform = ReplayScale();
            imageText = layer;
            layer.StatusChanged += Redraw;
            selectionLayer.Children.Add(layer);
            stage.Cursor = null;
            CaptureUi.Select(ocrButton, true);
            ocrCopyButton.Visibility = Visibility.Visible;
            Redraw();
            layer.Focus();
            await layer.LoadAsync(engine, image);
        }
        private void EndTextSelection()
        {
            if (imageText == null && ocrNotice == null) return;
            ocrNotice = null;
            if (imageText != null)
            {
                imageText.Stop();
                selectionLayer.Children.Remove(imageText);
                imageText = null;
                ocrCopyButton.Visibility = Visibility.Collapsed;
                CaptureUi.Select(ocrButton, false);
            }
            Redraw();
        }
        private void KeyDownCapture(object sender, KeyEventArgs e)
        {
            if (finishing) { e.Handled = true; return; }
            if (imageText != null)
            {
                if (e.Key == Key.Escape) { EndTextSelection(); e.Handled = true; }
                else e.Handled = imageText.HandleKey(e);
                return;
            }
            if (annotations != null && annotations.IsTextEditing) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
            bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (CaptureCommand(key, Keyboard.Modifiers, e.IsRepeat)) { e.Handled = true; return; }
            if (!selected && !dragging && Keyboard.Modifiers == ModifierKeys.None && (key == Key.D1 || key == Key.NumPad1 || key == Key.D2 || key == Key.NumPad2))
            {
                ChangeHoverLevel(key == Key.D1 || key == Key.NumPad1 ? 1 : -1); e.Handled = true;
            }
            else if (lens.Visibility == Visibility.Visible && (key == Key.LeftShift || key == Key.RightShift) && !e.IsRepeat) { lens.ToggleFormat(); e.Handled = true; }
            else if (!control && key == Key.C && lens.Visibility == Visibility.Visible)
            {
                CopyPickedColor();
                e.Handled = true;
            }
            else if (!control && (key == Key.W || key == Key.A || key == Key.S || key == Key.D))
            {
                Point next = Clamp(pointer + new Vector(key == Key.A ? -1 : key == Key.D ? 1 : 0, key == Key.W ? -1 : key == Key.S ? 1 : 0));
                Native.SetCursorPos(screen.Bounds.Left + (int)next.X, screen.Bounds.Top + (int)next.Y); UpdateLens(next); UpdateHover(next); e.Handled = true;
            }
            else if (e.Key == Key.Escape) { if (pickingColor) SetColorPicking(false); else if (replayImage != null) ReturnToLive(); else Close(); e.Handled = true; }
            else if (selected && annotations.HandleKey(e)) e.Handled = true;
            else if (selected && control && key == Key.T) { PinSelection(); e.Handled = true; }
            else if (selected && (e.Key == Key.Enter || control && e.Key == Key.C)) { Finish(); e.Handled = true; }
            else if (selected && control && e.Key == Key.S) { SaveAs(); e.Handled = true; }
            else if (selected && replayImage == null && !pickingColor && annotations.Tool == AnnotationTool.Hand && !annotations.HasAnnotations && (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down))
            {
                double x = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0, y = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
                if (control || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                {
                    double change = control ? 1 : -1;
                    double l = selection.Left, r = selection.Right, t = selection.Top, b = selection.Bottom;
                    if (x < 0) l = Math.Max(0, Math.Min(r - 1, l - change));
                    if (x > 0) r = Math.Min(stage.Width, Math.Max(l + 1, r + change));
                    if (y < 0) t = Math.Max(0, Math.Min(b - 1, t - change));
                    if (y > 0) b = Math.Min(stage.Height, Math.Max(t + 1, b + change));
                    SetSelection(new Rect(new Point(l, t), new Point(r, b)));
                }
                else SetSelection(new Rect(Math.Max(0, Math.Min(stage.Width - selection.Width, selection.X + x)), Math.Max(0, Math.Min(stage.Height - selection.Height, selection.Y + y)), selection.Width, selection.Height));
                e.Handled = true;
            }
        }
        internal void PinSelection()
        {
            if (!selected || finishing || pinImage == null) return;
            EndTextSelection();
            try
            {
                var result = RenderSelection();
                pinImage(result);
                history.Add(screen.Bounds, replayImage == null ? selection : Rect.Empty, null, result);
                Close();
            }
            catch (NotSupportedException ex) { MessageBox.Show(this, ex.Message, "Snapline 贴图"); }
        }
        private async void Finish()
        {
            if (!selected || finishing) return;
            EndTextSelection();
            finishing = true; IsEnabled = false;
            try
            {
                bool copied = await saveAndCopy(RenderSelection());
                if (!copied && !closed)
                    MessageBox.Show(this, "截图已保存到晾衣绳，但复制到剪贴板失败。可在晾衣绳点击这张图重新复制。", "Snapline 截图");
                if (!closed) Close();
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.ExternalException)) throw;
                if (!closed) MessageBox.Show(this, "截图未能保存，也未复制。请检查磁盘空间和截图文件夹权限后重试。", "Snapline 截图");
            }
            finally { finishing = false; if (!closed) IsEnabled = true; }
        }
        private async void SaveAs()
        {
            if (!selected || finishing) return;
            EndTextSelection();
            annotations.CommitText();
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG 图片|*.png", FileName = "截图-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png" };
            if (dialog.ShowDialog(this) != true) return;
            finishing = true; IsEnabled = false;
            try
            {
                BitmapSource image = RenderSelection();
                await Task.Run(delegate { Store.SavePng(dialog.FileName, image); });
                Remember(dialog.FileName);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                MessageBox.Show(this, "保存失败，请检查文件权限和磁盘空间。", "Snapline 截图");
            }
            finally { finishing = false; IsEnabled = true; }
        }
    }
}
