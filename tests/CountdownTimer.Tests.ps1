# Windows PowerShell 5.1 -STA. Actual countdown methods/WPF, isolated data/registry, no audio.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$id = [Guid]::NewGuid().ToString('N')
$temp = Join-Path $env:LOCALAPPDATA ('Temp\opencode\AppShelf-Countdown-' + $id)
$data = Join-Path $temp 'TestData'
[void][IO.Directory]::CreateDirectory($data)
$key = 'Software\AppShelf.Tests\Countdown-' + $id
$previous = $env:APPSHELF_TEST_DATA
$env:APPSHELF_TEST_DATA = $data
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $sources = @()
    foreach ($file in @('AppShelf.cs','AppShelfExtras.cs','FluentUi.cs','Reminders.cs','SqliteReminderStore.cs','WeatherProviders.cs','BackupManager.cs','VersionInfo.cs','SiteLinks.cs','WindowsIntegration.cs','MediaPcRemote.cs','MediaPcRemoteUi.cs','ThirdParty/MediaQr/BitArrayExtensions.cs','ThirdParty/MediaQr/DataTooLongException.cs','ThirdParty/MediaQr/Objects.cs','ThirdParty/MediaQr/QrCode.cs','ThirdParty/MediaQr/QrSegment.cs','ThirdParty/MediaQr/ReedSolomonGenerator.cs','Collections.cs','CollectionsWindow.cs','AppUpdate.cs','AppUpdateWindow.cs','PluginPackages.cs','PluginManagerWindow.cs','PluginProtocol.cs','PluginRuntime.cs','PluginWidgetView.cs')) {
        $text = [IO.File]::ReadAllText((Join-Path $root $file))
        if ($file -eq 'AppShelf.cs') {
            $anchor = 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf"'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Storage isolation anchor missing.' }
            $text = $text.Replace($anchor, 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"')
            $text = $text.Replace('DateTime.UtcNow', 'CountdownTests.UtcNow')
            $themeAnchor = 'BuildTabataPageWithPalette(CloudDarkTheme())'
            if ($text.Split(@($themeAnchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Tabata page theme boundary missing.' }
            $text = $text.Replace($themeAnchor, 'BuildTabataPageWithPalette(CountdownTests.ForcedTabataDark ?? CloudDarkTheme())')
            $anchor = 'ContextMenu addMenu = new ContextMenu();'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Add menu boundary missing.' }
            $text = $text.Replace($anchor, $anchor + ' CountdownTests.WidgetAddMenu = addMenu; CountdownTests.WidgetAddButton = add;')
            $pattern = 'MessageBox.Show\(_timersWindow, UiLanguage\.T\("[^"\r\n]*", "[^"\r\n]*"\),\s*UiLanguage\.T\("AppShelf · Таймер", "AppShelf · Timer"\), MessageBoxButton.OK, MessageBoxImage.Warning\);'
            if ([regex]::Matches($text, $pattern).Count -ne 1) { throw 'Countdown validation boundary missing.' }
            $text = [regex]::Replace($text, $pattern, 'CountdownTests.Warnings++;')
            $pattern = 'MessageBox.Show\(this, title \+ "\\n\\n" \+ error.Message \+\s*UiLanguage\.T\("[^"\r\n]*", "[^"\r\n]*"\) \+ ConfigStore.LogPath, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error\);'
            if ([regex]::Matches($text, $pattern).Count -ne 1) { throw 'Error boundary missing.' }
            $text = [regex]::Replace($text, $pattern, 'CountdownTests.Errors++;')
            $anchor = 'if (!ConfirmTabataReduction()) return null;'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Tabata confirmation boundary missing.' }
            $text = $text.Replace($anchor, 'if (!CountdownTests.ConfirmTabataReduction()) return null;')
            $anchor = 'bool? savedSettings = dialog.ShowDialog();'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Settings boundary missing.' }
            $text = $text.Replace($anchor, 'bool? savedSettings = CountdownTests.Settings(dialog);')
            $anchor = 'icon.ShowBalloonTip(notice.TimeoutMilliseconds, notice.Title, notice.Message, Forms.ToolTipIcon.Info);'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Legacy Tabata balloon boundary missing.' }
            $text = $text.Replace($anchor, 'CountdownTests.TabataBalloons++;')
        }
        if ($file -eq 'PluginWidgetView.cs') {
            $text = $text.Replace('DateTime.UtcNow', 'CountdownTests.UtcNow')
        }
        if ($file -eq 'WindowsIntegration.cs') {
            $anchor = 'Software\Microsoft\Windows\CurrentVersion\Run'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Registry isolation anchor missing.' }
            $text = $text.Replace($anchor, $key)
            $text = $text.Replace('System.Media.SystemSounds.Asterisk.Play();', 'CountdownTests.Sounds++;').Replace('System.Media.SystemSounds.Exclamation.Play();', 'CountdownTests.Sounds++;')
            $anchor = 'QueueCustomSound(profile == "system" ? "timer" : profile, config.NotificationSoundVolume, false, cue, isCurrent);'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Tabata audio boundary missing.' }
            $text = $text.Replace($anchor, 'CountdownTests.RecordTabataAudio(cue, isCurrent);')
        }
        $text = [regex]::Replace($text, '_trayIcon.ShowBalloonTip\([^;]+\);', 'CountdownTests.Balloons++;')
        $sources += $text.Replace('SiteLinks.FetchFavicon(site)', 'false')
    }
    $sources += @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppShelf;

public static partial class CountdownTests
{
    public static DateTime Now = new DateTime(2031, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    public static bool RealTime;
    public static DateTime UtcNow { get { return RealTime ? DateTime.UtcNow : Now; } }
    public static int Sounds, Balloons, TabataBalloons, Warnings, Errors;
    private static readonly List<TabataCue> TabataAudio = new List<TabataCue>();
    private static Func<bool> isTabataAudioCurrent;
    internal static void RecordTabataAudio(TabataCue cue, Func<bool> isCurrent)
    {
        TabataAudio.Add(cue);
        isTabataAudioCurrent = isCurrent;
    }
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int passed, failed;
    private static Action<Window> settings;
    private static bool saveSettings;
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr handle, out NativeRect rect);
    private static object Get(MainWindow w, string name) { return typeof(MainWindow).GetField(name, Private).GetValue(w); }
    private static void Set(MainWindow w, string name, object value) { typeof(MainWindow).GetField(name, Private).SetValue(w, value); }
    private static object Call(MainWindow w, string name, params object[] args)
    {
        try { return typeof(MainWindow).GetMethod(name, Private).Invoke(w, args); } catch (TargetInvocationException ex) { throw ex.InnerException; }
    }
    private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Drain() { Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {})); }
    private static AppConfig Live(MainWindow w) { return (AppConfig)Get(w, "_config"); }
    private static CountdownTimerEngine Engine(MainWindow w) { return (CountdownTimerEngine)Get(w, "_countdownEngine"); }
    private static Window Dialog(MainWindow w) { return (Window)Get(w, "_timersWindow"); }
    private static AppConfig Load() { string warning; bool safe; AppConfig c = ConfigStore.Load(out warning, out safe); Assert(safe && warning == null, "Config rejected: " + warning); return c; }
    private static List<T> Controls<T>(DependencyObject root) where T : DependencyObject
    {
        List<T> result = new List<T>(); if (root is T) result.Add((T)root);
        TabControl tabs = root as TabControl;
        if (tabs != null && tabs.SelectedContent is DependencyObject) {
            result.AddRange(Controls<T>((DependencyObject)tabs.SelectedContent)); return result;
        }
        foreach (object child in LogicalTreeHelper.GetChildren(root)) if (child is DependencyObject) result.AddRange(Controls<T>((DependencyObject)child)); return result;
    }
    private static Button ButtonNamed(Window d, string text) { foreach (Button b in Controls<Button>(d)) if (Convert.ToString(b.Content) == text) return b; throw new Exception("Missing button: " + text); }
    private static CheckBox Check(Window d, string text) { foreach (CheckBox c in Controls<CheckBox>(d)) if (Convert.ToString(c.Content) == text) return c; throw new Exception("Missing checkbox: " + text); }
    private static void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Drain(); }
    public static bool Settings(Window d)
    {
        Exception error = null; d.ShowInTaskbar = false;
        d.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
            try { settings(d); if (d.IsVisible) Click(ButtonNamed(d, saveSettings ? "Сохранить" : "Отмена")); }
            catch (Exception ex) { error = ex; d.Close(); }
        }));
        bool saved = d.ShowDialog() == true; Drain(); if (error != null) throw error; return saved;
    }
    private static void EditSettings(MainWindow w, bool save, Action<Window> action) { settings = action; saveSettings = save; Call(w, "ShowSettings"); }
    private static MainWindow Open(bool hidden, string language = "ru", bool saveInitial = true)
    {
        if (saveInitial)
            ConfigStore.Save(new AppConfig { ShowWeather = false, ShowNetwork = false, RdpKeepAwake = false,
                CountdownDurationSeconds = 300, MinimizeToTray = false, InterfaceLanguage = language });
        ReminderStore.Save(new ReminderDocument()); MainWindow w = new MainWindow(hidden);
        w.SourceInitialized -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), w, typeof(MainWindow).GetMethod("OnWindowSourceInitialized", Private));
        w.ShowInTaskbar = false; w.Show(); Drain(); return w;
    }
    private static bool UnchangedTimerPart(string actual, string original, int maximum)
    {
        int a, b;
        if (Int32.TryParse(original, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out b) && b >= 0 && b <= maximum)
            return Int32.TryParse(actual, out a) && a == b;
        return actual == original;
    }
    private static void Fill(MainWindow w, string h, string m, string s)
    {
        ((TextBox)Get(w, "_countdownHours")).Text = h; ((TextBox)Get(w, "_countdownMinutes")).Text = m; ((TextBox)Get(w, "_countdownSeconds")).Text = s;
    }
    private static void Show(MainWindow w) { Call(w, "ShowCountdownWindow"); Drain(); }
    private static Point ClientSize(Window window)
    {
        NativeRect native;
        Assert(GetClientRect(new WindowInteropHelper(window).Handle, out native), "No native client bounds");
        return PresentationSource.FromVisual(window).CompositionTarget.TransformFromDevice.Transform(new Point(native.Right, native.Bottom));
    }
    // Hosted runners can cap native windows to 1028 x 749. Keep the real
    // controls in their window, but give them an exact, unconstrained WPF client.
    // The maximize and restore checks run separately without this host.
    private sealed class TimerViewport : Canvas
    {
        internal readonly Grid Surface = new Grid();
    }
    private static Point LayoutSize(Window window)
    {
        TimerViewport viewport = window.Content as TimerViewport;
        return viewport == null ? ClientSize(window) :
            new Point(viewport.Surface.ActualWidth, viewport.Surface.ActualHeight);
    }
    private static void Picture(FrameworkElement view, string name)
    {
        if (view is Window && ((Window)view).Content is TimerViewport)
            view = ((TimerViewport)((Window)view).Content).Surface;
        view.UpdateLayout();
        Rect bounds = new Rect(view.RenderSize);
        Window window = view as Window;
        if (window != null && name.StartsWith("ring-", StringComparison.Ordinal))
        {
            // Window.RenderSize includes the non-WPF caption and resize borders.
            Point size = ClientSize(window);
            bounds = new Rect(0, 0, size.X, size.Y);
        }
        RenderTargetBitmap image = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 96, 96, PixelFormats.Pbgra32);
        DrawingVisual visual = new DrawingVisual(); using (DrawingContext dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(view) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds }, null, bounds);
        image.Render(visual);
        if (name.StartsWith("widget-timer-", StringComparison.Ordinal))
        {
            int[] pixels = new int[image.PixelWidth * image.PixelHeight];
            image.CopyPixels(pixels, image.PixelWidth * 4, 0);
            int bright = 0, dark = 0;
            foreach (int pixel in pixels)
            {
                if ((pixel >> 24 & 255) < 128) continue;
                if ((pixel >> 8 & 255) > 160) bright++;
                else dark++;
            }
            Assert(bright > 40 && dark > 1500, "Empty timer-card snapshot: " + name);
        }
        PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using (FileStream stream = File.Create(Path.Combine(new DirectoryInfo(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA")).Parent.FullName, name + ".png"))) encoder.Save(stream);
    }
    private static void InsideClient(FrameworkElement control, Window window)
    {
        Point size = LayoutSize(window);
        TimerViewport viewport = window.Content as TimerViewport;
        Thickness margin = viewport == null ? ((FrameworkElement)window.Content).Margin :
            ((FrameworkElement)viewport.Surface.Children[0]).Margin;
        Rect area = new Rect(margin.Left, margin.Top, size.X - margin.Left - margin.Right, size.Y - margin.Top - margin.Bottom);
        Rect bounds = control.TransformToAncestor(window).TransformBounds(new Rect(control.RenderSize));
        Assert(bounds.Left >= area.Left - 0.5 && bounds.Top >= area.Top - 0.5 && bounds.Right <= area.Right + 0.5 && bounds.Bottom <= area.Bottom + 0.5, "Control clipped by native client/margins: " + bounds + " in " + area);
    }
    private static void Case(string name, Action test)
    {
        DateTime previous = Now;
        try { test(); passed++; Console.WriteLine("PASS " + name); } catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); } finally { Now = previous; }
    }
    private static T Tagged<T>(Window window, string tag) where T : FrameworkElement
    {
        T control = Controls<T>(window).Find(item => Object.Equals(item.Tag, tag));
        Assert(control != null, "Missing control " + tag);
        return control;
    }

    private static string TimerTabsOrder(TabControl tabs)
    {
        List<string> keys = new List<string>();
        foreach (TabItem item in tabs.Items) keys.Add((string)item.Tag);
        return String.Join(",", keys);
    }

    private static Point HeaderPoint(TabControl tabs, TabItem item, double fraction)
    {
        return item.TranslatePoint(new Point(item.ActualWidth * fraction, item.ActualHeight / 2), tabs);
    }

    private static void DragTimerTab(MainWindow w, string sourceField, string targetField, bool before, bool cancel = false)
    {
        TabControl tabs = (TabControl)Get(w, "_timerTabs");
        TimerTabDrag drag = (TimerTabDrag)Get(w, "_timerTabDrag");
        Point from = HeaderPoint(tabs, (TabItem)Get(w, sourceField), 0.5);
        Point to = HeaderPoint(tabs, (TabItem)Get(w, targetField), before ? 0.2 : 0.8);
        var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(tabs);
        Assert(drag.Begin(from), "Failed to hit tab header");
        drag.Update(to);
        Assert(layer != null && layer.GetAdorners(tabs) != null, "Missing insertion marker");
        if (cancel) drag.Cancel();
        drag.End(to);
        Drain();
        Assert(layer.GetAdorners(tabs) == null, "Insertion marker survived the gesture");
    }

    private static void TestTimerTabOrder()
    {
        Case("Timer tab drag: all six orders, selected tab, active engines, saved profile and cancellation", delegate
        {
            MainWindow w = Open(false);
            try
            {
                Show(w); Click(ButtonNamed(Dialog(w), "Старт"));
                Call(w, "ShowPomodoroWindow"); Call(w, "TogglePomodoro");
                Call(w, "ShowTabataWindow"); Drain();
                Click(Tagged<Button>(Dialog(w), "TabataToggle"));

                TabControl tabs = (TabControl)Get(w, "_timerTabs");
                object selected = tabs.SelectedItem;
                Window dialog = Dialog(w);
                TabataTimerEngine tabata = (TabataTimerEngine)Get(w, "_tabataEngine");
                DateTime deadline = (DateTime)Get(w, "_pomodoroDeadlineUtc");
                TimeSpan countdown = Engine(w).RemainingAt(Now), workout = tabata.RemainingAt(Now);
                TextBox draft = Tagged<TextBox>(dialog, "TabataWork");
                draft.Text = "46";
                string[] orders = {
                    "countdown,pomodoro,tabata", "countdown,tabata,pomodoro", "tabata,countdown,pomodoro",
                    "tabata,pomodoro,countdown", "pomodoro,tabata,countdown", "pomodoro,countdown,tabata"
                };
                Assert(TimerTabsOrder(tabs) == orders[0] && Load().TimerTabOrder == null, "Default order did not preserve the legacy profile");
                DragTimerTab(w, "_countdownTab", "_tabataTab", false, true);
                Assert(TimerTabsOrder(tabs) == orders[0] && Load().TimerTabOrder == null && tabs.SelectedItem == selected,
                    "Cancelling persisted, moved or selected a tab");
                TimerTabDrag interaction = (TimerTabDrag)Get(w, "_timerTabDrag");
                Point origin = HeaderPoint(tabs, (TabItem)Get(w, "_countdownTab"), 0.5);
                Assert(interaction.Begin(origin), "Countdown header did not start a gesture");
                interaction.End(new Point(origin.X, tabs.ActualHeight / 2));
                Assert(TimerTabsOrder(tabs) == orders[0] && Load().TimerTabOrder == null && tabs.SelectedItem == selected,
                    "Dropping outside the tab strip moved or selected a tab");

                string[,] moves = {
                    { "_tabataTab", "_pomodoroTab" }, { "_tabataTab", "_countdownTab" },
                    { "_pomodoroTab", "_countdownTab" }, { "_pomodoroTab", "_tabataTab" },
                    { "_countdownTab", "_tabataTab" }
                };
                for (int index = 0; index < moves.GetLength(0); index++)
                {
                    DragTimerTab(w, moves[index, 0], moves[index, 1], true);
                    Assert(TimerTabsOrder(tabs) == orders[index + 1] && String.Join(",", Load().TimerTabOrder) == orders[index + 1],
                        "Wrong view or persisted order after drop " + index);
                    Assert(tabs.SelectedItem == selected && Dialog(w) == dialog && Tagged<TextBox>(dialog, "TabataWork") == draft &&
                        draft.Text == "46" && tabata.Running && Engine(w).Running && (bool)Get(w, "_pomodoroRunning") &&
                        tabata.RemainingAt(Now) == workout && Engine(w).RemainingAt(Now) == countdown &&
                        (DateTime)Get(w, "_pomodoroDeadlineUtc") == deadline, "Drag disrupted a timer, draft or selected tab");
                }
                TabItem countdownTab = (TabItem)Get(w, "_countdownTab");
                Point header = HeaderPoint(tabs, countdownTab, 0.5);
                Assert(interaction.Begin(header), "Countdown header not clickable after drag");
                interaction.End(new Point(header.X + 0.5, header.Y));
                Assert(tabs.SelectedItem == countdownTab && TimerTabsOrder(tabs) == orders[5], "Click selected the wrong tab or began a drag");

                DragTimerTab(w, "_tabataTab", "_pomodoroTab", true);
                Assert(tabs.Items[0] == Get(w, "_tabataTab"), "Drag did not move Tabata to the first position");
                Call(w, "NavigateNotification", new NotificationRequest(NotificationKind.Tabata, 1000, "Tabata", "Complete"));
                Drain();
                Assert(tabs.SelectedItem == Get(w, "_tabataTab"), "Tabata notification opened " + ((TabItem)tabs.SelectedItem).Tag);
                Window firstDialog = Dialog(w);
                firstDialog.Close();
                Call(w, "ToggleBottomModuleWindow", "timers"); Drain();
                Assert(((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_countdownTab"), "Footer matched a tab by index");
            }
            finally { w.Close(); }

            w = Open(false, "ru", false);
            try
            {
                Show(w);
                var tabs = (TabControl)Get(w, "_timerTabs");
                Assert(TimerTabsOrder(tabs) == "tabata,pomodoro,countdown" && tabs.SelectedItem == Get(w, "_countdownTab"),
                    "Formatted order or stable destination lost after app restart");
            }
            finally { w.Close(); }
        });
        Case("Timer tab order repairs unknown, missing, null and duplicate identifiers; disabled tabs keep their place", delegate
        {
            File.WriteAllText(ConfigStore.FilePath, "{\"version\":5,\"items\":[],\"groups\":[],\"showWeather\":false," +
                "\"showCountdownTimer\":false,\"showPomodoro\":true,\"minimizeToTray\":false," +
                "\"timerTabOrder\":[null,\"unknown\",\"tabata\",\"tabata\"]}");
            Assert(String.Join(",", Load().TimerTabOrder) == "tabata,countdown,pomodoro", "Damaged order repaired incorrectly");
            MainWindow w = Open(false, "ru", false);
            try
            {
                Call(w, "ShowPomodoroWindow"); Drain();
                DragTimerTab(w, "_tabataTab", "_pomodoroTab", false);
                TabControl tabs = (TabControl)Get(w, "_timerTabs");
                Assert(TimerTabsOrder(tabs) == "pomodoro,countdown,tabata" && tabs.SelectedItem == Get(w, "_pomodoroTab") &&
                    ((TabItem)Get(w, "_countdownTab")).Visibility == Visibility.Collapsed, "Hidden tab did not keep its position");
            }
            finally { w.Close(); }
        });
    }

    private static int reductionQuestions;
    private static bool allowReduction;
    public static bool ConfirmTabataReduction() { reductionQuestions++; return allowReduction; }

    private static void CheckSequence(Window dialog, string input, string expected, bool enabled)
    {
        string[] names = input.Split(','), result = expected.Split(',');
        Tagged<TextBox>(dialog, "TabataRounds").Text = names.Length.ToString();
        for (int i = 0; i < names.Length; i++) Tagged<TextBox>(dialog, "TabataRoundName" + (i + 1)).Text = names[i];
        Button repeat = Tagged<Button>(dialog, "TabataRepeatSequence");
        Assert(repeat.IsVisible && repeat.IsEnabled == enabled, "Wrong repeat availability for " + input);
        if (enabled) Click(repeat);
        for (int i = 0; i < names.Length; i++)
            Assert(Tagged<TextBox>(dialog, "TabataRoundName" + (i + 1)).Text == result[i], "Wrong sequence " + input + " at " + (i + 1));
        Assert(!repeat.IsEnabled, "Nothing left to repeat for " + input);
    }

    private static void MeasureExerciseEditor(Window d, ScrollViewer scroll)
    {
        NativeRect client;
        Assert(GetClientRect(new WindowInteropHelper(d).Handle, out client), "Missing native client");
        Point size = PresentationSource.FromVisual(d).CompositionTarget.TransformFromDevice.Transform(new Point(client.Right, client.Bottom));
        FrameworkElement commands = (FrameworkElement)Tagged<Button>(d, "TabataToggle").Parent;
        FrameworkElement actions = (FrameworkElement)Tagged<Button>(d, "TabataSave").Parent;
        Console.WriteLine("Tabata layout (DIP): window={0:0.#}x{1:0.#}, client={2:0.#}x{3:0.#}, header={4:0.#} (commands={5:0.#}), footer={6:0.#} (save={7:0.#}), content={8:0.#}, viewport={9:0.#}, row={10:0.#}",
            d.ActualWidth, d.ActualHeight, size.X, size.Y, ((FrameworkElement)commands.Parent).ActualHeight,
            commands.ActualHeight, ((FrameworkElement)actions.Parent).ActualHeight, actions.ActualHeight,
            scroll.ExtentHeight, scroll.ViewportHeight, Tagged<TextBox>(d, "TabataRoundName1").ActualHeight);
    }

    private static void CheckExerciseBounds(Window d, ScrollViewer scroll, int round)
    {
        TextBox field = Tagged<TextBox>(d, "TabataRoundName" + round);
        Rect bounds = field.TransformToAncestor(scroll).TransformBounds(new Rect(field.RenderSize));
        Assert(field.IsVisible && bounds.Height > 0 && bounds.Top >= -0.5 && bounds.Bottom <= scroll.ViewportHeight + 0.5,
            "Round " + round + " clipped: " + bounds + " in " + scroll.ViewportHeight);
        InsideClient(field, d);
        foreach (string tag in new[] { "TabataToggle", "TabataReset", "TabataExercises", "TabataRepeatSequence",
            "TabataSave", "TabataCreatePreset", "TabataEditPreset", "TabataDeletePreset" })
        {
            Button button = Tagged<Button>(d, tag);
            Assert(button.IsVisible && button.ActualHeight > 0, "Hidden command: " + tag);
            InsideClient(button, d);
        }
        InsideClient(Tagged<ComboBox>(d, "TabataPresets"), d);
        InsideClient(Tagged<TextBox>(d, "TabataPresetName"), d);
    }

    private static void TestTabataEditor()
    {
        Case("Tabata WPF: repeat PocketHub sequences into blanks only, ignore hidden rounds and invalid counts", delegate
        {
            MainWindow w = Open(false);
            try
            {
                Call(w, "ShowTabataWindow"); Drain();
                Window d = Dialog(w);
                Button repeat = Tagged<Button>(d, "TabataRepeatSequence");
                Assert(!repeat.IsVisible, "Sequence command shown outside exercise editor");
                Click(Tagged<Button>(d, "TabataExercises"));
                Assert((string)repeat.Content == "Повторить последовательность", "PocketHub command not discoverable");
                CheckSequence(d, "А,,,", "А,А,А,А", true);
                CheckSequence(d, "А,Б,,", "А,Б,А,Б", true);
                CheckSequence(d, "А,Б,В,,,", "А,Б,В,А,Б,В", true);
                CheckSequence(d, ",А,Б,В,,,,", "А,А,Б,В,Б,В,А,Б", true);
                CheckSequence(d, "А,,Б,,,", "А,А,Б,Б,А,Б", true);
                CheckSequence(d, "  , А , ,Б,,В,,", " А , А ,Б,Б,В,В, А ,Б", true);
                CheckSequence(d, "А,Б", "А,Б", false);
                CheckSequence(d, ",  ,", ",  ,", false);
                TextBox rounds = Tagged<TextBox>(d, "TabataRounds");
                rounds.Text = "5";
                Tagged<TextBox>(d, "TabataRoundName5").Text = "Hidden";
                CheckSequence(d, "А,,,", "А,А,А,А", true);
                rounds.Text = "";
                Assert(!repeat.IsEnabled, "Invalid count retained active editor");
                rounds.Text = "5";
                Assert(Tagged<TextBox>(d, "TabataRoundName5").Text == "Hidden" && Load().TabataSettings == null,
                    "Repeat discarded a hidden name or saved an unsaved draft");
            }
            finally { w.Close(); }
        });
        Case("Tabata WPF: repeat is a draft; close discards, saving a preset only changes the next run", delegate
        {
            MainWindow w = Open(false, UiLanguage.English);
            try
            {
                Call(w, "ShowTabataWindow"); Drain();
                Window d = Dialog(w);
                Tagged<TextBox>(d, "TabataRounds").Text = "4";
                Tagged<TextBox>(d, "TabataPrepare").Text = "0";
                Click(Tagged<Button>(d, "TabataExercises"));
                Tagged<TextBox>(d, "TabataRoundName1").Text = "Push";
                Tagged<TextBox>(d, "TabataRoundName2").Text = "Pull";
                Tagged<TextBox>(d, "TabataPresetName").Text = "Alternating";
                Click(Tagged<Button>(d, "TabataCreatePreset"));
                Click(Tagged<Button>(d, "TabataToggle"));
                TabataTimerEngine timer = (TabataTimerEngine)Get(w, "_tabataEngine");
                TabataIntervals active = timer.Intervals;
                Button repeat = Tagged<Button>(d, "TabataRepeatSequence");
                Assert((string)repeat.Content == "Repeat sequence" && repeat.IsEnabled, "English repeat missing");
                Click(repeat);
                Assert(Tagged<TextBox>(d, "TabataRoundName3").Text == "Push" && timer.Running &&
                    active.RoundName(3) == "" && Load().TabataPresets[0].Intervals.RoundName(3) == "", "Repeat leaked from the draft");
                d.Close(); Call(w, "ShowTabataWindow"); Drain();
                d = Dialog(w); Click(Tagged<Button>(d, "TabataExercises"));
                Assert(Tagged<TextBox>(d, "TabataRoundName3").Text == "" && timer.Running, "Close silently committed or stopped training");
                Click(Tagged<Button>(d, "TabataToggle"));
                Click(Tagged<Button>(d, "TabataRepeatSequence"));
                Click(Tagged<Button>(d, "TabataEditPreset"));
                Assert(timer.Paused && Object.ReferenceEquals(timer.Intervals, active) && active.RoundName(4) == "" &&
                    Load().TabataPresets[0].Intervals.RoundName(4) == "Pull", "Preset save changed paused training or lost sequence");
                Click(Tagged<Button>(d, "TabataReset")); Click(Tagged<Button>(d, "TabataToggle"));
                Assert(timer.Running && timer.Intervals.RoundName(3) == "Push" && timer.Intervals.RoundName(4) == "Pull",
                    "Next run missed saved sequence");
            }
            finally { w.Close(); }
        });
        Case("Tabata WPF: one adaptive scroll, all 8 visible when tall, controls reachable through 64 after resizing", delegate
        {
            MainWindow w = Open(false);
            try
            {
                Call(w, "ShowTabataWindow"); Drain();
                Window d = Dialog(w);
                d.Width = 680; d.Height = 1000; Drain();
                Click(Tagged<Button>(d, "TabataExercises"));
                ScrollViewer scroll = Tagged<ScrollViewer>(d, "TabataExercisesEditor");
                MeasureExerciseEditor(d, scroll);
                Assert(Controls<ScrollViewer>(d).Count == 1, "Nested Tabata scroll viewers");
                Assert(scroll.ScrollableHeight < 0.5 && scroll.ComputedVerticalScrollBarVisibility != Visibility.Visible,
                    "Tall editor still capped: " + scroll.ExtentHeight + "/" + scroll.ViewportHeight);
                for (int i = 1; i <= 8; i++) CheckExerciseBounds(d, scroll, i);
                Tagged<TextBox>(d, "TabataRoundName1").Text = "Read";
                d.Height = d.MinHeight; d.Width = d.MinWidth; Drain();
                MeasureExerciseEditor(d, scroll);
                Assert(scroll.ScrollableHeight > 0 && scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible,
                    "Short editor has no usable scrollbar");
                scroll.ScrollToBottom(); Drain(); CheckExerciseBounds(d, scroll, 8);
                d.Height = 1000; Drain();
                MeasureExerciseEditor(d, scroll);
                Assert(scroll.ScrollableHeight < 0.5, "Growing the window did not release editor height");
                CheckExerciseBounds(d, scroll, 1); CheckExerciseBounds(d, scroll, 8);
                Tagged<TextBox>(d, "TabataRounds").Text = "64"; Drain();
                Assert(scroll.ScrollableHeight > 0, "64-round list was clipped rather than scrollable");
                double tall = scroll.ViewportHeight;
                d.Height = d.MinHeight; Drain();
                MeasureExerciseEditor(d, scroll);
                Assert(scroll.ViewportHeight < tall, "Viewport did not adapt to a short window");
                scroll.ScrollToBottom(); Drain(); CheckExerciseBounds(d, scroll, 64);
                Click(Tagged<Button>(d, "TabataRepeatSequence"));
                Assert(Tagged<TextBox>(d, "TabataRoundName64").Text == "Read", "Last round did not fill");
                Click(Tagged<Button>(d, "TabataSave"));
                Assert(Load().TabataSettings.RoundName(64) == "Read", "Last round was not saved");
                scroll.ScrollToTop(); Drain(); InsideClient(Tagged<TextBox>(d, "TabataWork"), d);
                Click(Tagged<Button>(d, "TabataExercises"));
                Assert(!Tagged<Button>(d, "TabataRepeatSequence").IsVisible, "Closed editor left its repeat action visible");
            }
            finally { w.Close(); }
        });
    }

    private static void TestTabataNames()
    {
        Case("Tabata optional round names: sparse, bounded, immutable, no final preview", delegate
        {
            string[] names = new string[64];
            names[0] = "  First  "; names[2] = "Third"; names[63] = new string('X', 60);
            TabataIntervals full = new TabataIntervals(1, 1, 64, 1, 0, 1, names);
            names[0] = "mutated";
            Assert(full.RoundName(1) == "First" && full.RoundName(2) == "" && full.RoundName(3) == "Third" &&
                full.RoundName(64).Length == 60 && full.RoundName(0) == "" && full.RoundName(65) == "", "Shifted or mutable round names");
            Assert(!TabataIntervals.ValidName(new string('a', 61)) && !TabataIntervals.ValidName("a\tb") &&
                !TabataIntervals.ValidName("\uD800") && TabataIntervals.ValidName("上 \uD83C\uDFCB"), "Invalid round name boundary");
            var timer = new TabataTimerEngine();
            timer.Start(new TabataIntervals(2, 1, 3, 1, 1, 1, new[] { "A", "", "C" }), Now);
            Assert(timer.ExerciseName == "", "Preparation showed a work label");
            timer.Advance(Now.AddSeconds(1)); Assert(timer.ExerciseName == "A", "First name missing");
            timer.Advance(Now.AddSeconds(3)); Assert(timer.ExerciseName == "", "Rest skipped an unnamed round");
            timer.Advance(Now.AddSeconds(4)); Assert(timer.ExerciseName == "", "Unnamed round reused a stale label");
            timer.Advance(Now.AddSeconds(6)); Assert(timer.ExerciseName == "C", "Rest preview missing");
            timer.Advance(Now.AddSeconds(9)); Assert(timer.Stage == TabataStage.Complete && timer.ExerciseName == "", "Stale label after completion");
        });
        Case("Tabata apps.json: legacy and unknown fields, invalid labels, SQLite reminder isolation", delegate
        {
            string original = ConfigStore.DirectoryPath;
            string folder = Path.Combine(original, "tabata-profile");
            Directory.CreateDirectory(folder);
            try
            {
                ConfigStore.UseDataDirectory(folder);
                string json = Path.Combine(folder, "reminders.json"), db = Path.Combine(folder, "reminders.sqlite");
                new JsonReminderStore(json).Save(new ReminderDocument());
                string legacy = File.ReadAllText(json);
                string intervals = "{\"work\":25,\"rest\":7,\"rounds\":3,\"cycles\":2,\"prepare\":0,\"cycleRest\":45,\"futureTiming\":\"retained\"}";
                string config = "{\"version\":5,\"items\":[],\"groups\":[],\"countdownDurationSeconds\":123,\"tabataPreset\":\"Old\"," +
                    "\"tabataPresets\":[{\"name\":\"Old\",\"futurePreset\":\"kept\",\"intervals\":" + intervals + "}],\"tabataIntervals\":" + intervals + "}";
                File.WriteAllText(ConfigStore.FilePath, config);
                AppConfig old = Load();
                Assert(old.SelectedTabataPreset == "Old" && old.TabataPresets[0].Intervals.RoundName(1) == "" &&
                    old.TabataSettings.Work == 25 && File.ReadAllText(ConfigStore.FilePath) == config, "Loading rewrote legacy preferences");
                ConfigStore.Save(old.Copy());
                string written = File.ReadAllText(ConfigStore.FilePath);
                Assert(!written.Contains("roundNames") && written.Contains("futureTiming") && written.Contains("futurePreset") &&
                    File.ReadAllText(json) == legacy && !File.Exists(db), "Empty extension, unknown data loss, or JSON backend touched");
                string warning; bool safe;
                var backend = SqliteProfileReminderStore.ForStartup(folder);
                backend.Load(out warning, out safe);
                Assert(safe && backend is SqliteProfileReminderStore && File.Exists(db + ".active"), "SQLite fixture failed: " + warning);
                byte[] before = File.ReadAllBytes(db);
                string badName = new string('Z', 61);
                File.WriteAllText(ConfigStore.FilePath, config.Replace("\"work\":25", "\"work\":25,\"roundNames\":[\"One\",\"" + badName + "\",\"Three\"]"));
                AppConfig named = Load();
                Assert(named.TabataSettings.RoundName(2) == "" && named.TabataSettings.RoundName(3) == "Three" &&
                    named.TabataPresets[0].Intervals.RoundName(1) == "One" && named.SelectedTabataPreset == "Old", "Bad label erased valid settings");
                string log = File.ReadAllText(ConfigStore.LogPath);
                Assert(log.Contains("Invalid Tabata roundNames") && !log.Contains(badName), "Missing or sensitive name diagnostics");
                ConfigStore.Save(named.Copy());
                AppConfig saved = Load();
                Assert(saved.CountdownDurationSeconds == 123 && saved.TabataPresets[0].Intervals.RoundName(3) == "Three" &&
                    saved.TabataSettings.RoundName(1) == "One" && File.ReadAllText(json) == legacy &&
                    System.Linq.Enumerable.SequenceEqual(before, File.ReadAllBytes(db)), "Settings touched SQLite, legacy JSON, or unrelated settings");
            }
            finally { ConfigStore.UseDataDirectory(original); }
        });
        Case("Tabata WPF: edit while running and paused, next round and cycle, confirm truncation, ZIP round trip", delegate
        {
            MainWindow w = Open(false);
            try
            {
                Call(w, "ShowTabataWindow"); Drain();
                Window d = Dialog(w);
                TextBox rounds = Tagged<TextBox>(d, "TabataRounds");
                rounds.Text = "2";
                Tagged<TextBox>(d, "TabataCycles").Text = "2";
                Tagged<TextBox>(d, "TabataPrepare").Text = "0";
                Tagged<TextBox>(d, "TabataWork").Text = "2";
                Tagged<TextBox>(d, "TabataRest").Text = "1";
                Tagged<TextBox>(d, "TabataCycleRest").Text = "3";
                Click(Tagged<Button>(d, "TabataExercises"));
                Tagged<TextBox>(d, "TabataRoundName1").Text = "Велосипед";
                Tagged<TextBox>(d, "TabataRoundName2").Text = "Скакалка";
                Tagged<TextBox>(d, "TabataPresetName").Text = "Training";
                Click(Tagged<Button>(d, "TabataCreatePreset"));
                Button toggle = Tagged<Button>(d, "TabataToggle"), edit = Tagged<Button>(d, "TabataEditPreset");
                TextBlock label = Tagged<TextBlock>(d, "TabataStageCurrentTitle");
                TextBlock next = Tagged<TextBlock>(d, "TabataStageNextTitle");
                Click(toggle);
                Assert(label.Text == "Велосипед" && label.Visibility == Visibility.Visible, "Work label missing");
                Tagged<TextBox>(d, "TabataRoundName1").Text = "Новое";
                Click(edit);
                Assert(label.Text == "Велосипед" && Load().TabataSettings.RoundName(1) == "Новое", "Live name changed");
                Now = Now.AddSeconds(2); Call(w, "TickTabata");
                Assert(label.Text == "Отдых" && next.Text == "Скакалка", "Rest showed the wrong current stage or next exercise");
                Click(toggle);
                Tagged<TextBox>(d, "TabataRoundName2").Text = "Второе";
                Click(edit);
                Assert(label.Text == "Отдых" && next.Text == "Скакалка" && Load().TabataPresets[0].Intervals.RoundName(2) == "Второе", "Paused session changed");
                Click(toggle);
                Now = Now.AddSeconds(1); Call(w, "TickTabata");
                Assert(label.Text == "Скакалка", "Resume adopted a new draft");
                Now = Now.AddSeconds(2); Call(w, "TickTabata");
                Assert(label.Text == "Отдых между циклами" && next.Text == "Велосипед", "Cycle break did not wrap to round one");
                Now = Now.AddSeconds(3); Call(w, "TickTabata");
                Assert(label.Text == "Велосипед", "New cycle lost frozen names");
                Click(Tagged<Button>(d, "TabataReset"));
                Assert(label.Text == "Готов к запуску" && next.Text == "Новое" && Tagged<TextBlock>(d, "TabataStageNextDuration").Text == "00:02" &&
                    Tagged<TextBlock>(d, "TabataStageCurrentSummary").Text == "2 с работы · 1 с отдыха",
                    "Ready state leaked the frozen name or lost the plan summary/updated next interval");
                Click(toggle); Assert(label.Text == "Новое", "Next start lost updated names");
                Click(Tagged<Button>(d, "TabataReset"));
                reductionQuestions = 0; allowReduction = false;
                rounds.Text = "1"; Click(edit);
                Assert(reductionQuestions == 1 && Load().TabataSettings.Rounds == 2, "Unconfirmed truncation persisted");
                rounds.Text = "2";
                Assert(Tagged<TextBox>(d, "TabataRoundName2").Text == "Второе", "Cancelled reduction discarded a draft");
                rounds.Text = "1"; allowReduction = true; Click(edit);
                Assert(reductionQuestions == 2 && Load().TabataSettings.Rounds == 1, "Confirmed reduction ignored");
                rounds.Text = "2";
                Assert(Tagged<TextBox>(d, "TabataRoundName2").Text == "", "A removed exercise came back");
                Click(Tagged<Button>(d, "TabataSave"));
                Assert(Load().SelectedTabataPreset == null && Load().TabataSettings.RoundName(1) == "Новое", "Custom interval save lost names");
            }
            finally { w.Close(); allowReduction = false; }
            string zip = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "tabata-names.zip");
            BackupStore.ExportAll(zip, Load(), new ReminderDocument());
            ConfigStore.Save(new AppConfig()); BackupStore.RestoreAll(zip);
            AppConfig restored = Load();
            Assert(restored.TabataSettings.RoundName(1) == "Новое" && restored.TabataSettings.Rounds == 2 &&
                restored.TabataPresets[0].Intervals.Rounds == 1 && restored.TabataPresets[0].Intervals.RoundName(1) == "Новое",
                "Backup lost named draft or preset");
        });
    }

    private static void TestTabata()
    {
        Case("Tabata standard: 10s prep, 8 work rounds, 7 rests, no final rest or deadline drift", delegate
        {
            TabataTimerEngine timer = new TabataTimerEngine();
            Assert(timer.Start(TabataIntervals.Standard, Now) == TabataCue.None && timer.Stage == TabataStage.Prepare, "Preparation missing");
            int boundary = 10;
            for (int round = 1; round <= 8; round++)
            {
                timer.Advance(Now.AddSeconds(boundary - 0.13));
                Assert(timer.Advance(Now.AddSeconds(boundary + 0.19)) == TabataCue.Work &&
                    timer.Stage == TabataStage.Work && timer.Round == round && timer.FinishedRounds == round - 1, "Work transition " + round);
                Assert(timer.RemainingAt(Now.AddSeconds(boundary + 1)) == TimeSpan.FromSeconds(19), "Late ticks caused drift");
                boundary += 20;
                timer.Advance(Now.AddSeconds(boundary - 0.12));
                Assert(timer.Advance(Now.AddSeconds(boundary + 0.1)) == (round == 8 ? TabataCue.Complete : TabataCue.Rest) &&
                    timer.FinishedRounds == round, "Wrong transition after work " + round);
                boundary += 10;
            }
            Assert(timer.Stage == TabataStage.Complete && !timer.Active && timer.Cycle == 1 &&
                timer.RemainingAt(Now) == TimeSpan.Zero && timer.Advance(Now.AddDays(1)) == TabataCue.None, "Completion repeated or has remaining time");
        });
        Case("Tabata custom cycles, no preparation, wake in cycle rest or after completion", delegate
        {
            TabataTimerEngine timer = new TabataTimerEngine();
            TabataIntervals settings = new TabataIntervals(2, 4, 1, 2, 0, 7);
            Assert(timer.Start(settings, Now) == TabataCue.Work && timer.Stage == TabataStage.Work, "Zero preparation blocked work");
            Assert(timer.Advance(Now.AddSeconds(4)) == TabataCue.None && timer.Stage == TabataStage.CycleRest &&
                timer.RemainingAt(Now.AddSeconds(4)) == TimeSpan.FromSeconds(5) && timer.Round == 1 && timer.Cycle == 1, "Wake played stale cue or added normal rest");
            timer.Advance(Now.AddSeconds(8.75));
            Assert(timer.Advance(Now.AddSeconds(9)) == TabataCue.NewCycle && timer.Cycle == 2 &&
                timer.Stage == TabataStage.Work && timer.FinishedRounds == 0, "New cycle did not start at the anchored deadline");
            Assert(timer.Advance(Now.AddHours(1)) == TabataCue.Complete && timer.DelayedSample &&
                timer.Advance(Now.AddHours(2)) == TabataCue.None, "Wake completion duplicated or misclassified");
            timer.Start(new TabataIntervals(3, 9, 1, 1, 0, 60), Now);
            Assert(timer.Advance(Now.AddSeconds(3)) == TabataCue.Complete, "Single round added trailing rest");
        });
        Case("Tabata pause, resume and reset at each timed stage; invalid intervals refused", delegate
        {
            TabataIntervals settings = new TabataIntervals(2, 3, 2, 2, 4, 6);
            TabataStage[] stages = { TabataStage.Prepare, TabataStage.Work, TabataStage.Rest, TabataStage.CycleRest };
            int[] reached = { 0, 4, 6, 11 };
            for (int i = 0; i < stages.Length; i++)
            {
                TabataTimerEngine timer = new TabataTimerEngine();
                timer.Start(settings, Now);
                DateTime pause = Now.AddSeconds(reached[i] + 0.5);
                timer.Advance(pause);
                Assert(timer.Stage == stages[i], "Wrong stage before pause");
                TimeSpan left = timer.RemainingAt(pause);
                timer.Pause(pause);
                DateTime resume = pause.AddHours(5);
                Assert(timer.Paused && timer.Stage == stages[i] && timer.Advance(resume) == TabataCue.None &&
                    timer.RemainingAt(resume) == left, "Paused stage advanced in sleep");
                timer.Resume(resume);
                Assert(timer.Running && timer.Stage == stages[i] &&
                    timer.RemainingAt(resume.AddMilliseconds(250)) == left - TimeSpan.FromMilliseconds(250), "Resume lost elapsed time");
                timer.Reset(TabataIntervals.Standard);
                Assert(timer.Stage == TabataStage.Ready && !timer.Active && timer.RemainingAt(resume) == TimeSpan.FromSeconds(10) &&
                    timer.Advance(resume.AddDays(1)) == TabataCue.None, "Reset retained the old deadline");
            }
            foreach (TabataIntervals invalid in new[] {
                new TabataIntervals(0, 1, 1, 1, 0, 1), new TabataIntervals(1, 0, 1, 1, 0, 1),
                new TabataIntervals(1, 1, 65, 1, 0, 1), new TabataIntervals(1, 1, 1, 0, 0, 1),
                new TabataIntervals(1, 1, 1, 1, -1, 1), new TabataIntervals(1, 1, 1, 1, 0, 3600)
            })
            {
                bool rejected = false;
                try { new TabataTimerEngine().Start(invalid, Now); }
                catch (ArgumentOutOfRangeException) { rejected = true; }
                Assert(rejected, "Invalid training started");
            }
        });
        Case("Tabata preset CRUD, invalid input, backward-compatible configuration and frozen training settings", delegate
        {
            File.WriteAllText(ConfigStore.FilePath, "{\"version\":5,\"items\":[],\"groups\":[],\"showWeather\":false," +
                "\"interfaceLanguage\":\"ru\",\"minimizeToTray\":false,\"countdownDurationSeconds\":123}");
            Assert(Load().TabataSettings == null && Load().CountdownDurationSeconds == 123, "Legacy profile changed");
            MainWindow w = Open(false, "ru", false);
            try
            {
                Call(w, "ShowTabataWindow"); Drain();
                Window d = Dialog(w);
                Click(Tagged<Button>(d, "TabataExercises"));
                ComboBox presets = Tagged<ComboBox>(d, "TabataPresets");
                Button edit = Tagged<Button>(d, "TabataEditPreset"), delete = Tagged<Button>(d, "TabataDeletePreset");
                Button start = Tagged<Button>(d, "TabataToggle"), add = Tagged<Button>(d, "TabataCreatePreset");
                TextBox work = Tagged<TextBox>(d, "TabataWork"), name = Tagged<TextBox>(d, "TabataPresetName");
                Assert(presets.SelectedIndex == 1 && work.Text == "20" && !edit.IsEnabled && !delete.IsEnabled, "Standard preset can be edited/deleted");
                Click(Tagged<Button>(d, "TabataWorkUp"));
                Assert(work.Text == "21", "Work stepper did not increase duration");
                work.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120)
                    { RoutedEvent = UIElement.PreviewMouseWheelEvent });
                Assert(work.Text == "20", "Mouse wheel did not decrease duration");
                work.Text = "0"; Click(start);
                TabataTimerEngine timer = (TabataTimerEngine)Get(w, "_tabataEngine");
                Assert(!timer.Active, "Invalid input started workout");
                work.Text = "24"; name.Text = "Tabata"; Click(add);
                Assert(Load().TabataPresets == null && presets.Items.Count == 2, "Reserved name overwrote the built-in preset");
                name.Text = "Short"; Click(add);
                Assert(Load().SelectedTabataPreset == "Short" && Load().TabataPresets[0].Intervals.Work == 24, "Create did not persist");
                Click(start);
                work.Text = "31"; name.Text = "Long"; Click(edit);
                Assert(timer.Running && timer.Intervals.Work == 24 && Load().SelectedTabataPreset == "Long" &&
                    Load().TabataPresets[0].Intervals.Work == 31, "Edit affected a live training or was not saved");
                presets.SelectedIndex = 1; Drain();
                Assert(work.Text == "20" && !edit.IsEnabled && !delete.IsEnabled &&
                    Load().TabataPresets[0].Name == "Long" && timer.Intervals.Work == 24, "Standard selection changed training/preset");
                presets.SelectedIndex = 2; Drain();
                Click(Tagged<Button>(d, "TabataReset"));
                Assert(timer.Stage == TabataStage.Ready && timer.Intervals.Work == 31 && work.Text == "31", "Reset used stale settings");
                Click(delete);
                Assert(presets.Items.Count == 2 && Load().TabataPresets.Count == 0 && Load().TabataSettings.Work == 31 &&
                    Load().CountdownDurationSeconds == 123, "Deletion lost active intervals or old settings");
                d.Close(); Call(w, "ShowTabataWindow"); Drain();
                Assert(Tagged<TextBox>(Dialog(w), "TabataWork").Text == "31", "Reopen lost retained intervals");
            }
            finally { w.Close(); }
            w = Open(false, "ru", false);
            try
            {
                Call(w, "ShowTabataWindow"); Drain();
                Assert(Tagged<TextBox>(Dialog(w), "TabataWork").Text == "31", "Restart lost saved intervals");
            }
            finally { w.Close(); }
        });
        Case("Three independent timers and compact footer, Tabata close/reopen and application exit", delegate
        {
            MainWindow w = Open(false, UiLanguage.English);
            DispatcherTimer tick = null;
            try
            {
                Show(w); Click(ButtonNamed(Dialog(w), "Start"));
                Call(w, "ShowPomodoroWindow"); Call(w, "TogglePomodoro");
                Call(w, "ShowTabataWindow"); Drain();
                Window d = Dialog(w);
                Assert(((TabItem)Get(w, "_tabataTab")).Header.Equals("Tabata") &&
                    Tagged<TextBlock>(d, "TabataStageCurrentTitle").Text == "Ready to start", "English Tabata labels missing");
                Click(Tagged<Button>(d, "TabataToggle"));
                Brush prepareColor = ((ProgressBar)Get(w, "_tabataProgress")).Foreground;
                TabataTimerEngine timer = (TabataTimerEngine)Get(w, "_tabataEngine");
                tick = (DispatcherTimer)Get(w, "_tabataTimer");
                Call(w, "ShowCountdownWindow"); Drain();
                Assert(Dialog(w) == d && timer.Running && Engine(w).Running && (bool)Get(w, "_pomodoroRunning"),
                    "Timer tabs interrupted one another");
                TextBlock label = (TextBlock)Get(w, "_timersText");
                Assert(label.Text.StartsWith("T ") && label.Text.Contains(" · P ") && label.Text.Contains(" · Tb "), "Three active timers not shown together");
                Button footer = Controls<Button>(w).Find(b => b.Content is TextBlock && ((TextBlock)b.Content).Text == label.Text);
                Assert(footer != null && footer.MinHeight == 32, "Single-row button missing");
                Image pageIcon = Tagged<Image>(d, "CountdownIcon");
                d.Close(); Now = Now.AddSeconds(12);
                Call(w, "TickTabata");
                Click(footer);
                Assert(footer.ContextMenu.IsOpen, "Shared click did not offer all timers");
                Assert(pageIcon != null && pageIcon.Source != null, "Countdown page icon was lost");
                string[] expectedIcons = { "timer", "clock", "dumbbell" };
                var menuIcons = new HashSet<FrameworkElement>();
                var glyphGeometry = new HashSet<Geometry>();
                for (int i = 0; i < expectedIcons.Length; i++)
                {
                    Viewbox menuIcon = ((MenuItem)footer.ContextMenu.Items[i]).Icon as Viewbox;
                    Assert(menuIcon != null && menuIcon.Width == 16 && menuIcon.Height == 16 && !menuIcon.IsHitTestVisible &&
                        Object.Equals(menuIcon.Tag, "LucideIcon:" + expectedIcons[i]) && menuIcons.Add(menuIcon),
                        "Timer menu icon missing, shared across rows or wrong for " + expectedIcons[i]);
                    Canvas glyph = menuIcon.Child as Canvas;
                    System.Windows.Shapes.Path stroke = glyph == null || glyph.Children.Count != 1
                        ? null : glyph.Children[0] as System.Windows.Shapes.Path;
                    Assert(stroke != null && Object.ReferenceEquals(stroke.Data, LucideIcons.GeometryFor(expectedIcons[i])) &&
                        glyphGeometry.Add(stroke.Data), "Wrong or duplicate timer vector geometry");
                }
                MenuItem tabata = (MenuItem)footer.ContextMenu.Items[2];
                tabata.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); footer.ContextMenu.IsOpen = false; Drain();
                Assert(Dialog(w) != d && ((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_tabataTab") &&
                    ((TextBlock)Get(w, "_tabataClock")).Text == "00:18" && timer.Stage == TabataStage.Work, "Reopen lost current Tabata stage");
                Assert(!Object.ReferenceEquals(prepareColor, ((ProgressBar)Get(w, "_tabataProgress")).Foreground) &&
                    ((ProgressBar)Get(w, "_tabataProgress")).Maximum == 8, "Stage colors or round progress missing");
                Assert(!Controls<Image>(Dialog(w)).Exists(i => Object.Equals(i.Tag, "CountdownIcon")), "Countdown icon on Tabata");
                Assert(Engine(w).Running && (bool)Get(w, "_pomodoroRunning"), "Other timers stopped on Tabata catch-up");
            }
            finally { w.Close(); }
            Assert(tick != null && !tick.IsEnabled, "Tabata dispatcher survived exit");
        });
        Case("Tabata legacy fallback identifies its own click and disposes its tray sender", delegate
        {
            MainWindow w = Open(false);
            try
            {
                int startingBalloons = TabataBalloons;
                Call(w, "ToggleTabata", new TabataIntervals(1, 1, 1, 1, 0, 1));
                Now = Now.AddSeconds(2);
                Call(w, "TickTabata");
                object icon = Get(w, "_tabataBalloonIcon");
                Assert(icon != null && TabataBalloons == startingBalloons + 1 && Dialog(w) == null, "Legacy fallback was not sent");
                icon.GetType().GetMethod("OnBalloonTipClicked", Private).Invoke(icon, null);
                Drain();
                Assert(Get(w, "_tabataBalloonIcon") == null && ((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_tabataTab"),
                    "Legacy click did not open Tabata or release the tray sender");
            }
            finally { w.Close(); }
        });
        Case("Tabata cues, mute, no interval toast, one completion and identified notification click", delegate
        {
            MainWindow w = Open(false);
            try
            {
                string token = null;
                List<NotificationRequest> notices = new List<NotificationRequest>();
                NativeNotificationSession session = w.AttachNativeNotifications(delegate(string ticket, NotificationRequest request)
                {
                    token = ticket; notices.Add(request); return NativeNotificationDelivery.Submitted;
                });
                TabataAudio.Clear();
                Call(w, "ToggleTabata", new TabataIntervals(1, 1, 2, 2, 0, 1));
                Assert(isTabataAudioCurrent(), "Fresh cue was invalidated");
                TabataCue[] expected = { TabataCue.Work, TabataCue.Rest, TabataCue.Work, TabataCue.Rest, TabataCue.NewCycle,
                    TabataCue.Rest, TabataCue.Work, TabataCue.Complete };
                for (int i = 1; i < expected.Length; i++)
                {
                    Now = Now.AddSeconds(1); Call(w, "TickTabata");
                    Assert(notices.Count == (i == expected.Length - 1 ? 1 : 0), "Notification emitted at wrong stage");
                }
                Assert(TabataAudio.Count == expected.Length, "Expected cue count differs");
                for (int i = 0; i < expected.Length; i++)
                    Assert(TabataAudio[i] == expected[i], "Cue order at " + i);
                Assert(notices[0].Kind == NotificationKind.Tabata &&
                    WinRtNotificationSender.BuildXml(token, notices[0]).Contains("silent=\"true\""), "Native notification adds its own sound");
                Assert(session.TryActivate(token) && !session.TryActivate(token), "Activation ticket invalid or reused");
                Drain();
                Assert(((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_tabataTab") &&
                    Tagged<TextBlock>(Dialog(w), "TabataStageCurrentTitle").Text == "Завершено", "Notification did not open localized Tabata tab");
                Call(w, "ResetTabata");
                Assert(!isTabataAudioCurrent(), "Reset left an old cue queued");
                TabataAudio.Clear();
                Call(w, "SetNotificationsMuted", true);
                Call(w, "ToggleTabata", new TabataIntervals(1, 1, 1, 1, 0, 1));
                Now = Now.AddSeconds(1); Call(w, "TickTabata");
                Assert(TabataAudio.Count == 0 && notices.Count == 1, "Mute allowed sound or completion");
                Call(w, "SetNotificationsMuted", false);
                Live(w).CountdownSoundProfile = "none";
                Call(w, "ToggleTabata", new TabataIntervals(1, 1, 2, 1, 0, 1));
                Assert(TabataAudio.Count == 0, "Silent audio profile was ignored");
                Live(w).CountdownSoundProfile = "soft";
                Now = Now.AddHours(4); Call(w, "TickTabata");
                Call(w, "TickTabata");
                Assert(notices.Count == 2 && TabataAudio.Count == 0, "Wake played old sounds or repeated completion");
                for (int i = 0; i < 4; i++)
                {
                    byte[] wave = NotificationAudio.CreateCueWave("soft", 70, (TabataCue)(i + 1));
                    Assert(wave.Length > 44 && (i == 0 || wave.Length >
                        NotificationAudio.CreateCueWave("soft", 70, (TabataCue)i).Length), "Phase cues are not distinct");
                }
            }
            finally { w.Close(); }
        });
    }
    private static Rect VisibleBounds(Window d, FrameworkElement control)
    {
        Assert(control.IsVisible && control.ActualHeight > 0 && control.ActualWidth > 0, "Hidden timer element: " + control.Tag);
        InsideClient(control, d);
        return control.TransformToAncestor(d).TransformBounds(new Rect(control.RenderSize));
    }

    private static void CheckFace(Window d, string key, double fraction, bool narrow)
    {
        Drain();
        FrameworkElement ring = Tagged<FrameworkElement>(d, key + "Ring");
        double actual = (double)ring.GetType().GetProperty("Fraction", Private).GetValue(ring, null);
        Assert(Math.Abs(actual - fraction) < 0.0001, key + " ring did not follow this phase: " + actual);
        Rect dial = VisibleBounds(d, ring);
        Rect digits = VisibleBounds(d, Tagged<TextBlock>(d, key + "Clock"));
        Rect badge = VisibleBounds(d, Tagged<TextBlock>(d, key + "Count"));
        Rect stage = VisibleBounds(d, Tagged<TextBlock>(d, key + "Stage"));
        FrameworkElement details = key == "Tabata" ? Tagged<FrameworkElement>(d, "TabataStageCards") : Tagged<Border>(d, key + "Details");
        Rect card = VisibleBounds(d, details);
        Image icon = Tagged<Image>(d, key + "Icon");
        Assert(icon.Source is BitmapSource && icon.Source.IsFrozen && !icon.IsHitTestVisible && VisibleBounds(d, icon).Left > dial.Right,
            key + " artwork missing or misplaced");
        Assert(Math.Abs(dial.Width - dial.Height) < 1 && dial.Width >= 118 &&
            Math.Abs(digits.Left + digits.Right - dial.Left - dial.Right) < 3 &&
            Math.Abs(digits.Top + digits.Bottom - dial.Top - dial.Bottom) < 3 &&
            digits.Width < dial.Width * 0.83, key + " clock left its ring: " + digits + " / " + dial);
        Assert(!dial.IntersectsWith(badge) && !dial.IntersectsWith(stage) && !dial.IntersectsWith(card) &&
            !stage.IntersectsWith(badge), key + " details overlap");
        Button reset = Tagged<Button>(d, key + "Reset"), toggle = Tagged<Button>(d, key + "Toggle");
        Button settings = Tagged<Button>(d, key == "Pomodoro" ? "PomodoroSettings" : "TabataExercises");
        Rect a = VisibleBounds(d, reset), b = VisibleBounds(d, toggle), c = VisibleBounds(d, settings);
        Assert(a.Right < b.Left && b.Right < c.Left && b.Width > a.Width && a.Top >= card.Bottom &&
            Math.Abs(a.Top - c.Top) < 1 && toggle.Focusable && reset.Focusable && settings.Focusable,
            key + " action slots wrong: " + a + "/" + b + "/" + c);
        Assert(narrow ? a.Top >= dial.Bottom : a.Left > dial.Right, key + " did not adapt at this width");
    }

    // Compare the actual rendered footprint (including any nested clock
    // Viewbox) with one uniform fit of the logical page into its layout slot.
    private static double CheckTimerFit(Window d, string key, double contentScale, params FrameworkElement[] parts)
    {
        Viewbox frame = Tagged<Viewbox>(d, key + "Display");
        FrameworkElement body = (FrameworkElement)frame.Child;
        Rect slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(frame);
        Thickness m = frame.Margin;
        double width = slot.Width - m.Left - m.Right, height = slot.Height - m.Top - m.Bottom;
        double fit = contentScale * Math.Min(width / body.ActualWidth, height / body.ActualHeight);
        Rect page = VisibleBounds(d, body);
        Assert(fit > 0 && Math.Abs(page.Width - body.ActualWidth * fit) < 2 &&
            Math.Abs(page.Height - body.ActualHeight * fit) < 2, key + " did not fill its limiting axis: " + page + " in " + slot);
        foreach (FrameworkElement part in parts)
        {
            Rect local = part.TransformToAncestor(body).TransformBounds(new Rect(part.RenderSize));
            Rect shown = VisibleBounds(d, part);
            Assert(Math.Abs(shown.Width - local.Width * fit) < 2 && Math.Abs(shown.Height - local.Height * fit) < 2 &&
                shown.Left >= page.Left - 1 && shown.Top >= page.Top - 1 &&
                shown.Right <= page.Right + 1 && shown.Bottom <= page.Bottom + 1,
                key + " scaled or clipped a part independently: " + part.Tag + " " + shown + " in " + page);
        }
        return fit;
    }

    private static void CheckExpandedTimer(Window d, string key, string image, double scale)
    {
        Drain();
        if (image != null) Picture(d, image);
        Point size = LayoutSize(d);
        Grid face = Tagged<Grid>(d, key + "Face");
        Rect block = VisibleBounds(d, face);
        Rect ring = VisibleBounds(d, Tagged<FrameworkElement>(d, key + "Ring"));
        Rect button = VisibleBounds(d, Tagged<Button>(d, key + "Toggle"));
        Console.WriteLine("Timer viewport {0}: state={1}, client={2}, DPI={3:0}, content={4:0}%, face={5}, dial={6:0}, button={7:0}",
            image, d.Content is TimerViewport ? "WPF viewport" : d.WindowState.ToString(), size,
            PresentationSource.FromVisual(d).CompositionTarget.TransformToDevice.M11 * 96,
            scale * 100, block, ring.Width, button.Width);
        CheckFace(d, key, key == "Tabata" ? 0.7 : 1122.0 / 1500, face.ActualWidth < 680);
        Assert(Math.Abs(block.Left + block.Right - size.X) < 12 * scale &&
            Math.Abs(block.Top + block.Bottom - size.Y) < 80 * scale, "Timer block not centred: " + block);
        List<FrameworkElement> parts = new List<FrameworkElement> {
            Tagged<FrameworkElement>(d, key + "Ring"), Tagged<TextBlock>(d, key + "Clock"),
            Tagged<Image>(d, key + "Icon"), Tagged<TextBlock>(d, key + "Count"),
            Tagged<Button>(d, key + "Reset"), Tagged<Button>(d, key + "Toggle") };
        if (key == "Tabata")
        {
            parts.Add(Tagged<TextBlock>(d, "TabataStage"));
            parts.Add(Tagged<FrameworkElement>(d, "TabataStageCards"));
            parts.Add(Tagged<Border>(d, "TabataStageCurrent"));
            parts.Add(Tagged<Border>(d, "TabataStageNext"));
            parts.Add(Tagged<TextBlock>(d, "TabataStageCurrentTitle"));
            parts.Add(Tagged<TextBlock>(d, "TabataStageNextTitle"));
            parts.Add(Tagged<Button>(d, "TabataExercises"));
        }
        else
        {
            parts.Add(Tagged<TextBlock>(d, "PomodoroStage"));
            parts.Add(Tagged<TextBlock>(d, "PomodoroDetail"));
            parts.Add(Tagged<Border>(d, "PomodoroDetails"));
            parts.Add(Tagged<Button>(d, "PomodoroSettings"));
        }
        double fit = CheckTimerFit(d, key, scale, parts.ToArray());
        Assert(Math.Abs(ring.Width / fit - (face.ActualWidth < 680 ? 127 : 176)) < 2 &&
            Math.Abs(button.Height / fit - 42) < 1 && button.Width / fit < 340,
            "Stretched timer block or action: " + block + " / " + button);
        if (size.X >= 1800 && size.Y >= 900)
            Assert(fit > 2 && block.Width > size.X * 0.88 && ring.Width > 352 && button.Height > 84,
                key + " stayed at its small window size: " + block + " / " + ring + " / " + button);
    }

    private static void SetTimerViewport(Window d, int width, int height, double scale)
    {
        TimerViewport viewport = d.Content as TimerViewport;
        if (viewport == null)
        {
            FrameworkElement tabs = (FrameworkElement)d.Content;
            d.Content = null;
            viewport = new TimerViewport();
            viewport.Surface.Background = d.Background;
            viewport.Surface.Children.Add(tabs);
            viewport.Children.Add(viewport.Surface);
            d.Content = viewport;
        }
        viewport.Surface.Width = width;
        viewport.Surface.Height = height;
        // Only the content scale is simulated; do not claim a native DPI switch.
        ((FrameworkElement)viewport.Surface.Children[0]).LayoutTransform = new ScaleTransform(scale, scale);
        Drain();
        Point client = LayoutSize(d);
        Assert(Math.Abs(client.X - width) < 2 && Math.Abs(client.Y - height) < 2, "Unexpected viewport: " + client);
    }

    private static void TestTimerFaces()
    {
        Case("WPF countdown: resize, maximize and restore scale the running timer, inputs and commands as one", delegate
        {
            MainWindow w = Open(false);
            try
            {
                Show(w); Window d = Dialog(w);
                d.Width = 620; d.Height = 560; Drain();
                Fill(w, "00", "02", "30");
                Button toggle = (Button)Get(w, "_countdownToggle");
                Click(toggle); Now = Now.AddSeconds(10); Call(w, "TickCountdown"); Drain();
                TextBlock clock = (TextBlock)Get(w, "_countdownClock");
                FrameworkElement[] controls = { clock, (TextBlock)Get(w, "_countdownStage"), toggle,
                    (TextBox)Get(w, "_countdownMinutes"), Tagged<Image>(d, "CountdownIcon"), Tagged<Button>(d, "CountdownPreset300") };
                double normal = CheckTimerFit(d, "Countdown", 1, controls);
                d.WindowState = WindowState.Maximized; Drain();
                CheckTimerFit(d, "Countdown", 1, controls);
                d.WindowState = WindowState.Normal; Drain();
                Assert(Math.Abs(CheckTimerFit(d, "Countdown", 1, controls) - normal) < 0.02, "Restore changed countdown zoom");
                SetTimerViewport(d, 1920, 1080, 1);
                double large = CheckTimerFit(d, "Countdown", 1, controls);
                Assert(large > normal * 1.7, "Countdown did not grow: " + large + " vs " + normal);
                SetTimerViewport(d, 1920, 1080, 1.5);
                CheckTimerFit(d, "Countdown", 1.5, controls);
                Assert(Engine(w).Running && Engine(w).RemainingAt(Now) == TimeSpan.FromSeconds(140) && clock.Text == "00:02:20",
                    "Resize reset the active countdown or changed the deadline");
                Click(toggle);
                Assert(Engine(w).Paused, "Scaled command no longer works");
            }
            finally { w.Close(); }
        });
        Case("WPF rings: native maximize, restore, Full HD and QHD viewports keep both clocks and actions", delegate
        {
            MainWindow w = Open(false);
            try
            {
                Live(w).TabataSettings = new TabataIntervals(20, 10, 8, 1, 0, 60,
                    new[] { "", "", "Приседания с гирей с паузой в нижней точке" });
                Call(w, "ShowPomodoroWindow"); Drain();
                Window d = Dialog(w);
                // Both editors require 540 DIP. Start above that minimum so
                // opening one cannot resize the restored native test window.
                d.Width = 850; d.Height = 560; Drain();
                Point normal = ClientSize(d);
                Click(Tagged<Button>(d, "PomodoroToggle"));
                Now = Now.AddSeconds(378); Call(w, "TickPomodoro"); Click(Tagged<Button>(d, "PomodoroToggle"));
                Call(w, "ShowTabataWindow"); Drain();
                Click(Tagged<Button>(d, "TabataToggle"));
                Now = Now.AddSeconds(53); Call(w, "TickTabata"); Drain();
                d.WindowState = WindowState.Maximized; Drain();
                Assert(d.WindowState == WindowState.Maximized, "Timer did not maximize");
                CheckExpandedTimer(d, "Tabata", "ring-tabata-maximized", 1);
                Call(w, "ShowPomodoroWindow"); Drain();
                Assert(Dialog(w) == d && d.WindowState == WindowState.Maximized, "Switch lost maximized window");
                CheckExpandedTimer(d, "Pomodoro", "ring-pomodoro-maximized", 1);
                d.WindowState = WindowState.Normal; Drain();
                Assert(d.WindowState == WindowState.Normal && (ClientSize(d) - normal).Length < 2, "Restore lost normal size");
                SetTimerViewport(d, 1920, 1080, 1);
                CheckExpandedTimer(d, "Pomodoro", "ring-pomodoro-1920-100", 1);
                Click(Tagged<Button>(d, "PomodoroSettings"));
                Assert(VisibleBounds(d, Tagged<Border>(d, "PomodoroIntervalsCard")).Width <= 1001, "Pomodoro panel stretched");
                Click(Tagged<Button>(d, "PomodoroSettings"));
                Call(w, "ShowTabataWindow"); Drain();
                CheckExpandedTimer(d, "Tabata", "ring-tabata-1920-100", 1);
                Click(Tagged<Button>(d, "TabataExercises"));
                Assert(VisibleBounds(d, Tagged<Border>(d, "TabataSettings")).Width <= 1001, "Exercise panel stretched");
                Picture(d, "ring-tabata-editor-1920");
                Click(Tagged<Button>(d, "TabataExercises"));
                Rect large = VisibleBounds(d, Tagged<FrameworkElement>(d, "TabataRing"));
                SetTimerViewport(d, 1920, 390, 1);
                CheckExpandedTimer(d, "Tabata", null, 1);
                Rect shortWindow = VisibleBounds(d, Tagged<FrameworkElement>(d, "TabataRing"));
                SetTimerViewport(d, 630, 930, 1);
                CheckExpandedTimer(d, "Tabata", null, 1);
                Assert(large.Width > shortWindow.Width * 1.5 && shortWindow.Width > 127,
                    "The shorter side must limit the zoom, not stretch the ring");
                SetTimerViewport(d, 1920, 1080, 1.5);
                CheckExpandedTimer(d, "Tabata", "ring-tabata-1920-150", 1.5);
                Assert(Math.Abs(VisibleBounds(d, Tagged<FrameworkElement>(d, "TabataRing")).Width - large.Width) < 45,
                    "Content DPI multiplied the zoom twice");
                SetTimerViewport(d, 2560, 1440, 1.25);
                CheckExpandedTimer(d, "Tabata", "ring-tabata-2560-125", 1.25);
                Grid surface = ((TimerViewport)d.Content).Surface;
                FrameworkElement tabs = (FrameworkElement)surface.Children[0];
                surface.Children.Remove(tabs);
                tabs.ClearValue(FrameworkElement.LayoutTransformProperty);
                d.Content = tabs;
                Drain();
                Console.WriteLine("Timer restore: expected={0}, actual={1}", normal, ClientSize(d));
                Assert((ClientSize(d) - normal).Length < 2, "Viewport altered the native restore bounds");
                Now = Now.AddSeconds(2); Call(w, "TickTabata"); Drain();
                TabataTimerEngine workout = (TabataTimerEngine)Get(w, "_tabataEngine");
                Assert(workout.Running && workout.Stage == TabataStage.Rest && workout.Round == 2 &&
                    Tagged<TextBlock>(d, "TabataClock").Text == "00:05", "Maximize or restore changed the running phase");
                Call(w, "ShowPomodoroWindow"); Drain();
                Assert((bool)Get(w, "_pomodoroPaused") && Tagged<TextBlock>(d, "PomodoroClock").Text == "18:42",
                    "Resize lost the paused interval");
            }
            finally { w.Close(); }
        });
        Case("WPF ring Tabata: running rest, wrapped next exercise, paused narrow, active draft and slot stability", delegate
        {
            MainWindow w = Open(false);
            try
            {
                Call(w, "ShowTabataWindow"); Drain();
                Window d = Dialog(w);
                d.Width = 968; d.Height = 350; Drain();
                Button options = Tagged<Button>(d, "TabataExercises"), toggle = Tagged<Button>(d, "TabataToggle");
                Click(options);
                Tagged<TextBox>(d, "TabataPrepare").Text = "0";
                string longName = "Приседания с гирей с паузой в нижней точке";
                Tagged<TextBox>(d, "TabataRoundName3").Text = longName;
                Click(options);
                Assert(!Tagged<Border>(d, "TabataSettings").IsVisible, "Tabata settings did not collapse");
                d.Height = d.MinHeight; Drain();
                Rect start = VisibleBounds(d, toggle);
                Click(toggle);
                TabataTimerEngine workout = (TabataTimerEngine)Get(w, "_tabataEngine");
                Now = Now.AddSeconds(53); Call(w, "TickTabata"); Drain();
                TextBlock exercise = Tagged<TextBlock>(d, "TabataStageNextTitle");
                TextBlock current = Tagged<TextBlock>(d, "TabataStageCurrentTitle");
                Picture(d, "ring-tabata-running");
                Console.WriteLine("Tabata dashboard: stage={0} round={1} time={2} lines={3:0.00} nameLength={4} width={5:0.0}",
                    workout.Stage, workout.Round, Tagged<TextBlock>(d, "TabataClock").Text,
                    exercise.ActualHeight / exercise.LineHeight, exercise.Text.Length, exercise.ActualWidth);
                Assert(workout.Running && workout.Stage == TabataStage.Rest && workout.Round == 2 &&
                    Tagged<TextBlock>(d, "TabataClock").Text == "00:07" &&
                    Tagged<TextBlock>(d, "TabataCount").Text == "Раунд 2 из 8", "Wrong round, remaining seconds or running phase");
                Assert(current.Text == "Отдых" && Tagged<TextBlock>(d, "TabataStageNextCaption").Text == "Далее" && exercise.Text == longName,
                    "Wrong frozen exercise or preview caption");
                Assert(exercise.TextWrapping != TextWrapping.NoWrap && exercise.ActualHeight >= exercise.FontSize &&
                    exercise.ActualHeight <= 3 * Math.Max(exercise.FontSize * 1.4, Double.IsNaN(exercise.LineHeight) ? 0 : exercise.LineHeight) + 1,
                    "Long exercise could not wrap in its bounded title slot");
                CheckFace(d, "Tabata", 0.7, false);
                Assert(VisibleBounds(d, toggle) == start && (string)toggle.Content == "Пауза", "Pause moved the primary action");
                Click(toggle);
                Assert(VisibleBounds(d, toggle) == start && (string)toggle.Content == "Продолжить", "Resume moved the primary action");
                d.Width = d.MinWidth; d.Height = d.MinHeight; Drain();
                Now = Now.AddMinutes(2); Call(w, "TickTabata"); Drain();
                Picture(d, "ring-tabata-paused-narrow");
                CheckFace(d, "Tabata", 0.7, true);
                Assert(workout.Paused && exercise.Text == longName && exercise.TextWrapping != TextWrapping.NoWrap,
                    "Resize lost the exercise or advanced the paused timer");
                Click(options);
                Picture(d, "ring-tabata-editor-narrow");
                Tagged<TextBox>(d, "TabataRoundName3").Text = "Не менять на ходу";
                d.Width = 850; Drain(); Click(options);
                Assert(workout.Paused && exercise.Text == longName, "Draft leaked to paused phase");
                Click(toggle);
                Now = Now.AddSeconds(7); Call(w, "TickTabata"); Drain();
                Assert(workout.Running && current.Text == longName && Tagged<TextBlock>(d, "TabataStageCurrentCaption").Text == "Сейчас",
                    "Resume did not use the running snapshot");
                Picture(d, "ring-tabata-work");
            }
            finally { w.Close(); }
        });
        Case("WPF ring Pomodoro: running, paused 18:42, saved scale, active resume, fourth interval and long break", delegate
        {
            MainWindow w = Open(false);
            try
            {
                Call(w, "ShowPomodoroWindow"); Drain();
                Window d = Dialog(w);
                d.Width = 968; d.Height = 350; Drain();
                Button settings = Tagged<Button>(d, "PomodoroSettings"), toggle = Tagged<Button>(d, "PomodoroToggle");
                Rect slot = VisibleBounds(d, toggle);
                Click(toggle); Now = Now.AddSeconds(378); Call(w, "TickPomodoro"); Drain();
                Assert(VisibleBounds(d, toggle) == slot && (string)toggle.Content == "Пауза", "Running button shifted");
                Click(toggle);
                Assert(VisibleBounds(d, toggle) == slot && Tagged<TextBlock>(d, "PomodoroClock").Text == "18:42" &&
                    Tagged<TextBlock>(d, "PomodoroCount").Text == "Интервал 1 из 4" &&
                    Tagged<TextBlock>(d, "PomodoroDetail").Text == "Короткий перерыв" &&
                    Tagged<TextBlock>(d, "PomodoroDuration").Text == "05:00", "Paused phase, count or next phase wrong");
                Picture(d, "ring-pomodoro-paused");
                CheckFace(d, "Pomodoro", 1122.0 / 1500, false);
                d.Width = d.MinWidth; Drain();
                Click(settings);
                Picture(d, "ring-pomodoro-settings-narrow");
                Tagged<TextBox>(d, "PomodoroWork").Text = "50";
                Click(Tagged<Button>(d, "PomodoroSaveIntervals"));
                Click(settings);
                Now = Now.AddSeconds(9); Click(toggle);
                Assert((DateTime)Get(w, "_pomodoroDeadlineUtc") == Now.AddSeconds(1122), "Resume changed deadline");
                d.Height = d.MinHeight; Drain();
                Picture(d, "ring-pomodoro-running-narrow");
                CheckFace(d, "Pomodoro", 1122.0 / 1500, true);
                for (int i = 0; i < 3; i++)
                {
                    Now = (DateTime)Get(w, "_pomodoroDeadlineUtc"); Call(w, "TickPomodoro");
                    Click(toggle); Now = (DateTime)Get(w, "_pomodoroDeadlineUtc"); Call(w, "TickPomodoro"); Click(toggle);
                }
                Assert(Tagged<TextBlock>(d, "PomodoroCount").Text == "Интервал 4 из 4" &&
                    Tagged<TextBlock>(d, "PomodoroDetail").Text == "Длинный перерыв" &&
                    Tagged<TextBlock>(d, "PomodoroDuration").Text == "15:00", "Fourth focus did not preview long break");
                Now = (DateTime)Get(w, "_pomodoroDeadlineUtc"); Call(w, "TickPomodoro"); Drain();
                Assert(Tagged<TextBlock>(d, "PomodoroCount").Text == "Интервал 4 из 4" &&
                    Tagged<TextBlock>(d, "PomodoroDetail").Text == "Работа" &&
                    Tagged<TextBlock>(d, "PomodoroDuration").Text == "50:00", "Wrong long-break interval or next duration");
            }
            finally { w.Close(); }
        });
        Case("WPF rings English: 240 minutes, multi-cycle 60-character names, 150% minimum width", delegate
        {
            MainWindow w = Open(false, UiLanguage.English);
            try
            {
                Call(w, "ShowPomodoroWindow"); Drain();
                Window d = Dialog(w);
                d.Width = d.MinWidth * 1.5; d.Height = d.MinHeight * 1.5;
                ((FrameworkElement)d.Content).LayoutTransform = new ScaleTransform(1.5, 1.5); Drain();
                Live(w).PomodoroWorkMinutes = 240; Call(w, "RestartPomodoroCycle");
                Click(Tagged<Button>(d, "PomodoroToggle"));
                Assert(Tagged<TextBlock>(d, "PomodoroClock").Text == "240:00", "Maximum focus minutes lost");
                Picture(d, "ring-pomodoro-english-150");
                CheckFace(d, "Pomodoro", 1, true);
                Live(w).TabataSettings = new TabataIntervals(2, 1, 1, 32, 0, 60, new[] { new string('W', 60) });
                Call(w, "ShowTabataWindow"); Drain();
                Click(Tagged<Button>(d, "TabataReset"));
                Click(Tagged<Button>(d, "TabataToggle"));
                Now = Now.AddSeconds(3); Call(w, "TickTabata");
                Click(Tagged<Button>(d, "TabataToggle"));
                TextBlock exercise = Tagged<TextBlock>(d, "TabataStageNextTitle");
                Assert(Tagged<TextBlock>(d, "TabataCount").Text.Contains("Cycle 1 of 32") &&
                    Tagged<TextBlock>(d, "TabataStageNextCaption").Text == "Next" &&
                    exercise.TextWrapping != TextWrapping.NoWrap && exercise.Text == new string('W', 60) &&
                    Convert.ToString(exercise.ToolTip) == new string('W', 60),
                    "Long-name/cycle preview overflowed or lost full tooltip");
                Picture(d, "ring-tabata-english-150");
                CheckFace(d, "Tabata", 59.0 / 60, true);
            }
            finally { w.Close(); }
        });
    }

    public static Button WidgetAddButton;
    public static ContextMenu WidgetAddMenu;

    private static MainWindow OpenWidgetBoard(string language, bool seed)
    {
        if (seed) ConfigStore.Save(new AppConfig { InterfaceLanguage = language, GroupingEnabled = true, GroupLayoutMode = "canvas",
            ShowWeather = false, ShowNetwork = false, RdpKeepAwake = false, MinimizeToTray = false, BottomPanelOpacity = 70,
            ShowCountdownTimer = true, CountdownDurationSeconds = 61, ShowPomodoro = true, PomodoroWorkMinutes = 25,
            TabataSettings = new TabataIntervals(20, 10, 8, 1, 0, 60, new[] { "Планка", "Махи" }) });
        MainWindow w = Open(false, language, false);
        w.Width = 930; w.Height = 720; Drain();
        return w;
    }

    private static MenuItem WidgetMenuItem(ItemsControl parent, string title)
    {
        foreach (object child in parent.Items)
        {
            MenuItem item = child as MenuItem;
            if (item != null && Object.Equals(item.Header, title)) return item;
        }
        throw new Exception("Missing timer menu: " + title);
    }

    private static TimerWidgetCard TimerCard(PluginWidgetWorkspace ws, string id)
    {
        foreach (var group in ws.CanvasCards())
            foreach (TimerWidgetCard card in Controls<TimerWidgetCard>(group.Value))
                if (Object.Equals(card.Tag, "TimerWidget:" + id)) return card;
        throw new Exception("Missing timer card " + id);
    }

    private static Button CardCommand(TimerWidgetCard card, string command)
    {
        Button b = Controls<Button>(card).Find(x => Object.Equals(x.Tag, "TimerWidget:" + command));
        Assert(b != null, "Missing timer command " + command);
        return b;
    }

    private static string CardText(TimerWidgetCard card, string tag)
    {
        TextBlock text = Controls<TextBlock>(card).Find(x => Object.Equals(x.Tag, tag));
        Assert(text != null, "Missing timer text " + tag);
        return text.Text;
    }

    private static void CheckTimerCard(TimerWidgetCard card)
    {
        Assert(card.IsVisible && card.Opacity == 1 && card.ActualWidth > 65, "No usable timer placement: " + card.ActualWidth);
        foreach (Button b in Controls<Button>(card))
        {
            if (!b.IsVisible) continue;
            Rect bounds = b.TransformToAncestor(card).TransformBounds(new Rect(b.RenderSize));
            Assert(b.Focusable && b.IsEnabled && bounds.Left >= -0.5 && bounds.Top >= -0.5 &&
                bounds.Bottom <= card.ActualHeight + 0.5 && bounds.Right <= card.ActualWidth + 0.5,
                "Clipped timer command " + b.Tag + " " + bounds + " in " + card.RenderSize);
        }
    }

    private static void TestTimerWidgets()
    {
        Case("WPF timer widgets: opt-in Add menu, simultaneous clocks, shared window controls, removal and restart", delegate
        {
            MainWindow w = OpenWidgetBoard("ru", true);
            try
            {
                PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                Assert(!ws.HasWidgets && Load().WidgetGroups == null && Dialog(w) == null, "Timer widgets appeared automatically");
                foreach (string title in new[] { "Обычный таймер", "Помодоро", "Табата" })
                {
                    Click(WidgetAddButton);
                    MenuItem add = WidgetMenuItem(WidgetMenuItem(WidgetAddMenu, "Встроенный виджет"), title);
                    Assert(add.IsEnabled && !add.IsChecked && add.Icon is Image && ((Image)add.Icon).Source != null,
                        "Missing Add command or icon: " + title);
                    add.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    WidgetAddMenu.IsOpen = false; Drain();
                    Click(WidgetAddButton);
                    Assert(!add.IsEnabled && add.IsChecked, "Duplicate Add allowed: " + title);
                    WidgetAddMenu.IsOpen = false; Drain();
                }
                Assert(ws.CanvasCards().Count == 2 && Load().WidgetGroups.Count == 2 && !ws.AddCore("countdown"), "Bad timer placements");
                TimerWidgetCard countdown = TimerCard(ws, "countdown"), focus = TimerCard(ws, "pomodoro"), training = TimerCard(ws, "tabata");
                CheckTimerCard(countdown); CheckTimerCard(focus); CheckTimerCard(training);
                Button start = CardCommand(countdown, "toggle");
                Click(start); Click(CardCommand(focus, "toggle")); Click(CardCommand(training, "toggle"));
                Now = Now.AddSeconds(3); Call(w, "TickCountdown"); Call(w, "TickPomodoro"); Call(w, "TickTabata"); Drain();
                Assert(Dialog(w) == null && Engine(w).Running && (bool)Get(w, "_pomodoroRunning") &&
                    ((TabataTimerEngine)Get(w, "_tabataEngine")).Running && CardText(countdown, "TimerWidgetClock") == "00:00:58" &&
                    CardText(focus, "TimerWidgetClock") == "24:57" && CardText(training, "TimerWidgetClock") == "00:17" &&
                    CardText(training, "TimerWidgetStage").Contains("1/8") && CardCommand(countdown, "toggle") == start,
                    "Clocks diverged, opened an editor or replaced the focused command");
                Picture(ws.CanvasCards()[0].Value, "widget-timer-pair");
                Brush original = countdown.Background;
                ws.ApplyWorkspaceOpacity(100);
                Assert(countdown.Background != original && countdown.Opacity == 1 && start.Opacity == 1, "Timer did not inherit live panel opacity");
                ws.ApplyWorkspaceOpacity(70);
                Click(CardCommand(countdown, "open"));
                Window d = Dialog(w);
                Assert(d != null && ((TextBlock)Get(w, "_countdownClock")).Text == "00:00:58", "Wrong countdown in window");
                Click((Button)Get(w, "_countdownToggle"));
                Assert(Engine(w).Paused && System.Windows.Automation.AutomationProperties.GetName(start) == "Продолжить", "Window pause not projected");
                Click(start);
                Assert(Engine(w).Running && (string)((Button)Get(w, "_countdownToggle")).Content == "Пауза", "Card resume not projected");
                Click(CardCommand(focus, "open")); Click((Button)Get(w, "_pomodoroToggle"));
                Assert(Dialog(w) == d && (bool)Get(w, "_pomodoroPaused") &&
                    System.Windows.Automation.AutomationProperties.GetName(CardCommand(focus, "toggle")) == "Продолжить", "Pomodoro window and card diverged");
                Click(CardCommand(training, "open")); Click((Button)Get(w, "_tabataToggle"));
                Assert(Dialog(w) == d && ((TabataTimerEngine)Get(w, "_tabataEngine")).Paused, "Tabata did not share window");
                Click(CardCommand(training, "toggle")); d.Close(); Drain();
                Now = Now.AddSeconds(19); Call(w, "TickTabata"); Call(w, "TickCountdown"); Drain();
                Assert(Dialog(w) == null && CardText(training, "TimerWidgetStage").Contains("Отдых") &&
                    CardText(training, "TimerWidgetClock") == "00:08" && CardText(focus, "TimerWidgetClock") == "24:57",
                    "Closing window affected a timer");
                // Capture the child in its own coordinates; the second group's canvas offset
                // would move the entire group outside the image's absolute viewbox.
                CheckTimerCard(training);
                Picture(training, "widget-timer-tabata");
                Click(CardCommand(training, "reset"));
                Assert(!((TabataTimerEngine)Get(w, "_tabataEngine")).Active && Engine(w).Running &&
                    (bool)Get(w, "_pomodoroPaused"), "Reset crossed timers");
                ContentControl host = Controls<ContentControl>(ws.CanvasCards()[0].Value).Find(x => Object.ReferenceEquals(x.Content, countdown));
                Assert(host != null, "No countdown host");
                host.Visibility = Visibility.Collapsed; Drain();
                string old = CardText(countdown, "TimerWidgetClock");
                Now = Now.AddSeconds(2); Call(w, "TickCountdown"); Drain();
                Assert(CardText(countdown, "TimerWidgetClock") == old, "Updated hidden card");
                host.Visibility = Visibility.Visible; Drain();
                Assert(CardText(countdown, "TimerWidgetClock") == "00:00:37", "Hidden card failed to catch up");
                WidgetMenuItem(host.ContextMenu, "Убрать виджет").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
                Click(start);
                Assert(Engine(w).Running && !ws.Contains(CoreWidgetSource.Id, "countdown"), "Removed command controlled the timer");
                int sounds = Sounds;
                Now = Now.AddSeconds(37); Call(w, "TickCountdown"); Call(w, "TickCountdown"); Drain();
                Assert(Engine(w).Completed && Sounds == sounds + 1, "Countdown completion sound duplicated or lost");
                w.Close(); w = OpenWidgetBoard("ru", false);
                ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                Assert(!ws.Contains(CoreWidgetSource.Id, "countdown") && TimerCard(ws, "pomodoro").IsVisible &&
                    TimerCard(ws, "tabata").IsVisible && !(bool)Get(w, "_pomodoroPaused") && !Engine(w).Running &&
                    CardText(TimerCard(ws, "pomodoro"), "TimerWidgetClock") == "25:00", "Restart changed placements or resumed stale state");
            }
            finally { w.Close(); }
        });
        Case("WPF timer widgets: English narrow quarter, all four sizes, menu reset and disabled controls", delegate
        {
            MainWindow w = OpenWidgetBoard(UiLanguage.English, true);
            try
            {
                PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                Click(WidgetAddButton);
                MenuItem add = WidgetMenuItem(WidgetMenuItem(WidgetAddMenu, "Built-in widget"), "Pomodoro");
                add.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); WidgetAddMenu.IsOpen = false; Drain();
                foreach (string size in new[] { "full", "half-vertical", "half-horizontal", "quarter" })
                {
                    Assert(ws.Resize(CoreWidgetSource.Id, "pomodoro", size), "Cannot resize to " + size);
                    Drain();
                    CheckTimerCard(TimerCard(ws, "pomodoro"));
                }
                TimerWidgetCard card = TimerCard(ws, "pomodoro");
                card.MaxWidth = 122; Drain();
                Button toggle = CardCommand(card, "toggle");
                Click(toggle); Click(toggle);
                Assert(System.Windows.Automation.AutomationProperties.GetName(toggle) == "Resume" &&
                    !CardCommand(card, "reset").IsVisible && CardText(card, "TimerWidgetStage").Contains("Work"),
                    "Compact actions did not adapt");
                CheckTimerCard(card);
                Picture(ws.CanvasCards()[0].Value, "widget-timer-english-quarter");
                ContentControl host = Controls<ContentControl>(ws.CanvasCards()[0].Value).Find(x => Object.ReferenceEquals(x.Content, card));
                WidgetMenuItem(host.ContextMenu, "Reset").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
                Assert(!(bool)Get(w, "_pomodoroPaused") && !(bool)Get(w, "_pomodoroRunning"), "Menu reset failed");
                Live(w).ShowPomodoro = false; Call(w, "UpdatePomodoroUi"); Drain();
                Assert(System.Windows.Automation.AutomationProperties.GetName(toggle) == "Settings" &&
                    !CardCommand(card, "reset").IsEnabled && CardText(card, "TimerWidgetStage") == "Timer disabled",
                    "Disabled feature silently enabled");
            }
            finally { w.Close(); }
        });
    }

    public static void Run()
    {
        Assert(ConfigStore.DirectoryPath == Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"), "Isolation failed");
        Application app = new Application(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown; FluentUi.Install(app);
        foreach (int duration in new int[] { 1, 60, 3600, 86399 }) { int value = duration; Case("engine duration and completion " + value, delegate {
            CountdownTimerEngine e = new CountdownTimerEngine(value); e.Start(Now); Assert(e.Running && e.RemainingAt(Now).TotalSeconds == value, "Start failed");
            Assert(!e.Advance(Now.AddSeconds(value).AddTicks(-1)), "Completed before deadline"); Assert(e.Advance(Now.AddSeconds(value)) && e.Completed && !e.Running && e.RemainingAt(Now.AddDays(1)) == TimeSpan.Zero, "Completion failed"); Assert(!e.Advance(Now.AddDays(1)), "Duplicate completion");
            e.Start(Now.AddDays(1)); Assert(e.Running && !e.Completed && e.RemainingAt(Now.AddDays(1)).TotalSeconds == value, "Restart after completion failed");
        }); }
        foreach (int duration in new int[] { -1, 0, 86400, Int32.MaxValue }) { int value = duration; Case("engine rejects invalid duration " + value, delegate {
            bool rejected = false; try { new CountdownTimerEngine(value); } catch (ArgumentOutOfRangeException) { rejected = true; } Assert(rejected, "Invalid duration accepted");
        }); }
        Case("no accumulated drift after irregular dispatcher delays", delegate {
            CountdownTimerEngine e = new CountdownTimerEngine(3600); e.Start(Now);
            foreach (double seconds in new double[] { 0.25, 1.8, 40, 121.31, 3599.9 }) { Assert(!e.Advance(Now.AddSeconds(seconds)), "Early completion"); Assert(Math.Abs(e.RemainingAt(Now.AddSeconds(seconds)).TotalSeconds - (3600 - seconds)) < 0.001, "Accumulated tick drift"); }
            Assert(e.Advance(Now.AddHours(2)), "Delayed UI did not complete");
        });
        Case("pause and resume retain fractional time", delegate {
            CountdownTimerEngine e = new CountdownTimerEngine(30); e.Start(Now); e.Pause(Now.AddMilliseconds(1250)); Assert(e.Paused && !e.Running && e.RemainingAt(Now.AddDays(1)).TotalSeconds == 28.75, "Pause did not freeze time");
            e.Start(Now.AddDays(1)); Assert(!e.Paused && e.Running && !e.Advance(Now.AddDays(1).AddSeconds(28)), "Resume changed remaining time"); Assert(e.Advance(Now.AddDays(1).AddMilliseconds(28750)), "Resume deadline wrong");
        });
        Case("running start is idempotent, reset cancels pending completion", delegate {
            CountdownTimerEngine e = new CountdownTimerEngine(10); e.Start(Now); e.Start(Now.AddSeconds(8)); Assert(e.RemainingAt(Now.AddSeconds(8)).TotalSeconds == 2, "Second start extended deadline");
            e.Reset(20); Assert(!e.Running && !e.Paused && !e.Completed && e.RemainingAt(Now).TotalSeconds == 20 && !e.Advance(Now.AddDays(1)), "Reset did not cancel old deadline");
        });
        foreach (string input in new string[] { "0|0|0", "24|0|0", "0|60|0", "0|0|60", "-1|0|1", "x|0|1", "|0|1", "0|0|1.5" }) { string invalid = input; Case("UI invalid input preserved " + invalid, delegate {
            MainWindow w = Open(false); try { Show(w); string[] fields = invalid.Split('|'); Fill(w, fields[0], fields[1], fields[2]); int warnings = Warnings; Click(ButtonNamed(Dialog(w), "Старт")); Assert(Warnings == warnings + 1 && !Engine(w).Running && UnchangedTimerPart(((TextBox)Get(w, "_countdownHours")).Text, fields[0], 23) && UnchangedTimerPart(((TextBox)Get(w, "_countdownMinutes")).Text, fields[1], 59) && UnchangedTimerPart(((TextBox)Get(w, "_countdownSeconds")).Text, fields[2], 59), "Invalid input started/was lost"); } finally { w.Close(); }
        }); }
        Case("UI start, pause, continue, reset and locked duration fields", delegate {
            MainWindow w = Open(false); try { Show(w); Fill(w, "1", "2", "3"); Click(ButtonNamed(Dialog(w), "Старт")); Assert(Engine(w).DurationSeconds == 3723 && Load().CountdownDurationSeconds == 3723, "Hours/minutes/seconds or persistence incorrect");
                foreach (TextBox box in new TextBox[] { (TextBox)Get(w, "_countdownHours"), (TextBox)Get(w, "_countdownMinutes"), (TextBox)Get(w, "_countdownSeconds") }) Assert(!box.IsEnabled, "Can edit running duration");
                Now = Now.AddSeconds(2.5); Click(ButtonNamed(Dialog(w), "Пауза")); Assert(Engine(w).Paused && !((TextBox)Get(w, "_countdownHours")).IsEnabled && !((TextBox)Get(w, "_countdownMinutes")).IsEnabled && !((TextBox)Get(w, "_countdownSeconds")).IsEnabled, "Pause failed or allows duration edits"); double frozen = Engine(w).RemainingAt(Now).TotalSeconds; Now = Now.AddHours(1); Call(w, "TickCountdown"); Assert(Engine(w).RemainingAt(Now).TotalSeconds == frozen, "Paused timer advanced");
                Click(ButtonNamed(Dialog(w), "Продолжить")); Assert(Engine(w).Running, "Continue failed"); Click(ButtonNamed(Dialog(w), "Сброс")); Assert(!Engine(w).Running && !Engine(w).Paused && ((TextBox)Get(w, "_countdownHours")).IsEnabled && ((TextBlock)Get(w, "_countdownClock")).Text == "01:02:03", "Reset failed");
            } finally { w.Close(); }
        });
        foreach (bool viaButton in new bool[] { false, true }) { bool button = viaButton; Case("single completion after blocked UI, via button=" + button, delegate {
            MainWindow w = Open(false); try { Show(w); Fill(w, "0", "0", "1"); Click(ButtonNamed(Dialog(w), "Старт")); int sounds = Sounds, balloons = Balloons; Now = Now.AddSeconds(20);
                if (button) Click(ButtonNamed(Dialog(w), "Пауза")); else Call(w, "TickCountdown");
                Call(w, "TickCountdown"); Call(w, "TickCountdown"); Assert(Engine(w).Completed && Sounds == sounds + 1 && Balloons == balloons + 1 && ((TextBlock)Get(w, "_countdownStage")).Text == "Время вышло", "Completion duplicated/missing");
                Click(ButtonNamed(Dialog(w), "Старт")); Assert(Engine(w).Running && !Engine(w).Completed, "Restart failed");
            } finally { w.Close(); }
        }); }
        foreach (bool master in new bool[] { false, true }) foreach (bool countdown in new bool[] { false, true }) { bool m = master, c = countdown; Case("countdown audio master=" + m + " module=" + c, delegate {
            MainWindow w = Open(false); try { Live(w).SoundsEnabled = m; Live(w).CountdownSoundEnabled = c; Show(w); Fill(w, "0", "0", "1"); Click(ButtonNamed(Dialog(w), "Старт")); int sounds = Sounds, balloons = Balloons; Now = Now.AddSeconds(2); Call(w, "TickCountdown"); Assert(Sounds - sounds == (m && c ? 1 : 0) && Balloons == balloons + 1 && ((TextBlock)Get(w, "_countdownClock")).Text == "00:00:00", "Audio gating or visual notification failed"); } finally { w.Close(); }
        }); }
        Case("maximum UI duration and reopen do not duplicate window or dispatcher", delegate {
            MainWindow w = Open(false); DispatcherTimer timer = null; try { timer = (DispatcherTimer)Get(w, "_countdownTimer"); Show(w); Window original = Dialog(w); Show(w); Assert(Object.ReferenceEquals(original, Dialog(w)), "Duplicate timer window");
                Fill(w, "23", "59", "59"); Click(ButtonNamed(Dialog(w), "Старт")); Assert(Engine(w).DurationSeconds == 86399, "Maximum rejected"); original.Close(); Now = Now.AddSeconds(3); Show(w); Assert(Engine(w).Running && ((TextBlock)Get(w, "_countdownClock")).Text == "23:59:56" && Object.ReferenceEquals(timer, Get(w, "_countdownTimer")), "Reopening stopped timer or created dispatcher");
                MainWindow reopened; w.Close(); Assert(!timer.IsEnabled, "Dispatcher survived owner close"); reopened = new MainWindow(); try { Assert(((CountdownTimerEngine)Get(reopened, "_countdownEngine")).DurationSeconds == 86399 && !Engine(reopened).Running, "Duration not restored or runtime resumed unexpectedly"); } finally { reopened.Close(); }
            } finally { w.Close(); }
        });
        Case("hidden tray countdown completes independently of Pomodoro", delegate {
            MainWindow w = Open(true); try { Assert(!w.IsVisible, "Fixture is not hidden"); Engine(w).Reset(10); Engine(w).Start(Now); Set(w, "_pomodoroRunning", true); Set(w, "_pomodoroRemaining", TimeSpan.FromMinutes(17)); Set(w, "_pomodoroDeadlineUtc", Now.AddHours(1)); int phase = (int)Get(w, "_pomodoroPhase"); Now = Now.AddSeconds(11); Call(w, "TickCountdown");
                Assert(Engine(w).Completed && (bool)Get(w, "_pomodoroRunning") && (int)Get(w, "_pomodoroPhase") == phase && (TimeSpan)Get(w, "_pomodoroRemaining") == TimeSpan.FromMinutes(17), "Timer stopped in tray or changed Pomodoro");
                Call(w, "ShowPanel"); Show(w); Assert(((TextBlock)Get(w, "_countdownStage")).Text == "Время вышло", "Completion lost after opening from tray");
            } finally { w.Close(); }
        });
        Case("real UTC and dispatcher finish once after an actual UI-thread stall", delegate {
            RealTime = true; MainWindow w = null;
            try { w = Open(false); Show(w); Fill(w, "0", "0", "1"); Click(ButtonNamed(Dialog(w), "Старт")); int sounds = Sounds, balloons = Balloons;
                Thread.Sleep(1200); Drain(); Stopwatch watch = Stopwatch.StartNew();
                while (Engine(w).Running && watch.ElapsedMilliseconds < 2500) { Drain(); Thread.Sleep(15); }
                Assert(Engine(w).Completed && Sounds == sounds + 1 && Balloons == balloons + 1 && ((TextBlock)Get(w, "_countdownClock")).Text == "00:00:00", "Real dispatcher/UTC completion failed");
                Thread.Sleep(350); Drain(); Assert(Sounds == sounds + 1 && Balloons == balloons + 1, "Real dispatcher repeated completion"); Picture(Dialog(w), "countdown-completed");
            } finally { if (w != null) w.Close(); RealTime = false; }
        });
        Case("Pomodoro completion leaves running countdown unchanged", delegate {
            MainWindow w = Open(false); try { Show(w); Fill(w, "0", "1", "0"); Click(ButtonNamed(Dialog(w), "Старт")); CountdownTimerEngine engine = Engine(w);
                Set(w, "_pomodoroRunning", true); Set(w, "_pomodoroDeadlineUtc", Now.AddSeconds(-1)); Call(w, "TickPomodoro");
                Assert(Object.ReferenceEquals(engine, Engine(w)) && engine.Running && engine.RemainingAt(Now).TotalSeconds == 60, "Pomodoro completion changed countdown");
            } finally { w.Close(); }
        });
        Case("disable, reenable, cancel and settings sound toggle", delegate {
            MainWindow w = Open(false); try { Show(w); Fill(w, "0", "1", "0"); Click(ButtonNamed(Dialog(w), "Старт")); DispatcherTimer old = (DispatcherTimer)Get(w, "_countdownTimer");
                EditSettings(w, false, delegate(Window d) { Check(d, "Показывать обычный таймер").IsChecked = false; }); Assert(Engine(w).Running && old.IsEnabled, "Cancel disabled timer");
                EditSettings(w, true, delegate(Window d) { Check(d, "Показывать обычный таймер").IsChecked = false; }); Assert(!old.IsEnabled && Get(w, "_countdownTimer") == null && Dialog(w) != null &&
                    ((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_pomodoroTab") &&
                    ((TabItem)Get(w, "_countdownTab")).Visibility == Visibility.Collapsed && !Engine(w).Running && ((FrameworkElement)Get(w, "_countdownChip")).Visibility == Visibility.Collapsed, "Disable did not stop/close/hide module");
                EditSettings(w, true, delegate(Window d) { Check(d, "Показывать обычный таймер").IsChecked = true; Check(d, "Звук завершения обычного таймера").IsChecked = false; });
                DispatcherTimer current = (DispatcherTimer)Get(w, "_countdownTimer"); Assert(current != null && current.IsEnabled && !Object.ReferenceEquals(current, old) && Load().CountdownSoundEnabled == false, "Reenable/sound save failed");
                EditSettings(w, true, delegate(Window d) {}); Assert(Object.ReferenceEquals(current, Get(w, "_countdownTimer")), "Unrelated settings created another dispatcher");
            } finally { w.Close(); }
        });
        Case("failed settings save does not disable live countdown", delegate {
            MainWindow w = Open(false); try { Show(w); Fill(w, "0", "1", "0"); Click(ButtonNamed(Dialog(w), "Старт")); DispatcherTimer timer = (DispatcherTimer)Get(w, "_countdownTimer"); int errors = Errors;
                using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read)) EditSettings(w, true, delegate(Window d) { Check(d, "Показывать обычный таймер").IsChecked = false; Check(d, "Звук завершения обычного таймера").IsChecked = false; });
                Assert(Errors == errors + 1 && Engine(w).Running && timer.IsEnabled && Live(w).ShowCountdownTimer == true && Live(w).CountdownSoundEnabled == true, "Failed save applied module settings");
            } finally { w.Close(); }
        });
        Case("2.8.0 JSON defaults, unchanged source and ZIP roundtrip", delegate {
            Directory.CreateDirectory(ConfigStore.DirectoryPath); string old = "{\"version\":5,\"items\":[],\"groups\":[],\"soundsEnabled\":false}"; File.WriteAllText(ConfigStore.FilePath, old);
            AppConfig c = Load(); Assert(c.ShowCountdownTimer == true && c.CountdownSoundEnabled == true && c.CountdownDurationSeconds == 300 && c.SoundsEnabled == false && File.ReadAllText(ConfigStore.FilePath) == old, "Old config defaults/read-only load failed");
            c.ShowCountdownTimer = false; c.CountdownSoundEnabled = false; c.CountdownDurationSeconds = 86399; ConfigStore.Save(c); c = Load(); Assert(c.ShowCountdownTimer == false && c.CountdownSoundEnabled == false && c.CountdownDurationSeconds == 86399 && c.Version == 5, "New config roundtrip failed");
            string zip = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "countdown.zip"); BackupStore.ExportAll(zip, c, new ReminderDocument()); ConfigStore.Save(new AppConfig()); BackupStore.RestoreAll(zip); c = Load(); Assert(c.ShowCountdownTimer == false && c.CountdownSoundEnabled == false && c.CountdownDurationSeconds == 86399, "ZIP lost countdown settings");
        });
        Case("duration picker paste, presets and stepper keep draft separate from running timer", delegate {
            MainWindow w = Open(false); try {
                Show(w); Window d = Dialog(w);
                Button quick = Controls<Button>(d).Find(x => Object.Equals(x.Tag, "CountdownPreset600"));
                Assert(quick != null, "Missing quick duration");
                Click(quick);
                Assert(((TextBox)Get(w, "_countdownHours")).Text == "00" &&
                    ((TextBox)Get(w, "_countdownMinutes")).Text == "10" &&
                    ((TextBox)Get(w, "_countdownSeconds")).Text == "00" && !Engine(w).Running &&
                    Engine(w).DurationSeconds == 300, "Preset started timer or changed saved duration");
                Button up = Controls<Button>(d).Find(x => Object.Equals(x.Tag, "CountdownPartUp"));
                Button down = Controls<Button>(d).Find(x => Object.Equals(x.Tag, "CountdownPartDown"));
                Assert(up != null && down != null, "Missing countdown stepper pair");
                Assert(up.Content is System.Windows.Shapes.Path && down.Content is System.Windows.Shapes.Path, "Countdown stepper glyph is not vector art");
                Assert(up.Focusable == false && up.MinHeight >= 16 && up.Width >= 20 && up.Cursor == System.Windows.Input.Cursors.Hand &&
                    !String.IsNullOrEmpty(up.ToolTip as string) && !String.IsNullOrEmpty(down.ToolTip as string), "Countdown stepper affordance regressed");
                Brush idleBorder = up.BorderBrush;
                Click(up);
                Assert(((TextBox)Get(w, "_countdownSeconds")).Text == "01", "Countdown stepper did not step the active part");
                Assert(!Object.ReferenceEquals(idleBorder, up.BorderBrush), "Focused part did not mark the countdown stepper pair");
                Click(down);
                Assert(((TextBox)Get(w, "_countdownSeconds")).Text == "00", "Countdown stepper did not step down");
                quick.Focus(); Drain();
                Assert(Object.ReferenceEquals(idleBorder, up.BorderBrush), "Countdown stepper kept focus marking after blur");
                Assert((bool)Call(w, "TryPasteCountdownDuration", "01:02:03"), "Full paste rejected");
                Assert(!(bool)Call(w, "TryPasteCountdownDuration", "99:02:03") &&
                    !(bool)Call(w, "TryPasteCountdownDuration", "00:00:00") &&
                    ((TextBox)Get(w, "_countdownHours")).Text == "01" &&
                    ((TextBox)Get(w, "_countdownSeconds")).Text == "03", "Invalid paste replaced draft");
                Click(ButtonNamed(d, "Старт"));
                Assert(Engine(w).DurationSeconds == 3723 && !quick.IsEnabled &&
                    !(bool)Call(w, "TryPasteCountdownDuration", "00:00:10"), "Running duration was editable");
                Click(ButtonNamed(d, "Сброс"));
                Assert(quick.IsEnabled, "Presets not restored after reset");
            } finally { w.Close(); }
        });
        Case("one timer window, independent tabs and drafts", delegate {
            MainWindow w = Open(false); try {
                Show(w);
                Window dialog = Dialog(w);
                TabControl tabs = (TabControl)Get(w, "_timerTabs");
                Assert(tabs.Items.Count == 3 && tabs.Items[0] == Get(w, "_countdownTab") &&
                    tabs.Items[1] == Get(w, "_pomodoroTab") && tabs.Items[2] == Get(w, "_tabataTab") &&
                    tabs.SelectedItem == Get(w, "_countdownTab"), "Shared timer tabs are missing or out of order");
                Fill(w, "00", "02", "30");
                Call(w, "ShowPomodoroWindow"); Drain();
                Assert(Object.ReferenceEquals(dialog, Dialog(w)) && tabs.SelectedItem == Get(w, "_pomodoroTab"),
                    "Pomodoro opened another window");
                Click(Tagged<Button>(dialog, "PomodoroSettings"));
                TextBox work = Controls<TextBox>(dialog).Find(x => Object.Equals(x.Tag, "PomodoroWork"));
                work.Text = "42";
                Call(w, "TogglePomodoro");
                DateTime deadline = (DateTime)Get(w, "_pomodoroDeadlineUtc");
                tabs.SelectedItem = Get(w, "_countdownTab"); Drain();
                Assert(((TextBox)Get(w, "_countdownMinutes")).Text == "02" &&
                    ((TextBox)Get(w, "_countdownSeconds")).Text == "30", "Switching lost countdown draft");
                Click(ButtonNamed(dialog, "Старт"));
                Assert(Engine(w).Running && Engine(w).DurationSeconds == 150 &&
                    (bool)Get(w, "_pomodoroRunning"), "Timers did not run independently");
                tabs.SelectedItem = Get(w, "_pomodoroTab"); Drain();
                Assert(work.Text == "42" && (DateTime)Get(w, "_pomodoroDeadlineUtc") == deadline,
                    "Switching lost Pomodoro draft or deadline");
                dialog.Close();
                Assert(Dialog(w) == null && Engine(w).Running && (bool)Get(w, "_pomodoroRunning"),
                    "Closing shared window stopped an engine");
                Call(w, "ShowPomodoroWindow"); Drain();
                Assert(Dialog(w) != null && ((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_pomodoroTab") &&
                    Engine(w).Running && (DateTime)Get(w, "_pomodoroDeadlineUtc") == deadline,
                    "Reopening lost engine state or selected tab");
            } finally { w.Close(); }
        });
        Case("Pomodoro presets and numeric stepper do not reset current phase", delegate {
            MainWindow w = Open(false); try {
                Call(w, "ShowPomodoroWindow"); Drain();
                Window d = (Window)Get(w, "_timersWindow");
                Click(Tagged<Button>(d, "PomodoroSettings"));
                TextBox work = Controls<TextBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroWork"));
                TextBox shortBreak = Controls<TextBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroShort"));
                TextBox longBreak = Controls<TextBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroLong"));
                Assert(work != null && shortBreak != null && longBreak != null, "Missing Pomodoro numeric controls");
                Call(w, "TogglePomodoro");
                DateTime deadline = (DateTime)Get(w, "_pomodoroDeadlineUtc");
                Click(Controls<Button>(d).Find(x => Object.Equals(x.Tag, "PomodoroPreset50")));
                Assert(work.Text == "50" && shortBreak.Text == "10" && longBreak.Text == "30" &&
                    Live(w).PomodoroWorkMinutes == 25, "Preset mutated saved intervals");
                Click(Controls<Button>(d).Find(x => Object.Equals(x.Tag, "PomodoroWorkUp")));
                Assert(work.Text == "51", "Stepper did not increment");
                Click(ButtonNamed(d, "Сохранить интервалы"));
                Assert(Live(w).PomodoroWorkMinutes == 51 && Live(w).PomodoroShortMinutes == 10 &&
                    Live(w).PomodoroLongMinutes == 30 && (bool)Get(w, "_pomodoroRunning") &&
                    (DateTime)Get(w, "_pomodoroDeadlineUtc") == deadline, "Save interrupted current phase");
            } finally { w.Close(); }
        });
        Case("Pomodoro intervals card separates settings with aligned styled steppers", delegate {
            MainWindow w = Open(false); try {
                Call(w, "ShowPomodoroWindow"); Drain();
                Window d = (Window)Get(w, "_timersWindow");
                Click(Tagged<Button>(d, "PomodoroSettings"));
                Border card = Controls<Border>(d).Find(x => Object.Equals(x.Tag, "PomodoroIntervalsCard"));
                Assert(card != null, "Intervals card missing");
                TextBox work = Controls<TextBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroWork"));
                TextBox shortBreak = Controls<TextBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroShort"));
                TextBox longBreak = Controls<TextBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroLong"));
                Assert(work != null && shortBreak != null && longBreak != null, "Interval fields missing");
                Rect workRect = work.TransformToAncestor(d).TransformBounds(new Rect(work.RenderSize));
                Rect shortRect = shortBreak.TransformToAncestor(d).TransformBounds(new Rect(shortBreak.RenderSize));
                Rect longRect = longBreak.TransformToAncestor(d).TransformBounds(new Rect(longBreak.RenderSize));
                Assert(Math.Abs(workRect.Top - shortRect.Top) < 0.5 && Math.Abs(workRect.Top - longRect.Top) < 0.5, "Interval fields not aligned");
                Assert(Math.Abs(workRect.Height - shortRect.Height) < 0.5 && Math.Abs(workRect.Width - shortRect.Width) < 0.5, "Interval field sizes differ");
                Assert(shortRect.Left - workRect.Right >= 8 && longRect.Left - shortRect.Right >= 8, "Interval columns too tight");
                Button up = Controls<Button>(d).Find(x => Object.Equals(x.Tag, "PomodoroWorkUp"));
                Button down = Controls<Button>(d).Find(x => Object.Equals(x.Tag, "PomodoroWorkDown"));
                Assert(up != null && down != null, "Pomodoro stepper pair missing");
                Assert(up.Content is System.Windows.Shapes.Path && down.Content is System.Windows.Shapes.Path, "Pomodoro stepper glyph is not vector art");
                Assert(up.Focusable == false && up.MinHeight >= 16 && up.Width >= 20 && up.Cursor == System.Windows.Input.Cursors.Hand &&
                    !String.IsNullOrEmpty(up.ToolTip as string) && !String.IsNullOrEmpty(down.ToolTip as string), "Pomodoro stepper affordance regressed");
                TextBlock caption = null;
                foreach (TextBlock t in Controls<TextBlock>(d)) if (t.Text == "Работа") caption = t;
                Assert(caption != null, "Work caption missing");
                Rect captionRect = caption.TransformToAncestor(d).TransformBounds(new Rect(caption.RenderSize));
                Assert(workRect.Top - captionRect.Bottom >= 4, "Caption gap too small: " + (workRect.Top - captionRect.Bottom));
                Button start = ButtonNamed(d, "Старт");
                Rect startRect = start.TransformToAncestor(d).TransformBounds(new Rect(start.RenderSize));
                Rect cardRect = card.TransformToAncestor(d).TransformBounds(new Rect(card.RenderSize));
                Assert(cardRect.Top > startRect.Bottom, "Intervals card overlaps phase controls");
                Brush idle = up.BorderBrush;
                Click(up);
                Assert(work.Text == "26", "Pomodoro stepper did not increment");
                Assert(!Object.ReferenceEquals(idle, up.BorderBrush), "Focused interval field did not mark its stepper");
                Tagged<Button>(d, "PomodoroReset").Focus(); Drain();
                Assert(Object.ReferenceEquals(idle, up.BorderBrush), "Pomodoro stepper kept focus marking after blur");
            } finally { w.Close(); }
        });
        Case("Pomodoro reset phase, skip and restart cycle have distinct semantics", delegate {
            MainWindow w = Open(false); try {
                Call(w, "ShowPomodoroWindow"); Drain();
                Window d = (Window)Get(w, "_timersWindow");
                Click(Tagged<Button>(d, "PomodoroSettings"));
                Live(w).PomodoroWorkMinutes = 1;
                Call(w, "RestartPomodoroCycle");
                Assert((TimeSpan)Get(w, "_pomodoroRemaining") == TimeSpan.FromMinutes(1), "Initial work duration");
                Click(ButtonNamed(d, "Старт")); Now = Now.AddMinutes(1); Call(w, "TickPomodoro");
                Assert((int)Get(w, "_pomodoroPhase") == 1 && (int)Get(w, "_completedPomodoros") == 1 &&
                    !(bool)Get(w, "_pomodoroRunning") && !(bool)Get(w, "_pomodoroPaused"), "Completed work not advanced");
                TextBox work = Controls<TextBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroWork"));
                work.Text = "25"; Click(ButtonNamed(d, "Сохранить интервалы"));
                Click(Tagged<Button>(d, "PomodoroReset"));
                Assert((int)Get(w, "_pomodoroPhase") == 1 && (int)Get(w, "_completedPomodoros") == 1 &&
                    (TimeSpan)Get(w, "_pomodoroRemaining") == TimeSpan.FromMinutes(5), "Reset changed phase or count");
                Click(ButtonNamed(d, "Начать заново"));
                Assert((int)Get(w, "_pomodoroPhase") == 0 && (int)Get(w, "_completedPomodoros") == 0 &&
                    (TimeSpan)Get(w, "_pomodoroRemaining") == TimeSpan.FromMinutes(25) &&
                    !(bool)Get(w, "_pomodoroRunning") && !(bool)Get(w, "_pomodoroPaused"), "Restart did not restore fresh work");
                Click(ButtonNamed(d, "Следующий этап"));
                Assert((int)Get(w, "_pomodoroPhase") == 1 && (int)Get(w, "_completedPomodoros") == 0, "Skipped work counted");
                Click(ButtonNamed(d, "Следующий этап"));
                Assert((int)Get(w, "_pomodoroPhase") == 0, "Skipped break did not return to work");
            } finally { w.Close(); }
        });
        Case("Pomodoro save applies ready duration immediately but preserves paused remainder", delegate {
            MainWindow w = Open(false); try {
                Call(w, "ShowPomodoroWindow"); Drain();
                Window d = (Window)Get(w, "_timersWindow");
                Click(Tagged<Button>(d, "PomodoroSettings"));
                TextBox work = Controls<TextBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroWork"));
                work.Text = "1"; Click(ButtonNamed(d, "Сохранить интервалы"));
                Assert((TimeSpan)Get(w, "_pomodoroRemaining") == TimeSpan.FromMinutes(1), "Ready duration not updated");
                Click(ButtonNamed(d, "Старт")); Now = Now.AddSeconds(10); Click(ButtonNamed(d, "Пауза"));
                Assert((bool)Get(w, "_pomodoroPaused") && (TimeSpan)Get(w, "_pomodoroRemaining") == TimeSpan.FromSeconds(50), "Pause failed");
                work.Text = "25"; Click(ButtonNamed(d, "Сохранить интервалы"));
                Assert((TimeSpan)Get(w, "_pomodoroRemaining") == TimeSpan.FromSeconds(50) && (bool)Get(w, "_pomodoroPaused"), "Save changed paused remainder");
                Click(ButtonNamed(d, "Продолжить"));
                Assert((DateTime)Get(w, "_pomodoroDeadlineUtc") == Now.AddSeconds(50), "Resume did not retain pause");
                Click(Tagged<Button>(d, "PomodoroReset"));
                Assert((TimeSpan)Get(w, "_pomodoroRemaining") == TimeSpan.FromMinutes(25) &&
                    !(bool)Get(w, "_pomodoroPaused") && !(bool)Get(w, "_pomodoroRunning"), "Reset did not apply new duration");
            } finally { w.Close(); }
        });
        foreach (bool minimum in new bool[] { false, true }) foreach (double scale in new double[] { 1, 1.25, 1.5 }) { bool min = minimum; double s = scale; Case("real WPF layout scale=" + s + " minimum=" + min, delegate {
            MainWindow w = Open(false); try { Show(w); Window d = Dialog(w); d.Width = (min ? d.MinWidth : d.Width) * s; d.Height = (min ? d.MinHeight : d.Height) * s; ((FrameworkElement)d.Content).LayoutTransform = new ScaleTransform(s, s); Drain();
                Picture(d, "countdown-" + s.ToString(System.Globalization.CultureInfo.InvariantCulture) + (min ? "-min" : ""));
                Image icon = Tagged<Image>(d, "CountdownIcon");
                BitmapSource source = icon.Source as BitmapSource;
                Assert(source != null && source.IsFrozen && source.PixelWidth == 128 && source.PixelHeight == 128 &&
                    icon.IsVisible && icon.ActualWidth > 0 && icon.ActualHeight > 0 && !icon.IsHitTestVisible, "Countdown icon not rendered");
                InsideClient(icon, d);
                foreach (TextBox box in Controls<TextBox>(d)) InsideClient(box, d);
                TextBlock hint = Controls<TextBlock>(d)[Controls<TextBlock>(d).Count - 1]; Rect h = hint.TransformToAncestor(d).TransformBounds(new Rect(hint.RenderSize));
                Assert(h.Bottom <= d.RenderSize.Height - 10, "Sound hint clipped: " + h + " in " + d.RenderSize); InsideClient(hint, d);
                foreach (Button b in Controls<Button>(d)) { Rect r = b.TransformToAncestor(d).TransformBounds(new Rect(b.RenderSize)); Assert(b.IsVisible && r.Bottom <= d.RenderSize.Height - 10, "Buttons clipped"); }
                Call(w, "ShowPomodoroWindow"); Drain();
                Assert(Object.ReferenceEquals(d, Dialog(w)), "Layout switched to another window");
                Click(Tagged<Button>(d, "PomodoroSettings"));
                Assert(!Controls<Image>(d).Exists(i => Object.Equals(i.Tag, "CountdownIcon")), "Countdown icon on Pomodoro");
                Picture(d, "pomodoro-" + s.ToString(System.Globalization.CultureInfo.InvariantCulture) + (min ? "-min" : ""));
                foreach (TextBox box in Controls<TextBox>(d)) { Assert(box.IsVisible, "Pomodoro input hidden"); InsideClient(box, d); }
                foreach (Button button in Controls<Button>(d)) { Assert(button.IsVisible, "Pomodoro action hidden"); InsideClient(button, d); }
                Border card = Controls<Border>(d).Find(x => Object.Equals(x.Tag, "PomodoroIntervalsCard"));
                Assert(card != null && card.IsVisible, "Intervals card missing in layout");
                Rect cr = card.TransformToAncestor(d).TransformBounds(new Rect(card.RenderSize));
                Assert(cr.Bottom <= d.RenderSize.Height - 10, "Intervals card clipped: " + cr + " in " + d.RenderSize);
                InsideClient(card, d);
            } finally { w.Close(); }
        }); }
        TestTabata();
        TestTabataNames();
        TestTabataEditor();
        TestTimerTabOrder();
        TestTimerFaces();
        TestTabataStageCards();
        TestTimerWidgets();
        Console.WriteLine("Timer scenarios passed=" + passed + "; failed=" + failed); app.Shutdown(); if (failed != 0) throw new Exception("Timer failures: " + failed);
    }
}
'@
    $sources += [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'TabataStageCardsProbe.cs'))
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateInMemory = $true
    foreach ($asset in @('Countdown','Tabata','Pomodoro')) {
        $options.CompilerOptions += ' /resource:"' + (Join-Path $root "Assets\$asset.png") + '",AppShelf.' + $asset + '.png'
    }
    $options.TreatWarningsAsErrors = $true
    $framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','System.Xml.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')) { [void]$options.ReferencedAssemblies.Add((Join-Path $framework $ref)) }
    $result = $provider.CompileAssemblyFromSource($options, [string[]]$sources)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    $result.CompiledAssembly.GetType('CountdownTests').GetMethod('Run').Invoke($null, @())
    if ($env:GITHUB_ACTIONS -eq 'true' -and $env:APPSHELF_TABATA_STAGE_RENDERS) {
        [void][IO.Directory]::CreateDirectory($env:APPSHELF_TABATA_STAGE_RENDERS)
        # Never copy a desktop, the synthetic profile, or other files from this temp directory.
        Get-ChildItem -LiteralPath $temp -File -Filter 'tabata-cards-*.png' | Copy-Item -Destination $env:APPSHELF_TABATA_STAGE_RENDERS
    }
    "PASS isolated timer tests; renders: $temp"
} finally {
    $provider.Dispose()
    # Export only synthetic timer-window renders. Never include a profile or the whole temp folder.
    if ($env:GITHUB_ACTIONS -eq 'true' -and $env:APPSHELF_TIMER_RENDERS) {
        [void][IO.Directory]::CreateDirectory($env:APPSHELF_TIMER_RENDERS)
        Get-ChildItem -LiteralPath $temp -File -Filter 'ring-*.png' | Copy-Item -Destination $env:APPSHELF_TIMER_RENDERS
    }
    # Export only synthetic widget renders; never include settings or the temp folder.
    if ($env:GITHUB_ACTIONS -eq 'true' -and $env:APPSHELF_TIMER_WIDGET_RENDERS) {
        [void][IO.Directory]::CreateDirectory($env:APPSHELF_TIMER_WIDGET_RENDERS)
        Get-ChildItem -LiteralPath $temp -File -Filter 'widget-timer-*.png' | Copy-Item -Destination $env:APPSHELF_TIMER_WIDGET_RENDERS
    }
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($key, $false)
    $env:APPSHELF_TEST_DATA = $previous
    if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force }
}
