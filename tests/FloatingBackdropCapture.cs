// Optional evidence, never a visual pass. Only a clean GitHub-hosted runner can request it.
// Each snapshot is from the standalone candidate EXE on a new synthetic profile, not a WPF render.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using AppShelf;

internal static partial class FloatingBackdropCapture
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder caption, int length);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    private sealed class Fixture : Form
    {
        internal bool SwapSides;
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.FromArgb(29, 185, 144));
            for (int x = 12; x < Width - 12; x += 12)
                e.Graphics.FillRectangle((x < Width / 2) != SwapSides ? Brushes.MidnightBlue : Brushes.Orange,
                    x, 0, 7, Height);
        }
    }

    private static Rectangle Bounds(IntPtr hwnd)
    {
        NativeRect r;
        return GetWindowRect(hwnd, out r) ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : Rectangle.Empty;
    }

    private static IntPtr Find(Process child, string title)
    {
        var timer = Stopwatch.StartNew();
        var caption = new StringBuilder(100);
        while (timer.ElapsedMilliseconds < 4500 && !child.HasExited)
        {
            for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2))
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (pid == child.Id && IsWindowVisible(h) && GetWindowText(h, caption, 100) > 0 &&
                    caption.ToString() == title) return h;
            }
            Thread.Sleep(75);
        }
        return IntPtr.Zero;
    }

    // Fail closed on occlusion, unexpected Z-order, repositioning or invalid screen coordinates.
    private static bool Isolated(IntPtr target, IntPtr fixture, Rectangle area, int expectedPid)
    {
        uint pid;
        GetWindowThreadProcessId(target, out pid);
        if (pid != expectedPid || !Screen.FromRectangle(area).WorkingArea.Contains(area) ||
            Bounds(fixture) != area || Rectangle.Inflate(Bounds(target), 16, 16) != area) return false;
        bool seen = false;
        for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2))
        {
            if (!IsWindowVisible(h)) continue;
            if (h == fixture) return seen;
            if (h == target) seen = true;
            else if (Bounds(h).IntersectsWith(area)) return false;
        }
        return false;
    }

    private static bool TryForeground(IntPtr expected)
    {
        if (GetForegroundWindow() == expected) return true;
        // Normal Win32 activation only. The hosted runner can deny it; never substitute a visible HWND.
        SetForegroundWindow(expected);
        var wait = Stopwatch.StartNew();
        while (wait.ElapsedMilliseconds < 800)
        {
            Application.DoEvents();
            if (GetForegroundWindow() == expected) return true;
            Thread.Sleep(40);
        }
        return GetForegroundWindow() == expected;
    }

    private static Rectangle FocusSinkBounds(Rectangle area)
    {
        Rectangle work = Screen.FromRectangle(area).WorkingArea;
        foreach (int x in new[] { work.Left + 8, work.Right - 40 })
            foreach (int y in new[] { work.Top + 8, work.Bottom - 40 })
            {
                var bounds = new Rectangle(x, y, 32, 32);
                if (work.Contains(bounds) && !area.IntersectsWith(bounds)) return bounds;
            }
        return Rectangle.Empty;
    }

    private static bool ShowFocusSink(Form sink)
    {
        if (sink == null) return false;
        if (!sink.Visible) sink.Show();
        return TryForeground(sink.Handle);
    }

    private static string TakePicture(string folder, string name, IntPtr target, IntPtr fixture, Rectangle area,
        int processId, int material, IntPtr expectedForeground)
    {
        bool active = expectedForeground == target;
        string foreground = active ? "target" : "synthetic sink";
        Thread.Sleep(330); // Allow activation/deactivation to reach the compositor.
        if (DwmFlush() != 0 || !Isolated(target, fixture, area, processId))
            return name + ": BLOCKED occlusion or no interactive DWM";
        int observedType;
        if (DwmGetWindowAttribute(target, 38, out observedType, 4) != 0 ||
            (material == 3 ? observedType != 3 : (observedType != 0 && observedType != 1)))
            return name + ": BLOCKED DWM type changed";
        using (var bitmap = new Bitmap(area.Width, area.Height))
        {
            if (GetForegroundWindow() != expectedForeground)
                return name + ": BLOCKED missing foreground " + foreground;
            using (var g = Graphics.FromImage(bitmap)) g.CopyFromScreen(area.Location, Point.Empty, area.Size);
            if (GetForegroundWindow() != expectedForeground || !Isolated(target, fixture, area, processId))
                return name + ": BLOCKED desktop or focus changed during capture";
            foreach (int x in new[] { 4, area.Width - 5 })
                foreach (int y in new[] { 4, area.Height - 5 })
                {
                    var c = bitmap.GetPixel(x, y);
                    if (Math.Abs(c.R-29) > 5 || Math.Abs(c.G-185) > 5 || Math.Abs(c.B-144) > 5)
                        return name + ": BLOCKED synthetic board signature missing";
                }
            bitmap.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
            return name + ": CAPTURED standalone EXE; foreground=" + foreground + "; DWM type=" +
                observedType + "; visual inspection required";
        }
    }

    private static void Seed(string name, bool desktop, string theme, bool enabled)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        typeof(DisplayModesProbe).GetMethod("NewProfile", flags).Invoke(null, new object[] { name, "en-US", false });
        Type view = typeof(MainWindow).GetNestedType("FloatingShelfView", BindingFlags.NonPublic);
        var prefs = view.GetMethod("ReadPreferences", flags).Invoke(null, new object[] { desktop });
        Type t = prefs.GetType();
        t.GetField("Theme").SetValue(prefs, theme);
        t.GetField("X").SetValue(prefs, 0.5);
        t.GetField("Y").SetValue(prefs, 0.5);
        t.GetField("BackdropEnabled").SetValue(prefs, enabled);
        t.GetField("BackdropTintPercent").SetValue(prefs, 40);
        var hidden = (IList)t.GetField("Hidden").GetValue(prefs);
        foreach (string key in new[] { "weather", "music", "timer" }) hidden.Add(key);
        view.GetMethod("WritePreferences", flags).Invoke(null, new object[] { prefs, desktop });
        File.WriteAllText(Path.Combine(ConfigStore.LocalDataDirectory, "display-modes.json"),
            "{\"version\":2,\"mode\":\"" + (desktop ? "compact" : "mini") + "\"}", new UTF8Encoding(false));
    }

    private static string RecordOne(string folder, bool desktop, string theme, bool enabled)
    {
        string name = "backdrop-" + (desktop ? "compact" : "mini") + "-" + theme + (enabled ? "-requested" : "-solid");
        Seed(name, desktop, theme, enabled);
        var start = new ProcessStartInfo(typeof(MainWindow).Assembly.Location,
            "--data-dir \"" + ConfigStore.DirectoryPath + "\"") { UseShellExecute = false };
        using (var process = Process.Start(start))
        {
            try
            {
                IntPtr target = Find(process, desktop ? "Compact mode" : "Mini mode");
                if (target == IntPtr.Zero) return name + ": BLOCKED no isolated target";
                Thread.Sleep(300);
                int material;
                if (DwmGetWindowAttribute(target, 38, out material, 4) != 0 ||
                    (enabled ? material != 3 : (material != 0 && material != 1)))
                    return name + ": BLOCKED no matching DWM material";
                Rectangle area = Rectangle.Inflate(Bounds(target), 16, 16);
                if (area.Width < 90 || area.Width > 1200 || area.Height < 64 || area.Height > 1400)
                    return name + ": BLOCKED unsafe bounds";
                using (var board = new Fixture { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual, Bounds = area })
                {
                    board.Show();
                    if (!SetWindowPos(board.Handle, target, area.X, area.Y, area.Width, area.Height, 0x10))
                        return name + ": BLOCKED cannot position test backdrop";
                    board.Refresh(); Application.DoEvents();
                    if (!Isolated(target, board.Handle, area, process.Id))
                        return name + ": BLOCKED initial synthetic isolation failed";
                    Rectangle sinkBounds = FocusSinkBounds(area);
                    using (var sink = sinkBounds.IsEmpty ? null : new Form
                    {
                        FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
                        StartPosition = FormStartPosition.Manual, Bounds = sinkBounds
                    })
                    {
                        // A disposable startup restore can deliberately show without activating.
                        // Do not let that path silently turn the requested material into an inactive fallback.
                        if (!TryForeground(target) && !(ShowFocusSink(sink) && TryForeground(target)))
                            return name + ": BLOCKED runner did not activate the target";
                        string activeCapture = TakePicture(folder, name, target, board.Handle, area,
                            process.Id, material, target);
                        if (!enabled || !activeCapture.StartsWith(name + ": CAPTURED", StringComparison.Ordinal))
                            return activeCapture;
                        string inactive = name + "-inactive";
                        if (!ShowFocusSink(sink))
                            return activeCapture + Environment.NewLine + inactive + ": BLOCKED missing synthetic focus sink";
                        return activeCapture + Environment.NewLine + TakePicture(folder, inactive, target,
                            board.Handle, area, process.Id, material, sink.Handle);
                    }
                }
            }
            finally
            {
                // Only this test's own disposable, tray-capable child, never a live user process.
                if (!process.HasExited && (!process.CloseMainWindow() || !process.WaitForExit(600)))
                { if (!process.HasExited) process.Kill(); process.WaitForExit(2000); }
            }
        }
    }

    internal static void Record(string folder, bool supported)
    {
        var log = new List<string> {
            "MANUAL: inspect desktop blur, all edges, icon contrast, mixed DPI, monitor moves and sustained power use."
        };
        bool hostedFixture = !String.IsNullOrEmpty(folder) && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted";
        if (!supported || !Environment.UserInteractive)
            log.Add("BLOCKED: no active system material or interactive session; no visual PASS.");
        else if (!hostedFixture)
            log.Add("BLOCKED: capture disabled outside isolated hosted evidence lane.");
        else
            foreach (bool desktop in new[] { true, false })
                foreach (string theme in new[] { "light", "dark" })
                    foreach (bool enabled in new[] { false, true })
                    {
                        try { log.Add(RecordOne(folder, desktop, theme, enabled)); }
                        catch (System.ComponentModel.Win32Exception) { log.Add("BLOCKED: desktop not capturable"); }
                    }
        if (hostedFixture && Environment.UserInteractive)
            foreach (bool light in new[] { true, false })
            {
                try { log.Add(RecordNative(folder, light)); }
                catch (System.ComponentModel.Win32Exception) { log.Add("BLOCKED: native control desktop not capturable"); }
            }
        foreach (string line in log) Console.WriteLine(line);
        if (!String.IsNullOrEmpty(folder)) File.WriteAllLines(Path.Combine(folder, "backdrop-status.txt"), log.ToArray());
    }
}
