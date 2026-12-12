using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Snapline
{
    internal enum WindowLayer { Top = 0, Normal = 1, Bottom = 2 }
    [DataContract] internal sealed class Settings
    {
        [DataMember] public bool ClipboardEnabled = true;
        [DataMember] public bool WatchEnabled = true;
        [DataMember] public string WatchFolder = Native.ScreenshotFolder();
        [DataMember] public WindowLayer Layer = WindowLayer.Top;
        [DataMember] public string CaptureHotkey = "F1";
        [DataMember] public string PinHotkey = "F3";
        [DataMember] public string TogglePinsHotkey = "Shift+F3";
        [DataMember] public bool ShelfHoverEnabled = true;

        [OnDeserializing]
        private void SetDeserializationDefaults(StreamingContext context)
        {
            ShelfHoverEnabled = true;
        }
    }
    internal sealed class Shot
    {
        public string Path;
        public BitmapSource Image;
        public string Fingerprint;
        internal long Length;
        public DateTime Created;
    }
    internal sealed class Store
    {
        internal const int Limit = 60;
        internal const int CardWidth = 180, CardHeight = 120;
        private static readonly Lazy<double> DisplayScale = new Lazy<double>(Native.MaxDisplayScale);
        private const int ThumbnailBatch = 12;
        internal readonly string Root;
        internal readonly string Inbox;
        internal readonly List<Shot> Items = new List<Shot>();
        internal Settings Settings;
        private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        private ImageWorker worker;
        private Task tail = Task.FromResult(true);
        private bool stopping, historyPending;
        private sealed class Capture
        {
            internal ArraySegment<byte> Png;
            internal string Fingerprint;
            internal BitmapSource Thumbnail;
            internal void Write(string path)
            {
                using (var file = File.Create(path)) file.Write(Png.Array, Png.Offset, Png.Count);
            }
        }
        private Capture pendingClipboard;
        internal bool HasPendingClipboard { get { return pendingClipboard != null; } }
        internal bool ThumbnailsPending { get; private set; }
        internal event Action Changed;
        internal event Action LayerChanged;
        internal void SetLayer(WindowLayer layer)
        {
            Settings.Layer = layer; SaveSettings();
            if (LayerChanged != null) LayerChanged();
        }
        internal event Action<string> Error;
        internal Store(string root, bool load = true, bool deferHistory = false)
        {
            Root = System.IO.Path.GetFullPath(root);
            Inbox = System.IO.Path.Combine(Root, "inbox");
            Directory.CreateDirectory(Inbox);
            Settings = new Settings();
            string config = System.IO.Path.Combine(Root, "settings.json");
            if (File.Exists(config))
            {
                try
                {
                    using (var stream = File.OpenRead(config))
                        Settings = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
                    if (Settings == null) Settings = new Settings();
                    if (!Enum.IsDefined(typeof(WindowLayer), Settings.Layer)) Settings.Layer = WindowLayer.Top;
                    if (string.IsNullOrWhiteSpace(Settings.CaptureHotkey)) Settings.CaptureHotkey = "F1";
                    if (string.IsNullOrWhiteSpace(Settings.PinHotkey)) Settings.PinHotkey = "F3";
                    if (string.IsNullOrWhiteSpace(Settings.TogglePinsHotkey)) Settings.TogglePinsHotkey = "Shift+F3";
                }
                catch (Exception) { Settings = new Settings(); }
            }
            historyPending = ThumbnailsPending = deferHistory;
            if (load && !deferHistory) Items.AddRange(LoadShots(true));
        }
        private List<Shot> LoadShots(bool thumbnails)
        {
            // The inbox can contain years of files. Retain only the newest 60
            // directory entries, preserving enumeration order for equal timestamps.
            var latest = new List<FileInfo>(Limit + 1);
            foreach (var file in new DirectoryInfo(Inbox).EnumerateFiles("*.png"))
            {
                var modified = file.LastWriteTimeUtc;
                if (latest.Count == Limit && modified <= latest[Limit - 1].LastWriteTimeUtc) continue;
                int start = 0, end = latest.Count;
                while (start < end)
                {
                    int mid = (start + end) / 2;
                    if (modified > latest[mid].LastWriteTimeUtc) end = mid;
                    else start = mid + 1;
                }
                latest.Insert(start, file);
                if (latest.Count > Limit) latest.RemoveAt(Limit);
            }
            var shots = new List<Shot>();
            foreach (var file in latest)
            {
                try
                {
                    // Directory enumeration already provides length and write time. The
                    // resident path only hashes possible duplicates, never all 60 PNGs.
                    shots.Add(new Shot { Path = file.FullName, Length = file.Length, Created = file.LastWriteTime,
                        Image = thumbnails ? ReadImage(file.FullName, true) : null,
                        Fingerprint = thumbnails ? FileHash(file.FullName) : null });
                }
                catch (Exception) { }
            }
            return shots;
        }
        private static string FileHash(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
        }
        private static string TryFileHash(string path)
        {
            try { return FileHash(path); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
        private async Task<bool> IsDuplicateAsync(Capture capture)
        {
            if (historyPending) await ReadHistoryAsync(false);
            if (Items.Any(s => s.Fingerprint == capture.Fingerprint)) return true;
            var candidates = Items.Where(s => s.Fingerprint == null && s.Length == capture.Png.Count).ToArray();
            if (candidates.Length == 0) return false;
            var hashes = await worker.Run(delegate { return candidates.Select(s => TryFileHash(s.Path)).ToArray(); });
            for (int i = 0; i < candidates.Length; ++i)
                if (candidates[i].Fingerprint == null) candidates[i].Fingerprint = hashes[i];
            return Items.Any(s => s.Fingerprint == capture.Fingerprint);
        }
        private void EnsureWorker()
        {
            dispatcher.VerifyAccess();
            if (stopping) throw new InvalidOperationException("图片收集正在退出。");
            if (worker == null) worker = new ImageWorker();
        }
        private async Task<T> Enqueue<T>(Func<Task<T>> action)
        {
            EnsureWorker();
            Task previous = tail;
            var completed = new TaskCompletionSource<bool>();
            tail = completed.Task;
            await previous;
            try { return await action(); }
            finally { completed.SetResult(true); }
        }
        internal Task<bool> LoadAsync()
        {
            return Enqueue(async delegate
            {
                await ReadHistoryAsync(true);
                ThumbnailsPending = false; Notify(); return true;
            });
        }
        private async Task ReadHistoryAsync(bool thumbnails)
        {
            var shots = await worker.Run(delegate { return LoadShots(thumbnails); });
            Items.AddRange(shots); historyPending = false;
        }
        internal Task<bool> LoadThumbnailsAsync()
        {
            return Enqueue(async delegate
            {
                if (!ThumbnailsPending) return true;
                if (historyPending) await ReadHistoryAsync(false);
                var missing = Items.Where(shot => shot.Image == null).ToArray();
                for (int offset = 0; offset < missing.Length; offset += ThumbnailBatch)
                {
                    await ReadThumbnailsAsync(missing.Skip(offset).Take(ThumbnailBatch).ToArray());
                    if (offset + ThumbnailBatch < missing.Length) Notify();
                }
                ThumbnailsPending = false; Notify(); return true;
            });
        }
        private async Task ReadThumbnailsAsync(Shot[] shots)
        {
            var images = await worker.Run(delegate
            {
                var result = new BitmapSource[shots.Length];
                // Bound decoder concurrency and return to the queue between batches
                // so a clipboard snapshot need not wait for 48 more PNGs.
                var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(3, Environment.ProcessorCount) };
                Parallel.For(0, shots.Length, options, i =>
                {
                    try { result[i] = ReadImage(shots[i].Path, true); }
                    catch (Exception) { result[i] = null; }
                });
                return result;
            });
            for (int i = 0; i < shots.Length; i++)
            {
                if (images[i] == null) Items.Remove(shots[i]);
                else shots[i].Image = images[i];
            }
        }
        internal Task<bool> ImportAsync(string path) { return AddAsync(delegate { return ReadImage(path); }); }
        internal Task<bool> AddAsync(Func<BitmapSource> read, bool snapshotImmediately = false, Action<string> stored = null)
        {
            // Snapshot a changing clipboard before waiting behind a batch of file imports.
            Task<BitmapSource> snapshot = null;
            if (snapshotImmediately)
            {
                EnsureWorker();
                snapshot = worker.Run(delegate
                {
                    var image = read();
                    if (image != null) image.Freeze();
                    return image;
                });
            }
            return Enqueue(async delegate
            {
                BitmapSource image = snapshot == null ? null : await snapshot;
                Capture capture = await worker.Run(delegate { return Prepare(snapshot == null ? read() : image); });
                if (capture == null) return false;
                Shot shot;
                try
                {
                    if (await IsDuplicateAsync(capture))
                    {
                        if (stored != null) stored(Items.First(s => s.Fingerprint == capture.Fingerprint).Path);
                        return false;
                    }
                    shot = await PersistAsync(capture);
                }
                catch (IOException) { if (snapshotImmediately) pendingClipboard = capture; throw; }
                catch (UnauthorizedAccessException) { if (snapshotImmediately) pendingClipboard = capture; throw; }
                Publish(shot);
                if (stored != null) stored(shot.Path);
                return true;
            });
        }
        internal Task<bool> RetryClipboardAsync()
        {
            return Enqueue(async delegate
            {
                Capture capture = pendingClipboard;
                if (await IsDuplicateAsync(capture)) { pendingClipboard = null; return false; }
                Shot shot = await PersistAsync(capture);
                pendingClipboard = null;
                Publish(shot); return true;
            });
        }
        internal Task WhenIdleAsync() { return tail; }
        internal async Task StopAsync()
        {
            stopping = true;
            await tail;
            if (worker != null) { worker.Dispose(); worker = null; }
        }
        internal Task<string[]> RecentPathsAsync()
        {
            // Replay only needs file names. Don't decode the whole shelf on the first key press.
            return Enqueue(async delegate
            {
                if (historyPending) await ReadHistoryAsync(false);
                return Items.Select(item => item.Path).ToArray();
            });
        }
        private async Task<Shot> PersistAsync(Capture capture)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return await worker.Run(delegate { return Persist(capture); }); }
                catch (IOException) { if (attempt == 2) throw; }
                catch (UnauthorizedAccessException) { if (attempt == 2) throw; }
                // Keep this snapshot while retrying, even if the clipboard changes meanwhile.
                await Task.Delay(700 * (attempt + 1));
            }
        }
        internal static BitmapSource ReadImage(string path) { return ReadImage(path, false); }
        private static BitmapSource ReadImage(string path, bool thumbnail)
        {
            var info = new FileInfo(path);
            if (info.Length > 80 * 1024 * 1024) throw new NotSupportedException("图片超过 80 MB，请选择较小的图片。");
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, thumbnail ? BitmapCacheOption.None : BitmapCacheOption.OnLoad);
                var frame = decoder.Frames[0];
                if ((long)frame.PixelWidth * frame.PixelHeight > 40000000) throw new NotSupportedException("图片像素过大。");
                if (thumbnail)
                {
                    var image = new BitmapImage();
                    image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                    image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
                    double scale = ThumbnailScale(frame.PixelWidth, frame.PixelHeight, DisplayScale.Value);
                    if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Max(1, (int)Math.Round(frame.PixelWidth * scale));
                    else image.DecodePixelHeight = Math.Max(1, (int)Math.Round(frame.PixelHeight * scale));
                    stream.Position = 0; image.StreamSource = stream; image.EndInit(); image.Freeze();
                    return image;
                }
                frame.Freeze();
                return frame;
            }
        }
        internal static byte[] Encode(BitmapSource image)
        {
            using (var stream = new MemoryStream()) { EncodeTo(image, stream); return stream.ToArray(); }
        }
        private static void EncodeTo(BitmapSource image, Stream stream)
        {
            var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(converted));
            encoder.Save(stream);
        }
        internal static ArraySegment<byte> EncodeBuffer(BitmapSource image)
        {
            // Keep the encoder buffer and its exact length. A large PNG used to
            // allocate another complete byte[] before hashing and persisting it.
            using (var stream = new MemoryStream())
            {
                EncodeTo(image, stream);
                return new ArraySegment<byte>(stream.GetBuffer(), 0, checked((int)stream.Length));
            }
        }
        internal static void SavePng(string path, BitmapSource image)
        {
            var png = EncodeBuffer(image);
            using (var file = File.Create(path)) file.Write(png.Array, png.Offset, png.Count);
        }
        internal static string Hash(byte[] bytes)
        {
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "");
        }
        internal static double ThumbnailScale(int width, int height, double displayScale)
        {
            // The card uses DIPs. Keep enough physical pixels for every attached
            // display, bounded by the old 420 px limit and the original resolution.
            double fit = Math.Min((double)CardWidth / width, (double)CardHeight / height);
            return Math.Min(1, Math.Min(displayScale * fit, 420.0 / Math.Max(width, height)));
        }
        private static BitmapSource Thumbnail(BitmapSource image)
        {
            double scale = ThumbnailScale(image.PixelWidth, image.PixelHeight, DisplayScale.Value);
            BitmapSource resized = new TransformedBitmap(image, new System.Windows.Media.ScaleTransform(scale, scale));
            if (resized.Format != System.Windows.Media.PixelFormats.Bgra32)
                resized = new FormatConvertedBitmap(resized, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            int stride = resized.PixelWidth * 4;
            byte[] pixels = new byte[stride * resized.PixelHeight];
            resized.CopyPixels(pixels, stride, 0);
            // Detach from the decoder/transform so 60 thumbnails cannot retain 60 full images.
            var thumb = BitmapSource.Create(resized.PixelWidth, resized.PixelHeight, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, stride);
            thumb.Freeze(); return thumb;
        }
        internal bool Import(string path) { return Add(ReadImage(path)); }
        internal bool Add(BitmapSource image)
        {
            Capture capture = Prepare(image);
            if (capture == null) return false;
            if (historyPending) { Items.AddRange(LoadShots(false)); historyPending = false; }
            foreach (var item in Items)
            {
                if (item.Fingerprint == null && item.Length == capture.Png.Count) item.Fingerprint = TryFileHash(item.Path);
                if (item.Fingerprint == capture.Fingerprint) return false;
            }
            Publish(Persist(capture)); return true;
        }
        private static Capture Prepare(BitmapSource image)
        {
            if (image == null) return null;
            if ((long)image.PixelWidth * image.PixelHeight > 40000000) throw new NotSupportedException("图片像素过大。");
            var png = EncodeBuffer(image);
            string fingerprint;
            using (var hash = SHA256.Create())
                fingerprint = BitConverter.ToString(hash.ComputeHash(png.Array, png.Offset, png.Count)).Replace("-", "");
            return new Capture { Png = png, Fingerprint = fingerprint, Thumbnail = Thumbnail(image) };
        }
        private Shot Persist(Capture capture)
        {
            string name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".png";
            string destination = System.IO.Path.Combine(Inbox, name);
            string temp = destination + ".tmp";
            try { capture.Write(temp); File.Move(temp, destination); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return new Shot { Path = destination, Length = capture.Png.Count, Image = capture.Thumbnail, Fingerprint = capture.Fingerprint, Created = DateTime.Now };
        }
        private void Publish(Shot shot)
        {
            Items.Insert(0, shot);
            // Keep a bounded shelf, but never silently delete old captures.
            while (Items.Count > Limit) Items.RemoveAt(Items.Count - 1);
            Notify();
        }
        internal bool Remove(Shot shot)
        {
            // Only the app-owned copy can be removed; imported source files are untouched.
            if (!Items.Contains(shot) || !Owns(shot.Path)) return false;
            File.Delete(shot.Path);
            Items.Remove(shot);
            Notify();
            return true;
        }
        internal bool Owns(string path)
        {
            return string.Equals(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)), Inbox, StringComparison.OrdinalIgnoreCase);
        }
        internal void Replace(Shot shot, BitmapSource edited)
        {
            if (!Items.Contains(shot) || !Owns(shot.Path)) return;
            Capture capture = Prepare(edited);
            string temp = shot.Path + ".edit";
            capture.Write(temp);
            File.Replace(temp, shot.Path, null);
            PublishReplacement(shot, capture);
        }
        internal Task<bool> ReplaceAsync(Shot shot, BitmapSource edited)
        {
            return Enqueue(async delegate
            {
                if (!Items.Contains(shot) || !Owns(shot.Path)) throw new IOException("截图已离开晾衣绳。");
                string path = shot.Path;
                string temp = path + ".edit-" + Guid.NewGuid().ToString("N");
                try
                {
                    Capture capture = await worker.Run(delegate
                    {
                        Capture prepared = Prepare(edited);
                        prepared.Write(temp);
                        return prepared;
                    });
                    if (!Items.Contains(shot)) throw new IOException("截图已离开晾衣绳。");
                    File.Replace(temp, path, null);
                    PublishReplacement(shot, capture);
                    return true;
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            });
        }
        private void PublishReplacement(Shot shot, Capture capture)
        {
            shot.Image = capture.Thumbnail;
            shot.Length = capture.Png.Count;
            shot.Fingerprint = capture.Fingerprint;
            Notify();
        }
        internal void SaveSettings()
        {
            string path = System.IO.Path.Combine(Root, "settings.json");
            string temp = path + ".tmp";
            using (var stream = File.Create(temp)) new DataContractJsonSerializer(typeof(Settings)).WriteObject(stream, Settings);
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        internal void Report(string message) { if (Error != null) Error(message); }
        private void Notify() { if (Changed != null) Changed(); }
    }
}
