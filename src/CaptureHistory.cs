using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Snapline
{
    // Remember exact positions within this session. Older shelf images have no
    // coordinates and are placed on the active monitor only when requested.
    internal sealed class CaptureHistory
    {
        private readonly Store store;
        internal CaptureHistory(Store store = null) { this.store = store; }
        internal sealed class Entry
        {
            internal Rect Area;
            internal string Path;
            internal DateTime RecordedUtc;
            internal WeakReference Pin;
            internal BitmapSource Read()
            {
                if (Pin != null) return Pin.Target as BitmapSource;
                try
                {
                    // A deleted or overwritten export is no longer this capture.
                    var file = new FileInfo(Path);
                    if (!file.Exists || file.LastWriteTimeUtc > RecordedUtc) return null;
                    return Store.ReadImage(Path);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (NotSupportedException) { }
                catch (FileFormatException) { }
                catch (ArgumentException) { }
                catch (System.Runtime.InteropServices.COMException) { }
                return null;
            }
        }
        private readonly List<Entry> entries = new List<Entry>();
        private readonly List<Rect> areas = new List<Rect>();
        internal int Count { get { return entries.Count; } }
        internal async System.Threading.Tasks.Task<List<Entry>> SnapshotAsync()
        {
            var list = new List<Entry>(entries);
            if (store == null) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in list)
                if (entry.Path != null) seen.Add(entry.Path);
            foreach (string path in await store.RecentPathsAsync())
                if (seen.Add(path))
                    list.Add(new Entry { Area = Rect.Empty, Path = path, RecordedUtc = DateTime.UtcNow });
            return list;
        }

        internal void Add(System.Drawing.Rectangle desktop, Rect area, string path, BitmapSource pin = null)
        {
            if (!area.IsEmpty)
            {
                area.Offset(desktop.Left, desktop.Top);
                areas.Remove(area);
                areas.Insert(0, area);
                if (areas.Count > 20) areas.RemoveAt(20);
            }
            if (pin == null && path == null) return;
            entries.Insert(0, new Entry { Area = area, Path = path, RecordedUtc = DateTime.UtcNow,
                Pin = pin == null ? null : new WeakReference(pin) });
            if (entries.Count > 20) entries.RemoveAt(20);
        }

        internal Rect NextArea(System.Drawing.Rectangle desktop, ref int index, int step)
        {
            for (int count = 0; count < areas.Count; count++)
            {
                index = index < 0 ? 0 : (index + step + areas.Count) % areas.Count;
                var area = areas[index];
                area.Offset(-desktop.Left, -desktop.Top);
                if (new Rect(0, 0, desktop.Width, desktop.Height).Contains(area)) return area;
            }
            return Rect.Empty;
        }
    }
}
