// Optional evidence only: launched EXE, synthetic data, no screen/DC capture.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

public static class TabataStandaloneCapture
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    delegate bool WindowCallback(IntPtr hwnd, IntPtr data);

    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder title, int size);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);

    static bool Owned(IntPtr hwnd, int id) {
        uint pid;
        return hwnd != IntPtr.Zero && IsWindowVisible(hwnd) &&
            GetWindowThreadProcessId(hwnd, out pid) != 0 && pid == (uint)id;
    }

    static T Wait<T>(Func<T> get, string missing) where T : class {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 7000) {
            try { T value = get(); if (value != null) return value; }
            catch (ElementNotAvailableException) {}
            Thread.Sleep(90);
        }
        throw new InvalidOperationException(missing);
    }

    static AutomationElement Window(Process process, bool timer)
    {
        return Wait(delegate {
            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr h, IntPtr unused) {
                if (!Owned(h, process.Id)) return true;
                var caption = new StringBuilder(150);
                GetWindowText(h, caption, caption.Capacity);
                string title = caption.ToString();
                if (timer ? title != "AppShelf \u2014 Timers" : title != "AppShelf \u2014 quick launcher") return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found == IntPtr.Zero ? null : AutomationElement.FromHandle(found);
        }, timer ? "Timer HWND unavailable" : "Main HWND unavailable");
    }

    static AutomationElement Find(AutomationElement window, string name, ControlType type)
    {
        return Wait(delegate {
            Condition condition = new AndCondition(new PropertyCondition(AutomationElement.NameProperty,name),
                new PropertyCondition(AutomationElement.IsOffscreenProperty,false));
            if (type != null) condition = new AndCondition(condition,new PropertyCondition(AutomationElement.ControlTypeProperty,type));
            return window.FindFirst(TreeScope.Descendants,condition);
        }, "Visible UI element unavailable: " + name);
    }

    static void Capture(AutomationElement timer, int pid, string path, bool light)
    {
        IntPtr hwnd = new IntPtr(timer.Current.NativeWindowHandle);
        Rect r;
        if (!Owned(hwnd,pid) || !GetClientRect(hwnd,out r) ||
            r.Right < 240 || r.Bottom < 160 || r.Right > 4000 || r.Bottom > 3000)
            throw new InvalidOperationException("Unsafe or invalid candidate client bounds");
        using (var bitmap = new Bitmap(r.Right,r.Bottom,PixelFormat.Format32bppRgb)) {
            using (Graphics graphics = Graphics.FromImage(bitmap)) {
                IntPtr dc = graphics.GetHdc();
                try {
                    // PW_CLIENTONLY | PW_RENDERFULLCONTENT; never substitute desktop capture.
                    if (!PrintWindow(hwnd,dc,3)) throw new InvalidOperationException("PrintWindow failed");
                }
                finally { graphics.ReleaseHdc(dc); }
            }
            int paletteSamples = 0, low = 255, high = 0;
            int expectedSurface = light ? 0xF0E9FB : 0x29243D;
            for (int y=0; y<bitmap.Height; y+=7)
                for (int x=0; x<bitmap.Width; x+=7) {
                    Color c = bitmap.GetPixel(x,y);
                    int l = (c.R*3+c.G*6+c.B)/10;
                    low = Math.Min(low,l);
                    high = Math.Max(high,l);
                    if ((c.ToArgb() & 0xFFFFFF) == expectedSurface) paletteSamples++;
                }
            if (high-low < 70 || paletteSamples < 15)
                throw new InvalidOperationException("Client pixels blank or do not match requested theme");
            bitmap.Save(path,ImageFormat.Png);
        }
    }

    public static void Run(string exe, string profile, string path, bool light)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            !Environment.UserInteractive)
            throw new InvalidOperationException("Not an interactive GitHub-hosted runner");
        using (var child = Process.Start(new ProcessStartInfo(exe,"--data-dir \"" + profile + "\"") { UseShellExecute = false })) {
            try {
                var main = Window(child,false);
                var footer = Find(main,"Timers",ControlType.Button);
                ((InvokePattern)footer.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                var timer = Window(child,true);
                var tab = Find(timer,"Tabata",ControlType.TabItem);
                ((SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                var start = Find(timer,"Start",ControlType.Button);
                ((InvokePattern)start.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                Find(timer,"Pause",ControlType.Button);
                // Work name from the isolated fixture. Checking it avoids mistaking Prepare for Work.
                Find(timer,"Synthetic squat",null);
                Thread.Sleep(180);
                Capture(timer,child.Id,path,light);
            }
            finally {
                if (!child.HasExited) { child.Kill(); child.WaitForExit(3000); }
            }
        }
    }
}
