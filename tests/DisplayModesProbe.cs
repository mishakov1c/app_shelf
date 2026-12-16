// Real compiled AppShelf HWNDs, with disposable local data and no live providers.
using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppShelf;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

public static class DisplayModesProbe
{
    private static readonly Assembly Product = typeof(MainWindow).Assembly;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static string data, published;
    private static MainWindow main;
    private static int passed, failures;
    private const string EntryId = "00000000-0000-4000-8000-000000000089";
    private const string JournalFixture = "{\"schemaVersion\":1,\"exercises\":[],\"workouts\":[]}";

    private static void Assert(bool value, string why)
    { if (!value) throw new InvalidOperationException(why); }
    private static object Get(object obj, string field)
    { return obj.GetType().GetField(field, Instance).GetValue(obj); }
    private static void Set(object obj, string field, object value)
    { obj.GetType().GetField(field, Instance).SetValue(obj, value); }
    private static object Call(object obj, string method, params object[] args)
    { return obj.GetType().GetMethod(method, Instance).Invoke(obj, args); }
    private static object ProductCall(string type, string method, params object[] args)
    { return Product.GetType("AppShelf." + type, true).GetMethods(Static).Single(x => x.Name == method &&
        x.GetParameters().Length == args.Length).Invoke(null, args); }
    private static void Drain()
    {
        DispatcherFrame frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate { frame.Continue = false; }));
        Dispatcher.PushFrame(frame);
    }

    private static string JournalFile()
    { return Path.Combine(ConfigStore.DirectoryPath, "WorkoutJournal", "journal.json"); }

    private static void NewProfile(string name, string language = "ru-RU", bool topmost = false)
    {
        string path = Path.Combine(data, name);
        Directory.CreateDirectory(path);
        ProductCall("AppProfile", "Configure", path);
        ProductCall("ConfigStore", "UseDataDirectory", path);
        var config = new AppConfig { InterfaceLanguage = language, ShowNetwork = false, ShowWeather = false,
            ShowWorkoutJournal = true, AlwaysOnTop = topmost, CloseToTray = false, AutomaticBackupsEnabled = false,
            SoundsEnabled = false, WindowPlacementSaved = true, WindowLeft = 75, WindowTop = 80, WindowWidth = 720,
            WindowHeight = 505 };
        config.Items.Add(new AppItem { Name = "Synthetic local folder", Path = path, Kind = "folder" });
        ConfigStore.Save(config);
        var jsonStore = Activator.CreateInstance(Product.GetType("AppShelf.JsonReminderStore",true),Instance,
            null,new object[] { Path.Combine(path,"reminders.json") },null);
        ProductCall("ReminderStore","SelectBackend",jsonStore);
        var reminders = new ReminderDocument();
        reminders.Reminders.Add(new ReminderItem { Id = EntryId, Title = "Synthetic later reminder", Active = true,
            Repeat = "once", DueLocal = ReminderStore.ToValue(DateTime.Today.AddDays(2).AddHours(10)) });
        ReminderStore.Save(reminders);
        Directory.CreateDirectory(Path.GetDirectoryName(JournalFile()));
        File.WriteAllText(JournalFile(), JournalFixture, new UTF8Encoding(false));
    }

    private static MainWindow Open(bool launchInTray = false, bool expectQuiet = false)
    {
        main = new MainWindow(launchInTray);
        Window opened = main;
        bool flash = false;
        main.IsVisibleChanged += delegate
        {
            if (opened.IsVisible && (opened.WindowState != WindowState.Minimized || opened.ShowInTaskbar)) flash = true;
        };
        main.ShowActivated = false;
        main.Show(); Drain();
        if (expectQuiet) Assert(!flash && !main.IsVisible && !main.ShowInTaskbar, "The startup flashed the main window/taskbar");
        return main;
    }

    private static void DisposeMain()
    {
        if (main == null) return;
        Set(main, "_explicitExitRequested", true);
        main.Close(); Drain(); main = null;
    }

    private static Window Mini() { return (Window)Get(main, "_miniShelf"); }
    private static Window Desktop() { return (Window)Get(main, "_desktopShelf"); }
    private static MenuItem View(string key)
    {
        foreach (DictionaryEntry entry in (IDictionary)Get(main, "_viewCommands"))
            if (entry.Key.ToString() == key) return (MenuItem)entry.Value;
        throw new InvalidOperationException("Missing View command: " + key);
    }

    private static Forms.ToolStripMenuItem Tray(string key)
    {
        var menu = ((Forms.NotifyIcon)Get(main, "_trayIcon")).ContextMenuStrip;
        if (key == "Open" || key == "Exit") return (Forms.ToolStripMenuItem)menu.Items["AppShelfTray" + key];
        var views = (Forms.ToolStripMenuItem)menu.Items["AppShelfTrayView"];
        return (Forms.ToolStripMenuItem)views.DropDownItems["AppShelfTrayView" + key];
    }

    private static T Find<T>(DependencyObject view, string tag) where T : FrameworkElement
    {
        var element = view as T;
        if (element != null && Object.Equals(element.Tag, tag)) return element;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(view); i++)
        {
            var child = Find<T>(VisualTreeHelper.GetChild(view, i), tag);
            if (child != null) return child;
        }
        return null;
    }

    private static void ClickFloating(Window window, string tag)
    {
        Button button = Find<Button>(window, tag);
        Assert(button != null && button.IsVisible && button.IsEnabled &&
            !String.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(button)), "Missing usable floating action: " + tag);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Drain();
    }

    private static void Choose(string key) { View(key).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain(); }
    private static void ChooseTray(string key) { Tray(key).PerformClick(); Drain(); }

    private static bool KeyPress(UIElement input, Key key, RoutedEvent route)
    {
        var source = PresentationSource.FromVisual(input);
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = route };
        input.RaiseEvent(args); Drain();
        return args.Handled;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    private static IntPtr Handle(Window window) { return new WindowInteropHelper(window).Handle; }
    private static Drawing.Rectangle Bounds(Window window)
    { return (Drawing.Rectangle)ProductCall("ShelfDisplayNative", "WindowBounds", Handle(window)); }

    private static void Picture(Window window, string file)
    {
        string dir = Environment.GetEnvironmentVariable("APPSHELF_DISPLAY_SHOTS");
        if (String.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        double scale = Math.Min(1, Math.Min(1440 / content.ActualWidth, 1080 / content.ActualHeight));
        var output = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth * scale),
            (int)Math.Ceiling(content.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        output.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(output));
        using (var stream = File.Create(Path.Combine(dir, file + ".png"))) encoder.Save(stream);
    }

    private static void VerifyFull(object content, IntPtr hwnd)
    {
        Assert(main.IsVisible && main.WindowState == WindowState.Normal && main.WindowStyle == WindowStyle.None &&
            main.ResizeMode == ResizeMode.NoResize && !main.Topmost && main.ShowInTaskbar &&
            Object.ReferenceEquals(content, main.Content) && Handle(main) == hwnd, "Fullscreen changed the HWND/content, taskbar, frame or stacking policy");
        Assert(Bounds(main) == Forms.Screen.FromHandle(hwnd).Bounds, "Native fullscreen bounds do not match a single monitor");
        Assert(View("Fullscreen").IsChecked && Tray("Fullscreen").Checked && View("Fullscreen").InputGestureText == "F11",
            "Fullscreen check or shortcut not synchronized with both menus");
    }

    private static void PrimaryAndDesktop()
    {
        NewProfile("modes", "ru-RU");
        Open();
        Assert((string)View("Mini").Header == "Мини-панель" && View("Main").IsCheckable, "Wrong language or missing selection controls");
        string path = ConfigStore.FilePath;
        var baseline = (AppConfig)Get(main, "_config");
        var controller = Get(main, "_countdownEngine");
        var reminder = (ReminderDocument)Get(main, "_reminderDocument");
        int close = 0;
        main.Closed += delegate { close++; };
        Picture(main, "display-main");
        Choose("Desktop");
        Window widget = Desktop();
        Assert(main.IsVisible && widget.IsVisible && widget.Owner == null && !widget.ShowInTaskbar, "Desktop cannot coexist with Main");
        Picture(widget, "display-desktop");
        main.WindowState = WindowState.Minimized; Drain();
        Assert(Mini() == null && main.IsVisible && main.ShowInTaskbar && Desktop() == widget && widget.IsVisible,
            "Ordinary minimize incorrectly switched the primary mode or hid the widget");
        ChooseTray("Mini");
        Window mini = Mini();
        Assert(!main.IsVisible && mini.IsVisible && mini.Owner == null && DeskStill(widget), "Main and Mini overlap or widget was replaced");
        Picture(mini, "display-mini");
        ChooseTray("Mini");
        Assert(Mini() == mini && DeskStill(widget) && Tray("Mini").Checked && !Tray("Main").Checked, "Repeated mini action created another window or stale selection");
        ClickFloating(mini, "FloatingMain");
        Assert(main.IsVisible && Mini() == null && DeskStill(widget), "Mini's return action did not switch exclusively to Main");
        for (int i = 0; i < 5; i++) { Choose("Mini"); ChooseTray("Main"); }
        Assert(main.IsVisible && Mini() == null && DeskStill(widget), "Repeated switching changed the independent widget");
        Choose("Mini");
        ClickFloating(Mini(), "FloatingHideToTray");
        Assert(!main.IsVisible && Mini() == null && DeskStill(widget), "Tray hide did not leave the widget independently visible");
        ClickFloating(widget, "FloatingClose");
        Assert(close == 0 && !main.IsVisible && Desktop() == null && Mini() == null && Get(main, "_floatingClock") == null,
            "Closing the independent widget exited the app or left a floating clock running");
        ChooseTray("Open");
        Assert(!main.IsVisible && Mini().IsVisible, "Tray did not restore the selected mini mode");
        Assert(Object.ReferenceEquals(controller, Get(main, "_countdownEngine")) &&
            Object.ReferenceEquals(reminder, Get(main, "_reminderDocument")) && reminder.Reminders.Single().Id == EntryId &&
            ((AppConfig)Get(main, "_config")).Items.Single().Name == baseline.Items.Single().Name && File.Exists(path) &&
            File.ReadAllText(JournalFile()) == JournalFixture, "A display transition replaced data or controller state");
    }

    private static bool DeskStill(Window widget) { return widget != null && Desktop() == widget && widget.IsVisible; }

    private static Drawing.Rectangle MoveInsideWorkArea(Window window, int x, int y)
    {
        Drawing.Rectangle work = Forms.Screen.FromHandle(Handle(window)).WorkingArea;
        Drawing.Rectangle current = Bounds(window);
        var positioned = new Drawing.Rectangle(work.Left + x,work.Top + y,current.Width,current.Height);
        Assert(work.Contains(positioned) && (bool)ProductCall("ShelfDisplayNative","Place",Handle(window),positioned),
            "Synthetic window does not fit the monitor work area");
        Drain();
        Assert(Bounds(window) == positioned, "Could not establish the saved-position fixture");
        return positioned;
    }

    private static void StartupRestore()
    {
        NewProfile("startup", "en-US"); Open();
        Assert((string)View("Mini").Header == "Mini panel" && Tray("Main").Text == "Main window", "English menu regressed");
        Choose("Desktop");
        Desktop().Width = 365; Desktop().Height = 414; Drain();
        Assert(Math.Abs(Desktop().ActualWidth - 365) < 4 && Math.Abs(Desktop().ActualHeight - 414) < 4,
            "User resize did not establish the requested desktop widget size");
        // A resize at the default right edge can leave part of the old window outside
        // the work area. Save deliberately placed, fully visible geometry instead.
        Drawing.Rectangle previousWidget = MoveInsideWorkArea(Desktop(),64,84);
        Choose("Mini");
        Drawing.Rectangle previousMini = MoveInsideWorkArea(Mini(),44,36);
        DisposeMain();
        Open(expectQuiet: true);
        Assert(Mini() != null && Mini().IsVisible && Desktop() != null && Desktop().IsVisible,
            "Restart lost visible Mini or independent widget");
        Drawing.Rectangle widget = Bounds(Desktop()), compact = Bounds(Mini());
        Assert(Math.Abs(Desktop().ActualWidth - 365) < 4 && Math.Abs(Desktop().ActualHeight - 414) < 4 &&
            Math.Abs(widget.X - previousWidget.X) < 5 && Math.Abs(widget.Y - previousWidget.Y) < 5 &&
            Math.Abs(compact.X - previousMini.X) < 5 && Math.Abs(compact.Y - previousMini.Y) < 5,
            "Restart lost geometry. Desktop " + previousWidget + " -> " + widget +
            " (DIPs " + Desktop().ActualWidth + " x " + Desktop().ActualHeight + "); Mini " + previousMini + " -> " + compact);
        var launchers = Find<WrapPanel>(Mini(), "FloatingLaunchers");
        var reminder = launchers.Children.OfType<Button>().Single(x =>
            System.Windows.Automation.AutomationProperties.GetName(x) == "Reminders");
        reminder.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Drain();
        var reminders = (Window)Get(main, "_remindersWindow");
        Assert(reminders != null && reminders.IsVisible && IsWindowVisible(Handle(reminders)) && !main.IsVisible,
            "Opening reminders from the restored mini panel lost the tool or revealed Main");
        reminders.Close(); Drain();
        ClickFloating(Mini(), "FloatingHideToTray"); DisposeMain();
        Open(expectQuiet: true);
        Assert(Mini() == null && DeskStill(Desktop()), "Restart failed to restore an intentionally widget-only session");
        ChooseTray("Open");
        Assert(Mini().IsVisible && !main.IsVisible, "Could not reliably restore the previously selected mode from tray");
        ChooseTray("Main");
        Assert(main.IsVisible && Mini() == null && Tray("Main").Checked && !Tray("Mini").Checked, "Returning to Main from tray is not exclusive/checked");
        DisposeMain(); Open(launchInTray: true, expectQuiet: true);
        Assert(Mini() == null && Desktop().IsVisible, "Windows tray launch showed the primary view or lost the passive independent widget");
        ChooseTray("Open");
        Assert(main.IsVisible && main.ShowInTaskbar && Mini() == null, "Tray startup could not reopen selected Main");
    }

    private static void FullscreenAndDialogs()
    {
        NewProfile("fullscreen", "en-US", true); Open();
        var style = main.WindowStyle;
        var resize = main.ResizeMode;
        var original = Bounds(main);
        var content = main.Content;
        IntPtr hwnd = Handle(main);
        var search = (TextBox)Get(main, "_search");
        Assert(original.Width > 0 && main.Topmost, "Missing normal placement or pin fixture");
        Assert(KeyPress(search, Key.F11, Keyboard.PreviewKeyDownEvent), "F11 did not route through a focused child in the main HWND");
        VerifyFull(content, hwnd);
        Picture(main, "display-fullscreen");
        search.Text = "escape check";
        KeyPress(search, Key.Escape, Keyboard.KeyDownEvent);
        Assert(search.Text == "" && View("Fullscreen").IsChecked, "Escape stopped clearing search or left fullscreen");
        Call(main, "SaveWindowPlacement");
        var config = (AppConfig)Get(main, "_config");
        Assert(Math.Abs(config.WindowWidth - 720) < 4 && Math.Abs(config.WindowHeight - 505) < 4 && !config.WindowMaximized,
            "Fullscreen monitor rectangle was persisted as normal geometry");

        var tick = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(60) };
        bool dialogChecked = false;
        Exception dialogError = null;
        tick.Tick += delegate
        {
            var dialog = System.Windows.Application.Current.Windows.Cast<Window>().FirstOrDefault(x => x.Owner == main && x.IsVisible);
            if (dialog == null) return;
            tick.Stop();
            try
            {
                Assert(dialog.Title.IndexOf("settings", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    Forms.Screen.FromHandle(hwnd).Bounds.IntersectsWith(Bounds(dialog)), "Settings dialog did not appear on the fullscreen monitor");
                KeyPress(dialog, Key.F11, Keyboard.PreviewKeyDownEvent);
                Tray("Mini").PerformClick();
                Assert(Mini() == null && View("Fullscreen").IsChecked, "F11 or a tray command changed mode while a modal dialog is open");
                dialogChecked = true;
            }
            catch (Exception error) { dialogError = error; }
            finally { dialog.Close(); }
        };
        tick.Start();
        try { Call(main, "ShowSettings"); } finally { tick.Stop(); }
        Assert(dialogError == null && dialogChecked, "Actual settings dialog did not coexist with fullscreen: " + dialogError);
        Choose("Fullscreen");
        Assert(main.WindowStyle == style && main.ResizeMode == resize && main.Topmost && Bounds(main) == original &&
            !Tray("Fullscreen").Checked, "Menu exit did not restore the prior style, exact normal bounds and saved pin");
        main.WindowState = WindowState.Maximized; Drain();
        Rect prior = main.RestoreBounds;
        Choose("Fullscreen"); VerifyFull(content, hwnd);
        Assert(KeyPress(search, Key.F11, Keyboard.PreviewKeyDownEvent) && main.WindowState == WindowState.Maximized &&
            Math.Abs(main.RestoreBounds.Width - prior.Width) < 3 && Math.Abs(main.RestoreBounds.Height - prior.Height) < 3 &&
            !View("Fullscreen").IsChecked, "F11 exit did not restore maximization and its normal restore geometry");
        ChooseTray("Fullscreen"); VerifyFull(content, hwnd);
        Choose("Mini");
        Assert(Mini().IsVisible && !main.IsVisible && Get(main, "_fullscreenRestore") == null, "Fullscreen continued behind Mini");
        ClickFloating(Mini(), "FloatingMain");
        Assert(main.IsVisible && main.WindowState == WindowState.Maximized && main.WindowStyle == style &&
            !View("Fullscreen").IsChecked, "Mini returned to a borderless or incorrectly restored main window");
    }

    private static void WaitForGlass(DockPanel host, Border header, Border footer, Border group)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 6000)
        {
            Drain();
            var brush = host.Background as ImageBrush;
            var frame = Get(main, "_mainGlassFrame") as BitmapSource;
            if (brush != null && frame != null && frame.IsFrozen && ReferenceEquals(brush.ImageSource, frame) &&
                !ReferenceEquals(brush, Get(main, "_mainWallpaperSource")) &&
                Math.Abs((int)Get(main, "_mainGlassTakeWidth") - host.ActualWidth) <= 12 &&
                Math.Abs((int)Get(main, "_mainGlassTakeHeight") - host.ActualHeight) <= 12 &&
                header.Background is SolidColorBrush && footer.Background is SolidColorBrush && group.Background is SolidColorBrush &&
                ReferenceEquals(header.Background, footer.Background) && ReferenceEquals(header.Background, group.Background))
            {
                Assert(header.Opacity == 1 && footer.Opacity == 1 && group.Opacity == 1 &&
                    host.Effect == null && header.Effect == null && footer.Effect == null && group.Effect == null,
                    "Wallpaper blur affected foreground controls");
                return;
            }
            Thread.Sleep(15);
        }
        throw new InvalidOperationException("The full host did not repaint its wallpaper or the panes own more than solid tint.");
    }

    private static void FullscreenWithMainAcrylic()
    {
        NewProfile("fullscreen-acrylic", "ru-RU");
        string warning; bool safe;
        AppConfig config = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Could not read synthetic Acrylic configuration: " + warning);
        config.GroupingEnabled = true; config.Groups.Add("Тестовая группа");
        config.Items[0].Group = config.Groups[0];
        Set(config, "MainGlass", (bool?)true);
        string wallpaper = Path.Combine(ConfigStore.DirectoryPath, "synthetic-wallpaper.png");
        var art = new DrawingVisual();
        using (var dc = art.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Colors.Indigo, Colors.DarkCyan, 35), null, new Rect(0, 0, 640, 400));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(160, 184, 152, 215)), null,
                new Point(480, 86), 138, 120);
        }
        var pixels = new RenderTargetBitmap(640, 400, 96, 96, PixelFormats.Pbgra32);
        pixels.Render(art);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(pixels));
        using (var stream = File.Create(wallpaper)) png.Save(stream);
        config.MainBackgroundPreset = (string)ProductCall("CustomBackgroundStore", "Import", wallpaper);
        Assert(config.MainBackgroundPreset != null, "Could not import the synthetic wallpaper");
        ConfigStore.Save(config);
        Open();
        var host = (DockPanel)Get(main, "_mainBackgroundHost");
        var header = (Border)Get(main, "_headerBorder");
        var footer = (Border)Get(main, "_footerBorder");
        var group = Find<Border>((DependencyObject)Get(main, "_tileHost"), "AppShelfMainGroupCard");
        Assert(host.Background is ImageBrush && group != null, "The real main window did not show the imported background and group");
        var content = main.Content;
        var hwnd = Handle(main);
        var prior = Bounds(main);
        var search = (TextBox)Get(main, "_search");
        WaitForGlass(host, header, footer, group);
        Picture(main, "display-acrylic-window");
        Assert(KeyPress(search, Key.F11, Keyboard.PreviewKeyDownEvent), "F11 was not routed with Acrylic enabled");
        VerifyFull(content, hwnd);
        WaitForGlass(host, header, footer, group);
        Picture(main, "display-acrylic-fullscreen");
        Assert(KeyPress(search, Key.F11, Keyboard.PreviewKeyDownEvent) && Bounds(main) == prior &&
            !View("Fullscreen").IsChecked, "Exiting Acrylic fullscreen did not restore the original bounds");
        WaitForGlass(host, header, footer, group);
        Choose("Desktop");
        Window desktop = Desktop();
        Choose("Mini");
        Assert(Mini().IsVisible && DeskStill(desktop), "Enabled main Acrylic changed the independence of the floating views");
        ClickFloating(Mini(), "FloatingMain");
        Assert(Handle(main) == hwnd && DeskStill(desktop), "Returning from Mini recreated the main Acrylic window");
        group = Find<Border>((DependencyObject)Get(main, "_tileHost"), "AppShelfMainGroupCard");
        Assert(group != null, "The main launcher group did not survive returning from Mini");
        WaitForGlass(host, header, footer, group);
        AppConfig reopened = ConfigStore.Load(out warning, out safe);
        Assert(safe && (bool?)Get(reopened, "MainGlass") == true, "Changing modes changed the Acrylic preference");
    }

    private static void DisplayChange()
    {
        NewProfile("display-change"); Open();
        var screen = Forms.Screen.FromHandle(Handle(main));
        var other = Forms.Screen.AllScreens.FirstOrDefault(x => x.DeviceName != screen.DeviceName);
        if (other != null)
        {
            var area = other.WorkingArea;
            var placement = new Drawing.Rectangle(area.Left + 10, area.Top + 10, Math.Min(area.Width - 20, 720), Math.Min(area.Height - 20, 505));
            Assert((bool)ProductCall("ShelfDisplayNative", "Place", Handle(main), placement), "Could not position test HWND on secondary screen");
            Drain();
            Choose("Fullscreen");
            Assert(Bounds(main) == other.Bounds && !Bounds(main).IntersectsWith(screen.Bounds), "Actual fullscreen overlapped the other display");
        }
        else
        {
            Choose("Fullscreen");
            Console.WriteLine("INFO no secondary display on hosted runner; negative-origin and disconnect fixtures still checked");
        }

        object state = Get(main, "_fullscreenRestore");
        Assert(state != null, "Missing real fullscreen state for monitor change");
        Set(state, "TargetMonitor", IntPtr.Zero);
        Set(state, "NormalMonitor", IntPtr.Zero);
        Set(state, "NormalPixels", new Drawing.Rectangle(-28000, -28000, 720, 505));
        Call(main, "GlobalHotKeyMessage", Handle(main), 0x007E, IntPtr.Zero, IntPtr.Zero, false);
        Drain();
        VerifyFull(main.Content, Handle(main));
        Choose("Fullscreen");
        Assert(Forms.Screen.FromHandle(Handle(main)).WorkingArea.Contains(Bounds(main)), "Lost monitor left the restored HWND offscreen");

        var neighbor = new Drawing.Rectangle(-1600, -150, 1600, 900);
        var inView = new Drawing.Rectangle(-1540, -80, 1100, 735);
        var fallback = (Drawing.Rectangle)ProductCall("ShelfDisplayNative", "RestoreBounds",
            new Drawing.Rectangle(9000, 9000, 2000, 1200), neighbor, false);
        Assert(fallback == neighbor &&
            (Drawing.Rectangle)ProductCall("ShelfDisplayNative", "RestoreBounds", inView, neighbor, true) == inView,
            "Negative-origin monitor restore did not preserve/fit native pixels");
    }

    private static void FutureModeFile()
    {
        NewProfile("newer-preferences");
        string path = Path.Combine(ConfigStore.LocalDataDirectory, "display-modes.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string future = "{\"version\":23,\"mini\":true,\"unknown\":true}";
        File.WriteAllText(path, future);
        Open();
        Assert(main.IsVisible && Mini() == null && Desktop() == null, "Unsupported preference file stranded the main window");
        Choose("Mini");
        Assert(Mini().IsVisible && File.ReadAllText(path) == future, "Unsupported preference file was overwritten or blocked the session");
    }

    private static void ActualLaunch(string exe, string profile)
    {
        using (var process = Process.Start(new ProcessStartInfo(exe, "--data-dir \"" + profile + "\"") { UseShellExecute = false }))
        {
            try
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(12);
                while (!process.HasExited && process.MainWindowHandle == IntPtr.Zero && DateTime.UtcNow < deadline)
                { Thread.Sleep(60); process.Refresh(); }
                Assert(!process.HasExited && process.MainWindowHandle != IntPtr.Zero &&
                    process.MainWindowTitle.StartsWith("AppShelf", StringComparison.Ordinal), "Couldn't launch the real AppShelf executable");
                Assert(process.CloseMainWindow() && process.WaitForExit(6000) && process.ExitCode == 0, "Disposable actual AppShelf instance did not shut down cleanly");
            }
            finally { if (!process.HasExited) { process.Kill(); process.WaitForExit(); } }
        }
    }

    private static void CheckUpgradeProfile(string profile, string step, string expectedJournal = JournalFixture)
    {
        string warning; bool canSave;
        AppConfig config = ConfigStore.Load(out warning, out canSave);
        Assert(canSave && config.Items.Count == 1 && config.Items[0].Name == "Synthetic local folder" &&
            config.ShowWorkoutJournal && config.WindowPlacementSaved && Math.Abs(config.WindowWidth - 720) < 4,
            step + " changed the seeded launcher item, settings or normal geometry: " + warning);
        Assert(File.Exists(Path.Combine(profile,"reminders.sqlite")), step + " did not activate the profile's SQLite storage");
        object backend = ProductCall("SqliteProfileReminderStore", "ForStartup", profile);
        ProductCall("ReminderStore", "SelectBackend", backend);
        object[] args = { null, false };
        var reminders = (ReminderDocument)ProductCall("ReminderStore","ReadPersisted",args);
        Assert((bool)args[1] && reminders.Reminders.Count == 1 && reminders.Reminders[0].Id == EntryId,
            step + " did not retain the seeded reminder: " + args[0] + " / count " + reminders.Reminders.Count);
        Assert(File.ReadAllText(JournalFile()) == expectedJournal &&
            !File.Exists(Path.Combine(ConfigStore.LocalDataDirectory, "display-modes.json")),
            step + " changed journal bytes or opted into another view");
    }

    private static void Upgrade()
    {
        NewProfile("published-upgrade");
        string profile = ConfigStore.DirectoryPath;
        string warning; bool canSave;
        ReminderDocument json = ReminderStore.Load(out warning,out canSave);
        Assert(canSave && json.Reminders.Count == 1 && json.Reminders[0].Id == EntryId &&
            File.Exists(Path.Combine(profile,"reminders.json")), "Profile-local JSON seed missing before any real executable");
        ActualLaunch(published,profile);
        CheckUpgradeProfile(profile,"Published beta.6");
        ActualLaunch(Product.Location,profile);
        CheckUpgradeProfile(profile,"Candidate");
        Open();
        var hwnd = Handle(main);
        var content = main.Content;
        Choose("Desktop"); Window desktop = Desktop();
        Assert(DeskStill(desktop), "The real upgraded profile could not open Desktop");
        Choose("Fullscreen"); VerifyFull(content, hwnd);
        Choose("Mini");
        Assert(!main.IsVisible && Mini().IsVisible && DeskStill(desktop), "Could not switch the upgraded profile from F11 to Mini");
        ClickFloating(Mini(), "FloatingMain");
        Assert(main.IsVisible && Handle(main) == hwnd && DeskStill(desktop) &&
            ((AppConfig)Get(main, "_config")).Items.Single().Name == "Synthetic local folder" &&
            ((ReminderDocument)Get(main, "_reminderDocument")).Reminders.Single().Id == EntryId &&
            File.ReadAllText(JournalFile()) == JournalFixture, "AppShelf changed the previously opened data while switching upgrade modes");
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr region);
    [DllImport("gdi32.dll")]
    private static extern bool PtInRegion(IntPtr region, int x, int y);
    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private static void RequireFloatingContourPolicy(Window window, string part)
    {
        var region = CreateRectRgn(0, 0, 0, 0);
        try
        {
            int kind = GetWindowRgn(Handle(window), region);
            Assert(window.IsVisible && region != IntPtr.Zero, part + " did not open after upgrading the actual profile");
            string material = System.Windows.Automation.AutomationProperties.GetItemStatus(window);
            if (material == "Acrylic (DWM)")
            {
                int backdrop, corner;
                Assert(DwmGetWindowAttribute(Handle(window), 38, out backdrop, sizeof(int)) == 0 && backdrop == 3 &&
                    DwmGetWindowAttribute(Handle(window), 33, out corner, sizeof(int)) == 0 && corner == 2 && kind == 0,
                    part + " did not leave DWM Acrylic corner rounding to Windows after upgrade");
                return;
            }
            // The inherited Win10 acrylic policy is not the Win11 DWM path.
            if (material == "Acrylic (Windows)") return;
            var bounds = Bounds(window);
            Assert((kind == 2 || kind == 3) && !PtInRegion(region, 1, 1) &&
                PtInRegion(region, bounds.Width / 2, bounds.Height / 2),
                part + " did not have a rounded solid native region after upgrade");
        }
        finally { if (region != IntPtr.Zero) DeleteObject(region); }
    }

    private static void SeedFloatingPreferences(bool desktop)
    {
        var assembly = Product.GetType("AppShelf.MainWindow+FloatingShelfView", true);
        var type = assembly.GetNestedType("Preferences", BindingFlags.NonPublic);
        var prefs = type.GetMethod("Default", Static).Invoke(null, new object[] { desktop });
        Set(prefs, "Theme", desktop ? "light" : "dark");
        Set(prefs, "Acrylic", true);
        Set(prefs, "Pin", !desktop);
        Set(prefs, "GlassOpacity", (int?)(desktop ? 69 : 41));
        Set(prefs, "X", desktop ? 0.42 : 0.31);
        Set(prefs, "Y", desktop ? 0.54 : 0.22);
        Set(prefs, "Width", desktop ? 311.0 : 280.0);
        Set(prefs, "Height", desktop ? 398.0 : 350.0);
        ((IList)Get(prefs, "Hidden")).Add(desktop ? "music" : "weather");
        assembly.GetMethod("WritePreferences", Static).Invoke(null, new object[] { prefs, desktop });
    }

    private static void LatestFloatingUpgrade(string oldBinary)
    {
        NewProfile("beta10-compact-upgrade");
        string profile = ConfigStore.DirectoryPath;
        const string exercise = "2028951a-b3f1-5a68-b17c-a7762225e800";
        const string journal = @"{""schemaVersion"":1,""exercises"":[{""id"":""" + exercise + @""",""name"":""Push-ups""}],
            ""workouts"":[{""id"":""00000000-0000-4000-8000-000000000081"",""localDate"":""2026-02-01"",
            ""updatedAtUtc"":""2026-02-01T10:00:00.000Z"",""entries"":[{""exerciseId"":""" + exercise + @""",
            ""nameAtTime"":""Push-ups"",""sets"":[{""reps"":6,""weightGrams"":null}]}],""restSeconds"":60}]}";
        File.WriteAllText(JournalFile(), journal, new UTF8Encoding(false));
        string warning; bool canSave;
        AppConfig config = ConfigStore.Load(out warning, out canSave);
        Assert(canSave && warning == null, "Cannot read the disposable upgrade profile: " + warning);
        Set(config, "MainGlass", (bool?)true);
        ConfigStore.Save(config);
        SeedFloatingPreferences(false);
        SeedFloatingPreferences(true);
        string[] names = { "floating-mini.json", "floating-desktop.json" };
        string[] paths = names.Select(x => Path.Combine(ConfigStore.LocalDataDirectory, x)).ToArray();
        string[][] before = new string[2][];
        for (int i = 0; i < paths.Length; i++) before[i] = File.ReadAllLines(paths[i]);
        ActualLaunch(oldBinary, profile);
        CheckUpgradeProfile(profile, "Published beta.10", journal);
        ActualLaunch(Product.Location, profile);
        CheckUpgradeProfile(profile, "Candidate over beta.10", journal);
        for (int i = 0; i < paths.Length; i++)
            Assert(before[i].SequenceEqual(File.ReadAllLines(paths[i])), "Update unexpectedly changed preferences for " + names[i]);
        config = ConfigStore.Load(out warning, out canSave);
        Assert(canSave && (bool?)Get(config, "MainGlass") == true, "Real-process update changed the main Acrylic setting");
        Open();
        Choose("Desktop"); var desktop = Desktop();
        Choose("Mini"); var mini = Mini();
        RequireFloatingContourPolicy(mini, "Mini"); RequireFloatingContourPolicy(desktop, "Desktop");
        Assert(mini.Topmost && !desktop.Topmost && !desktop.ShowInTaskbar && !main.IsVisible &&
            Math.Abs(desktop.ActualWidth - 311) < 4 && Math.Abs(desktop.ActualHeight - 398) < 4,
            "The upgrade changed the previous pin, dimensions or independent desktop behavior");
        object mp = Get(mini, "prefs"), dp = Get(desktop, "prefs");
        Assert((string)Get(mp, "Theme") == "dark" && (string)Get(dp, "Theme") == "light" &&
            (bool)Get(mp, "Acrylic") && (bool)Get(dp, "Acrylic") &&
            (int?)Get(mp, "GlassOpacity") == 41 && (int?)Get(dp, "GlassOpacity") == 69 &&
            ((IList)Get(mp, "Hidden")).Contains("weather") && ((IList)Get(dp, "Hidden")).Contains("music"),
            "The upgrade changed distinct layout/theme/Acrylic preferences");
        ClickFloating(mini, "FloatingMain");
        Assert(main.IsVisible && DeskStill(desktop) && File.ReadAllText(JournalFile()) == journal,
            "Returning from Mini after upgrade changed the window state or the journal");
    }

    private static void RunCase(string title, Action action)
    {
        try { action(); passed++; Console.WriteLine("PASS " + title); }
        catch (Exception error) { failures++; Console.WriteLine("FAIL " + title + ": " + error); }
        finally { DisposeMain(); }
    }

    public static int Run(string directory, string exactPublishedExe, string exactBeta10Exe)
    {
        data = directory; published = exactPublishedExe;
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ProductCall("FluentUi", "Install", app);
        RunCase("native Main/Mini/desktop commands, tray hide, ordinary minimize and shared data", PrimaryAndDesktop);
        RunCase("persisted primary/independent visibility, no startup flash, desktop geometry and tray entry", StartupRestore);
        RunCase("routed F11, Escape, actual Settings modal, both menus, exact geometry and maximized restore", FullscreenAndDialogs);
        RunCase("wallpaper-only blur: F11, resize, Mini and independent Desktop", FullscreenWithMainAcrylic);
        RunCase("same-HWND per-monitor placement, display message, detached-monitor and negative origin fallback", DisplayChange);
        RunCase("unsupported local presentation version is not overwritten", FutureModeFile);
        if (!String.IsNullOrEmpty(published)) RunCase("real published beta.6 -> candidate executable on one nonempty synthetic profile", Upgrade);
        else Console.WriteLine("INFO published upgrade requires APPSHELF_DISPLAY_UPGRADE=1");
        if (!String.IsNullOrEmpty(exactBeta10Exe))
            RunCase("real pinned beta.10 -> candidate compact windows and profile", delegate { LatestFloatingUpgrade(exactBeta10Exe); });
        app.Shutdown();
        Console.WriteLine("Display modes: " + passed + " passed, " + failures + " failed");
        return failures;
    }
}
