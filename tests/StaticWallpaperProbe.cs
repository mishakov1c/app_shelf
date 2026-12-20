// Real MainWindow, one synthetic static background. Run each case in a fresh STA.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppShelf;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

public static partial class DisplayModesProbe
{
    private static bool baseline;
    private static string fileType, preset;
    private static readonly Process process = Process.GetCurrentProcess();
    private static PerformanceCounter resident;

    private static void Pause(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        Drain();
    }

    private static string ImportPicture(int width, int height)
    {
        string path = Path.Combine(data, width + "x" + height + "." + fileType);
        using (var image = new Drawing.Bitmap(width, height))
        using (var g = Drawing.Graphics.FromImage(image))
        {
            g.Clear(Drawing.Color.Black);
            g.FillRectangle(Drawing.Brushes.White, width / 2, 0, width / 2, height);
            image.Save(path, fileType == "jpg" ? Drawing.Imaging.ImageFormat.Jpeg : Drawing.Imaging.ImageFormat.Png);
        }
        return (string)ProductCall("CustomBackgroundStore", "Import", path);
    }

    private static BitmapSource Pixels(Brush fill)
    {
        var brush = fill as ImageBrush;
        Assert(brush != null && brush.IsFrozen && brush.Stretch == Stretch.UniformToFill &&
            brush.AlignmentX == AlignmentX.Center && brush.AlignmentY == AlignmentY.Center, "Wallpaper layout changed");
        return (BitmapSource)brush.ImageSource;
    }

    private static BitmapSource CurrentPixels()
    {
        return Pixels(((DockPanel)Get(main, "_mainBackgroundHost")).Background);
    }

    private static void Record(string phase)
    {
        var image = CurrentPixels();
        process.Refresh();
        Console.WriteLine("FIXED,{0},{1},{2},{3},{4},{5},{6}", baseline ? "baseline" : "candidate",
            fileType, phase, image.PixelWidth, image.PixelHeight, resident.RawValue, process.PrivateMemorySize64);
    }

    private static void CheckPixels(BitmapSource image, int width, int height)
    {
        Assert(image.IsFrozen && image.PixelWidth == width && image.PixelHeight == height,
            "Expected " + width + "x" + height + ", got " + image.PixelWidth + "x" + image.PixelHeight);
        var gray = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
        var row = new byte[16];
        gray.CopyPixels(new Int32Rect(width / 2 - 8, height / 2, 16, 1), row, 16, 0);
        Assert(row[3] < 24 && row[12] > 231, "Lost the centered contrast edge");
    }

    private static BitmapSource ForDisplay(string key, int width, int height)
    {
        return Pixels((Brush)ProductCall("FluentUi", "MainWindowBackground", key, (double)width, (double)height));
    }

