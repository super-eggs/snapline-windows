using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Snapline
{
    // Capture-specific styling. Preview and pinned images keep their original theme.
    internal static class CaptureUi
    {
        internal static readonly Brush Blue = Ui.Brush(33, 133, 230);
        internal static readonly Brush Paper = Ui.Brush(243, 243, 243);
        private static readonly Brush Ink = Ui.Brush(48, 49, 51);
        private static readonly Brush Active = Ui.Brush(203, 228, 253);
        private static readonly Brush Rule = Ui.Brush(149, 149, 149);

        internal static Border Divider()
        {
            return new Border { Width = 1, Height = 14, Margin = new Thickness(2, 0, 2, 0),
                Background = Rule, VerticalAlignment = VerticalAlignment.Center };
        }

        internal static void Select(Button button, bool active)
        {
            button.Background = active ? Active : Brushes.Transparent;
            button.BorderBrush = active ? Blue : Brushes.Transparent;
            button.Foreground = active ? Ui.Brush(9, 89, 166) : Ink;
        }

        internal static Button Button(string icon, string tip, Action action)
        {
            var button = Ui.CompactIconButton(icon, tip, action);
            button.Template = Ui.CaptureTemplate;
            button.Padding = new Thickness(0);
            Select(button, false);
            var path = (Path)button.Content;
            path.StrokeThickness = 1.2;
            path.Width = path.Height = 15;
            bool fill = false;
            string data = null;
            switch (icon)
            {
                case "shapes": data = "M6,12 H1 V2 H13 V6 M17,10 A5,3.5 0 1 1 7,10 A5,3.5 0 1 1 17,10Z"; break;
                case "arrows": data = "M1,13 L6,8 10,11 17,3 M13,4 L17,3 16,7 15,5Z"; break;
                case "marker": data = "M12,1 L18,7 10,15 4,9Z M5,10 L2,14 5,17 9,14 M2,14 L0,18 5,17 M11,3 L16,8"; break;
                case "pen": data = "M1,17 L2,13 12,3 15,6 5,16 Z M3,12 L6,15 M14,1 L17,4"; break;
                case "mosaic": data = "M1,1 H17 V17 H1Z M2,2 H9 V9 H2Z M9,9 H16 V16 H9Z"; fill = true; break;
                case "eraser": data = "M1,11 L11,1 18,8 8,18Z M3,11 L7,7 12,12 8,16Z"; fill = true; break;
                case "text": data = "M2,1 H16 V3 H10 V17 H8 V3 H2Z"; fill = true; break;
                case "undo": data = "M1,7 L8,0 V4 Q19,5 14,18 Q15,10 8,10 V14Z"; fill = true; break;
                case "redo": data = "M17,7 L10,0 V4 Q-1,5 4,18 Q3,10 10,10 V14Z"; fill = true; break;
                case "close": data = "M3,3 L13,13 M3,13 L13,3"; path.Width = path.Height = 11; break;
                case "pin": data = "M7,0 L17,10 14,10 10,13 10,17 6,13 0,18 5,12 1,8 5,8 8,3Z"; fill = true; break;
                case "save": data = "M1,1 H14 L17,4 V17 H1Z M5,2 V7 H12 V2Z M4,10 H14 V16 H4Z M9,3 H11 V6 H9Z"; fill = true; break;
                case "check": data = "M5,3 H16 V17 H5Z M4,14 H2 V1 H13 V2"; path.Width = path.Height = 14; break;
            }
            if (data != null) path.Data = Geometry.Parse(data);
            if (fill)
            {
                path.Stroke = null;
                path.SetBinding(Shape.FillProperty, new Binding("Foreground") { Source = button });
            }
            return button;
        }

        internal static Button CommandButton(string text, string tip, Action action)
        {
            var button = Ui.Button(text, tip, action);
            button.Background = Ui.Brush(62, 67, 73);
            button.BorderBrush = Ui.Brush(130, 137, 145);
            button.Foreground = Brushes.White;
            button.Focusable = false;
            button.MinHeight = 26; button.Height = 26; button.MinWidth = 50;
            button.Margin = new Thickness(0, 0, 5, 0); button.Padding = new Thickness(6, 0, 6, 0);
            button.FontSize = 13;
            return button;
        }
        internal sealed class ShortcutHelp : Border
        {
            private readonly StackPanel hover = new StackPanel(), edit = new StackPanel(), actions = new StackPanel();
            internal ShortcutHelp(Button cursor, Action previous, Action next)
            {
                AddRow(hover, "W A S D", "将鼠标指针移动 1 像素");
                AddRow(hover, "Tab", "切换检测窗口/检测界面元素");
                AddRow(hover, "Ctrl A", "设置截屏区域为当前屏幕/全屏");
                AddRow(hover, "R / Shift R", "使用上一次截屏的区域");
                AddRow(edit, "Enter", "复制截图并收进晾衣绳");
                AddRow(edit, "Ctrl T", "贴到屏幕");
                AddRow(edit, "Ctrl S", "另存为 PNG");
                AddRow(edit, "C", "取色器");
                AddRow(edit, "右键", "重新框选，右击工具栏看选项");
                AddRow(edit, "Esc", "取消截图");
                AddRow(actions, ", .", "回放截图历史", CommandButton("上一张", "回放更早的截图（逗号 / PageUp）", previous),
                    CommandButton("下一张", "回放更新的截图（句号 / PageDown）", next));
                AddRow(actions, "` / !", null, cursor);
                Tag = "shortcut-help";
                Child = new StackPanel { Children = { hover, edit, actions } };
                Background = new SolidColorBrush(Color.FromArgb(159, 31, 31, 31));
                Padding = new Thickness(0, 7, 10, 7);
                MinWidth = 326;
                SnapsToDevicePixels = UseLayoutRounding = true;
            }

            internal void ShowRows(bool selected, bool compact)
            {
                hover.Visibility = selected ? Visibility.Collapsed : Visibility.Visible;
                edit.Visibility = selected && !compact ? Visibility.Visible : Visibility.Collapsed;
                // Placement needs the new size now, before WPF's next layout pass.
                if (!Child.IsMeasureValid) InvalidateMeasure();
                Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            }

            internal double ActionHeight { get { return (actions.DesiredSize.Height + Padding.Bottom) * LayoutTransform.Value.M22; } }
        }
        private static void AddRow(Panel panel, string keys, string text, params Button[] actions)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 30 };
            var caps = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(new Border { Width = 102, Child = caps });
            foreach (string key in keys.Split(' '))
            {
                var label = new TextBlock { Text = key, Foreground = Brushes.White, FontSize = 13, FontFamily = Ui.Font,
                    TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                caps.Children.Add(new Border { Child = label, Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(3, 0, 3, 0),
                    BorderBrush = key == "/" ? Brushes.Transparent : Ui.Brush(197, 197, 197),
                    BorderThickness = new Thickness(key == "/" ? 0 : 1), MinWidth = key == "/" ? 6 : 18, Height = 19,
                    VerticalAlignment = VerticalAlignment.Center });
            }
            if (text != null)
                row.Children.Add(new TextBlock { Text = text, FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 15, Foreground = Brushes.White,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
            if (actions.Length > 0)
            {
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(text == null ? 12 : 6, 0, 0, 0) };
                foreach (var button in actions)
                {
                    if (actions.Length > 1)
                    {
                        button.MinWidth = 46;
                        button.Padding = new Thickness(3, 0, 3, 0);
                    }
                    buttons.Children.Add(button);
                }
                row.Children.Add(buttons);
            }
            panel.Children.Add(row);
        }
    }
}
