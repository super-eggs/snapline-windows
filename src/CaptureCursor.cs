using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Snapline
{
    internal sealed partial class ScreenCapture
    {
        internal BitmapSource CursorPatch;
        internal Int32Rect CursorBounds;

        // The desktop bitmap has already been copied out of the DIB. Draw onto
        // the disposable DIB so even monochrome/XOR cursors use the right pixels.
        private void CaptureCursor(IntPtr dc, IntPtr pixels, int stride)
        {
            var cursor = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
            IconInfo icon;
            if (!GetCursorInfo(ref cursor) || (cursor.Flags & 1) == 0 || !GetIconInfo(cursor.Handle, out icon)) return;
            try
            {
                BitmapInfo info;
                bool mono = icon.Color == IntPtr.Zero;
                if (GetObject(mono ? icon.Mask : icon.Color, Marshal.SizeOf(typeof(BitmapInfo)), out info) == 0) return;
                int left = cursor.Point.X - Bounds.Left - icon.X, top = cursor.Point.Y - Bounds.Top - icon.Y;
                int width = info.Width, height = mono ? info.Height / 2 : info.Height;
                if (width <= 0 || height <= 0) return;
                var rect = PixelRect(new Rect(left, top, width, height), Bounds.Width, Bounds.Height);
                if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0 ||
                    !DrawIconEx(dc, left, top, cursor.Handle, width, height, 0, IntPtr.Zero, 3) || !GdiFlush()) return;
                int row = rect.Width * 4;
                var data = new byte[row * rect.Height];
                for (int y = 0; y < rect.Height; y++)
                    Marshal.Copy(IntPtr.Add(pixels, (rect.Y + y) * stride + rect.X * 4), data, y * row, row);
                CursorPatch = BitmapSource.Create(rect.Width, rect.Height, 96, 96, PixelFormats.Bgr32, null, data, row);
                CursorPatch.Freeze();
                CursorBounds = rect;
            }
            finally
            {
                if (icon.Color != IntPtr.Zero) DeleteObject(icon.Color);
                if (icon.Mask != IntPtr.Zero) DeleteObject(icon.Mask);
            }
        }

        internal BitmapSource Crop(Int32Rect rect, bool includeCursor)
        {
            BitmapSource source = Image;
            if (rect.Width != Image.PixelWidth || rect.Height != Image.PixelHeight)
            {
                source = new CroppedBitmap(Image, rect);
                source.Freeze();
            }
            if (!includeCursor || CursorPatch == null) return source;
            Int32Rect patch = CursorBounds;
            int x = patch.X - rect.X, y = patch.Y - rect.Y;
            if (x >= rect.Width || y >= rect.Height || x + patch.Width <= 0 || y + patch.Height <= 0) return source;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(source, new Rect(0, 0, rect.Width, rect.Height));
                dc.DrawImage(CursorPatch, new Rect(x, y, patch.Width, patch.Height));
            }
            var result = new RenderTargetBitmap(rect.Width, rect.Height, 96, 96, PixelFormats.Pbgra32);
            result.Render(visual); result.Freeze();
            return result;
        }

        [StructLayout(LayoutKind.Sequential)] private struct CursorInfo { internal int Size, Flags; internal IntPtr Handle; internal Native.Point Point; }
        [StructLayout(LayoutKind.Sequential)] private struct IconInfo { internal int IsIcon, X, Y; internal IntPtr Mask, Color; }
        [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { internal int Type, Width, Height, Bytes; internal short Planes, Bits; internal IntPtr Data; }
        [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr cursor, out IconInfo icon);
        [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObject(IntPtr handle, int size, out BitmapInfo info);
        [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr cursor, int width, int height, int step, IntPtr brush, int flags);
    }
}