    private static void LargeSource(int width, int height)
    {
        string normal = ImportPicture(width, height);
        string limited = (string)ProductCall("CustomBackgroundStore", "FilePath", normal);
        using (var stored = Drawing.Image.FromFile(limited))
            Assert(stored.Width == 3840 && stored.Height == 2160, "Default import did not preserve the 4K cap");
        string source = Path.Combine(data, width + "x" + height + "." + fileType);
        string key = (string)ProductCall("CustomBackgroundStore", "ImportWithResolution", source, true);
        string copy = (string)ProductCall("CustomBackgroundStore", "FilePath", key);
        Assert(File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(copy)),
            "Import changed the " + width + "x" + height + " source inside archive limits");
        CheckPixels(ForDisplay(key, 1920, 1080), 1920, 1080);
        CheckPixels(ForDisplay(key, width, height), width, height);
        CheckPixels(ForDisplay(key, 1920, 1080), 1920, 1080);
        Console.WriteLine("PASS fixed default 4K and original " + width + "x" + height + " -> Full HD -> native -> Full HD");
    }

    private static void SettingsCancel()
    {
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(100) };
        bool seen = false;
        timer.Tick += delegate
        {
            var dialog = Application.Current.Windows.Cast<Window>().FirstOrDefault(w => w.Owner == main && w.IsVisible);
            if (dialog == null) return;
            timer.Stop();
            Assert(dialog.Title.IndexOf("settings", StringComparison.OrdinalIgnoreCase) >= 0, "Unexpected modal");
            seen = true;
            dialog.Close();
        };
        timer.Start();
        try { Call(main, "ShowSettings"); }
        finally { timer.Stop(); }
        Assert(seen, "Settings not opened");
    }

    private static void VerifyWallpaper()
    {
        var bounds = Forms.Screen.FromHandle(Handle(main)).Bounds;
        Console.WriteLine("Screen pixels " + bounds.Width + "x" + bounds.Height);
        Pause(700);
        Record("idle");
        var first = CurrentPixels();
        for (int i = 0; i < 3; ++i)
        {
            SettingsCancel();
            Pause(150);
            Assert(ReferenceEquals(first, CurrentPixels()), "Cancel lost initial wallpaper");
            Assert(KeyPress(main, Key.F11, Keyboard.PreviewKeyDownEvent) && View("Fullscreen").IsChecked, "F11");
            Pause(200);
            Assert(ReferenceEquals(first, CurrentPixels()), "F11 decoded the wallpaper again");
            Record("fullscreen");
            Assert(KeyPress(main, Key.F11, Keyboard.PreviewKeyDownEvent) && !View("Fullscreen").IsChecked, "Exit F11");
            Pause(200);
            Assert(ReferenceEquals(first, CurrentPixels()), "Exit F11 lost initial wallpaper");
        }
        Pause(1500);
        Record("restored");
        if (baseline) { CheckPixels(first, 3840, 2160); return; }

        CheckPixels(ForDisplay(preset, 1920, 1080), 1920, 1080);
        int expectedWidth = Math.Min(3840, Math.Max(bounds.Width, (int)Math.Ceiling(bounds.Height * 16.0 / 9)));
        Assert(Math.Abs(first.PixelWidth - expectedWidth) <= 1, "Real window did not use physical screen size");
        CheckPixels(ForDisplay(preset, 2560, 1440), 2560, 1440);
        CheckPixels(ForDisplay(preset, 3840, 2160), 3840, 2160);
        var small = ForDisplay(preset, 1920, 1080);
        CheckPixels(small, 1920, 1080);
        Assert(ReferenceEquals(small, ForDisplay(preset, 1920, 1080)), "Repeated decode on same monitor");
        CheckPixels(ForDisplay(preset, 1280, 900), 1600, 900);
        CheckPixels(ForDisplay(ImportPicture(640, 360), 1920, 1080), 640, 360);
        CheckPixels(ForDisplay(ImportPicture(2160, 2160), 1920, 1080), 1920, 1920);
        string stored = (string)ProductCall("CustomBackgroundStore", "FilePath", preset);
        using (var original = Drawing.Image.FromFile(stored))
            Assert(original.Width == 3840 && original.Height == 2160, "Stored wallpaper resized");
        Console.WriteLine("PASS fixed monitor sizing, F11, centered edge, preview cancel and no upscaling");
        LargeSource(5120, 2880);
        LargeSource(7680, 4320);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted") return 2;
        try
        {
            data = args[0]; baseline = args[1] == "baseline"; fileType = args[2];
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ProductCall("FluentUi", "Install", app);
            SeedFullscreenLayout("profile", "en-US");
            string warning;
            bool safe;
            var config = ConfigStore.Load(out warning, out safe);
            Assert(safe && warning == null, "Synthetic profile");
            config.MainBackgroundPreset = preset = ImportPicture(3840, 2160);
            ConfigStore.Save(config);
            using (var pid = new PerformanceCounter("Process", "ID Process", process.ProcessName, true))
                Assert(pid.RawValue == process.Id, "Different process");
            using (resident = new PerformanceCounter("Process", "Working Set - Private", process.ProcessName, true))
            {
                try { Open(); VerifyWallpaper(); }
                finally { DisposeMain(); app.Shutdown(); }
            }
            Console.WriteLine("PASS fixed " + args[1] + " " + fileType);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
