# Windows PowerShell 5.1 -STA. Independent package audit: isolated storage, no monitors,
# startup registry writes, audio, live websites, or production Program.Main.
param([switch]$OccurrencePair)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or $PSVersionTable.PSVersion.Major -ne 5 -or
    [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$temp = Join-Path $env:LOCALAPPDATA ('Temp\opencode\AppShelf-IndependentAudit-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$previous = $env:APPSHELF_TEST_DATA
$env:APPSHELF_TEST_DATA = $temp
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $sources = foreach ($file in @('AppShelf.cs','AppShelfExtras.cs','FluentUi.cs','Reminders.cs','SqliteReminderStore.cs','WeatherProviders.cs','BackupManager.cs','VersionInfo.cs','SiteLinks.cs','WindowsIntegration.cs','MediaPcRemote.cs','MediaPcRemoteUi.cs','ThirdParty/MediaQr/BitArrayExtensions.cs','ThirdParty/MediaQr/DataTooLongException.cs','ThirdParty/MediaQr/Objects.cs','ThirdParty/MediaQr/QrCode.cs','ThirdParty/MediaQr/QrSegment.cs','ThirdParty/MediaQr/ReedSolomonGenerator.cs','Collections.cs','CollectionsWindow.cs','AppUpdate.cs','AppUpdateWindow.cs','PluginPackages.cs','PluginManagerWindow.cs','PluginProtocol.cs','PluginRuntime.cs','PluginWidgetView.cs')) {
        $text = [IO.File]::ReadAllText((Join-Path $root $file))
        if ($file -eq 'AppShelf.cs') {
            $anchor = 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf"'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Isolation anchor missing.' }
            $text = $text.Replace($anchor, 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"')
            $text = $text.Replace('if (_weatherTimer == null) StartMonitors();', '')
            $anchor = 'ContextMenu addMenu = new ContextMenu();'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Add menu boundary missing.' }
            $text = $text.Replace($anchor, $anchor + ' IndependentAudit.AddMenu = addMenu; IndependentAudit.AddButton = add;')
            $floating = 'AddFloatingViewCommands(tools);'
            if ($text.Split(@($floating), [StringSplitOptions]::None).Length -ne 2) { throw 'Floating view menu boundary missing.' }
            $text = $text.Replace($floating, $floating + ' IndependentAudit.FloatingMenu = tools;')
            $pattern = 'MessageBox.Show\(this, title \+ "\\n\\n" \+ error.Message \+\s*UiLanguage\.T\("[^"\r\n]*", "[^"\r\n]*"\) \+ ConfigStore.LogPath, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error\);'
            if ([regex]::Matches($text, $pattern).Count -ne 1) { throw 'Config error boundary missing.' }
            $text = [regex]::Replace($text, $pattern, 'IndependentAudit.Errors++;')
            $settingsAnchor = 'bool? savedSettings = dialog.ShowDialog();'
            if ($text.Split(@($settingsAnchor), [StringSplitOptions]::None).Length -ne 2) {
                throw 'Settings modal boundary missing.'
            }
            $text = $text.Replace($settingsAnchor, 'bool? savedSettings = IndependentAudit.Modal(dialog);')
        }
        if ($OccurrencePair -and $file -eq 'SqliteReminderStore.cs') {
            # Freeze only the clock and synthetic client identity. Leave the wire codec intact.
            $text = $text.Replace('deviceId=Guid.NewGuid().ToString("D");', 'deviceId=IndependentAudit.PairDevice;')
            $text = $text.Replace('DateTime.Now', 'IndependentAudit.Now')
        }
        if ($file -eq 'Reminders.cs') {
            $text = $text.Replace('DateTime.Now', 'IndependentAudit.Now')
            $text = $text.Replace('PlayNotificationSound(NotificationKind.Reminder);', 'IndependentAudit.AlertSignals++; PlayNotificationSound(NotificationKind.Reminder);')
            $text = $text.Replace('TimeZoneInfo.Local.IsInvalidTime(', 'IndependentAudit.TestZone.IsInvalidTime(')
            $pattern = 'MessageBox.Show\(this, UiLanguage\.T\("[^"\r\n]*\\n", "[^"\r\n]*\\n"\) \+ error.Message,\s*"AppShelf", MessageBoxButton.OK, MessageBoxImage.Error\);'
            if ([regex]::Matches($text, $pattern).Count -ne 2) { throw 'Reminder error boundaries missing.' }
            $text = [regex]::Replace($text, $pattern, 'IndependentAudit.Errors++;')
            $text = $text.Replace('dialog.ShowDialog()', 'IndependentAudit.Modal(dialog)')
        }
        $text = $text.Replace('WindowsStartup.Apply(enable, hidden);', '').Replace('WindowsStartup.WriteRaw(previousRunValue);', '')
        $text = $text.Replace('System.Media.SystemSounds.Asterisk.Play();', '').Replace('System.Media.SystemSounds.Exclamation.Play();', '')
        $text.Replace('SiteLinks.FetchFavicon(site)', 'false')
    }
    $sources += @'
using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppShelf;

public static partial class IndependentAudit
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int passed, failed;
    public static int Errors;
    public static DateTime Now = DateTime.Now;
    public static ContextMenu AddMenu;
    public static ContextMenu FloatingMenu;
    public static Button AddButton;
    private static Action<Window> modal;
    private static string Artifacts { get { return Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"); } }
    private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    private static object Get(MainWindow w, string name) { return typeof(MainWindow).GetField(name, Private).GetValue(w); }
    private static object Call(MainWindow w, string name, params object[] args)
    {
        try { return typeof(MainWindow).GetMethod(name, Private).Invoke(w, args); }
        catch (TargetInvocationException ex) { throw ex.InnerException; }
    }
    private static void Drain() { Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {})); }
    private static List<T> Controls<T>(DependencyObject root) where T : DependencyObject
    {
        List<T> result = new List<T>();
        if (root is T) result.Add((T)root);
        foreach (object child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject) result.AddRange(Controls<T>((DependencyObject)child));
        return result;
    }
    private static Button Button(Window w, string text)
    {
        foreach (Button b in Controls<Button>(w)) if (Convert.ToString(b.Content) == text) return b;
        throw new Exception("Missing button: " + text);
    }
    private static void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); Drain(); }
    public static bool? Modal(Window dialog)
    {
        Exception error = null;
        dialog.Loaded += delegate
        {
            dialog.Dispatcher.BeginInvoke(new Action(delegate
            {
                try { modal(dialog); }
                catch (Exception ex) { error = ex; }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }), DispatcherPriority.ApplicationIdle);
        };
        bool? result = dialog.ShowDialog();
        if (error != null) throw error;
        return result;
    }
    private static ReminderDocument Live(MainWindow w) { return (ReminderDocument)Get(w, "_reminderDocument"); }
    private static ReminderItem Item(string id, bool active, string repeat, DateTime due)
    {
        return new ReminderItem { Id = id, Title = "Audit " + id, Active = active,
            Repeat = repeat, DueLocal = ReminderStore.ToValue(due) };
    }
    private static MainWindow Open(string language = UiLanguage.Russian, bool canvas = false, bool seed = true, bool keepTray = false)
    {
        if (seed)
        {
            string settings = Path.Combine(ConfigStore.DirectoryPath, "reminders-list-ui.json");
            if (File.Exists(settings)) File.Delete(settings);
            AppConfig config = new AppConfig { InterfaceLanguage = language, ShowNetwork = false, ShowWeather = false,
                MinimizeToTray = false, RdpKeepAwake = false };
            if (canvas) { config.GroupingEnabled = true; config.GroupLayoutMode = "canvas"; config.BottomPanelOpacity = 70; }
            ConfigStore.Save(config);
            ReminderStore.Save(new ReminderDocument());
        }
        MainWindow w = new MainWindow();
        w.SourceInitialized -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), w,
            typeof(MainWindow).GetMethod("OnWindowSourceInitialized", Private));
        System.Windows.Forms.NotifyIcon tray = (System.Windows.Forms.NotifyIcon)Get(w, "_trayIcon");
        if (!keepTray && tray != null) { tray.Dispose(); typeof(MainWindow).GetField("_trayIcon", Private).SetValue(w, null); }
        w.ShowActivated = false;
        w.Show(); Drain();
        return w;
    }
    private static void Picture(Window w, string name)
    {
        w.UpdateLayout();
        FrameworkElement view = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)w.Content);
        Picture(view, w.Background, Artifacts, name);
        string output = Environment.GetEnvironmentVariable("APPSHELF_WIDGET_CI_IMAGES");
        if (!String.IsNullOrEmpty(output) && (name == "myday-today-ru-RU" || name == "planning-week-list-ru-RU" || name == "planning-week-grid-ru-RU"))
        {
            Directory.CreateDirectory(output);
            Picture(view, w.Background, output, name == "myday-today-ru-RU" ? "planning-today-ru-RU" : name);
        }
    }
    private static void Picture(FrameworkElement view, Brush background, string path, string name)
    {
        view.UpdateLayout();
        RenderTargetBitmap bmp = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),
            (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        DrawingVisual drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
        {
            context.DrawRectangle(background, null, new Rect(view.RenderSize));
            VisualBrush brush = new VisualBrush(view) { ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(view.RenderSize) };
            context.DrawRectangle(brush, null, new Rect(view.RenderSize));
        }
        bmp.Render(drawing);
        PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (FileStream stream = File.Create(Path.Combine(path, name + ".png"))) encoder.Save(stream);
    }
    private static void ButtonsInside(Window w)
    {
        FrameworkElement client = (FrameworkElement)w.Content;
        FrameworkElement viewport = (FrameworkElement)VisualTreeHelper.GetParent(client);
        foreach (Button b in Controls<Button>(client))
        {
            if (!b.IsVisible) continue;
            // Alert rows now scroll independently: validate buttons after bringing
            // each one into the viewport rather than rejecting offscreen rows.
            b.BringIntoView();
            w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
            Rect r = b.TransformToAncestor(viewport).TransformBounds(new Rect(b.RenderSize));
            Assert(r.Top >= -0.5 && r.Bottom <= viewport.ActualHeight + 0.5 &&
                r.Left >= -0.5 && r.Right <= viewport.ActualWidth + 0.5,
                "Clipped button " + b.Content + ": " + r + ", viewport=" + viewport.RenderSize);
        }
    }
    private static void Case(string name, Action action)
    {
        try { action(); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex); }
    }
    private static bool HasTitle(Window window, string title)
    {
        return Controls<TextBlock>(window).Exists(delegate(TextBlock t) { return t.Text == title; });
    }
    private static List<Image> RepeatIcons(DependencyObject root)
    {
        return Controls<Image>(root).FindAll(i =>
            System.Windows.Automation.AutomationProperties.GetAutomationId(i) == "reminder-repeat");
    }
    private static void RepeatIndicators(string language)
    {
        MainWindow w = Open(language);
        try
        {
            DateTime monday = ReminderStore.FirstSelectedWeekday(Now.Date.AddDays(1).AddHours(9), 1);
            foreach (string rule in new[] { "once", "hourly", "daily", "weekly", "monthly", "yearly",
                "weekdays", "weekends", "custom_weekdays" })
            {
                ReminderItem row = Item(rule, rule != "weekly", rule, rule == "weekends" ? monday.AddDays(5) : monday);
                if (rule == "weekly") row.ExplicitlyActive = false;
                if (rule == "hourly")
                {
                    row.Title += " " + new string('W', 48);
                    row.RepeatHours = 3; row.QuietHoursEnabled = true; row.QuietStartHour = 22; row.QuietEndHour = 7;
                }
                if (rule == "custom_weekdays") row.RepeatWeekdays = 17;
                Live(w).Reminders.Add(row);
            }
            ReminderItem detached = Item("detached", true, "once", monday.AddHours(1));
            detached.ParentId = "daily"; detached.OccurrenceRepeat = "daily";
            Live(w).Reminders.Add(detached);
            ReminderItem history = Item("history", false, "once", monday.AddDays(-7));
            history.ParentId = "weekly"; history.OccurrenceRepeat = "weekly"; history.TaskCompleted = true;
            Live(w).Reminders.Add(history);
            ReminderStore.Save(Live(w)); string before = File.ReadAllText(ReminderStore.FilePath);

            Call(w, "ToggleBottomModuleWindow", "reminders"); Drain();
            Window list = (Window)Get(w, "_remindersWindow");
            Click(Button(list, UiLanguage.T("Все", "All")));
            StackPanel rows = (StackPanel)Get(w, "_remindersList");
            Assert(ManagedCards(rows).Count == 9 && RepeatIcons(rows).Count == 0, "Unexpected number of recurrence markers");
            foreach (double scale in new[] { 1.0, 1.5 })
            {
                list.Width = (scale == 1 ? 680 : list.MinWidth) * scale;
                list.Height = 440 * scale;
                ((FrameworkElement)list.Content).LayoutTransform = new ScaleTransform(scale, scale);
                Drain(); list.UpdateLayout();
                foreach (Border card in ManagedCards(rows))
                {
                    List<TextBlock> labels = Controls<TextBlock>(card);
                    TextBlock title = labels.Find(t => t.Text.StartsWith("Audit ", StringComparison.Ordinal));
                    ReminderItem item = Live(w).Reminders.Find(x => x.Title == title.Text);
                    List<Image> icons = RepeatIcons(card);
                    if (item.Repeat == "once") { Assert(icons.Count == 0, "One-off marked as recurring: " + item.Id); continue; }
                    string rule = ReminderStore.RepeatLabel(item);
                    if (item.Repeat == "hourly") Assert(rule == UiLanguage.T("каждые 3 ч. · тихие часы 22:00–07:00",
                        "every 3 h · quiet hours 22:00–07:00"), "Hour interval or quiet hours missing");
                    if (item.Repeat == "custom_weekdays") Assert(rule == UiLanguage.T("по дням недели: Пн, Пт",
                        "on weekdays: Mon, Fri"), "Weekday selection missing");
                    string shortName = item.Repeat == "hourly" ? UiLanguage.T("Каждые 3 ч", "Every 3 h") :
                        item.Repeat == "custom_weekdays" ? UiLanguage.T("Пн, Пт", "Mon, Fri") :
                        Char.ToUpperInvariant(rule[0]) + rule.Substring(1);
                    TextBlock summary = labels.Single(t => AutomationProperties.GetAutomationId(t) == "reminder-summary");
                    Assert(icons.Count == 0 && summary.Text.EndsWith(" · " + shortName) &&
                        summary.Text.Contains(item.DueLocal.Substring(11, 5)) &&
                        AutomationProperties.GetName(summary) == summary.Text &&
                        Convert.ToString(card.ToolTip) == summary.Text &&
                        (item.Repeat != "hourly" || (!summary.Text.Contains("22:00–07:00") &&
                            !summary.Text.Contains(UiLanguage.T("тихие часы", "quiet hours")) &&
                            !Convert.ToString(title.ToolTip).Contains("22:00–07:00"))),
                        "Expected readable schedule for " + item.Id + ", got " + summary.Text);
                    Rect text = summary.TransformToAncestor(card).TransformBounds(new Rect(summary.RenderSize));
                    Assert(text.Right <= card.ActualWidth + .5 && text.Bottom <= card.ActualHeight + .5 &&
                        summary.TextWrapping == TextWrapping.Wrap, "Schedule overlaps the edge of a row");
                    if (item.Repeat == "hourly" && scale > 1)
                        Assert(title.ActualHeight > title.LineHeight && title.ActualHeight <= 2 * title.LineHeight + 1 &&
                            title.TextWrapping == TextWrapping.Wrap &&
                            title.TextTrimming == TextTrimming.CharacterEllipsis &&
                            Convert.ToString(title.ToolTip).StartsWith(item.Title, StringComparison.Ordinal),
                            "Long title must have two lines and an accessible tooltip");
                    Assert(Controls<Button>(card).Count == 0 && Controls<CheckBox>(card).Count == 0,
                        "Removed favorite or duplicate row controls are exposed");
                }
                ButtonsInside(list);
            }
            Assert(!HasTitle(list, history.Title), "Historical slot treated as live series");
            Click(Button(list, UiLanguage.T("Все", "All")));
            Assert(RepeatIcons(rows).Count == 0 && ManagedCards(rows).Count == 9 && File.ReadAllText(ReminderStore.FilePath) == before,
                "Rebuilding the list lost markers or changed data");
        }
        finally { w.Close(); }
    }
    private static List<Border> ManagedCards(DependencyObject rows)
    {
        return Controls<Border>(rows).Where(b => AutomationProperties.GetAutomationId(b) == "reminder-row").ToList();
    }
    private static MenuItem ManagedAction(Border row, string action)
    {
        return row.ContextMenu.Items.OfType<MenuItem>().Single(m =>
            AutomationProperties.GetAutomationId(m) == "reminder-" + action);
    }
    private static void MainListTools(bool dark)
    {
        MainWindow w = Open();
        try
        {
            DateTime future = DateTime.Today.AddDays(1).AddHours(8);
            var first = Item("tea", true, "once", future);
            first.Title = "Оплатить интернет"; first.Favorite = true;
            var off = Item("off", false, "daily", future.AddHours(1));
            off.Title = "Оплатить счёт"; off.ExplicitlyActive = false; off.TaskCompleted = false;
            var other = Item("other", true, "once", future.AddHours(2));
            other.Title = "Позвонить";
            Live(w).Reminders.AddRange(new[] { first, off, other });
            ReminderStore.Save(Live(w));
            string snapshot = File.ReadAllText(ReminderStore.FilePath);
            Call(w, "ShowRemindersWindow");
            Window list = (Window)Get(w, "_remindersWindow");
            typeof(MainWindow).GetField("_reminderListDark", Private).SetValue(w, dark);
            Func<string,Button> find = id => Controls<Button>(list).Single(b =>
                AutomationProperties.GetAutomationId(b) == "reminder-" + id);
            Assert(!find("search-open").IsVisible && !find("filter-all").IsVisible,
                "List controls leaked onto Today");
            Click(Button(list, "Все"));
            var rows = (StackPanel)Get(w, "_remindersList");
            var search = (TextBox)Get(w, "_reminderSearch");
            Assert(!search.IsVisible && find("search-open").IsVisible && ManagedCards(rows).Count == 3,
                "Default list must include disabled entries and start with a collapsed search");
            if (!SystemParameters.HighContrast)
                Assert((((SolidColorBrush)list.Background).Color.R < 128) == dark, "Incorrect list theme");
            Assert(!Controls<TextBlock>(rows).Any(x => x.Text.Contains("один раз") || x.Text.Contains("Без повтора")),
                "One-off schedule noise returned");
            Click(find("search-open"));
            Assert(search.IsVisible, "Search did not open");
            Action<string> filter = key => { Click(find("filter-" + key)); Drain(); };
            Func<string,string> count = key => Controls<TextBlock>(find("filter-" + key)).Last().Text;
            search.Text = "ОПЛАТИТЬ"; Drain();
            Assert(ManagedCards(rows).Count == 2 && !HasTitle(list, other.Title), "Live title search failed");
            foreach (string key in new[] { "disabled" })
            {
                filter(key);
                Assert(ManagedCards(rows).Count == 1 && HasTitle(list, key == "disabled" ? off.Title : first.Title) &&
                    count("all") == "3" && count("disabled") == "1",
                    "Query changed totals or selected wrong activity: " + key);
            }
            filter("all");
            Assert(ManagedCards(rows).Count == 2 && search.Text == "ОПЛАТИТЬ", "All dropped the query");
            search.Text = "нет совпадений"; Drain();
            Assert(!HasTitle(list, first.Title) && !HasTitle(list, off.Title) && !HasTitle(list, other.Title) &&
                HasTitle(list, "Ничего не найдено"), "Empty results lack feedback");
            Click(find("search-clear"));
            Assert(search.Text.Length == 0 && search.IsVisible && ManagedCards(rows).Count == 3, "Clear did not restore rows");
            list.Width = list.MinWidth; list.Height = 440; Drain();
            filter("disabled"); ButtonsInside(list);
            Assert(search.ActualWidth >= 72 && search.IsVisible, "Search unusable at minimum width");
            Click(find("search-clear"));
            Assert(!search.IsVisible && find("search-open").IsVisible, "Empty search did not close");
            Assert(File.ReadAllText(ReminderStore.FilePath) == snapshot, "Filtering changed stored reminders");
            var disabledCard = ManagedCards(rows).Single();
            Assert(disabledCard.ContextMenu.Items.Count == 4 && disabledCard.ContextMenu.Items[2] is Separator &&
                disabledCard.ContextMenu.Items.OfType<MenuItem>().Select(AutomationProperties.GetAutomationId)
                    .SequenceEqual(new[] { "reminder-edit", "reminder-toggle", "reminder-delete" }),
                "Main menu must contain only edit, enabled and delete commands in order");
            var toggle = ManagedAction(disabledCard, "toggle");
            Assert(toggle.IsEnabled && Convert.ToString(toggle.Header) == "Включить", "Disabled menu cannot enable");
            toggle.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            Assert(ReminderStore.IsReminderEnabled(off) && !HasTitle(list, off.Title) && count("disabled") == "0" &&
                HasTitle(list, "Нет выключенных напоминаний"), "Menu did not refresh the disabled tab");
            filter("all");
            Assert(ManagedCards(rows).Count == 3, "Enabled row did not rejoin active results");
            Assert(HasTitle(list, first.Title) && first.Favorite &&
                !Controls<Button>(list).Any(x => AutomationProperties.GetAutomationId(x) == "reminder-favorite" ||
                    AutomationProperties.GetAutomationId(x) == "reminder-filter-favorites"), "Favorite UI or legacy favorite loss");
            string warning; bool writable;
            var saved = ReminderStore.Load(out warning, out writable);
            Assert(writable && saved.Reminders.Single(x => x.Id == first.Id).Favorite &&
                ReminderStore.IsReminderEnabled(saved.Reminders.Single(x => x.Id == off.Id)),
                "Changes did not persist in the isolated profile");
            Click(Button(list, "Сегодня"));
            Assert(!find("search-open").IsVisible && !find("filter-all").IsVisible && !search.IsVisible,
                "Leaving the main list did not hide its tools");
        }
        finally { w.Close(); }
    }
    private static void ManagedListLifecycle()
    {
        DateTime previous = Now;
        MainWindow w = null;
        try
        {
            Now = new DateTime(2026,12,21,23,54,0);
            w = Open();
            var doc = Live(w);
            var due = Item("soon", true, "daily", Now.AddMinutes(2));
            var off = Item("disabled", false, "once", Now.AddHours(2));
            off.ExplicitlyActive = false; off.TaskCompleted = false; off.Favorite = true;
            var done = Item("done", false, "once", Now.AddHours(-3));
            done.TaskCompleted = true; done.CompletedLocal = ReminderStore.ToValue(Now.AddMinutes(-4));
            doc.Reminders.AddRange(new[] { off, due, done });
            for (int i = 0; i < 24; i++)
            {
                var sample = Item("future-" + i, true, "once", Now.AddHours(i + 1));
                sample.Favorite = true;
                doc.Reminders.Add(sample);
            }
            ReminderStore.Save(doc);
            Call(w, "ShowRemindersWindow"); Drain();
            var list = (Window)Get(w, "_remindersWindow");
            Click(Button(list, "Все"));
            Func<string,Button> tool = key => Controls<Button>(list).Single(x =>
                AutomationProperties.GetAutomationId(x) == "reminder-" + key);
            Func<string, Border> card = id => ManagedCards(list).Single(x => Object.Equals(x.Tag, id));
            Func<string,TextBlock> summary = id => Controls<TextBlock>(card(id)).Single(x =>
                AutomationProperties.GetAutomationId(x) == "reminder-summary");
            Assert(summary("soon").Text == "Сегодня, 23:56 · Ежедневно" &&
                summary("done").Text == "Сегодня, 20:54" && summary("disabled").Text == "22.12.2026, 01:54",
                "Incorrect completed, active or configured time");
            Assert(ManagedCards(list).Last().Tag.Equals(done.Id) && ManagedAction(card(done.Id),"delete").IsEnabled,
                "Disabled entries must be alphabetical and removable");
            var stable = card("future-0");
            var before = card("soon");
            Now = Now.AddMinutes(3);
            Call(w, "RenderManagedReminders", Now); Drain();
            Assert(Object.ReferenceEquals(stable, card("future-0")) && !Object.ReferenceEquals(before,card("soon")),
                "Clock refresh rebuilt stable rows or failed to update expired time");
            var runs = summary("soon").Inlines.OfType<System.Windows.Documents.Run>().ToArray();
            Assert(runs.Length == 2 && runs[0].Text == "Сегодня, 23:56" && runs[1].Text == " · Ежедневно" &&
                (SystemParameters.HighContrast || runs[0].Foreground.ToString() != runs[1].Foreground.ToString()),
                "Only the actual overdue time may be red");
            Now = Now.AddMinutes(5);
            Call(w, "RenderManagedReminders", Now); Drain();
            Assert(summary("soon").Text == "21.12.2026, 23:56 · Ежедневно" &&
                summary("future-0").Text == "Сегодня, 00:54", "Midnight failed to refresh absolute and relative times");
            Click(tool("disabled-group"));
            Assert(!HasTitle(list, off.Title) && ManagedCards(list).Count == 25, "Disabled group did not collapse");
            Assert(ManagedCards(list).Count == 25 && !HasTitle(list, off.Title) && off.Favorite,
                "Collapsing disabled rows or legacy favorite state failed");
            var scroll = (ScrollViewer)Get(w, "_reminderScroll");
            list.Height = 440; list.UpdateLayout(); Drain();
            scroll.ScrollToVerticalOffset(150); Drain(); list.UpdateLayout();
            double offset = scroll.VerticalOffset;
            Assert(offset > 0, "List did not scroll");
            var popup = card("future-4").ContextMenu;
            popup.PlacementTarget = card("future-4"); popup.IsOpen = true; Drain();
            doc.Reminders.Single(x => x.Id == "future-4").Title = "Переименовано на другом устройстве";
            Call(w, "UpdateReminderList"); Drain();
            Assert(popup.IsOpen && Math.Abs(scroll.VerticalOffset - offset) < 2, "Refresh closed menu or reset scroll");
            popup.IsOpen = false; Drain();
            // ContextMenu.Closed follows the native popup's fade-out. Pump WPF
            // until the queued update has run, with a bounded failure deadline.
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (!HasTitle(list, "Переименовано на другом устройстве") && timeout.ElapsedMilliseconds < 2500)
            {
                var frame = new DispatcherFrame();
                var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                tick.Tick += delegate { tick.Stop(); frame.Continue = false; };
                tick.Start();
                Dispatcher.PushFrame(frame);
            }
            Assert(HasTitle(list, "Переименовано на другом устройстве"), "Deferred refresh ignored a new title");
            Click(tool("search-open"));
            var query = (TextBox)Get(w, "_reminderSearch");
            query.Text = "переименовано"; Drain();
            Assert(ManagedCards(list).Count == 1, "Filtered cloud title unavailable");
            int editorCount = 0;
            modal = delegate(Window editor)
            {
                Assert(Controls<TextBox>(editor).Any(x => x.Text == "Переименовано на другом устройстве"),
                    "Single click opened the wrong reminder");
                editorCount++;
                Click(Button(editor, "Отмена"));
            };
            var click = new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left);
            click.RoutedEvent = UIElement.MouseLeftButtonUpEvent;
            card("future-4").RaiseEvent(click); Drain();
            Assert(editorCount == 1 && query.IsVisible && query.Text == "переименовано" &&
                ManagedCards(list).Count == 1 && Get(w, "_reminderListFilter").ToString() == "All" &&
                doc.Reminders.Single(x => x.Id == "future-4").Active,
                "Editor return changed the query, activity or active tab");
            modal = null;
            list.Close(); Drain();
            Call(w,"ShowRemindersWindow"); Drain();
            list = (Window)Get(w, "_remindersWindow");
            list.Height = 440; list.UpdateLayout(); Drain();
            var reopened = (TextBox)Get(w, "_reminderSearch");
            var restored = (ScrollViewer)Get(w, "_reminderScroll");
            Assert(!reopened.IsVisible && reopened.Text == "" && !popup.IsOpen &&
                Get(w, "_reminderListFilter").ToString() == "All" && ManagedCards(list).Count == 25 &&
                Math.Abs(restored.VerticalOffset - offset) < 2,
                "Reopen must restore tab and pre-search offset only: " + restored.VerticalOffset + " vs " + offset);
            Click(tool("filter-all"));
            Assert(!HasTitle(list, off.Title), "Lost collapsed preference");
            Click(tool("disabled-group"));
            Assert(HasTitle(list, off.Title), "Could not show disabled entries again");
        }
        finally { modal = null; if (w != null) w.Close(); Now = previous; }
    }

    private static void ReminderAttentionOrder()
    {
        MainWindow w = Open(UiLanguage.English);
        try
        {
            DateTime real = DateTime.Now;
            var first = Item("fired-oldest", false, "once", real.AddMinutes(-15));
            first.ExplicitlyActive = true; first.TaskCompleted = false;
            var child = Item("fired-child", false, "once", real.AddMinutes(-10));
            child.ExplicitlyActive = true; child.TaskCompleted = false; child.ParentId = "future"; child.OccurrenceRepeat = "daily";
            var future = Item("future", true, "daily", real.AddMinutes(10));
            future.Favorite = true;
            var snoozed = Item("snoozed", true, "once", real.AddMinutes(20));
            var disabled = Item("disabled", false, "once", real.AddMinutes(-30));
            disabled.ExplicitlyActive = false; disabled.TaskCompleted = false;
            var done = Item("done-first", false, "once", real.AddMinutes(-60)); done.TaskCompleted = true;
            var skipped = Item("explicit-skip", false, "once", real.AddMinutes(-70));
            skipped.TaskSkipped = true; skipped.SkipReason = "manual";
            Live(w).Reminders.AddRange(new[] { future, disabled, child, done, skipped, snoozed, first });
            Call(w, "ToggleBottomModuleWindow", "reminders"); Drain();
            Window list = (Window)Get(w, "_remindersWindow");
            Click(Button(list, "All")); Drain();
            StackPanel rows = (StackPanel)Get(w, "_remindersList");
            var visible = Controls<TextBlock>(rows).Where(t => t.Text.StartsWith("Audit ", StringComparison.Ordinal))
                .Select(t => t.Text).ToArray();
            Assert(visible.SequenceEqual(new[] { first.Title, future.Title, snoozed.Title, disabled.Title, done.Title, skipped.Title }),
                "Active must not put future armed rows ahead of fired unfinished rows: " + String.Join(", ", visible));
            Assert(Live(w).Reminders.Find(x => x.Id == future.Id).Favorite && child.ParentId == future.Id,
                "Presentation changed the favorite or occurrence identity");
            var monday = new DateTime(2026, 12, 14);
            var fixture = new ReminderDocument();
            var cyr = Item("unicode-a", false, "once", monday.AddHours(7));
            cyr.Title = "Проверить срок · 日本語"; cyr.TaskCompleted = false; cyr.ExplicitlyActive = true;
            var tie = Item("unicode-b", false, "once", monday.AddHours(7));
            tie.Title = "Равное время"; tie.TaskCompleted = false; tie.ExplicitlyActive = true;
            var todayNext = Item("today-next", true, "once", monday.AddHours(10));
            var tomorrow = Item("tomorrow", true, "once", monday.AddDays(1));
            var closed = Item("closed", false, "once", monday.AddHours(1)); closed.TaskCompleted = true;
            fixture.Reminders.AddRange(new[] { tomorrow, tie, closed, todayNext, cyr });
            var day = MainWindow.BuildReminderPlan(fixture, monday, null, monday.AddHours(9)).Days[0];
            var week = MainWindow.BuildReminderPlan(fixture, monday, monday, monday.AddHours(9));
            var ordered = new[] { cyr.Id, tie.Id, todayNext.Id };
            Assert(day.Slots.Select(row => row.Expected.Id).SequenceEqual(ordered) &&
                week.Days[0].Slots.Select(row => row.Expected.Id).SequenceEqual(ordered) &&
                week.Days[1].Slots.Count == 1 && week.Days[1].Slots[0].Expected.Id == tomorrow.Id &&
                day.Slots[0].Expected.Title == cyr.Title && fixture.Reminders[0] == tomorrow,
                "Today/Week shared widget plan lost Unicode, stable ties, date grouping or input identity");
            Assert(MainWindow.ReminderAttentionRank(real, real, false, false, false) == 0 &&
                MainWindow.ReminderAttentionRank(real.AddMinutes(1), real, false, false, false) == 1 &&
                MainWindow.ReminderAttentionRank(real.AddMinutes(-1), real, true, false, false) == 3 &&
                MainWindow.ReminderAttentionRank(real.AddMinutes(-1), real, false, true, false) == 4,
                "Attention buckets changed at the schedule/past/explicit closure boundary");
        }
        finally { w.Close(); }
    }
    private static void MyDayProjection()
    {
        DateTime day = new DateTime(2026, 12, 14); // Monday
        ReminderDocument doc = new ReminderDocument { HistoryStartedLocal = ReminderStore.ToValue(day.AddDays(-7)) };
        var empty = MainWindow.BuildReminderPlan(doc, day, null);
        Assert(empty.Days.Count == 1 && empty.Overdue.Count == 0 && empty.Days[0].Slots.Count == 0,
            "An empty plan must have no tasks");
        var week = MainWindow.BuildReminderPlan(doc, day, day.AddDays(6));
        Assert(week.Days.Count == 7 && week.Days[0].Date == day && week.Days[6].Date == day.AddDays(6) &&
            week.Days.TrueForAll(d => d.Slots.Count == 0), "Week must be Monday through Sunday");
        Assert(MainWindow.PlanMonday(new DateTime(2027, 1, 1)) == new DateTime(2026, 12, 28), "New year split a week");

        ReminderItem past = Item("past", true, "once", day.AddDays(-1).AddHours(9));
        ReminderItem skip = Item("manual", false, "once", day.AddDays(-1).AddHours(10));
        skip.TaskCompleted = false; skip.TaskSkipped = true; skip.SkipReason = "manual";
        ReminderItem repeat = Item("repeat", true, "daily", day.AddDays(-1).AddHours(11));
        ReminderItem off = ReminderStore.WithReminderEnabled(Item("off", true, "once", day.AddHours(12)), false);
        doc.Reminders.AddRange(new[] { past, skip, repeat, off });
        ReminderDocument rolled; bool caughtUp;
        Assert(ReminderStore.PrepareHistoryRollover(doc, day, 100, out rolled, out caughtUp) && caughtUp,
            "Synthetic history rollover failed");
        var plan = MainWindow.BuildReminderPlan(rolled, day, null);
        Assert(plan.Overdue.Count == 1 && plan.Overdue[0].Expected.Id == past.Id && !plan.Overdue[0].Skipped &&
            plan.Overdue[0].Due == day.AddDays(-1).AddHours(9), "Missing one-off or carried a manual skip / old recurrence");
        Assert(plan.Days[0].Slots.Count == 1 && plan.Days[0].Slots[0].Expected.Id == repeat.Id,
            "Overdue or disabled task listed in today's plan");
        ReminderItem done = Item("done", false, "once", day.AddHours(10));
        done.TaskCompleted = true;
        ReminderItem missed = Item("missed", false, "once", day.AddHours(10));
        missed.TaskCompleted = false; missed.TaskSkipped = true; missed.SkipReason = "manual";
        rolled.Reminders.AddRange(new[] { missed, done });
        plan = MainWindow.BuildReminderPlan(rolled, day, null);
        Assert(plan.Days[0].Slots.Count == 1 && plan.Days[0].Slots[0].Expected.Id == repeat.Id,
            "Closed tasks displayed in the current plan");

        ReminderItem hourly = Item("hour", true, "hourly", day.AddHours(9));
        hourly.RepeatHours = 2; hourly.QuietHoursEnabled = true; hourly.QuietStartHour = 22; hourly.QuietEndHour = 7;
        ReminderItem before = hourly.Copy(), updated;
        ReminderItem moved = MainWindow.DetachFutureSlot(hourly, day.AddHours(11), "reschedule",
            day.AddHours(13), out updated);
        Assert(moved != null && hourly.SameState(before), "Move modified the source");
        ReminderDocument projected = new ReminderDocument();
        projected.Reminders.AddRange(new[] { moved, updated });
        var slots = MainWindow.BuildReminderPlan(projected, day, day).Days;
        Assert(slots[0].Slots.Count == 7 && slots[0].Slots.FindAll(s => s.Due.Hour == 13).Count == 2 &&
            slots[0].Slots.TrueForAll(s => s.Due.Hour >= 9 && s.Due.Hour <= 21 && s.Due.Hour != 11) &&
            slots[1].Slots.Count == 8 && slots[1].Slots[0].Due.Hour == 7, "Moved slot lost, duplicated, or quiet hours ignored");
        Assert(projected.Reminders.Count == 2 && updated.DueLocal == before.DueLocal && updated.ExcludedSlots.Length == 1 &&
            updated.ExcludedSlots[0] == ReminderStore.ToValue(day.AddHours(11)), "Projection persisted or mutated a series");

        ReminderItem selected = Item("days", true, "custom_weekdays", day.AddHours(14));
        selected.RepeatWeekdays = 5; // Monday and Wednesday
        var sparse = new ReminderDocument(); sparse.Reminders.Add(selected);
        var selectedWeek = MainWindow.BuildReminderPlan(sparse, day, day);
        Assert(selectedWeek.Days.FindAll(d => d.Slots.Count == 1).Count == 2 &&
            selectedWeek.Days[0].Slots.Count == 1 && selectedWeek.Days[2].Slots.Count == 1, "Weekday mask ignored");
        var previous = MainWindow.BuildReminderPlan(sparse, day, day.AddDays(-1));
        Assert(previous.Days.TrueForAll(d => d.Slots.Count == 0), "Invented previous results before known activity");
    }
    private static T PlanControl<T>(DependencyObject root, string id, string contains = "") where T : FrameworkElement
    {
        foreach (T control in Controls<T>(root))
            if (System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "plan-" + id &&
                (String.IsNullOrEmpty(contains) || System.Windows.Automation.AutomationProperties.GetName(control).Contains(contains))) return control;
        throw new Exception("Missing plan control: " + id + " " + contains);
    }
    private static void Mark(CheckBox box)
    {
        Assert(box.IsEnabled && box.IsVisible && box.Focusable, "Task is not reachable");
        box.BringIntoView(); Drain();
        // Exercise the real ToggleButton transition, not just its routed event.
        typeof(CheckBox).GetMethod("OnClick", Private).Invoke(box, null); Drain();
    }
    private static ContextMenu OpenPlanMenu(DependencyObject list, string task)
    {
        Button button = PlanControl<Button>(list, "more", task);
        button.BringIntoView();
        Drain();
        Assert(button.IsEnabled && button.IsVisible && button.Focusable && button.IsTabStop,
            "The occurrence menu is not keyboard-reachable: " + task);
        Click(button);
        Assert(button.ContextMenu != null && button.ContextMenu.IsOpen, "Ellipsis did not open the real menu");
        return button.ContextMenu;
    }
    private static MenuItem PlanMenuItem(ContextMenu menu, string id)
    {
        foreach (object child in menu.Items)
        {
            MenuItem item = child as MenuItem;
            if (item != null && System.Windows.Automation.AutomationProperties.GetAutomationId(item) == "plan-" + id)
                return item;
        }
        return null;
    }
    private static void PlanCommand(DependencyObject list, string task, string id, string caption = null)
    {
        ContextMenu menu = OpenPlanMenu(list, task);
        MenuItem selected = PlanMenuItem(menu, id);
        Assert(selected != null && selected.IsEnabled && selected.Focusable &&
            (caption == null || Object.Equals(selected.Header, caption)), "Missing or ambiguous plan command " + id);
        menu.IsOpen = false;
        selected.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Drain();
    }
    private static StackPanel DayRows(Window list, string key)
    {
        return PlanControl<StackPanel>(list, "rows-" + key);
    }
    private static ReminderDocument SharedWeekFixture(DateTime today)
    {
        var doc = new ReminderDocument();
        var previous = Item("prior",true,"once",today.AddDays(-1).AddHours(17));
        previous.Title = "Позвонить в сервис"; previous.Favorite = true;
        var due = Item("book",true,"weekdays",today.AddHours(8)); due.Title = "Книга 10 мин";
        var planned = Item("training",true,"weekdays",today.AddHours(15)); planned.Title = "Зарядка";
        ReminderItem updated;
        var movedOut = MainWindow.DetachFutureSlot(due,today.AddDays(1).AddHours(8),"reschedule",
            today.AddDays(2).AddHours(14),out updated);
        Assert(movedOut != null,"Could not prepare shared Thursday-to-Friday fixture");
        movedOut.MovedByUser=true;
        var tea = Item("tea",true,"once",today.AddHours(15).AddMinutes(30)); tea.Title = "Чай";
        tea.Snoozed=true; tea.OriginalDueLocal=ReminderStore.ToValue(today.AddHours(12));
        var one = Item("milk",true,"once",today.AddHours(18)); one.Title = "Купить молоко";
        var future = Item("weekend",true,"once",today.AddDays(4).AddHours(17)); future.Title = "План следующей недели";
        doc.Reminders.AddRange(new[]{previous,updated,planned,movedOut,tea,one,future});
        return doc;
    }

    private static void AddWeekDenseRows(ReminderDocument doc, DateTime today)
    {
        string[] titles={"Проверить документы","Ответить на письмо","Проверить оплату","Забрать заказ",
            "Обед","Подготовить список покупок","Встреча","Забрать документы","Позвонить маме","Прогулка",
            "Включить увлажнитель","Подвести итоги"};
        int[] times={510,555,600,705,750,800,930,960,1140,1200,1230,1290};
        for(int i=0;i<titles.Length;i++)
        {
            var row=Item("loaded-"+i,true,"once",today.AddDays(2).AddMinutes(times[i])); row.Title=titles[i]; doc.Reminders.Add(row);
        }
    }

    private static void WeekReadOnlyProjection()
    {
        DateTime today = new DateTime(2026,12,23), now = today.AddHours(13).AddMinutes(17);
        var doc = SharedWeekFixture(today);
        var states = doc.Reminders.Select(x => x.Copy()).ToList();
        var week = MainWindow.BuildWeekPlan(doc,today, today,now);
        Assert(week.Days.Count == 7 && week.Overdue.Count == 2 &&
            week.Overdue.Select(x=>x.Expected.Id).SequenceEqual(new[]{"prior","book"}) &&
            week.Days.SelectMany(x=>x.Slots).All(x=>x.Due>now),
            "Current week must collect open prior + same-day overdue once");
        Assert(week.Days[0].Slots.Count == 0 && week.Days[1].Slots.Count == 0 &&
            week.Days[2].Slots.Count == 3 && week.Days.Sum(x=>x.Slots.Count)==8, "Day counts include carry or lost upcoming details");
        Assert(MainWindow.BuildWeekPlan(doc,today,today.AddDays(7),now).Overdue.Count == 0 &&
            MainWindow.BuildWeekPlan(doc,today,today.AddDays(-7),now).Days[0].Date == today.AddDays(-2),
            "Future or forbidden past week projection is incorrect");
        AddWeekDenseRows(doc,today);
        var loaded=MainWindow.BuildWeekPlan(doc,today,today,now);
        Assert(loaded.Overdue.Count==2 && loaded.Days.Sum(x=>x.Slots.Count)==20 && loaded.Days[4].Slots.Count==15,
            "Shared dense fixture does not match PocketHub 2 + 20");
        for(int i=0;i<100;i++) doc.Reminders.Add(Item("dense-"+i,true,"once",today.AddDays(2).AddMinutes(i+600)));
        var dense=MainWindow.BuildWeekPlan(doc,today,today,now);
        Assert(dense.Days[4].Slots.Count==115 && states.All(x=>doc.Reminders.Single(y=>y.Id==x.Id).SameState(x)),
            "Read-only dense projection lost rows or altered legacy flags and identities");
    }

    private static void SharedWeekEvidence()
    {
        DateTime prior=Now, today=new DateTime(2026,12,23);
        MainWindow w=null;
        try
        {
            Now=today.AddHours(13).AddMinutes(17);
            w=Open();
            var doc=Live(w);
            doc.Reminders.AddRange(SharedWeekFixture(today).Reminders);
            Assert(doc.Reminders.All(ReminderStore.IsValid),"Shared fixture contains invalid rows");
            ReminderStore.Save(doc);
            string before=File.ReadAllText(ReminderStore.FilePath);
            // Existing profile may remember the old Favorites filter and reopen it.
            File.WriteAllText(Path.Combine(ConfigStore.DirectoryPath,"reminders-list-ui.json"),
                "{\"Tab\":\"Favorites\",\"Expanded\":true,\"Offset\":0,\"ReopenList\":true}");
            Call(w,"ShowRemindersWindow"); Drain();
            var list=(Window)Get(w,"_remindersWindow");
            list.Width=1190;list.Height=842;
            Assert(AutomationProperties.GetItemStatus(Button(list,"Сегодня"))=="Выбрано" &&
                !Controls<Button>(list).Any(x=>AutomationProperties.GetAutomationId(x)=="reminder-filter-favorites"),
                "Legacy favorite preference did not safely fall back to Today");
            typeof(MainWindow).GetField("_reminderListDark",Private).SetValue(w,true);
            Click(Button(list,"Неделя")); Drain();
            var path=Environment.GetEnvironmentVariable("APPSHELF_WIDGET_CI_IMAGES");
            Action<string> capture=delegate(string name)
            {
                if(String.IsNullOrEmpty(path)) return;
                Directory.CreateDirectory(path);
                var visual=(FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)list.Content);
                Picture(visual,list.Background,path,"planning-"+name);
            };
            Assert(Controls<CheckBox>(list).Count==10 &&
                Controls<CheckBox>(DayRows(list,"20261223")).Count==3 &&
                Controls<CheckBox>(DayRows(list,"20261225")).Count==3, "Real list differs from shared 2+8 projection");
            capture("normal-list-ru-RU");
            Click(PlanControl<Button>(list,"mode-grid"));
            Click(PlanControl<Button>(list,"day-20261225"));
            Assert(PlanControl<Grid>(list,"week-grid").ColumnDefinitions.Count==7 &&
                Controls<CheckBox>(DayRows(list,"20261225")).Count==3, "Real grid lost independent Friday occurrences");
            capture("normal-grid-ru-RU");

            AddWeekDenseRows(doc,today); ReminderStore.Save(doc);
            before=File.ReadAllText(ReminderStore.FilePath);
            Call(w,"UpdateReminderList"); Drain();
            Assert(Controls<CheckBox>(DayRows(list,"20261225")).Count==15,
                "Dense grid details lost one of the 15 open Friday occurrences");
            capture("loaded-grid-ru-RU");
            Click(PlanControl<Button>(list,"mode-list"));
            Assert(Controls<CheckBox>(list).Count==22, "Dense list differs from shared 2+20 projection");
            capture("loaded-list-ru-RU");
            Click(PlanControl<Button>(list,"next"));
            Assert(!Controls<Button>(list).Any(x=>AutomationProperties.GetAutomationId(x)=="plan-overdue"),
                "Future week exposed the current overdue carry set");
            capture("future-list-ru-RU");
            Click(PlanControl<Button>(list,"current"));
            Click(PlanControl<Button>(list,"mode-grid"));
            list.Close();Drain();
            Call(w,"ShowRemindersWindow");Drain();
            list=(Window)Get(w,"_remindersWindow");
            typeof(MainWindow).GetField("_reminderListDark",Private).SetValue(w,false);
            Click(Button(list,"Неделя"));Drain();
            Assert(PlanControl<Grid>(list,"week-grid").ColumnDefinitions.Count==7 &&
                (bool)Get(w,"_planGrid"), "Grid preference did not survive reopening");
            capture("grid-light-ru-RU");
            Assert(File.ReadAllText(ReminderStore.FilePath)==before &&
                Get(w,"_reminderAlertWindow")==null &&
                ((List<string>)Get(w,"_pendingReminderIds")).Count==0,
                "Navigating views, changing week or reopening wrote reminders / generated alerts");
        }
        finally { if(w!=null) w.Close();Now=prior; }
    }

    private static void WeekDisclosureEvidence()
    {
        DateTime prior=Now, today=new DateTime(2026,12,23);
        MainWindow w=null;
        try
        {
            Now=today.AddHours(13).AddMinutes(17);
            w=Open();
            Call(w,"ShowRemindersWindow"); Drain();
            Window list=(Window)Get(w,"_remindersWindow");
            list.Width=900; list.Height=680;
            typeof(MainWindow).GetField("_reminderListDark",Private).SetValue(w,true);
            Click(Button(list,"Неделя"));
            var scroll=(ScrollViewer)Get(w,"_reminderScroll");
            Func<string,Button> head=key=>PlanControl<Button>(list,"day-"+key);
            Action<string,int,bool> verify=delegate(string key,int count,bool expanded)
            {
                var heading=head(key);
                string expected=count==0?"":expanded?"Развёрнуто":"Свёрнуто";
                Assert(AutomationProperties.GetItemStatus(heading)==expected &&
                    AutomationProperties.GetName(heading).Contains(" · "+(count==0?"Нет дел":count.ToString())) &&
                    Controls<TextBlock>(heading).Count(t=>t.Text=="▾"||t.Text=="▸")== (count==0?0:1) &&
                    Controls<CheckBox>(DayRows(list,key)).Count==(expanded?Math.Min(count,50):0) &&
                    DayRows(list,key).IsVisible==(count>0&&expanded),
                    "Wrong disclosure state/count/arrow for "+key+" expected "+count+" "+expanded);
            };
            string path=Environment.GetEnvironmentVariable("APPSHELF_WIDGET_CI_IMAGES");
            Action<string> capture=delegate(string name)
            {
                if(String.IsNullOrEmpty(path)) return;
                Directory.CreateDirectory(path);
                list.UpdateLayout();
                var view=(FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)list.Content);
                Picture(view,list.Background,path,"planning-disclosure-"+name);
            };
            verify("20261223",0,false);
            Assert(!head("20261223").Focusable&&PlanControl<Button>(list,"add-20261223").IsEnabled,
                "Empty day must be compact without disclosure but still permit creation");
            capture("empty-week-dark");
            var doc=Live(w);
            doc.Reminders.AddRange(SharedWeekFixture(today).Reminders);
            AddWeekDenseRows(doc,today); ReminderStore.Save(doc);
            Call(w,"UpdateReminderList"); Drain();
            verify("20261223",3,true); verify("20261225",15,true);
            verify("20261221",0,false);
            var friday=head("20261225");
            var frame=(Border)((DockPanel)friday.Parent).Parent;
            var todayFrame=(Border)((DockPanel)head("20261223").Parent).Parent;
            Assert(frame.CornerRadius.TopLeft>0 && frame.BorderThickness==new Thickness(0) &&
                !Object.Equals(frame.Background,todayFrame.Background) &&
                !Object.Equals(frame.Background,Brushes.Transparent),
                "Distinct rounded neutral/current day background missing");
            var listMode=PlanControl<Button>(list,"mode-list");
            Assert(listMode.BorderThickness==new Thickness(0) && listMode.Background!=Brushes.Transparent &&
                AutomationProperties.GetItemStatus(listMode)=="Выбрано" &&
                PlanControl<Button>(list,"mode-grid").Background==Brushes.Transparent,
                "Selection must have compact rounded fill rather than underline");
            scroll.ScrollToTop(); Drain(); capture("expanded-dark");
            string unchanged=File.ReadAllText(ReminderStore.FilePath);
            Click(friday); verify("20261225",15,false); verify("20261223",3,true);
            Assert(File.ReadAllText(ReminderStore.FilePath)==unchanged,"Disclosure wrote the reminder document");
            // Also close the visible Wednesday heading so the rendered evidence
            // unmistakably shows a collapsed group, not an offscreen Friday.
            Click(head("20261223")); verify("20261223",3,false);
            scroll.ScrollToTop(); Drain(); capture("collapsed-dark");
            Click(head("20261223")); verify("20261223",3,true);
            modal=delegate(Window editor)
            {
                Assert(Controls<DatePicker>(editor).Find(p=>p.Name=="ReminderDate").SelectedDate==today.AddDays(2),
                    "Collapsed day + lost selected date");
                Controls<TextBox>(editor).Find(b=>b.Name=="ReminderTitle").Text="Новое дело пятницы";
                Click(Button(editor,"Сохранить"));
            };
            Click(PlanControl<Button>(list,"add-20261225"));
            verify("20261225",16,false);
            Assert(doc.Reminders.Any(x=>x.Title=="Новое дело пятницы"&&x.DueLocal==ReminderStore.ToValue(today.AddDays(2).AddHours(9))),
                "Adding on a collapsed day did not create the correct reminder");
            modal=delegate(Window editor){SetMove(editor,today.AddDays(2).AddHours(17));};
            PlanCommand(DayRows(list,"20261223"),"Купить молоко","move");
            verify("20261223",2,true); verify("20261225",17,false);
            Assert(!HasTitle(list,"Купить молоко"),"Move into collapsed day exposed a row");
            Click(head("20261225")); verify("20261225",17,true);
            Click(head("20261223")); verify("20261223",2,false);
            modal=delegate(Window editor){SetMove(editor,today.AddHours(18));};
            PlanCommand(DayRows(list,"20261225"),"Купить молоко","move");
            verify("20261223",3,false); verify("20261225",16,true);
            Click(head("20261223")); verify("20261223",3,true);
            Click(head("20261225")); verify("20261225",16,false);
            // Keep the scroll viewport on a week that exceeds the visible area,
            // and exercise the actual callback used after successful cloud apply.
            list.Height=360; Drain();
            scroll.Focus(); scroll.ScrollToVerticalOffset(Math.Min(60,scroll.ScrollableHeight)); Drain();
            double offset=scroll.VerticalOffset;
            Assert(offset>0,"Scroll test fixture must exceed the viewport");
            Call(w,"ReloadRemindersAfterCloudSync"); Drain();
            verify("20261225",16,false); verify("20261223",3,true);
            Assert(Math.Abs(scroll.VerticalOffset-offset)<1,"Reload reset the Week scroll position");
            // Grid must ignore the disclosure state but remember List choice.
            Click(PlanControl<Button>(list,"mode-grid"));
            Click(PlanControl<Button>(list,"day-20261225"));
            Assert(PlanControl<Grid>(list,"week-grid").ColumnDefinitions.Count==7 &&
                Controls<CheckBox>(DayRows(list,"20261225")).Count==16,
                "List disclosure leaked into grid/detail rows");
            list.Width=1190; list.Height=842; Drain();
            scroll.ScrollToTop(); Drain(); capture("grid-dark");
            Click(PlanControl<Button>(list,"mode-list")); verify("20261225",16,false);
            Click(head("20261225")); verify("20261225",16,true);
            // At minimum width with a scaled client, verify that toggles, plus
            // buttons and all row commands remain reachable after bringing each
            // into view. This avoids pretending CI controls physical DPI.
            list.Width=900; list.Height=660;
            ((FrameworkElement)list.Content).LayoutTransform=new ScaleTransform(1.25,1.25);
            Drain(); ButtonsInside(list);
            scroll.ScrollToTop(); Drain(); capture("narrow-125-expanded-dark");
            Click(head("20261225")); verify("20261225",16,false);
            Click(head("20261223")); verify("20261223",3,false);
            scroll.ScrollToTop(); Drain(); capture("narrow-125-collapsed-dark");
            typeof(MainWindow).GetField("_reminderListDark",Private).SetValue(w,false);
            Click(Button(list,"Неделя")); Drain(); verify("20261225",16,false);
            verify("20261223",3,false);
            scroll.ScrollToTop(); Drain(); capture("narrow-125-collapsed-light");
            Click(head("20261225")); verify("20261225",16,true);
            Click(head("20261223")); verify("20261223",3,true);
            scroll.ScrollToTop(); Drain(); capture("narrow-125-expanded-light");
            Assert(Get(w,"_reminderAlertWindow")==null&&((List<string>)Get(w,"_pendingReminderIds")).Count==0,
                "Disclosure, reloading or grid switch replayed a notification");
        }
        finally { modal=null; if(w!=null)w.Close(); Now=prior; }
    }

    private static void WeekWallClockDst()
    {
        // A real Windows timezone is used only as a read-only reference, never
        // installed as the runner's (or user's) local timezone. Identity follows
        // original local wall time, including spring gap, once during overlap.
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        DateTime spring = new DateTime(2026,3,8);
        DateTime autumn = new DateTime(2026,11,1);
        Assert(zone.IsInvalidTime(spring.AddHours(2)) && zone.IsAmbiguousTime(autumn.AddHours(1)),
            "Reference timezone does not contain the expected 2026 gap and overlap");
        foreach(DateTime day in new[]{spring,autumn})
        {
            var doc = new ReminderDocument();
            var root = Item("dst",true,"hourly",day.AddHours(1)); root.RepeatHours=1;
            var before=root.Copy(); doc.Reminders.Add(root);
            var plan=MainWindow.BuildWeekPlan(doc,day,day,day);
            var slots=plan.Days.Single(x=>x.Date==day).Slots;
            Assert(slots.Select(x=>x.Due.Hour).SequenceEqual(Enumerable.Range(1,23)) &&
                slots.Select(x=>ReminderStore.OccurrenceId(x.Expected,x.Due)).Distinct().Count()==23,
                "DST cadence lost a wall slot, or overlap fabricated another identity");
            Assert(slots.Count(x=>x.Due==day.AddHours(1))==1 &&
                slots.Any(x=>x.Due==day.AddHours(2) &&
                    ReminderStore.OccurrenceId(x.Expected,x.Due)==ReminderStore.OccurrenceId(root,day.AddHours(2))) &&
                slots.Any(x=>x.Due==day.AddHours(3) &&
                    ReminderStore.OccurrenceId(x.Expected,x.Due)==ReminderStore.OccurrenceId(root,day.AddHours(3))) &&
                root.SameState(before), "Gap or overlap changed original local recurrence identity/state");
        }
    }

    private static void MyDay(string language)
    {
        DateTime previous = Now, day = new DateTime(2026, 12, 14);
        Now = day.AddHours(8);
        MainWindow w = null;
        try
        {
            w = Open(language);
            string today = UiLanguage.T("Сегодня", "Today"), week = UiLanguage.T("Неделя", "Week");
            Call(w, "ToggleBottomModuleWindow", "reminders"); Drain();
            Window list = (Window)Get(w, "_remindersWindow");
            Assert(System.Windows.Automation.AutomationProperties.GetItemStatus(Button(list, today)) ==
                UiLanguage.T("Выбрано", "Selected") && Controls<CheckBox>(list).Count==0,
                "Indicator did not open an empty Today plan");

            var once = Item("once", true, "once", day.AddHours(10));
            once.Title += " · " + new string('W', 48);
            var daily = Item("daily", true, "daily", day.AddHours(9));
            var future = Item("future", true, "once", day.AddDays(1).AddHours(12));
            var late = Item("late", false, "once", day.AddDays(-1).AddHours(10));
            late.TaskCompleted = false; late.TaskSkipped = true; late.SkipReason = "dayEnded";
            var another = late.Copy(); another.Id = "late-skip"; another.Title = "Audit explicit skip";
            var yesterday = late.Copy(); yesterday.Id = "occ"; yesterday.ParentId = daily.Id;
            yesterday.Title = "Audit missed recurrence"; yesterday.OccurrenceRepeat = "daily";
            late.SkippedScheduledDueLocal = late.DueLocal;
            late.OriginalDueLocal = late.DueLocal = ReminderStore.ToValue(day.AddDays(-2).AddHours(8));
            late.ExplicitlyActive = true;
            var carried = new ReminderDocument(); carried.Reminders.Add(late);
            var lastWeek = MainWindow.BuildReminderPlan(carried,day,day.AddDays(-1));
            Assert(lastWeek.Days[5].Slots.Count==0 && lastWeek.Days[6].Slots.Single().Due==day.AddDays(-1).AddHours(10),
                "An overdue one-off was assigned to the original date instead of its effective deadline");
            Live(w).HistoryStartedLocal = ReminderStore.ToValue(day.AddDays(-7));
            Live(w).Reminders.AddRange(new[] { once, daily, future, late, another, yesterday });
            ReminderStore.Save(Live(w));
            string before = File.ReadAllText(ReminderStore.FilePath);
            Call(w, "UpdateReminderList"); Drain();
            Assert(!Controls<TextBlock>(list).Exists(x=>AutomationProperties.GetAutomationId(x)=="plan-progress") && HasTitle(list, late.Title) &&
                !HasTitle(list, yesterday.Title) && !HasTitle(list, future.Title) &&
                Controls<CheckBox>(list).Count == 4 && RepeatIcons(list).Count == 1, "Today included the wrong tasks");
            Assert(((string)PlanControl<CheckBox>(list, "check", late.Title).ToolTip).Contains("13.12.2026 10:00"),
                "Overdue lost original date");
            list.Width = list.MinWidth * 1.5; list.Height = 440 * 1.5;
            ((FrameworkElement)list.Content).LayoutTransform = new ScaleTransform(1.5, 1.5);
            Drain(); list.UpdateLayout();
            ButtonsInside(list);
            ScrollViewer viewport = (ScrollViewer)Get(w, "_reminderScroll");
            foreach (CheckBox box in Controls<CheckBox>(list))
            {
                box.BringIntoView(); Drain();
                Rect r = box.TransformToAncestor(viewport).TransformBounds(new Rect(box.RenderSize));
                Assert(r.Width >= 32 && r.Height >= 32 && r.Top >= -0.5 && r.Right <= viewport.ActualWidth + 0.5 &&
                    r.Left >= -0.5 && r.Bottom <= viewport.ActualHeight + 0.5, "Task check clipped at minimum width");
            }
            viewport.ScrollToTop(); Drain();
            Picture(list, "myday-today-" + language);
            Click(Button(list, week));
            Assert(Controls<Button>(list).FindAll(b =>
                (AutomationProperties.GetAutomationId(b) ?? "").StartsWith("plan-day-", StringComparison.Ordinal)).Count == 7 &&
                DayRows(list, "20261214").IsVisible && HasTitle(list, future.Title) && HasTitle(list, late.Title),
                "Week list does not expose all seven days and carry-over");
            Assert(!PlanControl<Button>(list, "prev").IsEnabled, "Previous week navigation must be blocked");
            ButtonsInside(list);
            Click(PlanControl<Button>(list, "next"));
            Assert(PlanControl<Button>(list, "day-20261221") != null && !HasTitle(list, late.Title),
                "Next week is missing or includes carry-over");
            Click(PlanControl<Button>(list, "current"));
            Assert(!PlanControl<Button>(list, "prev").IsEnabled, "Current week did not restore navigation");
            Assert(File.ReadAllText(ReminderStore.FilePath) == before && Get(w, "_reminderAlertWindow") == null &&
                ((List<string>)Get(w, "_pendingReminderIds")).Count == 0, "Browsing generated deliveries or wrote reminders");
            typeof(MainWindow).GetField("_remindersCanSave", Private).SetValue(w, false);
            Call(w, "UpdateReminderList"); Drain();
            Assert(!PlanControl<CheckBox>(DayRows(list, "20261214"), "check", daily.Title).IsEnabled, "Read-only plan exposed a live check");
            typeof(MainWindow).GetField("_remindersCanSave", Private).SetValue(w, true);
            Call(w, "UpdateReminderList"); Drain();
            viewport.ScrollToTop(); Drain();
            Picture(list, "myday-week-" + language);

            PlanControl<Button>(list, "day-20261215").BringIntoView(); Drain();
            CheckBox tomorrow = PlanControl<CheckBox>(DayRows(list, "20261215"), "check", daily.Title);
            Mark(tomorrow);
            string id = ReminderStore.OccurrenceId(daily, day.AddDays(1).AddHours(9));
            ReminderItem child = Live(w).Reminders.Find(x => x.Id == id);
            Assert(child != null && child.TaskCompleted == true && child.ParentId == daily.Id &&
                daily.Active && daily.DueLocal == ReminderStore.ToValue(day.AddHours(9)) &&
                daily.ExcludedSlots.Length == 1 && daily.ExcludedSlots[0] == child.DueLocal &&
                Controls<CheckBox>(DayRows(list, "20261215")).Count == 1 &&
                HasTitle(list, future.Title) && HasTitle(list, once.Title), "Tuesday details or independent Monday slot lost");
            PlanControl<Button>(list, "day-20261214").BringIntoView(); Drain();
            Assert(PlanControl<CheckBox>(DayRows(list, "20261214"), "check", daily.Title).IsChecked == false,
                "Checking Tuesday also completed Monday");
            PlanControl<Button>(list, "day-20261215").BringIntoView(); Drain();
            Assert(!child.Active && ReminderStore.IsTaskClosed(child) &&
                Controls<CheckBox>(DayRows(list, "20261215")).Count == 1, "Closed slot returned on reload");

            Click(Button(list, today));
            Mark(PlanControl<CheckBox>(list, "check", late.Title));
            PlanCommand(list, another.Title, "skip", UiLanguage.T("Пропустить напоминание", "Skip reminder"));
            Assert(late.TaskCompleted == true && late.SkipReason == null && late.DueLocal == ReminderStore.ToValue(day.AddDays(-1).AddHours(10)) &&
                another.TaskSkipped && another.SkipReason == "manual" && !HasTitle(list, late.Title) && !HasTitle(list, another.Title) &&
                Controls<CheckBox>(list).Count==2, "Overdue status or attribution incorrect");
            using (FileStream locked = new FileStream(ReminderStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int errors = Errors;
                Mark(PlanControl<CheckBox>(list, "check", once.Title));
                Assert(Errors == errors + 1 && once.Active && PlanControl<CheckBox>(list, "check", once.Title).IsChecked == false,
                    "Failed save left a phantom check");
            }
            var oldDay = MainWindow.BuildReminderPlan(Live(w), day, null).Days[0].Slots.Find(s => s.Expected.Id == once.Id);
            Now = Now.AddDays(1);
            Assert(!(bool)Call(w, "ApplyReminderTaskActionsCore", new[] { oldDay.Expected }, "complete", DateTime.MinValue,
                true, oldDay, false) && once.Active, "Click from yesterday was accepted");
            Now = Now.AddDays(-1);
            Mark(PlanControl<CheckBox>(list, "check", once.Title));
            Assert(Controls<CheckBox>(list).Count==1 && !HasTitle(list, once.Title), "Completed one-off visible in Today");
            var snapshot = MainWindow.BuildReminderPlan(Live(w), day, null).Days[0].Slots[0];
            Mark(PlanControl<CheckBox>(list, "check", daily.Title));
            Assert(daily.DueLocal == ReminderStore.ToValue(day.AddDays(2).AddHours(9)) && !child.Active && daily.Active &&
                Controls<CheckBox>(list).Count==0, "Series advanced past the wrong occurrence");
            Assert(!(bool)Call(w, "ApplyReminderTaskActionsCore", new[] { snapshot.Expected }, "complete", DateTime.MinValue,
                true, snapshot, false), "Stale click completed the next slot");
            Click(Button(list, UiLanguage.T("Все", "All")));
            Assert(HasTitle(list, future.Title) && HasTitle(list, once.Title) &&
                ManagedAction(ManagedCards(list).Single(x => Object.Equals(x.Tag, once.Id)), "toggle").IsEnabled,
                "Completed one-off must support reactivation");
            list.Close(); Call(w, "ToggleBottomModuleWindow", "reminders"); Drain();
            list = (Window)Get(w, "_remindersWindow");
            Assert(ManagedCards(list).Count > 0, "Closing the list forgot the selected section");
            Click(Button(list, today));
            string warning; bool safe;
            var persisted = ReminderStore.Load(out warning, out safe);
            Assert(safe && ReminderStore.IsTaskCompleted(persisted.Reminders.Find(x => x.Id == id)) &&
                Controls<CheckBox>(list).Count==0 &&
                Get(w, "_reminderAlertWindow") == null && ((List<string>)Get(w, "_pendingReminderIds")).Count == 0,
                "Reopen lost checked status, changed an independent slot, or replayed a notification");
        }
        finally { if (w != null) w.Close(); Now = previous; }
    }
    private static void SetMove(Window d, DateTime target)
    {
        Controls<DatePicker>(d)[0].SelectedDate = target.Date;
        Controls<ReminderTimePicker>(d)[0].SetTime(target.TimeOfDay);
        Drain();
        Click(Button(d, UiLanguage.T("Перенести", "Reschedule")));
    }
    private static void PlanMove(string language)
    {
        DateTime previous = Now, day = new DateTime(2026, 12, 14);
        MainWindow w = null;
        Now = day.AddHours(9);
        try
        {
            w = Open(language);
            DateTime initial = day.AddDays(-1).AddHours(10), target = day.AddDays(1).AddHours(13).AddMinutes(35);
            var series = Item("weekly-review", true, "daily", day.AddHours(10));
            series.SyncAnchorLocal = ReminderStore.ToValue(initial.AddDays(-1));
            var missed = Item(ReminderStore.OccurrenceId(series, initial), false, "once", initial);
            missed.ParentId = series.Id; missed.OriginalDueLocal = missed.DueLocal; missed.OccurrenceRepeat = "daily";
            missed.TaskCompleted = false; missed.Active = true; missed.Snoozed = true;
            missed.DueLocal = ReminderStore.ToValue(day.AddHours(9).AddMinutes(30));
            var manual = Item(ReminderStore.OccurrenceId(series, initial.AddDays(-1)), false, "once", initial.AddDays(-1));
            manual.ParentId = series.Id; manual.OccurrenceRepeat = "daily"; manual.OriginalDueLocal = manual.DueLocal;
            manual.TaskCompleted = false; manual.TaskSkipped = true; manual.SkipReason = "manual";
            var late = Item("late-one", false, "once", initial);
            late.TaskCompleted = false; late.TaskSkipped = true; late.SkipReason = "dayEnded";
            var original = series.Copy(); var preserved = manual.Copy();
            Live(w).HistoryStartedLocal = ReminderStore.ToValue(day.AddDays(-8));
            Live(w).Reminders.AddRange(new[] { series, missed, manual, late });
            ReminderStore.Save(Live(w));
            string before = File.ReadAllText(ReminderStore.FilePath);
            Assert(!before.Contains("movedByUser"), "A legacy profile gained a move without user action");

            Call(w, "ShowRemindersWindow"); Drain();
            var list = (Window)Get(w, "_remindersWindow");
            string onceMove = UiLanguage.T("Перенести…", "Move…");
            string oneOccurrence = UiLanguage.T("Перенести…", "Move…");
            modal = delegate(Window dialog)
            {
                SetMove(dialog, Now.AddMinutes(-1));
                Assert(dialog.IsVisible, "Accepted a past move");
                Click(Button(dialog, UiLanguage.T("Отмена", "Cancel")));
            };
            PlanCommand(list, late.Title, "move", onceMove);
            Assert(File.ReadAllText(ReminderStore.FilePath) == before, "Cancelling wrote the reminder");
            int errors = Errors;
            using (var locked = new FileStream(ReminderStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                modal = delegate(Window dialog) { SetMove(dialog, target); Assert(dialog.IsVisible, "Save error closed move"); };
                PlanCommand(list, late.Title, "move", onceMove);
            }
            Assert(Errors == errors + 1 && late.TaskSkipped && !late.Active && !late.MovedByUser &&
                File.ReadAllText(ReminderStore.FilePath) == before,
                "Failed move changed memory, storage or its provenance");
            modal = delegate(Window dialog) { SetMove(dialog, target); };
            PlanCommand(list, late.Title, "move", onceMove);
            Assert(late.Active && !late.TaskSkipped && late.SkipReason == null && late.MovedByUser &&
                late.OriginalDueLocal == ReminderStore.ToValue(initial) && late.DueLocal == ReminderStore.ToValue(target) &&
                !HasTitle(list, late.Title), "One-off was not rearmed at the chosen date/time");
            Assert(!File.ReadAllText(ReminderStore.FilePath).Contains("timeChanges"),
                "A new move created an archive of past changes");
            Click(Button(list, UiLanguage.T("Неделя", "Week")));
            Assert(!PlanControl<Button>(list, "prev").IsEnabled && !HasTitle(list, manual.Title) &&
                manual.SameState(preserved), "Past navigation or manual skip was revived");
            PlanControl<Button>(list, "day-20261214").BringIntoView(); Drain();
            var slot = MainWindow.BuildReminderPlan(Live(w), day, day).Days[0].Slots.Single(x=>x.Expected.Id==missed.Id);
            modal = ConfirmCrossingMove(target, "10:00");
            PlanCommand(list, missed.Title, "move", oneOccurrence);
            Assert(missed.Active && missed.TaskCompleted == false && !missed.TaskSkipped && missed.MovedByUser &&
                missed.DueLocal == ReminderStore.ToValue(target) && missed.OriginalDueLocal == ReminderStore.ToValue(initial) &&
                missed.Id == ReminderStore.OccurrenceId(series, initial) && series.SameState(original) &&
                manual.SameState(preserved) && Live(w).Reminders.Count == 4, "Changed another slot or the series");
            Assert(!(bool)Call(w, "ApplyReminderTaskActionsCore", new[] { slot.Expected }, "reschedule", target.AddMinutes(1),
                true, slot, false) && missed.DueLocal == ReminderStore.ToValue(target), "Stale move succeeded");
            var action = ReminderSlotAction.Project(missed, series, initial);
            string wire = action.Encode();
            var decoded = ReminderSlotAction.Decode(new ReminderSyncEnvelope { RecordId = missed.Id, Payload = wire });
            Assert(!wire.Contains("movedByUser") && decoded != null && decoded.State == "moved" &&
                decoded.Effective == missed.DueLocal && decoded.Original == missed.OriginalDueLocal && decoded.Series == series.Id,
                "v1 move identity or payload changed");
            var peer = new ReminderDocument();
            var peerSeries = series.Copy();
            peer.Reminders.Add(peerSeries);
            Assert(decoded.Install(peer, peerSeries, null) && decoded.Install(peer, peerSeries, peer.Reminders[1]) &&
                peer.Reminders.Count == 2 && peerSeries.SameState(original) && peer.Reminders[1].Id == missed.Id &&
                ReminderSlotAction.Project(peer.Reminders[1], peerSeries, initial).State == "moved",
                "Receiving the same move duplicated it or changed its schedule");
            string db = Path.Combine(Artifacts, "reschedule-" + language + ".sqlite");
            SqliteReminderStore.CreateFromJson(ReminderStore.FilePath, db);
            string warning; bool safe;
            var persisted = new SqliteReminderStore(db).Load(out warning, out safe);
            Assert(safe && warning == null && persisted.Reminders.Count == 4 &&
                persisted.Reminders.Find(x => x.Id == missed.Id).SameState(missed) &&
                persisted.Reminders.Find(x => x.Id == late.Id).SameState(late) &&
                persisted.Reminders.Find(x => x.Id == manual.Id).SameState(preserved),
                "Legacy JSON to SQLite migration changed plan actions");

            // Before the delivery tick, the due slot still belongs to the live
            // series. Moving it must advance the cursor exactly once.
            Now = day.AddHours(10).AddMinutes(1);
            Click(Button(list, UiLanguage.T("Сегодня", "Today")));
            PlanCommand(list, series.Title, "move", onceMove);
            string id = ReminderStore.OccurrenceId(series, day.AddHours(10));
            var detached = Live(w).Reminders.Find(x => x.Id == id);
            Assert(detached != null && detached.Active && detached.MovedByUser && detached.ParentId == series.Id &&
                series.DueLocal == ReminderStore.ToValue(day.AddDays(1).AddHours(10)) && series.Repeat == "daily" &&
                !series.MovedByUser && Get(w, "_reminderAlertWindow") == null &&
                ((List<string>)Get(w, "_pendingReminderIds")).Count == 0, "Move replayed an alert or broke the cursor");
        }
        finally { modal = null; if (w != null) w.Close(); Now = previous; }
    }
    private sealed class PlanningCloud : IReminderSyncObjectStore
    {
        private readonly Dictionary<string, string> records = new Dictionary<string, string>(StringComparer.Ordinal);
        public IList<string> ListNames()
        {
            List<string> names = new List<string>(records.Keys);
            names.Sort(StringComparer.Ordinal);
            return names;
        }
        public string Read(string name) { return records[name]; }
        public void CreateIfAbsent(string name, string content)
        {
            string value;
            if (records.TryGetValue(name, out value))
            {
                if (content != value) throw new IOException("Already exists");
            }
            else records.Add(name, content);
        }
    }

    private static void CheckPlanningWire(ReminderItem original, ReminderItem rule, ReminderItem moved,
        ReminderItem skipped, string language)
    {
        string db = Path.Combine(Artifacts, "plan-wire-" + language + ".sqlite");
        var seed = new ReminderDocument();
        seed.Reminders.Add(original.Copy());
        SqliteReminderStore.Create(db, seed);
        var store = new SqliteReminderStore(db);
        var cloud = new PlanningCloud();
        var client = new ReminderSyncClient(store, cloud);
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(Artifacts, "plan-wire-before-" + language + ".sqlite")));
        client.Synchronize();
        var baseline = new HashSet<string>(cloud.ListNames(), StringComparer.Ordinal);
        Assert(baseline.Count == 2, "Expect a room marker and exactly one series event");
        long revision;
        ReminderDocument live = store.ReadSnapshot(out revision);
        live.Reminders[0] = rule.Copy();
        live.Reminders.Add(moved.Copy());
        live.Reminders.Add(skipped.Copy());
        store.Save(live);
        var pass = client.Synchronize();
        Assert(pass.Uploaded == 2 && pass.ConflictCount == 0, "Two independent occurrence actions expected");
        Dictionary<string, ReminderSlotAction> actions = new Dictionary<string, ReminderSlotAction>(StringComparer.Ordinal);
        foreach (string name in cloud.ListNames())
        {
            if (baseline.Contains(name)) continue;
            var change = ReminderSyncEnvelope.Decode(name, cloud.Read(name));
            Assert(change.Collection == "reminder_occurrences" && change.SchemaVersion == 1,
                "Moving or skipping one occurrence published a series update");
            var action = ReminderSlotAction.Decode(change);
            Assert(action != null && action.Series == original.Id, "Could not decode v1 PocketHub action");
            actions.Add(action.Id, action);
        }
        Assert(actions.Count == 2 && actions[moved.Id].State == "moved" &&
            actions[moved.Id].Effective == moved.DueLocal && actions[moved.Id].Original == moved.OriginalDueLocal &&
            actions[skipped.Id].State == "skipped" && actions[skipped.Id].Effective == null &&
            actions[skipped.Id].Original == skipped.OriginalDueLocal, "Published slot IDs, anchors or states changed");
        Assert(client.Synchronize().Uploaded == 0, "Repeat sync resent an unchanged schedule");
    }

    private static ReminderSyncEnvelope SlotRevision(ReminderSlotAction action, string author, long counter,
        ReminderSyncEnvelope previous, string at)
    {
        return new ReminderSyncEnvelope { Collection = "reminder_occurrences", RecordId = action.Id,
            DeviceId = author, Counter = counter, SchemaVersion = 1, Payload = action.WithOrigin(previous, at).Encode() };
    }

    private static void OccurrenceSameDeadlineKind()
    {
        DateTime date = DateTime.Now.Date.AddDays(2).AddHours(8);
        string origin = ReminderStore.ToValue(date), at = ReminderStore.ToValue(date.AddDays(-2));
        string effective = ReminderStore.ToValue(date.AddDays(1).AddHours(2));
        const string seriesId = "same-deadline-kind-series";
        var seed = new ReminderDocument();
        seed.Reminders.Add(Item(seriesId, true, "daily", date));
        string db = Path.Combine(Artifacts, "same-deadline-kind.sqlite");
        SqliteReminderStore.Create(db, seed);
        var store = new SqliteReminderStore(db);
        var cloud = new PlanningCloud();
        var client = new ReminderSyncClient(store, cloud);
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(Artifacts, "same-deadline-kind-before.sqlite")));
        client.Synchronize();

        string id = ReminderStore.OccurrenceId(seed.Reminders[0], date);
        var move = new ReminderSlotAction { Id = id, Series = seriesId, Original = origin,
            State = "moved", Effective = effective };
        var snooze = new ReminderSlotAction { Id = id, Series = seriesId, Original = origin,
            State = "snoozed", Effective = effective };
        Assert(!ReminderSlotAction.Same(move,snooze), "Equal effective times must not collapse different intents");
        var first = SlotRevision(move,"peer-a",100,null,at);
        cloud.CreateIfAbsent(first.ObjectName(),first.Encode());
        Assert(client.Synchronize().ConflictCount == 0, "Initial move failed");
        long revision;
        var before = store.ReadSnapshot(out revision);
        var root = before.Reminders.Find(x => x.Id == seriesId);
        Assert(before.Reminders.Find(x => x.Id == id).MovedByUser, "Initial move was not materialized as a move");

        var later = SlotRevision(snooze,"peer-b",101,first,at);
        cloud.CreateIfAbsent(later.ObjectName(),later.Encode());
        Assert(client.Synchronize().ConflictCount == 0, "Causally later snooze at the same time must not conflict");
        var after = store.ReadSnapshot(out revision);
        var row = after.Reminders.Find(x => x.Id == id);
        Assert(row != null && !row.MovedByUser && row.Snoozed && row.DueLocal == effective &&
            !row.PendingAlert && after.Reminders.Count == 2 && root.SameState(after.Reminders.Find(x => x.Id == seriesId)),
            "Causal kind update changed the deadline, pending delivery, parent schedule or occurrence count");

        var sibling = SlotRevision(move,"peer-c",102,first,at);
        cloud.CreateIfAbsent(sibling.ObjectName(),sibling.Encode());
        Assert(client.Synchronize().ConflictCount == 1 &&
            !store.ReadSnapshot(out revision).Reminders.Find(x => x.Id == id).MovedByUser,
            "Independent same-time different intents must be offered as a genuine conflict");
        var keep = client.ResolveConflict(id,true,sibling.ObjectName());
        Assert(keep.Status == "resolved" && keep.Pass.ConflictCount == 0 &&
            !store.ReadSnapshot(out revision).Reminders.Find(x => x.Id == id).MovedByUser,
            "Keep local lost the chosen intent, or failed to converge");
        var another = SlotRevision(move,"peer-c",1000,sibling,at);
        cloud.CreateIfAbsent(another.ObjectName(),another.Encode());
        Assert(client.Synchronize().ConflictCount == 1, "A fresh independent fork must not silently overwrite local choice");
        var useCloud = client.ResolveConflict(id,false,another.ObjectName());
        after = store.ReadSnapshot(out revision);
        row = after.Reminders.Find(x => x.Id == id);
        Assert(useCloud.Status == "resolved" && useCloud.Pass.ConflictCount == 0 && row.MovedByUser &&
            row.DueLocal == effective && !row.PendingAlert && after.Reminders.Count == 2 &&
            root.SameState(after.Reminders.Find(x => x.Id == seriesId)) &&
            !store.HasPendingChanges() && client.Synchronize().ConflictCount == 0,
            "Use cloud changed another slot or left a duplicate/uncleared conflict");
    }

    private static void OccurrenceTwoMovedSlots()
    {
        var today = new DateTime(2026, 12, 18);
        var previousSlot = today.AddDays(-1).AddHours(8);
        var nextSlot = today.AddHours(8);
        var series = Item("two-moved-series", true, "daily", nextSlot);
        series.Title = "Книга 10 мин";
        var earlier = Item(ReminderStore.OccurrenceId(series, previousSlot), true, "once", today.AddHours(16).AddMinutes(11));
        var current = Item(ReminderStore.OccurrenceId(series, nextSlot), true, "once", today.AddHours(14).AddMinutes(41));
        foreach(var occurrence in new[] { earlier, current })
        {
            occurrence.Title=series.Title; occurrence.ParentId=series.Id; occurrence.OccurrenceRepeat="daily";
            occurrence.Snoozed=true; occurrence.MovedByUser=true;
        }
        earlier.OriginalDueLocal=ReminderStore.ToValue(previousSlot);
        current.OriginalDueLocal=ReminderStore.ToValue(nextSlot);
        var doc = new ReminderDocument();
        doc.Reminders.AddRange(new[] { series, earlier, current });
        var plan = MainWindow.BuildReminderPlan(doc,today,null,today.AddHours(11));
        Assert(plan.Days[0].Slots.Count==2 && plan.Days[0].Slots[0].Expected.Id==current.Id &&
            plan.Days[0].Slots[1].Expected.Id==earlier.Id &&
            MainWindow.PlanOriginalSlot(plan.Days[0].Slots[0])==nextSlot &&
            MainWindow.PlanOriginalSlot(plan.Days[0].Slots[1])==previousSlot,
            "Two moved dates from one series must remain separate while suppressing a third projected same-slot row");
    }

    private static void OccurrenceProvenance()
    {
        MainWindow w = null;
        DateTime previous = Now;
        DateTime day = new DateTime(2026, 12, 18);
        Now = day.AddHours(8);
        try
        {
            w = Open(UiLanguage.Russian);
            var series = Item("book", true, "daily", day.AddHours(18));
            series.Title = "Книга 10 мин";
            DateTime original = day.AddDays(-1).AddHours(18);
            var moved = Item(ReminderStore.OccurrenceId(series, original), true, "once", day.AddHours(20));
            moved.Title = series.Title;
            moved.ParentId = series.Id;
            moved.OccurrenceRepeat = series.Repeat;
            moved.OriginalDueLocal = ReminderStore.ToValue(original);
            moved.Snoozed = true;
            moved.MovedByUser = true;
            var again = moved.Copy();
            again.DueLocal = ReminderStore.ToValue(day.AddHours(21));
            again.MovedByUser = false;
            var twice = new MainWindow.PlanSlot { Expected = again, Due = day.AddHours(21) };
            Assert(MainWindow.PlanOriginLabel(twice, true) == "Отложено с 17.12, 18:00",
                "Repeated changes must retain the original schedule");
            again.TaskSkipped = true;
            DateTime effective;
            Assert(!MainWindow.TryPlanEffectiveTime(twice, out effective),
                "An imported skip with no effective time must not invent a deadline");
            again.SkippedScheduledDueLocal = again.DueLocal;
            Assert(MainWindow.TryPlanEffectiveTime(twice, out effective) && effective == day.AddHours(21),
                "A local skip must retain its actual deadline separately from the original");
            var unknown = Item("unknown", true, "once", day.AddHours(22));
            unknown.Snoozed = true; // Legacy without a trustworthy original.
            var snoozed = Item("snoozed", true, "once", day.AddHours(14).AddMinutes(5));
            snoozed.Snoozed = true;
            snoozed.OriginalDueLocal = ReminderStore.ToValue(day.AddHours(14));
            var doc = Live(w);
            doc.Reminders.Add(series);
            doc.Reminders.Add(moved);
            doc.Reminders.Add(unknown);
            doc.Reminders.Add(snoozed);
            ReminderStore.Save(doc);
            string unmodified = File.ReadAllText(ReminderStore.FilePath);
            var slots = MainWindow.BuildReminderPlan(doc, day, null, Now).Days[0].Slots;
            Assert(slots.Count == 4 && slots.FindAll(x => x.Expected.Title == series.Title).Count == 2,
                "A displaced series slot and its independent plan must not be combined by name");
            Assert(MainWindow.PlanOriginalSlot(slots.Find(x => x.Expected.Id == "unknown")) == null,
                "Legacy snoozed record without an original must stay unknown");
            Call(w, "ShowRemindersWindow"); Drain();
            var list = (Window)Get(w, "_remindersWindow");
            list.Width = 680; list.UpdateLayout(); Drain();
            var originLabels = Controls<TextBlock>(list).FindAll(t =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(t) == "plan-origin");
            Assert(originLabels.Count == 2 && originLabels.Exists(x => x.Text == "Перенесено с 17 декабря, 18:00") &&
                originLabels.Exists(x => x.Text == "Отложено с 14:00") &&
                originLabels.TrueForAll(x => x.TextTrimming == TextTrimming.CharacterEllipsis &&
                    Object.Equals(x.ToolTip, x.Text)),
                "Only verified origins should appear, one compact line with a complete tooltip");
            string evidence = Environment.GetEnvironmentVariable("APPSHELF_REMINDER_PROVENANCE_CI");
            if (!String.IsNullOrEmpty(evidence)) Directory.CreateDirectory(evidence);
            TextBlock movedOrigin = originLabels.Find(x => x.Text.StartsWith("Перенесено",StringComparison.Ordinal));
            foreach (bool narrow in new[] { false, true })
            {
                list.Width = narrow ? list.MinWidth : 680;
                list.UpdateLayout(); Drain();
                string full = "Перенесено с 17 декабря, 18:00";
                Assert(movedOrigin.Text == (narrow ? "Перенесено с 17.12, 18:00" : full) &&
                    Object.Equals(movedOrigin.ToolTip,full) && AutomationProperties.GetName(movedOrigin)==full,
                    "Narrow date must include both day and time; full date stays in tooltip and accessibility text");
                var formatted = new FormattedText(movedOrigin.Text,System.Globalization.CultureInfo.GetCultureInfo("ru-RU"),
                    movedOrigin.FlowDirection,new Typeface(movedOrigin.FontFamily,movedOrigin.FontStyle,
                    movedOrigin.FontWeight,movedOrigin.FontStretch),movedOrigin.FontSize,movedOrigin.Foreground,
                    VisualTreeHelper.GetDpi(movedOrigin).PixelsPerDip);
                Assert(formatted.WidthIncludingTrailingWhitespace<=movedOrigin.ActualWidth+0.5,
                    "The compact source date is still ellipsized");
                if (!String.IsNullOrEmpty(evidence))
                {
                    FrameworkElement visual = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)list.Content);
                    Picture(visual, list.Background, evidence, narrow ? "today-origin-narrow" : "today-origin-wide");
                }
            }
            list.Width = 680; list.UpdateLayout(); Drain();
            Border movedCard = Controls<Border>(list).Find(x => Object.Equals(x.Tag, moved.Id));
            Assert(movedCard != null, "The detached occurrence must retain its stable row identity");
            Button menu = PlanControl<Button>(movedCard, "more", series.Title);
            Click(menu);
            MenuItem details = PlanMenuItem(menu.ContextMenu, "details");
            Assert(details != null && menu.ContextMenu.IsOpen && Object.ReferenceEquals(movedCard.ContextMenu, menu.ContextMenu),
                "Details must be reachable both from the ellipsis and the row context menu");
            modal = delegate(Window dialog)
            {
                var lines = Controls<TextBlock>(dialog);
                Assert(lines.Exists(x => x.Text == "Исходное время: 17 декабря 2026, 18:00") &&
                    lines.Exists(x => x.Text == "Текущее время срабатывания: 18 декабря 2026, 20:00") &&
                    !lines.Exists(x => x.Text.Contains("история") || x.Text.Contains("→")),
                    "Details must show real original/effective times without inventing prior actions");
                if (!String.IsNullOrEmpty(evidence))
                {
                    dialog.UpdateLayout(); Drain();
                    FrameworkElement visual = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)dialog.Content);
                    Picture(visual, dialog.Background, evidence, "occurrence-details");
                }
                Click(Button(dialog, "Закрыть"));
            };
            menu.ContextMenu.IsOpen = false;
            details.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Drain();
            Assert(File.ReadAllText(ReminderStore.FilePath) == unmodified, "Opening details changed the store");
            ReminderItem unchanged = series.Copy();
            Click(menu);
            var skipAction = PlanMenuItem(menu.ContextMenu, "skip");
            Assert(skipAction != null && skipAction.IsEnabled, "Missing skip for moved slot");
            menu.ContextMenu.IsOpen = false;
            skipAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            Assert(moved.TaskSkipped && series.SameState(unchanged) && !snoozed.TaskSkipped &&
                doc.Reminders.FindAll(x => x.Id == moved.Id).Count == 1,
                "Skip must target only the selected moved slot, not its series or neighbors");
            Assert(!MainWindow.BuildReminderPlan(doc,day,null,Now).Days[0].Slots.Exists(x=>x.Expected.Id==moved.Id),
                "Skipped occurrence retained a user-visible history");
            var snoozedSlot = MainWindow.BuildReminderPlan(doc, day, null, Now).Days[0].Slots
                .Find(x => x.Expected.Id == snoozed.Id);
            Assert((bool)Call(w, "ApplyReminderTaskActionsCore", new[] { snoozedSlot.Expected },
                "reschedule", day.AddHours(14).AddMinutes(10), true, snoozedSlot, true),
                "Second intentional postponement did not save");
            Assert(snoozed.OriginalDueLocal == ReminderStore.ToValue(day.AddHours(14)) &&
                snoozed.DueLocal == ReminderStore.ToValue(day.AddHours(14).AddMinutes(10)) &&
                !File.ReadAllText(ReminderStore.FilePath).Contains("timeChanges"),
                "Second postponement must retain just the original slot and current deadline");
            string warning; bool safe;
            var reloaded = ReminderStore.Load(out warning, out safe).Reminders.Find(x => x.Id == snoozed.Id);
            Assert(safe && reloaded != null && reloaded.SameState(snoozed),
                "Current move did not survive serialization");
            string db = Path.Combine(Path.GetDirectoryName(ReminderStore.FilePath), "time-change-probe.db");
            SqliteReminderStore.CreateFromJson(ReminderStore.FilePath, db);
            reloaded = new SqliteReminderStore(db).Load(out warning, out safe).Reminders.Find(x => x.Id == snoozed.Id);
            Assert(safe && reloaded != null && reloaded.SameState(snoozed),
                "Existing SQLite/JSON migration did not preserve the current deadline");
        }
        finally
        {
            modal = null;
            if (w != null) w.Close();
            Now = previous;
        }
    }

    private static void WeekPlanning(string language)
    {
        DateTime previous = Now, day = new DateTime(2026, 12, 14);
        DateTime tuesday = day.AddDays(1), wednesday = day.AddDays(2), thursday = day.AddDays(3);
        Now = day.AddHours(8);
        MainWindow w = null;
        try
        {
            w = Open(language);
            var series = Item("training", true, "daily", day.AddHours(9));
            var original = series.Copy();
            string schema = ReminderSyncSeries.Project(series).Encode();
            var once = Item("one-date", true, "once", tuesday.AddHours(13));
            var doc = Live(w);
            doc.HistoryStartedLocal = ReminderStore.ToValue(day.AddDays(-5));
            doc.Reminders.Add(series);
            doc.Reminders.Add(once);
            for (int i = 0; i < 17; i++)
                doc.Reminders.Add(Item("extra-" + i, true, "once", tuesday.AddHours(10).AddMinutes(i)));
            doc.Reminders[4].Title = UiLanguage.T("Длинное напоминание для проверки: ", "A long reminder to check wrapping: ") +
                new string('W', 70);
            ReminderStore.Save(doc);
            string unmodified = File.ReadAllText(ReminderStore.FilePath);
            Call(w, "ShowRemindersWindow"); Drain();
            var list = (Window)Get(w, "_remindersWindow");
            Assert(PlanControl<TextBlock>(list, "date").FontSize >= 20 &&
                !Controls<StackPanel>(list).Exists(p =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(p) == "plan-rail"),
                "Today must be a compact list without a hidden sidebar");
            Click(Button(list, UiLanguage.T("Неделя", "Week")));
            Assert(Controls<Button>(list).Count(x => (AutomationProperties.GetAutomationId(x) ?? "").StartsWith("plan-day-")) == 7 &&
                DayRows(list, "20261215").IsVisible && File.ReadAllText(ReminderStore.FilePath) == unmodified,
                "Seven day headings or read-only projection missing");
            var scroll = (ScrollViewer)Get(w, "_reminderScroll");
            Button add = PlanControl<Button>(list, "add-20261215");
            foreach (double scale in new[] { 1.25, 1.5 })
            {
                list.Width = 900; list.Height = 600;
                ((FrameworkElement)list.Content).LayoutTransform = new ScaleTransform(scale, scale);
                Drain(); list.UpdateLayout();
                Assert(scroll.ScrollableHeight > 0, "Dense weekly list does not scroll");
                scroll.ScrollToBottom(); Drain();
                Assert(scroll.VerticalOffset > 0 && add.IsVisible, "The weekly list is clipped");
                ButtonsInside(list);
                foreach (Button menu in Controls<Button>(scroll))
                {
                    if (System.Windows.Automation.AutomationProperties.GetAutomationId(menu) != "plan-more") continue;
                    menu.BringIntoView(); Drain();
                    Rect bounds = menu.TransformToAncestor(scroll).TransformBounds(new Rect(menu.RenderSize));
                    Assert(bounds.Left >= 0 && bounds.Right <= scroll.ActualWidth + 0.5 &&
                        bounds.Top >= -0.5 && bounds.Bottom <= scroll.ActualHeight + 0.5,
                        "Clipped row actions at width 900 and scale " + scale);
                }
            }
            scroll.ScrollToTop(); Drain();
            var rows = DayRows(list, "20261215");
            TextBlock time = PlanControl<TextBlock>(rows, "time", "09:00");
            TextBlock title = Controls<TextBlock>(rows).Find(t => t.Text == series.Title);
            CheckBox mark = PlanControl<CheckBox>(rows, "check", series.Title);
            Assert(time.TransformToAncestor(rows).TransformBounds(new Rect(time.RenderSize)).Right <=
                title.TransformToAncestor(rows).TransformBounds(new Rect(title.RenderSize)).Left &&
                title.TransformToAncestor(rows).TransformBounds(new Rect(title.RenderSize)).Left <
                mark.TransformToAncestor(rows).TransformBounds(new Rect(mark.RenderSize)).Left,
                "Time, title and checkmark lost their distinct columns");
            Picture(list, "planning-week-list-" + language);
            Click(PlanControl<Button>(list, "mode-grid"));
            Assert(PlanControl<Grid>(list, "week-grid").ColumnDefinitions.Count == 7 &&
                !PlanControl<Button>(list, "prev").IsEnabled, "Grid must have seven columns and retain current week");
            Click(PlanControl<Button>(list, "day-20261215"));
            Assert(Controls<CheckBox>(DayRows(list, "20261215")).Count == 19, "Grid selection lost dense day rows");
            Picture(list, "planning-week-grid-" + language);
            Click(PlanControl<Button>(list, "mode-list"));
            add = PlanControl<Button>(list, "add-20261215");

            modal = delegate(Window editor)
            {
                Assert(Controls<DatePicker>(editor).Find(p => p.Name == "ReminderDate").SelectedDate == tuesday,
                    "Adding from a future day silently used today");
                Controls<TextBox>(editor).Find(b => b.Name == "ReminderTitle").Text = "Planned for Tuesday";
                Click(Button(editor, UiLanguage.T("Сохранить", "Save")));
            };
            Click(add);
            var created = doc.Reminders.Find(x => x.Title == "Planned for Tuesday");
            Assert(created != null && created.DueLocal == ReminderStore.ToValue(tuesday.AddHours(9)) &&
                HasTitle(list, created.Title), "The new reminder was not saved on the selected date");
            modal = delegate(Window editor)
            {
                Assert(editor.Title.EndsWith(UiLanguage.T("Редактирование серии", "Edit series")) &&
                    Controls<DatePicker>(editor).Find(p => p.Name == "ReminderDate").SelectedDate == day &&
                    (string)((ComboBoxItem)Controls<ComboBox>(editor).Find(b => b.Name == "ReminderRepeat").SelectedItem).Tag == "daily",
                    "Edit series opened the selected occurrence instead of the entire rule");
                Click(Button(editor, UiLanguage.T("Отмена", "Cancel")));
            };
            PlanCommand(DayRows(list, "20261215"), series.Title, "edit-series", UiLanguage.T("Редактировать серию", "Edit series"));
            modal = delegate(Window editor)
            {
                Assert(editor.Title.EndsWith(UiLanguage.T("Редактирование", "Edit reminder")) &&
                    Controls<DatePicker>(editor).Find(p => p.Name == "ReminderDate").SelectedDate == tuesday,
                    "One-off opened a series editor");
                Click(Button(editor, UiLanguage.T("Отмена", "Cancel")));
            };
            PlanCommand(list, once.Title, "edit", UiLanguage.T("Редактировать напоминание", "Edit reminder"));

            string move = UiLanguage.T("Перенести…", "Move…");
            modal = delegate(Window editor)
            {
                TimeSpan prefill;
                Assert(Controls<DatePicker>(editor)[0].SelectedDate == tuesday &&
                    Controls<ReminderTimePicker>(editor)[0].TryGetTime(out prefill) && prefill==TimeSpan.FromHours(9),
                    "The later slot's exact date and time were not preselected");
                SetMove(editor, tuesday.AddHours(9));
            };
            PlanCommand(DayRows(list, "20261215"), series.Title, "move", move);
            Assert(series.SameState(original) && doc.Reminders.Find(x => x.ParentId == series.Id) == null,
                "Confirming an unchanged future time detached a slot");
            DateTime target = thursday.AddHours(17).AddMinutes(35);
            modal = ConfirmCrossingMove(target, "09:00");
            PlanCommand(DayRows(list, "20261215"), series.Title, "move", move);
            string movedId = ReminderStore.OccurrenceId(series, tuesday.AddHours(9));
            ReminderItem moved = doc.Reminders.Find(x => x.Id == movedId);
            Assert(moved != null && moved.Active && moved.OriginalDueLocal == ReminderStore.ToValue(tuesday.AddHours(9)) &&
                moved.DueLocal == ReminderStore.ToValue(target) && moved.ParentId == series.Id &&
                !Controls<TextBlock>(DayRows(list, "20261215")).Any(t => t.Text == series.Title) && series.DueLocal == original.DueLocal,
                "Future move changed the series cursor or left the original future slot in the list");
            PlanControl<Button>(list, "day-20261216").BringIntoView(); Drain();
            PlanCommand(DayRows(list, "20261216"), series.Title, "skip", UiLanguage.T("Пропустить это срабатывание", "Skip this occurrence"));
            string skippedId = ReminderStore.OccurrenceId(series, wednesday.AddHours(9));
            ReminderItem skipped = doc.Reminders.Find(x => x.Id == skippedId);
            Assert(skipped != null && skipped.TaskSkipped && skipped.SkipReason == "manual" &&
                skipped.OriginalDueLocal == ReminderStore.ToValue(wednesday.AddHours(9)) &&
                ReminderSyncSeries.Project(series).Encode() == schema && series.ExcludedSlots.Length == 2,
                "Skipping the selected future date changed the public series rule");
            Assert(Controls<CheckBox>(DayRows(list, "20261216")).Count == 0,
                "Skipped occurrence still has a hot completion check");
            CheckPlanningWire(original, series, moved, skipped, language);

            PlanControl<Button>(list, "day-20261217").BringIntoView(); Drain();
            Assert(Controls<CheckBox>(DayRows(list, "20261217")).Count == 2 &&
                Get(w, "_reminderAlertWindow") == null &&
                ((List<string>)Get(w, "_pendingReminderIds")).Count == 0, "Another Thursday slot was lost or an alert replayed");
            Assert(!PlanControl<Button>(list, "prev").IsEnabled,
                "The planner allows opening past weeks");
        }
        finally { modal = null; if (w != null) w.Close(); Now = previous; }
    }

    private sealed class RefuseSelectedDaySave : IReminderStore
    {
        internal int Attempts, StagedManualSkips;
        public ReminderDocument Load(out string warning,out bool safe)
        { warning=null; safe=false; return new ReminderDocument(); }
        public void Save(ReminderDocument staged)
        {
            Attempts++;
            StagedManualSkips=staged.Reminders.Count(x=>x.TaskSkipped&&x.SkipReason=="manual");
            throw new IOException("Fixture storage refuses the atomic write.");
        }
    }

    private static MenuItem SelectedDayCommand(ContextMenu menu)
    {
        Assert(menu!=null,"Missing selected occurrence menu");
        menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
        return menu.Items.OfType<MenuItem>().Single(item=>AutomationProperties.GetAutomationId(item)=="plan-skip-day");
    }

    private static ContextMenu SelectedDayPlanMenu(Window window,string id)
    {
        return Controls<Border>(window).Single(b=>Object.Equals(b.Tag,id)&&b.ContextMenu!=null).ContextMenu;
    }

    private static ContextMenu OpenPopupInside(DependencyObject root,string command)
    {
        if(root==null) return null;
        var menu=root as ContextMenu;
        if(menu!=null&&menu.IsOpen&&menu.Items.OfType<MenuItem>().Any(x=>AutomationProperties.GetAutomationId(x)==command))
            return menu;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var found=OpenPopupInside(VisualTreeHelper.GetChild(root,i),command);
            if(found!=null) return found;
        }
        return null;
    }

    private static void PictureReminderPopup(Window owner,ContextMenu menu,string path,string name)
    {
        owner.UpdateLayout(); menu.UpdateLayout(); Drain();
        Assert(menu.IsOpen&&PresentationSource.FromVisual(menu)!=null&&menu.ActualWidth>50&&menu.ActualHeight>35,
            "Actual WPF popup was not realized: "+name);
        var content=(FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)owner.Content);
        var screen=content.PointToScreen(new Point());
        var popup=menu.PointToScreen(new Point());
        var dpi=VisualTreeHelper.GetDpi(content);
        var origin=new Point((popup.X-screen.X)/dpi.DpiScaleX,(popup.Y-screen.Y)/dpi.DpiScaleY);
        var bounds=new Rect(content.RenderSize);
        bounds.Union(new Rect(origin,menu.RenderSize));
        var drawing=new DrawingVisual();
        using(var context=drawing.RenderOpen())
        {
            context.DrawRectangle(owner.Background,null,new Rect(bounds.Size));
            foreach(var pair in new[] {
                new KeyValuePair<FrameworkElement,Point>(content,new Point(-bounds.Left,-bounds.Top)),
                new KeyValuePair<FrameworkElement,Point>(menu,new Point(origin.X-bounds.Left,origin.Y-bounds.Top))
            })
            {
                var view=new VisualBrush(pair.Key) { ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect(pair.Key.RenderSize) };
                context.DrawRectangle(view,null,new Rect(pair.Value,pair.Key.RenderSize));
            }
        }
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(bounds.Width),(int)Math.Ceiling(bounds.Height),96,96,PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using(var output=File.Create(Path.Combine(path,name+".png"))) png.Save(output);
    }

    private static void SelectedDayTodayVisuals(Window reminders,ContextMenu actions,string path)
    {
        Directory.CreateDirectory(path);
        reminders.Width=680; reminders.UpdateLayout(); Drain();
        var more=Controls<Button>(reminders).Single(x=>AutomationProperties.GetAutomationId(x)=="plan-more"&&
            Object.ReferenceEquals(x.ContextMenu,actions));
        Click(more);
        try
        {
            Assert(actions.Items.OfType<MenuItem>().Any(i=>AutomationProperties.GetAutomationId(i)=="plan-skip-day"&&
                i.IsEnabled&&Convert.ToString(i.Header).Contains("09:00")),"Opened Today menu lacks the enabled selected-day command");
            PictureReminderPopup(reminders,actions,path,"today-with-actions-menu");
        }
        finally { actions.IsOpen=false; Drain(); }

        var row=LogicalTreeHelper.GetParent(more);
        while(row!=null&&(!(row is Border)||!Object.ReferenceEquals(((Border)row).ContextMenu,actions)))
            row=LogicalTreeHelper.GetParent(row);
        Assert(row!=null,"Missing Today card for actual snooze action");
        var snooze=PlanControl<Button>(row,"snooze-button");
        Click(snooze);
        ContextMenu snoozeMenu=null;
        foreach(PresentationSource source in PresentationSource.CurrentSources)
        {
            snoozeMenu=OpenPopupInside(source.RootVisual,"plan-snooze-10");
            if(snoozeMenu!=null) break;
        }
        Assert(snoozeMenu!=null&&snoozeMenu.Items.OfType<MenuItem>().Any(x=>AutomationProperties.GetAutomationId(x)=="plan-snooze-10"),
            "Actual snooze popup is missing both menu content and the quick choice");
        try { PictureReminderPopup(reminders,snoozeMenu,path,"today-snooze-menu"); }
        finally { snoozeMenu.IsOpen=false; Drain(); }

        var cloud=Controls<Button>(reminders).Single(x=>Object.Equals(x.Tag,"ReminderSyncSettingsLink"));
        Click(cloud);
        try
        {
            var cloudMenu=cloud.ContextMenu;
            Assert(Convert.ToString(((MenuItem)cloudMenu.Items[0]).Header)=="Облако не подключено"&&
                cloudMenu.Items.OfType<MenuItem>().Any(x=>Object.Equals(x.Tag,"ReminderHeaderSyncNow")&&!x.IsEnabled)&&
                cloudMenu.Items.OfType<MenuItem>().Any(x=>Object.Equals(x.Tag,"ReminderHeaderSyncSettings")&&x.IsEnabled),
                "Disconnected cloud popup must state disconnection, disallow sync and retain settings");
            PictureReminderPopup(reminders,cloudMenu,path,"today-cloud-status-disconnected");
        }
        finally { cloud.ContextMenu.IsOpen=false; Drain(); }
    }

    private static void ReminderSelectedDayBulkSkip()
    {
        DateTime oldNow=Now;
        DateTime monday=new DateTime(2026,12,14),tuesday=monday.AddDays(1),wednesday=monday.AddDays(2);
        Now=monday.AddHours(8);
        MainWindow w=null;
        try
        {
            w=Open(UiLanguage.Russian,true);
            var ws=(PluginWidgetWorkspace)Get(w,"_pluginWidgets");
            Click(AddButton);
            var addReminder=MenuItemByName(AddMenu,UiLanguage.T("Встроенный виджет","Built-in widget"));
            MenuItemByName(addReminder,UiLanguage.T("Напоминания","Reminders")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            AddMenu.IsOpen=false; Drain();
            var doc=Live(w);
            var series=Item("bulk-hourly",true,"hourly",monday.AddHours(9));
            series.RepeatHours=2;
            string rule=ReminderSyncSeries.Project(series).Encode();
            ReminderItem updated;
            var movedIn=MainWindow.DetachFutureSlot(series,monday.AddHours(11),"reschedule",
                tuesday.AddHours(17).AddMinutes(30),out updated);
            Assert(movedIn!=null,"Unable to seed moved-in occurrence"); series=updated;
            movedIn.MovedByUser=true;
            var movedOut=MainWindow.DetachFutureSlot(series,tuesday.AddHours(17),"reschedule",
                wednesday.AddHours(17).AddMinutes(15),out updated);
            Assert(movedOut!=null,"Unable to seed moved-out occurrence"); series=updated;
            movedOut.MovedByUser=true;
            var completed=MainWindow.DetachFutureSlot(series,tuesday.AddHours(19),"complete",DateTime.MinValue,out updated);
            Assert(completed!=null,"Unable to seed completed occurrence"); series=updated;
            var skipped=MainWindow.DetachFutureSlot(series,tuesday.AddHours(21),"skip",DateTime.MinValue,out updated);
            Assert(skipped!=null,"Unable to seed previously skipped occurrence"); series=updated; skipped.SkipReason="manual";
            var other=Item("bulk-other-series",true,"once",tuesday.AddHours(14)); other.Title=series.Title;
            var earlierToday=Item("bulk-keep-today",true,"once",monday.AddHours(8).AddMinutes(30));
            var overdue=Item("bulk-preserve-overdue",false,"once",monday.AddDays(-1).AddHours(15));
            overdue.TaskSkipped=true; overdue.TaskCompleted=false; overdue.SkipReason="dayEnded";
            var originals=new[] { movedOut.Copy(),completed.Copy(),skipped.Copy(),other.Copy(),overdue.Copy() };
            doc.Reminders.AddRange(new[] { series,movedIn,movedOut,completed,skipped,other,earlierToday,overdue });
            Assert(doc.Reminders.All(ReminderStore.IsValid),"Synthetic selected-day seed must be valid on durable reload");
            ReminderStore.Save(doc);
            Call(w,"UpdateReminderList"); Drain();
            var card=ReminderCard(ws);
            int oldWidgetCount=Controls<CheckBox>(card).Count;
            Assert(oldWidgetCount>1,"Widget fixture does not expose today's row before mutation");
            Call(w,"ShowRemindersWindow"); Drain();
            var reminders=(Window)Get(w,"_remindersWindow");
            string evidence=Environment.GetEnvironmentVariable("APPSHELF_REMINDER_SELECTED_DAY_CI");
            var todayMenu=SelectedDayPlanMenu(reminders,ReminderStore.OccurrenceId(series,monday.AddHours(9)));
            if(!String.IsNullOrEmpty(evidence)) SelectedDayTodayVisuals(reminders,todayMenu,evidence);
            var todayCommand=SelectedDayCommand(todayMenu);
            Assert(todayCommand.IsEnabled&&Convert.ToString(todayCommand.Header).Contains("09:00"),
                "Today does not expose exact effective range");
            Click(Button(reminders,UiLanguage.T("Неделя","Week")));
            PlanControl<Button>(reminders,"day-20261215").BringIntoView(); Drain();

            string begin=ReminderStore.OccurrenceId(series,tuesday.AddHours(13));
            string earlier=ReminderStore.OccurrenceId(series,tuesday.AddHours(11));
            var chosen=MainWindow.BuildReminderPlan(doc,monday,monday,Now).Days[1].Slots.Single(x=>x.Due==tuesday.AddHours(13)&&
                x.Expected.Id==series.Id);
            var selectedSnapshot=Call(w,"PrepareSelectedDaySkip",chosen,Now);
            Assert(selectedSnapshot!=null,"Unable to prepare exact native day snapshot");
            var rejecting=new RefuseSelectedDaySave();
            IReminderStore oldStore=ReminderStore.SelectBackend(rejecting);
            try
            {
                string oldTitle=other.Title; other.Title+=" changed";
                Assert(!(bool)Call(w,"ApplySelectedDaySkip",selectedSnapshot,Now)&&rejecting.Attempts==0,
                    "Stale snapshot must be rejected before attempting a save");
                other.Title=oldTitle;
                int count=doc.Reminders.Count;
                string cursor=series.DueLocal;
                Assert(!(bool)Call(w,"ApplySelectedDaySkip",selectedSnapshot,Now)&&rejecting.Attempts==1&&
                    rejecting.StagedManualSkips==5&&doc.Reminders.Count==count&&series.DueLocal==cursor&&!movedIn.TaskSkipped,
                    "A failed save must receive a single complete batch and leave live state untouched");
            }
            finally { ReminderStore.SelectBackend(oldStore); }

            var weekMenu=SelectedDayPlanMenu(reminders,begin);
            if(!String.IsNullOrEmpty(evidence))
            {
                var more=Controls<Button>(reminders).Single(x=>AutomationProperties.GetAutomationId(x)=="plan-more"&&
                    Object.ReferenceEquals(x.ContextMenu,weekMenu));
                more.BringIntoView(); Drain(); Click(more);
                try { PictureReminderPopup(reminders,weekMenu,evidence,"week-selected-day-menu"); }
                finally { weekMenu.IsOpen=false; Drain(); }
            }
            var weekCommand=SelectedDayCommand(weekMenu);
            string label=Convert.ToString(weekCommand.Header);
            Assert(weekCommand.IsEnabled&&label.Contains("15")&&label.Contains("13:00")&&label.Contains("(4)"),
                "Future-day command must name the chosen date, boundary and four qualifying occurrences: "+label);
            modal=delegate(Window confirm)
            {
                if(!String.IsNullOrEmpty(evidence))
                {
                    Assert(Controls<TextBlock>(confirm).Any(x=>x.Text.Contains("13:00")&&x.Text.EndsWith("4.",StringComparison.Ordinal)),
                        "Rendered batch confirmation lacks exact start time and count");
                    confirm.UpdateLayout(); Drain();
                    var surface=(FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)confirm.Content);
                    Picture(surface,confirm.Background,evidence,"selected-day-confirmation");
                }
                Click(Button(confirm,UiLanguage.T("Пропустить","Skip")));
            };
            weekCommand.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            string warning; bool writable;
            var persisted=ReminderStore.Load(out warning,out writable);
            Assert(writable,"Durable future-day batch could not be loaded: "+warning);
            Assert(persisted.Reminders.Count(x=>x.ParentId==series.Id&&x.TaskSkipped)==5,
                "Expected exactly four new skipped occurrences for the chosen future day");
            Assert(persisted.Reminders.Single(x=>x.Id==movedIn.Id).SkippedScheduledDueLocal==
                ReminderStore.ToValue(tuesday.AddHours(17).AddMinutes(30)),
                "Moved-in occurrence lost its effective time or was not skipped");
            foreach(var keep in originals)
                Assert(persisted.Reminders.Single(x=>x.Id==keep.Id).SameState(keep),
                    "The future-day batch modified a moved-out, earlier, closed or unrelated row: "+keep.Id);
            Assert(ReminderSyncSeries.Project(persisted.Reminders.Single(x=>x.Id==series.Id)).Encode()==rule,
                "Future-day skip modified the original recurrence rule");
            Assert(SelectedDayPlanMenu(reminders,earlier)!=null &&
                !Controls<Border>(reminders).Any(x=>Object.Equals(x.Tag,begin)) &&
                Controls<CheckBox>(card).Count==oldWidgetCount,
                "Week does not reflect the exact batch or quiet widget day changed");
            PlanControl<Button>(reminders,"day-20261216").BringIntoView(); Drain();
            Assert(SelectedDayPlanMenu(reminders,movedOut.Id)!=null&&
                !Live(w).Reminders.Any(x=>x.Id==earlier)&&
                ((List<string>)Get(w,"_pendingReminderIds")).Count==0,
                "Another period lost a notification or an overdue/earlier slot was written");

            Click(Button(reminders,UiLanguage.T("Все","All")));
            var activeMenus=Controls<Border>(reminders).Select(x=>x.ContextMenu).Where(x=>x!=null).Distinct().ToList();
            Assert(!activeMenus.Any(x=>x.Items.OfType<MenuItem>().Any(i=>AutomationProperties.GetAutomationId(i)=="plan-skip-day")),
                "An occurrence command leaked into list management");
            Click(Button(reminders,UiLanguage.T("Сегодня","Today")));
            var activeMenu=SelectedDayPlanMenu(reminders,ReminderStore.OccurrenceId(series,monday.AddHours(9)));
            var activeCommand=SelectedDayCommand(activeMenu);
            Assert(activeCommand.IsEnabled,"Today lost its skip command");
            modal=delegate(Window confirm) { Click(Button(confirm,UiLanguage.T("Пропустить","Skip"))); };
            activeCommand.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            Assert(Controls<CheckBox>(card).Count==2&&Controls<CheckBox>(card).Any(x=>
                Convert.ToString(x.ToolTip).Contains(overdue.Title))&&Controls<CheckBox>(card).Any(x=>
                Convert.ToString(x.ToolTip).Contains(earlierToday.Title))&&
                Live(w).Reminders.Single(x=>x.Id==series.Id).DueLocal.StartsWith("2026-12-15",StringComparison.Ordinal),
                "Today action must refresh the real Today widget and keep the next day's recurrence");
            Click(Button(reminders,UiLanguage.T("Сегодня","Today")));
            Assert(HasTitle(reminders,earlierToday.Title)&&Get(w,"_reminderAlertWindow")==null,
                "Today did not refresh or the skip replayed an alert");
        }
        finally { modal=null; if(w!=null) w.Close(); Now=oldNow; }
    }

    private static T WidgetControl<T>(DependencyObject root, string id) where T : FrameworkElement
    {
        foreach (var control in Controls<T>(root))
            if (System.Windows.Automation.AutomationProperties.GetAutomationId(control) == "reminder-widget-" + id)
                return control;
        throw new Exception("Missing reminder widget control " + id);
    }
    private static MenuItem MenuItemByName(ItemsControl parent, string title)
    {
        foreach (object child in parent.Items)
        {
            var item = child as MenuItem;
            if (item != null && Object.Equals(item.Header, title)) return item;
        }
        throw new Exception("Missing menu item " + title);
    }
    private static MainWindow.ReminderWidgetCard ReminderCard(PluginWidgetWorkspace ws)
    {
        foreach (var pair in ws.CanvasCards())
            foreach (var card in Controls<MainWindow.ReminderWidgetCard>(pair.Value)) return card;
        throw new Exception("Missing reminder widget");
    }
    private static void WidgetDay(string language)
    {
        DateTime previous = Now, day = new DateTime(2026, 12, 14);
        MainWindow w = null;
        Now = day.AddHours(8);
        try
        {
            w = Open(language, true);
            w.Width = 930; w.Height = 720; Drain();
            var ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
            Assert(!ws.HasWidgets, "Created a reminder widget without opt-in");
            Click(AddButton);
            var choices = MenuItemByName(AddMenu, UiLanguage.T("Встроенный виджет", "Built-in widget"));
            var command = MenuItemByName(choices, UiLanguage.T("Напоминания", "Reminders"));
            Assert(command.IsEnabled && !command.IsChecked, "Reminder widget unavailable in Add");
            command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); AddMenu.IsOpen = false; Drain();
            var card = ReminderCard(ws);
            Assert(card.IsVisible && !ws.AddCore(CoreWidgetSource.Reminders) &&
                WidgetControl<TextBlock>(card, "remaining").Text == "0" &&
                (string)WidgetControl<TextBlock>(card, "remaining").ToolTip == UiLanguage.T("Нет дел", "No tasks"),
                "Empty list or duplicate widget protection broken");
            Click(AddButton);
            Assert(command.IsChecked && !command.IsEnabled, "Added reminder widget not checked");
            AddMenu.IsOpen = false; Drain();

            var doc = Live(w);
            doc.HistoryStartedLocal = ReminderStore.ToValue(day.AddDays(-7));
            for (int i = 16; i >= 1; i--)
                doc.Reminders.Add(Item("slot-" + i, true, "once", day.AddHours(10).AddMinutes(i)));
            var daily = Item("first", true, "daily", day.AddHours(9));
            var done = Item("completed", false, "once", day.AddHours(7)); done.TaskCompleted = true;
            var skip = Item("skip", false, "once", day.AddHours(7).AddMinutes(20));
            skip.TaskCompleted = false; skip.TaskSkipped = true; skip.SkipReason = "manual";
            doc.Reminders.AddRange(new[] { daily, done, skip });
            for (int i = 1; i <= 6; i++)
            {
                var overdue = Item("overdue-" + i, false, "once", day.AddDays(-i).AddHours(11));
                overdue.TaskSkipped = true; overdue.TaskCompleted = false; overdue.SkipReason = "dayEnded";
                doc.Reminders.Add(overdue);
            }
            ReminderStore.Save(doc);
            Call(w, "UpdateReminderList"); Drain();
            var checks = Controls<CheckBox>(card);
            Assert(checks.Count == 23 && ((string)checks[0].ToolTip).Contains("Audit overdue-6") &&
                ((string)checks[5].ToolTip).Contains("Audit overdue-1") && ((string)checks[6].ToolTip).Contains(daily.Title) &&
                ((string)checks[7].ToolTip).Contains("10:01") && ((string)checks[22].ToolTip).Contains("10:16") &&
                WidgetControl<TextBlock>(card, "remaining").Text == "23" &&
                ((string)WidgetControl<Button>(card, "overdue").ToolTip).EndsWith("6") &&
                Get(w, "_remindersWindow") == null, "Closed-window refresh, filtering, sorting or totals incorrect");
            string before = File.ReadAllText(ReminderStore.FilePath);
            foreach (string size in new[] { "full", "half-vertical", "half-horizontal", "quarter" })
            {
                Assert(ws.Resize(CoreWidgetSource.Id, CoreWidgetSource.Reminders, size), "Cannot resize reminders to " + size);
                Drain(); card = ReminderCard(ws);
                if (size == "quarter") card.MaxWidth = 122;
                Drain(); card.UpdateLayout();
                foreach (Button button in Controls<Button>(card))
                {
                    if (!button.IsVisible) continue;
                    // Individual actions scroll with their rows; the compact
                    // audit below brings them into view and checks their bounds.
                    if (AutomationProperties.GetAutomationId(button) == "reminder-widget-open-row") continue;
                    Rect r = button.TransformToAncestor(card).TransformBounds(new Rect(button.RenderSize));
                    Assert(button.Focusable && button.IsEnabled && r.Left >= -0.5 && r.Top >= -0.5 && r.Width >= 18 &&
                        r.Bottom <= card.ActualHeight + 0.5 && r.Right <= card.ActualWidth + 0.5,
                        "Clipped reminder widget command " + button.ToolTip + " " + r + " in " + card.RenderSize);
                }
            }
            var viewport = WidgetControl<ScrollViewer>(card, "list");
            Assert(viewport.ScrollableHeight > 0 && viewport.ViewportHeight > 30, "List cannot scroll");
            viewport.ScrollToBottom(); Drain();
            Assert(viewport.VerticalOffset > 0 && Controls<CheckBox>(card).Count == 23, "Last task unreachable");
            viewport.ScrollToTop(); Drain();
            Brush original = card.Background;
            ws.ApplyWorkspaceOpacity(100);
            Assert(card.Background != original && card.Opacity == 1, "Lost shared transparency or dimmed text");
            ws.ApplyWorkspaceOpacity(70);
            Picture(w, "myday-widget-" + language);
            typeof(MainWindow).GetField("_remindersCanSave", Private).SetValue(w, false);
            Call(w, "UpdateReminderList"); Drain();
            Assert(!WidgetControl<Button>(card, "add").IsEnabled && !Controls<CheckBox>(card)[0].IsEnabled &&
                WidgetControl<Button>(card, "open").IsEnabled, "Read-only state exposed writes");
            typeof(MainWindow).GetField("_remindersCanSave", Private).SetValue(w, true);
            Call(w, "UpdateReminderList"); Drain();
            Assert(File.ReadAllText(ReminderStore.FilePath) == before, "Resizing or viewing wrote reminders");
            using (var locked = new FileStream(ReminderStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int errors = Errors;
                Mark(Controls<CheckBox>(card).Single(x=>((string)x.ToolTip).Contains(daily.Title)));
                Assert(Errors == errors + 1 && Controls<CheckBox>(card).Count == 23 &&
                    Controls<CheckBox>(card).Single(x=>((string)x.ToolTip).Contains(daily.Title)).IsChecked != true, "Failed widget save left a phantom check");
            }
            Mark(Controls<CheckBox>(card).Single(x=>((string)x.ToolTip).Contains(daily.Title)));
            Assert(daily.Active && daily.DueLocal == ReminderStore.ToValue(day.AddDays(1).AddHours(9)) &&
                Controls<CheckBox>(card).Count == 22 && WidgetControl<TextBlock>(card, "remaining").Text == "22",
                "Widget completed a whole series or failed to refresh");
            Click(WidgetControl<Button>(card, "open"));
            var list = (Window)Get(w, "_remindersWindow");
            Assert(Controls<CheckBox>(list).Count==22 && HasTitle(list, "Audit overdue-1") &&
                HasTitle(list, "Audit overdue-6"),
                "Window and widget plans diverged");
            Click(Button(list, UiLanguage.T("Все", "All")));
            Click(WidgetControl<Button>(card, "overdue"));
            Assert(Object.ReferenceEquals(list, Get(w, "_remindersWindow")) && HasTitle(list, "Audit overdue-1") &&
                HasTitle(list, "Audit overdue-6"), "Overdue command failed to expand a collapsed list");
            list.Close(); Drain();

            modal = delegate(Window editor)
            {
                Controls<TextBox>(editor).Find(box => box.Name == "ReminderTitle").Text = "Widget quick add";
                Click(Button(editor, UiLanguage.T("Сохранить", "Save")));
            };
            Click(WidgetControl<Button>(card, "add"));
            Assert(Controls<CheckBox>(card).Count == 23 &&
                ((string)Controls<CheckBox>(card)[6].ToolTip).Contains("Widget quick add") &&
                WidgetControl<TextBlock>(card, "remaining").Text == "23",
                "Quick add didn't use the main editor");
            w.Close(); w = Open(language, true, false); Drain();
            ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
            card = ReminderCard(ws);
            Assert(ws.CaptureLayout()[0].Widgets[0].Size == "quarter" &&
                Controls<CheckBox>(card).Count == 23 && WidgetControl<TextBlock>(card, "remaining").Text == "23",
                "Restart lost placement, size or persisted tasks");
            Now = day.AddDays(1).AddHours(7);
            Call(w, "ProcessReminderTick"); Drain();
            Assert(WidgetControl<TextBlock>(card, "remaining").Text == "24" &&
                ((string)WidgetControl<Button>(card, "overdue").ToolTip).EndsWith("23") &&
                Controls<CheckBox>(card).Count == 24 && Get(w, "_reminderAlertWindow") == null,
                "Closed-window day rollover is stale or replayed an alert");
            var host = Controls<ContentControl>(ws.CanvasCards()[0].Value).Find(x => Object.ReferenceEquals(x.Content, card));
            MenuItemByName(host.ContextMenu, UiLanguage.T("Убрать виджет", "Remove widget")).RaiseEvent(
                new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            Assert(!ws.HasWidgets && Live(w).Reminders.Exists(r => r.Id == daily.Id && r.Active),
                "Removing the widget touched the reminder");
        }
        finally { modal = null; if (w != null) w.Close(); Now = previous; }
    }

    private static void AssertWidgetToday(MainWindow w, MainWindow.ReminderWidgetCard card, int expected, int late)
    {
        var plan=MainWindow.BuildReminderPlan(Live(w),Now.Date,null,Now).TodaySlots();
        var rows=Controls<Grid>(card).Where(x=>AutomationProperties.GetAutomationId(x)=="reminder-widget-row").ToList();
        Assert(plan.Count==expected&&rows.Count==expected&&Controls<CheckBox>(card).Count==expected&&
            WidgetControl<TextBlock>(card,"remaining").Text==expected.ToString(CultureInfo.InvariantCulture),
            "Widget row count must equal Today, including carried unfinished tasks");
        var overdue=WidgetControl<Button>(card,"overdue");
        Assert(plan.Count(x=>x.Due<=Now)==late&&overdue.Visibility==(late==0?Visibility.Collapsed:Visibility.Visible)&&
            (late==0||Convert.ToString(overdue.ToolTip).EndsWith(late.ToString(CultureInfo.InvariantCulture),StringComparison.Ordinal)),
            "Overdue counter diverged from the displayed tasks");
        for(int i=0;i<rows.Count;i++)
        {
            var slot=plan[i];var title=WidgetControl<TextBlock>(rows[i],"title");var time=WidgetControl<TextBlock>(rows[i],"time");
            string visible=slot.Due.ToString(slot.Due.Date<Now.Date?"dd.MM HH:mm":"HH:mm",CultureInfo.InvariantCulture);
            Assert(AutomationProperties.GetName(title)==slot.Expected.Title&&time.Text==visible&&
                AutomationProperties.GetName(rows[i]).Contains(visible),
                "Incorrect task order, identity or visible date/time in widget: "+slot.Expected.Id+" -> "+time.Text);
        }
    }

    private static void AssertInboxMenuIcon(ContextMenu menu)
    {
        var transfer=PlanMenuItem(menu,"to-inbox");
        var details=PlanMenuItem(menu,"details");
        var icon=transfer==null?null:transfer.Icon as Viewbox;
        var reference=details==null?null:details.Icon as Viewbox;
        Assert(icon!=null && reference!=null && icon.Width==16 && icon.Height==16,
            "Inbox command lacks the normal 16 DIP action icon");
        var path=Controls<System.Windows.Shapes.Path>(icon).Single();
        var other=Controls<System.Windows.Shapes.Path>(reference).Single();
        Assert(Object.Equals(path.Tag,"Lucide:list") && Object.ReferenceEquals(path.Data,LucideIcons.GeometryFor("list")) &&
            Object.Equals(((SolidColorBrush)path.Stroke).Color,((SolidColorBrush)other.Stroke).Color),
            "Inbox command must reuse the existing list icon and same menu palette");
    }

    private static void CompactAuditDefects()
    {
        DateTime previous=Now,day=new DateTime(2026,12,14);
        MainWindow w=null;Now=day.AddHours(8);
        try
        {
            w=Open(UiLanguage.Russian,true);w.Width=930;w.Height=720;Drain();
            var ws=(PluginWidgetWorkspace)Get(w,"_pluginWidgets");
            Click(AddButton);
            var choices=MenuItemByName(AddMenu,"Встроенный виджет");
            MenuItemByName(choices,"Напоминания").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            AddMenu.IsOpen=false;Drain();
            var card=ReminderCard(ws);
            var doc=Live(w);
            string evidence=Environment.GetEnvironmentVariable("APPSHELF_WIDGET_CI_IMAGES");
            Action<string> capture=delegate(string name) {
                if(!String.IsNullOrEmpty(evidence)){Directory.CreateDirectory(evidence);Picture(card,card.Background,evidence,name);}
            };
            Action refresh=delegate { ReminderStore.Save(doc);Call(w,"UpdateReminderList");Drain(); };
            AssertWidgetToday(w,card,0,0);
            string[] taskNames={"Выпить витамины","Полить цветы","Проверить почту","Забрать заказ",
                "Подготовить документы для встречи с бухгалтерией"};
            for(int i=0;i<5;i++)
            {
                var task=Item("dc-current-"+i,true,i==0?"daily":"once",day.AddHours(10).AddMinutes(i));
                task.Title=taskNames[i];doc.Reminders.Add(task);
            }
            var todayLate=Item("dc-today-late",true,"once",day.AddHours(7));todayLate.Title="Оплатить интернет";doc.Reminders.Add(todayLate);
            var earlierCarry=Item("dc-carry-2",false,"once",day.AddDays(-2).AddHours(12));earlierCarry.Title="Позвонить в сервис";
            earlierCarry.TaskSkipped=true;earlierCarry.TaskCompleted=false;earlierCarry.SkipReason="dayEnded";doc.Reminders.Add(earlierCarry);
            refresh();AssertWidgetToday(w,card,7,2);capture("reminder-widget-dc1-ordinary");
            // Exact row selection through the actual widget, not a guessed index.
            var row=Controls<Grid>(card).Single(x=>AutomationProperties.GetAutomationId(x)=="reminder-widget-row"&&
                AutomationProperties.GetName(WidgetControl<TextBlock>(x,"title"))=="Позвонить в сервис");
            var action=WidgetControl<Button>(row,"open-row");
            WidgetMouse(row,UIElement.MouseEnterEvent);Click(action);Drain();
            Assert(action.ContextMenu.IsOpen && row.ContextMenu==action.ContextMenu &&
                Controls<MenuItem>(action.ContextMenu).Any(x=>AutomationProperties.GetAutomationId(x)=="plan-complete"),
                "Carried row lacks exact occurrence actions in the shared popup");
            AssertInboxMenuIcon(action.ContextMenu);
            if(!String.IsNullOrEmpty(evidence))
            {
                PictureReminderPopup(w,action.ContextMenu,evidence,"reminder-widget-ordinary-popup");
                PictureReminderPopup(w,action.ContextMenu,evidence,"reminder-widget-inbox-icon-dark");
            }
            action.ContextMenu.IsOpen=false; Drain();
            WidgetTitleClick(WidgetControl<TextBlock>(row,"title")); Drain();
            var list=(Window)Get(w,"_remindersWindow");
            var target=Controls<Border>(list).Single(x=>AutomationProperties.GetAutomationId(x)=="plan-task-row"&&Object.Equals(x.Tag,"dc-carry-2"));
            Assert(target.Focusable&&target.BorderThickness==new Thickness(1)&&Get(w,"_reminderView").ToString()=="Today",
                "Carried widget row did not navigate to its exact Today occurrence");
            list.Close();Drain();
            Mark(Controls<CheckBox>(card).Single(x=>Convert.ToString(x.ToolTip).Contains("Оплатить интернет")));
            AssertWidgetToday(w,card,6,1);
            Assert(Controls<TextBlock>(card).Any(x=>AutomationProperties.GetAutomationId(x)=="reminder-widget-title"&&
                AutomationProperties.GetName(x)=="Позвонить в сервис"),"Earlier overdue task disappeared when a different task was completed");
            var carriedRow=Controls<Grid>(card).Single(x=>AutomationProperties.GetAutomationId(x)=="reminder-widget-row"&&
                AutomationProperties.GetName(WidgetControl<TextBlock>(x,"title"))=="Позвонить в сервис");
            var carriedMore=WidgetControl<Button>(carriedRow,"open-row");
            WidgetMouse(carriedRow,UIElement.MouseEnterEvent); Click(carriedMore);
            Controls<MenuItem>(carriedMore.ContextMenu).Single(x=>AutomationProperties.GetAutomationId(x)=="plan-complete")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            carriedMore.ContextMenu.IsOpen=false; Drain();
            Assert(Get(w,"_remindersWindow")==null,"Compact menu action unexpectedly opened the planner");
            AssertWidgetToday(w,card,5,0);
            Assert(!Controls<TextBlock>(card).Any(x=>AutomationProperties.GetAutomationId(x)=="reminder-widget-title"&&
                AutomationProperties.GetName(x)=="Позвонить в сервис")&&
                Live(w).Reminders.Single(x=>x.Id=="dc-carry-2").TaskCompleted==true,"Completing carried task did not save only the exact row");
            // A high-cardinality plan uses the same visible count and remains scrollable.
            doc=Live(w);doc.Reminders.Clear();
            for(int i=0;i<5;i++)doc.Reminders.Add(Item("dc-load-current-"+i,true,"once",day.AddHours(10).AddMinutes(i)));
            for(int i=1;i<=14;i++)
            {
                var carried=Item("dc-load-past-"+i,false,"once",day.AddDays(-i).AddHours(12));
                carried.TaskSkipped=true;carried.TaskCompleted=false;carried.SkipReason="dayEnded";doc.Reminders.Add(carried);
            }
            refresh();AssertWidgetToday(w,card,19,14);
            var viewport=WidgetControl<ScrollViewer>(card,"list");
            viewport.ScrollToBottom();Drain();
            Assert(viewport.ScrollableHeight>0&&viewport.VerticalOffset>0,"Large carried list cannot scroll");
            viewport.ScrollToTop();Drain();capture("reminder-widget-dc1-large");

            // Only previous-day open tasks, including explicitly moved and snoozed detached occurrences.
            doc=Live(w);doc.Reminders.Clear();
            var past=Item("dc-past-only",false,"once",day.AddDays(-1).AddHours(9));
            past.TaskSkipped=true;past.TaskCompleted=false;past.SkipReason="dayEnded";
            doc.Reminders.Add(past);
            foreach(bool moved in new[]{true,false})
            {
                string id=moved?"dc-moved":"dc-snoozed";
                DateTime original=day.AddDays(-3).AddHours(10),due=day.AddDays(-2).AddHours(moved?11:12);
                var root=Item(id,true,"daily",original);
                ReminderItem advanced;
                var child=MainWindow.DetachFutureSlot(root,original,"reschedule",due,out advanced);
                Assert(child!=null&&advanced!=null,"Cannot seed explicitly detached past occurrence");
                child.MovedByUser=moved;child.Snoozed=!moved;
                advanced=ReminderStore.AfterOccurrence(advanced,day.AddHours(23).AddMinutes(59));
                Assert(ReminderStore.IsValid(advanced)&&ReminderStore.IsValid(child),"Invalid detached carry fixture");
                doc.Reminders.Add(advanced);doc.Reminders.Add(child);
            }
            var closed=Item("dc-closed",false,"once",day.AddDays(-1).AddHours(10));closed.TaskCompleted=true;
            var disabled=Item("dc-disabled",false,"once",day.AddHours(14));disabled.ExplicitlyActive=false;
            doc.Reminders.AddRange(new[]{closed,disabled});
            refresh();AssertWidgetToday(w,card,3,3);capture("reminder-widget-dc1-past-only");
            foreach(var marked in Controls<Grid>(card).Where(x=>AutomationProperties.GetAutomationId(x)=="reminder-widget-row")) {
                var title=WidgetControl<TextBlock>(marked,"title");
                string tip=((TextBlock)((ToolTip)title.ToolTip).Content).Text;
                var marker=Controls<StackPanel>(marked).Single(x=>AutomationProperties.GetAutomationId(x)=="compact-plan-markers");
                bool changed=tip.Contains("Перенесено с")||tip.Contains("Отложено с");
                if(changed) Assert(marker.Children.Count==2 && tip.Contains("Фактический срок:"),
                    "Compact marker or provenance tooltip missing for detached occurrence");
            }
            // The old-date projection must remain non-empty even when the only
            // open item is an explicitly moved or an explicitly deferred occurrence.
            var allPast=doc.Reminders.ToList();
            foreach(string parentId in new[]{"dc-moved","dc-snoozed"})
            {
                doc.Reminders.Clear();doc.Reminders.AddRange(allPast.Where(x=>x.Id==parentId||x.ParentId==parentId));
                refresh();AssertWidgetToday(w,card,1,1);
            }
            doc.Reminders.Clear();doc.Reminders.AddRange(allPast);refresh();AssertWidgetToday(w,card,3,3);
            var once=Item("dc-scheduled",true,"once",day.AddHours(15));
            var recurring=Item("dc-recurring",true,"daily",day.AddHours(16));
            doc.Reminders.AddRange(new[]{once,recurring});refresh();AssertWidgetToday(w,card,5,3);
            Call(w,"ShowRemindersWindow");Drain();list=(Window)Get(w,"_remindersWindow");
            foreach(string view in new[]{"Сегодня","Неделя"})
            {
                Click(Button(list,view));Drain();
                foreach(string title in new[]{past.Title,once.Title})
                {
                    var menu=OpenPlanMenu(list,title);
                    var transfer=PlanMenuItem(menu,"to-inbox");
                    var details=PlanMenuItem(menu,"details");var delete=PlanMenuItem(menu,"delete");
                    var heading=menu.Items.OfType<MenuItem>().Single(x=>AutomationProperties.GetName(x)=="Напоминание");
                    Assert(transfer!=null&&transfer.IsEnabled&&details!=null&&delete!=null&&
                        menu.Items.IndexOf(details)<menu.Items.IndexOf(heading)&&menu.Items.IndexOf(heading)<menu.Items.IndexOf(transfer)&&
                        menu.Items.IndexOf(transfer)<menu.Items.IndexOf(delete),
                        "Move to Inbox must be in reminder group, after details and before deletion: "+view);
                    AssertInboxMenuIcon(menu);
                    if(view=="Сегодня"&&title==once.Title&&!String.IsNullOrEmpty(evidence))
                        PictureReminderPopup(list,menu,evidence,"reminder-widget-dc2-menu");
                    menu.IsOpen=false;Drain();
                }
                foreach(string title in new[]{recurring.Title,"Audit dc-moved","Audit dc-snoozed"})
                {
                    var menu=OpenPlanMenu(list,title);
                    var transfer=PlanMenuItem(menu,"to-inbox");
                    var heading=menu.Items.OfType<MenuItem>().Single(x=>AutomationProperties.GetName(x)=="Серия");
                    Assert(transfer!=null && Object.Equals(transfer.Header,"Всю серию в Inbox") &&
                        menu.Items.IndexOf(heading)<menu.Items.IndexOf(transfer),
                        "Recurring or detached occurrence must explicitly target the whole series: "+title);
                    AssertInboxMenuIcon(menu);
                    menu.IsOpen=false;Drain();
                }
                Assert(!Controls<Border>(list).Any(x=>Object.Equals(x.Tag,closed.Id)||Object.Equals(x.Tag,disabled.Id)),
                    "Disabled or completed task unexpectedly appeared in planner");
            }
            // Actual menu operation retains the prior single-confirmation and identity semantics.
            var selected=OpenPlanMenu(list,once.Title);var command=PlanMenuItem(selected,"to-inbox");
            selected.IsOpen=false;int confirmations=0;
            modal=delegate(Window d){confirmations++;Click(Button(d,"В Inbox"));};
            command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Drain();modal=null;
            var movedTask=Live(w).Reminders.Single(x=>x.Id==once.Id);
            Assert(confirmations==1&&ReminderStore.IsInbox(movedTask)&&movedTask.DueLocal==null,
                "Move to Inbox changed identity or asked for more than one confirmation");
            AssertWidgetToday(w,card,4,3);
            list.Close();Drain();
            doc=Live(w);doc.Reminders.Clear();refresh();AssertWidgetToday(w,card,0,0);
        }
        finally {modal=null;if(w!=null)w.Close();Drain();Now=previous;}
    }

    private static Rect WidgetBounds(FrameworkElement item, FrameworkElement ancestor)
    {
        return item.TransformToAncestor(ancestor).TransformBounds(new Rect(item.RenderSize));
    }
    private static void WidgetMouse(FrameworkElement element, RoutedEvent route)
    {
        // A hosted runner's desktop need not accept SetCursorPos. Use WPF's
        // routed enter/leave, then verify the real arranged visual hit target.
        element.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = route });
        Drain();
    }
    private static void WidgetTitleClick(TextBlock title)
    {
        title.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
    }
    private static bool WidgetHits(Button action, FrameworkElement inside)
    {
        if (!action.IsHitTestVisible || action.ActualWidth <= 0) return false;
        var point = action.TranslatePoint(new Point(action.ActualWidth / 2, action.ActualHeight / 2), inside);
        DependencyObject hit = inside.InputHitTest(point) as DependencyObject;
        return hit != null && (Object.ReferenceEquals(action, hit) || action.IsAncestorOf(hit));
    }
    private static void CompactWidgetLayout(string language)
    {
        DateTime previous = Now, day = new DateTime(2026, 12, 14);
        MainWindow w = null;
        Now = day.AddHours(23).AddMinutes(52);
        try
        {
            w = Open(language, true);
            w.Width = 800; w.Height = 590; w.Left = 30; w.Top = 25; w.Activate(); Drain();
            var ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
            Click(AddButton);
            var menu = MenuItemByName(AddMenu, UiLanguage.T("Встроенный виджет", "Built-in widget"));
            MenuItemByName(menu, UiLanguage.T("Напоминания", "Reminders")).RaiseEvent(
                new RoutedEventArgs(MenuItem.ClickEvent));
            AddMenu.IsOpen = false; Drain();

            var items = Live(w).Reminders;
            string longTitle = UiLanguage.T("Проверить тестовый отчёт вручную",
                "Synthetic task: prepare a verification worksheet");
            string duplicates = UiLanguage.T("Пример: одинаковые названия", "Example: identical titles");
            var first = Item("long-first", true, "once", Now.AddMinutes(-1)); first.Title = longTitle;
            var different = Item("other", true, "once", Now.AddMinutes(2));
            different.Title = UiLanguage.T("Проверить\nпример", "Check\nthe example");
            var once = Item("duplicate-once", true, "once", Now.AddMinutes(3)); once.Title = duplicates;
            var series = Item("duplicate-series", true, "daily", Now.AddMinutes(3)); series.Title = duplicates;
            var tea = Item("later", true, "once", Now.AddMinutes(4)); tea.Title = UiLanguage.T("Поставить чайник", "Put the kettle on");
            var last = Item("latest", true, "once", Now.AddMinutes(6)); last.Title = UiLanguage.T("Проверить расписание", "Check the schedule");
            items.AddRange(new[] { series, first, once, last, different, tea });
            for (int i = 1; i <= 4; i++)
            {
                var completed = Item("done-" + i, false, "once", day.AddHours(4 + i));
                completed.TaskCompleted = true; items.Add(completed);
            }
            ReminderStore.Save(Live(w)); string before = File.ReadAllText(ReminderStore.FilePath);
            Call(w, "UpdateReminderList"); Drain();
            string key = ws.CanvasCards()[0].Key;
            var board = (FreeCanvasBoard)Get(w, "_canvasBoard");
            Assert(board != null && !board.IsTemporaryLayout, "Main free canvas was not mounted");
            string shots = Environment.GetEnvironmentVariable("APPSHELF_WIDGET_CI_IMAGES");
            var originalCard = ReminderCard(ws);
            var originalRow = WidgetControl<Grid>(originalCard, "row");
            var outer = ws.CanvasCards()[0].Value;
            MainWindow.ReminderWidgetCard card = null;
            ScrollViewer viewport = null;
            Grid firstRow = null;
            foreach (var size in new[] { new Tuple<string, int, int>("compact", 200, 100),
                new Tuple<string, int, int>("normal", 260, 220),
                new Tuple<string, int, int>("wide", 400, 260) })
            {
                var candidate = board.ResizeCandidate(key, size.Item2, size.Item3);
                Assert(candidate != null && board.CommitPlacement(key, candidate), "Real canvas resize rejected " + size.Item1);
                Drain();
                card = ReminderCard(ws); card.UpdateLayout();
                Assert(Object.ReferenceEquals(originalCard, card) && card.BorderThickness == new Thickness(0) &&
                    outer.BorderThickness == new Thickness(1), "Resize replaced the widget or left a second outline");
                var header = WidgetControl<DockPanel>(card, "header");
                var open = WidgetControl<Button>(card, "open");
                var progress = WidgetControl<TextBlock>(card, "remaining");
                var add = WidgetControl<Button>(card, "add");
                var grip = WidgetControl<TextBlock>(card, "grip");
                Assert(!Controls<Grid>(card).Exists(x=>AutomationProperties.GetAutomationId(x)=="reminder-widget-bar"),
                    "Widget still displays a progress bar");
                viewport = WidgetControl<ScrollViewer>(card, "list");
                viewport.ScrollToTop(); Drain();
                Assert(((TextBlock)open.Content).Text == UiLanguage.T("Сегодня ↗", "Today ↗") &&
                    progress.Text == "6" &&
                    grip.Cursor == Cursors.SizeAll && grip.IsHitTestVisible && !String.IsNullOrEmpty((string)grip.ToolTip),
                    "Header lost pinned commands, open count or a live drag target");
                Assert(WidgetBounds(open, card).Right <= WidgetBounds(progress, card).Left + 1 &&
                    WidgetBounds(progress, card).Right <= WidgetBounds(add, card).Left + 1 &&
                    WidgetBounds(add, card).Right <= WidgetBounds(grip, card).Left + 1 &&
                    WidgetBounds(grip, card).Right <= card.ActualWidth, "Header commands overlap at " + size.Item1);
                var taskRows = Controls<Grid>(card).FindAll(x => AutomationProperties.GetAutomationId(x) == "reminder-widget-row");
                firstRow = taskRows[0];
                Assert(Object.ReferenceEquals(firstRow, originalRow) && taskRows.Count == 6 &&
                    taskRows.TrueForAll(r => Math.Abs(r.ActualHeight - 24) < 0.5), "Rows reflowed or do not have one height");
                var firstTitle = WidgetControl<TextBlock>(firstRow, "title");
                var time = WidgetControl<TextBlock>(firstRow, "time");
                var mark = WidgetControl<CheckBox>(firstRow, "check");
                var message = WidgetControl<Button>(firstRow, "open-row");
                var hint = firstTitle.ToolTip as ToolTip;
                var hintText = hint == null ? null : hint.Content as TextBlock;
                Rect titleRect = WidgetBounds(firstTitle, firstRow), timeRect = WidgetBounds(time, firstRow);
                Assert(Object.ReferenceEquals(originalRow, firstRow) && firstTitle.Text == longTitle && firstTitle.FontSize == 13 &&
                    firstTitle.TextWrapping == TextWrapping.NoWrap && firstTitle.TextTrimming == TextTrimming.CharacterEllipsis &&
                    firstTitle.ActualHeight <= 20 && hintText != null && hintText.Text == "23:51 · " + longTitle &&
                    hintText.TextWrapping == TextWrapping.Wrap && AutomationProperties.GetName(firstTitle) == longTitle,
                    "The original title, fixed single line or full hover text was lost at " + size.Item1);
                var secondTitle = WidgetControl<TextBlock>(taskRows[1], "title");
                var secondTime = WidgetControl<TextBlock>(taskRows[1], "time");
                Assert(secondTitle.Text == different.Title.Replace('\n', ' ') &&
                    ((TextBlock)((ToolTip)secondTitle.ToolTip).Content).Text.EndsWith(different.Title) &&
                    ((SolidColorBrush)secondTime.Foreground).Color.G < ((SolidColorBrush)secondTitle.Foreground).Color.G,
                    "Line breaks changed the stored/accessible title, or future time is not visually secondary");
                Assert(time.Text == "23:51" && time.TextAlignment == TextAlignment.Right &&
                    Math.Abs(timeRect.Top - titleRect.Top) < 3 && titleRect.Right <= timeRect.Left + 1 &&
                    Math.Abs(timeRect.Right - firstRow.ActualWidth) <= 2 &&
                    time.Foreground.ToString() == (SystemParameters.HighContrast ? SystemColors.WindowTextBrush.ToString() : "#FFFFB0AD") &&
                    firstTitle.Foreground.ToString() == secondTitle.Foreground.ToString() && AutomationProperties.GetItemStatus(firstRow) == UiLanguage.T("Просрочено", "Overdue") &&
                    message.Opacity == 0 && !message.IsHitTestVisible && message.Focusable,
                    "Trailing clock, overdue style or the hidden action was clipped at " + size.Item1);
                mark.ApplyTemplate(); mark.UpdateLayout();
                var ring = mark.Template.FindName("Ring", mark) as Border;
                Assert(ring != null && ring.ActualWidth >= 16 && ring.ActualWidth <= 18 &&
                    ring.ActualHeight == ring.ActualWidth && mark.ActualWidth >= 24 && mark.ActualHeight >= 24 &&
                    mark.Focusable && mark.IsTabStop,
                    "Small completion circle reduced the real click/focus target");
                var corner = mark.TranslatePoint(new Point(2, 2), card);
                var hit = card.InputHitTest(corner) as DependencyObject;
                Assert(hit != null && (Object.ReferenceEquals(hit, mark) || mark.IsAncestorOf(hit)),
                    "The checkbox does not accept clicks outside the painted ring");

                double fullWidth = new FormattedText(longTitle, CultureInfo.GetCultureInfo(language), firstTitle.FlowDirection,
                    new Typeface(firstTitle.FontFamily, firstTitle.FontStyle, firstTitle.FontWeight, firstTitle.FontStretch),
                    firstTitle.FontSize, firstTitle.Foreground, VisualTreeHelper.GetDpi(firstTitle).PixelsPerDip)
                    .WidthIncludingTrailingWhitespace;
                if (size.Item1 == "compact")
                {
                    Assert(card.ActualHeight >= 100 && card.ActualHeight <= 126 && titleRect.Width + 2 < fullWidth &&
                        viewport.ScrollableHeight > 0 && viewport.ViewportHeight > 45,
                        "Compact slot cannot trim its title or keep an accessible list: " + card.RenderSize +
                        ", title=" + titleRect.Width + ", full=" + fullWidth + ", viewport=" + viewport.ViewportHeight);
                var top = WidgetBounds(header, card);
                viewport.ScrollToBottom(); Drain();
                Assert(viewport.VerticalOffset > 0 && WidgetBounds(header, card) == top,
                    "Scrolling moved the pinned header");
                    Assert(WidgetControl<TextBlock>(taskRows[5], "title").Text == last.Title &&
                        WidgetBounds(taskRows[5], card).Bottom <= WidgetBounds(viewport, card).Bottom + 1,
                        "Last sorted task wasn't reachable through the list");
                    viewport.ScrollToTop(); Drain();
                }
                if (size.Item1 == "wide")
                    Assert(titleRect.Width + 0.5 >= fullWidth, "Wider space did not reveal the whole title on the same row: " +
                        titleRect.Width + " DIP available, " + fullWidth + " DIP required");
                if (language == UiLanguage.Russian && !String.IsNullOrEmpty(shots))
                {
                    Directory.CreateDirectory(shots);
                    Picture(outer, w.Background, shots, "reminder-widget-" + size.Item1);
                    if (size.Item1 == "compact")
                    {
                        hint.PlacementTarget = firstTitle;
                        hint.IsOpen = true;
                        try
                        {
                            Drain(); hint.UpdateLayout();
                            Assert(hint.IsOpen && hint.ActualWidth > 100 && hint.ActualHeight > 18,
                                "The real hover tooltip could not lay out");
                            Picture(hint, FluentUi.SurfaceRaised, shots, "reminder-widget-full-title");
                        }
                        finally { hint.IsOpen = false; Drain(); }
                    }
                    if (size.Item1 == "wide")
                    {
                        var surface = (DockPanel)Get(w, "_mainBackgroundHost");
                        Brush originalBackground = surface.Background;
                        Brush light = FluentUi.Brush("#F4F7FB");
                        surface.Background = light;
                        try
                        {
                            Drain(); card.UpdateLayout();
                            Assert(WidgetBounds(firstTitle, firstRow) == titleRect &&
                                WidgetBounds(time, firstRow) == timeRect && card.Opacity == 1,
                                "Light backdrop changed the labels or faded the entire widget");
                            Picture(outer, light, shots, "reminder-widget-wide-light");
                        }
                        finally { surface.Background = originalBackground; Drain(); }
                    }
                }
                Console.WriteLine("WPF reminder widget " + language + " " + size.Item1 + " " + card.RenderSize +
                    " list=" + viewport.ViewportHeight + " scroll=" + viewport.ScrollableHeight);
            }
            var rowAction = WidgetControl<Button>(firstRow, "open-row");
            Size original = firstRow.RenderSize;
            var activeTitle = WidgetControl<TextBlock>(firstRow, "title");
            var activeClock = WidgetControl<TextBlock>(firstRow, "time");
            Rect stableTitle = WidgetBounds(activeTitle, firstRow), stableClock = WidgetBounds(activeClock, firstRow);
            Assert(!WidgetHits(rowAction, card), "An invisible row action intercepts input");
            WidgetMouse(firstRow, UIElement.MouseEnterEvent);
            Assert(rowAction.Opacity == 1 && rowAction.IsHitTestVisible && WidgetHits(rowAction, card) &&
                original == firstRow.RenderSize && stableTitle.Width >= WidgetBounds(activeTitle, firstRow).Width &&
                stableClock == WidgetBounds(activeClock, firstRow),
                "WPF pointer enter did not disclose an action without altering row height or clock");
            var wideHeader = WidgetControl<DockPanel>(card, "header");
            WidgetMouse(firstRow, UIElement.MouseLeaveEvent);
            Assert(rowAction.Opacity == 0 && !rowAction.IsHitTestVisible && !WidgetHits(rowAction, card),
                "WPF pointer leave didn't hide the row action");
            var targetRow = Controls<Grid>(card).FindAll(x => AutomationProperties.GetAutomationId(x) == "reminder-widget-row")[3];
            var targetAction = WidgetControl<Button>(targetRow, "open-row");
            var targetCheck = WidgetControl<CheckBox>(targetRow, "check");
            targetAction.BringIntoView(); w.Activate(); Drain();
            Keyboard.Focus(targetCheck); Drain();
            bool desktopFocus = targetCheck.IsKeyboardFocused;
            if (!desktopFocus)
            {
                // The same bubbling WPF focus event can be tested when Windows
                // withholds foreground ownership from the isolated STA runner.
                targetCheck.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount,
                    null, targetCheck) { RoutedEvent = Keyboard.GotKeyboardFocusEvent });
                Drain();
            }
            Assert(targetAction.Opacity == 1, "Focusing a row checkbox did not disclose the next command");
            if (desktopFocus)
            {
                Assert(targetCheck.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)), "Tab did not move focus");
                Drain();
                Assert(targetAction.IsKeyboardFocused, "Tab jumped over the disclosed command");
            }
            else targetAction.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount,
                targetCheck, targetAction) { RoutedEvent = Keyboard.GotKeyboardFocusEvent });
            Console.WriteLine("WPF row focus " + language + ": " + (desktopFocus ? "native keyboard" : "routed event in STA"));
            Rect targetBounds = WidgetBounds(targetAction, card);
            Assert(targetAction.Focusable && targetAction.IsTabStop &&
                targetAction.Opacity == 1 && WidgetHits(targetAction, card) &&
                targetBounds.Right <= card.ActualWidth && targetBounds.Bottom <= WidgetBounds(viewport, card).Bottom + 1,
                "A keyboard-only user cannot see or reach the selected row action");
            if (desktopFocus) Keyboard.Focus(WidgetControl<Button>(wideHeader, "open"));
            else targetAction.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount,
                targetAction, WidgetControl<Button>(wideHeader, "open")) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            Drain();
            Assert(targetAction.Opacity == 0 && !WidgetHits(targetAction, card), "Leaving the row focus didn't hide its action");
            // A real WPF button raises this same Click for Enter/Space.
            Click(targetAction); Drain();
            var popup=targetAction.ContextMenu;
            Assert(popup.IsOpen && targetRow.ContextMenu==popup &&
                Controls<MenuItem>(popup).Any(x=>AutomationProperties.GetAutomationId(x)=="plan-edit-series"),
                "Compact row action did not display the applicable recurring occurrence menu");
            if (language==UiLanguage.Russian && !String.IsNullOrEmpty(shots))
                PictureReminderPopup(w,popup,shots,"reminder-widget-shared-occurrence-menu");
            popup.IsOpen=false; Drain();
            WidgetTitleClick(WidgetControl<TextBlock>(targetRow,"title")); Drain();
            var reminders = (Window)Get(w, "_remindersWindow");
            var selected = FocusManager.GetFocusedElement(reminders) as Border;
            string expected = ReminderStore.OccurrenceId(series, Now.AddMinutes(3));
            Assert(selected != null && (string)selected.Tag == expected &&
                Get(w, "_reminderView").ToString() == "Today" &&
                File.ReadAllText(ReminderStore.FilePath) == before,
                "Open action missed the exact recurring slot among identical labels/times or wrote data");
        }
        finally { if (w != null) w.Close(); Now = previous; }
    }
    private static void SelectionReactivation()
    {
        MainWindow w = Open();
        try
        {
            var item = Item("selected", false, "once", Now.Date.AddDays(1).AddHours(9));
            item.Title="Подтвердить доставку";
            item.TaskCompleted=true; item.Favorite=true;
            var target=Now.Date.AddDays(2).AddHours(10);
            Live(w).Reminders.Add(item); ReminderStore.Save(Live(w));
            Call(w, "ShowRemindersWindow");
            Window list = (Window)Get(w, "_remindersWindow");
            Click(Button(list, "Все"));
            var completedCard = ManagedCards(list).Single();
            Assert(HasTitle(list, item.Title) && ManagedAction(completedCard, "toggle").IsEnabled &&
                ManagedAction(completedCard, "delete").IsEnabled, "Completed row blocked reactivation or deletion");
            modal = delegate(Window editor) {
                Assert(editor.Title.EndsWith("Назначить новый срок"), "Restart must request a new due date");
                var path=Environment.GetEnvironmentVariable("APPSHELF_REMINDER_MANAGEMENT_CI");
                if(!String.IsNullOrEmpty(path)) {
                    Directory.CreateDirectory(path);
                    FrameworkElement visual=(FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)editor.Content);
                    Picture(visual,editor.Background,path,"restart");
                }
                Click(Button(editor,"Сохранить"));
                Assert(editor.IsVisible && ReminderStore.IsTaskCompleted(Live(w).Reminders.Single()),
                    "Rearmed an old future due without changing it");
                Controls<DatePicker>(editor)[0].SelectedDate=Now.AddDays(-1).Date;
                Click(Button(editor,"Сохранить"));
                Assert(editor.IsVisible && Live(w).Reminders.Single()==item, "Past restart accepted");
                Controls<DatePicker>(editor)[0].SelectedDate=target.Date;
                Controls<ReminderTimePicker>(editor)[0].SetTime(target.TimeOfDay);
                Drain();
                int errors=Errors;
                using(var locked=new FileStream(ReminderStore.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read))
                    Click(Button(editor,"Сохранить"));
                Assert(editor.IsVisible && Errors==errors+1 && Live(w).Reminders.Single()==item,
                    "Failed restart changed the live task");
                Click(Button(editor,"Сохранить"));
            };
            ManagedAction(completedCard,"toggle").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            string warning; bool safe;
            var next=Live(w).Reminders.Single();
            Assert(next.Id==ReminderStore.RestartId(item.Id) && next.Id!=item.Id && next.Favorite && next.Active &&
                !next.PendingAlert && !ReminderStore.IsTaskClosed(next) && next.DueLocal==ReminderStore.ToValue(target) &&
                next.OriginalDueLocal==next.DueLocal && ReminderStore.Load(out warning,out safe).Reminders.Single().SameState(next)
                && safe && HasTitle(list,next.Title), "Restart did not atomically replace the closed reminder");
            modal = delegate(Window dialog) { Click(Button(dialog,"Удалить")); };
            ManagedAction(ManagedCards(list).Single(),"delete").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            Assert(Live(w).Reminders.Count==0 && ReminderStore.Load(out warning,out safe).Reminders.Count==0 && safe,
                "Deletion left an old or restarted task");
        }
        finally { modal=null; w.Close(); }
    }
    private static void DeleteSeriesWithAlert()
    {
        MainWindow w=Open();
        try
        {
            var series=Item("delete-series",true,"daily",Now.AddMinutes(-1));
            var closed=Item("closed-child",false,"once",Now.AddDays(-1));
            closed.TaskCompleted=true; closed.ParentId=series.Id; closed.OriginalDueLocal=closed.DueLocal;
            var future=Item("future-child",true,"once",Now.AddDays(2));
            future.ParentId=series.Id; future.OriginalDueLocal=future.DueLocal;
            Live(w).Reminders.AddRange(new[]{series,closed,future});
            ReminderStore.Save(Live(w)); Call(w,"CheckDueReminders"); Drain();
            var alert=(Window)Get(w,"_reminderAlertWindow");
            Assert(alert!=null && alert.IsVisible && Live(w).Reminders.Count==4, "Missing series alert fixture");
            Call(w,"ShowRemindersWindow");
            var list=(Window)Get(w,"_remindersWindow"); Click(Button(list,"Все"));
            modal=delegate(Window dialog) { Click(Button(dialog,"Удалить")); };
            Action remove=delegate {
                ManagedAction(ManagedCards(list).Single(),"delete").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            };
            int errors=Errors;
            using(var locked=new FileStream(ReminderStore.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read)) remove();
            Assert(Errors==errors+1 && Live(w).Reminders.Count==4 && alert.IsVisible,
                "Failed deletion removed an alert or detached exception");
            remove(); Call(w,"CheckDueReminders"); Drain();
            string warning; bool safe;
            Assert(Get(w,"_reminderAlertWindow")==null && ((List<string>)Get(w,"_pendingReminderIds")).Count==0 &&
                Live(w).Reminders.Count==0 && ReminderStore.Load(out warning,out safe).Reminders.Count==0 && safe,
                "Deleted series retained a pending alert, exception or closed occurrence");
        }
        finally { modal=null; w.Close(); }
    }
    private static void RepeatedDelivery()
    {
        MainWindow w = Open(); DateTime previous = Now;
        try
        {
            Now = new DateTime(2030, 1, 31, 18, 0, 0);
            ReminderItem parent = Item("monthly-parent", true, "monthly", Now);
            parent.RepeatDay = 31;
            Live(w).Reminders.Add(parent); ReminderStore.Save(Live(w));
            Call(w, "CheckDueReminders");
            Assert(Live(w).Reminders.Count == 2, "First delivery did not create exactly one occurrence");
            ReminderItem child = Live(w).Reminders[1]; string id = child.Id, schedule = parent.DueLocal;
            Assert(schedule == "2030-02-28T18:00:00", "Monthly schedule changed");
            foreach (int minutes in new int[] { 10, 30, 60 })
            {
                Window alert = (Window)Get(w, "_reminderAlertWindow");
                Click(Button(alert, (minutes == 60 ? "1 ч." : minutes + " мин.") +
                    "  →  " + Now.AddMinutes(minutes).ToString("HH:mm", CultureInfo.InvariantCulture)));
                Assert(child.Active && child.Id == id && child.ParentId == parent.Id &&
                    Live(w).Reminders.Count == 2 && parent.DueLocal == schedule,
                    "Snooze duplicated occurrence or shifted monthly parent");
                Now = Now.AddMinutes(minutes);
                Call(w, "CheckDueReminders");
                Assert(!child.Active && Live(w).Reminders.Count == 2 &&
                    Get(w, "_reminderAlertWindow") != null, "Redelivery duplicated or lost occurrence");
            }
            Click(Button((Window)Get(w, "_reminderAlertWindow"), "Готово"));
            string warning; bool safe;
            ReminderDocument loaded = ReminderStore.Load(out warning, out safe);
            Assert(safe && loaded.Reminders.Count == 2 && loaded.Reminders[0].DueLocal == schedule &&
                loaded.Reminders[1].Id == id && loaded.Reminders[1].ParentId == parent.Id,
                "Repeated delivery did not survive reload");
        }
        finally { Now = previous; w.Close(); }
    }
    private static void CleanupOpenAlert()
    {
        DateTime previous = Now;
        Now = DateTime.Today.AddHours(10);
        MainWindow w = Open();
        try
        {
            // Candidate code and test fixtures share the frozen audit clock.
            Live(w).Reminders.Add(Item("daily", true, "daily", Now.AddMinutes(-1)));
            ReminderStore.Save(Live(w)); Call(w, "CheckDueReminders");
            Window alert = (Window)Get(w, "_reminderAlertWindow");
            Call(w, "ShowRemindersWindow");
            Window list = (Window)Get(w, "_remindersWindow");
            Assert(HasTitle(list, Live(w).Reminders[1].Title), "Pending occurrence missing from Today");
            Click(Button(alert, "10 мин.  →  10:10"));
            Assert(Get(w, "_reminderAlertWindow") == null && Live(w).Reminders.Count == 2 &&
                Live(w).Reminders[1].Active, "Cleanup broke snooze in the open alert");
        }
        finally { w.Close(); Now = previous; }
    }
    private static void EditOccurrence()
    {
        MainWindow w = Open();
        try
        {
            ReminderItem item = Item("child", true, "once", DateTime.Now.AddDays(2));
            item.ParentId = "parent"; Live(w).Reminders.Add(item); ReminderStore.Save(Live(w));
            modal = delegate(Window d) { Click(Button(d, "Сохранить")); };
            Call(w, "EditReminder", item);
            string warning; bool safe;
            Assert(ReminderStore.Load(out warning, out safe).Reminders[0].ParentId == "parent",
                "Editing an occurrence discards its parentId on disk");
        }
        finally { w.Close(); }
    }
    private static void Intervals()
    {
        MainWindow w = Open();
        try
        {
            modal = delegate(Window d)
            {
                List<TextBox> boxes = Controls<TextBox>(d);
                boxes[0].Text = "0"; Click(Button(d, "Сохранить"));
                Assert(d.IsVisible, "Invalid quick interval was accepted");
                boxes[0].Text = "5"; boxes[1].Text = "120"; boxes[2].Text = "10080";
                using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    string before = File.ReadAllText(ConfigStore.FilePath); int errors = Errors;
                    Click(Button(d, "Сохранить"));
                    Assert(d.IsVisible && Errors == errors + 1 && File.ReadAllText(ConfigStore.FilePath) == before,
                        "Failed quick-interval save closed dialog or changed data");
                }
                Click(Button(d, "Сохранить"));
            };
            Call(w, "ConfigureQuickSnoozeIntervals", w);
            string warning; bool safe;
            AppConfig config = ConfigStore.Load(out warning, out safe);
            Assert(config.SnoozeQuickMinutes[0] == 5 && config.SnoozeQuickMinutes[1] == 120 &&
                config.SnoozeQuickMinutes[2] == 10080, "Quick intervals were not persisted");
            foreach (int unit in new int[] { 0, 1, 2 })
            {
                int selected = unit;
                modal = delegate(Window d)
                {
                    Controls<ComboBox>(d)[0].SelectedIndex = selected;
                    Controls<TextBox>(d)[0].Text = "10081"; Click(Button(d, "Отложить"));
                    Assert(d.IsVisible, "Excessive custom interval was accepted");
                    Controls<TextBox>(d)[0].Text = "2"; Click(Button(d, "Отложить"));
                };
                int expected = selected == 0 ? 2 : selected == 1 ? 120 : 2880;
                Assert((int)Call(w, "ShowCustomSnoozeInterval", w) == expected, "Incorrect custom units");
            }
            modal = delegate(Window d) { Click(Button(d, "Отмена")); };
            Assert(Call(w, "ShowCustomSnoozeInterval", w) == null, "Custom cancel returned an interval");
        }
        finally { w.Close(); }
    }

    private static void CheckReminderPageIndicators(Button selected)
    {
        var tabs = (WrapPanel)LogicalTreeHelper.GetParent(selected);
        tabs.UpdateLayout();
        Assert(tabs.Children.Count == 4, "Expected Today, Week, All and Inbox");
        foreach (Button tab in tabs.Children)
        {
            CheckInteractionLayers(tab, "TabState", "Reminder tab lost hover, press or keyboard focus");
            var chrome = (Border)tab.Template.FindName("TabChrome", tab);
            var host = (Border)tab.Template.FindName("TabContentHost", tab);
            var line = (Border)tab.Template.FindName("TabIndicator", tab);
            Assert(chrome.CornerRadius == new CornerRadius(6) && chrome.BorderThickness == new Thickness(0) &&
                host.BorderThickness == new Thickness(0, 0, 0, 3) && line != null &&
                line.CornerRadius == new CornerRadius(0) && !line.IsHitTestVisible &&
                line.Background == tab.BorderBrush && (line.Background != Brushes.Transparent) == (tab == selected),
                "Only the selected reminder page should show a flat underline: " + tab.Content);
            Rect bounds = line.TransformToAncestor(tab).TransformBounds(new Rect(line.RenderSize));
            Assert(bounds.Height == 3 && Math.Abs(bounds.Bottom - tab.ActualHeight) < 0.01 &&
                Math.Abs(bounds.Left) < 0.01 && Math.Abs(bounds.Right - tab.ActualWidth) < 0.01,
                "Indicator must span the bottom three DIPs of the tab: " + tab.Content + " " + bounds);
        }
    }

    private static void CheckPlanShortcuts(Window list, string task, bool compact)
    {
        var check = PlanControl<CheckBox>(list, "check", task);
        var more = PlanControl<Button>(list, "more", task);
        var row = (Grid)LogicalTreeHelper.GetParent(more);
        Assert(check.IsVisible && more.IsVisible && more.IsTabStop && check.IsTabStop &&
            Object.ReferenceEquals(LogicalTreeHelper.GetParent(check), row),
            "Completion and menu must stay on the selected task");
        foreach (string id in new[] { "snooze-button", "move-today-button" })
        {
            var shortcut = PlanControl<Button>(row, id);
            Assert(shortcut.Visibility == (compact ? Visibility.Collapsed : Visibility.Visible) &&
                Math.Abs(row.ColumnDefinitions[Grid.GetColumn(shortcut)].ActualWidth - (compact ? 0 : 34)) < 1,
                "Wrong shortcut or reserved space after resizing: " + id);
        }
        Assert(PlanMenuItem(more.ContextMenu, "snooze") != null && PlanMenuItem(more.ContextMenu, "skip") != null,
            "Occurrence menu lost a shortcut");
    }
    private static void CompactPlanActions()
    {
        DateTime previous = Now, day = new DateTime(2026, 12, 14);
        MainWindow w = null;
        try
        {
            Now = day.AddHours(8);
            w = Open();
            var series = Item("compact-series", true, "hourly", day.AddHours(9));
            series.Title = "Проверить документы"; series.RepeatHours = 2;
            var original = series.Copy();
            Live(w).Reminders.Add(series); ReminderStore.Save(Live(w));
            Call(w, "ShowRemindersWindow"); Drain();
            var list = (Window)Get(w, "_remindersWindow");
            string selection = series.Title + " · 11:00";
            string id = ReminderStore.OccurrenceId(series, day.AddHours(11));
            foreach (bool compact in new[] { true, false, true })
            {
                list.Width = compact ? list.MinWidth : 680; Drain(); list.UpdateLayout();
                CheckPlanShortcuts(list, selection, compact);
            }
            string path = Environment.GetEnvironmentVariable("APPSHELF_REMINDER_MANAGEMENT_CI");
            var actions = OpenPlanMenu(list, selection);
            Assert(Object.ReferenceEquals(actions, SelectedDayPlanMenu(list, id)),
                "Today menu opened for another occurrence");
            if (!String.IsNullOrEmpty(path)) PictureReminderPopup(list, actions, path, "today-narrow-menu");
            actions.IsOpen = false;
            PlanMenuItem(actions, "snooze").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            ContextMenu intervals = null;
            foreach (PresentationSource source in PresentationSource.CurrentSources)
            {
                intervals = OpenPopupInside(source.RootVisual, "plan-snooze-10");
                if (intervals != null) break;
            }
            Assert(intervals != null && PlanMenuItem(intervals, "snooze-10") != null &&
                Object.ReferenceEquals(intervals.PlacementTarget, PlanControl<Button>(list, "more", selection)),
                "Compact snooze popup lost its task button or interval");
            intervals.IsOpen = false;
            PlanMenuItem(intervals, "snooze-10").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            var changed = Live(w).Reminders.Single(x => x.Id == id);
            Assert(changed.DueLocal == ReminderStore.ToValue(day.AddHours(11).AddMinutes(10)) &&
                changed.OriginalDueLocal == ReminderStore.ToValue(day.AddHours(11)) && !changed.MovedByUser &&
                series.DueLocal == original.DueLocal && series.ExcludedSlots.SequenceEqual(new[] { changed.OriginalDueLocal }),
                "Snoozing a later occurrence shifted the series or a neighboring slot");
            Click(Button(list, "Неделя"));
            selection = series.Title + " · 11:10";
            CheckPlanShortcuts(list, selection, true);
            var weekly = OpenPlanMenu(list, selection);
            Assert(Object.ReferenceEquals(weekly, SelectedDayPlanMenu(list, id)) &&
                Object.Equals(PlanMenuItem(weekly, "skip").Header, "Пропустить это срабатывание") &&
                weekly.Items.IndexOf(PlanMenuItem(weekly, "skip")) < weekly.Items.IndexOf(PlanMenuItem(weekly, "skip-day")),
                "Week lost the individual skip or changed its order");
            if (!String.IsNullOrEmpty(path)) PictureReminderPopup(list, weekly, path, "week-narrow-menu");
            weekly.IsOpen = false;
            PlanMenuItem(weekly, "skip").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            string warning; bool writable;
            var saved = ReminderStore.Load(out warning, out writable);
            Assert(writable && saved.Reminders.Count == 2 && saved.Reminders.Single(x => x.Id == id).TaskSkipped &&
                saved.Reminders.Single(x => x.Id == series.Id).DueLocal == original.DueLocal &&
                PlanControl<CheckBox>(list, "check", series.Title + " · 09:00").IsVisible &&
                PlanControl<CheckBox>(list, "check", series.Title + " · 13:00").IsVisible,
                "Skipping the snoozed task duplicated data, skipped another slot or changed the series");
        }
        finally { if (w != null) w.Close(); Now = previous; }
    }
    private static void ReminderManagementEvidence(string path)
    {
        DateTime previous = Now;
        MainWindow w = null;
        try
        {
            Directory.CreateDirectory(path);
            Now = new DateTime(2026, 12, 18, 12, 0, 0);
            w = Open();
            var favorite = Item("favorite", true, "daily", Now.AddHours(3));
            favorite.Title = "Проверить документы перед встречей";
            favorite.Favorite = true;
            var overdue = Item("overdue", false, "once", Now.AddHours(-2));
            overdue.Title = "Забрать заказ";
            var longTitle = Item("long-title", true, "once", Now.AddHours(5));
            longTitle.Title = "Подготовить заметки и проверить особенно длинное название напоминания";
            var completed = Item("completed", false, "once", Now.AddDays(-1).AddHours(-3));
            completed.Title = "Подтвердить доставку";
            completed.TaskCompleted = true;
            var skipped = Item("skipped", false, "once", Now.AddDays(-2).AddHours(1));
            skipped.Title = "Уточнить расписание";
            skipped.TaskSkipped = true;
            Live(w).Reminders.AddRange(new[] { favorite, overdue, longTitle, completed, skipped });
            ReminderStore.Save(Live(w));

            Call(w, "ShowRemindersWindow");
            Window list = (Window)Get(w, "_remindersWindow");
            var tabs = new[] { "Сегодня", "Неделя", "Все" };
            var names = new[] { "today", "week", "active" };
            foreach (bool narrow in new[] { false, true })
            {
                list.Width = narrow ? list.MinWidth : 680;
                for (int index = 0; index < tabs.Length; index++)
                {
                    Button tab = Button(list, tabs[index]);
                    Click(tab);
                    Assert(AutomationProperties.GetItemStatus(tab) == "Выбрано", "Wrong evidence view: " + tabs[index]);
                    list.UpdateLayout(); Drain();
                    CheckReminderPageIndicators(tab);
                    if (names[index] == "today" || names[index] == "week")
                        CheckPlanShortcuts(list, favorite.Title, narrow);
                    if (names[index] == "week")
                    {
                        var title = Controls<TextBlock>(list).First(x => x.Text == favorite.Title);
                        var check = PlanControl<CheckBox>(list, "check", favorite.Title);
                        var viewport = (ScrollViewer)Get(w, "_reminderScroll");
                        check.BringIntoView(); Drain();
                        var titleBounds = title.TransformToAncestor(viewport).TransformBounds(new Rect(title.RenderSize));
                        var checkBounds = check.TransformToAncestor(viewport).TransformBounds(new Rect(check.RenderSize));
                        Assert(titleBounds.Width >= 96 && titleBounds.Top >= -0.5 &&
                            titleBounds.Bottom <= viewport.ActualHeight + 0.5 &&
                            checkBounds.Top >= -0.5 && checkBounds.Bottom <= viewport.ActualHeight + 0.5,
                            "Week evidence clipped the first title or its completion button");
                        Assert(Grid.GetRow(check) == (narrow ? 1 : 0),
                            "Week action layout did not follow the actual row width");
                    }
                    FrameworkElement visual = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)list.Content);
                    Picture(visual, list.Background, path, names[index] + (narrow ? "-narrow" : "-wide"));
                    if (!narrow && names[index] == "active")
                    {
                        Border owner = ManagedCards(list).Single(x => Object.Equals(x.Tag, favorite.Id));
                        owner.BringIntoView(); Drain();
                        ContextMenu menu = owner.ContextMenu;
                        menu.PlacementTarget = owner;
                        menu.IsOpen = true; Drain();
                        try
                        {
                            menu.UpdateLayout(); Drain();
                            Assert(menu.IsOpen && menu.ActualWidth > 50 && menu.ActualHeight > 50,
                                "Real active-row popup did not lay out");
                            Picture(menu, menu.Background ?? FluentUi.Background, path, "active-menu");
                        }
                        finally { menu.IsOpen = false; Drain(); }
                    }
                }
            }
            list.Close();
        }
        finally { if (w != null) w.Close(); Now = previous; }
    }

    private static void CleanupScopes()
    {
        MainWindow w = Open();
        try
        {
            Live(w).Reminders.Add(Item("old", false, "once", Now.AddDays(-40)));
            ReminderItem skipped = Item("skipped", false, "once", Now.AddDays(-8));
            skipped.TaskSkipped = true; skipped.TaskCompleted = false;
            Live(w).Reminders.Add(skipped);
            Live(w).Reminders.Add(Item("future", true, "once", Now.AddDays(2)));
            Live(w).Reminders.Add(Item("parent", true, "weekly", Now.AddDays(3)));
            ReminderStore.Save(Live(w)); string before = File.ReadAllText(ReminderStore.FilePath);
            Call(w, "ShowRemindersWindow");
            Window list = (Window)Get(w, "_remindersWindow");
            Button activeNav = Button(list, "Все");
            Assert(System.Windows.Automation.AutomationProperties.GetItemStatus(Button(list, "Сегодня")) == "Выбрано",
                "Today must open first");
            CheckReminderPageIndicators(Button(list, "Сегодня"));
            var weekNav = Button(list, "Неделя");
            Click(weekNav);
            CheckReminderPageIndicators(weekNav);
            Click(activeNav);
            CheckReminderPageIndicators(activeNav);
            Assert(activeNav.IsEnabled && weekNav.IsEnabled &&
                AutomationProperties.GetItemStatus(activeNav)=="Выбрано" &&
                AutomationProperties.GetItemStatus(weekNav)==String.Empty &&
                activeNav.BorderBrush!=weekNav.BorderBrush,"Active navigation styling");
            Button refresh = Controls<Button>(list).Find(b=>Object.Equals(b.Tag, "ReminderSyncSettingsLink"));
            Assert(refresh!=null && refresh.Content is System.Windows.Shapes.Path &&
                ((System.Windows.Shapes.Path)refresh.Content).Stroke.ToString() ==
                    (SystemParameters.HighContrast ? SystemColors.WindowTextBrush.ToString() :
                    (bool)Get(w, "_reminderListDark") ? FluentUi.Secondary.ToString() : "#FF44566F") &&
                System.Windows.Automation.AutomationProperties.GetItemStatus(refresh)=="Облако не подключено" &&
                refresh.ContextMenu.Items.OfType<MenuItem>().Any(x=>Object.Equals(x.Tag,"ReminderHeaderSyncNow") && !x.IsEnabled),
                "Compact cloud action unavailable or claiming a disconnected profile is synchronized");
            list.Width=680; list.UpdateLayout(); Drain();
            WrapPanel actions = (WrapPanel)LogicalTreeHelper.GetParent(refresh);
            Assert(Grid.GetRow(actions)==0,"Wide toolbar should share a row");
            Assert(HasTitle(list, "Audit future") && HasTitle(list, "Audit parent") &&
                HasTitle(list, "Audit old") && HasTitle(list, "Audit skipped"), "All roots must remain manageable");
            Assert(Controls<TextBlock>(list).Single(x => x.Text == "Audit future").Foreground.ToString() == list.Foreground.ToString(),
                "Active row text must use the foreground of the reminder window, even with a light OS theme");
            list.Width=list.MinWidth; list.UpdateLayout(); Drain();
            Assert(!Controls<Button>(list).Exists(x=>Object.Equals(x.Content,"История")), "History tab still present");
            ButtonsInside(list);
            Click(Button(list, "Сегодня"));
            Assert(!HasTitle(list,"Audit old")&&!HasTitle(list,"Audit skipped"),"Closed reminders leaked into Today");
            list.Close(); Call(w, "ShowRemindersWindow");
            list = (Window)Get(w, "_remindersWindow");
            Assert(System.Windows.Automation.AutomationProperties.GetItemStatus(Button(list, "Сегодня")) == "Выбрано",
                "Window did not reopen on Today");
            Click(Button(list, "Все"));
            Assert(HasTitle(list, "Audit future") && HasTitle(list, "Audit skipped"), "Lost reminders on reopen");
            Assert(Live(w).Reminders.Count == 4 && File.ReadAllText(ReminderStore.FilePath) == before,
                "Browsing changed reminder storage");
        }
        finally { w.Close(); }
    }
    private static List<FrameworkElement> FooterCards(MainWindow w)
    {
        List<FrameworkElement> cards = new List<FrameworkElement>();
        foreach (FrameworkElement child in ((WrapPanel)Get(w, "_bottomCompactItems")).Children)
            if (MainWindow.GetBottomOrderKey(child) != null) cards.Add(child);
        return cards;
    }
    private static ListBox FooterIndicatorSettings(Window dialog)
    {
        var matches = Controls<ListBox>(dialog).FindAll(box =>
            Object.Equals(box.Tag, "BottomPanelIndicatorSettings"));
        Assert(matches.Count == 1, "Expected one footer indicator settings list");
        return matches[0];
    }
    private static void PanelSettings()
    {
        MainWindow w = Open();
        try
        {
            modal = delegate(Window d)
            {
                Assert(!Controls<ComboBox>(d).Exists(candidate => candidate.Items.Count == 3 &&
                    candidate.Items[2] is ComboBoxItem &&
                    Convert.ToString(((ComboBoxItem)candidate.Items[2]).Tag) == "detailed"),
                    "Obsolete bottom panel mode selector returned");
                ListBox favorites = FooterIndicatorSettings(d);
                int timerRows = 0;
                foreach (ListBoxItem row in favorites.Items)
                {
                    CheckBox check = (CheckBox)row.Content;
                    string key = Convert.ToString(check.Tag);
                    Assert(key != "countdown" && key != "pomodoro", "Legacy timer row exposed in settings");
                    if (key == "timers") timerRows++;
                    check.IsChecked = false;
                }
                Assert(timerRows == 1, "Expected exactly one timer settings row");
                for (int i = 0; i < favorites.Items.Count; i++)
                {
                    CheckBox check = (CheckBox)((ListBoxItem)favorites.Items[i]).Content;
                    if (Convert.ToString(check.Tag) != "reminders") continue;
                    check.IsChecked = true; favorites.SelectedIndex = i; break;
                }
                while (favorites.SelectedIndex > 0) Click(Button(d, "↑ Выше"));
                foreach (ListBoxItem row in favorites.Items)
                    if (Convert.ToString(((CheckBox)row.Content).Tag) == "timers") ((CheckBox)row.Content).IsChecked = true;
                Click(Button(d, "Сохранить"));
            };
            Call(w, "ShowSettings");
            string warning; bool safe;
            AppConfig loaded = ConfigStore.Load(out warning, out safe);
            Assert(loaded.BottomPanelMode == "compact" && loaded.BottomPanelFavorites.Contains("reminders") &&
                loaded.BottomPanelFavorites.Contains("timers") &&
                !loaded.BottomPanelFavorites.Contains("countdown") && !loaded.BottomPanelFavorites.Contains("pomodoro") &&
                loaded.BottomPanelFavorites.IndexOf("reminders") < loaded.BottomPanelFavorites.IndexOf("timers"),
                "Settings dialog lost indicator order");
            List<FrameworkElement> cards = FooterCards(w);
            Assert(cards.Count == 2 && MainWindow.GetBottomOrderKey(cards[0]) == "reminders" &&
                MainWindow.GetBottomOrderKey(cards[1]) == "timers" &&
                ((TextBlock)((Button)cards[0]).Content).Text == ((TextBlock)Get(w, "_remindersChipText")).Text,
                "Adaptive display differs from saved order");
            ContextMenu menu = ((Border)Get(w, "_footerBorder")).ContextMenu;
            Assert(menu != null && !Controls<Button>(w).Exists(x => Convert.ToString(x.Content) == "Подробнее ▾"),
                "General menu missing or old expand button present");
            string before = File.ReadAllText(ConfigStore.FilePath); int errors = Errors;
            modal = delegate(Window d) {
                foreach (ListBoxItem row in FooterIndicatorSettings(d).Items)
                    if (Convert.ToString(((CheckBox)row.Content).Tag) == "reminders") ((CheckBox)row.Content).IsChecked = false;
                Click(Button(d, "Сохранить"));
            };
            using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Call(w, "ShowSettings");
            Assert(Errors == errors + 1 && File.ReadAllText(ConfigStore.FilePath) == before &&
                ((AppConfig)Get(w, "_config")).BottomPanelFavorites.Contains("reminders") &&
                FooterCards(w)[0] == cards[0], "Failed indicator settings save changed memory, disk or live cards");
        }
        finally { w.Close(); }
    }
    private static void DialogLayout(string kind, bool minimum)
    {
        MainWindow w = Open();
        try
        {
            modal = delegate(Window d)
            {
                if (minimum) { d.Width = d.MinWidth; d.Height = d.MinHeight; }
                Drain(); Picture(d, kind + (minimum ? "-minimum" : "-default")); ButtonsInside(d);
                if (minimum && (kind == "quick" || kind == "confirm")) ScrollInput(d, kind);
            };
            if (kind == "quick") Call(w, "ConfigureQuickSnoozeIntervals", w);
            else if (kind == "week")
            {
                Call(w, "ShowRemindersWindow");
                Window week = (Window)Get(w, "_remindersWindow");
                Click(Button(week, "Неделя"));
                if (minimum) { week.Width = week.MinWidth; week.Height = week.MinHeight; }
                Drain(); Picture(week, kind + (minimum ? "-minimum" : "-default")); ButtonsInside(week);
            }
            else if (kind == "confirm") Call(w, "ConfirmReminderAction", w,
                "Удалить напоминание «" + new string('Ж', 200) + "»?", "Удалить");
            else
            {
                for (int i = 0; i < 5; i++)
                {
                    // Use the same fixed clock as CheckDueReminders, even on slow runners.
                    ReminderItem item = Item("alert-" + i, true, "once", Now.AddMinutes(-1));
                    item.Title = new string('Ж', 100); Live(w).Reminders.Add(item);
                }
                ReminderStore.Save(Live(w)); Call(w, "CheckDueReminders");
                Window alert = (Window)Get(w, "_reminderAlertWindow");
                Assert(alert != null, "Due alert was not rendered");
                if (minimum) { alert.Width = alert.MinWidth; alert.Height = alert.MinHeight; }
                Drain(); Picture(alert, kind + (minimum ? "-minimum" : "-default")); ButtonsInside(alert);
                if (minimum) ScrollInput(alert, "due alert");
            }
        }
        finally { w.Close(); }
    }
    private static T Visual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T) return (T)root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
            T found = Visual<T>(VisualTreeHelper.GetChild(root, i));
            if (found != null) return found;
        }
        return null;
    }
    private static void ScrollInput(Window dialog, string name)
    {
        List<ScrollViewer> viewers = Controls<ScrollViewer>(dialog);
        Assert(viewers.Count == 1, name + ": scroll viewport missing");
        ScrollViewer scroll = viewers[0];
        scroll.ApplyTemplate(); scroll.UpdateLayout(); Drain();
        Assert(scroll.ScrollableHeight > 0, name + ": no overflow at minimum size");
        ScrollBar bar = scroll.Template.FindName("PART_VerticalScrollBar", scroll) as ScrollBar;
        Assert(bar != null && bar.ActualWidth > 0 && bar.ActualWidth <= 12.5,
            name + ": missing compact scrollbar");
        Border surface = Visual<Border>(bar);
        SolidColorBrush brush = surface == null ? null : surface.Background as SolidColorBrush;
        Assert(brush != null && brush.Color.R < 100 && brush.Color.G < 100 && brush.Color.B < 120,
            name + ": scrollbar is not dark");
        scroll.ScrollToHome(); Drain();
        scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
            { RoutedEvent = Mouse.MouseWheelEvent }); Drain();
        Assert(scroll.VerticalOffset > 0, name + ": wheel did not scroll");
        scroll.ScrollToHome(); Drain();
        Track track = bar.Template.FindName("PART_Track", bar) as Track;
        Assert(track != null && track.Thumb != null, name + ": drag thumb missing");
        track.Thumb.RaiseEvent(new DragDeltaEventArgs(0, 25) { RoutedEvent = Thumb.DragDeltaEvent }); Drain();
        Assert(scroll.VerticalOffset > 0, name + ": thumb did not scroll");
    }
    private static void PanelLayout(string mode, double scale, double width)
    {
        MainWindow w = Open();
        try
        {
            AppConfig data = (AppConfig)Get(w, "_config");
            data.BottomPanelMode = mode; data.ShowNetwork = true; data.ShowWeather = true;
            data.ShowPomodoro = true; data.ShowCountdownTimer = true; data.RdpKeepAwake = true;
            data.BottomPanelFavorites = new List<string> { "reminders", "countdown", "weather", "pomodoro", "route" };
            data.BottomPanelCategories = new List<string> { "weather", "time" };
            ((TextBlock)Get(w, "_weather")).Text = "Длинный прогноз погоды: облачно, сильный ветер, продолжительные осадки";
            Call(w, "UpdateMonitorVisibility");
            w.Width = width * scale; w.Height = 580 * scale;
            ((FrameworkElement)w.Content).LayoutTransform = new ScaleTransform(scale, scale);
            Drain(); w.UpdateLayout();
            Border border = (Border)Get(w, "_monitorBorder");
            FrameworkElement content = (FrameworkElement)w.Content;
            Rect r = border.TransformToAncestor(content).TransformBounds(new Rect(border.RenderSize));
            Assert(r.Bottom <= content.ActualHeight + 0.5 && r.Left >= 0 &&
                r.Right <= content.ActualWidth + 0.5, "Bottom panel outside client");
            WrapPanel strip = (WrapPanel)Get(w, "_bottomCompactItems");
            Assert(strip.ActualHeight <= 40.5, "Adaptive footer wrapped");
            Button mute = (Button)Get(w, "_footerMuteButton");
            Assert(mute != null && mute.IsVisible && mute.IsEnabled, "Mute must remain accessible at all widths");
            Border header = (Border)Get(w, "_headerBorder");
            Rect muteBounds = mute.TransformToAncestor(content).TransformBounds(new Rect(mute.RenderSize));
            Rect topBounds = header.TransformToAncestor(content).TransformBounds(new Rect(header.RenderSize));
            Rect stripBounds = strip.TransformToAncestor(content).TransformBounds(new Rect(strip.RenderSize));
            Button searchToggle = (Button)Get(w, "_panelSearchButton");
            Button moreButton = (Button)Get(w, "_panelMoreButton");
            Rect searchBounds = searchToggle.TransformToAncestor(content).TransformBounds(new Rect(searchToggle.RenderSize));
            Rect moreBounds = moreButton.TransformToAncestor(content).TransformBounds(new Rect(moreButton.RenderSize));
            Assert(muteBounds.Left >= topBounds.Left - 0.5 && muteBounds.Right <= topBounds.Right + 0.5 &&
                muteBounds.Top >= topBounds.Top - 0.5 && muteBounds.Bottom <= topBounds.Bottom + 0.5 &&
                searchBounds.Right <= muteBounds.Left + 0.5 && muteBounds.Right <= moreBounds.Left + 0.5 &&
                muteBounds.Bottom <= stripBounds.Top + 0.5,
                "Mute clipped or overlapping header actions or footer indicators");
            Assert(Math.Abs(stripBounds.Left - r.Left) <= 0.5 &&
                Math.Abs(stripBounds.Right - r.Right) <= 0.5 && border.ActualHeight <= 42.5,
                "Adaptive indicators must use the full available footer without expanding its height");
            List<FrameworkElement> cards = FooterCards(w);
            string expectedKeys = mode == "compact" ? "reminders,timers,weather" :
                mode == "categories" ? "weather,timers,reminders" : "weather,timers,rdp,reminders";
            string actualKeys = String.Join(",", cards.ConvertAll(card => MainWindow.GetBottomOrderKey(card)).ToArray());
            Assert(actualKeys == expectedKeys, "Legacy visibility and order migration mismatch: " + actualKeys + " expected " + expectedKeys);
            Button overflow = Controls<Button>(strip).Find(x => Object.Equals(x.Tag, "AdaptiveFooterOverflow"));
            Assert(overflow != null, "Overflow control missing");
            bool hidden = false;
            foreach (FrameworkElement card in cards) {
                if (!card.IsVisible) { hidden = true; continue; }
                Assert(!hidden, "Visible cards are not an ordered prefix");
                Rect bounds = card.TransformToAncestor(strip).TransformBounds(new Rect(card.RenderSize));
                Assert(bounds.Left >= -0.5 && bounds.Right <= strip.ActualWidth + 0.5 &&
                    bounds.Top >= -0.5 && bounds.Bottom <= strip.ActualHeight + 0.5, "Visible card clipped");
            }
            Assert(overflow.IsVisible == hidden, "Overflow does not match hidden cards");
            w.Width = 1500 * scale; Drain(); w.UpdateLayout();
            List<FrameworkElement> after = FooterCards(w);
            Assert(after.Count == cards.Count, "Resize lost indicators");
            for (int i=0;i<cards.Count;i++) Assert(cards[i] == after[i], "Resize replaced or reordered live indicator");
            Picture(w, "panel-" + mode + "-" + scale.ToString(CultureInfo.InvariantCulture) + "-" + width);
        }
        finally { w.Close(); }
    }
    private static void AntiIdleIndicatorAppearance()
    {
        MainWindow w=Open();
        try
        {
            AppConfig c=(AppConfig)Get(w,"_config");
            c.ShowCountdownTimer=true; c.ShowPomodoro=true; c.RdpKeepAwake=true;
            c.BottomPanelFavorites=new List<string> {"timers","rdp","reminders"};
            Call(w,"UpdateMonitorVisibility"); w.Width=850; Drain(); w.UpdateLayout();
            Button idle=(Button)FooterCards(w).Find(x=>MainWindow.GetBottomOrderKey(x)=="rdp");
            Button timers=(Button)FooterCards(w).Find(x=>MainWindow.GetBottomOrderKey(x)=="timers");
            TextBlock label=(TextBlock)idle.Content, reference=(TextBlock)timers.Content;
            var runs=label.Inlines.OfType<System.Windows.Documents.Run>().ToArray();
            var source=(System.Windows.Documents.Run)Get(w,"_rdpStatusValue");
            Assert(runs.Length==2&&runs[0].Text=="Антипростой: "&&
                Object.Equals(runs[0].Foreground,reference.Foreground)&&runs[0].FontWeight==reference.FontWeight&&
                Object.Equals(runs[1].Foreground,FluentUi.Secondary)&&runs[1].FontWeight==FontWeights.Normal&&
                !Object.Equals(runs[0].Foreground,runs[1].Foreground), "Anti-idle title must use the same primary color and weight as Timers, value secondary");
            foreach(string value in new[]{"локальный","RDP","пауза","недоступен","выключен","проверяем…","локальный"})
            {
                source.Text=value; Drain();w.UpdateLayout();
                Assert(runs[1].Text==value&&label.Text=="Антипростой: "+value&&
                    Convert.ToString(idle.ToolTip)==label.Text,
                    "Status update lost visible value or full tooltip");
            }
            TextBlock overflow=MainWindow.CreateBottomOverflowLabel(idle,"Антипростой");
            Drain(); Assert(overflow.Text==label.Text,"Overflow label lost complete status");
            Border footer=(Border)Get(w,"_footerBorder");
            string output=Environment.GetEnvironmentVariable("APPSHELF_INBOX_CI_IMAGES");
            foreach(int opacity in new[]{100,35})
            {
                Call(w,"ApplyPanelOpacity",(int?)opacity);
                Drain();w.UpdateLayout();
                Assert(footer.Background.Opacity==opacity/100.0&&runs[0].Foreground.Opacity==1&&runs[1].Foreground.Opacity==1&&idle.IsVisible,
                    "Transparent footer dimmed text or hid Anti-idle indicator");
                if(!String.IsNullOrEmpty(output))
                {
                    Directory.CreateDirectory(output);
                    Picture((FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)w.Content),w.Background,output,"inbox-anti-idle-footer-"+opacity);
                }
            }
            c.RdpKeepAwake=false; Call(w,"UpdateMonitorVisibility"); Drain();
            Assert(!FooterCards(w).Any(x=>MainWindow.GetBottomOrderKey(x)=="rdp"),"Disabled anti-idle must stay hidden");
        }
        finally { w.Close(); }
    }
    private static Button ReminderChip(MainWindow window)
    {
        return (Button)FooterCards(window).Find(x => MainWindow.GetBottomOrderKey(x) == "reminders");
    }
    private static ToolTip ReminderTip(Button chip) { return (ToolTip)chip.ToolTip; }
    private static StackPanel TipContents(Button chip) { return (StackPanel)ReminderTip(chip).Content; }
    private static string TipText(Button chip)
    {
        return String.Join("\n", Controls<TextBlock>(TipContents(chip)).ConvertAll(t => t.Text).ToArray());
    }
    private static void ChipPicture(Button chip, string name, double dpi)
    {
        ToolTip tip = ReminderTip(chip);
        tip.PlacementTarget = chip;
        tip.IsOpen = true;
        try
        {
            Drain(); tip.UpdateLayout(); chip.UpdateLayout();
            Assert(tip.IsOpen && tip.ActualWidth > 280 && tip.ActualHeight > 30, "Real WPF tooltip did not lay out");
            double width = Math.Max(chip.ActualWidth, tip.ActualWidth) + 24;
            double height = tip.ActualHeight + chip.ActualHeight + 35;
            RenderTargetBitmap bmp = new RenderTargetBitmap((int)Math.Ceiling(width * dpi / 96),
                (int)Math.Ceiling(height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            DrawingVisual drawing = new DrawingVisual();
            using (DrawingContext c = drawing.RenderOpen())
            {
                c.DrawRectangle(FluentUi.Background, null, new Rect(0, 0, width, height));
                c.DrawRectangle(new VisualBrush(tip), null, new Rect(12, 12, tip.ActualWidth, tip.ActualHeight));
                c.DrawRectangle(new VisualBrush(chip), null,
                    new Rect(12, tip.ActualHeight + 22, chip.ActualWidth, chip.ActualHeight));
            }
            bmp.Render(drawing);
            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            string root = Environment.GetEnvironmentVariable("APPSHELF_REMINDER_CHIP_ARTIFACTS");
            if (String.IsNullOrEmpty(root)) root = Artifacts;
            Directory.CreateDirectory(root);
            using (FileStream file = File.Create(Path.Combine(root, name + ".png"))) encoder.Save(file);
        }
        finally { tip.IsOpen = false; Drain(); }
    }

    private static void ReminderChipToday(string language)
    {
        DateTime previousClock = Now;
        Now = new DateTime(2027, 1, 15, 12, 0, 0);
        MainWindow w = Open(language);
        try
        {
            bool ru = language == UiLanguage.Russian;
            string prefix = ru ? "Дел: " : "Tasks: ";
            string todayWord = ru ? "Сегодня" : "Today";
            string emptyWord = ru ? "Нет дел на сегодня" : "No tasks today";
            string title = ru
                ? "Синтетическое дело: проверить длинное название и убедиться, что вся последняя строка остаётся видна после переноса"
                : "Synthetic task: check that a very long reminder title wraps and the entire final line remains visible";
            AppConfig config = (AppConfig)Get(w, "_config");
            config.BottomPanelMode = "compact";
            config.BottomPanelFavorites = new List<string> { "reminders", "timers" };
            Call(w, "ApplyBottomPanelMode");
            w.Width = 510 * 1.5; w.Height = 520 * 1.5;
            ((FrameworkElement)w.Content).LayoutTransform = new ScaleTransform(1.5, 1.5);
            Drain(); w.UpdateLayout();
            Button chip = ReminderChip(w);
            TextBlock label = (TextBlock)chip.Content;
            StackPanel tip = TipContents(chip);
            Assert(label.Text == prefix + "0" && TipText(chip) == todayWord + "\n" + emptyWord &&
                tip.Children.Count == 2, "Empty chip or tooltip has blank blocks or a misleading percentage");
            if (ru) ChipPicture(chip, "reminder-indicator-empty", 96);

            var records = Live(w);
            records.HistoryStartedLocal = ReminderStore.ToValue(Now.Date.AddDays(-2));
            for (int i = 0; i < 4; i++)
            {
                var done = Item("done-" + i, false, "once", Now.Date.AddHours(8).AddMinutes(i));
                done.TaskCompleted = true;
                records.Reminders.Add(done);
            }
            var skipped = Item("skipped", false, "once", Now.AddMinutes(20));
            skipped.TaskCompleted = false; skipped.TaskSkipped = true; skipped.SkipReason = "manual";
            records.Reminders.Add(skipped);
            var disabled = ReminderStore.WithReminderEnabled(Item("disabled", true, "once", Now.AddMinutes(10)), false);
            records.Reminders.Add(disabled);
            var earlier = Item("earlier-today", true, "once", Now.Date.AddHours(9));
            records.Reminders.Add(earlier);
            var first = Item("first", true, "once", Now.Date.AddHours(14).AddMinutes(30));
            first.Title = title; records.Reminders.Add(first);
            for (int i = 0; i < 3; i++) records.Reminders.Add(Item("later-" + i, true, "once", Now.Date.AddHours(17 + i)));
            records.Reminders.Add(Item("projected", true, "daily", Now.Date.AddHours(21)));
            records.Reminders.Add(Item("previous", true, "once", Now.Date.AddDays(-1).AddHours(12)));
            var rolled = Item("rolled", false, "once", Now.Date.AddDays(-2).AddHours(12));
            rolled.TaskCompleted = false; rolled.TaskSkipped = true; rolled.SkipReason = "dayEnded";
            records.Reminders.Add(rolled);
            var oldSkip = Item("old-skip", false, "once", Now.Date.AddDays(-1).AddHours(12));
            oldSkip.TaskCompleted = false; oldSkip.TaskSkipped = true; oldSkip.SkipReason = "manual";
            records.Reminders.Add(oldSkip);
            var tomorrow = Item("tomorrow", true, "once", Now.Date.AddDays(1).AddHours(6));
            records.Reminders.Add(tomorrow);
            ReminderStore.Save(records);
            Call(w, "RefreshReminderViewsAfterMutation"); Drain(); w.UpdateLayout();

            string content = TipText(chip);
            Assert(label.Text == prefix + "8" && label.TextTrimming == TextTrimming.None &&
                label.TextWrapping == TextWrapping.NoWrap && chip.IsVisible && label.ActualWidth > 30 &&
                chip.ActualWidth < 140 && label.ActualHeight <= 22,
                "Task count clipped, lost carry-over or included skipped / disabled rows");
            Assert(!content.Contains(ru ? "Выполнено" : "Completed") && !content.Contains("%") &&
                content.Contains("14:30 · " + title) && content.Contains(ru ? "Просрочено: 3" : "Overdue: 3") &&
                !content.Contains(earlier.Title) && !content.Contains(tomorrow.Title), "Wrong denominator, next or overdue");
            Assert(!tip.Children.OfType<Grid>().Any(),"Progress bar still visible");
            var upcoming = Controls<TextBlock>(tip).Find(t => t.Text.Contains(title));
            upcoming.Measure(new Size(tip.Width, Double.PositiveInfinity));
            Assert(upcoming.TextWrapping == TextWrapping.Wrap && upcoming.TextTrimming == TextTrimming.None &&
                upcoming.DesiredSize.Height > upcoming.FontSize * 2, "Long next title was trimmed or did not wrap");
            Assert(chip.Focusable && chip.IsTabStop && ToolTipService.GetShowsToolTipOnKeyboardFocus(chip) == true &&
                System.Windows.Automation.AutomationProperties.GetName(chip) == prefix + "8" &&
                System.Windows.Automation.AutomationProperties.GetHelpText(chip).Contains(title),
                "Screen reader or keyboard focus does not expose the same summary");
            if (!ru)
            {
                // Test normal-light styling too, without mutating Windows theme.
                Brush prior = w.Background; w.Background = Brushes.White;
                config.BottomPanelFavorites.Remove("reminders"); Call(w, "ApplyBottomPanelMode");
                config.BottomPanelFavorites.Insert(0, "reminders"); Call(w, "ApplyBottomPanelMode");
                Drain(); w.UpdateLayout();
                chip = ReminderChip(w);
                Assert(SystemParameters.HighContrast || ((SolidColorBrush)ReminderTip(chip).Background).Color.R >= 240,
                    "Tooltip is not readable over a light owner theme");
                w.Background = prior;
            }
            ChipPicture(chip, ru ? "reminder-indicator-ru" : "reminder-indicator-en", 144);

            Click(chip);
            Window reminderWindow = (Window)Get(w, "_remindersWindow");
            Assert(reminderWindow != null && reminderWindow.IsVisible, "Footer button does not open Reminders");
            if (PlanControl<CheckBox>(reminderWindow, "check", title) == null)
                Click(Button(reminderWindow, todayWord));
            CheckBox complete = PlanControl<CheckBox>(reminderWindow, "check", title);
            Assert(complete != null, "Today view omitted the next reminder");
            Mark(complete);
            Assert(((TextBlock)chip.Content).Text == prefix + "7" && !TipText(chip).Contains("%") &&
                TipText(chip).Contains("17:00") && !TipText(chip).Contains(title),
                "A live completion did not update the open summary and next title");
            reminderWindow.Close(); Drain();
            Now = Now.Date.AddHours(23).AddMinutes(50);
            Call(w, "UpdateReminderChipIfNeeded", Now); Drain();
            Assert(((TextBlock)chip.Content).Text == prefix + "7" && !TipText(chip).Contains("17:00") &&
                !TipText(chip).Contains(tomorrow.Title), "No next time should remain after the last future slot");
        }
        finally { w.Close(); Now = previousClock; }
    }

    private static void ReminderChipDayBoundary()
    {
        DateTime previousClock = Now;
        Now = new DateTime(2027, 1, 15, 23, 58, 0);
        MainWindow w = Open();
        try
        {
            ReminderDocument doc = Live(w);
            doc.HistoryStartedLocal = ReminderStore.ToValue(Now.Date);
            var carried = Item("carried", true, "once", Now.Date.AddHours(20));
            var next = Item("next-date", true, "once", Now.Date.AddDays(1).AddHours(9));
            doc.Reminders.AddRange(new[] { carried, next });
            ReminderStore.Save(doc);
            Call(w, "RefreshReminderViewsAfterMutation"); Drain();
            Button chip = ReminderChip(w);
            Assert(((TextBlock)chip.Content).Text == "Дел: 1" && !TipText(chip).Contains(next.Title),
                "Tomorrow leaked before day rollover");
            Now = Now.Date.AddDays(1);
            Call(w, "ProcessReminderTick"); Drain();
            Assert(((TextBlock)chip.Content).Text == "Дел: 2" && TipText(chip).Contains("09:00 · " + next.Title) &&
                TipText(chip).Contains("Просрочено: 1") && !TipText(chip).Contains(carried.Title),
                "Normal reminder tick did not rebuild footer after day change");
        }
        finally { w.Close(); Now = previousClock; }
    }

    private static void TaskbarOverdueBadgeLifecycle()
    {
        DateTime previousClock = Now;
        Now = new DateTime(2027, 1, 16, 12, 0, 0);
        MainWindow w = Open();
        try
        {
            Assert(w.TaskbarItemInfo == null || w.TaskbarItemInfo.Overlay == null, "Empty plan has badge");
            Call(w, "SetNotificationsMuted", true);
            Assert(w.TaskbarItemInfo == null || w.TaskbarItemInfo.Overlay == null, "Mute alone sets badge");

            // Explicitly configure the chip as in the existing Today indicator
            // test; the default adaptive panel need not show this indicator.
            var initialConfig = (AppConfig)Get(w, "_config");
            initialConfig.BottomPanelMode = "compact";
            initialConfig.BottomPanelFavorites = new List<string> { "reminders", "timers" };
            Call(w, "ApplyBottomPanelMode"); Drain(); w.UpdateLayout();
            Assert(ReminderChip(w) != null, "Fixture footer did not expose reminder chip");
            var doc = Live(w);
            doc.HistoryStartedLocal = ReminderStore.ToValue(Now.Date);
            var carry = Item("badge-carry", false, "once", Now.Date.AddDays(-1).AddHours(18));
            carry.ExplicitlyActive = true; carry.TaskCompleted = false;
            var due = Item("badge-today", false, "once", Now.AddMinutes(-10));
            due.ExplicitlyActive = true; due.PendingAlert = true; due.TaskCompleted = false;
            var skipped = Item("badge-skipped", false, "once", Now.AddHours(-2));
            skipped.TaskSkipped = true; skipped.SkipReason = "manual";
            var disabled = ReminderStore.WithReminderEnabled(Item("badge-off", true, "once", Now.AddMinutes(-5)), false);
            doc.Reminders.AddRange(new[] { carry, due, skipped, disabled });
            ReminderStore.Save(doc);
            Call(w, "RefreshReminderViewsAfterMutation"); Drain();
            Assert(w.TaskbarItemInfo != null && w.TaskbarItemInfo.Overlay != null, "Open overdue plan has no badge");
            var badge = w.TaskbarItemInfo.Overlay;
            Assert(TipText(ReminderChip(w)).Contains("Просрочено: 2"), "Wrong initial open-overdue count");

            Assert((bool)Call(w, "SnoozeReminderOccurrences", new List<string> { due.Id }, 15), "Snooze failed");
            Assert(Object.ReferenceEquals(badge, w.TaskbarItemInfo.Overlay) &&
                TipText(ReminderChip(w)).Contains("Просрочено: 1"), "Snoozing one erased the other debt");
            var carrySlot = MainWindow.BuildReminderPlan(Live(w), Now.Date, null, Now).Overdue.Find(x => x.Expected.Id == carry.Id);
            Assert(carrySlot != null && (bool)Call(w, "ApplyReminderTaskActionsCore", new[] { carrySlot.Expected },
                "complete", DateTime.MinValue, true, carrySlot, false), "Completion of carry failed");
            Assert(w.TaskbarItemInfo.Overlay == null, "Badge did not clear with no overdue work");
            Call(w, "SetNotificationsMuted", false);
            Assert(w.TaskbarItemInfo.Overlay == null, "Unmute changed empty badge");
            Call(w, "SetNotificationsMuted", true);
            Assert(w.TaskbarItemInfo.Overlay == null, "Mute changed empty badge");

            // Hide the chip using the ordinary panel setting, then exercise the
            // same tick path without opening the reminders window.
            var config = (AppConfig)Get(w, "_config");
            config.BottomPanelMode = "compact";
            config.BottomPanelFavorites = new List<string> { "timers" };
            Call(w, "ApplyBottomPanelMode"); Drain(); w.UpdateLayout();
            Assert(ReminderChip(w) == null, "Fixture did not hide footer chip");
            Assert(Get(w, "_remindersWindow") == null, "Today must remain closed");
            Now = Now.AddMinutes(16);
            Call(w, "ProcessReminderTick"); Drain();
            Assert(Object.ReferenceEquals(badge, w.TaskbarItemInfo.Overlay), "A due snooze did not restore the badge");
            Call(w, "SetNotificationsMuted", false);
            Assert(Object.ReferenceEquals(badge, w.TaskbarItemInfo.Overlay), "Unmute hid an overdue badge");
        }
        finally { w.Close(); Now = previousClock; }
    }

    private sealed class IndicatorCloud : IReminderSyncObjectStore
    {
        private readonly Dictionary<string, string> files = new Dictionary<string, string>(StringComparer.Ordinal);
        public IList<string> ListNames() { return new List<string>(files.Keys); }
        public string Read(string name) { return files[name]; }
        public void CreateIfAbsent(string name, string content)
        {
            string previous;
            if (files.TryGetValue(name, out previous))
                Assert(previous == content, "Immutable fake object changed");
            else files.Add(name, content);
        }
    }

    private static void ReminderChipReloadAfterSync()
    {
        DateTime previousClock = Now;
        Now = new DateTime(2027, 1, 16, 8, 0, 0);
        string folder = Path.Combine(Artifacts, "reminder-indicator-fake-sync");
        Directory.CreateDirectory(folder);
        IReminderStore previous = ReminderStore.SelectBackend(SqliteProfileReminderStore.ForStartup(folder));
        MainWindow w = null;
        try
        {
            // Let the real window load/activate SQLite. Open's usual JSON
            // seeding helper saves before loading and is not a valid SQLite entry point.
            ConfigStore.Save(new AppConfig {
                InterfaceLanguage = UiLanguage.Russian, ShowWeather = false,
                BottomPanelMode = "compact", BottomPanelFavorites = new List<string> { "reminders" }
            });
            w = Open(seed: false);
            Assert((bool)Get(w, "_remindersCanSave"), "Synthetic SQLite profile did not activate");
            Button chip = ReminderChip(w);
            var fake = new IndicatorCloud();
            var client = ReminderStore.WithSyncWriter(store => new ReminderSyncClient(store, fake));
            client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder, "before-sync.sqlite")));
            var incoming = Item("fixture-phone-task", true, "once", Now.AddHours(2));
            var change = new ReminderSyncEnvelope {
                Collection = "reminders", RecordId = incoming.Id, DeviceId = "fixture-phone",
                Counter = 3, SchemaVersion = 1, Payload = ReminderSyncSeries.Project(incoming).Encode()
            };
            fake.CreateIfAbsent(change.ObjectName(), change.Encode());
            Assert(client.Synchronize().Applied == 1 && ((TextBlock)chip.Content).Text == "Дел: 0",
                "Expected a real inbound sync to SQLite before updating the view");
            Call(w, "ReloadRemindersAfterCloudSync"); Drain(); w.UpdateLayout();
            Assert(((TextBlock)chip.Content).Text == "Дел: 1" && TipText(chip).Contains("10:00 · " + incoming.Title) &&
                !TipText(chip).Contains("Выполнено") && !TipText(chip).Contains("%"),
                "Cloud reload and footer did not observe the same persisted revision");
        }
        finally
        {
            if (w != null) w.Close();
            ReminderStore.SelectBackend(previous);
            Now = previousClock;
        }
    }
    private sealed class FloatingMedia : IMusicManager, IMusicSession, IDisposable
    {
        internal int Watches, Sends, Opens;
        private Action playback;
        public IDisposable Watch(Action changed) { Watches++; return this; }
        public IMusicSession Current() { return this; }
        public IDisposable Watch(Action changed, Action track) { Watches++; playback = changed; return this; }
        public MusicPlayback Playback() { return new MusicPlayback { Playing = Sends == 0, PlayPause = true }; }
        public System.Threading.Tasks.Task<MusicTrack> TrackAsync(System.Threading.CancellationToken token)
        { return System.Threading.Tasks.Task.FromResult(new MusicTrack { Title = "Synthetic ambient" }); }
        public System.Threading.Tasks.Task<bool> SendAsync(MusicCommand command, MusicPlayback state, System.Threading.CancellationToken token)
        { Sends++; if (playback != null) playback(); return System.Threading.Tasks.Task.FromResult(true); }
        public void Dispose() { playback = null; }
    }

    private static T Floater<T>(DependencyObject root, string tag) where T : FrameworkElement
    {
        var child = Controls<T>(root).Find(x => Object.Equals(x.Tag, tag));
        Assert(child != null, "Missing floater element " + tag);
        return child;
    }

    private static void FloatingCapture(Window window, string name)
    {
        string path = Environment.GetEnvironmentVariable("APPSHELF_FLOATING_CI_IMAGES");
        if (String.IsNullOrEmpty(path)) return;
        Directory.CreateDirectory(path);
        var view = (FrameworkElement)window.Content;
        Picture(view, window.Background, path, name);
    }

    private static void VerifyFloatingSolid(Window window, bool light, string evidence)
    {
        var brush = window.Background as SolidColorBrush;
        var frame = window.Content as Border;
        Color expected = SystemParameters.HighContrast ? SystemColors.WindowColor :
            light ? Color.FromRgb(242, 246, 252) : Color.FromRgb(21, 35, 55);
        Assert(brush != null && brush.Color == expected && brush.Opacity == 1 &&
            frame != null && Object.ReferenceEquals(frame.Background, brush) && frame.Effect == null,
            "The ordinary floating background was not opaque or used the wrong theme");
        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(window);
        Assert(frame != null && frame.CornerRadius.TopLeft == 0 && frame.CornerRadius.TopRight == 0 &&
            frame.CornerRadius.BottomLeft == 0 && frame.CornerRadius.BottomRight == 0 &&
            (chrome == null || chrome.CornerRadius.TopLeft == 0) &&
            frame.BorderThickness == new Thickness(1) && window.WindowStyle == WindowStyle.None &&
            !window.AllowsTransparency,
            "The compact/mini window is not an ordinary rectangular opaque window");
        Assert(typeof(MainWindow.FloatingShelfView).GetMethod("EditFloatingMaterial", Private) == null,
            "The obsolete floating material dialog can still open");
        FloatingCapture(window, evidence);
    }

    private static void FloatingViews()
    {
        var primary = new System.Drawing.Rectangle(0, 0, 1920, 1040);
        var neighbor = new System.Drawing.Rectangle(-1600, -60, 1600, 960);
        var restored = MainWindow.FloatingShelfView.Placement(neighbor, 1.4, -0.1, 280, 350, 1.5);
        Assert(neighbor.Contains(restored) && restored.Width == 420 && restored.Height == 525 &&
            restored.Right == 0 && restored.Top == -60, "150% secondary negative-origin restore clipped");
        var fallback = MainWindow.FloatingShelfView.Placement(primary, Double.NaN, Double.NaN, 280, 350, 1.25);
        Assert(primary.Contains(fallback) && fallback.Width == 350 && fallback.Height == 438, "125% primary fallback failed");
        string old = ConfigStore.DirectoryPath;
        DateTime previous = Now;
        MainWindow w = null;
        Now = DateTime.Today.AddHours(8);
        try
        {
            ConfigStore.UseDataDirectory(Path.Combine(Artifacts, "isolated-floating-views"));
            var a = MainWindow.FloatingShelfView.Preferences.Default();
            a.Theme = "dark";
            MainWindow.FloatingShelfView.WritePreferences(a, false);
            var b = MainWindow.FloatingShelfView.Preferences.Default();
            b.Theme = "dark";
            MainWindow.FloatingShelfView.WritePreferences(b, true);
            w = Open(keepTray: true);
            var doc = Live(w);
            string[] titles = { "Проверить тестовый отчёт", "Ответить на письмо", "Заказать фильтр", "Проверить список" };
            string[] ids = { "floating-one", "floating-two", "floating-three", "floating-four" };
            for (int i = 0; i < ids.Length; i++)
            {
                var item = Item(ids[i], true, "once", Now.AddHours(2 + i));
                item.Title = titles[i];
                doc.Reminders.Add(item);
            }
            var weather = (AppConfig)Get(w, "_config");
            weather.ShowWeather = true;
            weather.WeatherCity = "Тестовый город";
            var snapshot = new WeatherSnapshot { City = weather.WeatherCity, Temperature = -8 };
            typeof(MainWindow).GetField("_lastWeather", Private).SetValue(w, snapshot);
            typeof(MainWindow).GetField("_lastWeatherCity", Private).SetValue(w, weather.WeatherCity);
            var provider = typeof(MainWindow).GetMethod("WeatherProviderKey", BindingFlags.Static | BindingFlags.NonPublic);
            typeof(MainWindow).GetField("_lastWeatherProvider", Private).SetValue(w, provider.Invoke(null, new object[] { weather.WeatherProvider }));
            var views = MenuItemByName(FloatingMenu, UiLanguage.T("Вид", "View"));
            var miniItem = MenuItemByName(views, UiLanguage.T("Мини-режим", "Mini mode"));
            var compactItem = MenuItemByName(views, UiLanguage.T("Компактный режим", "Compact mode"));
            var mainItem = MenuItemByName(views, UiLanguage.T("Основной режим", "Main mode"));
            miniItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Drain();
            var mini = (MainWindow.FloatingShelfView)Get(w, "_miniShelf");
            var desk = (MainWindow.FloatingShelfView)Get(w, "_desktopShelf");
            Assert(!w.IsVisible && mini != null && mini.IsVisible && desk == null &&
                !mini.ShowInTaskbar && !mini.Topmost && mini.Owner == null &&
                miniItem.IsChecked && !compactItem.IsChecked && !mainItem.IsChecked &&
                mini.Title == UiLanguage.T("Мини-режим", "Mini mode"),
                "Mini mode must be exclusive, unchecked alternatives must be clear and default pin unchanged");
            var row = Floater<WrapPanel>(mini, "MiniIndicators");
            var quick = Floater<WrapPanel>(mini, "FloatingLaunchers");
            Assert(row.IsVisible && quick.IsVisible, "Default two mini rows missing");
            Assert(Controls<TextBlock>(row).Exists(x => x.Text.Contains("8") && (string)x.ToolTip == "Тестовый город · " + x.Text),
                "The shell did not show the existing cached weather without another fetch");
            double two = mini.ActualHeight;
            FloatingCapture(mini, "floating-mini-two");
            var pf = typeof(MainWindow.FloatingShelfView).GetField("prefs", Private);
            var p = (MainWindow.FloatingShelfView.Preferences)pf.GetValue(mini);
            var redraw = typeof(MainWindow.FloatingShelfView).GetMethod("Changed", Private);
            p.Hidden.Add("launch"); redraw.Invoke(mini, null); Drain();
            Assert(mini.ActualHeight < two, "Empty launch row still consumes space");
            double one = mini.ActualHeight;
            FloatingCapture(mini, "floating-mini-one");
            p.Hidden.AddRange(new[] { "clock", "weather", "today", "timer", "music" });
            redraw.Invoke(mini, null); Drain();
            Assert(!Floater<WrapPanel>(mini, "MiniIndicators").IsVisible && mini.ActualHeight <= one,
                "Empty indicator row still visible");
            FloatingCapture(mini, "floating-mini-zero");
            Click(Floater<Button>(mini, "FloatingPin"));
            Assert(mini.Topmost && MainWindow.FloatingShelfView.ReadPreferences(true).Pin == false,
                "Pin is not independent or opt-in");
            MainWindow.FloatingShelfView.Shift(p.Order, "weather", -1);
            redraw.Invoke(mini, null); Drain();
            mini.Close(); Drain();
            miniItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Drain();
            mini = (MainWindow.FloatingShelfView)Get(w, "_miniShelf");
            Assert(mini != null && mini.IsVisible && mini.Topmost &&
                MainWindow.FloatingShelfView.ReadPreferences(false).Order[0] == "weather",
                "Local pin/order did not survive reopening");
            var miniOptions = (MainWindow.FloatingShelfView.Preferences)pf.GetValue(mini);
            miniOptions.Hidden.Clear(); redraw.Invoke(mini, null); Drain();
            VerifyFloatingSolid(mini, false, "floating-mini-dark");
            miniOptions.Theme = "light"; redraw.Invoke(mini, null); Drain();
            VerifyFloatingSolid(mini, true, "floating-mini-light");
            Assert(MainWindow.FloatingShelfView.ReadPreferences(true).Theme == "dark",
                "Changing the mini theme changed the separate compact theme");
            miniOptions.Theme = "dark"; redraw.Invoke(mini, null); Drain();

            compactItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Drain();
            mini = (MainWindow.FloatingShelfView)Get(w, "_miniShelf");
            desk = (MainWindow.FloatingShelfView)Get(w, "_desktopShelf");
            Assert(!w.IsVisible && mini == null && desk != null && desk.IsVisible &&
                compactItem.IsChecked && !miniItem.IsChecked && !mainItem.IsChecked &&
                !desk.ShowInTaskbar && !desk.Topmost && desk.Owner == null &&
                desk.Title == UiLanguage.T("Компактный режим", "Compact mode"),
                "Compact mode must be exclusive and keep its own ordinary window settings");

            var scroll = Floater<ScrollViewer>(desk, "FloatingTodayScroll");
            double initial = scroll.ViewportHeight;
            desk.Height += 180; Drain();
            Assert(scroll.ViewportHeight > initial + 100, "Spare height did not go to Today's list");
            var check = Controls<CheckBox>(scroll)[0];
            check.ApplyTemplate();
            var ring = (Border)check.Template.FindName("Ring", check);
            Assert(ring != null && ring.Width == 14 && check.ActualWidth >= 26 && check.ActualHeight >= 24,
                "Floating reminder ring or hit area is not compact and accessible");
            Mark(check);
            Assert(Live(w).Reminders.Find(x => x.Id == "floating-one").TaskCompleted == true &&
                Controls<CheckBox>(scroll).Count == 3, "Desktop checkbox did not use shared reminder state");
            var dp = (MainWindow.FloatingShelfView.Preferences)pf.GetValue(desk);
            Assert(!Floater<Border>(desk, "FloatingBlock:timer").IsVisible &&
                !Floater<Border>(desk, "FloatingBlock:music").IsVisible, "Inactive blocks were not hidden");
            dp.HideInactiveTimer = false; redraw.Invoke(desk, null); Drain();
            var timer = Floater<Button>(desk, "FloatingTimerToggle");
            Click(timer);
            Assert((bool)Get(w, "_pomodoroRunning"), "Desktop timer button did not start the main controller");
            Click(timer);
            Assert((bool)Get(w, "_pomodoroPaused"), "Desktop timer button did not pause the main controller");
            var session = new FloatingMedia();
            w.MusicManagerFactory = delegate { session.Opens++; return System.Threading.Tasks.Task.FromResult<IMusicManager>(session); };
            var config = (AppConfig)Get(w, "_config");
            config.MusicEnabled = true; Call(w, "ApplyMusicModule"); Drain();
            Click(Floater<Button>(desk, "FloatingMusic:PlayPause"));
            Assert(session.Sends == 1 && session.Opens == 1 && session.Watches == 2, "Music started another controller or did not share commands");

            desk.Height = 350; desk.Width = 280; Drain();
            VerifyFloatingSolid(desk, false, "floating-desktop-dark");
            dp.Theme = "light"; redraw.Invoke(desk, null); Drain();
            VerifyFloatingSolid(desk, true, "floating-desktop-light");
            desk.Close(); Drain();
            Assert(MainWindow.FloatingShelfView.ReadPreferences(true).Theme == "light" &&
                MainWindow.FloatingShelfView.ReadPreferences(false).Theme == "dark",
                "Independent solid themes did not persist");
        }
        finally
        {
            if (w != null) w.Close();
            Drain();
            ConfigStore.UseDataDirectory(old); Now = previous;
        }
    }

    private static bool TemplateUsesKeyboardFocus(ControlTemplate template)
    {
        if (template == null) return false;
        foreach (TriggerBase triggerBase in template.Triggers)
        {
            var trigger = triggerBase as Trigger;
            if (trigger != null && (trigger.Property == UIElement.IsKeyboardFocusedProperty ||
                trigger.Property == UIElement.IsKeyboardFocusWithinProperty)) return true;
            var multi = triggerBase as MultiTrigger;
            if (multi != null)
                foreach (System.Windows.Condition condition in multi.Conditions)
                    if (condition.Property == UIElement.IsKeyboardFocusedProperty ||
                        condition.Property == UIElement.IsKeyboardFocusWithinProperty) return true;
        }
        return false;
    }

    private static bool TemplateHasOverlay(ControlTemplate template, string stateName,
        DependencyProperty property, object value)
    {
        if (template == null) return false;
        foreach (TriggerBase triggerBase in template.Triggers)
        {
            bool matched = false, enabled = false;
            SetterBaseCollection setters = null;
            var trigger = triggerBase as Trigger;
            if (trigger != null && trigger.Property == property && Equals(trigger.Value, value))
            {
                matched = true; enabled = true; setters = trigger.Setters;
            }
            var multi = triggerBase as MultiTrigger;
            if (multi != null)
            {
                bool hasState = false, hasEnabled = false;
                foreach (System.Windows.Condition condition in multi.Conditions)
                {
                    if (condition.Property == property && Equals(condition.Value, value)) hasState = true;
                    if (condition.Property == UIElement.IsEnabledProperty && Equals(condition.Value, true)) hasEnabled = true;
                }
                if (hasState) { matched = true; enabled = hasEnabled; setters = multi.Setters; }
            }
            if (!matched || !enabled || setters == null) continue;
            foreach (SetterBase setterBase in setters)
            {
                var setter = setterBase as Setter;
                if (setter != null && setter.Property == Border.BackgroundProperty &&
                    Object.Equals(setter.TargetName, stateName) && setter.Value is Brush)
                {
                    var solid = setter.Value as SolidColorBrush;
                    if (solid == null || solid.Color.A < 255) return true;
                }
            }
        }
        return false;
    }

    private static bool TemplateHasMouseOverOverlay(ControlTemplate template, string stateName)
    {
        return TemplateHasOverlay(template, stateName, UIElement.IsMouseOverProperty, true);
    }

    private static bool TemplateHasPressedOverlay(ControlTemplate template, string stateName)
    {
        return TemplateHasOverlay(template, stateName, ButtonBase.IsPressedProperty, true);
    }


    private static double InteractionLuminance(Color c)
    {
        Func<byte,double> linear = n => { double v = n / 255.0; return v <= 0.04045 ? v / 12.92 :
            Math.Pow((v + 0.055) / 1.055, 2.4); };
        return .2126 * linear(c.R) + .7152 * linear(c.G) + .0722 * linear(c.B);
    }

    private static Color InteractionBlend(Color background, Color overlay)
    {
        double a = overlay.A / 255.0;
        return Color.FromRgb((byte)Math.Round(a * overlay.R + (1 - a) * background.R),
            (byte)Math.Round(a * overlay.G + (1 - a) * background.G),
            (byte)Math.Round(a * overlay.B + (1 - a) * background.B));
    }

    private static double InteractionContrast(Color foreground, Color background)
    {
        double f = InteractionLuminance(foreground), b = InteractionLuminance(background);
        return (Math.Max(f,b)+.05) / (Math.Min(f,b)+.05);
    }

    private static void CheckInteractionLayers(Control control, string name, string message)
    {
        GetTemplateIfNeeded(control);
        Assert(control.FocusVisualStyle != null && control.Focusable &&
            TemplateHasMouseOverOverlay(control.Template, name) &&
            TemplateHasPressedOverlay(control.Template, name) &&
            !TemplateUsesKeyboardFocus(control.Template), message);
    }

    private static void GetTemplateIfNeeded(Control control)
    {
        Assert(control != null, "Interaction control is missing");
        control.ApplyTemplate();
    }

    private static void InteractionStates()
    {
        string old = ConfigStore.DirectoryPath;
        DateTime previous = Now;
        Now = DateTime.Today.AddHours(10).AddMinutes(30);
        MainWindow w = null;
        try
        {
            ConfigStore.UseDataDirectory(Path.Combine(Artifacts, "ordinary-interaction-states"));
            var miniPrefs = MainWindow.FloatingShelfView.Preferences.Default();
            miniPrefs.Theme = "dark";
            MainWindow.FloatingShelfView.WritePreferences(miniPrefs, false);
            var desktopPrefs = MainWindow.FloatingShelfView.Preferences.Default();
            desktopPrefs.Theme = "dark";
            MainWindow.FloatingShelfView.WritePreferences(desktopPrefs, true);
            w = Open(keepTray: true);
            var document = Live(w);
            for (int i = 0; i < 3; i++)
            {
                var item = Item("ordinary-interaction-" + i, true, "once", Now.AddMinutes(7 + 23 * i));
                item.Title = "Тестовое напоминание " + i;
                document.Reminders.Add(item);
            }
            ReminderStore.Save(document);
            Button add = Controls<Button>(w).Find(x => x.Name == "AddItemButton");
            CheckInteractionLayers(add, "StateLayer", "The main Add button does not preserve its shape and palette on hover/press/focus");
            var chrome = add.Template.FindName("Chrome", add) as Border;
            var states = add.Template.FindName("StateLayer", add) as Border;
            Assert(chrome != null && states != null && states.CornerRadius.TopLeft > 0 &&
                !states.IsHitTestVisible && Object.ReferenceEquals(chrome.Background, add.Background) &&
                add.ToolTip != null, "Add must keep the bound background and tooltip through the interaction overlay");
            var fg = ((SolidColorBrush)add.Foreground).Color;
            var background = ((SolidColorBrush)add.Background).Color;
            var hover = ((SolidColorBrush)FluentUi.HoverLayer).Color;
            var press = ((SolidColorBrush)FluentUi.PressedLayer).Color;
            double over = InteractionContrast(fg, InteractionBlend(background, hover));
            double down = InteractionContrast(fg, InteractionBlend(background, press));
            Assert(over >= 4.5 && down >= 4.5 && InteractionBlend(background, hover) != InteractionBlend(background, press),
                "Add foreground loses contrast or two distinct states use the same color");
            Console.WriteLine("ADD INTERACTION contrast hover={0:0.00} pressed={1:0.00}", over, down);
            var floatingTip = new ToolTip { Content = "Synthetic tip", PlacementTarget = add };
            floatingTip.IsOpen = true;
            Drain();
            add.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseLeaveEvent });
            Drain();
            Assert(!floatingTip.IsOpen, "An ordinary tooltip stayed open after leaving the control");

            var factory = typeof(MainWindow).GetMethod("ReminderNavigationTab", BindingFlags.Static | BindingFlags.NonPublic);
            var tab = factory.Invoke(null, new object[] { "Тестовая вкладка", false, null }) as Button;
            CheckInteractionLayers(tab, "TabState", "Reminder navigation lost its selection-safe states");
            var menuStyle = Application.Current.TryFindResource(typeof(ContextMenu)) as Style;
            Assert(menuStyle != null, "Context menu theme is missing");

            Call(w, "TryShowDesktopShelf", false); Drain();
            var desktop = (Window)Get(w, "_desktopShelf");
            Assert(desktop != null && desktop.IsVisible, "Compact mode did not open");
            var scroll = Floater<ScrollViewer>(desktop, "FloatingTodayScroll");
            var checks = Controls<CheckBox>(scroll);
            Assert(checks.Count == 3, "Synthetic desktop reminder rows missing");
            var row = Controls<Border>(scroll).Find(b => Object.Equals(b.Tag, "FloatingTaskRow"));
            Assert(row != null && row.IsAncestorOf(checks[0]) && row.Background != null &&
                row.Style != null && row.Style.Triggers.Count != 0,
                "Hover is not a whole reminder row");
            CheckInteractionLayers(checks[0], "Ring", "Desktop ring lost hover, press or keyboard focus");
            var floatingTitle=Controls<Button>(row).Single(x=>x.Content is TextBlock);
            var floatingHint=((ToolTip)floatingTitle.ToolTip).Content as TextBlock;
            Assert(floatingHint!=null && floatingHint.Text.Contains(((TextBlock)floatingTitle.Content).Text) &&
                floatingHint.TextWrapping==TextWrapping.Wrap && floatingHint.MaxWidth<=300,
                "Compact view does not preserve a bounded full task tooltip");
            var floatingMore=Controls<Button>(row).Single(x=>AutomationProperties.GetAutomationId(x)=="floating-reminder-more");
            WidgetMouse((Grid)row.Child, UIElement.MouseEnterEvent);
            Click(floatingMore); Drain();
            Assert(floatingMore.ContextMenu.IsOpen &&
                Controls<MenuItem>(floatingMore.ContextMenu).Any(x=>AutomationProperties.GetAutomationId(x)=="plan-complete"),
                "Compact view lacks the shared occurrence action popup");
            AssertInboxMenuIcon(floatingMore.ContextMenu);
            string compactEvidence=Environment.GetEnvironmentVariable("APPSHELF_WIDGET_CI_IMAGES");
            if(!String.IsNullOrEmpty(compactEvidence)) {
                Directory.CreateDirectory(compactEvidence);
                Picture((FrameworkElement)desktop.Content,desktop.Background,compactEvidence,"reminder-widget-floating-hover");
                PictureReminderPopup(desktop,floatingMore.ContextMenu,compactEvidence,"reminder-widget-floating-menu");
            }
            floatingMore.ContextMenu.IsOpen=false; Drain();
            Assert(ToolTipService.GetShowOnDisabled(checks[0]) &&
                ToolTipService.GetShowsToolTipOnKeyboardFocus(checks[0]) == true, "Reminder action lost its accessible tooltip");
            var redraw = typeof(MainWindow.FloatingShelfView).GetMethod("Changed", Private);
            var prefsField = typeof(MainWindow.FloatingShelfView).GetField("prefs", Private);
            var desk = (MainWindow.FloatingShelfView.Preferences)prefsField.GetValue(desktop);
            desk.Theme = "light"; redraw.Invoke(desktop, null); Drain();
            checks = Controls<CheckBox>(Floater<ScrollViewer>(desktop, "FloatingTodayScroll"));
            var tip = checks[0].ToolTip as ToolTip;
            Assert(tip != null && ((SolidColorBrush)tip.Background).Color.R > 128 &&
                InteractionContrast(((SolidColorBrush)tip.Foreground).Color, ((SolidColorBrush)tip.Background).Color) >= 4.5,
                "Light desktop reminder tooltip uses the wrong palette");
            checks[0].ApplyTemplate(); Drain();
            var ring = checks[0].Template.FindName("Ring", checks[0]) as Border;
            Assert(ring != null && InteractionContrast(((SolidColorBrush)ring.BorderBrush).Color,
                ((SolidColorBrush)desktop.Background).Color) >= 3,
                "The idle ring is not visible against the ordinary light widget");
            var lightRow=Controls<Border>(Floater<ScrollViewer>(desktop,"FloatingTodayScroll")).First(b=>Object.Equals(b.Tag,"FloatingTaskRow"));
            var lightMore=Controls<Button>(lightRow).Single(x=>AutomationProperties.GetAutomationId(x)=="floating-reminder-more");
            WidgetMouse((Grid)lightRow.Child,UIElement.MouseEnterEvent);Click(lightMore);Drain();
            AssertInboxMenuIcon(lightMore.ContextMenu);
            if(!String.IsNullOrEmpty(compactEvidence))
                PictureReminderPopup(desktop,lightMore.ContextMenu,compactEvidence,"reminder-widget-inbox-icon-light");
            lightMore.ContextMenu.IsOpen=false;Drain();
            desktop.Close(); Drain();

            Call(w, "ShowMiniShelf"); Drain();
            var mini = (Window)Get(w, "_miniShelf");
            Assert(mini != null && mini.IsVisible, "Mini mode did not open");
            CheckInteractionLayers(Floater<Button>(mini, "FloatingMain"), "FloatingTaskState",
                "Mini lost transparent hover/press feedback or visible keyboard focus");
            var min = (MainWindow.FloatingShelfView.Preferences)prefsField.GetValue(mini);
            min.Theme = "light"; redraw.Invoke(mini, null); Drain();
            var button = Floater<Button>(mini, "FloatingMain");
            var miniTip = button.ToolTip as ToolTip;
            Assert(miniTip != null && ((SolidColorBrush)miniTip.Background).Color.R > 128 &&
                InteractionContrast(((SolidColorBrush)miniTip.Foreground).Color, ((SolidColorBrush)miniTip.Background).Color) >= 4.5,
                "Light mini tooltip uses the wrong palette");
        }
        finally
        {
            if (w != null) w.Close();
            Drain();
            ConfigStore.UseDataDirectory(old); Now = previous;
        }
    }

    private sealed class LucideCheck
    {
        internal string Name;
        internal Viewbox Box;
        internal System.Windows.Shapes.Path Path;
    }

    private static void FindLucide(DependencyObject root, List<LucideCheck> result)
    {
        if (root == null) return;
        Viewbox box = root as Viewbox;
        string tag = box == null ? null : box.Tag as string;
        if (tag != null && tag.StartsWith("LucideIcon:", StringComparison.Ordinal))
        {
            Canvas canvas = box.Child as Canvas;
            System.Windows.Shapes.Path path = canvas != null && canvas.Children.Count == 1
                ? canvas.Children[0] as System.Windows.Shapes.Path : null;
            result.Add(new LucideCheck { Name = tag.Substring("LucideIcon:".Length), Box = box, Path = path });
            return;
        }
        foreach (object child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject) FindLucide((DependencyObject)child, result);
    }

    private static List<LucideCheck> LucideIn(DependencyObject root)
    {
        var result = new List<LucideCheck>();
        FindLucide(root, result);
        return result;
    }

    private static void CheckLucide(FrameworkElement owner, string name, double size, Brush stroke = null)
    {
        List<LucideCheck> icons = LucideIn(owner);
        Assert(icons.Count == 1, "Expected one Lucide icon " + name + ", found " + icons.Count);
        LucideCheck icon = icons[0];
        Assert(icon.Name == name && icon.Box.Width == size && icon.Box.Height == size &&
            icon.Box.Stretch == Stretch.Uniform && icon.Box.IsHitTestVisible == false,
            "Wrong Lucide box for " + name + ": " + icon.Name + " " + icon.Box.Width + "x" + icon.Box.Height);
        Canvas canvas = icon.Box.Child as Canvas;
        Assert(canvas != null && canvas.Width == LucideIcons.GridSize && canvas.Height == LucideIcons.GridSize &&
            canvas.Children.Count == 1 && icon.Path != null && icon.Path.Data == LucideIcons.GeometryFor(name) &&
            icon.Path.Data.IsFrozen && icon.Path.StrokeThickness == LucideIcons.StrokeWidth &&
            icon.Path.StrokeLineJoin == PenLineJoin.Round && icon.Path.StrokeStartLineCap == PenLineCap.Round &&
            icon.Path.StrokeEndLineCap == PenLineCap.Round && icon.Path.Fill == Brushes.Transparent &&
            icon.Path.Stroke is SolidColorBrush && (stroke == null || Object.Equals(icon.Path.Stroke, stroke)),
            "Lucide icon does not keep its 24x24 vector contour, stroke or monochrome brush: " + name);
        Rect bounds = icon.Path.Data.Bounds;
        Assert(bounds.Left >= -0.01 && bounds.Top >= -0.01 && bounds.Right <= 24.01 && bounds.Bottom <= 24.01,
            "Lucide contour escaped the 24x24 grid: " + name);
    }

    private static Button NamedButton(DependencyObject root, string label)
    {
        Button button = Controls<Button>(root).Find(x => AutomationProperties.GetName(x) == label);
        Assert(button != null, "Missing named button: " + label);
        return button;
    }

    private static bool TemplateDisables(ControlTemplate template)
    {
        if (template == null) return false;
        foreach (TriggerBase triggerBase in template.Triggers)
        {
            Trigger trigger = triggerBase as Trigger;
            if (trigger != null && trigger.Property == UIElement.IsEnabledProperty && Equals(trigger.Value, false))
            {
                foreach (SetterBase setterBase in trigger.Setters)
                {
                    Setter setter = setterBase as Setter;
                    if (setter != null && setter.Property == UIElement.OpacityProperty) return true;
                }
            }
        }
        return false;
    }

    private static void UnifiedIcons()
    {
        string[] names = { "bell", "timer", "music", "folder-plus", "dumbbell", "grip-vertical",
            "pin", "pin-off", "ellipsis", "maximize-2", "minus", "skip-back", "play", "pause",
            "skip-forward", "cloud", "arrow-up-right" };
        foreach (string name in names)
        {
            Geometry geometry = LucideIcons.GeometryFor(name);
            Rect bounds = geometry.Bounds;
            Assert(LucideIcons.Contains(name) && geometry.IsFrozen && bounds.Left >= -0.01 &&
                bounds.Top >= -0.01 && bounds.Right <= 24.01 && bounds.Bottom <= 24.01,
                "Missing or out-of-grid Lucide geometry: " + name);
        }
        Assert(!LucideIcons.Contains("not-an-icon"), "Unknown Lucide name accepted");

        string old = ConfigStore.DirectoryPath;
        DateTime previous = Now;
        Now = DateTime.Today.AddHours(9);
        MainWindow w = null;
        try
        {
            ConfigStore.UseDataDirectory(Path.Combine(Artifacts, "unified-icons"));
            var miniPrefs = MainWindow.FloatingShelfView.Preferences.Default();
            miniPrefs.Theme = "dark"; miniPrefs.HideInactiveTimer = false; miniPrefs.HideInactiveMusic = false;
            MainWindow.FloatingShelfView.WritePreferences(miniPrefs, false);
            var deskPrefs = MainWindow.FloatingShelfView.Preferences.Default();
            deskPrefs.Theme = "dark"; deskPrefs.HideInactiveTimer = false; deskPrefs.HideInactiveMusic = false;
            MainWindow.FloatingShelfView.WritePreferences(deskPrefs, true);
            w = Open(keepTray: true);
            var config = (AppConfig)Get(w, "_config");
            config.MusicEnabled = true; config.ShowWorkoutJournal = true; config.ShowCollections = true;
            config.ShowWeather = false;
            Call(w, "ShowMiniShelf"); Drain();
            var mini = (Window)Get(w, "_miniShelf");
            Assert(mini != null && mini.IsVisible, "Mini mode did not open for icon audit");
            mini.UpdateLayout(); Drain();
            string[] banned = { "⋮⋮", "▣", "●", "○", "…", "−", "✓", "◷", "↕", "♫", "▱", "↗", "▶", "Ⅱ", "‹", "›", "☁" };
            foreach (TextBlock text in Controls<TextBlock>(mini))
                foreach (string glyph in banned)
                    Assert(!(text.Text ?? "").Contains(glyph), "Mini mode still uses a text glyph: " + glyph);

            Button pin = Floater<Button>(mini, "FloatingPin");
            Button main = Floater<Button>(mini, "FloatingMain");
            Button close = Floater<Button>(mini, "FloatingHideToTray");
            Button configure = NamedButton(mini, UiLanguage.T("Настроить состав", "Configure composition"));
            Border grip = Controls<Border>(mini).Find(x => AutomationProperties.GetName(x) == UiLanguage.T("Переместить окно", "Move window"));
            CheckLucide(pin, "pin", 16, pin.Foreground);
            CheckLucide(main, "maximize-2", 16, main.Foreground);
            CheckLucide(close, "minus", 16, close.Foreground);
            CheckLucide(configure, "ellipsis", 16, configure.Foreground);
            Assert(grip != null && grip.Width >= 24 && grip.Height >= 24,
                "Mini drag grip lost its 24 DIP target");
            CheckLucide(grip, "grip-vertical", 16);
            foreach (Button button in new[] { pin, main, close, configure })
                Assert(button.Width >= 24 && button.Height >= 24 && button.ActualWidth >= 24 && button.ActualHeight >= 24 &&
                    button.Focusable && button.FocusVisualStyle != null &&
                    TemplateHasMouseOverOverlay(button.Template, "FloatingTaskState") &&
                    TemplateHasPressedOverlay(button.Template, "FloatingTaskState") &&
                    TemplateDisables(button.Template),
                    "Mini window button lost its hit area, focus or states: " + AutomationProperties.GetName(button));

            var quick = Floater<WrapPanel>(mini, "FloatingLaunchers");
            var launchLabels = new Dictionary<string, string> {
                { UiLanguage.T("Напоминания", "Reminders"), "bell" },
                { UiLanguage.T("Таймеры", "Timers"), "timer" },
                { UiLanguage.T("Воспроизвести или приостановить музыку", "Play or pause music"), "music" },
                { UiLanguage.T("Подборки", "Collections"), "folder-plus" },
                { UiLanguage.T("Дневник тренировок", "Workout journal"), "dumbbell" }
            };
            Assert(quick.Children.Count == 5, "Mini launch row must contain all five tools");
            Brush toolStroke = null;
            foreach (Button button in quick.Children.OfType<Button>())
            {
                string label = AutomationProperties.GetName(button);
                Assert(launchLabels.ContainsKey(label), "Unexpected mini tool button: " + label);
                CheckLucide(button, launchLabels[label], 20, button.Foreground);
                if (toolStroke == null) toolStroke = button.Foreground;
                else Assert(Object.Equals(toolStroke, button.Foreground), "Tool icons use different colors: " + label);
                Assert(button.Width >= 32 && button.Height >= 32 && button.ActualWidth >= 32 && button.ActualHeight >= 32 &&
                    button.Focusable && button.FocusVisualStyle != null &&
                    TemplateHasMouseOverOverlay(button.Template, "FloatingTaskState") &&
                    TemplateHasPressedOverlay(button.Template, "FloatingTaskState"),
                    "Tool button lost its 32 DIP hit area, focus or hover/press states: " + label);
            }

            WrapPanel indicators = Floater<WrapPanel>(mini, "MiniIndicators");
            List<LucideCheck> indicatorIcons = LucideIn(indicators);
            Assert(indicatorIcons.Count == 3 && indicatorIcons.Exists(x => x.Name == "cloud" && x.Box.Width == 16) &&
                indicatorIcons.Exists(x => x.Name == "timer" && x.Box.Width == 16) &&
                indicatorIcons.Exists(x => x.Name == "music" && x.Box.Width == 16),
                "Mini indicators must use uniform 16 DIP cloud/timer/music vectors");
            CheckLucide(NamedButton(mini, UiLanguage.T("Погода", "Weather")), "cloud", 16);
            CheckLucide(NamedButton(mini, UiLanguage.T("Таймер", "Timer")), "timer", 16);

            Brush normalPinBackground = pin.Background, normalPinForeground = pin.Foreground;
            Click(pin); Drain(); mini = (Window)Get(w, "_miniShelf");
            pin = Floater<Button>(mini, "FloatingPin");
            CheckLucide(pin, "pin-off", 16, pin.Foreground);
            Assert(mini.Topmost && AutomationProperties.GetItemStatus(pin) == UiLanguage.T("Включено", "On") &&
                !Object.Equals(pin.Background, Brushes.Transparent) &&
                !Object.Equals(pin.Background, normalPinBackground) &&
                !Object.Equals(pin.Foreground, normalPinForeground),
                "Pinned state is not visibly active or lost pin-off");
            Click(pin); Drain(); mini = (Window)Get(w, "_miniShelf");
            pin = Floater<Button>(mini, "FloatingPin");
            CheckLucide(pin, "pin", 16, pin.Foreground);
            Assert(!mini.Topmost && AutomationProperties.GetItemStatus(pin) == UiLanguage.T("Выключено", "Off") &&
                Object.Equals(pin.Background, Brushes.Transparent) &&
                ((SolidColorBrush)pin.Foreground).Color == ((SolidColorBrush)normalPinForeground).Color,
                "Unpinned state did not restore the ordinary icon surface");

            Call(w, "TryShowDesktopShelf", false); Drain();
            var desk = (Window)Get(w, "_desktopShelf");
            Assert(desk != null && desk.IsVisible && ((Window)Get(w, "_miniShelf")) == null,
                "Compact mode did not open for icon audit");
            desk.UpdateLayout(); Drain();
            foreach (TextBlock text in Controls<TextBlock>(desk))
                foreach (string glyph in banned)
                    Assert(!(text.Text ?? "").Contains(glyph), "Compact mode still uses a text glyph: " + glyph);
            Button deskClose = Floater<Button>(desk, "FloatingHideToTray");
            Button deskConfigure = NamedButton(desk, UiLanguage.T("Настроить состав", "Configure composition"));
            CheckLucide(deskClose, "minus", 16, deskClose.Foreground);
            CheckLucide(deskConfigure, "ellipsis", 16, deskConfigure.Foreground);
            CheckLucide(NamedButton(desk, UiLanguage.T("Погода", "Weather")), "arrow-up-right", 14);
            var todayOpen = NamedButton(desk, UiLanguage.T("Сегодня", "Today"));
            List<LucideCheck> todayIcons = LucideIn(todayOpen);
            Assert(todayIcons.Count == 1 && todayIcons[0].Name == "arrow-up-right" && todayIcons[0].Box.Width == 14 &&
                Controls<TextBlock>(todayOpen).Exists(x => x.Text == UiLanguage.T("Сегодня", "Today")),
                "Compact Today command lost its text or navigation icon");
            Button timerToggle = Floater<Button>(desk, "FloatingTimerToggle");
            CheckLucide(timerToggle, "play", 18, timerToggle.Foreground);
            Assert(timerToggle.Width >= 30 && timerToggle.Height >= 30, "Timer toggle is too small");
            Click(timerToggle); Drain();
            timerToggle = Floater<Button>(desk, "FloatingTimerToggle");
            CheckLucide(timerToggle, "pause", 18, timerToggle.Foreground);
            Click(timerToggle); Drain();
            timerToggle = Floater<Button>(desk, "FloatingTimerToggle");
            CheckLucide(timerToggle, "play", 18, timerToggle.Foreground);

            Button prev = Floater<Button>(desk, "FloatingMusic:Previous");
            Button play = Floater<Button>(desk, "FloatingMusic:PlayPause");
            Button next = Floater<Button>(desk, "FloatingMusic:Next");
            CheckLucide(prev, "skip-back", 18, prev.Foreground);
            CheckLucide(play, "play", 18, play.Foreground);
            CheckLucide(next, "skip-forward", 18, next.Foreground);
            Assert(!play.IsEnabled && play.Width >= 30 && play.Height >= 30 && TemplateDisables(play.Template),
                "Disabled music control lost its 30 DIP target, state or vector icon");

            var deskQuick = Floater<WrapPanel>(desk, "FloatingLaunchers");
            Assert(deskQuick.Children.Count == 5, "Compact launch row must contain all five tools");
            foreach (Button button in deskQuick.Children.OfType<Button>())
            {
                string label = AutomationProperties.GetName(button);
                Assert(launchLabels.ContainsKey(label), "Unexpected compact tool button: " + label);
                CheckLucide(button, launchLabels[label], 20, button.Foreground);
                Assert(button.Width >= 32 && button.Height >= 32, "Compact tool target is too small: " + label);
            }
            Color darkStroke = ((SolidColorBrush)LucideIn(deskQuick)[0].Path.Stroke).Color;
            var prefsField = typeof(MainWindow.FloatingShelfView).GetField("prefs", Private);
            var deskPrefsValue = (MainWindow.FloatingShelfView.Preferences)prefsField.GetValue(desk);
            deskPrefsValue.Theme = "light";
            typeof(MainWindow.FloatingShelfView).GetMethod("Changed", Private).Invoke(desk, null);
            Drain(); desk.UpdateLayout();
            List<LucideCheck> lightIcons = LucideIn(desk);
            Assert(lightIcons.Count > 0 && ((SolidColorBrush)lightIcons[0].Path.Stroke).Color != darkStroke,
                "Floating icons did not follow the light theme");
        }
        finally
        {
            if (w != null) w.Close();
            Drain();
            ConfigStore.UseDataDirectory(old); Now = previous;
        }
    }

    private static void InboxNativeLifecycle()
    {
        DateTime previous=Now;
        MainWindow w=null;
        try
        {
            Now=new DateTime(2026,12,24,13,17,0);
            w=Open(); Call(w,"ShowRemindersWindow"); Drain();
            Window list=(Window)Get(w,"_remindersWindow");
            list.Width=640; list.Height=700;
            typeof(MainWindow).GetField("_reminderListDark",Private).SetValue(w,true);
            var tab=(Button)Get(w,"_inboxTab"); Click(tab);
            TextBox input=(TextBox)Get(w,"_inboxInput");
            Button add=(Button)Get(w,"_inboxAdd");
            Assert(input.IsVisible&&!add.IsEnabled,"Inbox quick add unavailable or empty title allowed");
            string path=Environment.GetEnvironmentVariable("APPSHELF_INBOX_CI_IMAGES");
            Action<Window,string> capture=delegate(Window view,string name) {
                if(String.IsNullOrEmpty(path))return;
                Directory.CreateDirectory(path); view.UpdateLayout();
                Picture((FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)view.Content),view.Background,path,"inbox-"+name);
            };
            capture(list,"empty-dark");
            input.Text="   "; Assert(!add.IsEnabled,"Whitespace task accepted");
            input.Text="Купить фильтр"; Click(add);
            Assert(input.Text==""&&Live(w).Reminders.Count==1,"Quick-add did not clear or added duplicate");
            input.Text="Посмотреть документы";
            var source=PresentationSource.FromVisual(input);
            Assert(source!=null,"Inbox input lacks real WPF presentation source");
            input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.Enter) { RoutedEvent=Keyboard.PreviewKeyDownEvent }); Drain();
            Assert(input.Text==""&&Live(w).Reminders.Count==2,"Enter did not add exactly one Inbox task");
            var first=Live(w).Reminders.First(x=>x.Title=="Купить фильтр");
            string id=first.Id, firstEpoch=first.ScheduleEpoch;
            Assert(Live(w).Version==2 && Live(w).Reminders.All(x=>ReminderStore.IsInbox(x)&&!x.Active&&x.DueLocal==null&&ReminderStore.IsValid(x)),"Inbox persisted as scheduled reminders");
            Assert(MainWindow.BuildReminderPlan(Live(w),Now.Date,null,Now).TodaySlots().Count==0,"Inbox leaked into Today");
            Assert(MainWindow.BuildReminderPlan(Live(w),Now.Date,Now.Date,Now).Days.All(d=>d.Slots.Count==0),"Inbox leaked into Week");
            Call(w,"CheckDueReminders"); Call(w,"RecoverUnacknowledgedReminders"); Drain();
            Assert(Live(w).Reminders.Count==2&&Live(w).Reminders.All(x=>!x.PendingAlert&&!x.Active),"Scheduler attempted Inbox delivery");
            var todayDue=typeof(MainWindow).GetMethod("InboxTodayDue",BindingFlags.NonPublic|BindingFlags.Static);
            Assert((DateTime?)todayDue.Invoke(null,new object[]{Now.Date.AddHours(23).AddMinutes(40)})==Now.Date.AddMinutes(1439)&&
                todayDue.Invoke(null,new object[]{Now.Date.AddMinutes(1439).AddSeconds(1)})==null,"Inbox Today midnight rule failed");
            capture(list,"populated-dark");
            var ordered=Controls<Border>(list).Where(x=>AutomationProperties.GetAutomationId(x)=="inbox-row").ToList();
            Assert(ordered.Count==2 && (string)ordered[0].Tag==id,"Inbox order mismatch");
            var more=PlanControl<Button>(ordered[0],"inbox-more");
            Click(more); var down=PlanMenuItem(more.ContextMenu,"inbox-down");
            Assert(down!=null,"Inbox move down missing");
            more.ContextMenu.IsOpen=false; down.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            ordered=Controls<Border>(list).Where(x=>AutomationProperties.GetAutomationId(x)=="inbox-row").ToList();
            Assert((string)ordered[1].Tag==id,"Inbox order did not move down");
            var staleOrder=new[]{id,Live(w).Reminders.Single(x=>x.Id!=id).Id};
            Assert(!(bool)Call(w,"ReorderInboxTask",Live(w).Reminders.Single(x=>x.Id==id).Copy(),staleOrder,0),
                "Concurrent stale drag order silently overwrote newer order");
            var calendar=PlanControl<Button>(ordered[1],"inbox-calendar");
            Click(calendar);
            Assert(PlanMenuItem(calendar.ContextMenu,"inbox-schedule-today")!=null&&PlanMenuItem(calendar.ContextMenu,"inbox-schedule-custom")!=null,"Incomplete schedule menu");
            if(!String.IsNullOrEmpty(path))PictureReminderPopup(list,calendar.ContextMenu,path,"inbox-schedule-dark");
            var tomorrow=PlanMenuItem(calendar.ContextMenu,"inbox-schedule-tomorrow");
            calendar.ContextMenu.IsOpen=false; tomorrow.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            var scheduled=Live(w).Reminders.Single(x=>x.Id==id);
            Assert(!ReminderStore.IsInbox(scheduled)&&scheduled.Active&&scheduled.DueLocal==ReminderStore.ToValue(Now.Date.AddDays(1).AddHours(9))&&scheduled.ScheduleEpoch!=firstEpoch,"Assign did not retain ID or create new epoch");
            Assert(Live(w).Reminders.Count==2,"Schedule duplicated task");
            string scheduledEpoch=scheduled.ScheduleEpoch;
            int menuConfirmations=0;
            modal=delegate(Window d) { menuConfirmations++; Click(Button(d,"В Inbox")); };
            Assert((bool)Call(w,"ReturnToInbox",scheduled.Copy())&&menuConfirmations==1,"Return to Inbox failed or asked twice");
            var returned=Live(w).Reminders.Single(x=>x.Id==id);
            Assert(ReminderStore.IsInbox(returned)&&returned.ScheduleEpoch!=firstEpoch&&returned.ScheduleEpoch!=scheduledEpoch,"Return did not preserve ID or rotate epoch");
            capture(list,"returned-dark");
            string json=Path.Combine(Artifacts,"inbox-portable.json");
            BackupStore.ExportReminders(json,Live(w));
            var portable=BackupStore.ImportReminders(json);
            Assert(portable.Version==2&&portable.Reminders.Count==2&&portable.Reminders.All(ReminderStore.IsInbox),"Portable backup lost Inbox");
            Assert(File.ReadAllText(json).Contains("inboxBackupV2"),"Legacy importer may reinterpret v2 backup");
            typeof(MainWindow).GetField("_reminderListDark",Private).SetValue(w,false); Click(tab); Drain();
            list.Width=390; capture(list,"narrow-light");
            var row=Controls<Border>(list).First(x=>AutomationProperties.GetAutomationId(x)=="inbox-row");
            var check=Controls<CheckBox>(row).Single(x=>AutomationProperties.GetAutomationId(x)=="inbox-complete");
            Mark(check);
            Assert(Live(w).Reminders.Count==1,"Inbox completion did not remove exactly one task");
            modal=delegate(Window editor) {
                Controls<TextBox>(editor).Single(x=>x.Name=="ReminderTitle").Text="Дело из редактора";
                capture(editor,"editor-scheduled-light");
                Click(Controls<Button>(editor).Single(x=>AutomationProperties.GetAutomationId(x)=="reminder-inbox-mode"));
                capture(editor,"editor-inbox-light");
                Click(Button(editor,"Сохранить"));
            };
            Call(w,"ShowReminderEditor",null,null,false,false); Drain();
            Assert(Live(w).Reminders.Count==2&&Live(w).Reminders.Any(x=>x.Title=="Дело из редактора"&&ReminderStore.IsInbox(x)),"Editor Inbox mode did not save");
            // Rebuild the same UI through the normal main list entry.
            Click(Button(list,"Все")); Drain(); capture(list,"all-light");
            Assert(Controls<Border>(list).Count(x=>AutomationProperties.GetAutomationId(x)=="inbox-row")==2,"All did not expose the Inbox group");
        }
        finally { modal=null; if(w!=null)w.Close(); Drain(); Now=previous; }
    }

    private static void SeriesInboxLifecycle()
    {
        DateTime previous=Now;MainWindow w=null;Now=new DateTime(2026,12,24,8,0,0);
        try
        {
            w=Open(UiLanguage.Russian,true);w.Width=930;w.Height=720;Drain();
            var ws=(PluginWidgetWorkspace)Get(w,"_pluginWidgets");
            Click(AddButton);MenuItemByName(MenuItemByName(AddMenu,"Встроенный виджет"),"Напоминания")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));AddMenu.IsOpen=false;Drain();
            var card=ReminderCard(ws);
            var series=Item("series-inbox",true,"daily",Now.Date.AddHours(10));
            series.Title="Зарядка";series.ExplicitlyActive=true;
            ReminderItem advanced;
            var snoozed=MainWindow.DetachFutureSlot(series,Now.Date.AddHours(10),"reschedule",Now.Date.AddHours(10).AddMinutes(30),out advanced);
            Assert(snoozed!=null&&advanced!=null,"Unable to seed snoozed occurrence");
            series=advanced;
            var moved=MainWindow.DetachFutureSlot(series,Now.Date.AddDays(1).AddHours(10),"reschedule",Now.Date.AddHours(12),out advanced);
            Assert(moved!=null&&advanced!=null,"Unable to seed moved occurrence");
            moved.Snoozed=true;moved.MovedByUser=true;series=advanced;
            var unrelated=Item("series-inbox-control",true,"once",Now.Date.AddDays(10).AddHours(10));
            unrelated.Title=series.Title;
            Live(w).Reminders.AddRange(new[]{series,snoozed,moved,unrelated});
            ReminderStore.Save(Live(w));Call(w,"UpdateReminderList");Drain();
            AssertWidgetToday(w,card,2,0);
            CheckSeriesMenuFromWidget(w,card,"10:30",false);
            Assert(!ReminderStore.IsInbox(Live(w).Reminders.Single(x=>x.Id==series.Id))&&
                Live(w).Reminders.Count==4,"Cancelling whole-series confirmation mutated reminders");
            var expected=Live(w).Reminders.Single(x=>x.Id==series.Id).Copy();
            Assert(!(bool)Call(w,"ReturnToInbox",moved.Copy()),"Detached occurrence accepted as independent Inbox item");

            // The child changes while the confirmation is open. A stale
            // confirmation must not dispose the newly edited projection.
            modal=delegate(Window d) {
                var pending=Live(w).Stage();var child=pending.Reminders.Single(x=>x.Id==moved.Id).Copy();
                child.DueLocal=ReminderStore.ToValue(Now.Date.AddHours(12).AddMinutes(5));
                pending.Reminders[pending.Reminders.FindIndex(x=>x.Id==moved.Id)]=child;
                ReminderStore.Save(pending);Call(w,"ReloadRemindersAfterCloudSync");Drain();
                Click(Button(d,"В Inbox"));
            };
            Assert(!(bool)Call(w,"ReturnToInbox",expected),"Stale confirmed series discarded changed child");
            modal=null;Assert(Live(w).Reminders.Single(x=>x.Id==moved.Id).DueLocal==ReminderStore.ToValue(Now.Date.AddHours(12).AddMinutes(5)),
                "Concurrent child edit discarded");
            Call(w,"UpdateReminderList");Drain();
            var pendingIds=(List<string>)Get(w,"_pendingReminderIds");
            var pendingNames=(List<string>)Get(w,"_pendingReminderNames");
            pendingIds.Add(snoozed.Id);pendingNames.Add(snoozed.Title);
            CheckSeriesMenuFromWidget(w,card,"10:30",true);
            var inbox=Live(w).Reminders.Single(x=>x.Id==series.Id);
            Assert(ReminderStore.IsInbox(inbox)&&inbox.Title==series.Title&&inbox.Repeat=="once"&&inbox.DueLocal==null&&
                !inbox.Active&&!inbox.PendingAlert&&!String.IsNullOrEmpty(inbox.ScheduleEpoch)&&
                Live(w).Reminders.Count==2&&!Live(w).Reminders.Any(x=>x.ParentId==series.Id)&&
                Live(w).Reminders.Single(x=>x.Id==unrelated.Id).SameState(unrelated)&&pendingIds.Count==0,
                "Series to Inbox must atomically preserve root and unrelated item, remove every child and pending alert");
            Assert(!(bool)Call(w,"ReturnToInbox",expected),"Repeated stale conversion duplicated or changed Inbox root");
            AssertWidgetToday(w,card,0,0);
            Assert(MainWindow.BuildWeekPlan(Live(w),Now.Date,Now.Date,Now).Days.All(d=>d.Slots.All(x=>x.SeriesId!=series.Id)),
                "Converted series leaked into Week");
            string inboxEpoch=inbox.ScheduleEpoch;
            var fresh=Now.Date.AddDays(4).AddHours(14);
            Assert((bool)Call(w,"AssignInboxTask",inbox.Copy(),fresh),"Schedule back failed");
            var once=Live(w).Reminders.Single(x=>x.Id==series.Id);
            Assert(!ReminderStore.IsInbox(once)&&once.Repeat=="once"&&once.ScheduleEpoch!=inboxEpoch&&
                once.DueLocal==ReminderStore.ToValue(fresh)&&!Live(w).Reminders.Any(x=>x.ParentId==series.Id),
                "Schedule back resurrected the old series");
            Now=Now.Date.AddDays(2).AddHours(13);
            Call(w,"CheckDueReminders");Call(w,"RecoverUnacknowledgedReminders");Drain();
            Assert(pendingIds.Count==0&&Get(w,"_reminderAlertWindow")==null,
                "Old converted recurring notifications resurrected");

            // A separate series converts through its ordinary editor.
            var editorSeries=Item("series-editor",true,"daily",Now.Date.AddDays(2).AddHours(11));
            editorSeries.ExplicitlyActive=true;
            Live(w).Reminders.Add(editorSeries);ReminderStore.Save(Live(w));
            int confirmations=0;
            modal=delegate(Window d) {
                var chooser=Controls<Button>(d).FirstOrDefault(x=>AutomationProperties.GetAutomationId(x)=="reminder-inbox-mode");
                if(chooser!=null)
                {
                    Assert(chooser.IsVisible&&chooser.IsEnabled,"Series editor hides Inbox conversion");
                    Click(chooser);Click(Button(d,"Сохранить"));
                }
                else
                {
                    confirmations++;
                    Assert(Controls<TextBlock>(d).Any(x=>x.Text.Contains("Перенести всю серию в Inbox?")),
                        "Editor confirmation does not name the whole series");
                    Click(Button(d,"В Inbox"));
                }
            };
            Call(w,"ShowReminderEditor",editorSeries,null,true,false);Drain();modal=null;
            Assert(confirmations==1&&ReminderStore.IsInbox(Live(w).Reminders.Single(x=>x.Id==editorSeries.Id)),
                "Series editor conversion failed or asked more than once");
        }
        finally{modal=null;if(w!=null)w.Close();Drain();Now=previous;}
    }

    private static void CheckSeriesMenuFromWidget(MainWindow w, MainWindow.ReminderWidgetCard card, string time, bool confirm)
    {
        var row=Controls<Grid>(card).Single(x=>AutomationProperties.GetAutomationId(x)=="reminder-widget-row"&&
            WidgetControl<TextBlock>(x,"time").Text==time);
        var more=WidgetControl<Button>(row,"open-row");WidgetMouse(row,UIElement.MouseEnterEvent);Click(more);Drain();
        var menu=more.ContextMenu;var transfer=PlanMenuItem(menu,"to-inbox");
        Assert(transfer!=null&&Object.Equals(transfer.Header,"Всю серию в Inbox"),"Widget did not name whole series");
        AssertInboxMenuIcon(menu);
        int confirmations=0;
        string path=Environment.GetEnvironmentVariable("APPSHELF_WIDGET_CI_IMAGES");
        if(!String.IsNullOrEmpty(path)&&confirm)
        {
            Directory.CreateDirectory(path);
            PictureReminderPopup(w,menu,path,"reminder-widget-series-inbox-menu");
        }
        menu.IsOpen=false;Drain();
        modal=delegate(Window d) {
            confirmations++;
            Assert(Controls<TextBlock>(d).Any(x=>x.Text=="Перенести всю серию в Inbox? Повторения и назначенные сроки будут отменены."),
                "Series confirmation lacks cancellation description");
            if(!String.IsNullOrEmpty(path)&&confirm)Picture((FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)d.Content),d.Background,path,"reminder-widget-series-inbox-confirm");
            Click(Button(d,confirm?"В Inbox":"Отмена"));
        };
        transfer.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Drain();modal=null;
        Assert(confirmations==1,"Series conversion must ask exactly once");
    }

    private static void WaitAuditFrame(Func<bool> finished)
    {
        var frame=new DispatcherFrame(); DateTime until=DateTime.UtcNow.AddSeconds(5);
        var timer=new DispatcherTimer(DispatcherPriority.ApplicationIdle){Interval=TimeSpan.FromMilliseconds(25)};
        timer.Tick+=delegate { if(finished()||DateTime.UtcNow>=until) { timer.Stop(); frame.Continue=false; } };
        timer.Start(); Dispatcher.PushFrame(frame); timer.Stop();
        Assert(finished(),"Deferred save timed out");
    }
    private static void DeferredReminderEditor()
    {
        MainWindow w=Open();
        var busy=typeof(MainWindow).GetField("_reminderSyncBusy",Private);
        try
        {
            var a=Item("editor-a",true,"once",DateTime.Now.AddDays(3).Date.AddHours(10));
            var b=Item("editor-b",true,"once",DateTime.Now.AddDays(3).Date.AddHours(11));
            Live(w).Reminders.AddRange(new[]{a,b}); ReminderStore.Save(Live(w));
            Call(w,"ShowRemindersWindow"); Drain();
            // First independent save goes through the normal editor.
            modal=delegate(Window editor) {
                Controls<TextBox>(editor).Single(x=>x.Name=="ReminderTitle").Text="First saved";
                Click(Button(editor,"Сохранить"));
            };
            Call(w,"ShowReminderEditor",a,null,false,false); Drain();
            Assert(Live(w).Reminders.Single(x=>x.Id==a.Id).Title=="First saved","first independent edit failed");
            // The next editor must retain its draft through a network-hold,
            // and rebind to a new persisted graph when only the other row changed.
            modal=delegate(Window editor) {
                var title=Controls<TextBox>(editor).Single(x=>x.Name=="ReminderTitle");
                title.Text="Second saved"; busy.SetValue(w,1); Click(Button(editor,"Сохранить"));
                Assert(editor.IsVisible&&!title.IsEnabled&&Live(w).Reminders.Single(x=>x.Id==b.Id).Title!="Second saved",
                    "busy editor prematurely claimed or persisted success");
                Assert(Controls<Button>(editor).Any(x=>Convert.ToString(x.Content)=="Ожидание обмена…"),"busy save progress missing");
                var doc=Live(w).Stage(); var other=doc.Reminders.FindIndex(x=>x.Id==a.Id);
                var changed=doc.Reminders[other].Copy(); changed.Title="First peer update"; doc.Reminders[other]=changed;
                ReminderStore.Save(doc); Call(w,"ReloadRemindersAfterCloudSync"); Drain();
                busy.SetValue(w,0);
                WaitAuditFrame(delegate { return !editor.IsVisible; });
            };
            Call(w,"ShowReminderEditor",Live(w).Reminders.Single(x=>x.Id==b.Id),null,false,false); Drain();
            Assert(Live(w).Reminders.Single(x=>x.Id==a.Id).Title=="First peer update"&&
                Live(w).Reminders.Single(x=>x.Id==b.Id).Title=="Second saved"&&Live(w).Reminders.Count==2,
                "deferred independent editor overwrote peer data or duplicated rows");
            // Actual target changed while waiting: retain the draft and reject.
            modal=delegate(Window editor) {
                var title=Controls<TextBox>(editor).Single(x=>x.Name=="ReminderTitle");
                title.Text="Stale draft"; busy.SetValue(w,1); Click(Button(editor,"Сохранить"));
                var doc=Live(w).Stage(); var index=doc.Reminders.FindIndex(x=>x.Id==b.Id);
                var changed=doc.Reminders[index].Copy(); changed.Title="Second peer update"; doc.Reminders[index]=changed;
                ReminderStore.Save(doc); Call(w,"ReloadRemindersAfterCloudSync"); Drain(); busy.SetValue(w,0);
                WaitAuditFrame(delegate { return title.IsEnabled; });
                Assert(editor.IsVisible&&title.Text=="Stale draft"&&
                    Live(w).Reminders.Single(x=>x.Id==b.Id).Title=="Second peer update",
                    "same-item conflict overwrote changed row or lost draft");
                Click(Button(editor,"Отмена"));
            };
            Call(w,"ShowReminderEditor",Live(w).Reminders.Single(x=>x.Id==b.Id),null,false,false); Drain();
            // Cancel waiting, not the editor or draft. No background save.
            modal=delegate(Window editor) {
                var title=Controls<TextBox>(editor).Single(x=>x.Name=="ReminderTitle");
                title.Text="Cancelled wait draft"; busy.SetValue(w,1); Click(Button(editor,"Сохранить"));
                Click(Button(editor,"Отменить ожидание"));
                Assert(editor.IsVisible&&title.IsEnabled&&title.Text=="Cancelled wait draft","cancel wait discarded draft");
                busy.SetValue(w,0); Drain();
                Assert(Live(w).Reminders.Single(x=>x.Id==b.Id).Title=="Second peer update","cancelled wait saved itself");
                Click(Button(editor,"Отмена"));
            };
            Call(w,"ShowReminderEditor",Live(w).Reminders.Single(x=>x.Id==b.Id),null,false,false); Drain();
            // Confirm exactly once on the existing-item editor conversion.
            int confirmations=0;
            modal=delegate(Window editor) {
                if(Controls<TextBox>(editor).Any(x=>x.Name=="ReminderTitle"))
                {
                    Click(Controls<Button>(editor).Single(x=>AutomationProperties.GetAutomationId(x)=="reminder-inbox-mode"));
                    Click(Button(editor,"Сохранить"));
                }
                else { confirmations++; Click(Button(editor,"В Inbox")); }
            };
            var target=Live(w).Reminders.Single(x=>x.Id==b.Id);
            Call(w,"ShowReminderEditor",target,null,false,false); Drain();
            Assert(confirmations==1&&Live(w).Reminders.Count==2&&
                ReminderStore.IsInbox(Live(w).Reminders.Single(x=>x.Id==b.Id)),
                "editor conversion asked twice or did not preserve identity");
        }
        finally { busy.SetValue(w,0); modal=null; w.Close(); Drain(); }
    }


    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ConflictNativeRect { public int Left,Top,Right,Bottom; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ConflictNativePoint { public int X,Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd,out ConflictNativeRect rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd,out ConflictNativeRect rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd,ref ConflictNativePoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd,IntPtr dc,uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    private static double Luminance(Color color)
    {
        Func<byte,double> linear=delegate(byte value) {
            double x=value/255.0;return x<=0.04045?x/12.92:Math.Pow((x+0.055)/1.055,2.4);
        };
        return 0.2126*linear(color.R)+0.7152*linear(color.G)+0.0722*linear(color.B);
    }
    private static double Contrast(Brush foreground,Brush background)
    {
        var fg=foreground as SolidColorBrush;var bg=background as SolidColorBrush;
        Assert(fg!=null&&bg!=null,"Conflict theme needs actual solid text/background");
        double a=Luminance(fg.Color),b=Luminance(bg.Color);
        return (Math.Max(a,b)+0.05)/(Math.Min(a,b)+0.05);
    }
    private static void ConflictContrast(Window window,bool dark)
    {
        var palette=new MainWindow.CloudPalette(dark);
        Assert(((SolidColorBrush)window.Background).Color==((SolidColorBrush)palette.Back).Color&&
            ((SolidColorBrush)window.Foreground).Color==((SolidColorBrush)palette.Text).Color,
            "Actual conflict HWND background/foreground diverge from theme palette");
        Assert(Contrast(window.Foreground,window.Background)>=4.5,"Actual window text contrast below 4.5");
        var cards=Controls<Border>(window).Where(x=>x.Child is StackPanel&&Controls<RadioButton>(x.Child).Count==1).ToList();
        Assert(cards.Count==2,"Expected two distinct conflict cards for contrast check");
        var cardTexts=new HashSet<TextBlock>();
        foreach(var card in cards)
        {
            foreach(var text in Controls<TextBlock>(card))
            {
                cardTexts.Add(text);
                if(!text.IsVisible) continue;
                Assert(Contrast(text.Foreground,card.Background)>=4.5,"Card text contrast below 4.5: "+text.Text);
                foreach(var run in text.Inlines.OfType<System.Windows.Documents.Run>())
                    Assert(Contrast(run.Foreground??text.Foreground,card.Background)>=4.5,"Highlighted field contrast below 4.5: "+run.Text);
            }
            var radio=Controls<RadioButton>(card).Single();
            if(radio.IsEnabled) Assert(Contrast(radio.Foreground,card.Background)>=4.5,"Choice heading contrast below 4.5");
        }
        foreach(var text in Controls<TextBlock>(window))
            if(text.IsVisible&&!cardTexts.Contains(text)&&!String.IsNullOrWhiteSpace(text.Text))
                Assert(Contrast(text.Foreground,window.Background)>=4.5,"Window heading/detail contrast below 4.5: "+text.Text);
        var details=Controls<Expander>(window).Single();
        Assert(Contrast(details.Foreground,window.Background)>=4.5,"Details disclosure contrast below 4.5");
    }
    // Native HWND capture includes the actual non-client title and border.
    // No fabricated frame or color correction. The captured client corner
    // must match the actual palette, otherwise capture evidence is rejected.
    private static void NativeConflictPicture(Window window,string path,string name)
    {
        window.Activate();Drain();window.UpdateLayout();
        IntPtr hwnd=new WindowInteropHelper(window).Handle;
        ConflictNativeRect rect,client;
        var origin=new ConflictNativePoint();
        Assert(hwnd!=IntPtr.Zero&&GetWindowRect(hwnd,out rect)&&GetClientRect(hwnd,out client)&&ClientToScreen(hwnd,ref origin),
            "Native conflict window bounds unavailable");
        GetWindowRect(hwnd,out rect);GetClientRect(hwnd,out client);
        int width=rect.Right-rect.Left,height=rect.Bottom-rect.Top;
        int x=origin.X-rect.Left+6,y=origin.Y-rect.Top+6;
        Assert(width>client.Right-client.Left&&height>client.Bottom-client.Top&&x>=0&&y>=0&&x<width&&y<height,
            "Native conflict capture must include title/frame and valid client corner");
        Color expected=((SolidColorBrush)window.Background).Color;
        Func<System.Drawing.Bitmap,bool> matches=delegate(System.Drawing.Bitmap img) {
            var pixel=img.GetPixel(x,y);
            return Math.Abs(pixel.R-expected.R)<=8&&Math.Abs(pixel.G-expected.G)<=8&&Math.Abs(pixel.B-expected.B)<=8;
        };
        using(var bitmap=new System.Drawing.Bitmap(width,height,System.Drawing.Imaging.PixelFormat.Format24bppRgb))
        using(var graphics=System.Drawing.Graphics.FromImage(bitmap))
        {
            bool valid=false;
            if(GetForegroundWindow()==hwnd)
            {
                try
                {
                    graphics.CopyFromScreen(rect.Left,rect.Top,0,0,new System.Drawing.Size(width,height));
                    valid=matches(bitmap);
                }
                catch(System.ComponentModel.Win32Exception) { }
            }
            if(!valid)
            {
                IntPtr dc=graphics.GetHdc();
                try { PrintWindow(hwnd,dc,2); }
                finally { graphics.ReleaseHdc(dc); }
                valid=matches(bitmap);
            }
            if(!valid)
            {
                IntPtr dc=graphics.GetHdc();
                try { PrintWindow(hwnd,dc,0); }
                finally { graphics.ReleaseHdc(dc); }
                valid=matches(bitmap);
            }
            Assert(valid,"Native visible conflict screenshot background does not match actual theme; evidence rejected");
            bitmap.Save(Path.Combine(path,name+"-native.png"),System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine("PASS native full-frame conflict capture "+name+" "+width+"x"+height+" client="+(client.Right-client.Left)+"x"+(client.Bottom-client.Top)+" background="+expected);
        }
    }
    private static void ConflictDialogEvidence()
    {
        MainWindow w=Open();
        Window dialog=null;
        try
        {
            var local=new ReminderSyncSeries { Id="ui-conflict-root",Title="Длинное название напоминания для проверки компактного окна и переноса строк",Repeat="daily",
                DueLocal=ReminderStore.ToValue(DateTime.Today.AddDays(1).AddHours(9)),Active=true };
            var remote=new ReminderSyncSeries { Id=local.Id,Title=local.Title,Repeat="once",
                DueLocal=ReminderStore.ToValue(DateTime.Today.AddDays(2).AddHours(14)),Active=true };
            var row=new SqliteReminderStore.ReminderSyncConflictDisplay {Kind="series",SeriesKind="schedule",RecordId=local.Id,SeriesId=local.Id,
                Title=local.Title,SeriesLocalPayload=local.Encode(),SeriesRemotePayload=remote.Encode(),
                LocalCounter=31,RemoteCounter=42,LocalDevice="fixture-device-local",Device="fixture-device-cloud",Detected=DateTime.UtcNow.Ticks};
            var blocked=new SqliteReminderStore.ReminderSyncConflictDisplay{Kind="series",SeriesKind="queued-occurrence",
                RecordId="ui-blocked",SeriesId="ui-blocked",Title="Неподтверждённое изменение",LocalChoiceUnavailable="local-unavailable",
                RemoteChoiceUnavailable="cloud-unverified",LocalDevice="fixture-device",Detected=DateTime.UtcNow.Ticks};
            var action=new SqliteReminderStore.ReminderSyncConflictDisplay{Kind="occurrence",RecordId="ui-occurrence",SeriesId="ui-series",
                Title="Сходить в магазин",Original=ReminderStore.ToValue(DateTime.Today.AddHours(10)),
                LocalState="snoozed",LocalEffective=ReminderStore.ToValue(DateTime.Today.AddHours(12)),
                RemoteState="moved",RemoteEffective=ReminderStore.ToValue(DateTime.Today.AddHours(15)),
                OutdatedSlot=true,LocalDevice="fixture-device",Detected=DateTime.UtcNow.Ticks};
            var deletionAction=new SqliteReminderStore.ReminderSyncConflictDisplay{Kind="occurrence",LocalState="snoozed",
                RemoteObject="synthetic-tombstone",RemoteState=null};
            Assert(ReminderConflictText.ChoiceFields(deletionAction).Any(x=>x.Cloud=="Удалено"),"Cloud tombstone displayed as no action");
            var fields=ReminderConflictText.ChoiceFields(row);
            Assert(fields.Count==2&&fields.Any(x=>x.Label=="Срок")&&fields.Any(x=>x.Label=="Повторение"),"Conflict diff did not isolate changed fields");
            var listing=new List<SqliteReminderStore.ReminderSyncConflictDisplay>{row,blocked,action};
            typeof(MainWindow).GetField("_reminderSyncConflictRows",Private).SetValue(w,listing);
            string path=Environment.GetEnvironmentVariable("APPSHELF_INBOX_CI_IMAGES");
            Action<Window,string> picture=delegate(Window d,string label) {
                if(String.IsNullOrEmpty(path))return;
                Directory.CreateDirectory(path);d.UpdateLayout();
                Picture((FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)d.Content),d.Background,path,"inbox-conflict-"+label);
                NativeConflictPicture(d,path,"inbox-conflict-"+label);
            };
            foreach(bool dark in new[]{true,false})
            {
                dialog=(Window)Call(w,"CreateReminderConflictWindow",w,dark);
                dialog.Show(); Drain(); dialog.UpdateLayout();
                var choices=Controls<RadioButton>(dialog);
                Assert(choices.Count==2&&choices.All(x=>x.IsChecked!=true)&&!Button(dialog,"Применить").IsEnabled,"Conflict preselected or apply enabled without choice");
                var details=Controls<Expander>(dialog).Single();
                Assert(!details.IsExpanded,"Technical detail disclosed by default");
                Assert(HasTitle(dialog,local.Title),"Prominent affected reminder missing");
                var selector=Controls<ComboBox>(dialog).Single();
                Assert(selector.IsVisible&&selector.Items.Count==3&&Convert.ToString(((ComboBoxItem)selector.Items[0]).Content).Length<local.Title.Length,
                    "Multiple selector must retain compact choices rather than duplicate full heading");
                ConflictContrast(dialog,dark);
                picture(dialog,dark?"dark-default":"light-default");
                choices[0].IsChecked=true; Drain();
                Assert(Button(dialog,"Применить").IsEnabled&&choices[1].IsChecked!=true,"Valid explicit choice not applied to UI");
                ConflictContrast(dialog,dark);
                picture(dialog,dark?"dark-selected":"light-selected");
                details.IsExpanded=true; Drain(); ConflictContrast(dialog,dark);
                picture(dialog,dark?"dark-details":"light-details");
                var list=Controls<ComboBox>(dialog).Single();
                list.SelectedIndex=1; Drain();
                choices=Controls<RadioButton>(dialog);
                Assert(choices.All(x=>!x.IsEnabled)&&!Button(dialog,"Применить").IsEnabled&&!details.IsExpanded,
                    "Unavailable choice or stale selection landed in new conflict");
                Assert(Controls<TextBlock>(dialog).Any(x=>x.Text.Contains("подтверждённого облачного варианта")),"No unavailable-choice explanation");
                ConflictContrast(dialog,dark);
                picture(dialog,dark?"dark-unavailable":"light-unavailable");
                list.SelectedIndex=2; Drain();
                choices=Controls<RadioButton>(dialog);
                Assert(choices[0].IsEnabled&&choices[1].IsEnabled&&!Button(dialog,"Применить").IsEnabled&&
                    Controls<TextBlock>(dialog).Any(x=>x.Text.Contains("сохранён отдельным делом")),
                    "Verified outdated occurrence options must remain available with consequence");
                choices[1].IsChecked=true; Drain(); Assert(Button(dialog,"Применить").IsEnabled,"Cloud occurrence choice cannot be selected");
                dialog.Width=320; dialog.SizeToContent=SizeToContent.Manual; dialog.Height=440;
                ((FrameworkElement)dialog.Content).LayoutTransform=new ScaleTransform(1.25,1.25);
                Drain();dialog.UpdateLayout();
                Assert(Button(dialog,"Решить позже").IsVisible&&Button(dialog,"Применить").IsVisible,"Footer clipped in compact conflict dialog");
                picture(dialog,dark?"dark-compact-125":"light-compact-125");
                dialog.Close(); dialog=null; Drain();
                typeof(MainWindow).GetField("_reminderSyncConflictRows",Private).SetValue(w,new List<SqliteReminderStore.ReminderSyncConflictDisplay>{row});
                dialog=(Window)Call(w,"CreateReminderConflictWindow",w,dark);dialog.Show();Drain();
                Assert(Controls<ComboBox>(dialog).Single().Visibility==Visibility.Collapsed&&HasTitle(dialog,local.Title),
                    "Single conflict must not show redundant title selector");
                ConflictContrast(dialog,dark);picture(dialog,dark?"dark-single":"light-single");
                dialog.Close();dialog=null;Drain();
                typeof(MainWindow).GetField("_reminderSyncConflictRows",Private).SetValue(w,listing);
            }
        }
        finally { if(dialog!=null)dialog.Close();w.Close();Drain(); }
    }

    private static void HistoricalReviewDialogEvidence()
    {
        MainWindow w=Open(); Window dialog=null;
        try
        {
            var old=DateTime.Today.AddDays(-4).AddHours(9);
            var review=new SqliteReminderStore.ReminderSyncConflictDisplay {Kind="occurrence",RecordId="historical-review",
                SeriesId="synthetic-root",Title="Проверить документы",Original=ReminderStore.ToValue(old),OutdatedSlot=true,
                LocalState="skipped",RemoteState="snoozed",LocalDevice="fixture-local",LocalCounter=42,Device="fixture-cloud",
                HistoricalVariants=new List<SqliteReminderStore.HistoricalVariant> {
                    new SqliteReminderStore.HistoricalVariant{ObjectName="synthetic-accepted",State="skipped",Accepted=true},
                    new SqliteReminderStore.HistoricalVariant{ObjectName="synthetic-snoozed",State="snoozed",Effective=ReminderStore.ToValue(old.AddMinutes(30))},
                    new SqliteReminderStore.HistoricalVariant{ObjectName="synthetic-moved",State="moved",Effective=ReminderStore.ToValue(old.AddHours(2))}
                }};
            var diagnostic=new SqliteReminderStore.ReminderSyncConflictDisplay {Kind="diagnostic",RecordId="diagnostic",
                Title="Забрать посылку",Original=ReminderStore.ToValue(old.AddHours(1)),RemoteState="skipped",
                DiagnosticReason="unproved-history"};
            var single=new SqliteReminderStore.ReminderSyncConflictDisplay {Kind="occurrence",RecordId="single-known",
                SeriesId="synthetic-root",Title="Продать книги",Original=ReminderStore.ToValue(old.AddHours(2)),OutdatedSlot=true,
                RemoteState="skipped",LocalCounter=0,HistoricalVariants=new List<SqliteReminderStore.HistoricalVariant> {
                    new SqliteReminderStore.HistoricalVariant{ObjectName="synthetic-known",State="skipped",Accepted=false}
                }};
            var listing=new List<SqliteReminderStore.ReminderSyncConflictDisplay>{review,diagnostic,single};
            typeof(MainWindow).GetField("_reminderSyncConflictRows",Private).SetValue(w,listing);
            string path=Environment.GetEnvironmentVariable("APPSHELF_INBOX_CI_IMAGES");
            foreach(bool dark in new[]{true,false})
            {
                dialog=(Window)Call(w,"CreateReminderConflictWindow",w,dark);dialog.Show();Drain();dialog.UpdateLayout();
                var choices=Controls<RadioButton>(dialog);
                Assert(choices.Count==3&&choices.All(x=>x.IsChecked!=true)&&!Button(dialog,"Применить").IsEnabled,
                    "Historical review must present all three real variants with no preselection");
                Assert(HasTitle(dialog,review.Title)&&Controls<TextBlock>(dialog).Any(x=>x.Text.Contains("Текущее расписание не изменится")),
                    "Historical review lacks affected title or schedule preservation explanation");
                Assert(Controls<ComboBox>(dialog).Single().Items.Count==3,"Missing current unmatched diagnostic or single known action");
                if(!String.IsNullOrEmpty(path))
                {
                    Directory.CreateDirectory(path);
                    NativeConflictPicture(dialog,path,"sync-historical-review-"+(dark?"dark":"light"));
                }
                choices[2].IsChecked=true; Drain();
                Assert(Button(dialog,"Применить").IsEnabled&&choices[0].IsChecked!=true,"Historical alternate can't be selected");
                Controls<ComboBox>(dialog).Single().SelectedIndex=1;Drain();
                Assert(!Button(dialog,"Применить").IsEnabled&&Controls<RadioButton>(dialog).Count==0&&
                    Controls<TextBlock>(dialog).Any(x=>x.Text.Contains("не хватает подтверждения")||x.Text.Contains("Не хватает подтверждения")),
                    "Unproved action diagnostic must not permit invented resolution");
                if(!String.IsNullOrEmpty(path))
                    NativeConflictPicture(dialog,path,"sync-unmatched-detail-"+(dark?"dark":"light"));
                Controls<ComboBox>(dialog).Single().SelectedIndex=2;Drain();
                choices=Controls<RadioButton>(dialog);
                Assert(choices.Count==1&&choices[0].IsChecked!=true&&!Button(dialog,"Применить").IsEnabled&&
                    HasTitle(dialog,single.Title)&&Controls<TextBlock>(dialog).Any(x=>x.Text.Contains("Подтвердите его")),
                    "Single known terminal must present an explicit choice before Apply");
                choices[0].IsChecked=true;Drain();
                Assert(Button(dialog,"Применить").IsEnabled,"Single known terminal confirmation not actionable");
                if(!String.IsNullOrEmpty(path))
                    NativeConflictPicture(dialog,path,"sync-single-known-confirm-"+(dark?"dark":"light"));
                dialog.Close();dialog=null;Drain();
            }
        }
        finally {if(dialog!=null)dialog.Close();w.Close();Drain();}
    }

    public static void Run()
    {
        Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        FluentUi.Install(app);
        TodayCases();
        Case("REM-002 Inbox: native quick add, order, due conversion, backup, completion and editor", InboxNativeLifecycle);
        Case("REM-002 Inbox: whole series from real Today widget and editor, cancel/stale/repeat, same ID and retired alerts", SeriesInboxLifecycle);
        Case("REM-002 deferred ordinary editor: independent reload, actual same-item change, one conversion confirmation", DeferredReminderEditor);
        Case("REM-002 conflict dialog: explicit selection, changed fields, unavailable explanations, both themes and compact 125%", ConflictDialogEvidence);
        Case("REM-002 historical review: all actual variants, explicit selection and read-only unmatched reason; both themes", HistoricalReviewDialogEvidence);
        Case("Floating views: actual menu, shared state, optional pin, two/one/zero rows and 125/150 placement", FloatingViews);
        Case("Interaction: Add contrast and tooltip close, reminder row, keyboard focus and light floating themes", InteractionStates);
        Case("Unified icons: original Lucide vectors, uniform sizes, hit targets, states, themes and no text glyphs", UnifiedIcons);
        Assert(ConfigStore.DirectoryPath == Path.Combine(Artifacts, "AppShelf"), "Isolation failed");
        Case("Plan snooze uses effective future time and respects boundaries", delegate {
            DateTime day = new DateTime(2026, 12, 18);
            DateTime due = day.AddHours(9), now = day.AddHours(8).AddMinutes(30), target;
            Assert(MainWindow.TryReminderSnoozeTime(due, 10, now, null,
                due.AddMinutes(40), out target) && target == due.AddMinutes(10),
                "Future snooze was not relative to the selected effective time");
            Assert(!MainWindow.TryReminderSnoozeTime(due, 10, now, null,
                due.AddMinutes(30), out target), "Snooze crossed a following occurrence guard");
            Assert(!MainWindow.TryReminderSnoozeTime(day.AddHours(23).AddMinutes(40), 5, now,
                null, null, out target), "Snooze bypassed the day boundary guard");
            Assert(MainWindow.TryReminderSnoozeTime(now.AddHours(-1), 5, now, null, null, out target) &&
                target == now.AddMinutes(5), "An elapsed occurrence was not postponed relative to now");
        });
        Case("three snooze/redelivery cycles preserve identity and monthly anchor", RepeatedDelivery);
        Case("closed one-off requires a new due date and unique ID", SelectionReactivation);
        Case("delete a series including closed, moved and queued alerts after a failed save", DeleteSeriesWithAlert);
        Case("pending alerts remain actionable", CleanupOpenAlert);
        Case("REM-001 notification: independent coincident slots, refreshed title and tooltips, exact navigation and move", NotificationAuditPopup);
        Case("Sequential AppShelf occurrence actions while real cloud I/O is held, SQLite revision and exclusive guard", SequentialActionsDuringExchange);
        Case("edit preserves occurrence parentId", EditOccurrence);
        Case("quick/custom intervals, validation, cancellation and save failure", Intervals);
        Case("current views preserve stored records", CleanupScopes);
        string reminderEvidence = Environment.GetEnvironmentVariable("APPSHELF_REMINDER_MANAGEMENT_CI");
        if (!String.IsNullOrEmpty(reminderEvidence))
            Case("Reminder management: capture three real WPF views at wide and narrow sizes and the actual menu",
                delegate { ReminderManagementEvidence(reminderEvidence); });
        Case("Compact Today and Week: resize, snooze then skip only the selected occurrence", CompactPlanActions);
        Case("Main list: midnight, keyed refresh, open popup, disabled favorites and restored position", ManagedListLifecycle);
        Case("Main list: search, filters, toggles, persistence and bounds in light mode", delegate { MainListTools(false); });
        Case("Main list: search, filters, toggles, persistence and bounds in dark mode", delegate { MainListTools(true); });
        Case("Active reminders sort fired unfinished due dates before upcoming, without changing favorites or identity", ReminderAttentionOrder);
        Case("My Day: projection, rollover, empty plan, quiet time, moved slots and weekday masks", MyDayProjection);
        Case("Week: all overdue exactly once, seven days, past clamp, future navigation, dense read-only projection", WeekReadOnlyProjection);
        Case("Week wall clock DST gap and overlap preserve distinct original slot IDs", WeekWallClockDst);
        Case("Week shared fixture native 2+8 and 2+20 list/grid, local view preference and no writes", SharedWeekEvidence);
        Case("Week disclosure: contrast, empty, add and two moves, reload/scroll, grid isolation, light/dark and 125%", WeekDisclosureEvidence);
        Case("My Day: Today/Week, completion, isolation and narrow layout (RU)", delegate { MyDay(UiLanguage.Russian); });
        Case("My Day: Today/Week, completion, isolation and narrow layout (EN)", delegate { MyDay(UiLanguage.English); });
        Case("Week: reschedule, stable slot, v1 wire, atomic failure and stale protection (RU)", delegate { PlanMove(UiLanguage.Russian); });
        Case("Week: reschedule, stable slot, v1 wire, atomic failure and stale protection (EN)", delegate { PlanMove(UiLanguage.English); });
        Case("Selected-day bulk skip is bounded, atomic and refreshes Week, Today, Active and widget", ReminderSelectedDayBulkSkip);
        Case("Occurrence sync: causal and concurrent same-deadline move vs snooze without schedule rewrite", OccurrenceSameDeadlineKind);
        Case("Today: independent same-name slots, known provenance, unknown legacy and read-only details", OccurrenceProvenance);
        Case("Today: two moved occurrences plus stale series cursor do not create a third slot", OccurrenceTwoMovedSlots);
        Case("Week list/grid: date, compact scrolling, entire series vs two v1 actions (RU)", delegate { WeekPlanning(UiLanguage.Russian); });
        Case("Week list/grid: date, compact scrolling, entire series vs two v1 actions (EN)", delegate { WeekPlanning(UiLanguage.English); });
        Case("REM-001 D-C1/D-C2: actual carried Today widget rows, exact open/complete, large/empty, detached and menu groups",CompactAuditDefects);
        Case("Reminders widget: actual Add, all sizes, scroll, completion, editor, overdue, reload (RU)", delegate { WidgetDay(UiLanguage.Russian); });
        Case("Reminders widget: actual Add, all sizes, scroll, completion, editor, overdue, reload (EN)", delegate { WidgetDay(UiLanguage.English); });
        Case("Reminders widget: one-line rows, narrow to wide, hover/keyboard and exact occurrence (RU)", delegate { CompactWidgetLayout(UiLanguage.Russian); });
        Case("Reminders widget: one-line rows, narrow to wide, hover/keyboard and exact occurrence (EN)", delegate { CompactWidgetLayout(UiLanguage.English); });
        Case("compact schedules without repeat icons: eight rules, quiet time, one-offs and narrow rows (RU)", delegate { RepeatIndicators(UiLanguage.Russian); });
        Case("compact schedules without repeat icons: eight rules, quiet time, one-offs and narrow rows (EN)", delegate { RepeatIndicators(UiLanguage.English); });
        Case("adaptive panel settings order, visibility and save failure", PanelSettings);
        Case("Anti-idle footer: primary title, secondary value, live tooltip, overflow, transparency and visibility", AntiIdleIndicatorAppearance);
        Case("reminder indicator: count, full tooltip, keyboard and completion (RU, 150%)", delegate { ReminderChipToday(UiLanguage.Russian); });
        Case("reminder indicator: count, full tooltip, keyboard and completion (EN, 150%)", delegate { ReminderChipToday(UiLanguage.English); });
        Case("reminder indicator: midnight changes both count context and next slot", ReminderChipDayBoundary);
        Case("reminder indicator: SQLite updates after synthetic cloud exchange", ReminderChipReloadAfterSync);
        Case("AS-055 taskbar overdue lifecycle independent of mute and footer", TaskbarOverdueBadgeLifecycle);
        foreach (string kind in new string[] { "quick", "custom", "confirm", "alert", "week" })
            foreach (bool minimum in new bool[] { false, true })
            {
                string k = kind; bool m = minimum;
                Case("dialog bounds " + k + " minimum=" + m, delegate { DialogLayout(k, m); });
            }
        foreach (string mode in new string[] { "compact", "categories", "detailed" })
            foreach (double scale in new double[] { 1, 1.25, 1.5 })
                foreach (double width in new double[] { 510, 850 })
                {
                    string m = mode; double s = scale, size = width;
                    Case("panel " + m + " content-scale=" + s + " DIP-width=" + size,
                        delegate { PanelLayout(m, s, size); });
                }
        Console.WriteLine("Independent audit passed=" + passed + "; failed=" + failed);
        app.Shutdown();
        if (failed != 0) throw new Exception("Independent audit failures: " + failed);
    }
}
'@
    $sources += [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'TodayProbe.cs'))
    $sources += [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ReminderAlertAuditProbe.cs'))
    if ($OccurrencePair) {
        $sources += [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'OccurrencePairProbe.cs'))
    }
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateInMemory = $true
    $options.TreatWarningsAsErrors = $true
    $framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','System.Xml.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')) {
        [void]$options.ReferencedAssemblies.Add((Join-Path $framework $ref))
    }
    $result = $provider.CompileAssemblyFromSource($options, [string[]]$sources)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    "Audit artifacts: $temp"
    if ($OccurrencePair) {
        [string]$reply = Join-Path $PSScriptRoot 'fixtures\as048-android-return.jsonl'
        $result.CompiledAssembly.GetType('IndependentAudit').GetMethod('RunOccurrencePair').Invoke($null, [object[]]@($reply))
        Copy-Item -LiteralPath (Join-Path $temp 'windows-occurrences.jsonl') -Destination (Join-Path $env:RUNNER_TEMP 'windows-occurrences.jsonl')
    } else {
        $result.CompiledAssembly.GetType('IndependentAudit').GetMethod('Run').Invoke($null, @())
    }
}
finally { $provider.Dispose(); $env:APPSHELF_TEST_DATA = $previous }
