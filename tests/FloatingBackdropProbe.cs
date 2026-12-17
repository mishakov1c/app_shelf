// Runs with DisplayModesProbe.cs in a fresh WPF STA. The product is the built AppShelf.exe.
// A scripted DWM boundary checks the unavailable paths even on a supported workstation.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using AppShelf;
using Forms = System.Windows.Forms;
using RectPx = System.Drawing.Rectangle;

public static class FloatingBackdropProbe
{
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private static readonly Type View = typeof(MainWindow).GetNestedType("FloatingShelfView", BindingFlags.NonPublic);
    private static readonly Type Controller = View.GetNestedType("BackdropController", BindingFlags.NonPublic);
    private const string Toggle = "FloatingBackdropToggle", Transparency = "FloatingBackdropTransparency";

    private static void Check(bool ok, string message)
    { if (!ok) throw new InvalidOperationException(message); }

    // Reuse the same disposable-profile, real window commands and published-binary checks as DisplayModes.
    private static object Shell(string method, params object[] args)
    { return typeof(DisplayModesProbe).GetMethod(method, Static).Invoke(null, args); }
    private static object Get(object obj, string name)
    { return obj.GetType().GetField(name, Instance).GetValue(obj); }
    private static void Set(object obj, string name, object value)
    { obj.GetType().GetField(name, Instance).SetValue(obj, value); }
    private static bool Active(object controller)
    { return (bool)Controller.GetProperty("Active", Instance).GetValue(controller, null); }
    private static int Tint(object prefs)
    { return (int)prefs.GetType().GetProperty("TintPercent", Instance).GetValue(prefs, null); }
    private static object Read(bool desktop)
    { return View.GetMethod("ReadPreferences", Static).Invoke(null, new object[] { desktop }); }
    private static IntPtr Hwnd(Window window) { return new WindowInteropHelper(window).Handle; }
    private static RectPx Bounds(Window window) { return (RectPx)Shell("Bounds", window); }

    private sealed class FakeNative : RealProxy
    {
        internal bool Allowed = true;
        internal string Fail;
        internal readonly List<string> Calls = new List<string>();
        internal FakeNative() : base(View.GetNestedType("IBackdropNative", BindingFlags.NonPublic)) { }
        public override IMessage Invoke(IMessage message)
        {
            var call = (IMethodCallMessage)message;
            bool result;
            if (call.MethodName == "IsAllowed") result = Allowed;
            else
            {
                Check((IntPtr)call.Args[0] == new IntPtr(17), "Native call targeted another HWND");
                string op = call.MethodName == "SetAttribute" ? call.Args[1] + "=" + call.Args[2] :
                    (bool)call.Args[1] ? "full" : "reset";
                Calls.Add(op);
                result = op != Fail;
            }
            return new ReturnMessage(result, null, 0, call.LogicalCallContext, call);
        }
    }

    private static void Policy()
    {
        var native = new FakeNative();
        object control = Controller.GetConstructors(Instance).Single().Invoke(new[] { native.GetTransparentProxy() });
        bool clear = false;
        Action<bool> presentation = delegate(bool on) { clear = on; native.Calls.Add(on ? "clear" : "opaque"); };
        Func<bool, bool, bool, bool, bool> apply = delegate(bool on, bool light, bool hc, bool refresh)
        {
            native.Calls.Clear();
            bool actual = (bool)Controller.GetMethod("Apply", Instance).Invoke(control,
                new object[] { new IntPtr(17), on, light, hc, presentation, refresh });
            Check(actual == Active(control) && actual == clear, "Native and WPF material diverged");
            return actual;
        };
        Func<string> trace = delegate { return String.Join(",", native.Calls); };
        const string restore = "opaque,38=1,reset,20=0";
        Check(!apply(false, false, false, false) && native.Calls.Count == 0, "Off touched the blur path");
        Check(!apply(true, true, true, false) && native.Calls.Count == 0, "High contrast activated blur");
        native.Allowed = false;
        Check(!apply(true, false, false, false) && native.Calls.Count == 0, "Disabled system effects activated blur");
        native.Allowed = true;
        foreach (string failure in new[] { "33=1", "20=1", "38=3", "full" })
        {
            native.Fail = failure;
            Check(!apply(true, false, false, false) && native.Calls.Contains(failure) &&
                trace().EndsWith(restore, StringComparison.Ordinal), "Partial native failure leaked through: " + trace());
        }
        native.Fail = null;
        Check(apply(true, false, false, false) && trace() == "33=1,20=1,38=3,clear,full", "Dark material: " + trace());
        Check(apply(true, false, false, false) && native.Calls.Count == 0, "Unchanged frame was recomposed");
        Check(apply(true, true, false, false) && trace() == "33=1,20=0,38=3,clear,full", "Light material: " + trace());
        Check(apply(true, true, false, true) && native.Calls.Contains("full"), "Composition refresh was skipped");
        Check(!apply(true, true, true, false) && trace() == restore, "High contrast did not restore solid");
        Check(apply(true, true, false, false), "High contrast recovery failed");
        native.Allowed = false;
        Check(!apply(true, true, false, false) && trace() == restore, "Lost platform support left a transparent frame");
        native.Allowed = true;
        Check(apply(true, false, false, false), "Platform recovery failed");
        native.Fail = "38=1";
        Check(!apply(false, false, false, false) && trace() == restore, "Failed native reset did not restore WPF opacity");
        Console.WriteLine("PASS backdrop policy: square corners, themes, partial failures, high contrast, disable and recovery");
    }

