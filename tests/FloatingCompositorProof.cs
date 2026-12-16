// Diagnostic only: compare real WPF compositor pixels for the two actual built products.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AppShelf;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

internal static class FloatingCompositorProof
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Assembly Product = typeof(MainWindow).Assembly;
    private static readonly Color Left = Color.FromRgb(73, 116, 139);
    private static readonly Color Right = Color.FromRgb(176, 135, 90);
    private static MainWindow main;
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
    [DllImport("dwmapi.dll")]
    private static extern int DwmIsCompositionEnabled(out int enabled);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr region);
    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);


    private static void Require(bool ok, string message)
    { if (!ok) throw new InvalidOperationException(message); }
    private static object Field(object o, string n)
    { return o.GetType().GetField(n, Instance).GetValue(o); }
    private static void Field(object o, string n, object value)
    { o.GetType().GetField(n, Instance).SetValue(o, value); }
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
    private static void Choose(string key)
    {
        foreach (DictionaryEntry command in (IDictionary)Field(main, "_viewCommands"))
            if (command.Key.ToString() == key)
            {
                ((MenuItem)command.Value).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Drain();
                return;
            }
        throw new InvalidOperationException("Missing View command: " + key);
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
    private static void Sample(Window view, string part, string mode)
    {
        var hwnd = new WindowInteropHelper(view).Handle;
        var work = Forms.Screen.FromHandle(hwnd).WorkingArea;
        var before = Bounds(hwnd);
        int x = work.Left + (work.Width - before.Width) / 2, y = work.Top + (work.Height - before.Height) / 2;
        Require(SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x15), "Cannot position synthetic fixture");
        Drain();
        var b = Bounds(hwnd);
        var area = b; area.Inflate(44, 44);
        Require(Forms.Screen.FromHandle(hwnd).Bounds.Contains(area) && b.Width >= 72 && b.Height >= 30,
            "Synthetic runner screen too small for safe comparative capture");

        var screen = new Grid();
        screen.ColumnDefinitions.Add(new ColumnDefinition());
        screen.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new Border { Background = new SolidColorBrush(Left) };
        var right = new Border { Background = new SolidColorBrush(Right) };
        screen.Children.Add(left);
        Grid.SetColumn(right, 1); screen.Children.Add(right);
        var cover = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, Content = screen, Width = 10, Height = 10 };
        bool pinned = view.Topmost;
        try
        {
            cover.Show();
            view.Topmost = true;
            Require(SetWindowPos(new WindowInteropHelper(cover).Handle, hwnd, area.Left, area.Top,
                area.Width, area.Height, 0x10), "Cannot cover the entire diagnostic capture area");
            Drain(); DwmFlush(); Thread.Sleep(120); Drain(); DwmFlush();
            int backdrop;
            int attr = DwmGetWindowAttribute(hwnd, 38, out backdrop, sizeof(int));
            int corner, composition;
            int cornerResult = DwmGetWindowAttribute(hwnd, 33, out corner, sizeof(int));
            int compositionResult = DwmIsCompositionEnabled(out composition);
            var region = CreateRectRgn(0, 0, 0, 0);
            int regionKind;
            try { regionKind = GetWindowRgn(hwnd, region); }
            finally { if (region != IntPtr.Zero) DeleteObject(region); }
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(view);
            RectPx rawVisible;
            int visibleResult = DwmGetFrameBounds(hwnd, 9, out rawVisible, Marshal.SizeOf(typeof(RectPx)));
            var visible = Drawing.Rectangle.FromLTRB(rawVisible.Left, rawVisible.Top, rawVisible.Right, rawVisible.Bottom);
            bool useVisible = visibleResult == 0 && visible.Width >= 24 && visible.Height >= 24 && area.Contains(visible);
            if (!useVisible) visible = b;
            Console.WriteLine("POLICY " + version + " " + part + " " + mode +
                " dwmComposition=" + compositionResult + "/" + composition + " cornerPreference=" + cornerResult +
                "/" + corner + " nativeRegion=" + regionKind + " chromeGlass=" +
                (chrome == null ? "none" : chrome.GlassFrameThickness.ToString()) +
                " active=" + view.IsActive + " windowBounds=" + b + " visibleBounds=" + visible +
                " usesDwmVisibleBounds=" + useVisible);
            foreach (bool layered in new[] { false, true })
            {
                using (var bmp = Grab(area, layered))
                {
                    const int margin = 44;
                    Require(Rgb(bmp.GetPixel(2, 2)) == Rgb(Left) && Rgb(bmp.GetPixel(2, area.Height - 3)) == Rgb(Left) &&
                        Rgb(bmp.GetPixel(area.Width - 3, 2)) == Rgb(Right) &&
                        Rgb(bmp.GetPixel(area.Width - 3, area.Height - 3)) == Rgb(Right),
                        "Diagnostic capture did not show its own synthetic cover; no image saved");
                    int innerWidth = b.Width / 2 - 12, innerHeight = b.Height - 20;
                    int lc = MostCommon(bmp, margin + 8, margin + 10, innerWidth, innerHeight);
                    int rc = MostCommon(bmp, margin + b.Width / 2 + 4, margin + 10, innerWidth, innerHeight);
                    int cornerY = visible.Top - area.Top + 1;
                    int cornerL = Rgb(bmp.GetPixel(visible.Left - area.Left + 1, cornerY));
                    int cornerR = Rgb(bmp.GetPixel(visible.Right - area.Left - 2, cornerY));
                    string method = layered ? "captureblt" : "sourcecopy";
                    Console.WriteLine("VISUAL " + version + " " + part + " " + mode + " " + method +
                        " native=" + AutomationProperties.GetItemStatus(view) + " dwm=" + attr + "/" + backdrop +
                        " interior=" + Hex(lc) + "/" + Hex(rc) + " corners=" + Hex(cornerL) + "/" + Hex(cornerR));
                    bmp.Save(Path.Combine(output, version + "-" + part + "-" + mode + "-" + method + ".png"), ImageFormat.Png);
                }
            }
        }
        finally
        {
            cover.Close();
            view.Topmost = pinned;
            Drain();
        }
    }
    private static void Cases(Window window, string part)
    {
        Require(window != null && window.IsVisible, "The actual View menu did not open " + part);
        var prefs = Field(window, "prefs");
        Field(prefs, "GlassOpacity", (int?)68);
        var changed = window.GetType().GetMethod("Changed", Instance);
        foreach (string mode in new[] { "dark-solid", "dark-acrylic", "light-acrylic", "dark-restored" })
        {
            Field(prefs, "Theme", mode.StartsWith("light", StringComparison.Ordinal) ? "light" : "dark");
            Field(prefs, "Acrylic", mode != "dark-solid");
            changed.Invoke(window, null);
            Drain();
            if (part == "desktop" && mode == "dark-restored")
            {
                window.Height += 30;
                Drain();
            }
            Console.WriteLine("TRACE " + version + " " + part + " " + mode + " before capture");
            Sample(window, part, mode);
        }
    }
    [STAThread]
    private static int Main(string[] args)
    {
        Require(args.Length == 4 && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted",
            "Compositor diagnostic must run on a dedicated GitHub-hosted synthetic runner");
        version = args[0]; string part = args[1]; output = args[3];
        Require(part == "desktop" || part == "mini", "Use exactly one floating window per independent probe");
        Console.WriteLine("TRACE " + version + " " + part + " start");
        Directory.CreateDirectory(args[2]); Directory.CreateDirectory(output);
        ProductCall("AppProfile", "Configure", args[2]);
        ProductCall("ConfigStore", "UseDataDirectory", args[2]);
        var config = new AppConfig { InterfaceLanguage = "en-US", ShowWeather = false, ShowNetwork = false,
            CloseToTray = false, AutomaticBackupsEnabled = false, SoundsEnabled = false };
        ConfigStore.Save(config);
        Console.WriteLine("TRACE " + version + " synthetic profile ready");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ProductCall("FluentUi", "Install", app);
        try
        {
            main = new MainWindow(false) { ShowActivated = false };
            Console.WriteLine("TRACE " + version + " main constructed");
            main.Show(); Drain();
            Console.WriteLine("TRACE " + version + " main visible");
            Choose(part == "desktop" ? "Desktop" : "Mini");
            Console.WriteLine("TRACE " + version + " " + part + " opened with View");
            Cases((Window)Field(main, part == "desktop" ? "_desktopShelf" : "_miniShelf"), part);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            Console.WriteLine("TRACE " + version + " closing synthetic AppShelf");
            if (main != null) { Field(main, "_explicitExitRequested", true); main.Close(); }
            app.Shutdown();
        }
    }
}
