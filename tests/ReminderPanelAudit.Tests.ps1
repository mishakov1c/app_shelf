# Windows PowerShell 5.1 -STA. Independent package audit: isolated storage, no monitors,
# startup registry writes, audio, live websites, or production Program.Main.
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
    $sources = foreach ($file in @('AppShelf.cs','AppShelfExtras.cs','FluentUi.cs','Reminders.cs','SqliteReminderStore.cs','WeatherProviders.cs','BackupManager.cs','VersionInfo.cs','SiteLinks.cs','WindowsIntegration.cs','Collections.cs','CollectionsWindow.cs','AppUpdate.cs','AppUpdateWindow.cs','PluginPackages.cs','PluginManagerWindow.cs','PluginProtocol.cs','PluginRuntime.cs','PluginWidgetView.cs')) {
        $text = [IO.File]::ReadAllText((Join-Path $root $file))
        if ($file -eq 'AppShelf.cs') {
            $anchor = 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf"'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Isolation anchor missing.' }
            $text = $text.Replace($anchor, 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"')
            $text = $text.Replace('if (_weatherTimer == null) StartMonitors();', '')
            $anchor = 'ContextMenu addMenu = new ContextMenu();'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Add menu boundary missing.' }
            $text = $text.Replace($anchor, $anchor + ' IndependentAudit.AddMenu = addMenu; IndependentAudit.AddButton = add;')
            $pattern = 'MessageBox.Show\(this, title \+ "\\n\\n" \+ error.Message \+\s*UiLanguage\.T\("[^"\r\n]*", "[^"\r\n]*"\) \+ ConfigStore.LogPath, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error\);'
            if ([regex]::Matches($text, $pattern).Count -ne 1) { throw 'Config error boundary missing.' }
            $text = [regex]::Replace($text, $pattern, 'IndependentAudit.Errors++;')
            $settingsAnchor = 'bool? savedSettings = dialog.ShowDialog();'
            if ($text.Split(@($settingsAnchor), [StringSplitOptions]::None).Length -ne 2) {
                throw 'Settings modal boundary missing.'
            }
            $text = $text.Replace($settingsAnchor, 'bool? savedSettings = IndependentAudit.Modal(dialog);')
        }
        if ($file -eq 'Reminders.cs') {
            $text = $text.Replace('DateTime.Now', 'IndependentAudit.Now')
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
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppShelf;

public static class IndependentAudit
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int passed, failed;
    public static int Errors;
    public static DateTime Now = DateTime.Now;
    public static ContextMenu AddMenu;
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
    private static MainWindow Open(string language = UiLanguage.Russian, bool canvas = false, bool seed = true)
    {
        if (seed)
        {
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
        if (tray != null) { tray.Dispose(); typeof(MainWindow).GetField("_trayIcon", Private).SetValue(w, null); }
        w.ShowActivated = false;
        w.Show(); Drain();
        return w;
    }
    private static void Picture(Window w, string name)
    {
        w.UpdateLayout();
        FrameworkElement view = (FrameworkElement)VisualTreeHelper.GetParent((FrameworkElement)w.Content);
        RenderTargetBitmap bmp = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),
            (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        DrawingVisual drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
        {
            context.DrawRectangle(w.Background, null, new Rect(view.RenderSize));
            VisualBrush brush = new VisualBrush(view) { ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(view.RenderSize) };
            context.DrawRectangle(brush, null, new Rect(view.RenderSize));
        }
        bmp.Render(drawing);
        PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (FileStream stream = File.Create(Path.Combine(Artifacts, name + ".png"))) encoder.Save(stream);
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
        catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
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
            Click(Button(list, UiLanguage.T("Активные", "Active")));
            StackPanel rows = (StackPanel)Get(w, "_remindersList");
            Assert(rows.Children.Count == 10 && RepeatIcons(rows).Count == 8, "Unexpected number of recurrence markers");
            foreach (double scale in new[] { 1.0, 1.5 })
            {
                list.Width = (scale == 1 ? 680 : list.MinWidth) * scale;
                list.Height = 440 * scale;
                ((FrameworkElement)list.Content).LayoutTransform = new ScaleTransform(scale, scale);
                Drain(); list.UpdateLayout();
                foreach (Border card in rows.Children)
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
                    string expected = UiLanguage.T("Повтор: ", "Repeat: ") + rule;
                    Image icon = icons[0];
                    var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(icon);
                    Assert(icons.Count == 1 && icon.Source is DrawingImage && icon.Source.IsFrozen && icon.IsVisible &&
                        icon.ActualWidth >= 14 && icon.ActualHeight >= 14 && !icon.Focusable && icon.IsHitTestVisible &&
                        (string)icon.ToolTip == expected && peer != null && peer.GetName() == expected,
                        "Repeat icon missing or inaccessible: " + item.Id);
                    TextBlock summary = labels.Find(t => t.Text.Contains(" · " + rule));
                    Assert(summary != null && summary.TextWrapping == TextWrapping.Wrap, "Missing visible schedule");
                    Rect marker = icon.TransformToAncestor(card).TransformBounds(new Rect(icon.RenderSize));
                    Rect text = summary.TransformToAncestor(card).TransformBounds(new Rect(summary.RenderSize));
                    Assert(marker.Right <= text.Left && text.Right <= card.ActualWidth && text.Bottom <= card.ActualHeight,
                        "Repeat icon or label overlapped/clipped");
                    if (item.Repeat == "hourly" && scale > 1)
                        Assert(title.ActualHeight > title.FontSize * 2 && title.TextTrimming == TextTrimming.None,
                            "Long title did not wrap");
                    foreach (Button b in Controls<Button>(card))
                        Assert(b.TranslatePoint(new Point(), card).X >= text.Right - 0.5, "Schedule overlaps an action");
                }
                ButtonsInside(list);
            }
            Click(Button(list, UiLanguage.T("История", "History")));
            Assert(HasTitle(list, history.Title) && RepeatIcons(rows).Count == 0, "History slot treated as live series");
            Click(Button(list, UiLanguage.T("Активные", "Active")));
            Assert(RepeatIcons(rows).Count == 8 && File.ReadAllText(ReminderStore.FilePath) == before,
                "Rebuilding the list lost markers or changed data");
        }
        finally { w.Close(); }
    }
    private static void MyDayProjection()
    {
        DateTime day = new DateTime(2026, 12, 14); // Monday
        ReminderDocument doc = new ReminderDocument { HistoryStartedLocal = ReminderStore.ToValue(day.AddDays(-7)) };
        var empty = MainWindow.BuildReminderPlan(doc, day, null);
        Assert(empty.Days.Count == 1 && empty.Overdue.Count == 0 && !empty.Days[0].Percent.HasValue,
            "An empty plan must not be reported as 0%");
        var week = MainWindow.BuildReminderPlan(doc, day, day.AddDays(6));
        Assert(week.Days.Count == 7 && week.Days[0].Date == day && week.Days[6].Date == day.AddDays(6) &&
            week.Days.TrueForAll(d => !d.Percent.HasValue), "Week must be Monday through Sunday");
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
        Assert(plan.Days[0].Slots.Count == 1 && plan.Days[0].Percent == 0 && plan.Days[0].Slots[0].Expected.Id == repeat.Id,
            "Overdue or disabled task counted in today's percentage");
        ReminderItem done = Item("done", false, "once", day.AddHours(10));
        done.TaskCompleted = true;
        ReminderItem missed = Item("missed", false, "once", day.AddHours(10));
        missed.TaskCompleted = false; missed.TaskSkipped = true; missed.SkipReason = "manual";
        rolled.Reminders.AddRange(new[] { missed, done });
        plan = MainWindow.BuildReminderPlan(rolled, day, null);
        Assert(plan.Days[0].Percent == 33 && plan.Days[0].Completed == 1 && plan.Days[0].Slots.Count == 3 &&
            plan.Days[0].Slots[0].Completed && plan.Days[0].Slots[1].Skipped, "Skipped/same-time result or order incorrect");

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
            selectedWeek.Days[0].Percent == 0 && selectedWeek.Days[2].Percent == 0, "Weekday mask ignored");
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
    private static ContextMenu OpenPlanMenu(Window list, string task)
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
    private static void PlanCommand(Window list, string task, string id, string caption = null)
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
                UiLanguage.T("Выбрано", "Selected") && PlanControl<TextBlock>(list, "progress").Text == UiLanguage.T("Нет дел", "No tasks"),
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
            Live(w).HistoryStartedLocal = ReminderStore.ToValue(day.AddDays(-7));
            Live(w).Reminders.AddRange(new[] { once, daily, future, late, another, yesterday });
            ReminderStore.Save(Live(w));
            string before = File.ReadAllText(ReminderStore.FilePath);
            Call(w, "UpdateReminderList"); Drain();
            Assert(PlanControl<TextBlock>(list, "progress").Text == "0 / 2 · 0%" && HasTitle(list, late.Title) &&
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
                (System.Windows.Automation.AutomationProperties.GetAutomationId(b) ?? "").StartsWith("plan-day-", StringComparison.Ordinal)).Count == 7 &&
                DayRows(list, "20261214").IsVisible && !HasTitle(list, future.Title), "Wrong initial day");
            StackPanel rail = PlanControl<StackPanel>(list, "rail");
            Assert(rail.Children.Count == 7 && Controls<System.Windows.Shapes.Ellipse>(rail).Count == 0,
                "Missing compact sidebar rows or old progress rings still present");
            double edge = 0;
            foreach (Button dateButton in rail.Children)
            {
                Rect cell = dateButton.TransformToAncestor(rail).TransformBounds(new Rect(dateButton.RenderSize));
                Assert(cell.Top >= edge - 0.5 && cell.Left < 1 && cell.Right <= rail.ActualWidth + 0.5 &&
                    cell.Width >= 66 && cell.Height >= 32 && dateButton.Focusable && dateButton.IsEnabled,
                    "Week sidebar overlaps or clips at narrow 150%: " + cell);
                edge = cell.Bottom;
            }
            Assert(System.Windows.Automation.AutomationProperties.GetItemStatus(
                PlanControl<Button>(list, "day-20261214", today)) == UiLanguage.T("Выбрано", "Selected"),
                "Current day not selected by default");
            ButtonsInside(list);
            Click(PlanControl<Button>(list, "next"));
            Assert(PlanControl<Button>(list, "day-20261221") != null, "Next week missing");
            Click(PlanControl<Button>(list, "prev"));
            Click(PlanControl<Button>(list, "prev"));
            Assert(PlanControl<Button>(list, "day-20261207") != null, "Previous week missing");
            Click(PlanControl<Button>(list, "current"));
            Assert(File.ReadAllText(ReminderStore.FilePath) == before && Get(w, "_reminderAlertWindow") == null &&
                ((List<string>)Get(w, "_pendingReminderIds")).Count == 0, "Browsing generated deliveries or wrote reminders");
            typeof(MainWindow).GetField("_remindersCanSave", Private).SetValue(w, false);
            Call(w, "UpdateReminderList"); Drain();
            Assert(!PlanControl<CheckBox>(list, "check", daily.Title).IsEnabled, "Read-only plan exposed a live check");
            typeof(MainWindow).GetField("_remindersCanSave", Private).SetValue(w, true);
            Call(w, "UpdateReminderList"); Drain();
            viewport.ScrollToTop(); Drain();
            Picture(list, "myday-week-" + language);

            Click(PlanControl<Button>(list, "day-20261215"));
            CheckBox tomorrow = PlanControl<CheckBox>(DayRows(list, "20261215"), "check", daily.Title);
            Mark(tomorrow);
            string id = ReminderStore.OccurrenceId(daily, day.AddDays(1).AddHours(9));
            ReminderItem child = Live(w).Reminders.Find(x => x.Id == id);
            Assert(child != null && child.TaskCompleted == true && child.ParentId == daily.Id &&
                daily.Active && daily.DueLocal == ReminderStore.ToValue(day.AddHours(9)) &&
                daily.ExcludedSlots.Length == 1 && daily.ExcludedSlots[0] == child.DueLocal &&
                PlanControl<CheckBox>(DayRows(list, "20261215"), "check", daily.Title).IsChecked == true &&
                HasTitle(list, future.Title) && !HasTitle(list, once.Title), "Tuesday details or isolated status lost");
            Assert(System.Windows.Automation.AutomationProperties.GetItemStatus(PlanControl<Button>(list,
                "day-20261214", today)) == "" && System.Windows.Automation.AutomationProperties.GetItemStatus(
                PlanControl<Button>(list, "day-20261215")) == UiLanguage.T("Выбрано", "Selected"),
                "Current and selected day conflated");
            Click(PlanControl<Button>(list, "day-20261214"));
            Assert(PlanControl<CheckBox>(DayRows(list, "20261214"), "check", daily.Title).IsChecked == false,
                "Checking Tuesday also completed Monday");
            Click(PlanControl<Button>(list, "day-20261215"));
            Assert(PlanControl<Button>(list, "day-20261215", "1 / 2 · 50%") != null, "Wrong Tuesday percentage");
            Mark(PlanControl<CheckBox>(DayRows(list, "20261215"), "check", daily.Title));
            Assert(child.Active && !ReminderStore.IsTaskClosed(child) &&
                Controls<CheckBox>(DayRows(list, "20261215")).Count == 2, "Undo duplicated or dropped a future slot");

            Click(Button(list, today));
            Mark(PlanControl<CheckBox>(list, "check", late.Title));
            PlanCommand(list, another.Title, "skip", UiLanguage.T("Пропустить напоминание", "Skip reminder"));
            Assert(late.TaskCompleted == true && late.SkipReason == null && late.DueLocal == ReminderStore.ToValue(day.AddDays(-1).AddHours(10)) &&
                another.TaskSkipped && another.SkipReason == "manual" && !HasTitle(list, late.Title) && !HasTitle(list, another.Title) &&
                PlanControl<TextBlock>(list, "progress").Text == "0 / 2 · 0%", "Overdue status or attribution incorrect");
            using (FileStream locked = new FileStream(ReminderStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int errors = Errors;
                Mark(PlanControl<CheckBox>(list, "check", once.Title));
                Assert(Errors == errors + 1 && once.Active && PlanControl<CheckBox>(list, "check", once.Title).IsChecked == false,
                    "Failed save left a phantom check");
            }
            Mark(PlanControl<CheckBox>(list, "check", once.Title));
            Assert(PlanControl<TextBlock>(list, "progress").Text == "1 / 2 · 50%" && !HasTitle(list, once.Title),
                "One-off was not moved into the collapsed results");
            Click(PlanControl<Button>(list, "done"));
            Mark(PlanControl<CheckBox>(list, "check", once.Title));
            Assert(once.Active && PlanControl<TextBlock>(list, "progress").Text == "0 / 2 · 0%", "Could not undo a one-off");
            var snapshot = MainWindow.BuildReminderPlan(Live(w), day, null).Days[0].Slots[0];
            Mark(PlanControl<CheckBox>(list, "check", daily.Title));
            Assert(daily.DueLocal == ReminderStore.ToValue(day.AddDays(2).AddHours(9)) && child.Active && daily.Active &&
                PlanControl<TextBlock>(list, "progress").Text == "1 / 2 · 50%", "Series advanced past the wrong occurrence");
            Assert(!(bool)Call(w, "ApplyReminderTaskActionsCore", new[] { snapshot.Expected }, "complete", DateTime.MinValue,
                true, snapshot), "Stale click completed the next slot");
            var oldDay = MainWindow.BuildReminderPlan(Live(w), day, null).Days[0].Slots.Find(s => s.Expected.Id == once.Id);
            Now = Now.AddDays(1);
            Assert(!(bool)Call(w, "ApplyReminderTaskActionsCore", new[] { oldDay.Expected }, "complete", DateTime.MinValue,
                true, oldDay) && once.Active, "Click from yesterday was accepted");
            Now = Now.AddDays(-1);
            Mark(PlanControl<CheckBox>(list, "check", once.Title));
            Assert(PlanControl<TextBlock>(list, "progress").Text == "2 / 2 · 100%", "Completion total wrong");
            Click(Button(list, UiLanguage.T("Активные", "Active")));
            Assert(HasTitle(list, future.Title) && !HasTitle(list, once.Title), "Could not return to the existing list");
            list.Close(); Call(w, "ToggleBottomModuleWindow", "reminders"); Drain();
            list = (Window)Get(w, "_remindersWindow");
            string warning; bool safe;
            var persisted = ReminderStore.Load(out warning, out safe);
            Assert(safe && persisted.Reminders.Find(x => x.Id == id).Active &&
                PlanControl<TextBlock>(list, "progress").Text == "2 / 2 · 100%" &&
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
            missed.TaskCompleted = false; missed.TaskSkipped = true; missed.SkipReason = "dayEnded";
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
            string onceMove = UiLanguage.T("Перенести напоминание", "Reschedule reminder");
            string oneOccurrence = UiLanguage.T("Перенести это срабатывание", "Reschedule this occurrence");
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
            Assert(Errors == errors + 1 && late.TaskSkipped && !late.Active && File.ReadAllText(ReminderStore.FilePath) == before,
                "Failed move changed memory or storage");
            modal = delegate(Window dialog) { SetMove(dialog, target); };
            PlanCommand(list, late.Title, "move", onceMove);
            Assert(late.Active && !late.TaskSkipped && late.SkipReason == null && late.MovedByUser &&
                late.OriginalDueLocal == ReminderStore.ToValue(initial) && late.DueLocal == ReminderStore.ToValue(target) &&
                !HasTitle(list, late.Title), "One-off was not rearmed at the chosen date/time");
            Click(Button(list, UiLanguage.T("Неделя", "Week")));
            Click(PlanControl<Button>(list, "prev"));
            Click(PlanControl<Button>(list, "day-20261212"));
            ContextMenu historical = OpenPlanMenu(list, manual.Title);
            Assert(HasTitle(list, manual.Title) && PlanMenuItem(historical, "move") == null &&
                PlanMenuItem(historical, "restore") != null,
                "Manual skip was silently revived");
            historical.IsOpen = false;
            Click(PlanControl<Button>(list, "day-20261213"));
            var slot = MainWindow.BuildReminderPlan(Live(w), day, initial.Date).Days[6].Slots[0];
            PlanCommand(list, missed.Title, "move", oneOccurrence);
            Assert(missed.Active && missed.TaskCompleted == false && !missed.TaskSkipped && missed.MovedByUser &&
                missed.DueLocal == ReminderStore.ToValue(target) && missed.OriginalDueLocal == ReminderStore.ToValue(initial) &&
                missed.Id == ReminderStore.OccurrenceId(series, initial) && series.SameState(original) &&
                manual.SameState(preserved) && Live(w).Reminders.Count == 4, "Changed another slot or the series");
            Assert(!(bool)Call(w, "ApplyReminderTaskActionsCore", new[] { slot.Expected }, "reschedule", target.AddMinutes(1),
                true, slot) && missed.DueLocal == ReminderStore.ToValue(target), "Stale move succeeded");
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
            PlanCommand(list, series.Title, "move", oneOccurrence);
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
            Button monday = PlanControl<Button>(list, "day-20261214");
            monday.Focus();
            KeyEventArgs down = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(monday), 0, Key.Down)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            monday.RaiseEvent(down);
            Drain();
            Button selectedDay = PlanControl<Button>(list, "day-20261215");
            Assert(down.Handled && DayRows(list, "20261215").IsVisible &&
                Object.ReferenceEquals(FocusManager.GetFocusedElement(FocusManager.GetFocusScope(selectedDay)), selectedDay),
                "Down did not select and restore focus in the sidebar");
            Assert(PlanControl<TextBlock>(list, "date").FontSize >= 20 && File.ReadAllText(ReminderStore.FilePath) == unmodified,
                "Selecting a day wrote to the store or lacks its large date");

            var scroll = (ScrollViewer)Get(w, "_reminderScroll");
            var railHost = (ScrollViewer)Get(w, "_weekRailHost");
            Button add = PlanControl<Button>(list, "add-selected");
            foreach (double scale in new[] { 1.25, 1.5 })
            {
                list.Width = 900; list.Height = 600;
                ((FrameworkElement)list.Content).LayoutTransform = new ScaleTransform(scale, scale);
                Drain(); list.UpdateLayout();
                var rail = PlanControl<StackPanel>(list, "rail");
                Assert(railHost.TransformToAncestor((Visual)list.Content).TransformBounds(new Rect(railHost.RenderSize)).Right <
                    scroll.TransformToAncestor((Visual)list.Content).TransformBounds(new Rect(scroll.RenderSize)).Left &&
                    rail.Children.Count == 7 && scroll.ScrollableHeight > 0, "Fixed rail and independently scrolling list missing");
                double left = railHost.VerticalOffset;
                scroll.ScrollToBottom(); Drain();
                Assert(scroll.VerticalOffset > 0 && railHost.VerticalOffset == left && add.IsVisible,
                    "Scrolling the selected day displaced the sidebar or the add action");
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
            Picture(list, "planning-week-sidebar-" + language);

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
                Assert(editor.Title.EndsWith(UiLanguage.T("Редактировать серию", "Edit series")) &&
                    Controls<DatePicker>(editor).Find(p => p.Name == "ReminderDate").SelectedDate == day &&
                    (string)((ComboBoxItem)Controls<ComboBox>(editor).Find(b => b.Name == "ReminderRepeat").SelectedItem).Tag == "daily",
                    "Edit series opened the selected occurrence instead of the entire rule");
                Click(Button(editor, UiLanguage.T("Отмена", "Cancel")));
            };
            PlanCommand(list, series.Title, "edit-series", UiLanguage.T("Редактировать серию", "Edit series"));
            modal = delegate(Window editor)
            {
                Assert(editor.Title.EndsWith(UiLanguage.T("Изменить напоминание", "Edit reminder")) &&
                    Controls<DatePicker>(editor).Find(p => p.Name == "ReminderDate").SelectedDate == tuesday,
                    "One-off opened a series editor");
                Click(Button(editor, UiLanguage.T("Отмена", "Cancel")));
            };
            PlanCommand(list, once.Title, "edit", UiLanguage.T("Редактировать напоминание", "Edit reminder"));

            string move = UiLanguage.T("Перенести это срабатывание", "Reschedule this occurrence");
            modal = delegate(Window editor)
            {
                Assert(Controls<DatePicker>(editor)[0].SelectedDate == tuesday, "The later slot was not preselected");
                SetMove(editor, tuesday.AddHours(9));
            };
            PlanCommand(list, series.Title, "move", move);
            Assert(series.SameState(original) && doc.Reminders.Find(x => x.ParentId == series.Id) == null,
                "Confirming an unchanged future time detached a slot");
            DateTime target = thursday.AddHours(17).AddMinutes(35);
            modal = delegate(Window editor) { SetMove(editor, target); };
            PlanCommand(list, series.Title, "move", move);
            string movedId = ReminderStore.OccurrenceId(series, tuesday.AddHours(9));
            ReminderItem moved = doc.Reminders.Find(x => x.Id == movedId);
            Assert(moved != null && moved.Active && moved.OriginalDueLocal == ReminderStore.ToValue(tuesday.AddHours(9)) &&
                moved.DueLocal == ReminderStore.ToValue(target) && moved.ParentId == series.Id &&
                !HasTitle(list, series.Title) && series.DueLocal == original.DueLocal,
                "Future move changed the series cursor or left the original future slot in the list");
            Click(PlanControl<Button>(list, "day-20261216"));
            PlanCommand(list, series.Title, "skip", UiLanguage.T("Пропустить это срабатывание", "Skip this occurrence"));
            string skippedId = ReminderStore.OccurrenceId(series, wednesday.AddHours(9));
            ReminderItem skipped = doc.Reminders.Find(x => x.Id == skippedId);
            Assert(skipped != null && skipped.TaskSkipped && skipped.SkipReason == "manual" &&
                skipped.OriginalDueLocal == ReminderStore.ToValue(wednesday.AddHours(9)) &&
                ReminderSyncSeries.Project(series).Encode() == schema && series.ExcludedSlots.Length == 2,
                "Skipping the selected future date changed the public series rule");
            Assert(Controls<CheckBox>(DayRows(list, "20261216")).Count == 0,
                "Skipped occurrence still has a hot completion check");
            CheckPlanningWire(original, series, moved, skipped, language);

            Click(PlanControl<Button>(list, "day-20261217"));
            Assert(Controls<CheckBox>(DayRows(list, "20261217")).Count == 2 &&
                Get(w, "_reminderAlertWindow") == null &&
                ((List<string>)Get(w, "_pendingReminderIds")).Count == 0, "Another Thursday slot was lost or an alert replayed");
            Click(PlanControl<Button>(list, "prev"));
            Assert(!PlanControl<Button>(list, "add-selected").IsEnabled,
                "The planner allows creating in a past date without changing that date explicitly");
        }
        finally { modal = null; if (w != null) w.Close(); Now = previous; }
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
                WidgetControl<TextBlock>(card, "progress").Text == UiLanguage.T("Нет дел", "No tasks"),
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
            Assert(checks.Count == 17 && ((string)checks[0].ToolTip).Contains(daily.Title) &&
                ((string)checks[1].ToolTip).Contains("10:01") && ((string)checks[16].ToolTip).Contains("10:16") &&
                WidgetControl<TextBlock>(card, "progress").Text == "1 / 19 · 5%" &&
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
                    Rect r = button.TransformToAncestor(card).TransformBounds(new Rect(button.RenderSize));
                    Assert(button.Focusable && button.IsEnabled && r.Left >= -0.5 && r.Top >= -0.5 && r.Width >= 18 &&
                        r.Bottom <= card.ActualHeight + 0.5 && r.Right <= card.ActualWidth + 0.5,
                        "Clipped reminder widget command " + button.ToolTip + " " + r + " in " + card.RenderSize);
                }
            }
            var viewport = WidgetControl<ScrollViewer>(card, "list");
            Assert(viewport.ScrollableHeight > 0 && viewport.ViewportHeight > 30, "List cannot scroll");
            viewport.ScrollToBottom(); Drain();
            Assert(viewport.VerticalOffset > 0 && Controls<CheckBox>(card).Count == 17, "Last task unreachable");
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
                Mark(Controls<CheckBox>(card)[0]);
                Assert(Errors == errors + 1 && Controls<CheckBox>(card).Count == 17 &&
                    Controls<CheckBox>(card)[0].IsChecked != true, "Failed widget save left a phantom check");
            }
            Mark(Controls<CheckBox>(card)[0]);
            Assert(daily.Active && daily.DueLocal == ReminderStore.ToValue(day.AddDays(1).AddHours(9)) &&
                Controls<CheckBox>(card).Count == 16 && WidgetControl<TextBlock>(card, "progress").Text == "2 / 19 · 11%",
                "Widget completed a whole series or failed to refresh");
            Click(WidgetControl<Button>(card, "open"));
            var list = (Window)Get(w, "_remindersWindow");
            Assert(PlanControl<TextBlock>(list, "progress").Text == "2 / 19 · 11%" && !HasTitle(list, "Audit overdue-1"),
                "Window and widget plans diverged");
            Click(Button(list, UiLanguage.T("Активные", "Active")));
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
            Assert(Controls<CheckBox>(card).Count == 17 &&
                ((string)Controls<CheckBox>(card)[0].ToolTip).Contains("Widget quick add") &&
                WidgetControl<TextBlock>(card, "progress").Text == "2 / 20 · 10%",
                "Quick add didn't use the main editor");
            w.Close(); w = Open(language, true, false); Drain();
            ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
            card = ReminderCard(ws);
            Assert(ws.CaptureLayout()[0].Widgets[0].Size == "quarter" &&
                Controls<CheckBox>(card).Count == 17 && WidgetControl<TextBlock>(card, "progress").Text == "2 / 20 · 10%",
                "Restart lost placement, size or persisted tasks");
            Now = day.AddDays(1).AddHours(7);
            Call(w, "ProcessReminderTick"); Drain();
            Assert(WidgetControl<TextBlock>(card, "progress").Text == "0 / 1 · 0%" &&
                Controls<CheckBox>(card).Count == 1 && Get(w, "_reminderAlertWindow") == null,
                "Closed-window day rollover is stale or replayed an alert");
            var host = Controls<ContentControl>(ws.CanvasCards()[0].Value).Find(x => Object.ReferenceEquals(x.Content, card));
            MenuItemByName(host.ContextMenu, UiLanguage.T("Убрать виджет", "Remove widget")).RaiseEvent(
                new RoutedEventArgs(MenuItem.ClickEvent)); Drain();
            Assert(!ws.HasWidgets && Live(w).Reminders.Exists(r => r.Id == daily.Id && r.Active),
                "Removing the widget touched the reminder");
        }
        finally { modal = null; if (w != null) w.Close(); Now = previous; }
    }
    private static void SelectionReactivation()
    {
        MainWindow w = Open();
        try
        {
            ReminderItem item = Item("selected", false, "once", Now.AddMinutes(-1));
            Live(w).Reminders.Add(item); ReminderStore.Save(Live(w));
            Call(w, "ShowRemindersWindow");
            Window list = (Window)Get(w, "_remindersWindow");
            Click(Button(list, "Активные"));
            Assert(!HasTitle(list, item.Title), "Completed task visible in active list");
            Click(Button(list, "История"));
            Assert(HasTitle(list, item.Title), "Completed task missing in history");
            Assert((bool)Call(w, "ApplyReminderTaskActions", new ReminderItem[] { item.Copy() }, "restore", DateTime.MinValue),
                "Restore failed");
            Assert(!HasTitle(list, item.Title), "Restored task remained in history");
            Assert((bool)Call(w, "ApplyReminderTaskActions", new ReminderItem[] { item.Copy() }, "reschedule", Now.AddMinutes(10)),
                "Reschedule failed");
            Click(Button(list, "Активные"));
            Assert(HasTitle(list, item.Title) && Live(w).Reminders.Contains(item) && item.Active, "Active occurrence lost");
        }
        finally { w.Close(); }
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
                Click(Button(alert, minutes == 60 ? "1 ч." : minutes + " мин."));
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
        MainWindow w = Open();
        try
        {
            Live(w).Reminders.Add(Item("daily", true, "daily", DateTime.Now.AddMinutes(-1)));
            ReminderStore.Save(Live(w)); Call(w, "CheckDueReminders");
            Window alert = (Window)Get(w, "_reminderAlertWindow");
            Call(w, "ShowRemindersWindow");
            Window list = (Window)Get(w, "_remindersWindow");
            Click(Button(list, "История"));
            Assert(!HasTitle(list, Live(w).Reminders[1].Title), "Pending occurrence appears as history");
            Click(Button(alert, "10 мин."));
            Assert(Get(w, "_reminderAlertWindow") == null && Live(w).Reminders.Count == 2 &&
                Live(w).Reminders[1].Active, "Cleanup broke snooze in the open alert");
        }
        finally { w.Close(); }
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
            Button activeNav = Button(list, "Активные"), historyNav = Button(list, "История");
            Assert(System.Windows.Automation.AutomationProperties.GetItemStatus(Button(list, "Сегодня")) == "Выбрано",
                "Today must open first");
            Click(activeNav);
            Assert(activeNav.IsEnabled && historyNav.IsEnabled &&
                System.Windows.Automation.AutomationProperties.GetItemStatus(activeNav)=="Выбрано" &&
                System.Windows.Automation.AutomationProperties.GetItemStatus(historyNav)==String.Empty &&
                activeNav.BorderBrush!=historyNav.BorderBrush,"Active navigation styling");
            Button refresh = Controls<Button>(list).Find(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="Обновить");
            Assert(refresh!=null && refresh.Content is System.Windows.Shapes.Path,"Compact refresh action missing");
            list.Width=680; list.UpdateLayout(); Drain();
            WrapPanel actions = (WrapPanel)LogicalTreeHelper.GetParent(refresh);
            Assert(Grid.GetRow(actions)==0,"Wide toolbar should share a row");
            Assert(HasTitle(list, "Audit future") && HasTitle(list, "Audit parent") &&
                !HasTitle(list, "Audit old") && !HasTitle(list, "Audit skipped"), "Active filter incorrect");
            Click(Button(list, "История"));
            Assert(activeNav.IsEnabled && historyNav.IsEnabled &&
                System.Windows.Automation.AutomationProperties.GetItemStatus(historyNav)=="Выбрано" &&
                System.Windows.Automation.AutomationProperties.GetItemStatus(activeNav)==String.Empty &&
                historyNav.BorderBrush!=activeNav.BorderBrush,"History navigation styling");
            Assert(Button(list,"+  Добавить").Visibility==Visibility.Collapsed,"History exposed add");
            list.Width=list.MinWidth; list.UpdateLayout(); Drain();
            Assert(Grid.GetRow(actions)==1,"Narrow history toolbar must wrap");
            ButtonsInside(list);
            list.Width=680;list.UpdateLayout();Drain();
            Assert(Grid.GetRow(actions)==0,"Toolbar did not return to wide layout");
            Assert(HasTitle(list, "Audit old") && HasTitle(list, "Audit skipped") &&
                !HasTitle(list, "Audit future"), "History filter incorrect");
            Assert(!Controls<Button>(list).Exists(delegate(Button b) { return Convert.ToString(b.Content) == "×" ||
                Convert.ToString(b.Content).StartsWith("Очистить") || Convert.ToString(b.Content).StartsWith("Удалить"); }),
                "History exposes deletion");
            ComboBox scope = Controls<ComboBox>(list)[0];
            scope.SelectedIndex = 1; Drain();
            Assert(HasTitle(list, "Audit old") && !HasTitle(list, "Audit skipped"), "Completed filter incorrect");
            scope.SelectedIndex = 2; Drain();
            Assert(!HasTitle(list, "Audit old") && HasTitle(list, "Audit skipped"), "Skipped filter incorrect");
            list.Close(); Call(w, "ShowRemindersWindow");
            list = (Window)Get(w, "_remindersWindow");
            Assert(System.Windows.Automation.AutomationProperties.GetItemStatus(Button(list, "Сегодня")) == "Выбрано",
                "Window did not reopen on Today");
            Click(Button(list, "Активные"));
            Assert(HasTitle(list, "Audit future") && !HasTitle(list, "Audit skipped"), "Window lost active tasks on reopen");
            Assert(Live(w).Reminders.Count == 4 && File.ReadAllText(ReminderStore.FilePath) == before,
                "Browsing changed history on disk");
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
                ListBox favorites = Controls<ListBox>(d)[0];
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
                foreach (ListBoxItem row in Controls<ListBox>(d)[0].Items)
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
            else if (kind == "custom") Call(w, "ShowCustomSnoozeInterval", w);
            else if (kind == "history")
            {
                Call(w, "ShowRemindersWindow");
                Window history = (Window)Get(w, "_remindersWindow");
                Click(Button(history, "История"));
                if (minimum) { history.Width = history.MinWidth; history.Height = history.MinHeight; }
                Drain(); Picture(history, kind + (minimum ? "-minimum" : "-default")); ButtonsInside(history);
            }
            else if (kind == "confirm") Call(w, "ConfirmReminderAction", w,
                "Удалить напоминание «" + new string('Ж', 200) + "»?", "Удалить");
            else
            {
                for (int i = 0; i < 5; i++)
                {
                    ReminderItem item = Item("alert-" + i, true, "once", DateTime.Now.AddMinutes(-1));
                    item.Title = new string('Ж', 100); Live(w).Reminders.Add(item);
                }
                ReminderStore.Save(Live(w)); Call(w, "CheckDueReminders");
                Window alert = (Window)Get(w, "_reminderAlertWindow");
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
            Rect muteBounds = mute.TransformToAncestor(border).TransformBounds(new Rect(mute.RenderSize));
            Rect stripBounds = strip.TransformToAncestor(border).TransformBounds(new Rect(strip.RenderSize));
            Assert(muteBounds.Left >= -0.5 && muteBounds.Right <= border.ActualWidth + 0.5 &&
                muteBounds.Top >= -0.5 && muteBounds.Bottom <= border.ActualHeight + 0.5 &&
                stripBounds.Right <= muteBounds.Left + 0.5 && border.ActualHeight <= 42.5,
                "Mute clipped, overlapping indicators or expanding footer");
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
    private static void ReminderChipShowsNearest()
    {
        MainWindow w = Open();
        try
        {
            TextBlock chip = (TextBlock)Get(w, "_remindersChipText");
            Assert(chip.Text == "Нет напоминаний", "Empty reminders chip should say 'Нет напоминаний'");
            Assert(chip.TextWrapping == TextWrapping.Wrap && chip.MaxWidth <= 310,
                "Detailed reminder chip must wrap long text");

            DateTime baseDate = Now.Date.AddDays(4).AddHours(9).AddMinutes(30);
            ReminderItem later = Item("later", true, "once", baseDate.AddHours(5));
            later.Title = "Позднее напоминание";
            ReminderItem nearest = Item("closest", true, "monthly", baseDate);
            nearest.Title = "Оплатить кладовую и сохранить квитанцию";
            ReminderItem inactive = Item("inactive", false, "once", baseDate.AddDays(-2));
            inactive.Title = "Неактивное напоминание";
            ReminderItem invalid = Item("invalid", true, "once", baseDate.AddDays(-3));
            invalid.DueLocal = "bad-date";
            Live(w).Reminders.AddRange(new ReminderItem[] { later, inactive, invalid, nearest });
            Call(w, "UpdateReminderChip");
            Assert(chip.Text == nearest.Title + " · " + baseDate.ToString("dd.MM HH:mm", CultureInfo.CurrentCulture),
                "Reminder chip did not show nearest active title and date");
            Assert(!chip.Text.StartsWith("Напоминания:", StringComparison.Ordinal),
                "Reminder chip still shows the old count prefix");

            nearest.Active = false;
            Call(w, "UpdateReminderChip");
            Assert(chip.Text == later.Title + " · " + baseDate.AddHours(5).ToString("dd.MM HH:mm", CultureInfo.CurrentCulture),
                "Reminder chip failed to update after the nearest reminder was disabled");

            later.Active = false;
            Call(w, "UpdateReminderChip");
            Assert(chip.Text == "Нет напоминаний", "No active reminders should display empty state");
        }
        finally { w.Close(); }
    }
    public static void Run()
    {
        Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        FluentUi.Install(app);
        Assert(ConfigStore.DirectoryPath == Path.Combine(Artifacts, "AppShelf"), "Isolation failed");
        Case("three snooze/redelivery cycles preserve identity and monthly anchor", RepeatedDelivery);
        Case("restored history returns to active list", SelectionReactivation);
        Case("history preserves occurrences awaiting alert acknowledgement", CleanupOpenAlert);
        Case("edit preserves occurrence parentId", EditOccurrence);
        Case("quick/custom intervals, validation, cancellation and save failure", Intervals);
        Case("history filters preserve all stored records", CleanupScopes);
        Case("My Day: projection, rollover, empty versus 0%, quiet time, moved slots and weekday masks", MyDayProjection);
        Case("My Day: Today/Week, completion, undo, isolation and narrow layout (RU)", delegate { MyDay(UiLanguage.Russian); });
        Case("My Day: Today/Week, completion, undo, isolation and narrow layout (EN)", delegate { MyDay(UiLanguage.English); });
        Case("Week: reschedule, stable slot, v1 wire, atomic failure and stale protection (RU)", delegate { PlanMove(UiLanguage.Russian); });
        Case("Week: reschedule, stable slot, v1 wire, atomic failure and stale protection (EN)", delegate { PlanMove(UiLanguage.English); });
        Case("Week sidebar: date, keyboard, compact scrolling, entire series vs two v1 actions (RU)", delegate { WeekPlanning(UiLanguage.Russian); });
        Case("Week sidebar: date, keyboard, compact scrolling, entire series vs two v1 actions (EN)", delegate { WeekPlanning(UiLanguage.English); });
        Case("Reminders widget: actual Add, all sizes, scroll, completion, editor, overdue, reload (RU)", delegate { WidgetDay(UiLanguage.Russian); });
        Case("Reminders widget: actual Add, all sizes, scroll, completion, editor, overdue, reload (EN)", delegate { WidgetDay(UiLanguage.English); });
        Case("recurrence icons: eight rules, quiet time, one-offs and narrow rows (RU)", delegate { RepeatIndicators(UiLanguage.Russian); });
        Case("recurrence icons: eight rules, quiet time, one-offs and narrow rows (EN)", delegate { RepeatIndicators(UiLanguage.English); });
        Case("adaptive panel settings order, visibility and save failure", PanelSettings);
        Case("nearest reminder title/date and empty state on bottom button", ReminderChipShowsNearest);
        foreach (string kind in new string[] { "quick", "custom", "confirm", "alert", "history" })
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
    $result.CompiledAssembly.GetType('IndependentAudit').GetMethod('Run').Invoke($null, @())
}
finally { $provider.Dispose(); $env:APPSHELF_TEST_DATA = $previous }
