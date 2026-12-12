using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Snapline
{
    internal sealed partial class CaptureWindow
    {
        private readonly CaptureHistory history;
        private readonly CaptureUi.ShortcutHelp shortcuts;
        private readonly Button cursorToggle;
        private readonly DispatcherTimer feedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private readonly TextBlock feedback = new TextBlock { Foreground = Brushes.White, Background = Ui.Brush(36, 40, 45),
            Padding = new Thickness(14, 7, 14, 7), FontSize = 14, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        private readonly System.Windows.Shapes.Ellipse cursorRing = new System.Windows.Shapes.Ellipse
            { IsHitTestVisible = false, Stroke = CaptureUi.Blue, StrokeThickness = 3, Visibility = Visibility.Collapsed };
        private readonly StackPanel navigation = new StackPanel { Background = Ui.Brush(36, 40, 45), Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        private readonly TextBlock page = new TextBlock { Foreground = Brushes.White, FontSize = 14, Margin = new Thickness(8, 7, 10, 7), VerticalAlignment = VerticalAlignment.Center };
        private Task<List<CaptureHistory.Entry>> historyLoad;
        private List<CaptureHistory.Entry> replayItems;
        private readonly Image cursorLayer = new Image { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        private Rect toolbarRect = Rect.Empty, helpMonitor = Rect.Empty;
        private Rect helpBox = Rect.Empty, placedMonitor = Rect.Empty;
        private Rect placedSelection = Rect.Empty, placedToolbar = Rect.Empty;
        private double helpScale = 1;
        private bool windowOnly, includeCursor;
        private int areaIndex = -1, historyIndex = -1, replayVersion;
        private BitmapSource replayImage;
        private Rect beforeReplay = Rect.Empty;

        internal void Remember(string path)
        {
            if (!closed && selected)
            {
                history.Add(screen.Bounds, replayImage == null ? selection : Rect.Empty, path);
                if (replayImage == null) historyLoad = null;
            }
        }

        private void SetupFeedback()
        {
            feedbackTimer.Tick += delegate { DismissFeedback(); };
            navigation.Children.Add(page);
            navigation.Children.Add(CaptureUi.CommandButton("‹ 上一张", "逗号 / PageUp", delegate { Replay(1); }));
            navigation.Children.Add(CaptureUi.CommandButton("下一张 ›", "句号 / PageDown", delegate { Replay(-1); }));
            navigation.Children.Add(CaptureUi.CommandButton("返回截屏", "返回本次截屏（Esc）", ReturnToLive));
            stage.Children.Add(navigation); stage.Children.Add(cursorRing); stage.Children.Add(feedback);
        }

        private static bool IsCommandButton(DependencyObject element)
        {
            while (element is Visual)
            {
                if (element is Button) return true;
                element = VisualTreeHelper.GetParent(element);
            }
            return false;
        }

        private void UpdateNavigation()
        {
            navigation.Visibility = replayImage != null && imageText == null && !pickingColor ? Visibility.Visible : Visibility.Collapsed;
            if (navigation.Visibility != Visibility.Visible) return;
            page.Text = (replayItems[historyIndex].Area.IsEmpty ? "晾衣绳" : "截图历史") + "  " +
                (historyIndex + 1) + " / " + replayItems.Count;
            navigation.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var area = replayMonitor;
            double left = area.Left + Math.Max(0, (area.Width - navigation.DesiredSize.Width) / 2);
            double top = area.Top + 10;
            if (toolbarRect.IntersectsWith(new Rect(left, top, navigation.DesiredSize.Width, navigation.DesiredSize.Height)))
                top = area.Bottom - navigation.DesiredSize.Height - 10;
            Place(navigation, left, top);
        }

        private Rect MonitorAtPointer()
        {
            if (!helpMonitor.IsEmpty && pointer.X >= helpMonitor.Left && pointer.Y >= helpMonitor.Top &&
                pointer.X < helpMonitor.Right && pointer.Y < helpMonitor.Bottom) return helpMonitor;
            var screenPoint = new System.Drawing.Point(screen.Bounds.Left + (int)pointer.X, screen.Bounds.Top + (int)pointer.Y);
            var monitor = System.Windows.Forms.Screen.FromPoint(screenPoint).Bounds;
            var area = new Rect(monitor.Left - screen.Bounds.Left, monitor.Top - screen.Bounds.Top, monitor.Width, monitor.Height);
            var all = new Rect(0, 0, stage.Width, stage.Height);
            area.Intersect(all);
            return helpMonitor = area.IsEmpty || area.Width < 1 || area.Height < 1 ? all : area;
        }

        private Rect FindHelpCorner(Rect area, Rect avoid)
        {
            var size = shortcuts.DesiredSize;
            if (size.Width > area.Width || size.Height > area.Height || size.Width * size.Height > area.Width * area.Height * .45)
                return Rect.Empty;
            // Pick a stable corner before toggling so the button doesn't move under the pointer.
            Rect fallback = Rect.Empty;
            for (int corner = 0; corner < 4; corner++)
            {
                var box = new Rect(corner == 0 || corner == 3 ? area.Left : area.Right - size.Width,
                    corner < 2 ? area.Bottom - size.Height : area.Top, size.Width, size.Height);
                if (selected && (box.IntersectsWith(toolbarRect) || box.IntersectsWith(avoid))) continue;
                if (screen.CursorPatch == null || !box.IntersectsWith(CursorArea)) return box;
                if (fallback.IsEmpty) fallback = box;
            }
            return fallback;
        }

        private void UpdateHelp()
        {
            if (closed) return;
            if (dragging || pickingColor || imageText != null || replayImage != null || selected && annotations.Tool != AnnotationTool.Hand)
            {
                if (shortcuts.Visibility != Visibility.Collapsed) shortcuts.Visibility = Visibility.Collapsed;
                return;
            }
            var area = MonitorAtPointer();
            if (shortcuts.Visibility != Visibility.Visible || area != placedMonitor || !shortcuts.IsMeasureValid ||
                selection != placedSelection || toolbarRect != placedToolbar)
            {
                shortcuts.Visibility = Visibility.Visible;
                double scale = Math.Min(helpScale, area.Width / shortcuts.MinWidth);
                if (shortcuts.LayoutTransform.Value.M11 != scale) shortcuts.LayoutTransform = new ScaleTransform(scale, scale);
                shortcuts.ShowRows(selected, false);
                helpBox = FindHelpCorner(area, selection);
                if (selected && helpBox.IsEmpty)
                {
                    // Even a full-screen selection keeps the two action rows, clear of the toolbar.
                    shortcuts.ShowRows(true, true);
                    helpBox = FindHelpCorner(area, selection);
                    if (helpBox.IsEmpty) helpBox = FindHelpCorner(area, Rect.Empty);
                }
                if (!helpBox.IsEmpty) Place(shortcuts, helpBox.Left, helpBox.Top);
                placedMonitor = area; placedSelection = selection; placedToolbar = toolbarRect;
            }
            double opacity = helpBox.IsEmpty ? 0 : 1;
            if (helpBox.Contains(pointer) && (!selected || selection.IntersectsWith(helpBox)))
            {
                if (pointer.X < helpBox.Left + helpBox.Width * .32) opacity = 0;
                else if (pointer.Y < helpBox.Bottom - shortcuts.ActionHeight) opacity = .5;
            }
            if (shortcuts.Opacity != opacity) shortcuts.Opacity = opacity;
            if (shortcuts.IsHitTestVisible != (opacity == 1)) shortcuts.IsHitTestVisible = opacity == 1;
        }

        internal static Rect SelectScreen(Rect monitor, Rect desktop, Rect selectedArea)
        {
            return selectedArea == monitor ? desktop : monitor;
        }

        internal bool CaptureCommand(Key key, ModifierKeys modifiers, bool repeat)
        {
            if (closed || finishing || dragging || imageText != null || annotations != null && annotations.IsTextEditing) return false;
            bool plain = modifiers == ModifierKeys.None, shift = modifiers == ModifierKeys.Shift;
            if (key == Key.Tab && plain && !selected)
            {
                if (!repeat)
                {
                    windowOnly = !windowOnly;
                    CancelHover(); hoverCandidates.Clear(); UpdateHover(pointer);
                }
                return true;
            }
            if (key == Key.Oem3 && (plain || shift) || key == Key.D1 && shift || key == Key.M && modifiers == ModifierKeys.Control)
            {
                if (!repeat) ToggleCursor();
                return true;
            }
            if (key == Key.C && plain && selected && !pickingColor) { if (!repeat) ToggleColorPicker(); return true; }
            bool all = key == Key.A && modifiers == ModifierKeys.Control;
            bool reuse = key == Key.R && (plain || shift);
            bool replay = (key == Key.OemComma || key == Key.OemPeriod || key == Key.PageUp || key == Key.PageDown) && plain;
            if (!all && !reuse && !replay) return false;
            if (annotations != null && annotations.HasAnnotations)
            {
                Notice("已有标注，右键重新框选后再切换");
                return true;
            }
            if (repeat) return true;
            if (replay)
            {
                Replay(key == Key.OemComma || key == Key.PageUp ? 1 : -1);
                return true;
            }
            Rect area = all ? SelectScreen(MonitorAtPointer(), new Rect(0, 0, stage.Width, stage.Height), selection)
                : history.NextArea(screen.Bounds, ref areaIndex, shift ? -1 : 1);
            if (area.IsEmpty) { Notice("本次运行还没有可复用的截屏区域"); return true; }
            if (replayImage != null) Reset();
            SetSelection(area);
            return true;
        }

        private void Notice(string text)
        {
            var area = MonitorAtPointer();
            feedback.Text = text; feedback.Visibility = Visibility.Visible;
            feedback.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double x = area.Left + Math.Max(0, (area.Width - feedback.DesiredSize.Width) / 2);
            double y = area.Top + (replayImage == null ? 16 : 55);
            if (shortcuts.Visibility == Visibility.Visible && helpBox.IntersectsWith(new Rect(new Point(x, y), feedback.DesiredSize)))
                y = helpBox.Bottom + 8;
            Place(feedback, x, y);
            feedbackTimer.Stop(); feedbackTimer.Start();
        }

        private void DismissFeedback()
        {
            feedbackTimer.Stop();
            feedback.Visibility = cursorRing.Visibility = Visibility.Collapsed;
        }

        private Rect CursorArea
        {
            get
            {
                var box = screen.CursorBounds;
                return new Rect(box.X, box.Y, box.Width, box.Height);
            }
        }

        private void ToggleCursor()
        {
            if (replayImage != null) { Notice("回放的是已完成的截图，无法切换指针"); return; }
            if (screen.CursorPatch == null) { Notice("截屏时没有捕获到可见的鼠标指针"); return; }
            includeCursor = !includeCursor;
            cursorToggle.Content = includeCursor ? "隐藏捕获的鼠标指针" : "显示捕获的鼠标指针";
            var rect = screen.CursorBounds;
            cursorLayer.Source = screen.CursorPatch;
            cursorLayer.Width = rect.Width; cursorLayer.Height = rect.Height;
            Place(cursorLayer, rect.X, rect.Y);
            cursorLayer.Visibility = includeCursor ? Visibility.Visible : Visibility.Collapsed;
            if (selected)
                annotations.SetBackground(screen.Crop(ScreenCapture.PixelRect(selection, screen.Image.PixelWidth, screen.Image.PixelHeight), includeCursor));
            cursorRing.Width = cursorRing.Height = Math.Max(rect.Width, rect.Height) + 16;
            Place(cursorRing, rect.X + (rect.Width - cursorRing.Width) / 2, rect.Y + (rect.Height - cursorRing.Height) / 2);
            cursorRing.Visibility = includeCursor ? Visibility.Visible : Visibility.Collapsed;
            Redraw();
            Notice(!includeCursor ? "已隐藏截屏指针" : selected && !selection.IntersectsWith(CursorArea) ?
                "指针在选区外，请调整选区" : "已显示截屏时的指针 · 蓝圈仅用于定位");
        }

        private void ClearReplay()
        {
            replayVersion++;
            replayImage = null; historyIndex = -1; beforeReplay = Rect.Empty;
            DismissFeedback();
            cursorLayer.Visibility = includeCursor ? Visibility.Visible : Visibility.Collapsed;
        }

        private Rect replayMonitor;
        private ScaleTransform ReplayScale()
        {
            return new ScaleTransform(selection.Width / replayImage.PixelWidth, selection.Height / replayImage.PixelHeight);
        }

        private void ReturnToLive()
        {
            if (annotations != null && annotations.HasAnnotations) { Notice("请先保存或撤销标注"); return; }
            var original = beforeReplay;
            Reset();
            if (!original.IsEmpty) SetSelection(original);
        }

        private Rect ReplayLocation(CaptureHistory.Entry entry, BitmapSource image, Rect monitor)
        {
            if (!entry.Area.IsEmpty)
            {
                Rect location = entry.Area;
                location.Offset(-screen.Bounds.Left, -screen.Bounds.Top);
                if (new Rect(0, 0, stage.Width, stage.Height).Contains(location)) return location;
            }
            // Stored PNGs from earlier runs have no recorded position. Fit only
            // their preview; the editor and all output paths keep the source pixels.
            double scale = Math.Min(1, Math.Min(Math.Max(1, monitor.Width - 36) / image.PixelWidth,
                Math.Max(1, monitor.Height - 150) / image.PixelHeight));
            double w = Math.Max(1, Math.Floor(image.PixelWidth * scale));
            double h = Math.Max(1, Math.Floor(image.PixelHeight * scale));
            return new Rect(Math.Round(monitor.Left + (monitor.Width - w) / 2),
                Math.Round(monitor.Top + (monitor.Height - h) / 2), w, h);
        }

        private async void Replay(int step)
        {
            if (closed || finishing || dragging || imageText != null || pickingColor) return;
            if (annotations != null && annotations.HasAnnotations) { Notice("请先保存或撤销标注"); return; }
            int version = ++replayVersion;
            int i = historyIndex + step;
            if (historyIndex < 0) { i = 0; step = 1; }
            if (i < 0) { ReturnToLive(); return; }
            var monitor = MonitorAtPointer();
            if (historyLoad == null || historyIndex < 0 && historyLoad.IsCompleted)
            {
                Notice("正在读取截图历史…");
                historyLoad = history.SnapshotAsync();
            }
            try
            {
                var items = await historyLoad;
                if (closed || version != replayVersion) return;
                while (i >= 0 && i < items.Count)
                {
                    var entry = items[i];
                    var image = await Task.Run(delegate { return entry.Read(); });
                    if (closed || version != replayVersion || dragging || finishing || pickingColor || imageText != null ||
                        annotations != null && (annotations.HasAnnotations || annotations.IsTextEditing)) return;
                    if (image == null || !entry.Area.IsEmpty && (image.PixelWidth != entry.Area.Width || image.PixelHeight != entry.Area.Height))
                    {
                        i += step; continue;
                    }
                    var location = ReplayLocation(entry, image, monitor);
                    var previous = historyIndex < 0 ? selection : beforeReplay;
                    Reset();
                    beforeReplay = previous;
                    historyIndex = i; replayImage = image; replayItems = items; replayMonitor = monitor;
                    cursorLayer.Visibility = Visibility.Collapsed;
                    var preview = new Image { Source = image, Width = location.Width, Height = location.Height, IsHitTestVisible = false, Stretch = Stretch.Fill };
                    Place(preview, location.Left, location.Top);
                    selectionLayer.Children.Add(preview);
                    SetSelection(location);
                    return;
                }
                if (i < 0) { ReturnToLive(); return; }
                Notice(items.Count == 0 ? "还没有可回放的截图" : "没有更多可回放的截图");
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is ObjectDisposedException)) throw;
                if (closed || version != replayVersion) return;
                historyLoad = null;
                Notice("无法读取截图历史，请重试");
            }
        }
    }
}
