using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Snapline
{
    // A bounded, stable-file scanner also survives dropped FileSystemWatcher events.
    internal sealed class FolderCollector : IDisposable
    {
        private readonly string folder;
        private readonly Func<string, Task<bool>> received;
        private readonly Action<string> error;
        private readonly HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Pending> pending = new Dictionary<string, Pending>(StringComparer.OrdinalIgnoreCase);
        private const int StableDelay = 60;
        private Timer timer, wake;
        private FileSystemWatcher watcher;
        private readonly object schedule = new object();
        private DateTime nextWake = DateTime.MaxValue;
        private bool initialized;
        private volatile bool disposed;
        private int scanning;
        private sealed class Pending
        {
            internal long Length;
            internal DateTime Modified, RetryAfter, StableAfter;
            internal int Attempts;
            internal bool Exhausted;
        }
        internal static bool IsImage(string path)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            return extension == ".png" || extension == ".jpg" || extension == ".jpeg" || extension == ".bmp" || extension == ".gif" || extension == ".tif" || extension == ".tiff";
        }
        internal FolderCollector(string path, Func<string, Task<bool>> received, Action<string> error)
        {
            folder = path; this.received = received; this.error = error;
        }
        internal void Start()
        {
            // Establish the existing-file baseline before returning; this scan only enumerates paths.
            ScanAsync().GetAwaiter().GetResult();
            wake = new Timer(async delegate
            {
                lock (schedule) nextWake = DateTime.MaxValue;
                await ScanAsync();
            }, null, Timeout.Infinite, Timeout.Infinite);
            try
            {
                watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
                watcher.Created += Changed;
                watcher.Changed += Changed;
                watcher.Renamed += Changed;
                watcher.Deleted += Changed;
                watcher.Error += delegate
                {
                    // The directory may have been deleted or disconnected. Continue
                    // polling at the original rate if notifications are no longer reliable.
                    lock (schedule)
                        if (!disposed && timer != null) timer.Change(700, 700);
                    ScheduleScan(1);
                };
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                if (!(ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException
                    || ex is System.ComponentModel.Win32Exception)) throw;
                if (watcher != null) watcher.Dispose();
                watcher = null;
            }
            // Cover the gap between baseline and subscription, dropped events and
            // initially missing folders. No recurring 700 ms full scan when watching.
            int fallback = watcher == null ? 700 : 10000;
            timer = new Timer(async delegate { await ScanAsync(); }, null, fallback, fallback);
            ScheduleScan(1);
        }
        private void Changed(object sender, FileSystemEventArgs args)
        {
            if (IsImage(args.FullPath) || args is RenamedEventArgs) ScheduleScan(1);
        }
        private void ScheduleScan(int delay)
        {
            lock (schedule)
            {
                if (disposed || wake == null) return;
                DateTime due = DateTime.UtcNow.AddMilliseconds(delay);
                if (due >= nextWake) return;
                nextWake = due;
                wake.Change(delay, Timeout.Infinite);
            }
        }
        internal async Task ScanAsync(DateTime? scanTime = null)
        {
            if (disposed) return;
            if (Interlocked.CompareExchange(ref scanning, 1, 0) != 0) { ScheduleScan(StableDelay); return; }
            try
            {
                if (disposed) return;
                DateTime now = scanTime ?? DateTime.UtcNow;
                // An initially absent Screenshots directory must not swallow its
                // first screenshot when Windows creates the directory later.
                if (!Directory.Exists(folder)) { initialized = true; return; }
                try
                {
                    var present = new HashSet<string>(Directory.EnumerateFiles(folder).Where(IsImage), StringComparer.OrdinalIgnoreCase);
                    if (!initialized)
                    {
                        known.UnionWith(present);
                        initialized = true;
                        return; // Never ingest a user's existing image library on startup.
                    }
                    known.RemoveWhere(x => !present.Contains(x));
                    foreach (string removed in pending.Keys.Where(x => !present.Contains(x)).ToArray()) pending.Remove(removed);
                    foreach (string file in present)
                    {
                        if (disposed) return;
                        if (known.Contains(file)) continue;
                        var info = new FileInfo(file);
                        Pending candidate;
                        if (!pending.TryGetValue(file, out candidate) || candidate.Length != info.Length || candidate.Modified != info.LastWriteTimeUtc)
                        {
                            pending[file] = new Pending { Length = info.Length, Modified = info.LastWriteTimeUtc,
                                StableAfter = wake == null ? DateTime.MinValue : DateTime.UtcNow.AddMilliseconds(StableDelay) };
                            ScheduleScan(StableDelay);
                            continue;
                        }
                        if (candidate.Exhausted || info.Length == 0) continue;
                        DateTime due = candidate.StableAfter > candidate.RetryAfter ? candidate.StableAfter : candidate.RetryAfter;
                        if (now < due)
                        {
                            ScheduleScan((int)Math.Min(60000, Math.Ceiling((due - now).TotalMilliseconds)));
                            continue;
                        }
                        try
                        {
                            // Added and duplicate are both acknowledged only after the store finishes.
                            await received(file);
                            known.Add(file); pending.Remove(file);
                        }
                        catch (Exception ex)
                        {
                            bool temporary = ex is IOException || ex is UnauthorizedAccessException;
                            if (candidate.Attempts < 12 && ++candidate.Attempts == 12)
                            {
                                error(temporary ? "有一张图片仍未保存，请检查磁盘空间与权限；每分钟继续尝试。" : "有一张图片无法读取，可稍后手动导入。");
                            }
                            if (candidate.Attempts >= 12)
                            {
                                candidate.Exhausted = !temporary;
                                candidate.RetryAfter = now.AddMinutes(1);
                            }
                            else if (wake != null) candidate.RetryAfter = now.AddMilliseconds(700);
                            if (!candidate.Exhausted) ScheduleScan(candidate.Attempts >= 12 ? 60000 : 700);
                        }
                    }
                }
                catch (IOException) { error("截图文件夹暂时不可读，正在等待恢复。"); }
                catch (UnauthorizedAccessException) { error("无法访问截图文件夹，请在托盘中重新选择。"); }
            }
            finally { Interlocked.Exchange(ref scanning, 0); }
        }
        public void Dispose()
        {
            lock (schedule)
            {
                disposed = true;
                if (timer != null) timer.Dispose();
                if (wake != null) wake.Dispose();
            }
            if (watcher != null) watcher.Dispose();
        }
    }
}
