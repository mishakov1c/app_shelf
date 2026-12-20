// Real compiled AppShelf HWNDs, with disposable local data and no live providers.
using System;
using System.Collections;
using System.Collections.Generic;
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

public static partial class DisplayModesProbe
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

    private static void DefaultWindow()
    {
        string path = Path.Combine(data, "empty-first-run");
        Directory.CreateDirectory(path);
        ProductCall("AppProfile", "Configure", path);
        ProductCall("ConfigStore", "UseDataDirectory", path);
        var backend = Activator.CreateInstance(Product.GetType("AppShelf.JsonReminderStore", true), Instance,
            null, new object[] { Path.Combine(path, "reminders.json") }, null);
        ProductCall("ReminderStore", "SelectBackend", backend);
        Assert(!File.Exists(ConfigStore.FilePath), "Profile is not empty");
        Thread.CurrentThread.CurrentUICulture = new System.Globalization.CultureInfo("ru-RU");
        Open();
        Drain();
        var config = (AppConfig)Get(main, "_config");
        Assert(config.Items.Count == 0 && !config.WindowPlacementSaved, "Unexpected seed data");
        Console.WriteLine("First launch " + main.Width + " x " + main.Height + ", preset " + config.MainBackgroundPreset);
        Picture(main, "display-default");
    }

    private static void PrimaryAndDesktop()
    {
        NewProfile("modes", "ru-RU");
        Open();
        Assert((string)View("Main").Header == "Основной режим" &&
            (string)View("Desktop").Header == "Компактный режим" &&
            (string)View("Mini").Header == "Мини-режим" &&
            Tray("Main").Text == "Основной режим" && Tray("Desktop").Text == "Компактный режим" &&
            Tray("Mini").Text == "Мини-режим" &&
            View("Main").IsChecked && !View("Desktop").IsChecked && !View("Mini").IsChecked &&
            Tray("Main").Checked && !Tray("Desktop").Checked && !Tray("Mini").Checked,
            "Wrong Russian mode names or initial selection");
        var modeGlyphs = new System.Collections.Generic.HashSet<string>();
        foreach (string name in new[] { "Main", "Desktop", "Mini", "Fullscreen" })
        {
            var glyph = View(name).Icon as System.Windows.Shapes.Path;
            Assert(glyph != null && glyph.Data != null && modeGlyphs.Add(glyph.Data.GetFlattenedPathGeometry().ToString()),
                "Expected a distinct mode glyph: " + name);
        }
        var tileGlyphs = new System.Collections.Generic.HashSet<string>();
        foreach (string name in new[] { "_tileModeCompactMenuItem", "_tileModeNormalMenuItem", "_tileModeLabeledMenuItem" })
        {
            var item = (MenuItem)Get(main, name);
            var glyph = item.Icon as System.Windows.Shapes.Path;
            Assert(item.IsCheckable && glyph != null && glyph.Data != null && tileGlyphs.Add(glyph.Data.ToString()),
                "Expected a distinct, checkable tile style: " + name);
        }
        string path = ConfigStore.FilePath;
        var baseline = (AppConfig)Get(main, "_config");
        var controller = Get(main, "_countdownEngine");
        var reminder = (ReminderDocument)Get(main, "_reminderDocument");
        int close = 0;
        main.Closed += delegate { close++; };
        Picture(main, "display-main");
        Choose("Desktop");
        Window widget = Desktop();
        Assert(!main.IsVisible && widget != null && widget.IsVisible && Mini() == null &&
            widget.Owner == null && !widget.ShowInTaskbar &&
            View("Desktop").IsChecked && Tray("Desktop").Checked &&
            !View("Main").IsChecked && !Tray("Main").Checked && !View("Mini").IsChecked &&
            widget.Title == "Компактный режим",
            "Main and compact overlapped or mode menus are stale");
        Picture(widget, "display-desktop");
        Choose("Main");
        Assert(main.IsVisible && main.ShowInTaskbar && Desktop() == null && Mini() == null &&
            View("Main").IsChecked && Tray("Main").Checked && !Tray("Desktop").Checked,
            "Switching to main did not close compact exclusively");
        main.WindowState = WindowState.Minimized; Drain();
        Assert(main.IsVisible && main.ShowInTaskbar && Desktop() == null && Mini() == null,
            "Ordinary minimize switched the selected mode or opened another window");
        main.WindowState = WindowState.Normal; Drain();
        ChooseTray("Desktop");
        widget = Desktop();
        Assert(!main.IsVisible && widget != null && widget.IsVisible && Mini() == null &&
            Tray("Desktop").Checked && !Tray("Main").Checked,
            "Tray compact mode was not exclusive or checked");
        ChooseTray("Mini");
        Window mini = Mini();
        Assert(!main.IsVisible && mini != null && mini.IsVisible && Desktop() == null &&
            mini.Owner == null && !mini.ShowInTaskbar &&
            Tray("Mini").Checked && !Tray("Desktop").Checked && !Tray("Main").Checked &&
            mini.Title == "Мини-режим",
            "Switching to mini left compact visible or mode menus are stale");
        Picture(mini, "display-mini");
        ChooseTray("Mini");
        Window again = Mini();
        Assert(again == mini && again.IsVisible && Desktop() == null &&
            Tray("Mini").Checked && !Tray("Desktop").Checked && !Tray("Main").Checked,
            "Repeated mini action created another window or stale selection");
        Choose("Desktop");
        Window compactAgain = Desktop();
        Assert(!main.IsVisible && compactAgain != null && compactAgain.IsVisible && Mini() == null &&
            View("Desktop").IsChecked && !View("Mini").IsChecked,
            "Repeated compact action duplicated or overlapped modes");
        Choose("Mini");
        Assert(!main.IsVisible && Mini() != null && Mini().IsVisible && Desktop() == null,
            "Switching compact -> mini left the previous window visible");
        ClickFloating(Mini(), "FloatingMain");
        Assert(main.IsVisible && Mini() == null && Desktop() == null &&
            View("Main").IsChecked && Tray("Main").Checked,
            "Mini's return action did not switch exclusively to Main");
        for (int i = 0; i < 5; i++) { Choose("Mini"); ChooseTray("Main"); }
        Assert(main.IsVisible && Mini() == null && Desktop() == null && close == 0 &&
            View("Main").IsChecked && Tray("Main").Checked,
            "Repeated switching created duplicates, changed mode or exited the app");
        Choose("Desktop");
        Window hiddenCompact = Desktop();
        ClickFloating(hiddenCompact, "FloatingHideToTray");
        Assert(close == 0 && !main.IsVisible && Desktop() == null && Mini() == null &&
            Tray("Desktop").Checked, "Hiding compact exited the app or opened main");
        ChooseTray("Open");
        Window restoredCompact = Desktop();
        Assert(close == 0 && !main.IsVisible && restoredCompact != null && restoredCompact.IsVisible &&
            Mini() == null && Tray("Desktop").Checked,
            "Tray did not restore the selected compact mode");
        Choose("Mini");
        ClickFloating(Mini(), "FloatingHideToTray");
        Assert(close == 0 && !main.IsVisible && Mini() == null && Desktop() == null,
            "Hiding mini exited the app or left another mode visible");
        ChooseTray("Open");
        Assert(close == 0 && !main.IsVisible && Mini() != null && Mini().IsVisible &&
            Desktop() == null && Tray("Mini").Checked,
            "Tray did not restore the selected mini mode");
        ChooseTray("Main");
        Assert(main.IsVisible && Mini() == null && Desktop() == null &&
            Tray("Main").Checked && !Tray("Mini").Checked && !Tray("Desktop").Checked,
            "Returning to Main from tray is not exclusive or checked");
        Assert(Object.ReferenceEquals(controller, Get(main, "_countdownEngine")) &&
            Object.ReferenceEquals(reminder, Get(main, "_reminderDocument")) && reminder.Reminders.Single().Id == EntryId &&
            ((AppConfig)Get(main, "_config")).Items.Single().Name == baseline.Items.Single().Name && File.Exists(path) &&
            File.ReadAllText(JournalFile()) == JournalFixture, "A display transition replaced data or controller state");
    }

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
        Assert((string)View("Main").Header == "Main mode" &&
            (string)View("Desktop").Header == "Compact mode" &&
            (string)View("Mini").Header == "Mini mode" &&
            Tray("Main").Text == "Main mode" && Tray("Desktop").Text == "Compact mode" &&
            Tray("Mini").Text == "Mini mode", "English menu regressed");
        Choose("Desktop");
        Desktop().Width = 365; Desktop().Height = 414; Drain();
        Assert(Math.Abs(Desktop().ActualWidth - 365) < 4 && Math.Abs(Desktop().ActualHeight - 414) < 4,
            "User resize did not establish the requested compact size");
        // A resize at the default right edge can leave part of the old window outside
        // the work area. Save deliberately placed, fully visible geometry instead.
        Drawing.Rectangle previousWidget = MoveInsideWorkArea(Desktop(),64,84);
        Choose("Mini");
        Drawing.Rectangle previousMini = MoveInsideWorkArea(Mini(),44,36);
        DisposeMain();
        Open(expectQuiet: true);
        Assert(Mini() != null && Mini().IsVisible && Desktop() == null && !main.IsVisible &&
            Tray("Mini").Checked && !Tray("Desktop").Checked && !Tray("Main").Checked,
            "Restart lost or duplicated the last selected Mini mode");
        Drawing.Rectangle compact = Bounds(Mini());
        Assert(Math.Abs(compact.X - previousMini.X) < 5 && Math.Abs(compact.Y - previousMini.Y) < 5 &&
            Math.Abs(compact.Width - previousMini.Width) < 5 && Math.Abs(compact.Height - previousMini.Height) < 5,
            "Restart lost mini geometry: " + previousMini + " -> " + compact);
        var launchers = Find<WrapPanel>(Mini(), "FloatingLaunchers");
        var reminder = launchers.Children.OfType<Button>().Single(x =>
            System.Windows.Automation.AutomationProperties.GetName(x) == "Reminders");
        reminder.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Drain();
        var reminders = (Window)Get(main, "_remindersWindow");
        Assert(reminders != null && reminders.IsVisible && IsWindowVisible(Handle(reminders)) &&
            !main.IsVisible && Mini() != null && Mini().IsVisible,
            "Opening reminders from the restored mini mode lost the tool, revealed Main or hid Mini");
        reminders.Close(); Drain();
        Choose("Desktop");
        Assert(!main.IsVisible && Desktop() != null && Desktop().IsVisible && Mini() == null,
            "Switching from Mini to Compact did not replace the mode exclusively");
        Drawing.Rectangle widget = Bounds(Desktop());
        Assert(Math.Abs(Desktop().ActualWidth - 365) < 4 && Math.Abs(Desktop().ActualHeight - 414) < 4 &&
            Math.Abs(widget.X - previousWidget.X) < 5 && Math.Abs(widget.Y - previousWidget.Y) < 5,
            "Switching to Compact lost its own geometry. " + previousWidget + " -> " + widget +
            " (DIPs " + Desktop().ActualWidth + " x " + Desktop().ActualHeight + ")");
        ClickFloating(Desktop(), "FloatingHideToTray");
        Choose("Mini");
        ClickFloating(Mini(), "FloatingHideToTray"); DisposeMain();
        Open(expectQuiet: true);
        Assert(Mini() == null && Desktop() == null && !main.IsVisible,
            "Restart failed to keep an intentionally hidden-to-tray mode hidden");
        ChooseTray("Open");
        Assert(Mini() != null && Mini().IsVisible && !main.IsVisible && Desktop() == null &&
            Tray("Mini").Checked, "Tray did not restore the remembered mini mode after restart");
        ChooseTray("Main");
        Assert(main.IsVisible && Mini() == null && Desktop() == null &&
            Tray("Main").Checked && !Tray("Mini").Checked,
            "Returning to Main from tray is not exclusive or checked");
        DisposeMain(); Open(launchInTray: true, expectQuiet: true);
        Assert(!main.IsVisible && Mini() == null && Desktop() == null,
            "Windows tray launch showed the main window or a floating mode");
        ChooseTray("Open");
        Assert(main.IsVisible && main.ShowInTaskbar && Mini() == null && Desktop() == null,
            "Tray startup could not reopen the selected Main mode");
        Choose("Desktop");
        Assert(!main.IsVisible && Desktop() != null && Desktop().IsVisible && Mini() == null,
            "Could not select Compact before tray launch");
        DisposeMain(); Open(launchInTray: true, expectQuiet: true);
        Assert(!main.IsVisible && Desktop() == null && Mini() == null,
            "Windows tray launch showed Compact instead of staying in the tray");
        ChooseTray("Open");
        Assert(!main.IsVisible && Desktop() != null && Desktop().IsVisible && Mini() == null &&
            Tray("Desktop").Checked,
            "Tray startup could not reopen the selected Compact mode");
    }

    private static TextBox OpenMainSearch()
    {
        var field = (TextBox)Get(main, "_search");
        if (!field.IsVisible)
            ((Button)Get(main, "_panelSearchButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Drain();
        Assert(field.IsVisible && field.IsKeyboardFocusWithin, "Real search toggle did not expose and focus the editor");
        return field;
    }

    private static void EscapeMainSearch(TextBox field)
    {
        bool handled = field.IsVisible && KeyPress(field, Key.Escape, Keyboard.PreviewKeyDownEvent);
        var deadline = DateTime.UtcNow.AddMilliseconds(280);
        while (DateTime.UtcNow < deadline && field.IsVisible)
        {
            Thread.Sleep(10);
            Drain();
        }
        Assert(handled &&
            field.Text == "" && !field.IsVisible && ((Button)Get(main, "_panelSearchButton")).IsKeyboardFocusWithin,
            "Escape did not consume the route, collapse the field or return focus to the toggle");
    }

    private static UIElement VisibleSearchControl(TextBox field)
    {
        return field.IsVisible ? (UIElement)field : (Button)Get(main, "_panelSearchButton");
    }

    private static void FullscreenAndDialogs()
    {
        NewProfile("fullscreen", "en-US", true); Open();
        var style = main.WindowStyle;
        var resize = main.ResizeMode;
        var original = Bounds(main);
        var content = main.Content;
        IntPtr hwnd = Handle(main);
        var search = OpenMainSearch();
        Assert(original.Width > 0 && main.Topmost, "Missing normal placement or pin fixture");
        Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent), "F11 did not route through a focused child in the main HWND");
        VerifyFull(content, hwnd);
        Picture(main, "display-fullscreen");
        search.Text = "escape check";
        EscapeMainSearch(search);
        Assert(View("Fullscreen").IsChecked, "Escape in search unexpectedly left fullscreen");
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
        Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent) && main.WindowState == WindowState.Maximized &&
            Math.Abs(main.RestoreBounds.Width - prior.Width) < 3 && Math.Abs(main.RestoreBounds.Height - prior.Height) < 3 &&
            !View("Fullscreen").IsChecked, "F11 exit did not restore maximization and its normal restore geometry");
        ChooseTray("Fullscreen"); VerifyFull(content, hwnd);
        Choose("Mini");
        Assert(Mini().IsVisible && !main.IsVisible && Get(main, "_fullscreenRestore") == null, "Fullscreen continued behind Mini");
        ClickFloating(Mini(), "FloatingMain");
        Assert(main.IsVisible && main.WindowState == WindowState.Maximized && main.WindowStyle == style &&
            !View("Fullscreen").IsChecked, "Mini returned to a borderless or incorrectly restored main window");
    }

    private static void CheckPlainWallpaper(DockPanel host, Border header, Border footer, Border group)
    {
        var brush = host.Background as ImageBrush;
        var image = brush == null ? null : brush.ImageSource as BitmapSource;
        Assert(image != null && image.IsFrozen && image.PixelWidth == 640 && image.PixelHeight == 400,
            "Main window replaced the original wallpaper");
        Assert(header.Opacity == 1 && footer.Opacity == 1 && group.Opacity == 1 &&
            host.Effect == null && header.Effect == null && footer.Effect == null && group.Effect == null,
            "A display mode faded or processed the foreground controls");
    }

    private static void FullscreenWithPlainWallpaper()
    {
        NewProfile("fullscreen-plain-wallpaper", "ru-RU");
        string warning; bool safe;
        AppConfig config = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Could not read synthetic plain wallpaper configuration: " + warning);
        config.GroupingEnabled = true; config.Groups.Add("Тестовая группа");
        config.Items[0].Group = config.Groups[0];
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
        CheckPlainWallpaper(host, header, footer, group);
        Picture(main, "display-wallpaper-window");
        Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent), "F11 was not routed with a custom wallpaper selected");
        VerifyFull(content, hwnd);
        CheckPlainWallpaper(host, header, footer, group);
        Picture(main, "display-wallpaper-fullscreen");
        Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent) && Bounds(main) == prior &&
            !View("Fullscreen").IsChecked, "Exiting wallpaper fullscreen did not restore the original bounds");
        CheckPlainWallpaper(host, header, footer, group);
        Choose("Desktop");
        Window desktop = Desktop();
        Assert(!main.IsVisible && desktop != null && desktop.IsVisible && Mini() == null,
            "A configured main wallpaper prevented exclusive Compact mode");
        Choose("Mini");
        Assert(Mini() != null && Mini().IsVisible && Desktop() == null && !main.IsVisible,
            "Switching from Compact to Mini overlapped modes with a configured wallpaper");
        ClickFloating(Mini(), "FloatingMain");
        Assert(main.IsVisible && Handle(main) == hwnd && Desktop() == null && Mini() == null,
            "Returning from Mini recreated the main wallpaper window or left a floating mode");
        group = Find<Border>((DependencyObject)Get(main, "_tileHost"), "AppShelfMainGroupCard");
        Assert(group != null, "The main launcher group did not survive returning from Mini");
        CheckPlainWallpaper(host, header, footer, group);
        AppConfig reopened = ConfigStore.Load(out warning, out safe);
        Assert(safe && reopened.MainBackgroundPreset == config.MainBackgroundPreset,
            "Changing modes changed the selected wallpaper");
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

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            T match = child as T;
            if (match != null) yield return match;
            foreach (T nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static Border MainGroupCard(string group)
    {
        DependencyObject content = (DependencyObject)main.Content;
        return Descendants<Border>(content).FirstOrDefault(delegate(Border card)
        {
            return Object.Equals(card.Tag, "AppShelfMainGroupCard") &&
                System.Windows.Automation.AutomationProperties.GetName(card) == group;
        });
    }

    private static List<Rect> MainGroupRects()
    {
        main.UpdateLayout();
        DependencyObject content = (DependencyObject)main.Content;
        UIElement board = (UIElement)Get(main, "_canvasBoard");
        var result = new List<Rect>();
        foreach (string group in new[] { "Group A", "Group B", "Group C", "Group D", "Group E" })
        {
            Border card = MainGroupCard(group);
            Assert(card != null && card.IsVisible, "Missing visible main group card: " + group);
            Point point = card.TranslatePoint(new Point(0, 0), board);
            result.Add(new Rect(point, card.RenderSize));
        }
        return result;
    }

    private static void AssertStackedMainGroups(string stage)
    {
        List<Rect> rects = MainGroupRects();
        UIElement board = (UIElement)Get(main, "_canvasBoard");
        Assert(rects.Count == 5 && rects.All(delegate(Rect rect)
        {
            return Math.Abs(rect.Left - rects[0].Left) < 0.5 && Math.Abs(rect.Width - rects[0].Width) < 0.5;
        }), stage + " broke the full-width vertical group composition: " +
            String.Join("; ", rects.Select(r => r.ToString())));
        for (int i = 1; i < rects.Count; i++)
            Assert(rects[i].Top > rects[i - 1].Bottom - 0.5, stage + " reordered or overlapped lower groups");
        double viewportWidth = (double)Get(board, "viewportWidth");
        Assert(viewportWidth > 400 && Math.Abs(rects[0].Width - (viewportWidth - 8)) < 1.5,
            stage + " did not stretch stacked groups to the available viewport width: " +
            rects[0].Width + " / " + viewportWidth);
        ScrollViewer scroller = (ScrollViewer)Get(main, "_tilesScroller");
        if (scroller.ScrollableHeight > 0)
        {
            scroller.ScrollToEnd(); Drain();
            FrameworkElement root = (FrameworkElement)main.Content;
            Border footer = (Border)Get(main, "_footerBorder");
            Border header = (Border)Get(main, "_headerBorder");
            Rect last = MainGroupCard("Group E").TransformToAncestor(root).TransformBounds(
                new Rect(MainGroupCard("Group E").RenderSize));
            Rect footerRect = footer.TransformToAncestor(root).TransformBounds(new Rect(footer.RenderSize));
            Rect headerRect = header.TransformToAncestor(root).TransformBounds(new Rect(header.RenderSize));
            Assert(last.Top >= headerRect.Bottom - 0.5 && last.Bottom <= footerRect.Top + 0.5,
                stage + " left the last group unreachable in the viewport");
            scroller.ScrollToTop(); Drain();
        }
        Assert(rects[rects.Count - 1].Bottom > rects[0].Bottom, stage + " lost the lower groups");
    }

    private static void SeedFullscreenLayout(string profile, string language)
    {
        NewProfile(profile, language);
        string warning; bool safe;
        AppConfig config = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Could not seed fullscreen layout profile");
        config.GroupingEnabled = true;
        config.GroupLayoutMode = "canvas";
        config.GroupWidthMode = "stretch";
        config.CanvasGridStep = 20;
        config.CanvasInitialized = true;
        config.CanvasViewportMode = "adaptive";
        config.WindowPlacementSaved = true;
        config.WindowLeft = 40;
        config.WindowTop = 40;
        config.WindowWidth = 900;
        config.WindowHeight = 620;
        config.WindowMaximized = false;
        config.CloseToTray = false;
        config.MinimizeToTray = false;
        config.CanvasPositions = new Dictionary<string, FreeCanvasRect>();
        config.Groups.Clear();
        config.Items.Clear();
        string[] groups = { "Group A", "Group B", "Group C", "Group D", "Group E" };
        for (int i = 0; i < groups.Length; i++)
        {
            config.Groups.Add(groups[i]);
            int column = i % 2, row = i / 2;
            config.CanvasPositions["app:" + groups[i]] =
                new FreeCanvasRect(column * 24, row * 10, 24, 10);
            for (int item = 1; item <= 3; item++)
                config.Items.Add(new AppItem { Name = groups[i] + " app " + item,
                    Path = ConfigStore.DirectoryPath, Group = groups[i], Kind = "folder" });
        }
        config.SettingsLastSection = "appearance-tiles";
        ConfigStore.Save(config);
    }

    private static void AssertCornerGaps(string stage)
    {
        main.UpdateLayout();
        object board = Get(main, "_canvasBoard");
        Rect first = GroupOnCanvas("Group A"), last = GroupOnCanvas("Group B");
        double right = (double)Get(board, "viewportWidth") - last.Right;
        double bottom = (double)Get(board, "viewportHeight") - last.Bottom;
        Assert(Math.Abs(first.Left) < 1 && Math.Abs(first.Top) < 1 && !first.IntersectsWith(last),
            stage + " moved or overlapped the upper left group");
        Assert(Math.Abs(right - 13) <= 1 && Math.Abs(bottom - 9) <= 1,
            stage + " lost corner margins: " + right + ", " + bottom);
    }

    private static bool DropOnCanvas(string key, Border card, Point destination)
    {
        var board = (FrameworkElement)Get(main, "_canvasBoard");
        bool widget = key.StartsWith("widget:", StringComparison.Ordinal);
        var dataObject = new DataObject(widget ? "AppShelf.WidgetGroup" : "AppShelf.InternalGroupName",
            key.Substring(key.IndexOf(':') + 1));
        var workspace = Get(main, "_pluginWidgets");
        if (widget) Set(workspace, "draggingGroup", ((IList)Get(workspace, "groups"))[0]);
        var grab = new Point(32, 15);
        Call(board, "BeginGroupDrag", key, card.TranslatePoint(grab, board));
        try
        {
            var constructor = typeof(DragEventArgs).GetConstructor(Instance, null,
                new[] { typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point) }, null);
            foreach (var route in new[] { DragDrop.PreviewDragOverEvent, DragDrop.PreviewDropEvent })
            {
                Point pointer = board.TranslatePoint(destination + (Vector)grab, main);
                var gesture = (DragEventArgs)constructor.Invoke(new object[] { dataObject, DragDropKeyStates.LeftMouseButton,
                    DragDropEffects.Move, main, pointer });
                gesture.RoutedEvent = route;
                main.RaiseEvent(gesture);
                Drain();
                if (gesture.Effects != DragDropEffects.Move) return false;
            }
            return true;
        }
        finally
        {
            Call(board, "EndGroupDrag");
            if (widget) Set(workspace, "draggingGroup", null);
            Drain();
        }
    }

    private static void CheckRaisedCard(Border card, string stage)
    {
        var header = (Border)Get(main, "_headerBorder");
        Point at = card.TranslatePoint(new Point(35, 15), header);
        Assert(at.Y >= 0 && at.Y < header.ActualHeight, stage + " did not use the transparent strip: " + at);
        var hit = main.InputHitTest(header.TranslatePoint(at, main)) as DependencyObject;
        Assert(hit == card || (hit != null && card.IsAncestorOf(hit)), stage + " clipped the group or lost input");
    }

    private static void UpperCanvas()
    {
        SeedFullscreenLayout("upper-canvas", "ru-RU");
        string warning; bool safe;
        AppConfig config = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Could not seed the upper canvas");
        config.CanvasViewportMode = "scroll";
        config.Groups.RemoveRange(2, config.Groups.Count - 2);
        config.Items.RemoveAll(item => !config.Groups.Contains(item.Group));
        config.CanvasPositions.Clear();
        config.CanvasPositions["app:Group A"] = new FreeCanvasRect(0, 0, 10, 8);
        config.CanvasPositions["app:Group B"] = new FreeCanvasRect(14, 11, 10, 8);
        config.ShowPomodoro = true;
        ConfigStore.Save(config);
        Open();
        main.Width = 1000;
        Drain(); Drain();
        var fixedOrigin = MainGroupCard("Group A").TranslatePoint(new Point(), main);
        var card = MainGroupCard("Group B");
        const string key = "app:Group B";
        Assert(!DropOnCanvas(key, card, new Point(20, -60)), "Accepted a drop over the left commands");
        Assert(!DropOnCanvas(key, card, new Point(740, -60)), "Accepted a drop over the right commands");
        Assert(DropOnCanvas(key, card, new Point(300, -60)), "Normal window rejected the free space between command blocks");
        CheckRaisedCard(card, "Normal window");
        Assert(MainGroupCard("Group A").TranslatePoint(new Point(), main) == fixedOrigin, "Raising a group shifted its neighbour");
        var top = (Border)Get(main, "_headerBorder");
        var blank = top.TranslatePoint(new Point(590, 20), main);
        Assert(main.InputHitTest(blank) == top, "The upper canvas intercepted a window drag on empty wallpaper");
        Assert(DropOnCanvas(key, card, new Point(560, -60)), "Closed search blocked free space");
        CheckRaisedCard(card, "Closed search");
        Rect beforeSearch = GroupOnCanvas("Group B");
        var search = OpenMainSearch();
        Assert(search.IsKeyboardFocusWithin && GroupOnCanvas("Group B").Top >= 0, "A raised group covered search");
        EscapeMainSearch(search); Drain();
        Assert(GroupOnCanvas("Group B") == beforeSearch, "Closing search lost the raised position");
        main.Width = 740; Drain(); Drain();
        Assert(GroupOnCanvas("Group B").Top >= 0, "Narrow window placed a card over the right controls");
        main.Width = 1000; Drain(); Drain();
        Assert(GroupOnCanvas("Group B") == beforeSearch, "Widening the window lost the raised position");
        Assert(DropOnCanvas(key, MainGroupCard("Group B"), new Point(300, -60)), "Could not move back to the centre");
        DisposeMain(); Open(); Drain();
        CheckRaisedCard(MainGroupCard("Group B"), "Restart");
        Assert(KeyPress(VisibleSearchControl((TextBox)Get(main, "_search")), Key.F11, Keyboard.PreviewKeyDownEvent), "F11 entry failed");
        Drain();
        CheckRaisedCard(MainGroupCard("Group B"), "F11");
        Assert(DropOnCanvas(key, MainGroupCard("Group B"), new Point(280, 220)), "Could not return the raised card to the body");
        Assert(GroupOnCanvas("Group B").Top == 220, "Drag offset changed when leaving the strip");
        Assert((bool)Call(Get(main, "_pluginWidgets"), "AddCore", "pomodoro"), "Could not create the widget group");
        Drain(); Drain();
        var widgets = (List<KeyValuePair<string, Border>>)Call(Get(main, "_pluginWidgets"), "CanvasCards");
        var widget = widgets.First();
        Assert(DropOnCanvas(widget.Key, widget.Value, new Point(300, -60)), "F11 rejected a widget group");
        CheckRaisedCard(widget.Value, "F11 widget");
        Assert(!DropOnCanvas(key, MainGroupCard("Group B"), new Point(300, -60)), "Accepted overlapping groups");
        Assert(KeyPress(VisibleSearchControl((TextBox)Get(main, "_search")), Key.F11, Keyboard.PreviewKeyDownEvent), "F11 exit failed");
        Drain(); Drain();
        CheckRaisedCard(widget.Value, "Widget after F11");
        Picture(main, "display-example");
        Assert(MainGroupCard("Group A").TranslatePoint(new Point(), main) == fixedOrigin, "F11 shifted the untouched group");
        DisposeMain(); Open(); Drain();
        widgets = (List<KeyValuePair<string, Border>>)Call(Get(main, "_pluginWidgets"), "CanvasCards");
        CheckRaisedCard(widgets.Single(w => w.Key == widget.Key).Value, "Widget after restart");
        Assert(GroupOnCanvas("Group B").Top == 220, "Moving a widget changed the saved body group");
    }

    private static void FullscreenAnchors()
    {
        SeedFullscreenLayout("fullscreen-anchors", "en-US");
        string warning; bool safe;
        AppConfig config = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Could not load anchor fixture");
        config.CanvasViewportMode = "scroll";
        config.Groups.RemoveRange(2, config.Groups.Count - 2);
        config.Items.RemoveAll(item => !config.Groups.Contains(item.Group));
        config.CanvasPositions.Clear();
        config.CanvasPositions["app:Group A"] = new FreeCanvasRect(0, 0, 16, 8);
        config.CanvasPositions["app:Group B"] = new FreeCanvasRect(22, 12, 16, 8)
            { AnchorX = "right", RightGap = 13, AnchorY = "auto", BottomGap = 9 };
        ConfigStore.Save(config);
        string settings = Path.Combine(ConfigStore.DirectoryPath, "plugins-settings.json");
        string before = File.ReadAllText(settings);
        Open();
        Drain(); Drain();
        AssertCornerGaps("Normal");
        Rect original = GroupOnCanvas("Group B");
        for (int i = 0; i < 2; ++i)
        {
            TextBox search = (TextBox)Get(main, "_search");
            Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent), "F11 entry failed");
            Drain(); Drain();
            VerifyFull(main.Content, Handle(main));
            AssertCornerGaps("F11");
            search = OpenMainSearch();
            search.Text = "Group A"; Drain();
            EscapeMainSearch(search);
            Drain(); Drain();
            AssertCornerGaps("Search closed");
            Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent), "F11 exit failed");
            Drain(); Drain();
            AssertCornerGaps("Restored");
            Assert(GroupOnCanvas("Group B") == original, "Anchor drift after F11");
        }
        Assert(File.ReadAllText(settings) == before, "F11 or search persisted projected coordinates");
    }

    private static void FullscreenLayout()
    {
        SeedFullscreenLayout("fullscreen-layout", "ru-RU");
        string pluginSettings = Path.Combine(ConfigStore.DirectoryPath, "plugins-settings.json");
        string settingsBefore = File.ReadAllText(pluginSettings);
        Open();
        try
        {
            AssertStackedMainGroups("Normal window");
            Drawing.Rectangle normalBounds = Bounds(main);
            List<Rect> normalRects = MainGroupRects();
            TextBox search = (TextBox)Get(main, "_search");
            for (int cycle = 0; cycle < 5; cycle++)
            {
                Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent), "F11 did not enter fullscreen cyclically");
                Drain(); Drain();
                VerifyFull(main.Content, Handle(main));
                AssertStackedMainGroups("Fullscreen cycle " + cycle);
                Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent), "F11 did not leave fullscreen cyclically");
                Drain(); Drain();
                Assert(Bounds(main) == normalBounds && main.WindowState == WindowState.Normal &&
                    View("Fullscreen").IsChecked == false && Tray("Fullscreen").Checked == false,
                    "F11 cycle " + cycle + " accumulated geometry or fullscreen flags");
                List<Rect> restored = MainGroupRects();
                for (int i = 0; i < restored.Count; i++)
                    Assert(Math.Abs(restored[i].Left - normalRects[i].Left) < 0.5 &&
                        Math.Abs(restored[i].Top - normalRects[i].Top) < 0.5 &&
                        Math.Abs(restored[i].Width - normalRects[i].Width) < 0.5 &&
                        Math.Abs(restored[i].Height - normalRects[i].Height) < 0.5,
                        "F11 cycle " + cycle + " changed the restored normal composition");
                Assert(Get(main, "_fullscreenRestore") == null && Get(main, "_fullscreenCanvasSnapshot") == null,
                    "F11 cycle " + cycle + " retained fullscreen state");
            }
            Assert(File.ReadAllText(pluginSettings) == settingsBefore,
                "Fullscreen cycles rewrote saved canvas geometry");

            main.WindowState = WindowState.Maximized; Drain(); Drain();
            Drawing.Rectangle maximizedBounds = Bounds(main);
            List<Rect> maximizedRects = MainGroupRects();
            Choose("Fullscreen"); Drain(); Drain();
            VerifyFull(main.Content, Handle(main));
            List<Rect> fullRects = MainGroupRects();
            Assert(fullRects.Count == maximizedRects.Count,
                "Fullscreen from maximized changed the group count");
            bool maximizedStacked = maximizedRects.All(delegate(Rect rect)
            {
                return Math.Abs(rect.Left - maximizedRects[0].Left) < 0.5 &&
                    Math.Abs(rect.Width - maximizedRects[0].Width) < 0.5;
            });
            if (maximizedStacked)
            {
                AssertStackedMainGroups("Fullscreen from maximized");
            }
            else
            {
                for (int i = 0; i < fullRects.Count; i++)
                    Assert(Math.Abs(fullRects[i].Left - maximizedRects[i].Left) < 0.5 &&
                        Math.Abs(fullRects[i].Top - maximizedRects[i].Top) < 0.5 &&
                        Math.Abs(fullRects[i].Width - maximizedRects[i].Width) < 0.5 &&
                        Math.Abs(fullRects[i].Height - maximizedRects[i].Height) < 0.5,
                        "Fullscreen from maximized changed the visible saved composition");
            }
            Choose("Fullscreen"); Drain(); Drain();
            Assert(main.WindowState == WindowState.Maximized && Bounds(main) == maximizedBounds &&
                View("Fullscreen").IsChecked == false,
                "Exiting fullscreen did not restore the maximized window");
            main.WindowState = WindowState.Normal; Drain(); Drain();
            Assert(Bounds(main) == normalBounds, "Restoring a normal window after fullscreen changed its geometry");
        }
        finally { DisposeMain(); }
    }

    private static void SelectViewportInSettings(string before, string target, bool save)
    {
        bool dialogProcessed = false;
        Exception failure = null;
        var tick = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(65) };
        tick.Tick += delegate
        {
            var dialog = Application.Current.Windows.Cast<Window>().FirstOrDefault(x => x.Owner == main && x.IsVisible);
            if (dialog == null) return;
            tick.Stop();
            try
            {
                Assert(dialog.Title.IndexOf("settings", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Unexpected modal during layout change: " + dialog.Title);
                var combo = Descendants<ComboBox>(dialog).Single(x => x.Items.OfType<ComboBoxItem>()
                    .Select(item => item.Tag as string).SequenceEqual(new[] { "adaptive", "scale", "collapse", "scroll" }));
                Assert(combo.IsVisible && combo.IsEnabled && Object.Equals(((ComboBoxItem)combo.SelectedItem).Tag, before),
                    "The viewport option was not accessible or did not show the current selection");
                combo.BringIntoView();
                combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().Single(x => Object.Equals(x.Tag, target));
                var button = Descendants<Button>(dialog).Single(x => x.IsVisible && (save ? x.IsDefault : x.IsCancel));
                Assert(button.IsEnabled, "The Settings confirmation button was disabled");
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert(!dialog.IsVisible, "The Settings command did not close the dialog");
                dialogProcessed = true;
            }
            catch (Exception error) { failure = error; }
            finally { if (dialog.IsVisible) dialog.Close(); }
        };
        tick.Start();
        try { Call(main, "ShowSettings"); } finally { tick.Stop(); }
        Assert(dialogProcessed && failure == null, "The actual Settings dialog did not complete a layout change: " + failure);
        Drain(); Drain();
    }

    private static void AssertSavedViewport(string stage, string policy)
    {
        string warning;
        bool safe;
        AppConfig config = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null && config.CanvasViewportMode == policy &&
            config.GroupLayoutMode == "canvas" && config.CanvasGridStep == 20 &&
            config.CanvasPositions.Count == 5 && config.Groups.Count == 5 && config.Items.Count == 15,
            stage + " did not preserve the saved profile and viewport policy");
        for (int i = 0; i < 5; i++)
        {
            string group = "Group " + (char)('A' + i);
            FreeCanvasRect position = config.CanvasPositions["app:" + group];
            Assert(position.X == (i % 2) * 24 && position.Y == (i / 2) * 10 &&
                position.Width == 24 && position.Height == 10, stage + " rewrote saved geometry for " + group);
        }
        Assert(Math.Abs(config.WindowWidth - 900) < 4 && Math.Abs(config.WindowHeight - 620) < 4 &&
            !config.WindowMaximized, stage + " saved fullscreen bounds in place of the normal window");
    }

    private static void AssertScrollableComposition(string stage)
    {
        List<Rect> rects = MainGroupRects();
        object canvas = Get(main, "_canvasBoard");
        Assert((string)Get(canvas, "activeMode") == "scroll" &&
            rects[1].Left > rects[0].Left + 100 && Math.Abs(rects[1].Top - rects[0].Top) < 0.5,
            stage + " did not show the saved side-by-side columns: " + String.Join("; ", rects.Select(r => r.ToString())));
    }

    private static void FullscreenLayoutSettings()
    {
        SeedFullscreenLayout("fullscreen-layout-settings", "en-US");
        // A nonempty fixture from the published mixed-weight API, not a user profile.
        const string journal = @"{""schemaVersion"":1,""exercises"":[{""id"":""2028951a-b3f1-5a68-b17c-a7762225e800"",""name"":""Test squats""}],
            ""workouts"":[{""id"":""00000000-0000-4000-8000-000000000082"",""localDate"":""2026-03-05"",
            ""updatedAtUtc"":""2026-03-05T08:30:00.000Z"",""entries"":[{""exerciseId"":""2028951a-b3f1-5a68-b17c-a7762225e800"",
            ""nameAtTime"":""Test squats"",""sets"":[{""reps"":12,""weightGrams"":8000},{""reps"":10,""weightGrams"":12500}]}],""restSeconds"":60}]}";
        File.WriteAllText(JournalFile(), journal, new UTF8Encoding(false));
        Open();
        var hwnd = Handle(main);
        var content = main.Content;
        var bounds = Bounds(main);
        var normalStyle = main.WindowStyle;
        var search = (TextBox)Get(main, "_search");
        object timer = Get(main, "_countdownEngine");
        AssertStackedMainGroups("Before Settings");
        Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent), "F11 did not open the Settings scenario");
        VerifyFull(content, hwnd);
        AssertStackedMainGroups("Fullscreen before Settings");

        SelectViewportInSettings("adaptive", "scroll", false);
        VerifyFull(content, hwnd);
        AssertSavedViewport("Cancelled Settings", "adaptive");
        AssertStackedMainGroups("Cancelled Settings");

        SelectViewportInSettings("adaptive", "scroll", true);
        VerifyFull(content, hwnd);
        AssertSavedViewport("Saved while fullscreen", "scroll");
        AssertScrollableComposition("Still fullscreen after saving");
        Picture(main, "display-f11-settings-scroll");

        search = OpenMainSearch();
        search.Text = "Group A"; Drain();
        EscapeMainSearch(search);
        VerifyFull(content, hwnd);
        AssertScrollableComposition("After Escape clears search");
        Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent) && Bounds(main) == bounds &&
            main.WindowStyle == normalStyle && !Tray("Fullscreen").Checked &&
            Get(main, "_fullscreenRestore") == null && Get(main, "_fullscreenCanvasSnapshot") == null,
            "F11 did not restore the prior normal HWND geometry/style after a Settings change");
        AssertScrollableComposition("Returned to normal after saving");
        Picture(main, "display-f11-settings-return");

        Choose("Desktop");
        Assert(!main.IsVisible && Desktop() != null && Desktop().IsVisible && Mini() == null,
            "Entering Compact left another mode open");
        Choose("Mini");
        Assert(!main.IsVisible && Mini() != null && Mini().IsVisible && Desktop() == null,
            "Entering Mini left another mode open");
        ClickFloating(Mini(), "FloatingMain");
        Assert(main.IsVisible && Handle(main) == hwnd && main.Content == content &&
            Bounds(main) == bounds && main.WindowStyle == normalStyle && Desktop() == null &&
            Mini() == null && !View("Fullscreen").IsChecked && Get(main, "_countdownEngine") == timer,
            "Mode transitions lost the original window, fullscreen state or shared timer");
        AssertSavedViewport("After Compact -> Mini -> Main", "scroll");
        AssertScrollableComposition("After Compact -> Mini -> Main");
        Assert(((ReminderDocument)Get(main, "_reminderDocument")).Reminders.Single().Id == EntryId &&
            File.ReadAllText(JournalFile()) == journal, "Changing viewport or mode modified reminders or per-set history");
    }

    private static Rect GroupOnCanvas(string group)
    {
        Border card = MainGroupCard(group);
        Assert(card != null && card.IsVisible, "Missing visible group: " + group);
        return new Rect(card.TranslatePoint(new Point(), (UIElement)Get(main, "_canvasBoard")), card.RenderSize);
    }

    private static void EditableGroups(object value, IEnumerable<string> keys)
    {
        var layout = value as Dictionary<string, FreeCanvasRect>;
        Assert(layout != null && new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase).SetEquals(layout.Keys),
            "Fullscreen re-render lost editable group positions");
        var positions = layout.Values.ToArray();
        for (int i = 0; i < positions.Length; i++)
        {
            Assert(FreeCanvasLayout.IsValid(positions[i]), "Invalid editable group position");
            for (int j = i + 1; j < positions.Length; j++)
                Assert(!FreeCanvasLayout.Intersects(positions[i], positions[j]), "Editable group positions overlap");
        }
    }

    private static void FullscreenSearchAndMonitorLayout()
    {
        SeedFullscreenLayout("fullscreen-filtered-order", "en-US");
        string warning;
        bool safe;
        AppConfig config = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Could not seed the fullscreen search fixture");
        // Named groups are visible when empty. The ungrouped section really goes away
        // under search. Give it the earliest position and force a stacked viewport.
        foreach (FreeCanvasRect r in config.CanvasPositions.Values) { r.Y += 10; r.ManualHeight = 10; }
        config.CanvasPositions["app:"] = new FreeCanvasRect(0, 0, 24, 10) { ManualHeight = 10 };
        config.Items.Add(new AppItem { Name = "Synthetic loose launcher", Path = ConfigStore.DirectoryPath, Kind = "folder" });
        ConfigStore.Save(config);
        string[] keys = new[] { "app:", "app:Group A", "app:Group B", "app:Group C", "app:Group D", "app:Group E" };
        string pluginSettings = Path.Combine(ConfigStore.DirectoryPath, "plugins-settings.json");
        string before = File.ReadAllText(pluginSettings);
        Open();
        var hwnd = Handle(main);
        var content = main.Content;
        var bounds = Bounds(main);
        var search = (TextBox)Get(main, "_search");
        Choose("Fullscreen"); Drain(); Drain();
        VerifyFull(content, hwnd);
        object snapshot = Get(main, "_fullscreenCanvasSnapshot");
        Assert(snapshot != null && (bool)Get(snapshot, "Temporary") &&
            ((List<string>)Get(snapshot, "Order")).SequenceEqual(keys), "The fixture did not capture the intended stack");
        Assert(GroupOnCanvas("Ungrouped").Top < GroupOnCanvas("Group A").Top, "Fixture must put ungrouped items first");

        search = OpenMainSearch();
        search.Text = "Group B"; Drain(); Drain();
        Assert(MainGroupCard("Ungrouped") == null && MainGroupCard("Group B").IsVisible,
            "Search did not remove the actual ungrouped section");
        bool filteredSnapshotRetainsOrder = ((List<string>)Get(snapshot, "Order")).SequenceEqual(keys);
        EscapeMainSearch(search);
        Drain(); Drain();
        Assert(GroupOnCanvas("Ungrouped").Top < GroupOnCanvas("Group A").Top && filteredSnapshotRetainsOrder &&
            ((List<string>)Get(snapshot, "Order")).SequenceEqual(keys),
            "A filter changed fullscreen order when the ungrouped section reappeared");
        Assert(File.ReadAllText(pluginSettings) == before, "Fullscreen search rewrote the saved layout");

        // This board was recreated twice; capture must not rely on Entry geometry left in the original visual tree.
        var monitor = (string)Get(main, "_canvasMonitorKey");
        Assert(!String.IsNullOrEmpty(monitor), "The current Screen did not resolve to a monitor layout key");
        Call(main, "ConfigureCanvasMonitor");
        Drain(); Drain();
        VerifyFull(content, hwnd);
        AppConfig persisted = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null && persisted.CanvasMonitorPositions != null &&
            persisted.CanvasMonitorPositions.ContainsKey(monitor),
            "Configure layout for this display did not persist a profile after fullscreen re-render");
        EditableGroups(persisted.CanvasMonitorPositions[monitor], keys);
        Assert(persisted.CanvasPositions.Count == config.CanvasPositions.Count &&
            config.CanvasPositions.All(entry =>
            {
                FreeCanvasRect value;
                return persisted.CanvasPositions.TryGetValue(entry.Key, out value) &&
                    value.X == entry.Value.X && value.Y == entry.Value.Y && value.Width == entry.Value.Width &&
                    value.Height == entry.Value.Height && value.ManualHeight == entry.Value.ManualHeight;
            }), "Creating a monitor-specific layout altered the shared layout");
        Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent) && Bounds(main) == bounds &&
            Handle(main) == hwnd && !View("Fullscreen").IsChecked &&
            Get(main, "_fullscreenCanvasSnapshot") == null,
            "Leaving fullscreen after individual layout creation changed normal bounds or kept stale state");
    }

    private static void FullscreenCollapseDoesNotReset()
    {
        SeedFullscreenLayout("fullscreen-collapsed-order", "en-US");
        string warning;
        bool safe;
        AppConfig config = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Could not seed the fullscreen collapse fixture");
        config.CanvasViewportMode = "collapse";
        ConfigStore.Save(config);
        Open();
        var bounds = Bounds(main);
        var content = main.Content;
        var hwnd = Handle(main);
        var search = (TextBox)Get(main, "_search");
        Choose("Fullscreen"); Drain(); Drain();
        VerifyFull(content, hwnd);
        search = OpenMainSearch();
        search.Text = "Group A"; Drain(); Drain();
        EscapeMainSearch(search);
        var board = (UIElement)Get(main, "_canvasBoard");
        Assert((string)Get(board, "activeMode") == "collapse", "Fullscreen lost the collapse policy");
        var expand = Descendants<Button>(board).Single(b => Object.Equals(b.Tag, "Group A") && b.IsVisible);
        expand.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Drain();
        Assert(MainGroupCard("Group A").IsVisible && !MainGroupCard("Group B").IsVisible,
            "Temporarily expanding a collapsed group did not show only that group");
        for (int cycle = 0; cycle < 2; cycle++)
        {
            board.InvalidateMeasure(); main.UpdateLayout(); Drain();
            Assert(MainGroupCard("Group A").IsVisible && !MainGroupCard("Group B").IsVisible,
                "Fullscreen re-measure reset the temporary expansion or opened another group");
        }
        Assert(KeyPress(VisibleSearchControl(search), Key.F11, Keyboard.PreviewKeyDownEvent) && Bounds(main) == bounds &&
            Handle(main) == hwnd && !View("Fullscreen").IsChecked, "Collapse mode did not restore the normal HWND bounds");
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

    private static void LegacyModeMigration()
    {
        NewProfile("legacy-modes", "ru-RU");
        string path = Path.Combine(ConfigStore.LocalDataDirectory, "display-modes.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        // Old main + independent floating window: first launch must choose Main
        // and keep the former Compact preferences.
        File.WriteAllText(path, "{\"version\":1,\"mini\":false,\"hidden\":false,\"desktop\":true}", new UTF8Encoding(false));
        SeedLegacyFloating(true);
        Open();
        Assert(main.IsVisible && Mini() == null && Desktop() == null && View("Main").IsChecked &&
            File.ReadAllText(path).Contains("\"version\":2"),
            "Legacy Main + Desktop migration did not start in Main or preserve the version");
        Choose("Desktop");
        Assert(!main.IsVisible && Desktop() != null && Desktop().IsVisible && Mini() == null,
            "Migrated profile could not switch to Compact exclusively");
        CheckPlainFloating(Desktop(), true);
        string saved = File.ReadAllText(path);
        Assert(saved.Contains("\"version\":2") && saved.Contains("\"mode\":\"compact\""),
            "Migrated mode state was not saved as a single current mode");
        DisposeMain();

        NewProfile("legacy-compact", "ru-RU");
        path = Path.Combine(ConfigStore.LocalDataDirectory, "display-modes.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, "{\"version\":1,\"mini\":false,\"hidden\":true,\"desktop\":true}", new UTF8Encoding(false));
        Open(expectQuiet: true);
        Assert(!main.IsVisible && Desktop() != null && Desktop().IsVisible && Mini() == null &&
            Tray("Desktop").Checked, "Legacy desktop-only state did not become Compact mode");
        DisposeMain();

        NewProfile("legacy-mini", "en-US");
        path = Path.Combine(ConfigStore.LocalDataDirectory, "display-modes.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, "{\"version\":1,\"mini\":true,\"hidden\":false,\"desktop\":false}", new UTF8Encoding(false));
        Open(expectQuiet: true);
        Assert(!main.IsVisible && Mini() != null && Mini().IsVisible && Desktop() == null &&
            Tray("Mini").Checked, "Legacy Mini state did not restore exclusively");
        DisposeMain();

        NewProfile("legacy-both-floating", "ru-RU");
        path = Path.Combine(ConfigStore.LocalDataDirectory, "display-modes.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, "{\"version\":1,\"mini\":true,\"hidden\":false,\"desktop\":true}", new UTF8Encoding(false));
        Open(expectQuiet: true);
        Assert(!main.IsVisible && Mini() != null && Mini().IsVisible && Desktop() == null,
            "Legacy Mini + Desktop state left two modes visible at once");
        DisposeMain();

        NewProfile("v2-default-mode", "en-US");
        path = Path.Combine(ConfigStore.LocalDataDirectory, "display-modes.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, "{\"version\":2}", new UTF8Encoding(false));
        Open();
        Assert(main.IsVisible && Mini() == null && Desktop() == null && View("Main").IsChecked,
            "Version 2 default-Main file was treated as damaged");
        Choose("Desktop");
        Assert(!main.IsVisible && Desktop() != null && Desktop().IsVisible &&
            File.ReadAllText(path).Contains("\"mode\":\"compact\""),
            "Version 2 default-Main file blocked later mode saves");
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
        Assert(!main.IsVisible && desktop != null && desktop.IsVisible && Mini() == null,
            "The real upgraded profile could not open Compact mode exclusively");
        Choose("Fullscreen"); VerifyFull(content, hwnd);
        Assert(Desktop() == null && Mini() == null && View("Main").IsChecked && View("Fullscreen").IsChecked,
            "Fullscreen did not return to the Main mode or left a floating mode open");
        Choose("Mini");
        Assert(!main.IsVisible && Mini() != null && Mini().IsVisible && Desktop() == null,
            "Could not switch the upgraded profile from F11 to Mini exclusively");
        ClickFloating(Mini(), "FloatingMain");
        Assert(main.IsVisible && Handle(main) == hwnd && Mini() == null && Desktop() == null &&
            ((AppConfig)Get(main, "_config")).Items.Single().Name == "Synthetic local folder" &&
            ((ReminderDocument)Get(main, "_reminderDocument")).Reminders.Single().Id == EntryId &&
            File.ReadAllText(JournalFile()) == JournalFixture, "AppShelf changed the previously opened data while switching upgrade modes");
    }

    private static void InsertRetiredMembers(string path, string serialized)
    {
        string json = File.ReadAllText(path).TrimEnd();
        Assert(json.EndsWith("}", StringComparison.Ordinal), "Missing JSON object in the disposable legacy profile");
        File.WriteAllText(path, json.Substring(0, json.Length - 1) + "," + serialized + "}", new UTF8Encoding(false));
    }

    private static void SeedLegacyFloating(bool desktop)
    {
        var view = Product.GetType("AppShelf.MainWindow+FloatingShelfView", true);
        var prefsType = view.GetNestedType("Preferences", BindingFlags.NonPublic);
        var prefs = prefsType.GetMethod("Default", Static).Invoke(null, null);
        Set(prefs, "Theme", desktop ? "light" : "dark");
        Set(prefs, "Pin", !desktop);
        Set(prefs, "X", desktop ? 0.42 : 0.31);
        Set(prefs, "Y", desktop ? 0.54 : 0.22);
        Set(prefs, "Width", desktop ? 311.0 : 283.0);
        Set(prefs, "Height", desktop ? 398.0 : 351.0);
        Set(prefs, "HideInactiveTimer", false);
        Set(prefs, "HideInactiveMusic", desktop);
        ((IList)Get(prefs, "Hidden")).Add(desktop ? "music" : "weather");
        ((IList)Get(prefs, "Order")).Remove("clock");
        ((IList)Get(prefs, "Order")).Add("clock");
        view.GetMethod("WritePreferences", Static).Invoke(null, new object[] { prefs, desktop });
        InsertRetiredMembers(FloatingProfileFile(desktop), "\"Acrylic\":true,\"GlassOpacity\":71");
    }

    private static string FloatingProfileFile(bool desktop)
    {
        return Path.Combine(ConfigStore.LocalDataDirectory, desktop ? "floating-desktop.json" : "floating-mini.json");
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private static void CheckPlainFloating(Window window, bool desktop)
    {
        Assert(window != null && window.IsVisible, "Could not open the upgraded floating window");
        object prefs = Get(window, "prefs");
        var order = (IList)Get(prefs, "Order");
        Assert((string)Get(prefs, "Theme") == (desktop ? "light" : "dark") &&
            (bool)Get(prefs, "Pin") == !desktop && !(bool)Get(prefs, "HideInactiveTimer") &&
            (bool)Get(prefs, "HideInactiveMusic") == desktop &&
            Math.Abs((double)Get(prefs, "X") - (desktop ? 0.42 : 0.31)) < 0.025 &&
            Math.Abs((double)Get(prefs, "Y") - (desktop ? 0.54 : 0.22)) < 0.025 &&
            ((IList)Get(prefs, "Hidden")).Contains(desktop ? "music" : "weather") &&
            (string)order[order.Count - 1] == "clock", "Upgrade changed ordinary floating preferences");
        var brush = window.Background as SolidColorBrush;
        var frame = window.Content as Border;
        Color expected = SystemParameters.HighContrast ? SystemColors.WindowColor :
            desktop ? Color.FromRgb(242, 246, 252) : Color.FromRgb(21, 35, 55);
        Assert(brush != null && frame != null && ReferenceEquals(brush, frame.Background) &&
            brush.Opacity == 1 && brush.Color == expected && frame.Effect == null &&
            frame.CornerRadius.TopLeft == 0 && frame.CornerRadius.TopRight == 0 &&
            frame.CornerRadius.BottomLeft == 0 && frame.CornerRadius.BottomRight == 0 &&
            (System.Windows.Shell.WindowChrome.GetWindowChrome(window) == null ||
             System.Windows.Shell.WindowChrome.GetWindowChrome(window).CornerRadius.TopLeft == 0) &&
            !window.AllowsTransparency,
            "Legacy floating Acrylic or corners produced a non-solid or rounded outer material");
        int backdrop;
        if (DwmGetWindowAttribute(Handle(window), 38, out backdrop, sizeof(int)) == 0)
            Assert(backdrop == 0 || backdrop == 1, "Legacy floating Acrylic activated a DWM backdrop");
        Assert(!window.ShowInTaskbar && window.Topmost == !desktop &&
            (desktop ? Math.Abs(window.ActualWidth - 311) < 4 && Math.Abs(window.ActualHeight - 398) < 4 : true),
            "Update changed the desktop size, mini pin or taskbar behavior");
    }

    private static void AcrylicRetirementUpgrade(string exactBeta10)
    {
        NewProfile("acrylic-retirement-beta10");
        string profile = ConfigStore.DirectoryPath;
        string warning; bool safe;
        AppConfig config = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Cannot seed the beta.10 profile");
        config.GroupOpacity = 72;
        config.BottomPanelOpacity = 67;
        config.MainBackgroundPreset = "graphite";
        config.AutoCheckCoreUpdates = false;
        config.AutoCheckPluginUpdates = false;
        config.AutoCheckUpdatesAtStartup = false;
        ConfigStore.Save(config);
        const string exercise = "2028951a-b3f1-5a68-b17c-a7762225e800";
        const string journal = @"{""schemaVersion"":1,""exercises"":[{""id"":""" + exercise + @""",""name"":""Push-ups""}],
            ""workouts"":[{""id"":""00000000-0000-4000-8000-000000000081"",""localDate"":""2026-02-01"",
            ""updatedAtUtc"":""2026-02-01T10:00:00.000Z"",""entries"":[{""exerciseId"":""" + exercise + @""",
            ""nameAtTime"":""Push-ups"",""sets"":[{""reps"":6,""weightGrams"":null}]}],""restSeconds"":60}]}";
        File.WriteAllText(JournalFile(), journal, new UTF8Encoding(false));
        InsertRetiredMembers(ConfigStore.FilePath, "\"mainAcrylic\":true,\"mainAcrylicTint\":87,\"mainAcrylicRadius\":49");
        SeedLegacyFloating(false);
        SeedLegacyFloating(true);
        string miniBefore = File.ReadAllText(FloatingProfileFile(false));
        string desktopBefore = File.ReadAllText(FloatingProfileFile(true));

        ActualLaunch(exactBeta10, profile);
        CheckUpgradeProfile(profile, "Published beta.10", journal);
        Assert(File.ReadAllText(ConfigStore.FilePath).Contains("mainAcrylic"), "The published baseline did not see its Acrylic settings");
        ActualLaunch(Product.Location, profile);
        CheckUpgradeProfile(profile, "Candidate without Acrylic", journal);
        config = ConfigStore.Load(out warning, out safe);
        Assert(safe && config.GroupOpacity == 72 && config.BottomPanelOpacity == 67 &&
            config.MainBackgroundPreset == "graphite" && !File.ReadAllText(ConfigStore.FilePath).Contains("mainAcrylic") &&
            File.ReadAllText(FloatingProfileFile(false)) == miniBefore && File.ReadAllText(FloatingProfileFile(true)) == desktopBefore,
            "Ordinary settings changed, or a normal main save kept retired settings/rewrote unopened floating preferences");
        Open();
        Choose("Desktop");
        var desktopWindow = Desktop();
        CheckPlainFloating(desktopWindow, true);
        Picture(desktopWindow, "display-upgrade-plain-desktop");
        Choose("Mini");
        CheckPlainFloating(Mini(), false);
        Assert(Desktop() == null && !main.IsVisible && Mini() != null && Mini().IsVisible,
            "Switching to Mini did not close the former compact widget");
        Picture(Mini(), "display-upgrade-plain-mini");
        ClickFloating(Mini(), "FloatingMain");
        Assert(main.IsVisible && Mini() == null && Desktop() == null,
            "Returning to Main did not close the compact mode");
        DisposeMain();
        foreach (bool desktop in new[] { false, true })
        {
            string saved = File.ReadAllText(FloatingProfileFile(desktop));
            Assert(!saved.Contains("Acrylic") && !saved.Contains("GlassOpacity") && saved.Contains("\"Order\""),
                "A normal floating save did not retire the old material fields");
        }
        Open();
        if (Desktop() == null) Choose("Desktop");
        CheckPlainFloating(Desktop(), true);
        Choose("Mini");
        CheckPlainFloating(Mini(), false);
        Assert(File.ReadAllText(JournalFile()) == journal, "Restarting after opacity-independent mode changes modified workout history");
    }

    private static void RunCase(string title, Action action)
    {
        try { action(); passed++; Console.WriteLine("PASS " + title); }
        catch (Exception error) { failures++; Console.WriteLine("FAIL " + title + ": " + error); }
        finally { DisposeMain(); }
    }

    public static int Run(string directory, string exactPublishedExe, string exactBeta10)
    {
        data = directory; published = exactPublishedExe;
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ProductCall("FluentUi", "Install", app);
        RunCase("default Russian first run without a config file", DefaultWindow);
        RunCase("native Main/Compact/Mini commands, tray hide, ordinary minimize and shared data", PrimaryAndDesktop);
        RunCase("persisted last mode, no startup flash, independent geometry and tray entry", StartupRestore);
        RunCase("routed F11, Escape, actual Settings modal, both menus, exact geometry and maximized restore", FullscreenAndDialogs);
        RunCase("plain wallpaper: F11, resize, exclusive Mini and Compact modes", FullscreenWithPlainWallpaper);
        RunCase("fullscreen layout: stacked adaptive groups stay ordered, reachable and restore after repeated F11", FullscreenLayout);
        RunCase("group anchors preserve the real viewport margins across F11 and search", FullscreenAnchors);
        RunCase("upper canvas: free group and widget drops, input, collisions, restart and F11", UpperCanvas);
        RunCase("fullscreen settings: save/cancel viewport policy live and restore Compact/Mini/Main", FullscreenLayoutSettings);
        RunCase("fullscreen search: preserve filtered group order and capture a monitor layout after reconstruction", FullscreenSearchAndMonitorLayout);
        RunCase("fullscreen collapse: preserve temporary expansion through re-measure after search", FullscreenCollapseDoesNotReset);
        RunCase("same-HWND per-monitor placement, display message, detached-monitor and negative origin fallback", DisplayChange);
        RunCase("unsupported local presentation version is not overwritten", FutureModeFile);
        RunCase("legacy display-modes v1 migration is exclusive, safe and preserves compact preferences", LegacyModeMigration);
        if (!String.IsNullOrEmpty(published)) RunCase("real published beta.6 -> candidate executable on one nonempty synthetic profile", Upgrade);
        else Console.WriteLine("INFO published upgrade requires APPSHELF_DISPLAY_UPGRADE=1");
        if (!String.IsNullOrEmpty(exactBeta10))
            RunCase("real published beta.10 -> Acrylic retirement keeps appearance, reminders and workouts",
                delegate { AcrylicRetirementUpgrade(exactBeta10); });
        app.Shutdown();
        Console.WriteLine("Display modes: " + passed + " passed, " + failures + " failed");
        return failures;
    }
}
