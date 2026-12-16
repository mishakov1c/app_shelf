// Diagnostic only: compare real WPF compositor pixels for the two actual built products.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AppShelf;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

internal static class FloatingCompositorProof
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Assembly Product = typeof(MainWindow).Assembly;
    private static readonly Color Left = Color.FromRgb(73, 116, 139);
    private static readonly Color Right = Color.FromRgb(176, 135, 90);
    private static string output, version;

    [StructLayout(LayoutKind.Sequential)]
    private struct RectPx { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RectPx rect);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height,
        IntPtr source, int sx, int sy, uint rop);
    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetFrameBounds(IntPtr hwnd, int attribute, out RectPx value, int size);
    private delegate bool EnumWindow(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindow callback, IntPtr data);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder caption, int size);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr region);
    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);
    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref uint value, int size);
    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref RectPx margins);


    private static void Require(bool ok, string message)
    { if (!ok) throw new InvalidOperationException(message); }
    private static object ProductCall(string type, string method, params object[] args)
    {
        return Product.GetType("AppShelf." + type, true).GetMethods(Static).Single(x => x.Name == method &&
            x.GetParameters().Length == args.Length).Invoke(null, args);
    }
    private static void Drain()
    {
        DispatcherFrame frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate { frame.Continue = false; }));
        Dispatcher.PushFrame(frame);
    }
    private static Drawing.Rectangle Bounds(IntPtr handle)
    {
        RectPx b;
        Require(GetWindowRect(handle, out b), "Missing native window rectangle");
        return Drawing.Rectangle.FromLTRB(b.Left, b.Top, b.Right, b.Bottom);
    }
    private static int Rgb(Drawing.Color c)
    { return c.ToArgb() & 0xFFFFFF; }
    private static int Rgb(Color c)
    { return (c.R << 16) | (c.G << 8) | c.B; }
    private static string Hex(int c)
    { return c.ToString("X6"); }
    private static int MostCommon(Drawing.Bitmap im, int x, int y, int w, int h)
    {
        var counts = new Dictionary<int, int>();
        for (int j = y; j < y + h; j++)
            for (int i = x; i < x + w; i++)
            {
                int c = Rgb(im.GetPixel(i, j)), count;
                counts.TryGetValue(c, out count);
                counts[c] = count + 1;
            }
        return counts.OrderByDescending(kv => kv.Value).First().Key;
    }
    private static Drawing.Bitmap Grab(Drawing.Rectangle r, bool layered)
    {
        var bmp = new Drawing.Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        try
        {
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                if (!layered)
                    g.CopyFromScreen(r.Location, Drawing.Point.Empty, r.Size, Drawing.CopyPixelOperation.SourceCopy);
                else
                {
                    IntPtr src = GetDC(IntPtr.Zero);
                    Require(src != IntPtr.Zero, "Cannot open dedicated runner desktop DC");
                    try
                    {
                        var dst = g.GetHdc();
                        try { Require(BitBlt(dst, 0, 0, r.Width, r.Height, src, r.Left, r.Top, 0x40CC0020), "CAPTUREBLT failed"); }
                        finally { g.ReleaseHdc(dst); }
                    }
                    finally { ReleaseDC(IntPtr.Zero, src); }
                }
            }
            return bmp;
        }
        catch { bmp.Dispose(); throw; }
    }
    private static IntPtr FindOwnedWindow(int pid, string caption, bool requireVisible)
    {
        IntPtr result = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hwnd, IntPtr rest)
        {
            uint owner;
            GetWindowThreadProcessId(hwnd, out owner);
            if (owner != (uint)pid || requireVisible && !IsWindowVisible(hwnd)) return true;
            var name = new StringBuilder(128);
            GetWindowText(hwnd, name, name.Capacity);
            if (!String.Equals(name.ToString(), caption, StringComparison.Ordinal)) return true;
            result = hwnd;
            return false;
        }, IntPtr.Zero);
        return result;
    }

    private static void Paint()
    {
        Drain(); DwmFlush(); Thread.Sleep(135); Drain(); DwmFlush();
    }

    private static void Sample(IntPtr hwnd, string part, string mode)
    {
        var work = Forms.Screen.FromHandle(hwnd).WorkingArea;
        var b = Bounds(hwnd);
        int x = work.Left + (work.Width - b.Width) / 2, y = work.Top + (work.Height - b.Height) / 2;
        // The two windows are synthetic and both belong to this isolated measurement.
        Require(SetWindowPos(hwnd, new IntPtr(-1), x, y, 0, 0, 0x4011), "Cannot position synthetic fixture");
        if (part == "desktop" && mode == "dark-resized")
        {
            Require(SetWindowPos(hwnd, IntPtr.Zero, x, y, b.Width, b.Height + 30, 0x4014), "Cannot resize synthetic desktop widget");
        }
        Paint();
        b = Bounds(hwnd);
        var area = b;
        area.Inflate(44, 44);
        Require(Forms.Screen.FromHandle(hwnd).Bounds.Contains(area) && b.Width >= 72 && b.Height >= 30,
            "Synthetic runner screen too small for safe comparative capture");

        var screen = new Grid();
        screen.ColumnDefinitions.Add(new ColumnDefinition());
        screen.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new Border { Background = new SolidColorBrush(Left) };
        var right = new Border { Background = new SolidColorBrush(Right) };
        screen.Children.Add(left);
        Grid.SetColumn(right, 1);
        screen.Children.Add(right);
        var cover = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, Content = screen, Width = 10, Height = 10 };
        try
        {
            cover.Show();
            Require(SetWindowPos(new WindowInteropHelper(cover).Handle, hwnd, area.Left, area.Top,
                area.Width, area.Height, 0x10), "Cannot cover the entire diagnostic capture area");
            SetForegroundWindow(hwnd);
            Paint();

            int backdrop, corner;
            int hrBackdrop = DwmGetWindowAttribute(hwnd, 38, out backdrop, sizeof(int));
            int hrCorner = DwmGetWindowAttribute(hwnd, 33, out corner, sizeof(int));
            RectPx fr;
            var visible = DwmGetFrameBounds(hwnd, 9, out fr, Marshal.SizeOf(typeof(RectPx))) == 0
                ? Drawing.Rectangle.FromLTRB(fr.Left, fr.Top, fr.Right, fr.Bottom) : b;
            Require(visible.Width > 16 && visible.Height > 16 && area.Contains(visible), "Unexpected composition bounds");
            IntPtr shape = CreateRectRgn(0, 0, 0, 0);
            Require(shape != IntPtr.Zero, "Cannot allocate diagnostic HRGN");
            int region;
            try { region = GetWindowRgn(hwnd, shape); }
            finally { DeleteObject(shape); }
            Console.WriteLine("POLICY " + version + " " + part + " " + mode +
                " appExe=true backdrop=" + hrBackdrop + "/" + backdrop + " cornerPreference=" + hrCorner + "/" + corner +
                " nativeRegion=" + region + " active=" + (GetForegroundWindow() == hwnd) +
                " bounds=" + b.Width + "x" + b.Height + " frame=" + visible.Width + "x" + visible.Height);

            foreach (bool layered in new[] { false, true })
            {
                using (var bmp = Grab(area, layered))
                {
                    CheckBackdrop(bmp, Left, Right);
                    int h = b.Height - 20, w = b.Width / 2 - 12, middle = 44 + b.Width / 2 + 4;
                    int lc = MostCommon(bmp, 52, 54, w, h), rc = MostCommon(bmp, middle, 54, w, h);
                    int l = visible.Left - area.Left + 1, r = visible.Right - area.Left - 2;
                    int t = visible.Top - area.Top + 1, bottom = visible.Bottom - area.Top - 2;
                    string method = layered ? "captureblt" : "sourcecopy";
                    Console.WriteLine("VISUAL " + version + " " + part + " " + mode + " " + method +
                        " interior=" + Hex(lc) + "/" + Hex(rc) + " corners=" +
                        String.Join("/", new[] { bmp.GetPixel(l,t), bmp.GetPixel(r,t), bmp.GetPixel(l,bottom), bmp.GetPixel(r,bottom) }
                            .Select(c => Hex(Rgb(c)))) + " contrast=" +
                        Math.Min(Contrast(lc, mode), Contrast(rc, mode)).ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
                    if (version == "candidate-11")
                        Require(Math.Min(Contrast(lc, mode), Contrast(rc, mode)) >= 4.5,
                            "Candidate text contrast regressed against the actual composed surface: " + part + " " + mode);
                    bmp.Save(Path.Combine(output, version + "-" + part + "-" + mode + "-" + method + ".png"), ImageFormat.Png);
                }
            }

            int px = 44 + b.Width / 3, py = 44 + b.Height - 13;
            int before, swapped, restored;
            using (var bmp = Grab(area, true)) { CheckBackdrop(bmp, Left, Right); before = Rgb(bmp.GetPixel(px, py)); }
            left.Background = new SolidColorBrush(Right);
            right.Background = new SolidColorBrush(Left);
            Paint();
            using (var bmp = Grab(area, true)) { CheckBackdrop(bmp, Right, Left); swapped = Rgb(bmp.GetPixel(px, py)); }
            left.Background = new SolidColorBrush(Left);
            right.Background = new SolidColorBrush(Right);
            Paint();
            using (var bmp = Grab(area, true)) { CheckBackdrop(bmp, Left, Right); restored = Rgb(bmp.GetPixel(px, py)); }
            Console.WriteLine("BACKDROP-PROBE " + version + " " + part + " " + mode + " " +
                Hex(before) + ">" + Hex(swapped) + ">" + Hex(restored) +
                " active=" + (GetForegroundWindow() == hwnd) + " (sampling response, not a proof of blur)");
            if (version == "candidate-11" && hrBackdrop == 0 && backdrop == 3 && mode != "dark-resized")
                CompareNativeMasks(hwnd, mode, part, b, visible, area);
        }
        finally { cover.Close(); Drain(); }
    }

    // Same AppShelf HWND, same published DWM backend, same synthetic background.
    // Do not count a region/attribute result as a visually clipped backdrop.
    private static void CompareNativeMasks(IntPtr hwnd, string mode, string part, Drawing.Rectangle bounds,
        Drawing.Rectangle visible, Drawing.Rectangle area)
    {
        const int radius = 12; // windows-latest proof at 96 DPI, not a product DPI policy
        MeasureMask(hwnd, part, mode, "original-dwm", bounds, visible, area, radius);
        IntPtr rounded = CreateRoundRectRgn(0, 0, bounds.Width + 1, bounds.Height + 1, radius * 2, radius * 2);
        Require(rounded != IntPtr.Zero, "Could not allocate a synthetic rounded window region");
        try
        {
            int installed = SetWindowRgn(hwnd, rounded, true);
            Console.WriteLine("MASK-TRANSITION " + part + " " + mode + " SetWindowRgn=" + installed);
            if (installed == 0) return;
            rounded = IntPtr.Zero;
            Paint();
            MeasureMask(hwnd, part, mode, "dwm-with-rounded-rgn", bounds, visible, area, radius);

            // Disable just the compositor's one-pixel window border, then test the
            // extended backdrop without the sheet-of-glass margins independently.
            uint noBorder = 0xFFFFFFFE;
            int borderHr = DwmSetWindowAttribute(hwnd, 34, ref noBorder, sizeof(uint));
            Console.WriteLine("MASK-TRANSITION " + part + " " + mode + " DWM_BORDER_COLOR_NONE=" + borderHr);
            Paint();
            MeasureMask(hwnd, part, mode, "dwm-rgn-no-border", bounds, visible, area, radius);

            var clearMargins = new RectPx();
            int marginsHr = DwmExtendFrameIntoClientArea(hwnd, ref clearMargins);
            Console.WriteLine("MASK-TRANSITION " + part + " " + mode + " zero-margins=" + marginsHr);
            Paint();
            MeasureMask(hwnd, part, mode, "dwm-rgn-no-border-zero-margins", bounds, visible, area, radius);
        }
        finally { if (rounded != IntPtr.Zero) DeleteObject(rounded); }
    }

    private static void MeasureMask(IntPtr hwnd, string part, string mode, string stage, Drawing.Rectangle bounds,
        Drawing.Rectangle visible, Drawing.Rectangle area, int radius)
    {
        int region, backdrop;
        IntPtr copy = CreateRectRgn(0, 0, 0, 0);
        Require(copy != IntPtr.Zero, "Cannot read the synthetic clip contour");
        try { region = GetWindowRgn(hwnd, copy); }
        finally { DeleteObject(copy); }
        int hr = DwmGetWindowAttribute(hwnd, 38, out backdrop, sizeof(int));
        using (var bmp = Grab(area, true))
        {
            CheckBackdrop(bmp, Left, Right);
            int x0 = visible.Left - area.Left, x1 = visible.Right - area.Left - 1;
            int y0 = visible.Top - area.Top, y1 = visible.Bottom - area.Top - 1;
            var clipped = new List<string>();
            int outsideRect = 0;
            foreach (bool right in new[] { false, true })
                foreach (bool bottom in new[] { false, true })
                {
                    int sx = right ? x1 : x0, sy = bottom ? y1 : y0;
                    int dx = right ? -1 : 1, dy = bottom ? -1 : 1;
                    int dirty = 0, total = 0;
                    for (int i = -6; i < radius; i++)
                        for (int j = -6; j < radius; j++)
                        {
                            if (i >= 0 && j >= 0 &&
                                (radius - 0.5 - i) * (radius - 0.5 - i) +
                                (radius - 0.5 - j) * (radius - 0.5 - j) <= radius * radius + radius)
                                continue;
                            int x = sx + i * dx, y = sy + j * dy;
                            int expected = Rgb(x < bmp.Width / 2 ? Left : Right);
                            bool changed = Rgb(bmp.GetPixel(x, y)) != expected;
                            if (i < 0 || j < 0) { if (changed) outsideRect++; continue; }
                            total++;
                            if (changed) dirty++;
                        }
                    clipped.Add(dirty + "/" + total);
                }
            int h = bounds.Height - 20, w = bounds.Width / 2 - 12;
            int lc = MostCommon(bmp, 52, 54, w, h);
            int rc = MostCommon(bmp, 44 + bounds.Width / 2 + 4, 54, w, h);
            Console.WriteLine("MASK " + part + " " + mode + " " + stage +
                " backdrop=" + hr + "/" + backdrop + " nativeRegion=" + region +
                " arcDirty(TL/BL/TR/BR)=" + String.Join(",", clipped) +
                " outsideRectDirty=" + outsideRect + " interior=" + Hex(lc) + "/" + Hex(rc) +
                " contrast=" + Math.Min(Contrast(lc, mode), Contrast(rc, mode)).ToString("F2",
                    System.Globalization.CultureInfo.InvariantCulture));
            bmp.Save(Path.Combine(output, version + "-" + part + "-" + mode + "-mask-" + stage + ".png"), ImageFormat.Png);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static void CheckBackdrop(Drawing.Bitmap bmp, Color left, Color right)
    {
        int r = bmp.Width - 3, b = bmp.Height - 3;
        Require(Rgb(bmp.GetPixel(2, 2)) == Rgb(left) && Rgb(bmp.GetPixel(2, b)) == Rgb(left) &&
            Rgb(bmp.GetPixel(r, 2)) == Rgb(right) && Rgb(bmp.GetPixel(r, b)) == Rgb(right),
            "Only capture the owned synthetic backdrop");
    }

    private static double Luminance(int rgb)
    {
        return 0.2126 * Linear((rgb >> 16) & 255) + 0.7152 * Linear((rgb >> 8) & 255) + 0.0722 * Linear(rgb & 255);
    }

    private static double Linear(int n)
    {
        double val = n / 255.0;
        return val <= 0.04045 ? val / 12.92 : Math.Pow((val + 0.055) / 1.055, 2.4);
    }

    private static double Contrast(int bg, string mode)
    {
        double fg = Luminance(mode.StartsWith("light", StringComparison.Ordinal) ? 0x162E4D : 0xEEF4FF);
        double back = Luminance(bg);
        return (Math.Max(fg, back) + 0.05) / (Math.Min(fg, back) + 0.05);
    }

    private static void Seed(string dir, string part, string mode)
    {
        Directory.CreateDirectory(dir);
        ProductCall("AppProfile", "Configure", dir);
        ProductCall("ConfigStore", "UseDataDirectory", dir);
        var config = new AppConfig { InterfaceLanguage = "en-US", ShowWeather = false, ShowNetwork = false,
            CloseToTray = false, AutomaticBackupsEnabled = false, SoundsEnabled = false,
            ShowWorkoutJournal = false, AutoCheckUpdatesAtStartup = false };
        config.Items.Add(new AppItem { Name = "Synthetic folder", Path = dir, Kind = "folder" });
        ConfigStore.Save(config);
        string local = ConfigStore.LocalDataDirectory;
        Directory.CreateDirectory(local);
        File.WriteAllText(Path.Combine(local, "display-modes.json"), "{\"version\":1,\"" + part + "\":true}");
        var type = typeof(MainWindow).GetNestedType("FloatingShelfView", BindingFlags.NonPublic);
        var preferenceType = type.GetNestedType("Preferences", BindingFlags.NonPublic);
        bool desktop = part == "desktop";
        var preferences = preferenceType.GetMethod("Default", Static).Invoke(null, new object[] { desktop });
        preferenceType.GetField("Theme").SetValue(preferences, mode.StartsWith("light", StringComparison.Ordinal) ? "light" : "dark");
        preferenceType.GetField("Acrylic").SetValue(preferences, mode != "dark-solid");
        preferenceType.GetField("GlassOpacity").SetValue(preferences, (int?)(mode == "dark-resized" ? 35 : 68));
        type.GetMethod("WritePreferences", Static).Invoke(null, new object[] { preferences, desktop });
    }

    [STAThread]
    private static int Main(string[] args)
    {
        Require(args.Length == 6 && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted",
            "Compositor diagnostic must run on a dedicated GitHub-hosted synthetic runner");
        version = args[0]; string part = args[1]; output = args[3]; string mode = args[4]; string exe = args[5];
        Require(part == "desktop" || part == "mini", "Use one floating window per independent probe");
        Console.WriteLine("TRACE actual AppShelf.exe " + version + " " + part + " " + mode);
        Seed(args[2], part, mode);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            var start = new ProcessStartInfo(exe, "--data-dir \"" + args[2] + "\"") { UseShellExecute = false };
            using (var process = Process.Start(start))
            {
                try
                {
                    IntPtr hwnd = IntPtr.Zero;
                    DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                    string caption = part == "desktop" ? "Desktop widget" : "Mini panel";
                    while (!process.HasExited && hwnd == IntPtr.Zero && DateTime.UtcNow < deadline)
                    {
                        hwnd = FindOwnedWindow(process.Id, caption, true);
                        if (hwnd == IntPtr.Zero) Thread.Sleep(70);
                    }
                    Require(hwnd != IntPtr.Zero, "Real AppShelf.exe did not show " + caption + " from the synthetic profile");
                    Sample(hwnd, part, mode);
                    Console.WriteLine("PASS capture " + version + " " + part + " " + mode);
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        var main = FindOwnedWindow(process.Id, "AppShelf — quick launcher", false);
                        if (main != IntPtr.Zero) PostMessage(main, 0x10, IntPtr.Zero, IntPtr.Zero);
                        if (!process.WaitForExit(3500))
                        {
                            // Only the exact executable launched above, using disposable data.
                            Console.WriteLine("TRACE terminating the isolated synthetic process after capture");
                            process.Kill();
                            Require(process.WaitForExit(2000), "Synthetic AppShelf.exe did not exit");
                        }
                    }
                }
            }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { app.Shutdown(); }
    }
}
