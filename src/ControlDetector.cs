using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Accessibility;

namespace Snapline
{
    internal delegate List<Rect> ControlLookup(CaptureTarget target, Point point, System.Drawing.Rectangle desktop,
        Func<Rect, bool> needParents, Func<bool> cancelled);

    internal static class ControlDetector
    {
        private static readonly Guid AccessibleId = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");

        // Query the recorded underlying HWND: point lookup on the desktop would hit our capture overlay.
        internal static List<Rect> Find(CaptureTarget target, Point point, System.Drawing.Rectangle desktop,
            Func<Rect, bool> needParents = null, Func<bool> cancelled = null)
        {
            if (cancelled != null && cancelled()) return null;
            if (target.Handle == IntPtr.Zero) return new List<Rect> { target.Bounds };
            var rectangles = new List<Rect>();
            int initialized = CoInitializeEx(IntPtr.Zero, 0);
            if (initialized < 0) Marshal.ThrowExceptionForHR(initialized);
            try
            {
                int x = desktop.Left + (int)point.X, y = desktop.Top + (int)point.Y;
                IntPtr window = target.Handle;
                // HWND children are needed for native controls; accessible children need not have an HWND.
                for (int depth = 0; depth < 32; depth++)
                {
                    var client = new Native.Point { X = x, Y = y };
                    if (!ScreenToClient(window, ref client)) break;
                    IntPtr child = ChildWindowFromPointEx(window, client, 5); // Skip invisible/transparent windows.
                    if (child == IntPtr.Zero || child == window) break;
                    window = child;
                }
                if (cancelled != null && cancelled()) return null;
                Guid iid = AccessibleId;
                IAccessible current;
                if (AccessibleObjectFromWindow(window, 0, ref iid, out current) < 0 || current == null)
                    return new List<Rect> { target.Bounds };
                var clock = Stopwatch.StartNew();
                int childId = 0;
                for (int depth = 0; depth < 32 && clock.ElapsedMilliseconds < 250; depth++)
                {
                    if (cancelled != null && cancelled()) return null;
                    object hit = current.accHitTest(x, y);
                    var next = hit as IAccessible;
                    if (next == null && hit is int && (int)hit != 0)
                    {
                        childId = (int)hit;
                        try { next = current.get_accChild(childId) as IAccessible; }
                        catch (Exception ex)
                        {
                            // Simple MSAA children have an ID and bounds but may not expose an object.
                            if (!(ex is COMException || ex is NotImplementedException || ex is ArgumentException || ex is InvalidCastException)) throw;
                        }
                    }
                    if (next == null || ReferenceEquals(current, next)) break;
                    current = next; childId = 0;
                }
                Rect root = target.Bounds;
                root.Offset(desktop.Left, desktop.Top);
                for (int depth = 0; current != null && depth < 32; depth++)
                {
                    if (cancelled != null && cancelled()) return null;
                    Rect raw = ReadBounds(current, childId);
                    // Don't walk out to the desktop or make the first highlight wait for accParent.
                    if (raw.Contains(root)) break;
                    AddCandidate(rectangles, raw, target.Bounds, point, desktop);
                    if (needParents != null && rectangles.Count > 0)
                    {
                        if (!needParents(rectangles[0])) return null;
                        needParents = null;
                    }
                    if (clock.ElapsedMilliseconds >= 250) break;
                    if (cancelled != null && cancelled()) return null;
                    if (childId != 0) childId = 0;
                    else current = current.accParent as IAccessible;
                }
            }
            catch (Exception ex)
            {
                // Providers may disappear, deny access or omit MSAA members. Window selection still works.
                if (!(ex is COMException || ex is UnauthorizedAccessException || ex is NotImplementedException || ex is ArgumentException || ex is InvalidCastException)) throw;
            }
            finally { CoUninitialize(); }
            rectangles.Add(target.Bounds);
            return rectangles;
        }

        private static Rect ReadBounds(IAccessible accessible, int childId)
        {
            try
            {
                int x, y, width, height;
                object state = accessible.get_accState(childId);
                if (state is int && ((int)state & 0x18000) != 0) return Rect.Empty; // Invisible or offscreen.
                accessible.accLocation(out x, out y, out width, out height, childId);
                if (width > 1 && height > 1) return new Rect(x, y, width, height);
            }
            catch (Exception ex)
            {
                if (!(ex is COMException || ex is NotImplementedException || ex is ArgumentException || ex is InvalidCastException)) throw;
            }
            return Rect.Empty;
        }

        private static void AddCandidate(List<Rect> result, Rect rect, Rect window, Point point, System.Drawing.Rectangle desktop)
        {
            if (rect.IsEmpty) return;
            rect.Offset(-desktop.Left, -desktop.Top); rect.Intersect(window);
            var pixels = ScreenCapture.PixelRect(rect, desktop.Width, desktop.Height);
            if (pixels.Width < 2 || pixels.Height < 2) return;
            rect = new Rect(pixels.X, pixels.Y, pixels.Width, pixels.Height);
            if (!rect.Contains(point) || rect == window) return;
            if (result.Count > 0 && (rect == result[result.Count - 1] || !rect.Contains(result[result.Count - 1]))) return;
            result.Add(rect);
        }

        internal static List<Rect> Normalize(IEnumerable<Rect> rectangles, Rect window, Point point, System.Drawing.Rectangle desktop)
        {
            var result = new List<Rect>();
            foreach (Rect value in rectangles) AddCandidate(result, value, window, point, desktop);
            result.Add(window);
            return result;
        }

        [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint model);
        [DllImport("ole32.dll")] private static extern void CoUninitialize();
        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint objectId, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible accessible);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref Native.Point point);
        [DllImport("user32.dll")] private static extern IntPtr ChildWindowFromPointEx(IntPtr hwnd, Native.Point point, uint flags);
    }
}