    private static void DefaultsAndPlacement()
    {
        foreach (bool desktop in new[] { true, false })
        {
            object prefs = Read(desktop);
            Check(!(bool)Get(prefs, "BackdropEnabled") && Tint(prefs) == 70, "Missing keys must be off with 30% transparency");
            foreach (int number in new[] { -1, 0, 20, 70, 100, 101 })
            {
                Set(prefs, "BackdropTintPercent", number);
                Check(Tint(prefs) == (number < 0 || number > 100 ? 70 : number), "Invalid tint handling");
            }
            var work = new RectPx(-1920, -240, 1920, 1080);
            double width = desktop ? 311 : 320, height = desktop ? 398 : 80;
            foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 })
            {
                var rect = (RectPx)View.GetMethod("Placement", Static).Invoke(null,
                    new object[] { work, 1.0, 0.0, width, height, scale });
                Check(work.Contains(rect) && rect.Right == work.Right && rect.Top == work.Top &&
                    rect.Width == Math.Round(width * scale) && rect.Height == Math.Round(height * scale),
                    "Negative-origin placement or DPI rounding changed");
            }
        }
        Console.WriteLine("PASS synthetic placement 100/125/150/200%; physical mixed-DPI movement remains manual");
    }

    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        if (root is Button) yield return (Button)root;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var button in Buttons(VisualTreeHelper.GetChild(root, index))) yield return button;
    }

    private static MenuItem Item(ItemsControl menu, string tag)
    { return menu.Items.OfType<MenuItem>().Single(x => Object.Equals(x.Tag, tag)); }
    private static ContextMenu BackdropMenu(Window window)
    {
        var menu = new ContextMenu();
        View.GetMethod("AddBackdropMenu", Instance).Invoke(window, new object[] { menu });
        return menu;
    }
    private static void Click(MenuItem item)
    {
        Check(item.IsEnabled, "Inaccessible control: " + item.Tag);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Shell("Drain");
    }
    private static ContextMenu opened;
    private static void VerifyEntryPoint(Window window)
    {
        var button = Buttons(window).Single(x => AutomationProperties.GetName(x) == "Configure composition");
        Check(button.IsVisible && button.IsEnabled && button.Content != null, "Configuration icon missing");
        opened = null;
        try
        {
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Shell("Drain");
            Check(opened != null && Item(opened, Toggle).IsCheckable && !Item(opened, Toggle).IsChecked &&
                !Item(opened, Transparency).IsEnabled, "Real composition menu did not offer an opt-in");
        }
        finally { if (opened != null) opened.IsOpen = false; opened = null; Shell("Drain"); }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private static void PlainMain(Window window)
    {
        int value;
        Check(window.IsVisible && (DwmGetWindowAttribute(Hwnd(window), 38, out value, 4) != 0 || value == 0 || value == 1),
            "Backdrop leaked into Main");
    }

    private static bool Verify(Window w, bool enabled, int transparency, bool light)
    {
        object prefs = Get(w, "prefs");
        bool active = Active(Get(w, "backdrop"));
        var frame = (Border)w.Content;
        var chrome = WindowChrome.GetWindowChrome(w);
        var menu = BackdropMenu(w);
        var toggle = Item(menu, Toggle);
        var options = Item(menu, Transparency);
        Check(w.IsVisible && !w.ShowInTaskbar && !w.AllowsTransparency && w.WindowStyle == WindowStyle.None &&
            w.Opacity == 1 && frame.Opacity == 1 && w.Effect == null && frame.Effect == null &&
            frame.CornerRadius == new CornerRadius(0) && frame.BorderThickness == new Thickness(1) &&
            (chrome == null || chrome.CornerRadius == new CornerRadius(0)), "Window shape, effects or opacity changed");
        Check(Buttons(w).Any(b => b.IsVisible && b.IsEnabled && b.Opacity == 1 && b.Effect == null &&
            b.Content != null && AutomationProperties.GetName(b) == "Configure composition"), "Action icon missing or faded");
        Check((bool)Get(prefs, "BackdropEnabled") == enabled && Tint(prefs) == 100 - transparency &&
            (bool)Get(w, "light") == light && toggle.IsChecked == enabled &&
            options.IsEnabled == enabled && options.Items.Count == 9, "Preference/menu mismatch");
        int limit = !light && (bool)View.GetMethod("DesktopWantsLight", Static).Invoke(null, null) ? 10 : 80;
        int effective = Math.Min(limit, transparency);
        for (int percent = 0; percent <= 80; percent += 10)
        {
            var item = Item(options, Transparency + percent);
            Check(item.IsChecked == (percent == effective) && (!enabled || item.IsEnabled == (percent <= limit)),
                "Effective transparency or contrast guard changed");
        }
        int attribute;
        bool readable = DwmGetWindowAttribute(Hwnd(w), 38, out attribute, 4) == 0;
        var fill = (SolidColorBrush)frame.Background;
        var expected = SystemParameters.HighContrast ? SystemColors.WindowColor :
            light ? Color.FromRgb(242, 246, 252) : Color.FromRgb(21, 35, 55);
        Check(fill.Color.R == expected.R && fill.Color.G == expected.G && fill.Color.B == expected.B && fill.Opacity == 1,
            "Wrong background palette");
        if (active)
        {
            Check(enabled && !SystemParameters.HighContrast && (!readable || attribute == 3) &&
                ((SolidColorBrush)w.Background).Color.A == 0 && fill.Color.A == (byte)Math.Round((100-effective)*255.0/100) &&
                (chrome == null || chrome.GlassFrameThickness == WindowChrome.GlassFrameCompleteThickness),
                "Transient backdrop, active chrome or tint alpha is incorrect");
            int corner;
            Check(DwmGetWindowAttribute(Hwnd(w), 33, out corner, 4) != 0 || corner == 1, "DWM rounded the window");
        }
        else
        {
            Check(Object.ReferenceEquals(w.Background, fill) && fill.Color.A == 255 &&
                (!readable || attribute == 0 || attribute == 1) &&
                (chrome == null || chrome.GlassFrameThickness == new Thickness(0)), "Fallback is not fully opaque");
            Check(!enabled || !String.IsNullOrEmpty(AutomationProperties.GetHelpText(toggle)), "Missing fallback explanation");
        }
        return active;
    }

    private static void Theme(Window window, string choice)
    {
        Set(Get(window, "prefs"), "Theme", choice);
        View.GetMethod("Changed", Instance).Invoke(window, null);
        Shell("Drain");
    }

    private static void VerifyMode(Window w, bool desktop, int chosen)
    {
        Shell("CheckPlainFloating", w, desktop);
        VerifyEntryPoint(w);
        Verify(w, false, 30, desktop);
        Theme(w, "light");
        var handle = Hwnd(w);
        var before = Bounds(w);
        Click(Item(BackdropMenu(w), Toggle));
        Verify(w, true, 30, true);
        foreach (int choice in new[] { 0, 80, chosen })
        {
            Click(Item(Item(BackdropMenu(w), Transparency), Transparency + choice));
            Verify(w, true, choice, true);
        }
        Check(handle == Hwnd(w) && before == Bounds(w), "A background-only choice moved, resized or replaced the HWND");
        Theme(w, "dark");
        Verify(w, true, chosen, false);
        // Exercise the actual hook without posting a fictitious DPI pointer to Windows.
        foreach (int message in new[] { 0x02E0, 0x031E, 0x031A, 0x001A, 0x0218 })
        {
            object[] args = { handle, message, new IntPtr(10), IntPtr.Zero, false };
            View.GetMethod("BackdropWindowMessage", Instance).Invoke(w, args);
            Check(!(bool)args[4], "Backdrop ate another window handler's message");
        }
        Shell("Drain");
        Verify(w, true, chosen, false);
        Click(Item(BackdropMenu(w), Toggle));
        Verify(w, false, chosen, false);
        Theme(w, "light");
        Verify(w, false, chosen, true);
        Click(Item(BackdropMenu(w), Toggle));
        Verify(w, true, chosen, true);
        Check((bool)Get(Read(desktop), "BackdropEnabled") && Tint(Read(desktop)) == 100 - chosen,
            "Saved mode did not retain independent transparency");
    }

    private static void Idle(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += delegate { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }
    private static double IdleCpu(Process process)
    {
        Idle(300);
        var start = process.TotalProcessorTime;
        var sw = Stopwatch.StartNew();
        Idle(1200);
        process.Refresh();
        return 100 * (process.TotalProcessorTime - start).TotalMilliseconds / sw.Elapsed.TotalMilliseconds;
    }
    private static void Collect(Process process)
    {
        Shell("Drain"); GC.Collect(); GC.WaitForPendingFinalizers(); Shell("Drain"); GC.Collect(); process.Refresh();
    }
    private static void Churn(Window mini)
    {
        using (var p = Process.GetCurrentProcess())
        {
            Click(Item(BackdropMenu(mini), Toggle));
            double baseline = IdleCpu(p);
            Collect(p);
            long bytes = p.PrivateMemorySize64;
            int handles = p.HandleCount;
            for (int i = 0; i < 12; i++)
            {
                Click(Item(BackdropMenu(mini), Toggle));
                Click(Item(BackdropMenu(mini), Toggle));
            }
            Click(Item(BackdropMenu(mini), Toggle));
            bool active = Verify(mini, true, 40, true);
            double after = IdleCpu(p);
            Collect(p);
            double growth = (p.PrivateMemorySize64 - bytes) / 1048576.0;
            int extra = p.HandleCount - handles;
            Console.WriteLine("INFO 12 on/off cycles: active={0}, private delta={1:F1}MiB, handles delta={2}, idle single core {3:F1}% -> {4:F1}%",
                active, growth, extra, baseline, after);
            Check(growth <= 64 && extra <= 100 && after <= baseline + 25, "Material churn caused gross resource growth or a busy loop");
        }
    }

    public static void Run(string temp, string oldExe, string evidence)
    {
        typeof(DisplayModesProbe).GetField("data", Static).SetValue(null, temp);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Shell("ProductCall", "FluentUi", "Install", new object[] { app });
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler(delegate(object sender, RoutedEventArgs e) { opened = (ContextMenu)sender; }));
        try
        {
            Policy();
            Shell("NewProfile", "paired", "en-US", false);
            DefaultsAndPlacement();
            string profile = ConfigStore.DirectoryPath;
            string journal = File.ReadAllText((string)Shell("JournalFile"));
            Shell("SeedLegacyFloating", true); Shell("SeedLegacyFloating", false);
            if (!String.IsNullOrEmpty(oldExe))
            {
                Shell("ActualLaunch", oldExe, profile);
                Shell("CheckUpgradeProfile", profile, "Published beta.14", journal);
                Shell("ActualLaunch", typeof(MainWindow).Assembly.Location, profile);
                Shell("CheckUpgradeProfile", profile, "Backdrop candidate", journal);
                Console.WriteLine("PASS pinned beta.14 -> backdrop candidate, nonempty profile");
            }
            var main = (Window)Shell("Open", false, false);
            var original = main.Content; var mainHandle = Hwnd(main);
            PlainMain(main);
            Shell("Choose", "Desktop");
            VerifyMode((Window)Shell("Desktop"), true, 60);
            Check(!(bool)Get(Read(false), "BackdropEnabled"), "Compact enabled Mini");
            Shell("Choose", "Mini");
            var mini = (Window)Shell("Mini");
            VerifyMode(mini, false, 40);
            Churn(mini);
            Click(Item(BackdropMenu(mini), Toggle));
            Check(!(bool)Get(Read(false), "BackdropEnabled") && (bool)Get(Read(true), "BackdropEnabled"),
                "Disabling Mini disabled Compact");
            Shell("ClickFloating", mini, "FloatingMain");
            PlainMain(main);
            Check(Hwnd(main) == mainHandle && main.Content == original, "Main window or its content was replaced");
            Shell("DisposeMain");
            Shell("Open", false, false);
            Shell("Choose", "Desktop");
            var compact = (Window)Shell("Desktop");
            bool native = Verify(compact, true, 60, true);
            Check(!compact.Topmost && Math.Abs(compact.ActualWidth - 311) < 4 &&
                Math.Abs(compact.ActualHeight - 398) < 4, "Compact size or stacking lost on restart");
            Shell("Choose", "Mini");
            mini = (Window)Shell("Mini");
            Verify(mini, false, 40, true);
            Check(mini.Topmost && File.ReadAllText((string)Shell("JournalFile")) == journal,
                "Mini pin or workout history changed");
            Shell("DisposeMain");
            Console.WriteLine("PASS floating backdrop contract: independent menus, palettes, geometry, fallback, restart and Main isolation");
            FloatingBackdropCapture.Record(evidence, native);
        }
        finally { Shell("DisposeMain"); app.Shutdown(); }
    }
}
