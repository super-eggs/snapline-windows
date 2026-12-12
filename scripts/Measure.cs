// Separate entry point for the two builds under comparison. No desktop capture or clipboard data.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Snapline
{
    internal static class Measure
    {
        private static TextWriter log;
        [STAThread] public static int Main(string[] args)
        {
            using (log = File.CreateText(args[1]))
            {
                try
                {
                    RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                    if (args[0] == "fixture") Fixture();
                    else if (args[0] == "idle") Idle();
                    else if (args[0] == "history") History();
                    else if (args[0] == "hover") Hover();
                    else if (args[0] == "collect") Collect(Path.GetFileNameWithoutExtension(args[1]));
                    else Capture(Path.GetFileNameWithoutExtension(args[1]));
                    app.Shutdown();
                    return 0;
                }
                catch (Exception error) { log.WriteLine(error); return 1; }
            }
        }

        private static BitmapSource Sample(int width, int height, int seed)
        {
            // Flat panels, striped rows and a detailed photo-like block, with distinct pixels per shot.
            var image = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            var random = new Random(seed);
            var row = new int[width];
            for (int y = 0; y < height; ++y)
            {
                for (int x = 0; x < width; ++x)
                    row[x] = x < width / 3 && y < height / 3 ? random.Next(1 << 24)
                        : y % 32 < 9 ? 0x203040 + seed : 0xe1e8ee;
                image.WritePixels(new Int32Rect(0, y, width, 1), row, width * 4, 0);
            }
            image.Freeze();
            return image;
        }

        private static void Fixture()
        {
            var store = new Store("fixture", false);
            for (int i = 0; i < Store.Limit; i++)
                if (!store.Add(Sample(1920, 1080, i))) throw new InvalidOperationException("duplicate");
            log.WriteLine("60 x 1920x1080 PNG, {0:F2} MiB", store.Items.Sum(x => new FileInfo(x.Path).Length) / 1048576.0);
        }

        private static void Memory(string phase)
        {
            using (var p = Process.GetCurrentProcess())
                log.WriteLine("{0}: private={1:F2} working={2:F2} peakWorking={3:F2} MiB",
                    phase, p.PrivateMemorySize64 / 1048576.0, p.WorkingSet64 / 1048576.0, p.PeakWorkingSet64 / 1048576.0);
        }

        private static void Idle()
        {
            // Construct the resident components with no registered shortcuts, live
            // clipboard reads, visible notification icon or real screenshot folder.
            var store = new Store("fixture", deferHistory: true);
            using (var icon = AppIcon.TrayImage())
            using (var tray = new System.Windows.Forms.NotifyIcon { Icon = icon })
            using (var menu = new System.Windows.Forms.ContextMenuStrip())
            using (var messages = CaptureHotkey.CreateMessageSource())
            using (var collector = new FolderCollector(Directory.CreateDirectory("empty-watch").FullName,
                path => Task.FromResult(false), message => { throw new IOException(message); }))
            {
                tray.ContextMenuStrip = menu;
                collector.Start();
                CollectionTests.Wait(Task.Delay(1000));
                Memory("idle components");
                GC.KeepAlive(store);
            }
        }

        private static void Layout(FrameworkElement content, double width, double height)
        {
            content.Measure(new Size(width, height));
            content.Arrange(new Rect(0, 0, width, height));
            content.UpdateLayout();
        }

        private static void History()
        {
            var store = new Store("fixture", deferHistory: true);
            var shelf = new Shelf(store);
            shelf.ApplyLayout(1920);
            var content = (FrameworkElement)shelf.Content;
            Layout(content, shelf.Width, shelf.Height);
            Memory("empty shelf");
            var watch = new Stopwatch();
            double first = 0;
            store.Changed += delegate
            {
                Layout(content, shelf.Width, shelf.Height);
                if (first == 0 && store.Items.Count(x => x.Image != null) >= 12) first = watch.Elapsed.TotalMilliseconds;
            };
            watch.Start();
            CollectionTests.Wait(store.LoadThumbnailsAsync());
            watch.Stop();
            if (first == 0 || store.Items.Count != 60 || store.Items.Any(x => x.Image == null)) throw new InvalidOperationException("history");
            log.WriteLine("history incl. layout: first12={0:F2} all60={1:F2} ms; thumbnail pixels={2:F2} MiB",
                first, watch.Elapsed.TotalMilliseconds, store.Items.Sum(x => (long)x.Image.PixelWidth * x.Image.PixelHeight * x.Image.Format.BitsPerPixel) / 8388608.0);
            CollectionTests.Wait(Task.Delay(700));
            Memory("loaded shelf");
            shelf.Dispose(); shelf.Close();
            CollectionTests.Wait(store.StopAsync());
        }

        private static void Hover()
        {
            // The window under the overlay has its own message pump, like a normal
            // target app. Rendering the overlay must not prevent it responding to MSAA.
            var ready = new TaskCompletionSource<bool>();
            IntPtr handle = IntPtr.Zero;
            var bounds = System.Drawing.Rectangle.Empty;
            Rect[] targets = null;
            Forms.Form fixture = null;
            var host = new Thread(delegate()
            {
                try
                {
                    using (fixture = new Forms.Form { Width = 540, Height = 340, TopMost = true, ShowInTaskbar = false,
                        AutoScaleMode = Forms.AutoScaleMode.None, StartPosition = Forms.FormStartPosition.Manual,
                        Location = new System.Drawing.Point(100, 100) })
                    {
                        var panel = new Forms.Panel { Left = 18, Top = 15, Width = 475, Height = 245, AccessibleRole = Forms.AccessibleRole.Grouping };
                        var buttons = Enumerable.Range(0, 12).Select(i => new Forms.Button { Left = 10 + i % 4 * 115,
                            Top = 10 + i / 4 * 75, Width = 95, Height = 45, Text = i.ToString() }).ToArray();
                        panel.Controls.AddRange(buttons);
                        fixture.Controls.Add(panel);
                        fixture.Show();
                        handle = fixture.Handle;
                        Native.Rect native; Native.GetWindowRect(handle, out native);
                        bounds = System.Drawing.Rectangle.FromLTRB(native.Left, native.Top, native.Right, native.Bottom);
                        targets = buttons.Select(b => b.RectangleToScreen(b.ClientRectangle))
                            .Select(r => new Rect(r.Left - bounds.Left, r.Top - bounds.Top, r.Width, r.Height)).ToArray();
                        ready.SetResult(true);
                        Forms.Application.Run(fixture);
                    }
                }
                catch (Exception error) { if (!ready.TrySetException(error)) throw; }
            }) { IsBackground = true };
            host.SetApartmentState(ApartmentState.STA);
            host.Start();
            CollectionTests.Wait(ready.Task);
            try
            {
                var screen = new ScreenCapture { Bounds = bounds, Image = Sample(bounds.Width, bounds.Height, 1) };
                screen.Windows.Add(new CaptureTarget(handle, new Rect(0, 0, bounds.Width, bounds.Height)));
                var capture = new CaptureWindow(screen, delegate { return Task.FromResult(true); });
                try
                {
                    capture.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler(delegate(object sender, MouseEventArgs e) { e.Handled = true; }));
                    capture.Loaded += delegate { capture.UpdateHover(new Point(targets.Last().X + 10, targets.Last().Y + 10)); };
                    capture.Show();
                    CollectionTests.Wait(Task.Delay(400));
                    foreach (int moves in new[] { 0, 6 })
                    {
                        var hits = targets.Select(rect => MeasureHit(capture, rect, moves)).ToArray();
                        for (int i = 0; i < 2; i++)
                        {
                            var times = hits.Select(t => t[i]).OrderBy(t => t).ToArray();
                            int mid = times.Length / 2;
                            log.WriteLine("{0} moves={1} n={2} median={3:F2} p95={4:F2} ms; {5}", i == 0 ? "leaf" : "parents",
                                moves, times.Length, (times[mid] + times[mid - 1]) / 2, times[(int)Math.Ceiling(times.Length * .95) - 1],
                                string.Join(", ", times.Select(t => t.ToString("F2"))));
                        }
                    }
                }
                finally { capture.Close(); }
            }
            finally
            {
                fixture.BeginInvoke(new Action(fixture.Close));
                if (!host.Join(5000)) throw new TimeoutException("MSAA test window did not close.");
            }
        }

        private static double[] MeasureHit(CaptureWindow capture, Rect target, int moves)
        {
            var finished = new TaskCompletionSource<double[]>();
            var clock = new Stopwatch();
            int frame = 0;
            double hit = -1, parents = -1;
            EventHandler render = delegate
            {
                if (frame == 0) clock.Start();
                if (frame <= moves) capture.UpdateHover(new Point(target.X + 10 + frame, target.Y + 10));
                if (capture.Hover == target)
                {
                    if (hit < 0) hit = clock.Elapsed.TotalMilliseconds;
                    if (parents < 0 && capture.HoverLevels >= 3) parents = clock.Elapsed.TotalMilliseconds;
                }
                if (frame++ > moves && parents >= 0 && capture.Hover == target && capture.HoverLevels >= 3)
                    finished.TrySetResult(new[] { hit, parents });
                if (clock.ElapsedMilliseconds > 3000)
                    finished.TrySetException(new TimeoutException("MSAA did not resolve " + target + ", got " + capture.Hover + ", levels " + capture.HoverLevels));
            };
            CompositionTarget.Rendering += render;
            try { CollectionTests.Wait(finished.Task); return finished.Task.Result; }
            finally { CompositionTarget.Rendering -= render; }
        }

        private static void Capture(string output)
        {
            const int width = 4480, height = 1440;
            var screen = new ScreenCapture { Bounds = new System.Drawing.Rectangle(-1920, 0, width, height), Image = Sample(width, height, 61) };
            var window = new CaptureWindow(screen, delegate { return Task.FromResult(true); });
            var content = (FrameworkElement)window.Content;
            window.SetSelection(new Rect(100, 100, 820, 500));
            Layout(content, width, height);
            Memory("selected");
            var times = new double[100];
            for (int i = 0; i < times.Length; ++i)
            {
                var timer = Stopwatch.StartNew();
                window.SetSelection(new Rect(101 + i, 100, 820, 500));
                Layout(content, width, height);
                times[i] = timer.Elapsed.TotalMilliseconds;
            }
            Array.Sort(times);
            log.WriteLine("100 nudges incl. layout: median={0:F3} p95={1:F3} total={2:F2} ms", times[50], times[94], times.Sum());
            Memory("nudged");
            window.SetSelection(new Rect(0, 0, width, height));
            var store = new Store(output, deferHistory: true);
            var watch = Stopwatch.StartNew();
            var result = window.RenderSelection();
            double render = watch.Elapsed.TotalMilliseconds;
            var saved = store.AddAsync(delegate { return result; });
            CollectionTests.Wait(saved);
            if (!saved.Result || store.Items.Count != 1 || result.PixelWidth != width) throw new InvalidOperationException("save");
            log.WriteLine("4480x1440 render={0:F2} render+store={1:F2} ms", render, watch.Elapsed.TotalMilliseconds);
            Memory("saved");
            window.Close();
            CollectionTests.Wait(store.StopAsync());
        }

        private static void Collect(string output)
        {
            var folder = Directory.CreateDirectory(Path.Combine(output, "watch")).FullName;
            var store = new Store(output, deferHistory: true);
            var dispatcher = Dispatcher.CurrentDispatcher;
            var commit = new TaskCompletionSource<bool>();
            store.Changed += delegate { commit.TrySetResult(true); };
            var images = Enumerable.Range(0, 5).Select(i => Store.Encode(Sample(640, 400, i))).ToArray();
            var times = new double[images.Length];
            using (var collector = new FolderCollector(folder,
                path => dispatcher.Invoke(() => store.ImportAsync(path)),
                error => commit.TrySetException(new IOException(error))))
            {
                collector.Start();
                for (int i = 0; i < times.Length; ++i)
                {
                    CollectionTests.Wait(Task.Delay(120 + i * 130));
                    commit = new TaskCompletionSource<bool>();
                    var timer = Stopwatch.StartNew();
                    File.WriteAllBytes(Path.Combine(folder, i + ".png"), images[i]);
                    CollectionTests.Wait(commit.Task);
                    times[i] = timer.Elapsed.TotalMilliseconds;
                    if (store.Items.Count != i + 1 || !File.Exists(store.Items[0].Path)) throw new InvalidOperationException("collect");
                }
            }
            CollectionTests.Wait(store.StopAsync());
            log.WriteLine("640x400 file creation to commit: {0} ms", string.Join(", ", times.Select(t => t.ToString("F2"))));
        }
    }
}
