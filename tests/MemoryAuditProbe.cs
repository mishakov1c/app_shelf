// AS-007. Reuse the isolated real-window fixture, never a running user's process.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AppShelf;

public static partial class DisplayModesProbe
{
    private static readonly List<WeakReference> closed = new List<WeakReference>();
    private static readonly Process self = Process.GetCurrentProcess();
    private static PerformanceCounter privateSet;
    private static readonly Stopwatch elapsed = new Stopwatch();
    private static string version, scenario;
    private static string[] backgrounds;
    private static readonly List<WeakReference> bitmaps = new List<WeakReference>();
    private static int imageWidth;
    private static bool Images { get { return scenario.StartsWith("wallpaper") || scenario == "rotation"; } }

    private static void Settle(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        Drain();
    }

    private static void Sample(string phase, int count)
    {
        long managed = GC.GetTotalMemory(false);
        long resident = privateSet.RawValue;
        self.Refresh();
        Console.WriteLine("AS007,{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},{13},{14},{15},{16}",
            version, scenario, phase, count, elapsed.ElapsedMilliseconds, (long)self.TotalProcessorTime.TotalMilliseconds,
            resident, self.PrivateMemorySize64, self.WorkingSet64, managed, self.HandleCount,
            GC.CollectionCount(2), closed.Count, closed.Count(r => r.IsAlive),
            imageWidth, bitmaps.Count, bitmaps.Count(r => r.IsAlive));
    }

    private static void AfterCollection(int count)
    {
        // Only in the disposable runner. Allow WPF to process finalizer callbacks.
        for (int i = 0; i < 2; ++i)
        {
            Drain();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Settle(100);
        }
        Sample("collected", count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SettingsCycle()
    {
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(60) };
        int seen = closed.Count;
        timer.Tick += delegate
        {
            var dialog = Application.Current.Windows.Cast<Window>().FirstOrDefault(w => w.Owner == main && w.IsVisible);
            if (dialog == null) return;
            timer.Stop();
            Assert(dialog.Title.IndexOf("settings", StringComparison.OrdinalIgnoreCase) >= 0, "Wrong modal");
            closed.Add(new WeakReference(dialog));
            dialog.Close();
        };
        timer.Start();
        try { Call(main, "ShowSettings"); }
        finally { timer.Stop(); }
        Assert(closed.Count == seen + 1, "Settings not shown");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReminderCycle()
    {
        Call(main, "ShowRemindersWindow");
        Drain();
        Window dialog = (Window)Get(main, "_remindersWindow");
        Assert(dialog != null && dialog.IsVisible, "Reminders not shown");
        closed.Add(new WeakReference(dialog));
        dialog.Close();
        Drain();
        Assert(Get(main, "_remindersWindow") == null, "Closed reminder window still registered");
    }

    private static void WallpaperFixture()
    {
        backgrounds = new string[2];
        int scale = scenario.EndsWith("HD", StringComparison.Ordinal) ? 1 : 2;
        for (int i = 0; i < backgrounds.Length; ++i)
        {
            string file = Path.Combine(data, "image-" + i + ".png");
            using (var image = new System.Drawing.Bitmap(1920 * scale, 1080 * scale))
            using (var g = System.Drawing.Graphics.FromImage(image))
            {
                g.Clear(i == 0 ? System.Drawing.Color.Navy : System.Drawing.Color.Teal);
                image.Save(file, ImageFormat.Png);
            }
            backgrounds[i] = (string)ProductCall("CustomBackgroundStore", "Import", file);
        }
        Assert(backgrounds[0] != backgrounds[1], "Expected two different wallpapers");
    }

    private static void DesktopProfile()
    {
        SeedFullscreenLayout("profile", "en-US");
        string warning;
        bool safe;
        var config = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Cannot read synthetic desktop");
        config.WindowWidth = 1100;
        config.WindowHeight = 680;
        config.CloseToTray = true;
        config.MainBackgroundPreset = "graphite";
        if (scenario != "desktopPlain")
        {
            WallpaperFixture();
            config.MainBackgroundPreset = backgrounds[0];
        }
        ConfigStore.Save(config);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckFixedImage()
    {
        var host = (System.Windows.Controls.DockPanel)Get(main, "_mainBackgroundHost");
        var brush = host.Background as ImageBrush;
        if (scenario == "desktopPlain") { Assert(brush == null, "Expected plain background"); return; }
        Assert(brush != null, "Fixed image missing");
        var source = (System.Windows.Media.Imaging.BitmapSource)brush.ImageSource;
        imageWidth = source.PixelWidth;
        Assert(imageWidth == (scenario == "desktopHD" ? 1920 : 3840), "Unexpected desktop image size");
        if (bitmaps.Count == 0) bitmaps.Add(new WeakReference(source));
        Assert(ReferenceEquals(bitmaps[0].Target, source), "Fixed image was reloaded");
    }

    // No forced GC between actions. The same window and bitmap survive each round.
    private static void DesktopSession()
    {
        CheckFixedImage();
        Settle(5000);
        Sample("unchanged", 0);
        for (int i = 1; i <= 8; i++)
        {
            SettingsCycle();
            Settle(250);
            Sample("settings", i);
            ReminderCycle();
            Settle(250);
            Sample("reminders", i);
            Assert(KeyPress(main, Key.F11, Keyboard.PreviewKeyDownEvent) && View("Fullscreen").IsChecked, "Desktop F11");
            Settle(250);
            Sample("full", i);
            Assert(KeyPress(main, Key.F11, Keyboard.PreviewKeyDownEvent) && !View("Fullscreen").IsChecked, "Desktop restore");
            Settle(250);
            Sample("window", i);
            main.Close();
            Drain();
            Assert(!main.IsVisible, "Desktop not hidden");
            Settle(250);
            ChooseTray("Open");
            Assert(main.IsVisible, "Desktop not restored");
            Settle(250);
            CheckFixedImage();
            Sample("restored", i);
        }
        Settle(10000);
        Sample("rest", 8);
        AfterCollection(8);
        CheckFixedImage();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ImageCycle(int n)
    {
        if (scenario == "rotation")
        {
            if (n == 1)
            {
                var settings = Activator.CreateInstance(Product.GetType("AppShelf.BackgroundRotationSettings", true), true);
                Set(settings, "Mode", "startup");
                Set(settings, "Files", new List<string> { Path.Combine(data, "image-0.png"), Path.Combine(data, "image-1.png") });
                Set(Get(main, "_config"), "BackgroundRotation", settings);
            }
            object prior = Get(main, "_backgroundImage");
            Call(main, "RequestBackground", true);
            var wait = Stopwatch.StartNew();
            while (Get(main, "_backgroundRequest") != null && wait.ElapsedMilliseconds < 10000) Settle(25);
            object current = Get(main, "_backgroundImage");
            Assert(current != null && current != prior && Get(main, "_backgroundRequest") == null, "Rotation did not advance");
        }
        else Call(main, "ApplyMainBackground", backgrounds[scenario == "wallpaperSame" ? 0 : n % 2]);
        Drain();
        var host = (System.Windows.Controls.DockPanel)Get(main, "_mainBackgroundHost");
        var brush = host.Background as ImageBrush;
        Assert(brush != null, "Missing wallpaper");
        var source = (System.Windows.Media.Imaging.BitmapSource)brush.ImageSource;
        imageWidth = source.PixelWidth;
        if (scenario != "rotation") Assert(imageWidth == (scenario == "wallpaperHD" ? 1920 : 3840), "Wrong image size");
        if (!bitmaps.Any(r => ReferenceEquals(r.Target, source))) bitmaps.Add(new WeakReference(source));
        Assert(bitmaps.Count == (scenario == "wallpaperSame" ? 1 : n), "Unexpected image reuse");
    }

    private static void Cycle(int n)
    {
        if (scenario == "settings") SettingsCycle();
        else if (scenario == "reminders") ReminderCycle();
        else if (scenario == "f11")
        {
            Assert(KeyPress(main, Key.F11, Keyboard.PreviewKeyDownEvent) && View("Fullscreen").IsChecked, "F11 entry");
            Assert(KeyPress(main, Key.F11, Keyboard.PreviewKeyDownEvent) && !View("Fullscreen").IsChecked, "F11 exit");
        }
        else if (Images) ImageCycle(n);
        else if (scenario == "tray")
        {
            ((AppConfig)Get(main, "_config")).CloseToTray = true;
            main.Close();
            Drain();
            Assert(!main.IsVisible, "Not hidden");
            if (n == 1)
            {
                Sample("tray-start", n);
                Settle(5000);
                Sample("tray-end", n);
            }
            ChooseTray("Open");
            Assert(main.IsVisible, "Tray restore failed");
        }
        else throw new ArgumentException("Unknown scenario");
        Drain();
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try { return Measure(args); }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static int Measure(string[] args)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted") return 2;
        data = args[0];
        scenario = args[1];
        version = FileVersionInfo.GetVersionInfo(Product.Location).ProductVersion;
        Assert(version == args[2], "Unexpected binary");
        using (var pid = new PerformanceCounter("Process", "ID Process", self.ProcessName, true))
            Assert(pid.RawValue == self.Id, "Counter belongs to a different process");
        using (privateSet = new PerformanceCounter("Process", "Working Set - Private", self.ProcessName, true))
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ProductCall("FluentUi", "Install", app);
            bool desktop = scenario.StartsWith("desktop", StringComparison.Ordinal);
            if (desktop) DesktopProfile();
            else NewProfile("profile", "en-US");
            if (Images) WallpaperFixture();
            try
            {
                elapsed.Start();
                Open();
                Sample("opened", 0);
                Settle(600);
                Sample("idle", 0);
                if (desktop)
                {
                    DesktopSession();
                    Console.WriteLine("PASS AS-007 " + version + " " + scenario);
                    return 0;
                }
                for (int i = 1; i <= 16; ++i)
                {
                    Cycle(i);
                    if (Images && scenario != "wallpaper") Settle(1000);
                    if (i != 1 && i != 4 && i != 10 && i != 16) continue;
                    Settle(180);
                    Sample("natural", i);
                    if (i != 1 && (!Images || scenario == "wallpaper")) AfterCollection(i);
                }
                if (Images)
                {
                    Settle(10000);
                    Sample("rest", 16);
                    AfterCollection(16);
                    if (scenario == "rotation") Call(main, "StopBackgroundRotation");
                    Call(main, "ApplyMainBackground", "graphite");
                    Settle(200);
                    AfterCollection(17);
                }
                Console.WriteLine("PASS AS-007 " + version + " " + scenario);
            }
            finally { DisposeMain(); app.Shutdown(); }
        }
        return 0;
    }
}
