# Windows PowerShell 5.1 only. Compile with an isolated data root; never run Program.Main.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core') { throw 'Use Windows PowerShell 5.1 (.NET Framework).' }
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use powershell.exe -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$testRoot = Join-Path $env:LOCALAPPDATA ('Temp\opencode\AppShelf-DueTests-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testRoot)
$previousRoot = $env:APPSHELF_TEST_DATA
$env:APPSHELF_TEST_DATA = $testRoot
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $sources = @()
    foreach ($file in @('AppShelf.cs','AppShelfExtras.cs','FluentUi.cs','Reminders.cs','SqliteReminderStore.cs','WeatherProviders.cs','BackupManager.cs','SiteLinks.cs','WindowsIntegration.cs','MediaPcRemote.cs','MediaPcRemoteUi.cs','ThirdParty/MediaQr/BitArrayExtensions.cs','ThirdParty/MediaQr/DataTooLongException.cs','ThirdParty/MediaQr/Objects.cs','ThirdParty/MediaQr/QrCode.cs','ThirdParty/MediaQr/QrSegment.cs','ThirdParty/MediaQr/ReedSolomonGenerator.cs','Collections.cs','CollectionsWindow.cs','AppUpdate.cs','AppUpdateWindow.cs','PluginPackages.cs','PluginManagerWindow.cs','PluginProtocol.cs','PluginRuntime.cs','PluginWidgetView.cs')) {
        $source = [IO.File]::ReadAllText((Join-Path $root $file))
        if ($file -eq 'AppShelf.cs') {
            $original = 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf"'
            if (($source.Split(@($original), [StringSplitOptions]::None)).Length -ne 2) { throw 'Cannot verify data isolation.' }
            $source = $source.Replace($original, 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"')
        }
        if ($file -eq 'Reminders.cs') {
            # Replace only save-error dialogs with a counter/reentrancy probe in the test assembly.
            $dialogPattern = 'MessageBox.Show\(this, UiLanguage\.T\("[^"\r\n]*\\n", "[^"\r\n]*\\n"\) \+ error.Message,\s*"AppShelf", MessageBoxButton.OK, MessageBoxImage.Error\);'
            if ([regex]::Matches($source, $dialogPattern).Count -ne 2) { throw 'Cannot identify save-error dialogs.' }
            $source = [regex]::Replace($source, $dialogPattern, 'DueReminderTests.RecordSaveError();')
        }
        $source = $source.Replace('WindowsStartup.Apply(enable, hidden);', '').Replace('WindowsStartup.WriteRaw(previousRunValue);', '')
        $source = $source.Replace('System.Media.SystemSounds.Asterisk.Play();', '').Replace('System.Media.SystemSounds.Exclamation.Play();', '')
        $sources += $source.Replace('SiteLinks.FetchFavicon(site)', 'false') # No live websites in legacy tests.
    }
    $sources += @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using AppShelf;

public static class DueReminderTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int errorDialogs;
    private static Action duringError;
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static object Get(MainWindow window, string name) { return typeof(MainWindow).GetField(name, Private).GetValue(window); }
    private static void Set(MainWindow window, string name, object value) { typeof(MainWindow).GetField(name, Private).SetValue(window, value); }
    private static void Check(MainWindow window)
    {
        try { typeof(MainWindow).GetMethod("CheckDueReminders", Private).Invoke(window, null); }
        catch (TargetInvocationException ex) { throw ex.InnerException; }
    }
    private static List<string> Pending(MainWindow window) { return (List<string>)Get(window, "_pendingReminderNames"); }
    private static List<string> PendingIds(MainWindow window) { return (List<string>)Get(window, "_pendingReminderIds"); }
    private static void Acknowledge(MainWindow window, IList<string> ids)
    {
        try {
            typeof(MainWindow).GetMethod("AcknowledgeReminderAlert", Private).Invoke(window, new object[] { ids });
        } catch (TargetInvocationException ex) { throw ex.InnerException; }
    }
    private static void Start(MainWindow window)
    {
        try { typeof(MainWindow).GetMethod("StartReminderTimer", Private).Invoke(window, null); }
        catch (TargetInvocationException ex) { throw ex.InnerException; }
    }
    public static void RecordSaveError()
    {
        errorDialogs++;
        Action callback = duringError;
        duringError = null;
        if (callback != null) callback();
    }
    private static ReminderDocument Seed(params string[] modes)
    {
        ReminderDocument document = new ReminderDocument();
        foreach (string mode in modes)
            document.Reminders.Add(new ReminderItem { Id = mode, Title = "Test-" + mode, Active = true,
                Repeat = mode, DueLocal = ReminderStore.ToValue(DateTime.Now.AddDays(-22).AddMinutes(-1)) });
        ReminderStore.Save(document);
        return document;
    }
    private static MainWindow Open()
    {
        MainWindow window = new MainWindow();
        EventHandler sourceHandler = (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), window,
            typeof(MainWindow).GetMethod("OnWindowSourceInitialized", Private));
        window.SourceInitialized -= sourceHandler;
        Set(window, "_weatherTimer", new DispatcherTimer()); // Prevent Loaded from starting monitors.
        window.Opacity = 0;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();
        window.Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(delegate { }));
        // Keep alerts queued behind an existing window, so counts can be asserted without visible notifications.
        Set(window, "_reminderAlertWindow", new Window());
        return window;
    }
    private static ReminderDocument Load()
    {
        string warning; bool safe;
        ReminderDocument document = ReminderStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Test reminders cannot be loaded");
        return document;
    }
    private static void AssertDelivered(ReminderDocument document, string[] oldDates)
    {
        for (int i = 0; i < oldDates.Length; i++)
        {
            ReminderItem item = document.Reminders[i];
            if (item.Repeat == "once") Assert(!item.Active && item.DueLocal == oldDates[i] &&
                item.TaskCompleted == false && !ReminderStore.IsTaskCompleted(item), "Once delivery incorrectly completed task");
            else
            {
                DateTime next, old;
                Assert(ReminderStore.TryParse(item.DueLocal, out next) && next > DateTime.Now, "Repeat was not moved to future");
                Assert(ReminderStore.TryParse(oldDates[i], out old), "Invalid original date");
                int period = item.Repeat == "daily" ? 1 : 7;
                Assert(item.Active && (next - old).TotalDays % period == 0 && next.TimeOfDay == old.TimeOfDay,
                    "Repeat cadence changed");
            }
        }
        int recurring = 0;
        for (int i = 0; i < oldDates.Length; i++)
            if (document.Reminders[i].Repeat != "once") recurring++;
        Assert(document.Reminders.Count == oldDates.Length + recurring, "Expected one row per fired recurring occurrence");
        HashSet<string> parents = new HashSet<string>();
        for (int i = oldDates.Length; i < document.Reminders.Count; i++)
        {
            ReminderItem history = document.Reminders[i];
            bool recognized = false;
            for (int j = 0; j < oldDates.Length; j++)
                if (document.Reminders[j].Id == history.ParentId && history.DueLocal == oldDates[j]) recognized = true;
            Assert(!history.Active && history.Repeat == "once" && history.TaskCompleted == false &&
                !ReminderStore.IsTaskCompleted(history) && recognized && parents.Add(history.ParentId),
                "Unexpected historical reminder or duplicate");
        }
    }
    private static void Scenario(bool fail, params string[] modes)
    {
        ReminderDocument initial = Seed(modes);
        string[] dates = initial.Reminders.ConvertAll(delegate(ReminderItem item) { return item.DueLocal; }).ToArray();
        MainWindow window = Open();
        try
        {
            ReminderDocument live = (ReminderDocument)Get(window, "_reminderDocument");
            ReminderItem firstReference = live.Reminders[0];
            string before = File.ReadAllText(ReminderStore.FilePath);
            if (fail)
            {
                // Allow reads, but deny File.Replace through the absence of FileShare.Delete.
                using (FileStream locked = new FileStream(ReminderStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    duringError = delegate { Check(window); }; // A modal dialog can pump another timer tick.
                    Check(window);
                    Assert(Pending(window).Count == 0, "Notification queued despite failed save");
                    Assert(File.ReadAllText(ReminderStore.FilePath) == before, "Failed save changed disk data");
                    for (int i = 0; i < live.Reminders.Count; i++)
                        Assert(live.Reminders[i].Active && live.Reminders[i].DueLocal == dates[i],
                            "Failed save consumed overdue reminder in memory: " + modes[i]);
                    int errorsBefore = errorDialogs;
                    Check(window);
                    Check(window);
                    Assert(errorDialogs == errorsBefore, "Repeated timer checks repeatedly showed save errors");
                    Assert(Pending(window).Count == 0, "Failed retries queued notifications");
                }
            }
            Check(window);
            Assert(Pending(window).Count == modes.Length, "Expected exactly one queued notification per due reminder");
            Assert(Object.ReferenceEquals(firstReference, ((ReminderDocument)Get(window, "_reminderDocument")).Reminders[0]),
                "Existing reminder references were replaced");
            AssertDelivered((ReminderDocument)Get(window, "_reminderDocument"), dates);
            AssertDelivered(Load(), dates);
            Check(window);
            Check(window);
            Assert(Pending(window).Count == modes.Length, "Successful retry duplicated notifications");
            // Test's placeholder alert never opens; simulate user acknowledgement
            // of the queued batch instead of merely throwing its in-memory names away.
            Acknowledge(window, new List<string>(PendingIds(window)));
            foreach (ReminderItem row in Load().Reminders)
                if (!row.Active && row.Repeat == "once")
                    Assert(!row.PendingAlert && row.TaskCompleted == false && !ReminderStore.IsTaskCompleted(row),
                        "Delivery acknowledgement incorrectly completed task");
            Pending(window).Clear();
            PendingIds(window).Clear();
            Check(window);
            Assert(Pending(window).Count == 0, "Notification requeued after presentation");
        }
        finally { window.Close(); }
        MainWindow restarted = Open();
        try { Check(restarted); Assert(Pending(restarted).Count == 0, "Restart redelivered consumed reminders"); }
        finally { restarted.Close(); }
        Console.WriteLine("PASS: " + String.Join(",", modes) + "; save failure/recovery=" + fail);
    }
    private static void RestartBeforeRecovery()
    {
        Seed("once", "daily", "weekly");
        MainWindow window = Open();
        try
        {
            using (FileStream locked = new FileStream(ReminderStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Check(window);
                Assert(Pending(window).Count == 0, "Failed save queued notifications before restart");
                window.Close();
                window = Open();
                Check(window);
                ReminderDocument live = (ReminderDocument)Get(window, "_reminderDocument");
                foreach (ReminderItem item in live.Reminders)
                {
                    DateTime due;
                    Assert(item.Active && ReminderStore.TryParse(item.DueLocal, out due) && due < DateTime.Now,
                        "Restart lost an undelivered reminder");
                }
                Assert(Pending(window).Count == 0, "Still-locked file queued notifications after restart");
            }
            Check(window);
            Assert(Pending(window).Count == 3, "Restart/recovery did not deliver all three reminders");
            Check(window);
            Assert(Pending(window).Count == 3, "Restart/recovery duplicated notifications");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: restart before write recovery preserves all overdue reminders");
    }
    private static DateTime TodayOverdue(DateTime now)
    {
        DateTime candidate=now.AddMinutes(-40);
        return candidate.Date==now.Date ? candidate : now.Date;
    }

    private static void SameDayLateStartBoundary()
    {
        DateTime noon=new DateTime(2030,3,12,12,0,0);
        DateTime due=TodayOverdue(noon);
        Assert(noon-due==TimeSpan.FromMinutes(40)&&due.Date==noon.Date,"Expected a 40-minute late start");
        Assert(TodayOverdue(noon.Date)==noon.Date&&TodayOverdue(noon.Date.AddMinutes(2))==noon.Date&&
            TodayOverdue(noon.Date.AddMinutes(40))==noon.Date&&
            TodayOverdue(noon.Date.AddMinutes(41))==noon.Date.AddMinutes(1),
            "Late-start fixture crossed the history rollover boundary");
        var doc=new ReminderDocument { HistoryStartedLocal=ReminderStore.ToValue(noon.Date) };
        var row=HistoryItem("same-day-late","daily",due);
        doc.Reminders.Add(row);
        ReminderDocument staged; bool caughtUp;
        Assert(!ReminderStore.PrepareHistoryRollover(doc,noon,4096,out staged,out caughtUp)&&caughtUp&&
            staged.Reminders.Count==1&&staged.Reminders[0].Active&&!staged.Reminders[0].TaskSkipped,
            "A reminder 40 minutes late was closed as yesterday's history");
        var plan=MainWindow.BuildReminderPlan(staged,noon.Date,null,noon);
        Assert(plan.Days[0].Slots.Exists(x=>x.Expected.Id==row.Id&&x.Due==due)&&
            ReminderStore.AfterOccurrence(row,noon).DueLocal==ReminderStore.ToValue(due.AddDays(1)),
            "Late-start planning or recurrence lost the original time");
    }

    private static void HiddenStartupAfterDueShowsAlert()
    {
        // Keep the real overdue alert on today's side of midnight.
        // Unlike older persistence tests, this checks the actual WPF alert window.
        ReminderDocument seeded = new ReminderDocument();
        DateTime overdue = TodayOverdue(DateTime.Now);
        seeded.Reminders.Add(new ReminderItem { Id = "late-start-daily",
            Title = "Тренировка", Repeat = "daily", Active = true,
            DueLocal = ReminderStore.ToValue(overdue) });
        ReminderStore.Save(seeded);
        // Use the real Loaded -> StartMonitors -> StartReminderTimer path.
        // Disable optional external probes in the isolated test configuration.
        ConfigStore.Save(new AppConfig { ShowNetwork = false, ShowWeather = false,
            ShowPomodoro = false, RdpKeepAwake = false, MinimizeToTray = true, CloseToTray = false });
        MainWindow window = new MainWindow(true);
        try
        {
            window.Show();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
            Assert(!window.IsVisible || window.WindowState == WindowState.Minimized,
                "Startup-in-tray mode did not remain hidden");
            Assert(Get(window, "_remindersTimer") != null,
                "Startup did not initialize reminder timer automatically");
            Window alert = (Window)Get(window, "_reminderAlertWindow");
            Assert(alert != null && alert.IsVisible && alert.Topmost && alert.ShowInTaskbar,
                "Late-start daily reminder did not show a visible topmost alert");
            Assert(Pending(window).Count == 0, "Delivered alert remains queued");
            ReminderDocument saved = Load();
            Assert(saved.Reminders.Count == 2 &&
                saved.Reminders[0].Active && saved.Reminders[1].ParentId == "late-start-daily" &&
                !saved.Reminders[1].Active, "Late-start schedule or occurrence history incorrect");
            Check(window);
            Assert(Load().Reminders.Count == 2, "Startup alert was delivered twice");
            Assert(Load().Reminders[1].PendingAlert,
                "New history occurrence was acknowledged before user dismissed the alert");
            alert.Close();
            Assert(Load().Reminders[1].PendingAlert,
                "Closing the shared alert silently acknowledged an unfinished occurrence");
            Console.WriteLine("PASS: hidden startup after today's due time shows actual WPF notification");
        }
        finally { window.Close(); }
    }
    private static void ReopenUnacknowledgedAlertAfterShutdown()
    {
        ReminderDocument seeded = new ReminderDocument();
        seeded.Reminders.Add(new ReminderItem
        {
            Id = "restart-daily", Title = "Тренировка", Active = true, Repeat = "daily",
            DueLocal = ReminderStore.ToValue(TodayOverdue(DateTime.Now))
        });
        ReminderStore.Save(seeded);
        MainWindow first = new MainWindow(true);
        Set(first, "_weatherTimer", new DispatcherTimer());
        first.Show();
        first.Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(delegate { }));
        Start(first);
        Window firstAlert = (Window)Get(first, "_reminderAlertWindow");
        Assert(firstAlert != null && firstAlert.IsVisible, "Original alert did not open");
        Assert(Load().Reminders[1].PendingAlert, "Pending notification was not stored");
        first.Close(); // Simulate AppShelf stopping while the user was away.
        ReminderDocument afterShutdown = Load();
        Assert(afterShutdown.Reminders.Count == 2 &&
            afterShutdown.Reminders[1].PendingAlert && afterShutdown.Reminders[0].Active,
            "Shutdown silently acknowledged a notification that the user never saw");

        MainWindow second = new MainWindow(true);
        Set(second, "_weatherTimer", new DispatcherTimer());
        try
        {
            second.Show();
            second.Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(delegate { }));
            Start(second);
            Window recovered = (Window)Get(second, "_reminderAlertWindow");
            Assert(recovered != null && recovered.IsVisible && recovered.Topmost,
                "Unacknowledged notification was not replayed on next startup");
            Assert(Load().Reminders.Count == 2,
                "Recovery created a second history occurrence");
            recovered.Close();
            Assert(Load().Reminders[1].PendingAlert,
                "Closing the recovered window should retain the unfinished occurrence");
        }
        finally { second.Close(); }

        MainWindow third = new MainWindow(true);
        Set(third, "_weatherTimer", new DispatcherTimer());
        try
        {
            third.Show();
            third.Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(delegate { }));
            Start(third);
            Window replayed = (Window)Get(third, "_reminderAlertWindow");
            Assert(replayed != null && replayed.IsVisible &&
                Load().Reminders.Count == 2,
                "Closing the alert did not preserve its replay on the next restart");
            // The occurrence has its own ID; the recurring parent stays scheduled.
            Acknowledge(third, new List<string> { Load().Reminders[1].Id });
            Assert(!Load().Reminders[1].PendingAlert,
                "Explicit acknowledgement did not persist");
        }
        finally { third.Close(); }
        MainWindow fourth = new MainWindow(true);
        Set(fourth, "_weatherTimer", new DispatcherTimer());
        try
        {
            fourth.Show();
            fourth.Dispatcher.Invoke(DispatcherPriority.Loaded, new Action(delegate { }));
            Start(fourth);
            Assert(Get(fourth, "_reminderAlertWindow") == null &&
                Load().Reminders.Count == 2,
                "Explicitly acknowledged alert returned on the next restart");
        }
        finally { fourth.Close(); }
        Console.WriteLine("PASS: closing a reminder preserves it until explicit acknowledgement");
    }

    private static void TaskCompletion()
    {
        ReminderItem legacy = new ReminderItem { Id = "legacy", Title = "Legacy", Repeat = "once",
            DueLocal = ReminderStore.ToValue(DateTime.Now.AddDays(-1)), Active = false };
        Assert(ReminderStore.IsTaskCompleted(legacy), "Legacy history no longer completed");
        legacy.PendingAlert = true;
        Assert(!ReminderStore.IsTaskCompleted(legacy), "Unacknowledged legacy reminder became completed");
        legacy.PendingAlert = false;
        Seed("once", "daily");
        MainWindow window = Open();
        try
        {
            Check(window);
            ReminderDocument live = (ReminderDocument)Get(window, "_reminderDocument");
            ReminderItem row = live.Reminders[0];
            string next = live.Reminders[1].DueLocal;
            MethodInfo complete = typeof(MainWindow).GetMethod("CompleteReminderTask", Private);
            Acknowledge(window, new List<string> { row.Id });
            Assert(!ReminderStore.IsTaskCompleted(row) && !row.PendingAlert, "Acknowledgement completed task");
            using (FileStream locked = new FileStream(ReminderStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert(!(bool)complete.Invoke(window, new object[] { row.Id }), "Locked completion succeeded");
                Assert(!ReminderStore.IsTaskCompleted(row), "Failed save changed live task");
            }
            Assert((bool)complete.Invoke(window, new object[] { row.Id }), "Explicit completion failed");
            Assert(ReminderStore.IsTaskCompleted(row) && ReminderStore.IsTaskCompleted(Load().Reminders[0]),
                "Completion not persisted");
            Assert((bool)complete.Invoke(window, new object[] { live.Reminders[2].Id }), "Recurring occurrence completion failed");
            Assert(live.Reminders[1].Active && live.Reminders[1].DueLocal == next &&
                Load().Reminders[1].DueLocal == next, "Completing child changed recurring schedule");
            Assert(!(bool)complete.Invoke(window, new object[] { "daily" }), "Parent accidentally completed");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: delivery and explicit completion independent; legacy, persistence, failure and recurring schedule");
    }

    private static bool ApplyTasks(MainWindow w, string action, DateTime when, params ReminderItem[] expected)
    {
        return (bool)typeof(MainWindow).GetMethod("ApplyReminderTaskActions", Private)
            .Invoke(w, new object[] { expected, action, when });
    }

    private static void FutureTaskActions()
    {
        DateTime future = DateTime.Now.AddHours(2);
        ReminderDocument doc = new ReminderDocument();
        doc.Reminders.Add(new ReminderItem { Id = "future", Title = "Future", Active = true, Repeat = "once", DueLocal = ReminderStore.ToValue(future) });
        doc.Reminders.Add(new ReminderItem { Id = "series", Title = "Series", Active = true, Repeat = "daily", DueLocal = ReminderStore.ToValue(future) });
        doc.Reminders.Add(new ReminderItem { Id = "move", Title = "Move", Active = true, Repeat = "weekly", DueLocal = ReminderStore.ToValue(future) });
        ReminderStore.Save(doc);
        MainWindow w = Open();
        try
        {
            ReminderDocument live = (ReminderDocument)Get(w, "_reminderDocument");
            ReminderItem one = live.Reminders[0], series = live.Reminders[1], move = live.Reminders[2];
            ReminderItem stale = series.Copy();
            string before = File.ReadAllText(ReminderStore.FilePath);
            Assert(!ApplyTasks(w, "reschedule", DateTime.Now.AddMinutes(-1), one.Copy()), "Past move accepted");
            Assert(!ApplyTasks(w, "complete", DateTime.MinValue, one.Copy(), one.Copy()), "Duplicate batch accepted");
            ReminderItem missing = one.Copy(); missing.Id = "missing";
            Assert(!ApplyTasks(w, "complete", DateTime.MinValue, one.Copy(), missing), "Partial invalid batch committed");
            Assert(File.ReadAllText(ReminderStore.FilePath) == before && one.Active, "Invalid batch modified state");
            using (FileStream locked = new FileStream(ReminderStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert(!ApplyTasks(w, "complete", DateTime.MinValue, one.Copy(), series.Copy()), "Locked batch succeeded");
                Assert(one.Active && live.Reminders.Count == 3 && series.DueLocal == stale.DueLocal, "Locked batch mutated live state");
            }
            Assert(ApplyTasks(w, "complete", DateTime.MinValue, one.Copy(), series.Copy()), "Future completion batch failed");
            Assert(ReminderStore.IsTaskCompleted(one) && !one.PendingAlert && !one.Active, "Future once not cancelled/completed");
            Assert(one.CompletedLocal==null && ReminderStore.IsTaskCompleted(Load().Reminders[0]),
                "Closure not persisted or timestamp retained");
            ReminderItem child = live.Reminders[3];
            Assert(child.ParentId == series.Id && ReminderStore.IsTaskCompleted(child) && child.DueLocal == stale.DueLocal &&
                series.Active && series.DueLocal == ReminderStore.ToValue(future.AddDays(1)), "Early recurring completion shifted series");
            Assert(child.OccurrenceRepeat=="daily" && child.OriginalDueLocal==stale.DueLocal &&
                child.CompletedLocal==null && series.CompletedLocal==null, "Recurring completion metadata incorrect");
            Assert(!ApplyTasks(w, "complete", DateTime.MinValue, stale), "Stale recurring target completed next slot");
            Assert(ApplyTasks(w, "restore", DateTime.MinValue, one.Copy(), child.Copy()), "Restore batch failed");
            Assert(one.Active && child.Active && !ReminderStore.IsTaskCompleted(one) && !ReminderStore.IsTaskCompleted(child) &&
                series.DueLocal == ReminderStore.ToValue(future.AddDays(1)), "Future restore altered series");
            Assert(one.CompletedLocal==null && child.CompletedLocal==null &&
                child.OriginalDueLocal==stale.DueLocal, "Restore left completion time or changed original slot");
            DateTime newDate = future.AddDays(3);
            Assert(ApplyTasks(w, "reschedule", newDate, move.Copy()), "Recurring move failed");
            ReminderItem moved = live.Reminders[4];
            Assert(moved.ParentId == move.Id && moved.Active && moved.DueLocal == ReminderStore.ToValue(newDate) &&
                move.DueLocal == ReminderStore.ToValue(future.AddDays(7)), "Move shifted future recurrence");
            Assert(ApplyTasks(w, "reschedule", newDate.AddHours(1), moved.Copy()), "Child second move failed");
            Assert(live.Reminders.Count == 5 && moved.DueLocal == ReminderStore.ToValue(newDate.AddHours(1)), "Child move duplicated row");
            Assert(Load().Reminders[4].DueLocal == moved.DueLocal && Load().Reminders[2].DueLocal == move.DueLocal, "Move not durable");
            Assert(moved.OriginalDueLocal==ReminderStore.ToValue(future) &&
                moved.OccurrenceRepeat=="weekly" && Load().Reminders[4].OriginalDueLocal==moved.OriginalDueLocal,
                "Repeated move lost original slot/series metadata");
            Check(w);
            Assert(Pending(w).Count == 0, "Early task action produced notification");
        }
        finally { w.Close(); }
        Console.WriteLine("PASS: future completion, restore, individual recurring move, stale and atomic batch checks");
    }

    private static void ReminderSnapshot()
    {
        DateTime now = DateTime.Now;
        ReminderDocument doc = new ReminderDocument();
        doc.Reminders.Add(new ReminderItem { Id="later", Title="Later", Repeat="once", Active=true,
            DueLocal=ReminderStore.ToValue(now.Date.AddHours(20)) });
        doc.Reminders.Add(new ReminderItem { Id="done", Title="Done", Repeat="once", Active=false, TaskCompleted=true,
            DueLocal=ReminderStore.ToValue(now.Date.AddHours(8)) });
        doc.Reminders.Add(new ReminderItem { Id="fired", Title="Fired", Repeat="once", Active=false, TaskCompleted=false,
            DueLocal=ReminderStore.ToValue(now.Date.AddHours(10)) });
        doc.Reminders.Add(new ReminderItem { Id="past", Title="Past", Repeat="once", Active=true,
            DueLocal=ReminderStore.ToValue(now.Date.AddDays(-1)) });
        doc.Reminders.Add(new ReminderItem { Id="tomorrow", Title="Tomorrow", Repeat="daily", Active=true,
            DueLocal=ReminderStore.ToValue(now.Date.AddDays(1)) });
        ReminderStore.Save(doc);
        MainWindow w=Open();
        try
        {
            MethodInfo capture=typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot",Private);
            PluginReminderSnapshot first=(PluginReminderSnapshot)capture.Invoke(w,new object[]{now});
            Assert(first.Available && first.Rows.Length==2 && first.Rows[0].Id=="fired" &&
                !first.Rows[0].Completed && !first.Rows[0].Scheduled && first.Rows[1].Scheduled,"incorrect day snapshot");
            PluginReminderSnapshot same=(PluginReminderSnapshot)capture.Invoke(w,new object[]{now});
            Assert(same.Revision==first.Revision,"unchanged snapshot revision changed");
            ReminderDocument live=(ReminderDocument)Get(w,"_reminderDocument");
            live.Reminders[0].Title="Changed";
            PluginReminderSnapshot changed=(PluginReminderSnapshot)capture.Invoke(w,new object[]{now});
            Assert(changed.Revision!=first.Revision && first.Rows[1].Title=="Later","revision or immutable snapshot failed");
            PluginReminderSnapshot tomorrow=(PluginReminderSnapshot)capture.Invoke(w,new object[]{now.AddDays(1)});
            Assert(tomorrow.Rows.Length==1 && tomorrow.Rows[0].SeriesId=="tomorrow" && tomorrow.Rows[0].Projected &&
                tomorrow.Revision!=changed.Revision,"day rollover");
            live.Reminders[0].Title=new string('x',201);
            PluginReminderSnapshot invalid=(PluginReminderSnapshot)capture.Invoke(w,new object[]{now});
            Assert(!invalid.Available && invalid.Rows.Length==0,"oversize snapshot not rejected");
        }
        finally { w.Close(); }
        Console.WriteLine("PASS: bounded current-day snapshot, states, revision, isolation and rollover");
    }

    private static void PluginWrites()
    {
        DateTime now=DateTime.Now;
        ReminderDocument doc=new ReminderDocument();
        doc.Reminders.Add(new ReminderItem { Id="today",Title="Today",Repeat="once",Active=true,DueLocal=ReminderStore.ToValue(now.Date.AddHours(23)) });
        doc.Reminders.Add(new ReminderItem { Id="outside",Title="Outside",Repeat="once",Active=true,DueLocal=ReminderStore.ToValue(now.AddDays(2)) });
        ReminderStore.Save(doc);
        MainWindow w=Open();
        try
        {
            MethodInfo capture=typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot",Private);
            MethodInfo apply=typeof(MainWindow).GetMethod("ApplyPluginReminderAction",Private);
            Func<string> rev=delegate { return ((PluginReminderSnapshot)capture.Invoke(w,new object[]{DateTime.Now})).Revision; };
            Func<PluginReminderAction,PluginReminderResult> write=delegate(PluginReminderAction action) {
                return (PluginReminderResult)apply.Invoke(w,new object[]{action});
            };
            PluginReminderAction create=new PluginReminderAction {Sequence=1,Revision=rev(),Action="create",
                Title="Created",DueLocal=ReminderStore.ToValue(now.AddDays(3))};
            int beforeErrors=errorDialogs;
            using(FileStream locked=new FileStream(ReminderStore.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read))
                Assert(write(create).Status=="rejected" && errorDialogs==beforeErrors,"plugin save failure opened dialog");
            Assert(Load().Reminders.Count==2,"failed create persisted");
            PluginReminderResult made=write(create);
            Assert(made.Status=="ok" && made.CreatedId!=null && Load().Reminders.Count==3,"create not persisted");
            Assert(write(create).Status=="stale" && Load().Reminders.Count==3,"future create replay accepted");
            PluginReminderAction action2=new PluginReminderAction {Sequence=2,Revision=rev(),Action="complete",Ids=new[]{"outside"}};
            Assert(write(action2).Status=="invalid","outside day write accepted");
            action2.Ids=new[]{"today","outside"};
            Assert(write(action2).Status=="invalid" && Load().Reminders[0].Active,"partial batch persisted");
            action2.Ids=new[]{"today"}; action2.Action="rename"; action2.Title="Renamed";
            Assert(write(action2).Status=="ok" && Load().Reminders[0].Title=="Renamed","rename failed");
            action2.Revision=rev(); action2.Action="complete"; action2.Title=null;
            Assert(write(action2).Status=="ok" && ReminderStore.IsTaskCompleted(Load().Reminders[0]),"complete failed");
            action2.Revision=rev(); action2.Action="restore";
            Assert(write(action2).Status=="invalid" && ReminderStore.IsTaskCompleted(Load().Reminders[0]),"Closed reminder reactivated without a new deadline");
            Assert(ApplyTasks(w,"restore",DateTime.MinValue,Load().Reminders[0].Copy()),"Test fixture reset failed");
            action2.Revision=rev(); action2.Action="reschedule"; action2.DueLocal=ReminderStore.ToValue(now.AddDays(4));
            Assert(write(action2).Status=="ok" && Load().Reminders[0].DueLocal==action2.DueLocal,"reschedule failed");
        }
        finally { w.Close(); }
        Console.WriteLine("PASS: plugin writes, stale replay, day scope, atomic reject, silent failure and persistence");
    }

    private static void PluginSchedules()
    {
        DateTime now=DateTime.Now;
        ReminderDocument doc=new ReminderDocument();
        doc.Reminders.Add(new ReminderItem { Id="series",Title="Original",Repeat="daily",Active=true,
            DueLocal=ReminderStore.ToValue(now.Date.AddHours(23).AddMinutes(59)) });
        doc.Reminders.Add(new ReminderItem { Id="child",ParentId="series",Title="Detached",Repeat="once",Active=true,
            DueLocal=ReminderStore.ToValue(now.Date.AddHours(23).AddMinutes(59)) });
        ReminderStore.Save(doc);
        MainWindow w=Open();
        try
        {
            MethodInfo capture=typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot",Private);
            MethodInfo apply=typeof(MainWindow).GetMethod("ApplyPluginReminderAction",Private);
            Func<PluginReminderSnapshot> snap=delegate { return (PluginReminderSnapshot)capture.Invoke(w,new object[]{DateTime.Now}); };
            Func<PluginReminderAction,PluginReminderResult> write=delegate(PluginReminderAction action) {
                action.Revision=snap().Revision;
                return (PluginReminderResult)apply.Invoke(w,new object[]{action});
            };
            PluginReminderSnapshot initial=snap();
            Assert(initial.Rows.Length==2 && initial.Rows[0].Id=="child" && initial.Rows[0].Schedule==null &&
                initial.Rows[1].SeriesId=="series" && initial.Rows[1].Projected &&
                initial.Rows[1].Schedule.Repeat=="daily","editable schedule scope");
            DateTime future=now.Date.AddDays(3).AddHours(23);
            PluginReminderAction edit=new PluginReminderAction{Sequence=1,Action="editSchedule",Ids=new[]{"child"},Title="Bad",
                DueLocal=ReminderStore.ToValue(future),Schedule=new PluginReminderSchedule{Repeat="daily"}};
            Assert(write(edit).Status=="invalid","detached occurrence became series");
            edit.Ids=new[]{initial.Rows[1].Id};edit.Title="Edited";edit.Schedule=new PluginReminderSchedule{Repeat="hourly",
                RepeatHours=24,QuietStartHour=22,QuietEndHour=7};
            Assert(write(edit).Status=="invalid" && Load().Reminders[0].Repeat=="daily","unsatisfiable quiet schedule saved");
            edit.Schedule.RepeatHours=3;
            Assert(write(edit).Status=="ok","valid schedule edit failed");
            ReminderDocument saved=Load();
            DateTime editedDue;
            Assert(saved.Reminders[0].Repeat=="hourly" && saved.Reminders[0].RepeatHours==3 &&
                ReminderStore.TryParse(saved.Reminders[0].DueLocal,out editedDue) &&
                !ReminderStore.IsQuietHour(saved.Reminders[0],editedDue) &&
                saved.Reminders[1].Title=="Detached" && saved.Reminders[1].ParentId=="series","series edit damaged child or quiet hours");
            foreach(string mode in new[]{"once","daily","weekly","monthly","yearly","weekdays","weekends","custom_weekdays","hourly"})
            {
                PluginReminderAction create=new PluginReminderAction {Sequence=2,Action="create",Title=mode,
                    DueLocal=ReminderStore.ToValue(future),Schedule=new PluginReminderSchedule{Repeat=mode,
                    RepeatHours=mode=="hourly"?(int?)2:null, RepeatWeekdays=mode=="custom_weekdays"?(int?)5:null}};
                PluginReminderResult result=write(create);
                Assert(result.Status=="ok" && result.CreatedId!=null,"create "+mode);
                ReminderItem row=Load().Reminders.Find(delegate(ReminderItem candidate){return candidate.Id==result.CreatedId;});
                Assert(row!=null && row.Repeat==mode && ReminderStore.IsValid(row),"invalid durable "+mode);
                if(mode=="monthly" || mode=="yearly") Assert(row.RepeatDay==future.Day,"missing calendar anchor");
            }
        }
        finally { w.Close(); }
        Console.WriteLine("PASS: all repeat modes, explicit series edit, detached scope, anchors and quiet hours");
    }

    private static void FutureSlotExclusions()
    {
        DateTime first = new DateTime(2030,1,1,8,0,0);
        ReminderItem root = new ReminderItem { Id="hourly-root",Title="Hourly",Repeat="hourly",RepeatHours=1,
            Active=true,DueLocal=ReminderStore.ToValue(first) };
        ReminderItem changed;
        ReminderItem detached=MainWindow.DetachFutureSlot(root,first.AddHours(2),"complete",DateTime.MinValue,out changed);
        Assert(detached!=null && detached.TaskCompleted==true && detached.Id==ReminderStore.OccurrenceId(root,first.AddHours(2)),
            "later slot identity/completion");
        Assert(changed.DueLocal==root.DueLocal && root.ExcludedSlots==null && changed.ExcludedSlots.Length==1,
            "later slot moved cursor or mutated original");
        ReminderItem next=ReminderStore.AfterOccurrence(changed,first);
        Assert(next.DueLocal==ReminderStore.ToValue(first.AddHours(1)) && next.ExcludedSlots.Length==1,
            "earlier slot skipped");
        ReminderItem after=ReminderStore.AfterOccurrence(next,first.AddHours(1));
        Assert(after.DueLocal==ReminderStore.ToValue(first.AddHours(3)) && after.ExcludedSlots==null,
            "excluded slot not skipped/pruned");
        ReminderItem ignored;
        Assert(MainWindow.DetachFutureSlot(changed,first.AddHours(2),"complete",DateTime.MinValue,out ignored)==null,"duplicate detachment");
        Assert(MainWindow.DetachFutureSlot(root,first.AddMinutes(30),"complete",DateTime.MinValue,out ignored)==null,"non-slot accepted");
        ReminderItem moved=MainWindow.DetachFutureSlot(changed,first.AddHours(1),"reschedule",first.AddDays(1),out changed);
        Assert(moved!=null && moved.Active && moved.DueLocal==ReminderStore.ToValue(first.AddDays(1)) &&
            moved.Id==ReminderStore.OccurrenceId(root,first.AddHours(1)),"reschedule identity changed");
        ReminderDocument doc=new ReminderDocument();
        doc.Reminders.Add(changed);
        doc.Reminders.Add(detached);
        doc.Reminders.Add(moved);
        ReminderStore.Save(doc);
        ReminderDocument saved=Load();
        Assert(saved.Reminders[0].ExcludedSlots.Length==2 && saved.Reminders[1].Id==detached.Id,"exclusion not durable");
        // Simulate history deletion: the series itself must retain exclusions.
        saved.Reminders.RemoveAt(1); ReminderStore.Save(saved);
        Assert(ReminderStore.AfterOccurrence(Load().Reminders[0],first).DueLocal==ReminderStore.ToValue(first.AddHours(3)),
            "history deletion resurrected excluded slot");
        // Real timer: use a due hourly root and suppress its current slot without a history row.
        DateTime due=DateTime.Now.AddMinutes(-1);
        ReminderItem suppress=new ReminderItem { Id="suppress",Title="Suppress",Repeat="hourly",RepeatHours=1,
            Active=true,DueLocal=ReminderStore.ToValue(due),ExcludedSlots=new[]{ReminderStore.ToValue(due)} };
        ReminderDocument only=new ReminderDocument();only.Reminders.Add(suppress);ReminderStore.Save(only);
        MainWindow w=Open();
        try
        {
            Check(w);
            Assert(Pending(w).Count==0 && Load().Reminders.Count==1 &&
                Load().Reminders[0].DueLocal==ReminderStore.ToValue(due.AddHours(1)),"excluded timer slot replayed");
        }
        finally { w.Close(); }
        Console.WriteLine("PASS: durable future-slot exclusions, stable identity, preserved earlier slots, cleanup and timer");
    }

    private static void ProjectedPluginActions()
    {
        DateTime now=DateTime.Now, first=now.Date.AddHours(8);
        ReminderDocument doc=new ReminderDocument();
        ReminderItem root=new ReminderItem { Id="root",Title="Hourly",Repeat="hourly",RepeatHours=1,Active=true,
            DueLocal=ReminderStore.ToValue(first),QuietHoursEnabled=true,QuietStartHour=22,QuietEndHour=7 };
        doc.Reminders.Add(root);
        doc.Reminders.Add(new ReminderItem { Id="once",Title="Once",Repeat="once",Active=true,DueLocal=ReminderStore.ToValue(first) });
        ReminderStore.Save(doc);
        MainWindow w=Open();
        try
        {
            MethodInfo capture=typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot",Private);
            MethodInfo apply=typeof(MainWindow).GetMethod("ApplyPluginReminderAction",Private);
            Func<PluginReminderSnapshot> snap=delegate { return (PluginReminderSnapshot)capture.Invoke(w,new object[]{DateTime.Now}); };
            PluginReminderSnapshot before=snap();
            // 08 through 21 inclusive, plus one standalone.
            Assert(before.Available && before.Rows.Length==15,"projected slot count/quiet hours");
            string id8=ReminderStore.OccurrenceId(root,first), id9=ReminderStore.OccurrenceId(root,first.AddHours(1)),
                id10=ReminderStore.OccurrenceId(root,first.AddHours(2));
            Assert(Array.Exists(before.Rows,delegate(PluginReminderRow item){return item.Id==id10 && item.Projected;}),
                "missing future occurrence");
            PluginReminderAction batch=new PluginReminderAction{Sequence=1,Revision=before.Revision,Action="complete",
                Ids=new[]{id10,"once",id9}};
            using(FileStream locked=new FileStream(ReminderStore.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Assert(((PluginReminderResult)apply.Invoke(w,new object[]{batch})).Status=="rejected","locked projected batch succeeded");
                Assert(snap().Revision==before.Revision,"locked projected batch mutated state");
            }
            Assert(((PluginReminderResult)apply.Invoke(w,new object[]{batch})).Status=="ok","mixed projected batch failed");
            ReminderDocument saved=Load();
            Assert(saved.Reminders.Count==4 && saved.Reminders[0].DueLocal==root.DueLocal &&
                saved.Reminders[0].ExcludedSlots.Length==2 && ReminderStore.IsTaskCompleted(saved.Reminders[1]),
                "mixed batch shifted series or lost completion");
            PluginReminderSnapshot after=snap();
            Assert(after.Rows.Length==12 &&
                !Array.Exists(after.Rows,x=>x.Id==id10 || x.Id==id9 || x.Id=="once") &&
                Array.Exists(after.Rows,delegate(PluginReminderRow item){return item.Id==id8 && item.Projected;}),
                "stable identity after detach");
            Assert(((PluginReminderResult)apply.Invoke(w,new object[]{batch})).Status=="stale","old projection replay accepted");
            DateTime later=now.AddDays(1);
            PluginReminderAction move=new PluginReminderAction{Sequence=2,Revision=after.Revision,Action="reschedule",
                Ids=new[]{id8},DueLocal=ReminderStore.ToValue(later)};
            Assert(((PluginReminderResult)apply.Invoke(w,new object[]{move})).Status=="ok","nearest projected move failed");
            saved=Load();
            Assert(saved.Reminders[0].DueLocal==ReminderStore.ToValue(first.AddHours(3)) &&
                saved.Reminders[0].ExcludedSlots==null && saved.Reminders[4].Id==id8 &&
                saved.Reminders[4].Active,"earlier moved slot or cursor identity");
            Assert(!Array.Exists(snap().Rows,delegate(PluginReminderRow item){return item.Id==id8;}),
                "moved slot still in today");
        }
        finally { w.Close(); }
        Console.WriteLine("PASS: projected day, quiet hours, mixed atomic batch, stable IDs and recurrence cursor");
    }

    private static void ProjectedDeliveryAndRestart()
    {
        DateTime due = DateTime.Now.AddMinutes(-1);
        ReminderDocument doc = new ReminderDocument();
        ReminderItem root = new ReminderItem { Id="delivery-root", Title="Delivery", Repeat="hourly",
            RepeatHours=1, Active=true, DueLocal=ReminderStore.ToValue(due) };
        doc.Reminders.Add(root);
        ReminderStore.Save(new ReminderDocument());
        string id = ReminderStore.OccurrenceId(root, due);
        MethodInfo capture = typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot", Private);
        MainWindow w = Open();
        try
        {
            ReminderStore.Save(doc);
            Set(w, "_reminderDocument", doc);
            PluginReminderSnapshot before = (PluginReminderSnapshot)capture.Invoke(w,new object[]{due});
            Assert(Array.Exists(before.Rows,delegate(PluginReminderRow row){return row.Id==id && row.Projected;}),
                "delivery slot missing before timer");
            Check(w);
            PluginReminderSnapshot after = (PluginReminderSnapshot)capture.Invoke(w,new object[]{due});
            Assert(Array.Exists(after.Rows,delegate(PluginReminderRow row){return row.Id==id && !row.Projected && !row.Completed;}),
                "timer delivery changed projected identity");
            Assert(before.Revision!=after.Revision,"delivery did not invalidate snapshot revision");
            Check(w);
            Assert(Load().Reminders.FindAll(delegate(ReminderItem row){return row.Id==id;}).Count==1,
                "timer delivered occurrence twice");
        }
        finally { w.Close(); }
        w=Open();
        try
        {
            PluginReminderSnapshot reopened=(PluginReminderSnapshot)capture.Invoke(w,new object[]{due});
            Assert(Array.Exists(reopened.Rows,delegate(PluginReminderRow row){return row.Id==id && !row.Projected;}),
                "restart changed delivered identity");
        }
        finally { w.Close(); }
        Console.WriteLine("PASS: projected identity across delivery, repeated timer and persisted reopen");
    }

    private static void ProjectedSnapshotLoad()
    {
        DateTime day=DateTime.Now.Date.AddDays(2);
        ReminderDocument doc=new ReminderDocument();
        for(int i=0;i<100;i++)
            doc.Reminders.Add(new ReminderItem { Id="load-root-"+i,Title="Hourly",Repeat="hourly",
                RepeatHours=1,Active=true,DueLocal=ReminderStore.ToValue(day) });
        for(int i=0;i<1000;i++)
            doc.Reminders.Add(new ReminderItem { Id="load-once-"+i,Title="Other day",Repeat="once",
                Active=true,DueLocal=ReminderStore.ToValue(day.AddDays(1)) });
        ReminderStore.Save(doc);
        MainWindow w=Open();
        try
        {
            MethodInfo capture=typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot",Private);
            Func<PluginReminderSnapshot> snap=delegate {return (PluginReminderSnapshot)capture.Invoke(w,new object[]{day});};
            byte[] original=File.ReadAllBytes(ReminderStore.FilePath);
            PluginReminderSnapshot baseline=snap();
            Assert(baseline.Available && baseline.Rows.Length==2400,"load snapshot count");
            HashSet<string> ids=new HashSet<string>(StringComparer.Ordinal);
            for(int offset=0;offset<baseline.Rows.Length;offset+=PluginReminderPage.PageSize)
            {
                PluginReminderPage page=baseline.Page(offset);
                Assert(page.Revision==baseline.Revision && page.Total==2400 && page.Offset==offset,"load page metadata");
                foreach(PluginReminderRow row in page.Rows)
                    Assert(ids.Add(row.Id) && row.Projected,"duplicate or invalid paged identity");
            }
            Assert(ids.Count==2400,"pagination lost rows");
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using(System.Diagnostics.Process process=System.Diagnostics.Process.GetCurrentProcess())
            {
                process.Refresh();
                long heapBefore=GC.GetTotalMemory(false), workingBefore=process.WorkingSet64;
                TimeSpan cpuBefore=process.TotalProcessorTime;
                List<double> samples=new List<double>();
                for(int i=0;i<20;i++)
                {
                    System.Diagnostics.Stopwatch watch=System.Diagnostics.Stopwatch.StartNew();
                    PluginReminderSnapshot current=snap();
                    watch.Stop(); samples.Add(watch.Elapsed.TotalMilliseconds);
                    Assert(current.Revision==baseline.Revision && current.Rows.Length==baseline.Rows.Length,
                        "unstable revision or count under repeated capture");
                    for(int n=0;n<current.Rows.Length;n++)
                        Assert(current.Rows[n].Id==baseline.Rows[n].Id,"unstable load ordering");
                }
                samples.Sort();
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); process.Refresh();
                Console.WriteLine("MYDAY LOAD: roots=100 otherRows=1000 projected=2400 captures=20 medianMs="+
                    samples[10].ToString("F1")+" p95Ms="+samples[18].ToString("F1")+" maxMs="+samples[19].ToString("F1")+
                    " cpuMs="+(process.TotalProcessorTime-cpuBefore).TotalMilliseconds.ToString("F1")+
                    " managedHeapDeltaBytes="+(GC.GetTotalMemory(false)-heapBefore)+
                    " workingSetDeltaBytes="+(process.WorkingSet64-workingBefore));
            }
            Assert(Convert.ToBase64String(original)==Convert.ToBase64String(File.ReadAllBytes(ReminderStore.FilePath)),
                "read-only load modified reminder storage");
        }
        finally {w.Close();}
        Console.WriteLine("PASS: large projected snapshot, pagination, revision/order stability and read-only storage");
    }

    private static void SkipTasks()
    {
        DateTime now=DateTime.Now, first=now.Date.AddHours(0);
        ReminderDocument doc=new ReminderDocument();
        ReminderItem root=new ReminderItem { Id="skip-root",Title="Hourly",Repeat="hourly",RepeatHours=1,Active=true,DueLocal=ReminderStore.ToValue(first) };
        doc.Reminders.Add(root);
        doc.Reminders.Add(new ReminderItem { Id="skip-once",Title="Once",Repeat="once",Active=true,DueLocal=ReminderStore.ToValue(first) });
        ReminderStore.Save(doc);
        MainWindow w=Open();
        try
        {
            MethodInfo capture=typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot",Private);
            MethodInfo apply=typeof(MainWindow).GetMethod("ApplyPluginReminderAction",Private);
            Func<PluginReminderSnapshot> snap=delegate { return (PluginReminderSnapshot)capture.Invoke(w,new object[]{DateTime.Now}); };
            Func<string,string,string> act=delegate(string action,string id) {
                return ((PluginReminderResult)apply.Invoke(w,new object[]{new PluginReminderAction {Sequence=1,Revision=snap().Revision,Action=action,Ids=new[]{id}}})).Status;
            };
            string firstId=ReminderStore.OccurrenceId(root,first), nextId=ReminderStore.OccurrenceId(root,first.AddHours(1));
            Assert(act("skip","skip-once")=="ok","skip once rejected");
            ReminderItem once=Load().Reminders.Find(x=>x.Id=="skip-once");
            Assert(once.TaskSkipped && !ReminderStore.IsTaskCompleted(once) && !once.Active && !once.PendingAlert,"skip once not distinct");
            Assert(once.SkipReason=="manual" && once.CompletedLocal==null,"manual skip metadata missing");
            Assert(act("complete","skip-once")=="invalid" && act("restore","skip-once")=="invalid" &&
                Load().Reminders.Find(x=>x.Id=="skip-once").TaskSkipped,"Closed occurrence exposed to plugin mutation");
            Assert(!MainWindow.HasOtherSeriesTasksToday(snap(),"skip-once"),"one-time skip shows whole day");
            Assert(MainWindow.HasOtherSeriesTasksToday(snap(),firstId),"hourly series missing whole day option");
            Assert(act("complete",firstId)=="ok","complete projected first");
            using(FileStream locked=new FileStream(ReminderStore.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                string rev=snap().Revision;
                Assert(act("skipDay",nextId)=="rejected" && snap().Revision==rev,"failed skip day not atomic");
            }
            Assert(act("skipDay",nextId)=="ok","skip 23 remaining slots failed");
            PluginReminderSnapshot after=snap();
            Assert(after.Rows.Length==0,"Closed slots still visible to plugin");
            Assert(Load().Reminders[0].DueLocal==ReminderStore.ToValue(first.AddDays(1)),"next day cadence changed");
            Assert(Load().Reminders.FindAll(x=>x.TaskSkipped && x.SkipReason=="manual" &&
                x.OccurrenceRepeat=="hourly" && x.OriginalDueLocal==x.DueLocal).Count==23,
                "projected skip metadata missing");
            Assert(ReminderStore.IsTaskCompleted(Load().Reminders.Find(x=>x.Id==firstId)) &&
                Load().Reminders.Find(x=>x.Id==firstId).CompletedLocal==null,"Lost closure or retained event timestamp");
            Assert(act("restore",nextId)=="invalid","Closed skip exposed to plugin mutation");
        }
        finally {w.Close();}
        Console.WriteLine("PASS: skip, atomic full-day skip, next-day cadence and separate completed state");
    }

    private static ReminderItem HistoryItem(string id, string repeat, DateTime due)
    {
        return new ReminderItem { Id=id, Title=id, Repeat=repeat, DueLocal=ReminderStore.ToValue(due),
            Active=true, TaskCompleted=false };
    }

    private static ReminderItem ClosedOccurrence(string id, string parentId, string parentRepeat,
        DateTime due, bool skipped)
    {
        ReminderItem row=HistoryItem(id,"once",due);
        row.ParentId=parentId; row.OccurrenceRepeat=parentRepeat;
        row.OriginalDueLocal=ReminderStore.ToValue(due);
        row.Active=false; row.PendingAlert=false;
        row.TaskCompleted=!skipped; row.TaskSkipped=skipped;
        if(skipped) row.SkipReason="manual";
        else row.CompletedLocal=ReminderStore.ToValue(due.AddMinutes(5));
        Assert(ReminderStore.IsValid(row),"Invalid closed occurrence fixture");
        return row;
    }

    private static void CreateJunction(string link, string target)
    {
        var info=new System.Diagnostics.ProcessStartInfo("cmd.exe",
            "/c mklink /J \""+link+"\" \""+target+"\"");
        info.UseShellExecute=false; info.CreateNoWindow=true;
        info.RedirectStandardOutput=true; info.RedirectStandardError=true;
        using(var process=System.Diagnostics.Process.Start(info))
        {
            string output=process.StandardOutput.ReadToEnd()+process.StandardError.ReadToEnd();
            process.WaitForExit();
            if(process.ExitCode!=0) throw new Exception("Cannot create junction: "+output);
        }
    }

    private static void MovedSkipWriteback()
    {
        DateTime now = DateTime.Now, today = now.Date;
        ReminderItem moved = HistoryItem("moved-live", "once", today.AddHours(23).AddMinutes(59));
        moved.OriginalDueLocal = ReminderStore.ToValue(today.AddDays(-1).AddHours(22));
        moved.Snoozed = true;
        ReminderDocument doc = new ReminderDocument { HistoryStartedLocal = ReminderStore.ToValue(today.AddDays(-2)) };
        doc.Reminders.Add(moved); ReminderStore.Save(doc);
        MainWindow w = Open();
        try {
            MethodInfo capture=typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot",Private);
            MethodInfo apply=typeof(MainWindow).GetMethod("ApplyPluginReminderAction",Private);
            Func<PluginReminderSnapshot> snap=delegate { return (PluginReminderSnapshot)capture.Invoke(w,new object[]{now}); };
            Assert(Array.Find(snap().Rows,x=>x.Id==moved.Id)!=null,"Active moved item absent today");
            var result=(PluginReminderResult)apply.Invoke(w,new object[]{new PluginReminderAction {
                Sequence=1,Revision=snap().Revision,Action="skip",Ids=new[]{moved.Id} }});
            Assert(result.Status=="ok" && Array.Find(snap().Rows,x=>x.Id==moved.Id)==null,"Moved skip still in today snapshot");
            var saved=Load().Reminders.Find(x=>x.Id==moved.Id);
            Assert(saved.TaskSkipped && saved.DueLocal==moved.OriginalDueLocal &&
                saved.SkippedScheduledDueLocal==moved.DueLocal,"Moved skip writeback wrong");
            MethodInfo local=typeof(MainWindow).GetMethod("ApplyReminderTaskActions",Private);
            Assert((bool)local.Invoke(w,new object[]{new[]{saved.Copy()},"restore",DateTime.MinValue}),"History restore failed");
            saved=Load().Reminders.Find(x=>x.Id==moved.Id);
            Assert(!saved.TaskSkipped && saved.DueLocal==moved.DueLocal && saved.SkippedScheduledDueLocal==null &&
                Array.Find(snap().Rows,x=>x.Id==moved.Id)!=null,"Restore lost actual postponed deadline");
        } finally { w.Close(); }
        Console.WriteLine("PASS moved skip API snapshot, durable writeback and history restore");
    }

    private static void MovedSkipHistory()
    {
        DateTime yesterday = new DateTime(2030, 2, 3, 22, 0, 0), today = yesterday.Date.AddDays(1);
        ReminderItem moved = HistoryItem("moved-skip", "once", today.AddMinutes(20));
        moved.OriginalDueLocal = ReminderStore.ToValue(yesterday);
        moved.Snoozed = true;
        ReminderItem oldSkip = moved.Copy(); oldSkip.Id = "legacy-skip";
        oldSkip.Active = false; oldSkip.TaskSkipped = true; oldSkip.SkipReason = "manual";
        ReminderItem completed = moved.Copy(); completed.Id = "moved-completed";
        completed.Active = false; completed.TaskCompleted = true; completed.CompletedLocal = ReminderStore.ToValue(today.AddHours(1));
        ReminderDocument live = new ReminderDocument { HistoryStartedLocal = ReminderStore.ToValue(yesterday.Date) };
        live.Reminders.AddRange(new[] { moved, oldSkip, completed });
        ReminderDocument staged; bool caughtUp;
        Assert(ReminderStore.PrepareHistoryRollover(live, today.AddHours(12), 4096, out staged, out caughtUp) && caughtUp,
            "Existing moved skip not corrected");
        Assert(staged.Reminders[0].SameState(moved) && staged.Reminders[2].SameState(completed),
            "Active/completed moved tasks must retain their scheduled day");
        ReminderItem corrected = staged.Reminders[1];
        Assert(corrected.Id == oldSkip.Id && corrected.DueLocal == moved.OriginalDueLocal &&
            corrected.SkippedScheduledDueLocal == moved.DueLocal && corrected.SkipReason == "manual" &&
            ReminderStore.IsValid(corrected) && oldSkip.DueLocal == moved.DueLocal,
            "Legacy moved skip was not atomically attributed to its original day");
        ReminderDocument again;
        Assert(!ReminderStore.PrepareHistoryRollover(staged, today.AddHours(12), 4096, out again, out caughtUp) && caughtUp,
            "Moved skip correction repeated");
        Assert(ReminderStore.PrepareHistoryRollover(staged, today.AddDays(1), 4096, out again, out caughtUp) &&
            again.Reminders[0].TaskSkipped && again.Reminders[0].DueLocal == moved.OriginalDueLocal &&
            again.Reminders[0].SkippedScheduledDueLocal == moved.DueLocal && again.Reminders[0].SkipReason == "dayEnded",
            "Automatic skip attributed to postponed day");
        ReminderItem sameDay = oldSkip.Copy(); sameDay.OriginalDueLocal = ReminderStore.ToValue(today);
        Assert(!ReminderStore.AttributeSkippedTask(sameDay), "Same-day move changed historical time");
        ReminderItem backwards = oldSkip.Copy(); backwards.OriginalDueLocal = ReminderStore.ToValue(today.AddDays(1));
        Assert(!ReminderStore.AttributeSkippedTask(backwards), "Backward move produced future history");
        ReminderItem unknown = oldSkip.Copy(); unknown.OriginalDueLocal = null;
        Assert(!ReminderStore.AttributeSkippedTask(unknown), "Invented unknown original day");
        string dbPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "appshelf-moved-skip-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try {
            SqliteReminderStore.Create(dbPath,live);
            SqliteReminderStore storage = new SqliteReminderStore(dbPath);
            string warning; bool safe;
            Assert(storage.Load(out warning,out safe).Reminders.Count==3 && safe && warning==null,"Moved skip fixture load");
            storage.Save(staged);
            var persisted=storage.Load(out warning,out safe);
            Assert(safe && warning==null && persisted.Reminders.Count==3 &&
                persisted.Reminders.Find(x=>x.Id==oldSkip.Id).SameState(corrected),"SQLite lost skip identity");
        } finally { if (System.IO.File.Exists(dbPath)) System.IO.File.Delete(dbPath); }
        Console.WriteLine("PASS moved skips: original day, active/completed unchanged, idempotence and SQLite identity");
    }

    private static void HistoryRollover()
    {
        DateTime day = new DateTime(2030, 2, 1), now = day.AddDays(3).AddHours(12);
        ReminderDocument live = new ReminderDocument { HistoryStartedLocal=ReminderStore.ToValue(day) };
        ReminderItem daily = HistoryItem("daily", "daily", day.AddHours(9));
        ReminderItem hourly = HistoryItem("hourly", "hourly", day.AddDays(2).AddHours(8));
        hourly.QuietHoursEnabled=true; hourly.QuietStartHour=22; hourly.QuietEndHour=9;
        // The detached 10:00 slot is moved to today and must not be recreated.
        DateTime detachedSlot = day.AddDays(2).AddHours(10);
        hourly.ExcludedSlots=new[]{ReminderStore.ToValue(detachedSlot)};
        ReminderItem moved=HistoryItem(ReminderStore.OccurrenceId(hourly,detachedSlot),"once",now.AddHours(1));
        moved.ParentId=hourly.Id; moved.OriginalDueLocal=ReminderStore.ToValue(detachedSlot);
        moved.OccurrenceRepeat="hourly";
        ReminderItem pendingAlert=HistoryItem("pending","once",day.AddHours(17));
        pendingAlert.Active=false; pendingAlert.PendingAlert=true;
        ReminderItem overdue=HistoryItem("overdue","once",day.AddDays(1));
        ReminderItem complete=HistoryItem("complete","once",day);
        complete.Active=false; complete.TaskCompleted=true; complete.CompletedLocal=ReminderStore.ToValue(day);
        ReminderItem skip=HistoryItem("manual","once",day);
        skip.Active=false; skip.TaskSkipped=true; skip.SkipReason="manual";
        live.Reminders.AddRange(new[]{daily,hourly,moved,pendingAlert,overdue,complete,skip});
        ReminderDocument staged; bool caughtUp;
        Assert(ReminderStore.PrepareHistoryRollover(live,now,4096,out staged,out caughtUp)&&caughtUp,
            "history reconciliation failed");
        Assert(live.Reminders.Count==7 && daily.DueLocal==ReminderStore.ToValue(day.AddHours(9)) &&
            pendingAlert.PendingAlert && overdue.Active,"staging mutated live document before durable save");
        Assert(staged.Reminders[0].DueLocal==ReminderStore.ToValue(day.AddDays(3).AddHours(9)) &&
            staged.Reminders[1].DueLocal==ReminderStore.ToValue(day.AddDays(3).AddHours(9)),
            "recurring phase changed or today's slots consumed");
        Assert(staged.Reminders[2].SameState(moved) && staged.Reminders[5].SameState(complete) &&
            staged.Reminders[6].SameState(skip),"moved/completed/manual skip changed");
        Assert(staged.Reminders.FindAll(x=>x.SkipReason=="dayEnded").Count==2 &&
            staged.Reminders.Count==7,"Generated past occurrences or lost overdue tasks");
        Assert(staged.Reminders.FindAll(x=>x.Id==moved.Id).Count==1 &&
            staged.Reminders.FindAll(x=>x.SkipReason=="dayEnded" &&
                (x.Active||x.PendingAlert||x.CompletedLocal!=null||!x.TaskSkipped)).Count==0,
            "missed history delivers notifications or duplicates moved slot");
        Assert(staged.Reminders.TrueForAll(x=>ReminderStore.IsValid(x)), "invalid staged history");
        ReminderStore.Save(staged);
        ReminderDocument saved=Load(), again;
        Assert(saved.HistoryStartedLocal==live.HistoryStartedLocal &&
            !ReminderStore.PrepareHistoryRollover(saved,now,4096,out again,out caughtUp) && caughtUp,
            "restart duplicated history or lost accounting boundary");
        // Resume bounded batches without losing slots.
        ReminderDocument partial=live;
        int rounds=0;
        do
        {
            Assert(ReminderStore.PrepareHistoryRollover(partial,now,2,out staged,out caughtUp),
                "bounded history did not progress");
            partial=staged; rounds++;
            Assert(rounds<30,"bounded history did not finish");
        } while(!caughtUp);
        Assert(partial.Reminders.Count==saved.Reminders.Count &&
            new HashSet<string>(partial.Reminders.ConvertAll(x=>x.Id)).SetEquals(saved.Reminders.ConvertAll(x=>x.Id)),
            "bounded history lost or duplicated slots");
        // Upgrade: keep historical results; no hypothetical past recurrence records.
        ReminderDocument legacy=new ReminderDocument();
        legacy.Reminders.Add(HistoryItem("legacy","daily",day.AddYears(-2).AddHours(9)));
        legacy.Reminders.Add(complete);
        Assert(ReminderStore.PrepareHistoryRollover(legacy,now,4096,out staged,out caughtUp)&&caughtUp &&
            staged.Reminders.Count==2 && staged.HistoryStartedLocal==ReminderStore.ToValue(now) &&
            staged.Reminders[0].DueLocal==ReminderStore.ToValue(now.Date.AddHours(9)) &&
            staged.Reminders[1].SameState(complete),"upgrade fabricated history or consumed today's slot");
        // Calendar and weekday cadence across leap-year/month boundaries.
        ReminderDocument calendar=new ReminderDocument {HistoryStartedLocal=ReminderStore.ToValue(new DateTime(2032,1,1))};
        ReminderItem monthly=HistoryItem("month","monthly",new DateTime(2032,1,31,10,0,0));
        monthly.RepeatDay=31;
        ReminderItem weekdays=HistoryItem("weekdays","weekdays",new DateTime(2032,2,27,8,0,0));
        calendar.Reminders.AddRange(new[]{monthly,weekdays});
        DateTime end=new DateTime(2032,3,2,12,0,0);
        Assert(ReminderStore.PrepareHistoryRollover(calendar,end,4096,out staged,out caughtUp)&&caughtUp &&
            staged.Reminders[0].DueLocal=="2032-03-31T10:00:00" &&
            staged.Reminders.Count==2 && staged.Reminders[1].DueLocal=="2032-03-02T08:00:00",
            "calendar or weekday reconciliation incorrect");
        var compact = new ReminderDocument { HistoryStartedLocal=ReminderStore.ToValue(day) };
        var root = HistoryItem("retention","daily",now.Date.AddHours(18));
        var expired = HistoryItem("expired","once",day.AddHours(18));
        expired.Active=false; expired.TaskCompleted=true; expired.ParentId=root.Id;
        expired.OriginalDueLocal=expired.DueLocal;
        var held = expired.Copy(); held.Id="effective-future"; held.DueLocal=ReminderStore.ToValue(now.AddDays(1));
        var early = expired.Copy(); early.Id="original-today"; early.OriginalDueLocal=root.DueLocal;
        var movedSkip = expired.Copy(); movedSkip.Id="skipped-future"; movedSkip.TaskCompleted=false;
        movedSkip.TaskSkipped=true; movedSkip.SkipReason="manual"; movedSkip.SkippedScheduledDueLocal=held.DueLocal;
        var pending = expired.Copy(); pending.Id="pending"; pending.TaskCompleted=false; pending.PendingAlert=true;
        compact.Reminders.AddRange(new[]{expired,held,root,early,movedSkip,pending});
        Assert(ReminderStore.PrepareHistoryRollover(compact,now,10,out staged,out caughtUp)&&caughtUp &&
            compact.Reminders.Count==6 && pending.PendingAlert && staged.Reminders.Count==5 &&
            staged.Reminders[0].SameState(held) && staged.Reminders[1].SameState(root) &&
            staged.Reminders[2].SameState(early) && staged.Reminders[3].SameState(movedSkip) &&
            staged.Reminders[4].Id==pending.Id && staged.Reminders[4].SkipReason=="dayEnded",
            "Pruning removed a protected slot, skipped a pending transition, or retained an expired result");
        Console.WriteLine("PASS: history rollover, offline slots, quiet hours, moved identity, bounded batches, legacy cutoff and leap calendar");
    }

    private static void IntegratedHistoryRollover()
    {
        DateTime today=DateTime.Now.Date, now=today.AddHours(12);
        ReminderDocument doc=new ReminderDocument {HistoryStartedLocal=ReminderStore.ToValue(today.AddDays(-3))};
        ReminderItem root=HistoryItem("offline-root","daily",today.AddDays(-3).AddHours(23));
        ReminderItem old=HistoryItem("offline-alert","once",today.AddDays(-1));
        old.Active=false; old.PendingAlert=true;
        doc.Reminders.AddRange(new[]{root,old});
        ReminderStore.Save(doc);
        MainWindow w=Open();
        try
        {
            ReminderDocument live=(ReminderDocument)Get(w,"_reminderDocument");
            ReminderItem original=live.Reminders[1];
            MethodInfo reconcile=typeof(MainWindow).GetMethod("ReconcileReminderHistory",Private);
            Func<DateTime,bool> run=delegate(DateTime date){return (bool)reconcile.Invoke(w,new object[]{date});};
            string before=File.ReadAllText(ReminderStore.FilePath);
            using(FileStream locked=new FileStream(ReminderStore.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Assert(!run(now)&&live.Reminders.Count==2&&original.PendingAlert&&File.ReadAllText(ReminderStore.FilePath)==before,
                    "Failed reconciliation changed live or disk state");
            }
            Assert(run(now)&&live.Reminders.Count==2&&Object.ReferenceEquals(original,live.Reminders[1])&&
                original.TaskSkipped&&!original.PendingAlert&&Pending(w).Count==0,
                "Integrated reconciliation did not close old alert or preserve identity");
            Assert(run(now)&&Load().Reminders.Count==2,"Repeated tick duplicated history");
            Assert(ApplyTasks(w,"restore",DateTime.MinValue,original.Copy())&&original.RestoredLocal!=null&&
                !ReminderStore.IsTaskClosed(original)&&original.DueLocal==old.DueLocal,
                "Past restore changed planned date or failed");
            ReminderDocument staged; bool caughtUp;
            Assert(!ReminderStore.PrepareHistoryRollover(live,now,4096,out staged,out caughtUp)&&caughtUp,
                "Restored task immediately closed again");
            Assert(ReminderStore.PrepareHistoryRollover(live,now.AddDays(1),4096,out staged,out caughtUp)&&
                staged.Reminders[1].TaskSkipped&&staged.Reminders[1].RestoredLocal==null,
                "Restored task did not expire next day");
        }
        finally { w.Close(); }
        // Actual timer startup, no old alert replay, even on first launch.
        ReminderDocument startup=new ReminderDocument {HistoryStartedLocal=ReminderStore.ToValue(today.AddDays(-2))};
        ReminderItem alert=HistoryItem("startup-old","once",today.AddDays(-1));
        alert.Active=false; alert.PendingAlert=true; startup.Reminders.Add(alert);
        ReminderStore.Save(startup);
        w=Open();
        try
        {
            Start(w);
            Assert(Load().Reminders[0].TaskSkipped&&!Load().Reminders[0].PendingAlert&&Pending(w).Count==0,
                "Startup replayed an expired alert");
        }
        finally { w.Close(); }
        Console.WriteLine("PASS: live history reconciliation, save failure/retry, restored task grace day and startup without stale alerts");
    }

    private static void StorageScale()
    {
        string directory=Path.Combine(ConfigStore.DirectoryPath,"history-scale");
        string path=Path.Combine(directory,"reminders.json");
        IReminderStore storage=new JsonReminderStore(path);
        try
        {
            string warning; bool safe;
            Assert(storage.Load(out warning,out safe).Reminders.Count==0&&safe&&warning==null,
                "Empty isolated JSON store failed");
            DateTime start=new DateTime(2020,1,1,8,0,0);
            foreach(int count in new[]{50000,100000})
            {
                ReminderDocument doc=new ReminderDocument {HistoryStartedLocal=ReminderStore.ToValue(start)};
                for(int i=0;i<count;i++)
                {
                    DateTime due=start.AddMinutes(30L*i);
                    ReminderItem row=HistoryItem("scale-"+i,"once",due);
                    row.Title="Синтетическое дело для измерения производительности "+(i%100);
                    row.Active=false;
                    row.ParentId="series-"+(i%100);
                    row.OccurrenceRepeat="daily";
                    row.OriginalDueLocal=ReminderStore.ToValue(due);
                    row.TaskCompleted=i%3!=0;
                    row.TaskSkipped=i%3==0;
                    row.CompletedLocal=row.TaskCompleted==true?ReminderStore.ToValue(due.AddMinutes(15)):null;
                    row.SkipReason=row.TaskSkipped?"dayEnded":null;
                    doc.Reminders.Add(row);
                }
                var watch=System.Diagnostics.Stopwatch.StartNew();
                storage.Save(doc); watch.Stop(); long save=watch.ElapsedMilliseconds;
                long bytes=new FileInfo(path).Length;
                watch.Restart();
                ReminderDocument loaded=storage.Load(out warning,out safe); watch.Stop(); long load=watch.ElapsedMilliseconds;
                Assert(safe&&warning==null&&loaded.Reminders.Count==count&&loaded.HistoryStartedLocal==doc.HistoryStartedLocal,
                    "Large history roundtrip count or metadata mismatch");
                for(int i=0;i<count;i++) Assert(loaded.Reminders[i].SameState(doc.Reminders[i]),"Large history row mismatch "+i);
                // Measure normal whole-document replacement, not only first creation.
                loaded.Reminders[count-1].Title="Изменение последней записи";
                watch.Restart(); storage.Save(loaded); watch.Stop(); long replace=watch.ElapsedMilliseconds;
                Assert(File.Exists(path+".bak")&&!File.Exists(path+".tmp"),"Large atomic replacement lost backup or temp cleanup");
                ReminderDocument updated=storage.Load(out warning,out safe);
                Assert(safe&&updated.Reminders[count-1].SameState(loaded.Reminders[count-1]),"Large replacement not durable");
                Console.WriteLine("HISTORY BENCHMARK rows="+count+" bytes="+bytes+" saveMs="+save+" loadMs="+load+" replaceMs="+replace);
            }
            // Verify corrupt-file fallback remains read-only and does not touch the real profile.
            File.WriteAllText(path,"{invalid");
            ReminderDocument fallback=storage.Load(out warning,out safe);
            Assert(!safe&&!String.IsNullOrEmpty(warning)&&fallback.Reminders.Count==100000&&File.ReadAllText(path)=="{invalid",
                "Corrupt large history fallback silently overwrote data");
            Console.WriteLine("PASS: isolated IReminderStore JSON implementation; 50k/100k history roundtrip and atomic replacement");
        }
        finally { if(Directory.Exists(directory)) Directory.Delete(directory,true); }
    }

    private static void SqliteStorage()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"sqlite-test");
        Directory.CreateDirectory(folder);
        string json=Path.Combine(folder,"reminders.json"), db=Path.Combine(folder,"История.sqlite");
        DateTime start=new DateTime(2020,1,1,8,0,0);
        var document=new ReminderDocument {HistoryStartedLocal=ReminderStore.ToValue(start)};
        for(int i=0;i<100000;i++)
        {
            DateTime due=start.AddMinutes(30L*i);
            var item=HistoryItem("sqlite-"+i,"once",due);
            item.Title="История 'тест' "+i;
            item.ParentId="series-"+(i%100); item.OccurrenceRepeat="daily";
            item.OriginalDueLocal=item.DueLocal; item.Active=false;
            item.TaskSkipped=i%3==0; item.TaskCompleted=!item.TaskSkipped;
            item.SkipReason=item.TaskSkipped?"dayEnded":null;
            item.CompletedLocal=item.TaskSkipped?null:ReminderStore.ToValue(due.AddMinutes(10));
            document.Reminders.Add(item);
        }
        // Include a live recurring cursor with optional fields/exclusion.
        var cursor=HistoryItem("series-0","hourly",start.AddYears(10));
        cursor.RepeatHours=2; cursor.QuietHoursEnabled=true; cursor.QuietStartHour=23; cursor.QuietEndHour=7;
        cursor.ExcludedSlots=new[]{ReminderStore.ToValue(start.AddYears(10).AddHours(2))};
        document.Reminders.Add(cursor);
        var jsonStore=new JsonReminderStore(json); jsonStore.Save(document);
        string originalHash;
        using(var sha=System.Security.Cryptography.SHA256.Create())
        using(var f=File.OpenRead(json)) originalHash=Convert.ToBase64String(sha.ComputeHash(f));
        var watch=System.Diagnostics.Stopwatch.StartNew();
        SqliteReminderStore.CreateFromJson(json,db); watch.Stop();
        long migration=watch.ElapsedMilliseconds;
        var storage=new SqliteReminderStore(db);
        string warning; bool safe;
        watch.Restart(); ReminderDocument loaded=storage.Load(out warning,out safe); watch.Stop(); long read=watch.ElapsedMilliseconds;
        Assert(safe&&warning==null&&loaded.Reminders.Count==document.Reminders.Count&&loaded.HistoryStartedLocal==document.HistoryStartedLocal,"SQLite migration mismatch");
        for(int i=0;i<loaded.Reminders.Count;i++) Assert(loaded.Reminders[i].SameState(document.Reminders[i]),"SQLite row mismatch "+i);
        // The previous history pages and period totals no longer exist.
        Assert(typeof(SqliteReminderStore).GetMethod("QueryHistory",Private)==null,"SQLite still exposes user history");
        var stale=new SqliteReminderStore(db); var staleDoc=stale.Load(out warning,out safe); Assert(safe,"Stale test load");
        loaded.Reminders[50000].Title="Изменено";
        watch.Restart(); storage.Save(loaded); watch.Stop(); long save=watch.ElapsedMilliseconds;
        bool refused=false; try { stale.Save(staleDoc); } catch(IOException) { refused=true; }
        Assert(refused,"Stale writer accepted");
        // Transaction cannot acquire a write lock; retry after release must work.
        loaded.Reminders[50001].Title="Повтор";
        using(var blocked=new ReminderSqlConnection(db,2))
        {
            blocked.Exec("BEGIN IMMEDIATE;");
            refused=false; try { storage.Save(loaded); } catch(IOException) { refused=true; }
            Assert(refused,"Competing writer accepted");
            blocked.Exec("ROLLBACK;");
        }
        var check=new SqliteReminderStore(db); var persisted=check.Load(out warning,out safe);
        Assert(safe&&persisted.Reminders[50001].SameState(document.Reminders[50001]),"Failed save changed stored row");
        storage.Save(loaded);
        loaded.Reminders.RemoveAt(loaded.Reminders.Count-1);
        loaded.Reminders.Add(HistoryItem("replacement","once",start.AddYears(10)));
        storage.Save(loaded);
        persisted=check.Load(out warning,out safe);
        Assert(safe&&persisted.Reminders.Count==loaded.Reminders.Count&&persisted.Reminders[50000].Title=="Изменено"&&
            persisted.Reminders[50001].Title=="Повтор"&&persisted.Reminders[persisted.Reminders.Count-1].Id=="replacement","SQLite reopen mismatch");
        // Invalid or duplicate source must never replace/create a database.
        refused=false; try { SqliteReminderStore.CreateFromJson(json,db); } catch(IOException) { refused=true; }
        Assert(refused,"Existing database overwritten");
        string bad=Path.Combine(folder,"bad.json"), target=Path.Combine(folder,"bad.sqlite");
        File.WriteAllText(bad,"{invalid"); refused=false;
        try { SqliteReminderStore.CreateFromJson(bad,target); } catch(InvalidDataException) { refused=true; }
        Assert(refused&&!File.Exists(target),"Corrupt source migrated");
        var duplicate=new ReminderDocument(); duplicate.Reminders.Add(HistoryItem("same","once",start)); duplicate.Reminders.Add(HistoryItem("same","once",start));
        refused=false; try { SqliteReminderStore.Create(target,duplicate); } catch(InvalidDataException) { refused=true; }
        Assert(refused&&!File.Exists(target),"Duplicate ID silently dropped");
        File.WriteAllText(target,"broken"); var corrupt=new SqliteReminderStore(target);
        corrupt.Load(out warning,out safe); Assert(!safe&&warning!=null,"Corrupt DB accepted");
        refused=false; try { corrupt.Save(document); } catch(InvalidOperationException) { refused=true; }
        Assert(refused&&File.ReadAllText(target)=="broken","Corrupt DB overwritten");
        using(var sha=System.Security.Cryptography.SHA256.Create())
        using(var f=File.OpenRead(json)) Assert(Convert.ToBase64String(sha.ComputeHash(f))==originalHash,"Migration modified source JSON");
        Console.WriteLine("SQLITE HISTORY BENCHMARK rows="+document.Reminders.Count+" bytes="+new FileInfo(db).Length+" migrationMs="+migration+" loadMs="+read+" updateMs="+save);
        Console.WriteLine("PASS: SQLite migration, all row fields, incremental write, stale writer, busy retry, add/delete, invalid source/duplicate/corruption and intact JSON");
    }

    private static void SqliteProfileTransition()
    {
        string root=Path.Combine(ConfigStore.DirectoryPath,"sqlite-transition");
        DateTime due=new DateTime(2026,1,1,8,0,0);
        Func<string,ReminderDocument> fixture=delegate(string title) {
            var result=new ReminderDocument {HistoryStartedLocal=ReminderStore.ToValue(due)};
            var row=HistoryItem("stable-id","once",due); row.Title=title; result.Reminders.Add(row); return result;
        };
        string folder=Path.Combine(root,"normal"); Directory.CreateDirectory(folder);
        string json=Path.Combine(folder,"reminders.json"), db=Path.Combine(folder,"reminders.sqlite");
        var legacy=new JsonReminderStore(json); legacy.Save(fixture("Original"));
        string original=File.ReadAllText(json);
        var transition=new ReminderProfileTransition(folder);
        ReminderDocument document;
        var store=transition.Activate(out document);
        Assert(transition.IsActivated&&document.Reminders[0].Title=="Original","Activation failed");
        document.Reminders[0].Title="New SQLite value"; store.Save(document);
        var reopened=new ReminderProfileTransition(folder);
        reopened.Activate(out document);
        Assert(document.Reminders[0].Title=="New SQLite value"&&File.ReadAllText(json)==original,"Restart migrated stale JSON");
        legacy.Save(fixture("Legacy version edited"));
        bool refused=false;
        try { reopened.Activate(out document); } catch(InvalidDataException) { refused=true; }
        Assert(refused&&File.ReadAllText(json).Contains("Legacy version edited"),"Legacy edit silently ignored");
        string warning; bool safe;
        Assert(new SqliteReminderStore(db).Load(out warning,out safe).Reminders[0].Title=="New SQLite value"&&safe,"Legacy edit touched DB");
        // Emulate interruption after database publication, before activation marker.
        folder=Path.Combine(root,"interrupted"); Directory.CreateDirectory(folder);
        json=Path.Combine(folder,"reminders.json"); db=Path.Combine(folder,"reminders.sqlite");
        legacy=new JsonReminderStore(json); legacy.Save(fixture("Recovery"));
        SqliteReminderStore.CreateFromJson(json,db);
        transition=new ReminderProfileTransition(folder);
        transition.Activate(out document);
        Assert(transition.IsActivated&&document.Reminders[0].Title=="Recovery","Verified interrupted migration not resumed");
        // An unmarked but different database is never silently replaced or adopted.
        folder=Path.Combine(root,"conflict"); Directory.CreateDirectory(folder);
        json=Path.Combine(folder,"reminders.json"); db=Path.Combine(folder,"reminders.sqlite");
        legacy=new JsonReminderStore(json); legacy.Save(fixture("JSON"));
        SqliteReminderStore.Create(db,fixture("SQLite"));
        transition=new ReminderProfileTransition(folder);
        refused=false; try { transition.Activate(out document); } catch(InvalidDataException) { refused=true; }
        Assert(refused&&!transition.IsActivated&&File.ReadAllText(json).Contains("JSON"),"Conflicting data adopted");
        // Same rows but advanced revision is not a fresh migration artifact.
        folder=Path.Combine(root,"advanced"); Directory.CreateDirectory(folder);
        json=Path.Combine(folder,"reminders.json"); db=Path.Combine(folder,"reminders.sqlite");
        new JsonReminderStore(json).Save(fixture("Same")); SqliteReminderStore.CreateFromJson(json,db);
        store=new SqliteReminderStore(db); document=store.Load(out warning,out safe); store.Save(document);
        transition=new ReminderProfileTransition(folder);
        refused=false; try { transition.Activate(out document); } catch(InvalidDataException) { refused=true; }
        Assert(refused&&!transition.IsActivated,"Advanced unmarked DB adopted");
        // A missing active DB must never cause a new migration from old JSON.
        folder=Path.Combine(root,"missing"); Directory.CreateDirectory(folder);
        json=Path.Combine(folder,"reminders.json"); db=Path.Combine(folder,"reminders.sqlite");
        new JsonReminderStore(json).Save(fixture("Old")); transition=new ReminderProfileTransition(folder);
        transition.Activate(out document); File.Delete(db);
        refused=false; try { transition.Activate(out document); } catch(InvalidDataException) { refused=true; }
        Assert(refused&&!File.Exists(db)&&transition.IsActivated,"Missing DB recreated from old JSON");
        folder=Path.Combine(root,"new"); transition=new ReminderProfileTransition(folder);
        transition.Activate(out document);
        Assert(transition.IsActivated&&document.Reminders.Count==0,"New empty profile not initialized");
        folder=Path.Combine(root,"damaged"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"reminders.json.bak"),"recovery");
        transition=new ReminderProfileTransition(folder);
        refused=false; try { transition.Activate(out document); } catch(InvalidDataException) { refused=true; }
        Assert(refused&&!transition.IsActivated&&!File.Exists(Path.Combine(folder,"reminders.sqlite")),"Recovery-only JSON silently lost");
        // Corrupt marker fails closed.
        folder=Path.Combine(root,"new"); File.WriteAllText(Path.Combine(folder,"reminders.sqlite.active"),"bad");
        refused=false; try { new ReminderProfileTransition(folder).Activate(out document); } catch(InvalidDataException) { refused=true; }
        Assert(refused,"Invalid marker accepted");
        Console.WriteLine("PASS: SQLite profile activation, idempotent restart, legacy conflict, verified interrupted migration, unmarked/advanced conflict, missing DB, recovery-only source and bad marker");
    }

    private static void SqliteBackupAndRollback()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"sqlite-backup");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite"), raw=Path.Combine(folder,"snapshot.sqlite");
        string portable=Path.Combine(folder,"portable.zip"), exported=Path.Combine(folder,"portable.json");
        var original=new ReminderDocument { HistoryStartedLocal="2020-01-01T00:00:00" };
        DateTime start=new DateTime(2020,1,1);
        for(int i=0;i<100000;i++)
        {
            DateTime due=start.AddHours(i);
            var row=HistoryItem("backup-"+i,"once",due);
            row.Title="Сохранённое дело "+i; row.ParentId="series-"+(i%20); row.OccurrenceRepeat="hourly";
            row.Active=false; row.TaskCompleted=i%3!=0; row.TaskSkipped=i%3==0;
            row.OriginalDueLocal=row.DueLocal;
            row.SkipReason=row.TaskSkipped?"dayEnded":null;
            row.CompletedLocal=row.TaskSkipped?null:ReminderStore.ToValue(due.AddMinutes(5));
            original.Reminders.Add(row);
        }
        SqliteReminderStore.Create(path,original);
        var writer=new SqliteReminderStore(path);
        string warning; bool safe;
        var live=writer.Load(out warning,out safe);
        Assert(safe,"Backup fixture load failed");
        var stale=new SqliteReminderStore(path);
        var staleDoc=stale.Load(out warning,out safe);
        Assert(safe,"Stale backup fixture failed");
        long rev=writer.CreateSnapshot(raw), portableRev;
        var portableDoc=writer.ReadSnapshot(out portableRev);
        Assert(rev==1&&portableRev==rev&&portableDoc.Reminders.Count==100000,"Snapshot not coherent");
        Assert(!File.Exists(raw+"-journal")&&!File.Exists(raw+"-wal")&&!File.Exists(raw+"-shm"),"Snapshot requires sidecars");
        BackupStore.ExportReminders(exported,portableDoc);
        BackupStore.ExportAll(portable,new AppConfig { ShowWeather=false,ShowNetwork=false },portableDoc);
        var json=BackupStore.ImportReminders(exported);
        var zip=BackupStore.ReadReminderBackup(portable);
        Assert(json.HistoryStartedLocal==original.HistoryStartedLocal&&zip.HistoryStartedLocal==original.HistoryStartedLocal&&
            json.Reminders.Count==100000&&zip.Reminders.Count==100000,"Portable snapshot lost history");
        for(int i=0;i<100000;i++) Assert(json.Reminders[i].SameState(original.Reminders[i])&&
            zip.Reminders[i].SameState(original.Reminders[i]),"Portable snapshot row mismatch "+i);
        live.Reminders[42].Title="Changed after backup";
        writer.Save(live);
        long newer;
        Assert(stale.ReadSnapshot(out newer).Reminders[42].Title=="Changed after backup"&&newer>rev,
            "Independent snapshot stale");
        bool refused=false; try { stale.Save(staleDoc); } catch(IOException) { refused=true; }
        Assert(refused,"Backup read refreshed stale writer revision");
        // A snapshot made while another connection has an uncommitted change
        // must contain only the committed state.
        string during=Path.Combine(folder,"during-write.sqlite");
        using(var blocked=new ReminderSqlConnection(path,2))
        {
            blocked.Exec("BEGIN IMMEDIATE; UPDATE metadata SET revision=999;");
            long snap=writer.CreateSnapshot(during);
            Assert(snap==newer,"Snapshot included uncommitted revision");
            refused=false; try { writer.RestoreSnapshot(raw); } catch(IOException) { refused=true; }
            Assert(refused,"Restore succeeded through competing lock");
            blocked.Exec("ROLLBACK;");
        }
        long current;
        Assert(writer.ReadSnapshot(out current).Reminders[42].Title=="Changed after backup"&&current==newer,
            "Failed restore modified DB");
        writer.RestoreSnapshot(raw);
        var restored=writer.ReadSnapshot(out current);
        Assert(current>newer&&restored.HistoryStartedLocal==original.HistoryStartedLocal&&restored.Reminders.Count==100000,
            "Restore rewound revision or lost metadata");
        for(int i=0;i<100000;i++) Assert(restored.Reminders[i].SameState(original.Reminders[i]),"Raw snapshot restore mismatch "+i);
        refused=false; try { stale.Save(staleDoc); } catch(IOException) { refused=true; }
        Assert(refused,"Rollback revived a stale writer");
        restored.Reminders[1].Title="Changed again"; writer.Save(restored); writer.Save(zip);
        Assert(writer.ReadSnapshot(out current).Reminders[1].SameState(original.Reminders[1]),"ZIP logical restore failed");
        string bad=Path.Combine(folder,"corrupt.sqlite"); File.WriteAllText(bad,"broken");
        long before=current;
        refused=false; try { writer.RestoreSnapshot(bad); } catch(IOException) { refused=true; }
        Assert(refused&&writer.ReadSnapshot(out current).Reminders[1].SameState(original.Reminders[1])&&current==before,
            "Corrupt snapshot changed live state");
        refused=false; try { writer.CreateSnapshot(raw); } catch(IOException) { refused=true; }
        Assert(refused,"Existing snapshot overwritten");
        refused=false; try { writer.CreateSnapshot(path); } catch(IOException) { refused=true; }
        Assert(refused,"Live database targeted by backup");
        Console.WriteLine("PASS: SQLite 100k online snapshot, committed-only backup, portable JSON/ZIP, transactional rollback, monotonic revision, stale writer, lock/corrupt backup rejection");
    }

    private static void CommonSyncScheduleProjection()
    {
        DateTime due=new DateTime(2027,2,28,9,0,0);
        var monthly=HistoryItem("monthly-legacy","monthly",due);
        monthly.RepeatDay=31;
        var first=ReminderSyncSeries.Project(monthly);
        var advanced=ReminderStore.AfterOccurrence(monthly,due);
        Assert(advanced.DueLocal=="2027-03-31T09:00:00"&&advanced.SyncAnchorLocal==monthly.DueLocal,
            "Calendar cursor did not retain original sync anchor");
        Assert(first.Encode()==ReminderSyncSeries.Project(advanced).Encode(),
            "Local delivery became a synced schedule edit");
        var disabled=ReminderStore.WithReminderEnabled(advanced,false);
        Assert(!ReminderSyncSeries.Project(disabled).Active&&ReminderSyncSeries.Project(disabled).DueLocal==first.DueLocal,
            "Projection confused user intent and schedule");
        var edited=advanced.Copy(); edited.Title="New title";
        ReminderStore.PreserveReminderIntent(edited,advanced);
        Assert(edited.SyncAnchorLocal==first.DueLocal,"Title edit moved sync anchor");
        edited.DueLocal=ReminderStore.ToValue(due.AddMonths(2).AddDays(2)); edited.RepeatDay=30;
        ReminderStore.PreserveReminderIntent(edited,advanced);
        Assert(edited.SyncAnchorLocal==edited.DueLocal,"Schedule edit kept stale anchor");
        var once=HistoryItem("once-legacy","once",due);
        var delivered=ReminderStore.AfterOccurrence(once,due);
        Assert(ReminderSyncSeries.Project(once).Encode()==ReminderSyncSeries.Project(delivered).Encode(),
            "Local one-off delivery changed synchronized intent");
        var hourly=HistoryItem("hourly-legacy","hourly",due);
        hourly.QuietHoursEnabled=true; hourly.QuietStartHour=22; hourly.QuietEndHour=8;
        var dto=ReminderSyncSeries.Project(hourly);
        Assert(dto.HourInterval==1&&dto.QuietStartHour==22&&dto.QuietEndHour==8,
            "Legacy hourly default or quiet-hours mapping lost");
        string payload=dto.Encode();
        Assert(payload.Contains("\"hourInterval\":1")&&!payload.Contains("syncAnchorLocal")&&!payload.Contains("lastHandledLocal")&&
            !payload.Contains("onceDeliveryConsumed")&&!payload.Contains("repeatHours"),"Wrong wire field mapping");
        var ambiguous=once.Copy(); ambiguous.Active=false;
        bool refused=false; try { ReminderSyncSeries.Project(ambiguous); } catch(InvalidDataException) { refused=true; }
        Assert(refused,"Ambiguous inactive legacy reminder silently exported");
        var child=once.Copy(); child.ParentId=monthly.Id;
        refused=false; try { ReminderSyncSeries.Project(child); } catch(InvalidDataException) { refused=true; }
        Assert(refused,"History row exported as separate reminder");
        Console.WriteLine("PASS: compatible series projection, original calendar anchor and local delivery isolation");
    }

    private static void ExplicitReminderEnableIntent()
    {
        DateTime due=new DateTime(2026,12,12,9,0,0);
        var once=HistoryItem("toggle-once","once",due);
        var disabled=ReminderStore.WithReminderEnabled(once,false);
        Assert(once.Active&&once.ExplicitlyActive==null,"Toggle modified original before save");
        Assert(!disabled.Active&&disabled.ExplicitlyActive==false&&!ReminderStore.IsTaskClosed(disabled),"Disable became completion");
        var reenabled=ReminderStore.WithReminderEnabled(disabled,true);
        Assert(reenabled.Active&&reenabled.ExplicitlyActive==true,"Future one-off did not rearm");
        var delivered=ReminderStore.AfterOccurrence(reenabled,due);
        Assert(!delivered.Active&&delivered.ExplicitlyActive==true&&delivered.OnceDeliveryConsumed==true,"Delivery changed user intent");
        var cycled=ReminderStore.WithReminderEnabled(ReminderStore.WithReminderEnabled(delivered,false),true);
        Assert(!cycled.Active&&cycled.ExplicitlyActive==true,"Re-enable replayed delivered alarm");
        ReminderItem edited=disabled.Copy(); edited.Title="Edited"; edited.Active=true;
        ReminderStore.PreserveReminderIntent(edited,disabled);
        Assert(!edited.Active&&edited.ExplicitlyActive==false,"Edit re-enabled reminder");
        var series=HistoryItem("toggle-series","daily",due);
        var offSeries=ReminderStore.WithReminderEnabled(series,false);
        Assert(!offSeries.Active&&offSeries.DueLocal==series.DueLocal&&!ReminderStore.IsTaskClosed(offSeries),"Disabling changed schedule");
        var doc=new ReminderDocument {HistoryStartedLocal=ReminderStore.ToValue(due)};
        doc.Reminders.Add(disabled); doc.Reminders.Add(offSeries);
        ReminderDocument pending; bool caughtUp;
        ReminderStore.PrepareHistoryRollover(doc,due.AddDays(1),100,out pending,out caughtUp);
        Assert(pending.Reminders[0].SameState(disabled)&&pending.Reminders[1].SameState(offSeries),"Disabled reminder was treated as missed");
        string folder=Path.Combine(ConfigStore.DirectoryPath,"explicit-enable");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"reminders.sqlite");
        SqliteReminderStore.Create(path,doc);
        long revision;
        var read=new SqliteReminderStore(path).ReadSnapshot(out revision);
        Assert(read.Reminders[0].SameState(disabled)&&read.Reminders[1].SameState(offSeries),"SQLite lost enable intent");
        var json=new JsonReminderStore(Path.Combine(folder,"reminders.json"));
        json.Save(doc);
        string warning; bool safe;
        read=json.Load(out warning,out safe);
        Assert(safe&&read.Reminders[0].SameState(disabled)&&read.Reminders[1].SameState(offSeries),"JSON lost enable intent");
        Console.WriteLine("PASS: explicit enable intent, delivery separation and disabled state persistence");
    }

    private static void SqliteFirstSyncPreparation()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"sqlite-first-sync");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite"), backup=Path.Combine(folder,"before-sync.sqlite");
        var original=new ReminderDocument { HistoryStartedLocal="2026-12-01T00:00:00" };
        var first=HistoryItem("existing-pc-id","daily",new DateTime(2026,12,12,9,0,0));
        var second=HistoryItem("another-pc-id","once",new DateTime(2026,12,12,11,0,0));
        first.Title=second.Title="Same title, distinct reminders";
        original.Reminders.Add(first); original.Reminders.Add(second);
        SqliteReminderStore.Create(path,original);
        var store=new SqliteReminderStore(path);
        long revision;
        var prepared=store.PrepareFirstSyncSnapshot(backup,out revision);
        Assert(revision==1&&prepared.Reminders.Count==2&&File.Exists(backup),
            "First sync did not create a coherent backup");
        Assert(prepared.Reminders[0].SameState(first)&&prepared.Reminders[1].SameState(second),
            "First sync preparation changed reminders");
        long actual;
        var backedUp=new SqliteReminderStore(backup).ReadSnapshot(out actual);
        Assert(actual==revision&&backedUp.Reminders[0].SameState(first)&&backedUp.Reminders[1].SameState(second),
            "Backup must contain the preview's exact data");
        bool refused=false;
        try { store.PrepareFirstSyncSnapshot(backup,out actual); } catch(IOException) { refused=true; }
        Assert(refused,"First sync overwrote an existing backup");
        var unchanged=store.ReadSnapshot(out actual);
        Assert(actual==revision&&unchanged.Reminders[0].SameState(first)&&unchanged.Reminders[1].SameState(second),
            "Failed first-sync preparation modified live reminders");
        Console.WriteLine("PASS: first-sync verified backup and immutable preview source");
    }

    private static void SqliteConfirmedInitialSeriesMerge()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"sqlite-confirmed-first-sync");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        var doc=new ReminderDocument();
        var due=new DateTime(2027,2,28,9,0,0);
        var pc=HistoryItem("pc-existing","daily",due);
        var shared=HistoryItem("shared-existing","monthly",due); shared.RepeatDay=31;
        var closed=HistoryItem("history-existing","once",due.AddDays(-1)); closed.Active=false; closed.TaskCompleted=true;
        doc.Reminders.Add(pc); doc.Reminders.Add(shared); doc.Reminders.Add(closed);
        SqliteReminderStore.Create(path,doc);
        var store=new SqliteReminderStore(path);
        var phone=HistoryItem("phone-existing","once",due.AddHours(2)); phone.Title=pc.Title;
        var remote=new ReminderSyncEnvelope { Collection="reminders",RecordId=phone.Id,DeviceId="phone",
            Counter=1,SchemaVersion=1,Payload=ReminderSyncSeries.Project(phone).Encode() };
        var matching=new ReminderSyncEnvelope { Collection="reminders",RecordId=shared.Id,DeviceId="phone",
            Counter=2,SchemaVersion=1,Payload=ReminderSyncSeries.Project(shared).Encode() };
        var tombstone=new ReminderSyncEnvelope { Collection="reminders",RecordId="already-deleted",DeviceId="phone",
            Counter=3,SchemaVersion=1,Payload=null };
        var inventory=new[]{remote,matching,tombstone};
        string backup=Path.Combine(folder,"before.sqlite");
        var plan=ReminderInitialSeriesSync.Prepare(store,backup,inventory);
        Assert(plan.Preview.CanProceed&&plan.Preview.UploadIds.Count==1&&plan.Preview.DownloadIds.Count==1&&
            plan.Preview.MatchingIds.Count==1&&plan.Preview.RetainedLocalRows==1,"Incorrect initial plan");
        bool refused=false;
        try { plan.Confirm(store,new[]{remote,matching}); } catch(IOException) { refused=true; }
        Assert(refused&&store.ReadRevision()==1,"Stale remote preview changed database");
        refused=false;
        try { plan.Confirm(new SqliteReminderStore(path),inventory); } catch(InvalidOperationException) { refused=true; }
        Assert(refused&&store.ReadRevision()==1,"Confirmation token accepted different store");
        var merged=plan.Confirm(store,inventory);
        Assert(merged.Reminders.Count==4&&merged.Reminders[0].SameState(pc)&&
            merged.Reminders[1].SameState(shared)&&merged.Reminders[2].SameState(closed)&&
            merged.Reminders[3].Id==phone.Id&&merged.Reminders[3].Title==pc.Title,
            "Confirmed first merge modified existing local data or lost same-title reminder");
        long revision;
        var snap=new SqliteReminderStore(backup).ReadSnapshot(out revision);
        Assert(revision==1&&ReminderInitialSeriesSync.SameDocument(snap,doc),"First merge changed recovery backup");
        var live=new SqliteReminderStore(path).ReadSnapshot(out revision);
        Assert(revision==2&&ReminderInitialSeriesSync.SameDocument(live,merged),"First merge did not persist");
        using(var db=new ReminderSqlConnection(path,2))
        {
            db.Exec("BEGIN IMMEDIATE;");
            var journal=new ReminderSqlSyncJournal(db);
            Assert(journal.Pending(10).Count==1&&journal.Pending(10)[0].RecordId==pc.Id&&
                journal.Pending(10)[0].Counter>3&&journal.Current("reminders",tombstone.RecordId).Payload==null&&
                journal.Current("reminders",phone.Id).SameEnvelope(remote),"Atomic initial journal lost data or echoed remote");
            db.Exec("ROLLBACK;");
        }
        refused=false;
        try { plan.Confirm(store,inventory); } catch(IOException) { refused=true; }
        Assert(refused&&store.ReadRevision()==2,"Preview was reusable after merge");
        Console.WriteLine("PASS: confirmed first-sync additive merge, backup intact, atomic journal and stale preview rejection");
    }

    private static void CloudSyncLocalOnlyRows()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"cloud-sync-local-only");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        var due=new DateTime(2027,4,1,9,0,0);
        var valid=HistoryItem("valid-root","daily",due);
        var snoozed=HistoryItem("snoozed-root","once",due.AddHours(1));
        snoozed.Snoozed=true;
        var child=HistoryItem("detached-child","once",due.AddHours(2));
        child.ParentId=valid.Id;
        var document=new ReminderDocument { HistoryStartedLocal="2026-12-01T00:00:00" };
        document.Reminders.Add(valid); document.Reminders.Add(snoozed); document.Reminders.Add(child);
        SqliteReminderStore.Create(path,document);
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        var preview=client.PrepareFirstSync(Path.Combine(folder,"before.sqlite"));
        Assert(preview.CanProceed&&preview.RemoteAdditions==1&&preview.Plan.Preview.RetainedLocalRows==2,
            "Local-only occurrence actions blocked or leaked into the first sync");
        client.ConfirmFirstSync(preview);
        client.Synchronize();
        Assert(cloud.ChangeCount()==1,"Local-only occurrence was uploaded as a series");
        long revision;
        var merged=store.ReadSnapshot(out revision);
        Assert(revision==2&&merged.Reminders.Count==3&&
            merged.Reminders.Find(delegate(ReminderItem row){return row.Id=="snoozed-root";})!=null&&
            merged.Reminders.Find(delegate(ReminderItem row){return row.Id=="detached-child";})!=null,
            "First sync dropped local-only occurrence data");
        merged.Reminders.Find(delegate(ReminderItem row){return row.Id=="valid-root";}).ExcludedSlots=
            new[]{"2027-04-01T09:00:00"};
        merged.Reminders.Find(delegate(ReminderItem row){return row.Id=="valid-root";}).Title="Renamed on PC";
        store.Save(merged);
        Assert(store.HasPendingChanges(),"Series rename with exclusions was not journaled");
        var remote=new ReminderSyncEnvelope { Collection="reminders",RecordId="valid-root",DeviceId="phone",
            Counter=10,SchemaVersion=1,Payload=ReminderSyncSeries.Project(
                HistoryItem("valid-root","weekly",due.AddDays(1))).Encode() };
        cloud.Put(remote);
        var conflict=client.Synchronize();
        Assert(conflict.ConflictCount==1,"Remote schedule conflict was not reported per record");
        long after; var preserved=store.ReadSnapshot(out after);
        var kept=preserved.Reminders.Find(delegate(ReminderItem row){return row.Id=="valid-root";});
        Assert(kept.ExcludedSlots.Length==1&&kept.Title=="Renamed on PC"&&kept.Repeat=="daily",
            "Conflicting remote change damaged local exclusions or rename");
        var sameSchedule=HistoryItem("valid-root","daily",due);
        sameSchedule.Title="Remote rename";
        var remoteRename=new ReminderSyncEnvelope { Collection="reminders",RecordId="valid-root",DeviceId="phone",
            Counter=11,SchemaVersion=1,Payload=ReminderSyncSeries.Project(sameSchedule).Encode() };
        cloud.Put(remoteRename);
        var renamed=client.Synchronize();
        long renamedRevision; var afterRename=store.ReadSnapshot(out renamedRevision);
        var renamedRow=afterRename.Reminders.Find(delegate(ReminderItem row){return row.Id=="valid-root";});
        Assert(renamed.ConflictCount==0&&renamedRow.Title=="Remote rename"&&renamedRow.ExcludedSlots.Length==1,
            "Same-schedule remote rename did not preserve local exclusions");
        Console.WriteLine("PASS: local-only snooze and excluded slots stay on Windows while series fields sync");
    }

    private static void CloudSyncConflictIsolation()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"cloud-sync-conflict-isolation");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        var due=new DateTime(2027,6,1,9,0,0);
        var a=HistoryItem("conflict-a","daily",due);
        a.ExcludedSlots=new[]{"2027-06-01T09:00:00"};
        var b=HistoryItem("independent-b","daily",due.AddHours(1));
        var document=new ReminderDocument { HistoryStartedLocal="2026-12-01T00:00:00" };
        document.Reminders.Add(a); document.Reminders.Add(b);
        SqliteReminderStore.Create(path,document);
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        var firstPreview=client.PrepareFirstSync(Path.Combine(folder,"before.sqlite"));
        Assert(firstPreview.RemoteAdditions==2&&firstPreview.Conflicts.Count==0,
            "Previously unsynchronized series with exclusions was not offered to the first merge");
        client.ConfirmFirstSync(firstPreview);
        client.Synchronize();

        var schedule=HistoryItem(a.Id,"weekly",due.AddDays(1));
        var title=HistoryItem(b.Id,"daily",due.AddHours(1)); title.Title="Independent remote";
        cloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId=a.Id,DeviceId="phone",
            Counter=20,SchemaVersion=1,Payload=ReminderSyncSeries.Project(schedule).Encode() });
        cloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId=b.Id,DeviceId="phone",
            Counter=21,SchemaVersion=1,Payload=ReminderSyncSeries.Project(title).Encode() });
        var first=client.Synchronize();
        Assert(first.ConflictCount==1&&first.Applied==1&&first.Conflicts[0].Code=="schedule",
            "One conflicting series blocked an independent incoming record");
        long afterFirst; var firstLive=store.ReadSnapshot(out afterFirst);
        var conflictRow=firstLive.Reminders.Find(delegate(ReminderItem row){return row.Id==a.Id;});
        var independentRow=firstLive.Reminders.Find(delegate(ReminderItem row){return row.Id==b.Id;});
        Assert(conflictRow.Repeat=="daily"&&conflictRow.ExcludedSlots.Length==1&&
            independentRow.Title=="Independent remote",
            "Conflict preservation or independent apply failed");

        int objectsBefore=cloud.ChangeCount();
        var repeat=client.Synchronize();
        Assert(repeat.ConflictCount==1&&repeat.Applied==0&&cloud.ChangeCount()==objectsBefore,
            "Repeated exchange acknowledged a conflict or created duplicates");

        cloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId=a.Id,DeviceId="phone",
            Counter=30,SchemaVersion=1,Payload=null });
        var deletion=client.Synchronize();
        Assert(deletion.ConflictCount==1&&deletion.Conflicts[0].Code=="delete","Remote deletion was applied over local exclusions");
        long afterDelete; var still=store.ReadSnapshot(out afterDelete);
        Assert(still.Reminders.Find(delegate(ReminderItem row){return row.Id==a.Id;})!=null,
            "Conflicting deletion removed local series");

        still.Reminders.Find(delegate(ReminderItem row){return row.Id==a.Id;}).ExcludedSlots=null;
        store.Save(still);
        Assert(client.Synchronize().ConflictCount==1,"A competing live revision lost its deletion conflict");
        var decision=store.ReadSyncConflicts()[0];
        Assert(client.ResolveSeriesConflict(a.Id,false,decision.RemoteObject).Status=="resolved",
            "Explicit deletion was refused after removing the local exclusions");
        var resolved=client.Synchronize();
        long afterResolved; var resolvedLive=store.ReadSnapshot(out afterResolved);
        Assert(resolved.ConflictCount==0&&resolved.Applied==0&&
            resolvedLive.Reminders.Find(delegate(ReminderItem row){return row.Id==a.Id;})==null,
            "Resolved conflict did not allow explicit remote deletion");
        Console.WriteLine("PASS: per-record conflict isolation, repeated exchange and explicit deletion resolution");
    }

    private static void CloudSyncHealthState()
    {
        Assert(!ReminderSyncHealth.Read().Paused, "Existing profiles must keep automatic exchange");
        ReminderSyncHealth.Pause(true);
        var pass=new ReminderSyncPassResult();
        ReminderSyncHealth.Record(pass,null);
        var state=ReminderSyncHealth.Read();
        Assert(state.Paused&&state.LastSuccessUtc>0,"Manual success lost paused mode");
        long success=state.LastSuccessUtc;
        for(int i=0;i<8;i++) ReminderSyncHealth.Record(null,new IOException("HTTP 403 https://hidden.test/token=private"));
        state=ReminderSyncHealth.Read();
        Assert(state.Errors.Length==5&&state.LastFailed&&state.LastSuccessUtc==success,
            "Errors must be bounded and preserve last success");
        Assert(!String.Join(" ",state.Errors).Contains("private")&&!String.Join(" ",state.Errors).Contains("hidden.test"),
            "Raw exception details leaked to status");
        // The PowerShell 5.1 harness is BOM-less; keep this embedded C# literal ASCII.
        string timeout = UiLanguage.T("\u041f\u0440\u0435\u0432\u044b\u0448\u0435\u043d\u043e \u0432\u0440\u0435\u043c\u044f \u043e\u0436\u0438\u0434\u0430\u043d\u0438\u044f", "Request timed out");
        Assert(MainWindow.SafeReminderSyncError(new TimeoutException("localized text")) == timeout,
            "Typed TimeoutException classification failed");
        Assert(MainWindow.SafeReminderSyncError(new IOException("wrapper", new System.Net.WebException("local", System.Net.WebExceptionStatus.Timeout))) == timeout,
            "Nested WebException timeout classification failed");
        Assert(MainWindow.SafeReminderSyncError(new IOException("Cloud request timed out.")) == timeout,
            "Legacy timeout text classification failed");
        string statusFile = Path.Combine(ConfigStore.DirectoryPath,"reminders-sync-status.json");
        string backup = statusFile + ".audit-preserved";
        File.Move(statusFile, backup);
        Directory.CreateDirectory(statusFile);
        try
        {
            string diagnosticAnchor = "Could not save local sync status. Stage=publish-status; category=";
            string beforeLog = File.Exists(ConfigStore.LogPath) ? File.ReadAllText(ConfigStore.LogPath) : "";
            for (int repeat=0; repeat<3; repeat++)
                ReminderSyncHealth.Record(null,new IOException("HTTP 403 hidden.test/private"));
            string delta = File.ReadAllText(ConfigStore.LogPath).Substring(beforeLog.Length);
            Assert(delta.Contains(diagnosticAnchor) && delta.IndexOf(diagnosticAnchor) == delta.LastIndexOf(diagnosticAnchor) &&
                !delta.Contains("hidden.test") && !delta.Contains(ConfigStore.DirectoryPath),
                "Status publish failure log is not bounded/redacted");
        }
        finally
        {
            Directory.Delete(statusFile);
            File.Move(backup, statusFile);
        }
        ReminderSyncHealth.Pause(false);
        pass.MorePending=true;
        ReminderSyncHealth.Record(pass,null);
        state=ReminderSyncHealth.Read();
        Assert(!state.Paused&&state.Incomplete&&state.LastSuccessUtc==success,"Incomplete pass marked as full success");
        pass.MorePending=false;
        pass.SkippedOccurrences=1;
        ReminderSyncHealth.Record(pass,null);
        state=ReminderSyncHealth.Read();
        Assert(state.Incomplete&&state.LastSuccessUtc==success,"Unmatched occurrences were marked as full success");
        Console.WriteLine("PASS: profile sync pause, bounded safe errors and successful exchange timestamp");
    }

    private static void CloudExchangeDiagnostics()
    {
        long ms = 500;
        var schedule = new ReminderExchangeSchedule(delegate { return ms; });
        schedule.Completed(true);
        Assert(schedule.Suppress(ReminderSyncTrigger.Activate) && schedule.Suppress(ReminderSyncTrigger.Periodic) &&
            !schedule.Suppress(ReminderSyncTrigger.Manual) && !schedule.Suppress(ReminderSyncTrigger.Local),
            "Fresh exchange must coalesce idle signals, never edits");
        ms += 15000;
        Assert(!schedule.Suppress(ReminderSyncTrigger.Activate),"Freshness never expired");
        foreach (int delay in new[] {30,60,120,240,300,300})
        {
            schedule.Failed();
            Assert(schedule.Remaining()==delay*1000 && schedule.Suppress(ReminderSyncTrigger.Periodic) &&
                !schedule.Suppress(ReminderSyncTrigger.Network) && !schedule.Suppress(ReminderSyncTrigger.Manual),
                "Invalid retry window");
            ms+=delay*1000;
            Assert(!schedule.Suppress(ReminderSyncTrigger.Retry),"Retry starved");
        }
        schedule.Completed(false);
        schedule.Failed();
        Assert(schedule.Remaining()==30000,"Retry did not reset");
        schedule.ResetFailure();
        Assert(schedule.Remaining()==0,"Reconnect waited for obsolete backoff");

        var pass=new ReminderSyncPassResult { PendingCount=0 };
        ReminderSyncHealth.Begin(ReminderSyncTrigger.Manual);
        var start=ReminderSyncHealth.Read();
        Assert(start.Operations[0].Outcome==ReminderSyncOutcome.Running &&
            ReminderSyncHealth.IsRunning(start.Operations[0].Id),"No live operation");
        ReminderTransferMetrics.Emit("read",0);
        ReminderTransferMetrics.Emit("requests",4);
        ReminderTransferMetrics.Emit("found",9);
        ReminderTransferMetrics.Emit("downloaded",2);
        ReminderTransferMetrics.Emit("cached",7);
        ReminderSyncHealth.Record(pass,null);
        var ok=ReminderSyncHealth.Read();
        Assert(ok.LastCloudUtc==ok.LastSuccessUtc && ok.LastAttemptUtc==ok.LastSuccessUtc &&
            !ok.LastCloudPartial && ok.Operations[0].Started==start.Operations[0].Started &&
            ok.Operations[0].Id==start.Operations[0].Id && ok.Operations[0].Cached==7 &&
            ok.Operations[0].Found==9 && ok.Operations[0].Downloaded==2 &&
            ok.Operations[0].Requests==4 && ok.Operations[0].Outcome==ReminderSyncOutcome.Complete,
            "Progress was not correlated");
        Assert(ok.Operations[0].CurrentSummary(1)!=ok.Operations[0].Summary() &&
            ok.Operations[0].CurrentSummary(0)==ok.Operations[0].Summary() &&
            ok.Operations[0].Outcome==ReminderSyncOutcome.Complete,
            "Live queue hidden by previous success or historical result changed");
        pass.SkippedOccurrences=1;
        ReminderSyncHealth.Begin(ReminderSyncTrigger.Local);
        ReminderSyncHealth.Record(pass,null);
        var partial=ReminderSyncHealth.Read();
        Assert(partial.Incomplete && partial.LastCloudPartial && partial.LastSuccessUtc==ok.LastSuccessUtc &&
            partial.LastCloudUtc>=ok.LastCloudUtc && partial.Operations[0].Outcome==ReminderSyncOutcome.Partial &&
            MainWindow.ReminderPassMessage(pass)!=MainWindow.ReminderPassMessage(new ReminderSyncPassResult()),
            "Partial pass displayed as complete");
        ReminderSyncHealth.Begin(ReminderSyncTrigger.Network);
        ReminderTransferMetrics.Emit("read",0);
        ReminderTransferMetrics.Emit("requests",2);
        ReminderSyncHealth.Record(null,new IOException("private.invalid/secret",new TimeoutException()));
        var error=ReminderSyncHealth.Read();
        Assert(error.Operations[0].CurrentSummary(1)==error.Operations[0].Summary(),
            "Live queue hid latest failure");
        string reportFile=Path.Combine(ConfigStore.DirectoryPath,"test-report.txt");
        error.SaveReport(reportFile);
        Assert(File.ReadAllText(reportFile)==error.Report() && error.LastCloudPartial &&
            error.Operations[0].Ended==error.LastErrorUtc && error.LastAttemptUtc==error.LastErrorUtc &&
            error.LastAttemptUtc>=error.Operations[0].Started,"Timeline or exported summary diverged");
        Assert(error.Operations[0].Id!=partial.Operations[0].Id && error.LastFailed &&
            error.LastErrorUtc>0 && error.LastCloudUtc==partial.LastCloudUtc &&
            error.Operations[0].Outcome==ReminderSyncOutcome.Failed && error.Operations[0].Timeout &&
            error.Operations[0].Phase==ReminderSyncPhase.Read &&
            !error.Report().Contains("private.invalid") && !error.Report().Contains("secret") &&
            error.Report().Contains("error=timeout") && ReminderTransferMetrics.Report==null,
            "Failed transfer lost phase, reused success or leaked credentials");
        pass.SkippedOccurrences=0;
        pass.PendingCount=1;
        for(int i=0;i<22;i++) ReminderSyncHealth.Record(pass,null);
        var waiting=ReminderSyncHealth.Read();
        Assert(!waiting.LastFailed && waiting.LastErrorUtc==error.LastErrorUtc && waiting.Incomplete &&
            waiting.Operations[0].Outcome==ReminderSyncOutcome.Pending && waiting.Operations.Length==20,
            "Stale failure or unbounded log");
        Console.WriteLine("PASS: exchange correlation, four clocks, safe history, partial, retry and coalescing");
    }

    private sealed class ValidatedStore : IReminderSyncObjectStore, IReminderInventoryStore
    {
        internal string Name,Body,Tag;
        internal int Reads;
        public string CacheScope { get { return "test-synthetic"; } }
        public string Validator(string name) { return ReminderHistoryCache.StrongTag(Tag); }
        public string ReadHistory(string name) { Reads++; return Body; }
        public string Read(string name) { throw new InvalidOperationException("unexpected GET"); }
        public void CreateIfAbsent(string name,string content) { throw new InvalidOperationException("unexpected PUT"); }
        public IList<string> ListNames() { return new List<string>{Name}; }
    }

    private static void CloudHistoryCache()
    {
        var item=new ReminderSyncEnvelope { Collection="reminders",RecordId="synthetic",DeviceId="pc",
            Counter=1,SchemaVersion=1,Payload=null };
        var store=new ValidatedStore {Name=item.ObjectName(),Body=item.Encode(),Tag="\"v1\""};
        string space=Guid.NewGuid().ToString("D");
        Action load=delegate { new ReminderImmutableSyncTransport(store).ReadListed(store.ListNames(),space); };
        load(); load();
        Assert(store.Reads==1,"Strong validator did not survive reopen");
        string folder=Path.Combine(ConfigStore.DirectoryPath,"reminder-cache-v1");
        string path=Path.Combine(folder,ReminderHistoryCache.Digest(System.Text.Encoding.UTF8.GetBytes(space+"\n"+store.CacheScope))+".bin");
        var data=File.ReadAllBytes(path);
        data[data.Length-1]^=1;
        File.WriteAllBytes(path,data);
        load();
        Assert(store.Reads==2,"Damaged cache was trusted");
        bool refused=false;
        try {new ReminderImmutableSyncTransport(store).ReadListed(new List<string>(),space);}
        catch(IOException) {refused=true;}
        Assert(refused,"Partial listing lost known history");
        store.Tag="W/\"v1\"";
        load(); load();
        store.Tag=null; load();
        Assert(store.Reads==5,"Weak or absent tag served cached bytes");
        store.Tag="\"v2\""; load();
        item.RecordId="replaced";store.Body=item.Encode();store.Tag="\"v3\"";
        refused=false;
        try{load();}catch(InvalidDataException){refused=true;}
        Assert(refused,"Changed immutable payload accepted");
        space=Guid.NewGuid().ToString("D");
        load();
        Assert(store.Reads==8,"Cross-space cache reuse");
        Console.WriteLine("PASS: strong validator, cold cache recovery, weak tag, incomplete list, overwrite and rebind");
    }

    private static void CloudSyncFieldClocks()
    {
        var item=HistoryItem("field-clock","daily",new DateTime(2027,6,1,9,0,0));
        var original=new ReminderSyncEnvelope { Collection="reminders",RecordId=item.Id,DeviceId="legacy",
            Counter=1,SchemaVersion=1,Payload=ReminderSyncSeries.Project(item).Encode() };
        var title=ReminderSyncSeries.Project(item); title.Title="New title";
        var schedule=ReminderSyncSeries.Project(item); schedule.DueLocal="2027-06-01T10:00:00";
        var disabled=ReminderSyncSeries.Project(item); disabled.Active=false;
        var a=new ReminderSyncEnvelope { Collection="reminders",RecordId=item.Id,DeviceId="a",Counter=2,SchemaVersion=1,Payload=title.Encode() };
        var b=new ReminderSyncEnvelope { Collection="reminders",RecordId=item.Id,DeviceId="b",Counter=2,SchemaVersion=1,Payload=schedule.Encode() };
        var c=new ReminderSyncEnvelope { Collection="reminders",RecordId=item.Id,DeviceId="c",Counter=2,SchemaVersion=1,Payload=disabled.Encode() };
        foreach(var e in new[]{a,b,c}) e.Payload=ReminderFieldMerge.Stamp(e,original);
        foreach(var order in new[]{new[]{original,a,b,c},new[]{c,b,a,original}})
        {
            bool derived;
            var merged=ReminderFieldMerge.Merge(order,out derived);
            var result=ReminderSyncPayload.DecodeSeries(merged);
            Assert(derived&&result.Title=="New title"&&result.DueLocal==schedule.DueLocal&&!result.Active,
                "Independent offline field edits were lost");
            merged.Counter=3; merged.DeviceId="merge";
            var replay=ReminderFieldMerge.Merge(new[]{a,b,c,merged},out derived);
            Assert(!derived&&replay.SameEnvelope(merged),"Merged revisions generated an echo");
            result.Active=true;
            var enabled=new ReminderSyncEnvelope { Collection="reminders",RecordId=item.Id,DeviceId="a",Counter=4,SchemaVersion=1,Payload=result.Encode() };
            // Project a fresh edit, rather than copying metadata from the remote wire.
            result.FieldRevisions=null; enabled.Payload=result.Encode();
            enabled.Payload=ReminderFieldMerge.Stamp(enabled,merged);
            Assert(ReminderSyncPayload.DecodeSeries(ReminderFieldMerge.Merge(new[]{a,b,c,merged,enabled},out derived)).Active,
                "Later explicit re-enable did not win");
        }
        var star=ReminderSyncSeries.Project(item); star.Favorite=true;
        var d=new ReminderSyncEnvelope { Collection="reminders",RecordId=item.Id,DeviceId="d",Counter=2,SchemaVersion=1,Payload=star.Encode() };
        d.Payload=ReminderFieldMerge.Stamp(d,original);
        bool combined;
        var joint=ReminderFieldMerge.Merge(new[]{d,c,b,a,original},out combined);
        var projected=ReminderSyncPayload.DecodeSeries(joint);
        Assert(combined&&projected.Favorite&&!projected.Active&&projected.Title=="New title"&&
            projected.DueLocal==schedule.DueLocal,"Favorite dropped an independent field");
        var reset=ReminderSyncSeries.Project(item);
        var off=new ReminderSyncEnvelope { Collection="reminders",RecordId=item.Id,DeviceId="d",Counter=3,SchemaVersion=1,Payload=reset.Encode() };
        off.Payload=ReminderFieldMerge.Stamp(off,d);
        Assert(!ReminderSyncPayload.DecodeSeries(ReminderFieldMerge.Merge(new[]{d,off},out combined)).Favorite,
            "Unstar lost after replay");
        Console.WriteLine("PASS: independent favorite revision, rename, schedule and activation");
        string folder=Path.Combine(ConfigStore.DirectoryPath,"cloud-sync-field-clocks");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        SqliteReminderStore.Create(path,new ReminderDocument());
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        foreach(var e in new[]{original,a,b,c}) cloud.Put(e);
        var client=new ReminderSyncClient(store,cloud);
        var first=client.PrepareFirstSync(Path.Combine(folder,"before.sqlite"));
        Assert(first.CanProceed,"Independent remote fields should permit first preview");
        client.ConfirmFirstSync(first);
        long revision;
        var imported=store.ReadSnapshot(out revision).Reminders[0];
        Assert(imported.Title=="New title"&&imported.DueLocal==schedule.DueLocal&&imported.ExplicitlyActive==false,
            "First import did not merge remote field clocks");
        Assert(client.Synchronize().Uploaded==1,"First import should publish exactly one derived revision");
        Assert(client.Synchronize().Uploaded==0,"First import replay echoed a revision");
        Console.WriteLine("PASS: independent logical field clocks merge offline edits without echoes");
    }

    private static void UpgradeDeleteOutbox()
    {
        foreach(string mode in new[]{"old","old-column","old-rename","unsent","edit","published-edit","skew","peer-edit","completed","skipped","old-completed","old-skipped","normal"})
        {
            string folder=Path.Combine(ConfigStore.DirectoryPath,"upgrade-delete-"+mode);
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"live.sqlite");
            DateTime due=DateTime.Today.AddDays(2).AddHours(9);
            var item=HistoryItem("queued","once",due);
            item.ExplicitlyActive=true;
            var initial=new ReminderDocument();
            initial.Reminders.Add(item);
            SqliteReminderStore.Create(path,initial);
            var store=new SqliteReminderStore(path);
            var cloud=new FakeSyncStore();
            var client=new ReminderSyncClient(store,cloud);
            client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"before.sqlite")));
            if(mode!="unsent") client.Synchronize();
            long rev;
            var document=store.ReadSnapshot(out rev);
            if(mode=="old-rename")
            {
                document.Reminders[0].Title="Preserved rename";
                store.Save(document);
                document=store.ReadSnapshot(out rev);
            }
            if(mode=="edit"||mode=="published-edit"||mode=="skew") document.Reminders[0].Title="Local title";
            else document.Reminders.Clear();
            if(mode=="published-edit"||mode=="skew")
            {
                store.Save(document);
                Assert(client.Synchronize().Uploaded==1,"Local rename not published");
                document=store.ReadSnapshot(out rev);
            }
            document.Reminders.Add(HistoryItem("other","daily",due));
            store.Save(document);
            if(mode=="old"||mode=="old-rename"||mode=="unsent"||mode=="old-column"||mode=="old-completed"||mode=="old-skipped")
            {
                using(var db=new ReminderSqlConnection(path,2))
                {
                    // The legacy writer omits the local column, including on downgrade.
                    if(mode=="old-column") db.Exec("UPDATE sync_outbox SET reviewed_delete=0;");
                    else db.Exec("BEGIN IMMEDIATE; ALTER TABLE sync_outbox RENAME TO upgraded; "+
                        "CREATE TABLE sync_outbox(device_id TEXT NOT NULL,counter INTEGER NOT NULL,collection TEXT NOT NULL,"+
                        "record_id TEXT NOT NULL,schema_version INTEGER NOT NULL,payload TEXT,PRIMARY KEY(device_id,counter));"+
                        "INSERT INTO sync_outbox SELECT device_id,counter,collection,record_id,schema_version,payload FROM upgraded;"+
                        "DROP TABLE upgraded; COMMIT;");
                }
            }
            if(mode=="skew")
            {
                var other=item.Copy(); other.Title="Peer title";
                cloud.Put(new ReminderSyncEnvelope {Collection="reminders",RecordId=item.Id,DeviceId="phone",
                    Counter=2,SchemaVersion=1,Payload=ReminderSyncSeries.Project(other).Encode()});
            }
            if(mode=="edit"||mode=="published-edit"||mode=="skew")
                cloud.Put(new ReminderSyncEnvelope {Collection="reminders",RecordId=item.Id,DeviceId="phone",
                    Counter=mode=="published-edit"?2:30,SchemaVersion=1,Payload=null});
            if(mode=="peer-edit")
            {
                var edited=item.Copy(); edited.Title="Cloud title";
                cloud.Put(new ReminderSyncEnvelope {Collection="reminders",RecordId=item.Id,DeviceId="phone",
                    Counter=2,SchemaVersion=1,Payload=ReminderSyncSeries.Project(edited).Encode()});
            }
            string state=mode.Replace("old-","");
            if(state=="completed"||state=="skipped")
            {
                var action=new ReminderSlotAction { Id=ReminderStore.OccurrenceId(item,due), Series=item.Id,
                    Original=item.DueLocal,Effective=state=="completed"?item.DueLocal:null,State=state };
                cloud.Put(new ReminderSyncEnvelope {Collection="reminder_occurrences",RecordId=action.Id,
                    DeviceId="phone",Counter=30,SchemaVersion=1,Payload=action.Encode()});
            }
            store=new SqliteReminderStore(path);
            client=new ReminderSyncClient(store,cloud);
            var before=store.ReadPendingChanges(10);
            var pass=client.Synchronize();
            if(mode=="normal"||mode=="completed"||mode=="skipped")
            {
                Assert(pass.Uploaded==2&&pass.ConflictCount==0&&!store.HasPendingChanges()&&
                    cloud.FindObjectForRecord(item.Id,false)!=null,"A checked deletion was blocked: "+mode);
                Assert(client.Synchronize().ConflictCount==0 && !store.ReadSnapshot(out rev).Reminders.Exists(row=>row.Id==item.Id),
                    "Late occurrence resurrected a deleted one-off: "+mode);
                continue;
            }
            Assert(pass.Uploaded==1&&pass.ConflictCount==1&&cloud.FindObjectForRecord("other",true)!=null,
                "A held deletion blocked an unrelated live change or escaped: "+mode);
            var rows=store.ReadSyncConflicts();
            Assert(rows.Count==1,"Missing durable conflict "+mode);
            var conflict=rows[0];
            store=new SqliteReminderStore(path);
            client=new ReminderSyncClient(store,cloud);
            Assert(client.Synchronize().ConflictCount==1&&store.ReadSyncConflicts()[0].Detected==conflict.Detected,
                "Restart lost the held change "+mode);
            var pending=store.ReadPendingChanges(10);
            Assert(pending.Count==before.Count-1&&(pending.Count==0||pending[0].SameEnvelope(before[0])),
                "Outbox content changed "+mode);
            if(mode=="edit"||mode=="published-edit"||mode=="skew")
            {
                string restoredId=ExpectedConflictRestoreId(item.Id);
                Assert(store.ReadSnapshot(out rev).Reminders.Find(r=>r.Id==item.Id).Title=="Local title"&&
                    client.ResolveSeriesConflict(item.Id,true,conflict.RemoteObject).Status=="resolved","Lost pending local edit");
                var restoredDocument=store.ReadSnapshot(out rev);
                Assert(!restoredDocument.Reminders.Exists(r=>r.Id==item.Id||r.ParentId==item.Id)&&
                    restoredDocument.Reminders.Count(r=>r.Id==restoredId&&r.Title=="Local title"&&!r.SyncLocalOnly)==1&&
                    CurrentJournalRecord(path,"reminders",item.Id).Payload==null&&cloud.FindObjectForRecord(restoredId,true)!=null&&
                    restoredDocument.Reminders.Exists(r=>r.Id=="other"),
                    "Verified deletion restore lost selected rename or unrelated reminder, resurrected old identity, or stayed local-only");
                Assert(client.Synchronize().ConflictCount==0&&store.ReadSnapshot(out rev).Reminders.Count(
                    r=>r.Id==restoredId&&r.Title=="Local title"&&!r.SyncLocalOnly)==1,
                    "Replaying a resolved deletion lost or duplicated the restored rename "+mode);
                continue;
            }
            Assert(cloud.FindObjectForRecord(item.Id,false)==null,"Deletion escaped to cloud "+mode);
            if(mode=="unsent")
            {
                Assert(client.ResolveSeriesConflict(item.Id,false,conflict.RemoteObject).Status=="unsupported"&&
                    store.ReadPendingChanges(10).Count==2,"Missing cloud version erased an offline operation");
                continue;
            }
            if(mode=="old-rename")
            {
                cloud.WriteStatus=503;
                bool failed=false;
                try { client.ResolveSeriesConflict(item.Id,false,conflict.RemoteObject); }
                catch(ReminderWebDavException) { failed=true; }
                var retained=store.ReadPendingChanges(10);
                Assert(failed&&retained.Count==1&&retained[0].SameEnvelope(before[0])&&
                    store.ReadSnapshot(out rev).Reminders.Exists(row=>row.Title=="Preserved rename"),
                    "Cancelling a deletion dropped an earlier pending rename");
                cloud.WriteStatus=0;
                Assert(client.Synchronize().Uploaded==1,"Retained rename was not retried");
            }
            else Assert(client.ResolveSeriesConflict(item.Id,false,conflict.RemoteObject).Status=="resolved",
                "Cannot undo an unverified deletion "+mode);
            var restored=store.ReadSnapshot(out rev).Reminders.Find(row=>row.Id==item.Id);
            Assert(restored!=null&&!store.HasPendingChanges()&&cloud.FindObjectForRecord(item.Id,false)==null,
                "Undo failed to restore the cloud schedule "+mode);
            if(mode=="peer-edit") Assert(restored.Title=="Cloud title","Concurrent rename was lost");
            if(state=="completed"||state=="skipped")
                Assert(!restored.Active&&(state=="completed"?restored.TaskCompleted==true:restored.TaskSkipped),
                    "Late occurrence was lost or rearmed "+mode);
        }
        Console.WriteLine("PASS: durable upgrade holds, independent writes, late actions, local edit and reviewed deletion");
    }

    private static void RestoreDeliveryCheck()
    {
        var due=DateTime.Today.AddMinutes(-1);
        var initial=new ReminderDocument();
        var once=HistoryItem("restored","once",due);
        once.ExplicitlyActive=true;
        initial.Reminders.Add(once);
        string folder=Path.Combine(ConfigStore.DirectoryPath,"restore-delivery");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        SqliteReminderStore.Create(path,initial);
        var store=new SqliteReminderStore(path);
        string backup=Path.Combine(folder,"backup.sqlite");
        store.CreateSnapshot(backup);
        string warning; bool safe;
        store.Load(out warning,out safe);
        store.RestoreSnapshot(backup);
        store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        var deletion=new ReminderSyncEnvelope {Collection="reminders",RecordId=once.Id,DeviceId="phone",
            Counter=2,SchemaVersion=1,Payload=null};
        cloud.Put(deletion);
        Assert(!client.PrepareFirstSync(Path.Combine(folder,"blocked.sqlite")).CanProceed,
            "First sync accepted a deleted backup reminder");
        var previous=ReminderStore.SelectBackend(store);
        try
        {
            var docs=Load();
            Assert(docs.Reminders[0].AwaitingRestoreCheck,"Restore check was lost across restart");
            var pending=HistoryItem("stale-alert","once",due);
            pending.Active=false; pending.PendingAlert=true; pending.AwaitingRestoreCheck=true;
            docs.Reminders.Add(pending);
            docs.Reminders.Add(HistoryItem("new-offline","once",due));
            store.Save(docs);
            var window=Open();
            try
            {
                Check(window);
                typeof(MainWindow).GetMethod("RecoverUnacknowledgedReminders",Private).Invoke(window,null);
                Assert(PendingIds(window).Count==1&&PendingIds(window)[0]=="new-offline",
                    "Restored rows fired or a new offline reminder did not fire");
            }
            finally { window.Close(); }
        }
        finally { ReminderStore.SelectBackend(previous); }
        store.Load(out warning,out safe);
        store.RestoreSnapshot(backup);
        cloud.Remove(deletion.ObjectName());
        cloud.Put(new ReminderSyncEnvelope {Collection="reminders",RecordId=once.Id,DeviceId="phone",
            Counter=1,SchemaVersion=1,Payload=ReminderSyncSeries.Project(once).Encode()});
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"live-preview.sqlite")));
        long rev;
        Assert(store.ReadSnapshot(out rev).Reminders[0].AwaitingRestoreCheck,"Preview armed a restored row too early");
        client.Synchronize();
        Assert(!store.ReadSnapshot(out rev).Reminders[0].AwaitingRestoreCheck,"Confirmed cloud schedule stayed blocked");
        Console.WriteLine("PASS: restore survives restart, rejected preview and alert recovery, local offline still fires");
    }

    private static void CloudSyncDeleteWins()
    {
        foreach(bool deleteFirst in new[]{true,false})
        {
            string folder=Path.Combine(ConfigStore.DirectoryPath,"cloud-sync-delete-wins-"+deleteFirst);
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"live.sqlite");
            var initial=new ReminderDocument();
            var item=HistoryItem("delete-wins","daily",new DateTime(2027,6,1,9,0,0));
            initial.Reminders.Add(item);
            SqliteReminderStore.Create(path,initial);
            var store=new SqliteReminderStore(path);
            var cloud=new FakeSyncStore();
            var client=new ReminderSyncClient(store,cloud);
            client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"before.sqlite")));
            client.Synchronize();
            long initialRevision;
            var stale=store.ReadSnapshot(out initialRevision).Stage();
            item.Title="Edited";
            var edit=new ReminderSyncEnvelope { Collection="reminders",RecordId=item.Id,DeviceId="editing",
                Counter=50,SchemaVersion=1,Payload=ReminderSyncSeries.Project(item).Encode() };
            var deletion=new ReminderSyncEnvelope { Collection="reminders",RecordId=item.Id,DeviceId="deleting",
                Counter=20,SchemaVersion=1,Payload=null };
            cloud.Put(deleteFirst?deletion:edit);
            var first=client.Synchronize();
            if(deleteFirst) Assert(first.ConflictCount==0&&first.Applied==1,
                "Creation without a local edit blocked ordinary deletion");
            bool staleRejected=false;
            try { store.Save(stale); }
            catch(IOException) { staleRejected=true; }
            Assert(staleRejected,"A stale UI snapshot could overwrite a committed cloud revision");
            cloud.Put(deleteFirst?edit:deletion);
            client.Synchronize();
            client.Synchronize();
            long rev;
            Assert(store.ReadSnapshot(out rev).Reminders.Find(delegate(ReminderItem r){return r.Id==item.Id;})==null,
                "A higher-counter edit resurrected a deleted series");
        }
        Console.WriteLine("PASS: permanent series tombstones beat higher-counter edits in both delivery orders");
    }

    private static void ReminderConflictButtonAfterSync()
    {
        MainWindow window=Open();
        try
        {
            var button=new System.Windows.Controls.Button();
            var conflicts=new List<SqliteReminderStore.ReminderSyncConflictDisplay> {
                new SqliteReminderStore.ReminderSyncConflictDisplay { RecordId="test-conflict" }
            };
            Set(window,"_reminderSyncResolve",button);
            Set(window,"_reminderSyncConflictRows",conflicts);
            Set(window,"_reminderSyncBusy",1);
            typeof(MainWindow).GetMethod("RefreshReminderConflictButton",Private).Invoke(window,null);
            Assert(!button.IsEnabled,"Resolve button stayed active during sync");

            Exception workerError=null;
            var worker=new System.Threading.Thread(delegate() {
                try { typeof(MainWindow).GetMethod("ReleaseReminderSyncBusy",Private).Invoke(window,null); }
                catch(Exception error) { workerError=error; }
            });
            worker.IsBackground=true;
            worker.Start();
            Assert(worker.Join(5000)&&workerError==null,"Background sync did not release its UI state");
            window.Dispatcher.Invoke(DispatcherPriority.Background,new Action(delegate { }));
            Assert(button.IsEnabled,"Reported conflicts could not be opened after sync");

            conflicts.Clear();
            typeof(MainWindow).GetMethod("RefreshReminderConflictButton",Private).Invoke(window,null);
            Assert(!button.IsEnabled,"Resolve button was active without conflicts");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: pending conflicts can be opened immediately after background sync");
    }

    private static void CloudFirstPhoneCompletion()
    {
        foreach(string repeat in new[] { "once", "daily" })
        foreach(bool delivered in new[] { false, true })
        {
            string key=repeat+(delivered?"-delivered":"-upcoming");
            string folder=Path.Combine(ConfigStore.DirectoryPath,"phone-completion-"+key);
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"pc.sqlite");
            var document=new ReminderDocument();
            SqliteReminderStore.Create(path,document);
            var store=new SqliteReminderStore(path);
            var cloud=new FakeSyncStore();
            var client=new ReminderSyncClient(store,cloud);
            client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"before.sqlite")));

            long revision;
            document=store.ReadSnapshot(out revision);
            var due=new DateTime(2026,12,14,12,30,0);
            var root=HistoryItem(Guid.NewGuid().ToString("N"),repeat,due);
            root.TaskCompleted=false;
            if(repeat=="once") root.OriginalDueLocal=root.DueLocal;
            ReminderStore.PreserveReminderIntent(root,null);
            document.Reminders.Add(root);
            store.Save(document);
            Assert(client.Synchronize().Uploaded==1,"New series did not reach cloud: "+key);

            string original=root.DueLocal;
            string occurrenceId=ReminderStore.OccurrenceId(root,due);
            if(delivered)
            {
                document=store.ReadSnapshot(out revision);
                var deliveredRoot=ReminderStore.AfterOccurrence(document.Reminders[0],due);
                document.Reminders[0]=deliveredRoot;
                if(repeat=="once") deliveredRoot.PendingAlert=true;
                else document.Reminders.Add(new ReminderItem { Id=occurrenceId,ParentId=root.Id,
                    Title=root.Title,Repeat="once",OccurrenceRepeat=repeat,DueLocal=original,
                    OriginalDueLocal=original,PendingAlert=true,Active=false,TaskCompleted=false });
                store.Save(document);
            }

            // An Android checkbox before any explicit action has no origin revision.
            var completed=new ReminderSlotAction { Id=occurrenceId,Series=root.Id,Original=original,
                State="completed",Effective=original,ChangedLocal=delivered?"2026-12-14T12:31:00":"2026-12-14T12:01:00" };
            cloud.Put(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=occurrenceId,
                DeviceId="phone",Counter=2,SchemaVersion=1,Payload=completed.Encode() });
            var pass=client.Synchronize();
            Assert(pass.Applied==1&&pass.ConflictCount==0&&pass.SkippedOccurrences==0&&pass.Uploaded==0,
                "First phone completion did not apply cleanly: "+key+" "+pass.Applied+"/"+pass.ConflictCount+
                "/"+pass.SkippedOccurrences+"/"+pass.Uploaded);
            var copy=store.ReadSnapshot(out revision);
            var localRoot=copy.Reminders.Find(delegate(ReminderItem r){return r.Id==root.Id;});
            var localDone=repeat=="once"?localRoot:copy.Reminders.Find(delegate(ReminderItem r){return r.Id==occurrenceId;});
            Assert(localRoot!=null&&localRoot.SyncAnchorLocal==original&&
                localRoot.DueLocal==(repeat=="once"?original:ReminderStore.ToValue(due.AddDays(1)))&&
                ReminderStore.IsTaskCompleted(localDone)&&!localDone.PendingAlert&&
                copy.Reminders.Count==(repeat=="once"?1:2),"Completion changed cadence or duplicated the row: "+key);
            var replay=client.Synchronize();
            Assert(replay.Applied==0&&replay.ConflictCount==0&&replay.Uploaded==0,"Replay echoed completion: "+key);
        }
        Console.WriteLine("PASS: new once/daily reminders accept the first phone completion before and after delivery");
    }

    private static void CloudSlotMigration()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"slot-merge");
        Directory.CreateDirectory(folder);
        var morning=new DateTime(2026,12,13,8,0,0);
        var feeding=morning.AddMinutes(150);
        var book=HistoryItem("book","daily",morning);
        var cats=HistoryItem("cats","daily",feeding);
        var doc=new ReminderDocument();
        doc.Reminders.Add(ReminderStore.AfterOccurrence(book,morning));
        doc.Reminders.Add(ReminderStore.AfterOccurrence(cats,feeding));
        var postponed=HistoryItem(ReminderStore.OccurrenceId(book,morning),"once",morning.AddMinutes(784).AddSeconds(37));
        postponed.ParentId=book.Id; postponed.OriginalDueLocal=book.DueLocal;
        postponed.Snoozed=true; postponed.OccurrenceRepeat="daily";
        doc.Reminders.Add(postponed);
        var done=ClosedOccurrence(ReminderStore.OccurrenceId(cats,feeding),cats.Id,"daily",feeding,false);
        doc.Reminders.Add(done);
        var cloud=new FakeSyncStore();
        string path=Path.Combine(folder,"pc.sqlite");
        SqliteReminderStore.Create(path,doc);
        var pc=new SqliteReminderStore(path);
        var a=new ReminderSyncClient(pc,cloud);
        a.ConfirmFirstSync(a.PrepareFirstSync(Path.Combine(folder,"pc-before.sqlite")));
        Assert(a.Synchronize().Uploaded==4,"Expected two series and two actions");
        long sourceRev;
        Assert(pc.ReadSnapshot(out sourceRev).Reminders.Find(delegate(ReminderItem r){return r.Id==postponed.Id;})
            .DueLocal=="2026-12-13T21:04:37","Portable precision changed the PC time");
        Assert(a.Synchronize().Uploaded==0,"Replay echoed a local action");
        var other=new ReminderDocument();
        other.Reminders.Add(book); other.Reminders.Add(cats);
        path=Path.Combine(folder,"peer.sqlite");
        SqliteReminderStore.Create(path,other);
        var peer=new SqliteReminderStore(path);
        var b=new ReminderSyncClient(peer,cloud);
        b.ConfirmFirstSync(b.PrepareFirstSync(Path.Combine(folder,"peer-before.sqlite")));
        Assert(b.Synchronize().Applied==2,"Actions did not win over the default schedule");
        long rev;
        var copy=peer.ReadSnapshot(out rev);
        var moved=copy.Reminders.Find(delegate(ReminderItem r){return r.Id==postponed.Id;});
        var parent=copy.Reminders.Find(delegate(ReminderItem r){return r.Id==book.Id;});
        var meal=copy.Reminders.Find(delegate(ReminderItem r){return r.Id==done.Id;});
        Assert(moved!=null&&moved.DueLocal=="2026-12-13T21:04:00"&&moved.OriginalDueLocal==book.DueLocal&&
            parent.DueLocal=="2026-12-14T08:00:00"&&ReminderStore.IsTaskCompleted(meal),"Snooze, completion or recurrence lost");
        Assert(b.Synchronize().Uploaded==0&&b.Synchronize().Applied==0,"Echo on replay");
        moved.DueLocal="2026-12-13T22:04:00"; peer.Save(copy);
        Assert(!peer.DisconnectSync(peer.ReadSyncBinding(),delegate { throw new Exception("Lost pending action"); }),
            "Disconnected before checking offline edits");
        // A beta.5 phone replies to the exact PC revision it saw.
        string snoozeName=cloud.FindObjectForRecord(postponed.Id,true);
        var snooze=ReminderSyncEnvelope.Decode(snoozeName,cloud.Read(snoozeName));
        var remote=new ReminderSlotAction { Id=moved.Id,Series=book.Id,Original=book.DueLocal,State="skipped",
            BaseCounter=snooze.Counter.ToString(),BaseDevice=snooze.DeviceId,
            ChangedLocal=ReminderStore.ToValue(DateTime.Now) };
        cloud.Put(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=moved.Id,DeviceId="phone",
            Counter=100,SchemaVersion=1,Payload=remote.Encode() });
        var conflict=b.Synchronize();
        Assert(conflict.ConflictCount==1&&conflict.Uploaded==0&&peer.ReadSnapshot(out rev).Reminders.Find(
            delegate(ReminderItem r){return r.Id==postponed.Id;}).DueLocal==moved.DueLocal,"Concurrent edit overwritten");
        Assert(a.Synchronize().Applied==1&&pc.ReadSnapshot(out rev).Reminders.Find(
            delegate(ReminderItem r){return r.Id==postponed.Id;}).TaskSkipped,"Independent phone skip not applied");
        var restored=pc.ReadSnapshot(out rev);
        var closed=restored.Reminders.Find(delegate(ReminderItem r){return r.Id==done.Id;});
        closed.TaskCompleted=false; closed.CompletedLocal=null; closed.RestoredLocal="2026-12-13T18:25:00";
        pc.Save(restored);
        Assert(a.Synchronize().Uploaded==1,"Restore was not journaled");
        var replay=b.Synchronize();
        Assert(replay.Applied==1&&replay.ConflictCount==1&&!ReminderStore.IsTaskClosed(peer.ReadSnapshot(out rev)
            .Reminders.Find(delegate(ReminderItem r){return r.Id==done.Id;})),"Conflict blocked a separate restore");
        var bad=new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId="occ-invalid",DeviceId="broken",
            Counter=150,SchemaVersion=1,Payload=remote.Encode() };
        cloud.Put(bad);
        path=Path.Combine(folder,"invalid.sqlite");
        SqliteReminderStore.Create(path,new ReminderDocument());
        var invalid=new ReminderSyncClient(new SqliteReminderStore(path),cloud);
        Assert(!invalid.PrepareFirstSync(Path.Combine(folder,"invalid-before.sqlite")).CanProceed,
            "Preview accepted mismatched slot identity");
        Console.WriteLine("PASS: slot migration 08:00 to 21:04, completion, replay and concurrent actions");
    }

    private sealed class ConflictPair
    {
        internal string Folder, Id;
        internal DateTime Morning;
        internal ReminderItem Book;
        internal SqliteReminderStore Pc, Phone;
        internal ReminderSyncClient A, B;
        internal FakeSyncStore Cloud;
    }

    private static ConflictPair CreateConflictPair(string folder, DateTime morning)
    {
        Directory.CreateDirectory(folder);
        var pair=new ConflictPair { Folder=folder, Morning=morning, Cloud=new FakeSyncStore() };
        pair.Book=HistoryItem("book","daily",morning);
        pair.Id=ReminderStore.OccurrenceId(pair.Book,morning);
        var pcDoc=new ReminderDocument();
        pcDoc.Reminders.Add(ReminderStore.AfterOccurrence(pair.Book,morning));
        string pcPath=Path.Combine(folder,"pc.sqlite");
        SqliteReminderStore.Create(pcPath,pcDoc);
        pair.Pc=new SqliteReminderStore(pcPath);
        pair.A=new ReminderSyncClient(pair.Pc,pair.Cloud);
        pair.A.ConfirmFirstSync(pair.A.PrepareFirstSync(Path.Combine(folder,"pc-before.sqlite")));
        Assert(pair.A.Synchronize().Uploaded==1,"Conflict fixture series was not uploaded");
        var phoneDoc=new ReminderDocument();
        phoneDoc.Reminders.Add(pair.Book);
        string phonePath=Path.Combine(folder,"phone.sqlite");
        SqliteReminderStore.Create(phonePath,phoneDoc);
        pair.Phone=new SqliteReminderStore(phonePath);
        pair.B=new ReminderSyncClient(pair.Phone,pair.Cloud);
        pair.B.ConfirmFirstSync(pair.B.PrepareFirstSync(Path.Combine(folder,"phone-before.sqlite")));
        var phonePass=pair.B.Synchronize();
        Assert(phonePass.Applied==0&&phonePass.Uploaded==0,"Conflict fixture peer exchange was not clean");
        long phoneRevision;
        Assert(pair.Phone.ReadSnapshot(out phoneRevision).Reminders.Find(
            delegate(ReminderItem item){return item.Id==pair.Book.Id;})!=null,
            "Conflict fixture series was not received");
        // Both devices act on the same occurrence before either uploads it.
        long revision;
        var livePc=pair.Pc.ReadSnapshot(out revision);
        var snoozed=HistoryItem(pair.Id,"once",morning.AddMinutes(784));
        snoozed.ParentId=pair.Book.Id; snoozed.OriginalDueLocal=pair.Book.DueLocal;
        snoozed.Snoozed=true; snoozed.OccurrenceRepeat="daily";
        livePc.Reminders.Add(snoozed);
        pair.Pc.Save(livePc);
        var livePhone=pair.Phone.ReadSnapshot(out revision);
        livePhone.Reminders.Add(ClosedOccurrence(pair.Id,pair.Book.Id,"daily",morning,false));
        pair.Phone.Save(livePhone);
        Assert(pair.A.Synchronize().Uploaded==1,"Conflict fixture PC action was not uploaded");
        return pair;
    }

    private static void CloudConflictResolution()
    {
        string root=Path.Combine(ConfigStore.DirectoryPath,"conflict-resolution");
        var morning=new DateTime(2026,12,13,8,0,0);

        var pair=CreateConflictPair(Path.Combine(root,"keep"),morning);
        var blocked=pair.B.Synchronize();
        Assert(blocked.ConflictCount==1&&blocked.Uploaded==0,"Concurrent phone action was not blocked");
        var rows=pair.Phone.ReadSyncConflicts();
        Assert(rows.Count==1,"Conflict was not stored for the dialog");
        var row=rows[0];
        Assert(row.Title=="book"&&row.Original=="2026-12-13T08:00:00","Conflict row lost the reminder or slot");
        Assert(row.LocalState=="completed"&&row.RemoteState=="snoozed"&&
            row.RemoteEffective=="2026-12-13T21:04:00",
            "Conflict row did not describe both actions: local="+row.LocalState+" remote="+row.RemoteState+"/"+row.RemoteEffective);
        Assert(row.Device.Length!=0&&row.Detected>0,"Conflict row lost device or detection time");
        var repeated=pair.B.Synchronize();
        Assert(repeated.ConflictCount==1&&pair.Phone.ReadSyncConflicts().Count==1,"Repeated pass lost the conflict");
        Assert(pair.Phone.ReadSyncConflicts()[0].Detected==row.Detected,"Repeated pass reset the detection time");

        // An unrelated reminder keeps syncing while the conflict is unresolved.
        long revision;
        var withCats=pair.Phone.ReadSnapshot(out revision);
        withCats.Reminders.Add(HistoryItem("cats","daily",morning.AddMinutes(150)));
        pair.Phone.Save(withCats);
        var unrelated=pair.B.Synchronize();
        Assert(unrelated.Uploaded==1&&pair.Phone.ReadSyncConflicts().Count==1,
            "Unrelated reminder was blocked by the conflict");

        var kept=pair.B.ResolveConflict(row.RecordId,true,row.RemoteObject);
        Assert(kept.Status=="resolved"&&pair.Phone.ReadSyncConflicts().Count==0,"Keep-local did not clear the conflict");
        Assert(kept.Pass!=null&&kept.Pass.ConflictCount==0&&kept.Pass.Uploaded==1,"Keep-local was not uploaded");
        var applied=pair.A.Synchronize();
        Assert(applied.ConflictCount==0&&applied.Applied>=1,"Keep-local did not reach the other device");
        var pcLive=pair.Pc.ReadSnapshot(out revision);
        Assert(ReminderStore.IsTaskCompleted(pcLive.Reminders.Find(delegate(ReminderItem item){return item.Id==pair.Id;})),
            "Other device did not apply the chosen variant");
        Assert(pair.A.Synchronize().Uploaded==0,"Resolved action echoed");

        // Accept-cloud chooses the displayed action and publishes a newer causal decision, never an old immutable rewrite.
        var accept=CreateConflictPair(Path.Combine(root,"accept"),morning);
        Assert(accept.B.Synchronize().ConflictCount==1,"Accept fixture did not conflict");
        var acceptRow=accept.Phone.ReadSyncConflicts()[0];
        int cloudCount=accept.Cloud.Names().Count;
        var accepted=accept.B.ResolveConflict(acceptRow.RecordId,false,acceptRow.RemoteObject);
        Assert(accepted.Status=="resolved"&&accept.Phone.ReadSyncConflicts().Count==0,
            "Accept-cloud did not clear the conflict");
        Assert(accepted.Pass!=null&&accepted.Pass.Uploaded==1&&accept.Cloud.Names().Count==cloudCount+1,
            "Accept-cloud must publish exactly one authoritative choice");
        var choiceEnvelope=CurrentJournalRecord(Path.Combine(accept.Folder,"phone.sqlite"),"reminder_occurrences",accept.Id);
        var choiceAction=ReminderSlotAction.Decode(choiceEnvelope);
        Assert(choiceEnvelope.Counter>Math.Max(acceptRow.LocalCounter,acceptRow.RemoteCounter)&&
            choiceEnvelope.DeviceId==acceptRow.LocalDevice&&choiceAction.BaseCounter==acceptRow.RemoteCounter.ToString()&&
            choiceAction.BaseDevice==acceptRow.Device,"Accept-cloud choice lacks a fresh causal origin");
        long acceptRev;
        var phoneLive=accept.Phone.ReadSnapshot(out acceptRev);
        var chosen=phoneLive.Reminders.Find(delegate(ReminderItem item){return item.Id==accept.Id;});
        Assert(chosen!=null&&chosen.DueLocal==ReminderStore.ToValue(morning.AddMinutes(784))&&chosen.TaskCompleted!=true,
            "Accept-cloud did not apply the cloud action");
        Assert(accept.A.Synchronize().ConflictCount==0&&
            CurrentJournalRecord(Path.Combine(accept.Folder,"pc.sqlite"),"reminder_occurrences",accept.Id).SameEnvelope(choiceEnvelope),
            "Other device did not observe the authoritative accepted variant");
        var pcUnchanged=accept.Pc.ReadSnapshot(out acceptRev);
        Assert(pcUnchanged.Reminders.Find(delegate(ReminderItem item){return item.Id==accept.Id;}).DueLocal==
            ReminderStore.ToValue(morning.AddMinutes(784)),"Accept-cloud changed the other device");
        Assert(accept.B.Synchronize().Uploaded==0,"Accept-cloud left a pending echo");

        // A decision made against an outdated conflict is refused.
        var stalePair=CreateConflictPair(Path.Combine(root,"stale"),morning);
        Assert(stalePair.B.Synchronize().ConflictCount==1,"Stale fixture did not conflict");
        var staleRow=stalePair.Phone.ReadSyncConflicts()[0];
        long staleRev;
        var edited=stalePair.Pc.ReadSnapshot(out staleRev);
        var snoozeAgain=edited.Reminders.Find(delegate(ReminderItem item){return item.Id==stalePair.Id;});
        snoozeAgain.DueLocal=ReminderStore.ToValue(morning.AddMinutes(814));
        stalePair.Pc.Save(edited);
        Assert(stalePair.A.Synchronize().Uploaded==1,"Stale fixture remote change was not uploaded");
        var refused=stalePair.B.ResolveConflict(staleRow.RecordId,true,staleRow.RemoteObject);
        Assert(refused.Status=="stale","Outdated decision was applied");
        var refreshed=stalePair.Phone.ReadSyncConflicts();
        Assert(refreshed.Count==1&&refreshed[0].RemoteObject!=staleRow.RemoteObject&&
            refreshed[0].RemoteEffective=="2026-12-13T21:34:00",
            "Refreshed conflict did not show the current cloud action");
        Assert(ReminderStore.IsTaskCompleted(stalePair.Phone.ReadSnapshot(out staleRev).Reminders.Find(
            delegate(ReminderItem item){return item.Id==stalePair.Id;})),"Stale decision changed the local action");

        // A local edit made while the dialog is open also invalidates the decision.
        var localPair=CreateConflictPair(Path.Combine(root,"local-stale"),morning);
        Assert(localPair.B.Synchronize().ConflictCount==1,"Local-stale fixture did not conflict");
        var localRow=localPair.Phone.ReadSyncConflicts()[0];
        long localRev;
        var localDoc=localPair.Phone.ReadSnapshot(out localRev);
        var localAction=localDoc.Reminders.Find(delegate(ReminderItem item){return item.Id==localPair.Id;});
        localAction.DueLocal="2026-12-13T08:15:00";
        localPair.Phone.Save(localDoc);
        var localRefused=localPair.B.ResolveConflict(localRow.RecordId,true,localRow.RemoteObject);
        Assert(localRefused.Status=="stale","Changed local action was overwritten");
        var localRefreshed=localPair.Phone.ReadSyncConflicts();
        Assert(localRefreshed.Count==1&&localRefreshed[0].LocalEffective=="2026-12-13T08:15:00",
            "Refreshed conflict did not show the changed local action");
        Assert(localPair.B.ResolveConflict(localRefreshed[0].RecordId,true,localRefreshed[0].RemoteObject).Status=="resolved",
            "Changed local conflict could not be resolved");
        long localAfterRev;
        Assert(localPair.Phone.ReadSnapshot(out localAfterRev).Reminders.Find(
            delegate(ReminderItem item){return item.Id==localPair.Id;}).DueLocal=="2026-12-13T08:15:00",
            "Resolved local action was lost");

        // The conflict and the decision survive an application restart.
        var restart=CreateConflictPair(Path.Combine(root,"restart"),morning);
        Assert(restart.B.Synchronize().ConflictCount==1,"Restart fixture did not conflict");
        var restarted=new SqliteReminderStore(Path.Combine(Path.Combine(root,"restart"),"phone.sqlite"));
        var restartClient=new ReminderSyncClient(restarted,restart.Cloud);
        var persisted=restarted.ReadSyncConflicts();
        Assert(persisted.Count==1,"Conflict did not survive restart");
        var restartRow=persisted[0];
        var resolvedAfterRestart=restartClient.ResolveConflict(restartRow.RecordId,true,restartRow.RemoteObject);
        Assert(resolvedAfterRestart.Status=="resolved"&&restarted.ReadSyncConflicts().Count==0,
            "Decision after restart was not applied");

        // Offline resolution fails without losing the conflict or the local action.
        var offline=CreateConflictPair(Path.Combine(root,"offline"),morning);
        Assert(offline.B.Synchronize().ConflictCount==1,"Offline fixture did not conflict");
        var offlineRow=offline.Phone.ReadSyncConflicts()[0];
        offline.Cloud.FailList=true;
        bool failed=false;
        try { offline.B.ResolveConflict(offlineRow.RecordId,true,offlineRow.RemoteObject); }
        catch(IOException) { failed=true; }
        Assert(failed,"Offline resolution did not fail");
        Assert(offline.Phone.ReadSyncConflicts().Count==1,"Offline failure removed the conflict");
        long offlineRev;
        Assert(ReminderStore.IsTaskCompleted(offline.Phone.ReadSnapshot(out offlineRev).Reminders.Find(
            delegate(ReminderItem item){return item.Id==offline.Id;})),"Offline failure changed the local action");
        offline.Cloud.FailList=false;
        Assert(offline.B.ResolveConflict(offlineRow.RecordId,true,offlineRow.RemoteObject).Status=="resolved",
            "Conflict could not be resolved after reconnect");
        Console.WriteLine("PASS: occurrence conflicts are described, resolvable both ways and survive restart or offline");
    }

    private static string ExpectedConflictRestoreId(string oldId)
    {
        using(var hash=System.Security.Cryptography.SHA256.Create())
            return "restore-"+BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(
                "reminder-conflict-restore-v1\n"+oldId))).Replace("-","").ToLowerInvariant();
    }

    private static ReminderSyncEnvelope CurrentJournalRecord(string path,string collection,string id)
    {
        using(var db=new ReminderSqlConnection(path,1))
        {
            db.Exec("BEGIN;");
            var journal=new ReminderSqlSyncJournal(db);
            var current=journal.Current(collection,id);
            db.Exec("COMMIT;");
            return current;
        }
    }

    private static void OccurrenceWireCompatibility()
    {
        var slot=new DateTime(2026,12,13,8,0,0);
        string id=ReminderStore.OccurrenceId(new ReminderItem { Id="s1" },slot);
        string legacy="{\"id\":\""+id+"\",\"seriesId\":\"s1\",\"originalSlot\":\"2026-12-13T08:00:00\","+
            "\"state\":\"skipped\",\"effectiveLocal\":null}";
        var envelope=new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=id,DeviceId="phone",
            Counter=1,SchemaVersion=1,Payload=legacy };
        var decoded=ReminderSlotAction.Decode(envelope);
        Assert(decoded!=null&&decoded.BaseCounter==null&&decoded.ChangedLocal==null,
            "Legacy beta.4 action stopped decoding");
        envelope.Payload="{\"id\":\""+id+"\",\"seriesId\":\"s1\",\"originalSlot\":\"2026-12-13T08:00:00\","+
            "\"state\":\"snoozed\",\"effectiveLocal\":\"2026-12-13T21:04:00\","+
            "\"baseCounter\":\"5\",\"baseDevice\":\"pc\",\"changedLocal\":\"2026-12-13T21:04:00\"}";
        var enriched=ReminderSlotAction.Decode(envelope);
        Assert(enriched!=null&&enriched.HasOrigin&&enriched.BaseCounter=="5"&&enriched.BaseDevice=="pc"&&
            enriched.ChangedLocal=="2026-12-13T21:04:00","Enriched action lost its origin or author time");
        envelope.Payload=enriched.WithOrigin(null,"2026-12-13T21:10:00").Encode();
        var withoutOrigin=ReminderSlotAction.Decode(envelope);
        Assert(withoutOrigin!=null&&!withoutOrigin.HasOrigin,"An action without an origin was rejected");
        envelope.Payload=enriched.Encode().Replace("\"state\"","\"futureField\":\"1\",\"state\"");
        Assert(ReminderSlotAction.Decode(envelope)==null,"Unknown action field was silently accepted");
        envelope.Payload=enriched.Encode().Replace("\"baseCounter\":\"5\"","\"baseCounter\":5");
        Assert(ReminderSlotAction.Decode(envelope)==null,"Non-text origin counter was accepted");
        Console.WriteLine("PASS: legacy and enriched occurrence payloads stay strictly validated");
    }

    private static void CloudReviewRegressions()
    {
        var morning=new DateTime(2026,12,13,8,0,0);

        // A background sync can refresh a conflict while the dialog is open.
        var pair=CreateConflictPair(Path.Combine(ConfigStore.DirectoryPath,"review-refresh"),morning);
        Assert(pair.B.Synchronize().ConflictCount==1,"Refresh fixture did not conflict");
        var opened=pair.Phone.ReadSyncConflicts()[0];
        long revision;
        var pcDoc=pair.Pc.ReadSnapshot(out revision);
        pcDoc.Reminders.Find(delegate(ReminderItem row){return row.Id==pair.Id;}).DueLocal="2026-12-13T21:34:00";
        pair.Pc.Save(pcDoc);
        Assert(pair.A.Synchronize().Uploaded>=1,"Refresh fixture remote edit was not uploaded");
        Assert(pair.B.Synchronize().ConflictCount==1,"Refreshed conflict disappeared");
        var refreshed=pair.Phone.ReadSyncConflicts()[0];
        Assert(refreshed.RemoteObject!=opened.RemoteObject,"Conflict row was not refreshed");
        var stale=pair.B.ResolveConflict(opened.RecordId,true,opened.RemoteObject);
        Assert(stale.Status=="stale","Decision against a refreshed conflict was applied");
        var accepted=pair.B.ResolveConflict(refreshed.RecordId,true,refreshed.RemoteObject);
        Assert(accepted.Status=="resolved","Current conflict could not be resolved");

        // Accepting a cloud action when the series cursor already moved past it.
        string advancedFolder=Path.Combine(ConfigStore.DirectoryPath,"review-advanced-cursor");
        Directory.CreateDirectory(advancedFolder);
        var book=HistoryItem("book","daily",morning);
        var advancedDoc=new ReminderDocument { HistoryStartedLocal="2026-12-01T00:00:00" };
        advancedDoc.Reminders.Add(ReminderStore.AfterOccurrence(book,morning));
        string advancedPath=Path.Combine(advancedFolder,"live.sqlite");
        SqliteReminderStore.Create(advancedPath,advancedDoc);
        var advancedStore=new SqliteReminderStore(advancedPath);
        var advancedCloud=new FakeSyncStore();
        var advancedClient=new ReminderSyncClient(advancedStore,advancedCloud);
        advancedClient.ConfirmFirstSync(advancedClient.PrepareFirstSync(Path.Combine(advancedFolder,"before.sqlite")));
        advancedClient.Synchronize();
        var advancedLive=advancedStore.ReadSnapshot(out revision);
        string occurrenceId=ReminderStore.OccurrenceId(book,morning);
        var snoozed=HistoryItem(occurrenceId,"once",morning.AddMinutes(784));
        snoozed.ParentId=book.Id; snoozed.OriginalDueLocal=book.DueLocal; snoozed.Snoozed=true;
        snoozed.OccurrenceRepeat="daily";
        advancedLive.Reminders.Add(snoozed);
        advancedStore.Save(advancedLive);
        Assert(advancedClient.Synchronize().Uploaded>=1,"Advanced-cursor action was not uploaded");
        var completed=new ReminderSlotAction { Id=occurrenceId,Series=book.Id,Original=book.DueLocal,
            State="completed",Effective=ReminderStore.ToValue(morning.AddMinutes(5)),
            ChangedLocal=ReminderStore.ToValue(DateTime.Now) };
        advancedCloud.Put(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=occurrenceId,
            DeviceId="phone",Counter=100,SchemaVersion=1,Payload=completed.Encode() });
        Assert(advancedClient.Synchronize().ConflictCount==1,"Advanced-cursor conflict was not detected");
        var advancedRow=advancedStore.ReadSyncConflicts()[0];
        var advancedResult=advancedClient.ResolveConflict(occurrenceId,false,advancedRow.RemoteObject);
        Assert(advancedResult.Status=="resolved","Accepting an original-slot action was refused");
        long advancedRevision;
        Assert(ReminderStore.IsTaskCompleted(advancedStore.ReadSnapshot(out advancedRevision).Reminders.Find(
            delegate(ReminderItem row){return row.Id==occurrenceId;})),"Accepted original-slot action was not applied");

        // A one-off reminder keeps its action on the root row; keep-local must find it.
        string oneFolder=Path.Combine(ConfigStore.DirectoryPath,"review-one-off");
        Directory.CreateDirectory(oneFolder);
        var once=HistoryItem("once-1","once",morning);
        once.SyncAnchorLocal=ReminderStore.ToValue(morning);
        once.ExplicitlyActive=true;
        var onceDoc=new ReminderDocument { HistoryStartedLocal="2026-12-01T00:00:00" };
        onceDoc.Reminders.Add(once);
        string oncePath=Path.Combine(oneFolder,"live.sqlite");
        SqliteReminderStore.Create(oncePath,onceDoc);
        var onceStore=new SqliteReminderStore(oncePath);
        var onceCloud=new FakeSyncStore();
        var onceClient=new ReminderSyncClient(onceStore,onceCloud);
        onceClient.ConfirmFirstSync(onceClient.PrepareFirstSync(Path.Combine(oneFolder,"before.sqlite")));
        onceClient.Synchronize();
        var onceLive=onceStore.ReadSnapshot(out revision);
        var onceRow=onceLive.Reminders.Find(delegate(ReminderItem row){return row.Id=="once-1";});
        onceRow.OriginalDueLocal=ReminderStore.ToValue(morning);
        onceRow.DueLocal=ReminderStore.ToValue(morning.AddMinutes(784));
        onceRow.Snoozed=true;
        onceStore.Save(onceLive);
        Assert(onceClient.Synchronize().Uploaded>=1,"One-off action was not uploaded");
        string onceId=ReminderStore.OccurrenceId(once,morning);
        var onceRemote=new ReminderSlotAction { Id=onceId,Series=once.Id,Original=ReminderStore.ToValue(morning),
            State="completed",Effective=ReminderStore.ToValue(morning.AddMinutes(5)),
            ChangedLocal=ReminderStore.ToValue(DateTime.Now) };
        onceCloud.Put(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=onceId,
            DeviceId="phone",Counter=100,SchemaVersion=1,Payload=onceRemote.Encode() });
        Assert(onceClient.Synchronize().ConflictCount==1,"One-off conflict was not detected");
        var onceView=onceStore.ReadSyncConflicts()[0];
        var onceKept=onceClient.ResolveConflict(onceId,true,onceView.RemoteObject);
        Assert(onceKept.Status=="resolved","One-off keep-local could not be resolved");
        long onceRevision;
        var onceAfter=onceStore.ReadSnapshot(out onceRevision).Reminders.Find(
            delegate(ReminderItem row){return row.Id=="once-1";});
        Assert(onceAfter!=null&&onceAfter.Snoozed&&onceAfter.DueLocal==ReminderStore.ToValue(morning.AddMinutes(784)),
            "One-off keep-local changed the local action");

        // Conflicting rows must not consume the upload quota.
        var blocked=new List<ReminderSyncEnvelope>();
        var conflicts=new List<ReminderSyncConflict>();
        for(int i=0;i<100;i++)
        {
            string id="occ-"+i;
            blocked.Add(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=id,
                DeviceId="device",Counter=i+1,SchemaVersion=1,Payload="{}" });
            conflicts.Add(new ReminderSyncConflict(id,"occurrence","Concurrent occurrence actions."));
        }
        blocked.Add(new ReminderSyncEnvelope { Collection="reminders",RecordId="series",DeviceId="device",
            Counter=200,SchemaVersion=1,Payload="{}" });
        var selected=ReminderSyncClient.SelectUploadBatch(blocked,conflicts,101);
        Assert(selected.Count==1&&selected[0].RecordId=="series",
            "Conflicting rows consumed the upload quota");
        var many=new List<ReminderSyncEnvelope>();
        for(int i=0;i<150;i++)
            many.Add(new ReminderSyncEnvelope { Collection="reminders",RecordId="s"+i,DeviceId="device",
                Counter=i+1,SchemaVersion=1,Payload="{}" });
        Assert(ReminderSyncClient.SelectUploadBatch(many,conflicts,101).Count==101,
            "Upload batch limit was not applied after filtering");
        Console.WriteLine("PASS: refreshed decisions, advanced cursor, one-off actions and upload quota");
    }

    private static void CloudActionCausality()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"action-causality");
        Directory.CreateDirectory(folder);
        var morning=new DateTime(2026,12,13,8,0,0);
        var book=HistoryItem("book","daily",morning);
        var document=new ReminderDocument();
        document.Reminders.Add(ReminderStore.AfterOccurrence(book,morning));
        string path=Path.Combine(folder,"live.sqlite");
        SqliteReminderStore.Create(path,document);
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"before.sqlite")));
        client.Synchronize();
        string id=ReminderStore.OccurrenceId(book,morning);

        // A beta.4 action without an origin becomes the shared baseline.
        var first=new ReminderSlotAction { Id=id,Series=book.Id,Original=book.DueLocal,State="snoozed",
            Effective="2026-12-13T21:00:00" };
        cloud.Put(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=id,DeviceId="phone",
            Counter=10,SchemaVersion=1,Payload=first.Encode() });
        Assert(client.Synchronize().Applied==1,"Legacy phone action was not applied");

        long revision;
        var live=store.ReadSnapshot(out revision);
        live.Reminders.Find(delegate(ReminderItem row){return row.Id==id;}).DueLocal="2026-12-13T21:10:00";
        store.Save(live);
        var sequentialEdit=client.Synchronize();
        Assert(sequentialEdit.Uploaded==1&&sequentialEdit.ConflictCount==0,"Sequential local edit conflicted");
        string pcName=cloud.FindObjectForRecord(id,true);
        var pcEnvelope=ReminderSyncEnvelope.Decode(pcName,cloud.Read(pcName));
        var pcAction=ReminderSlotAction.Decode(pcEnvelope);
        Assert(pcAction.BaseCounter=="10"&&pcAction.BaseDevice=="phone"&&pcAction.ChangedLocal!=null,
            "Local action lost its origin or author time");

        // An independent branch with a different counter must conflict.
        string changed=ReminderStore.ToValue(DateTime.Now);
        var independent=new ReminderSlotAction { Id=id,Series=book.Id,Original=book.DueLocal,State="snoozed",
            Effective="2026-12-13T21:30:00",BaseCounter="10",BaseDevice="phone",ChangedLocal=changed };
        cloud.Put(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=id,DeviceId="phone",
            Counter=100,SchemaVersion=1,Payload=independent.Encode() });
        var conflict=client.Synchronize();
        Assert(conflict.ConflictCount==1&&conflict.Uploaded==0,"Independent different-counter action was not a conflict");
        Assert(store.ReadSnapshot(out revision).Reminders.Find(
            delegate(ReminderItem row){return row.Id==id;}).DueLocal=="2026-12-13T21:10:00",
            "Independent action overwrote the local action");
        var rows=store.ReadSyncConflicts();
        Assert(rows.Count==1&&rows[0].LocalChanged!=null&&rows[0].RemoteChanged!=null,
            "Conflict view lost the action times");
        var kept=client.ResolveConflict(id,true,rows[0].RemoteObject);
        Assert(kept.Status=="resolved"&&store.ReadSyncConflicts().Count==0&&kept.Pass.Uploaded==1,
            "Keep-local did not resolve and upload the causal action");
        string keptName=cloud.FindObjectForRecord(id,true);
        var keptEnvelope=ReminderSyncEnvelope.Decode(keptName,cloud.Read(keptName));
        var keptAction=ReminderSlotAction.Decode(keptEnvelope);
        Assert(keptAction.BaseCounter=="100"&&keptAction.BaseDevice=="phone",
            "The decision did not use the cloud revision as its origin");

        // A reply based on the kept revision is sequential, not a conflict.
        var reply=new ReminderSlotAction { Id=id,Series=book.Id,Original=book.DueLocal,State="snoozed",
            Effective="2026-12-13T21:40:00",BaseCounter=keptEnvelope.Counter.ToString(),
            BaseDevice=keptEnvelope.DeviceId,ChangedLocal=changed };
        cloud.Put(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=id,DeviceId="phone",
            Counter=120,SchemaVersion=1,Payload=reply.Encode() });
        var sequential=client.Synchronize();
        Assert(sequential.Applied==1&&sequential.ConflictCount==0&&store.ReadSnapshot(out revision)
            .Reminders.Find(delegate(ReminderItem row){return row.Id==id;}).DueLocal=="2026-12-13T21:40:00",
            "A reply based on the local revision was not applied");

        // Equal counters from different devices are independent branches too.
        var baseline=CurrentJournalRecord(path,"reminder_occurrences",id);
        var equalLive=store.ReadSnapshot(out revision);
        equalLive.Reminders.Find(delegate(ReminderItem row){return row.Id==id;}).DueLocal="2026-12-13T21:50:00";
        store.Save(equalLive);
        long expectedCounter=CurrentJournalRecord(path,"reminder_occurrences",id).Counter;
        Assert(expectedCounter>baseline.Counter,"Independent local action did not advance the journal during Save");
        var twin=new ReminderSlotAction { Id=id,Series=book.Id,Original=book.DueLocal,State="completed",
            Effective="2026-12-13T21:45:00",BaseCounter=baseline.Counter.ToString(),
            BaseDevice=baseline.DeviceId,ChangedLocal=changed };
        cloud.Put(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=id,DeviceId="third",
            Counter=expectedCounter,SchemaVersion=1,Payload=twin.Encode() });
        var twinConflict=client.Synchronize();
        Assert(twinConflict.ConflictCount==1&&twinConflict.Uploaded==0,"Equal-counter independent action was applied");
        Assert(ReminderStore.IsTaskCompleted(store.ReadSnapshot(out revision).Reminders.Find(
            delegate(ReminderItem row){return row.Id==id;}))==false,"Equal-counter conflict changed the local action");

        // Pending changes block a disconnect; resolving them allows it.
        string space=store.ReadSyncBinding();
        bool cleared=false;
        Assert(!store.DisconnectSync(space,delegate { cleared=true; })&&!cleared&&store.HasSyncBinding(),
            "Disconnected while an action was still pending");
        var twinRow=store.ReadSyncConflicts()[0];
        Assert(client.ResolveConflict(id,true,twinRow.RemoteObject).Status=="resolved",
            "Equal-counter conflict could not be resolved");
        Assert(store.ReadSyncConflicts().Count==0,"Resolved conflict was not cleared");

        // A real snapshot restores the logical data once disconnected.
        string backup=Path.Combine(folder,"restore.sqlite");
        long snapshotRevision=store.CreateSnapshot(backup);
        Assert(snapshotRevision>0,"Snapshot was not created");
        Assert(store.DisconnectSync(space,delegate { }),"Clean disconnect after resolution was refused");
        store.RestoreSnapshot(backup);
        long restoredRevision;
        var restored=store.ReadSnapshot(out restoredRevision);
        Assert(restored.Reminders.Exists(delegate(ReminderItem row){return row.Id==id;}),
            "Restored snapshot lost the occurrence action");

        // A lost receipt keeps an enriched action pending until a direct
        // read-back verifies the identical object, without a second PUT.
        string resendFolder=Path.Combine(ConfigStore.DirectoryPath,"action-resend");
        Directory.CreateDirectory(resendFolder);
        var resendBook=HistoryItem("book","daily",morning);
        var resendDocument=new ReminderDocument();
        resendDocument.Reminders.Add(ReminderStore.AfterOccurrence(resendBook,morning));
        string resendPath=Path.Combine(resendFolder,"live.sqlite");
        SqliteReminderStore.Create(resendPath,resendDocument);
        var resendStore=new SqliteReminderStore(resendPath);
        var resendCloud=new FakeSyncStore();
        var resendClient=new ReminderSyncClient(resendStore,resendCloud);
        resendClient.ConfirmFirstSync(resendClient.PrepareFirstSync(Path.Combine(resendFolder,"before.sqlite")));
        resendClient.Synchronize();
        long resendRevision;
        var resendLive=resendStore.ReadSnapshot(out resendRevision);
        var resendRow=HistoryItem(ReminderStore.OccurrenceId(resendBook,morning),"once",morning.AddMinutes(784));
        resendRow.ParentId=resendBook.Id; resendRow.OriginalDueLocal=resendBook.DueLocal;
        resendRow.Snoozed=true; resendRow.OccurrenceRepeat="daily";
        resendLive.Reminders.Add(resendRow);
        resendStore.Save(resendLive);
        resendCloud.LoseReceipt=true;
        bool failed=false;
        try { resendClient.Synchronize(); } catch(IOException) { failed=true; }
        Assert(failed,"Lost receipt did not fail the pass");
        resendCloud.LoseReceipt=false;
        int attempts=resendCloud.WriteAttempts;
        resendCloud.WriteStatus=503;
        var resendPass=resendClient.Synchronize();
        Assert(resendPass.Uploaded==0&&resendPass.PendingCount==0&&resendPass.ConflictCount==0&&
            resendCloud.WriteAttempts==attempts,"Recovery did not confirm the pending action by read-back alone");
        string resendName=resendCloud.FindObjectForRecord(resendRow.Id,true);
        var resendEnvelope=ReminderSyncEnvelope.Decode(resendName,resendCloud.Read(resendName));
        var resendAction=ReminderSlotAction.Decode(resendEnvelope);
        Assert(resendAction.ChangedLocal!=null,"Resent action lost its author time");
        Console.WriteLine("PASS: causal action origins, independent branches, equal counters, resend and restore");
    }

    private static void CloudActionCausalityBenchmark()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"causality-benchmark");
        Directory.CreateDirectory(folder);
        var morning=new DateTime(2026,12,13,8,0,0);
        var book=HistoryItem("book","daily",morning);
        var document=new ReminderDocument();
        document.Reminders.Add(ReminderStore.AfterOccurrence(book,morning));
        string path=Path.Combine(folder,"live.sqlite");
        SqliteReminderStore.Create(path,document);
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"before.sqlite")));
        client.Synchronize();
        string id=ReminderStore.OccurrenceId(book,morning);
        var first=new ReminderSlotAction { Id=id,Series=book.Id,Original=book.DueLocal,State="snoozed",
            Effective="2026-12-13T21:00:00" };
        cloud.Put(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=id,DeviceId="phone",
            Counter=10,SchemaVersion=1,Payload=first.Encode() });
        client.Synchronize();
        long revision;
        var live=store.ReadSnapshot(out revision);
        live.Reminders.Find(delegate(ReminderItem row){return row.Id==id;}).DueLocal="2026-12-13T21:10:00";
        store.Save(live);
        client.Synchronize();
        var independent=new ReminderSlotAction { Id=id,Series=book.Id,Original=book.DueLocal,State="completed",
            Effective="2026-12-13T21:30:00",BaseCounter="10",BaseDevice="phone",
            ChangedLocal=ReminderStore.ToValue(DateTime.Now) };
        cloud.Put(new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=id,DeviceId="phone",
            Counter=100,SchemaVersion=1,Payload=independent.Encode() });
        client.Synchronize();
        Assert(store.ReadSyncConflicts().Count==1,"Benchmark conflict fixture missing");

        byte[] template;
        using(var db=new ReminderSqlConnection(path,1))
        {
            db.Exec("BEGIN;");
            using(var read=db.Prepare("SELECT payload FROM reminders WHERE id=?1"))
            { read.Bind(1,id); template=read.Next()?read.Blob(0):null; }
            db.Exec("COMMIT;");
        }
        Assert(template!=null&&template.Length>0,"Benchmark history template missing");
        using(var db=new ReminderSqlConnection(path,2))
        {
            db.Exec("BEGIN;");
            using(var write=db.Prepare("INSERT OR REPLACE INTO reminders(id,ordinal,due,status,series,payload) VALUES(?1,?2,?3,?4,?5,?6)"))
            {
                for(int i=0;i<50000;i++)
                {
                    write.Bind(1,"history-"+i); write.Bind(2,100000+i);
                    write.Bind(3,"2026-01-01T09:00:00"); write.Bind(4,1);
                    write.Bind(5,book.Id); write.Bind(6,template); write.Run();
                }
            }
            db.Exec("COMMIT;");
        }
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var rows=store.ReadSyncConflicts();
        watch.Stop();
        Assert(rows.Count==1,"Large history hid the stored conflict");
        Console.WriteLine("CONFLICT READ rows=50002 ms="+watch.ElapsedMilliseconds);
        Assert(watch.ElapsedMilliseconds<2000,"Reading conflicts scaled with the full history");
    }

    private static ReminderDocument SeriesConflictDocument(DateTime morning,out ReminderItem book,
        out ReminderItem closed,out ReminderItem pending)
    {
        book=HistoryItem("book","daily",morning);
        var document=new ReminderDocument { HistoryStartedLocal="2026-12-01T00:00:00" };
        document.Reminders.Add(ReminderStore.AfterOccurrence(book,morning));
        closed=ClosedOccurrence("book-done",book.Id,"daily",morning.AddDays(-1),false);
        document.Reminders.Add(closed);
        pending=HistoryItem(ReminderStore.OccurrenceId(book,morning),"once",morning.AddMinutes(784));
        pending.ParentId=book.Id; pending.OriginalDueLocal=book.DueLocal; pending.Snoozed=true;
        pending.OccurrenceRepeat="daily";
        document.Reminders.Add(pending);
        return document;
    }

    private static void CloudScheduleWithPendingTitle()
    {
        var morning=new DateTime(2026,12,13,8,0,0);
        string folder=Path.Combine(ConfigStore.DirectoryPath,"series-pending-title");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        ReminderItem book,closed,pending;
        SqliteReminderStore.Create(path,SeriesConflictDocument(morning,out book,out closed,out pending));
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"before.sqlite")));
        client.Synchronize();

        // The schedule changed on the phone while two local title edits were offline.
        var weekly=HistoryItem("book","weekly",morning.AddDays(1));
        var remote=new ReminderSyncEnvelope { Collection="reminders",RecordId="book",DeviceId="phone",
            Counter=CurrentJournalRecord(path,"reminders","book").Counter+1,SchemaVersion=1,
            Payload=ReminderSyncSeries.Project(weekly).Encode() };
        cloud.Put(remote);
        long revision;
        foreach(string title in new[]{"Draft","Edited title"})
        {
            var document=store.ReadSnapshot(out revision);
            document.Reminders.Find(delegate(ReminderItem row){return row.Id=="book";}).Title=title;
            store.Save(document);
        }
        Assert(CurrentJournalRecord(path,"reminders","book").Counter>remote.Counter,
            "The pending title must be newer than the remote schedule");
        var pass=client.Synchronize();
        Assert(pass.ConflictCount==1&&pass.Uploaded==0,"Schedule conflict leaked a pending title");
        var conflict=store.ReadSyncConflicts()[0];
        Assert(conflict.RemoteObject==remote.ObjectName(),"Conflict identifies a local edit as the cloud object");
        Assert(client.ResolveSeriesConflict("book",false,conflict.RemoteObject).Status=="resolved",
            "A newer local title made the cloud schedule impossible to accept");
        var live=store.ReadSnapshot(out revision);
        var merged=live.Reminders.Find(delegate(ReminderItem row){return row.Id=="book";});
        Assert(merged.Title=="Edited title"&&merged.Repeat=="weekly"&&store.ReadSyncConflicts().Count==0,
            "Schedule resolution lost the independent title change or left the conflict open");
        Console.WriteLine("PASS: pending title and remote schedule resolve using the cloud revision");
    }

    private static void CloudSeriesConflicts()
    {
        var morning=new DateTime(2026,12,13,8,0,0);
        // Keep the local schedule and its occurrence.
        string folder=Path.Combine(ConfigStore.DirectoryPath,"series-conflict-keep");
        Directory.CreateDirectory(folder);
        ReminderItem book,closed,pending;
        var document=SeriesConflictDocument(morning,out book,out closed,out pending);
        string path=Path.Combine(folder,"live.sqlite");
        SqliteReminderStore.Create(path,document);
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"before.sqlite")));
        client.Synchronize();

        var weekly=HistoryItem("book","weekly",morning.AddDays(1));
        cloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId="book",DeviceId="phone",
            Counter=100,SchemaVersion=1,Payload=ReminderSyncSeries.Project(weekly).Encode() });
        var conflict=client.Synchronize();
        Assert(conflict.ConflictCount==1&&conflict.Uploaded==0,
            "Remote schedule change was not a conflict: conflicts="+conflict.ConflictCount+
            " uploaded="+conflict.Uploaded+" stored="+store.ReadSyncConflicts().Count);
        var rows=store.ReadSyncConflicts();
        Assert(rows.Count==1&&rows[0].Kind=="series","Series conflict was not stored");
        long revision;
        var live=store.ReadSnapshot(out revision);
        Assert(live.Reminders.Find(delegate(ReminderItem row){return row.Id=="book";}).Repeat=="daily"&&
            live.Reminders.Find(delegate(ReminderItem row){return row.Id==pending.Id;})!=null,
            "Series conflict changed the local schedule or occurrence");
        var keep=client.ResolveSeriesConflict("book",true,rows[0].RemoteObject);
        Assert(keep.Status=="resolved"&&store.ReadSyncConflicts().Count==0,"Keep-local series decision failed");
        string keptName=cloud.FindObjectForRecord("book",true);
        var keptEnvelope=ReminderSyncEnvelope.Decode(keptName,cloud.Read(keptName));
        Assert(ReminderSyncPayload.DecodeSeries(keptEnvelope).Repeat=="daily",
            "Keep-local series decision did not upload the local schedule");

        // Accept the cloud schedule: closed history stays, incompatible old open exceptions are explicitly retired.
        string acceptFolder=Path.Combine(ConfigStore.DirectoryPath,"series-conflict-accept");
        Directory.CreateDirectory(acceptFolder);
        ReminderItem acceptBook,acceptClosed,acceptPending;
        var acceptDoc=SeriesConflictDocument(morning,out acceptBook,out acceptClosed,out acceptPending);
        SqliteReminderStore.Create(Path.Combine(acceptFolder,"live.sqlite"),acceptDoc);
        var acceptStore=new SqliteReminderStore(Path.Combine(acceptFolder,"live.sqlite"));
        var acceptCloud=new FakeSyncStore();
        var acceptClient=new ReminderSyncClient(acceptStore,acceptCloud);
        acceptClient.ConfirmFirstSync(acceptClient.PrepareFirstSync(Path.Combine(acceptFolder,"before.sqlite")));
        acceptClient.Synchronize();
        acceptCloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId="book",DeviceId="phone",
            Counter=100,SchemaVersion=1,Payload=ReminderSyncSeries.Project(weekly).Encode() });
        Assert(acceptClient.Synchronize().ConflictCount==1,"Accept fixture did not conflict");
        var acceptRow=acceptStore.ReadSyncConflicts()[0];
        var accepted=acceptClient.ResolveSeriesConflict("book",false,acceptRow.RemoteObject);
        Assert(accepted.Status=="resolved","Accept series decision failed");
        long acceptRevision;
        var acceptedLive=acceptStore.ReadSnapshot(out acceptRevision);
        Assert(acceptedLive.Reminders.Find(delegate(ReminderItem row){return row.Id=="book";}).Repeat=="weekly"&&
            acceptedLive.Reminders.Find(delegate(ReminderItem row){return row.Id==closed.Id;})!=null&&
            !acceptedLive.Reminders.Exists(row=>row.Id==pending.Id&&(!ReminderStore.IsTaskClosed(row)||row.Active||row.PendingAlert)),
            "Accepted schedule did not keep history or retire the pending exception");
        Assert(acceptClient.Synchronize().ConflictCount==0&&!acceptStore.ReadSnapshot(out acceptRevision).Reminders.Exists(
            row=>row.Id==pending.Id&&(!ReminderStore.IsTaskClosed(row)||row.Active||row.PendingAlert)),
            "Replay rearmed an incompatible old firing");

        // Deletion: preserve the visible local version as a deterministic synchronized successor, then accept on a fresh profile.
        string deleteFolder=Path.Combine(ConfigStore.DirectoryPath,"series-conflict-delete");
        Directory.CreateDirectory(deleteFolder);
        ReminderItem deleteBook,deleteClosed,deletePending;
        var deleteDoc=SeriesConflictDocument(morning,out deleteBook,out deleteClosed,out deletePending);
        SqliteReminderStore.Create(Path.Combine(deleteFolder,"live.sqlite"),deleteDoc);
        var deleteStore=new SqliteReminderStore(Path.Combine(deleteFolder,"live.sqlite"));
        var deleteCloud=new FakeSyncStore();
        var deleteClient=new ReminderSyncClient(deleteStore,deleteCloud);
        deleteClient.ConfirmFirstSync(deleteClient.PrepareFirstSync(Path.Combine(deleteFolder,"before.sqlite")));
        deleteClient.Synchronize();
        deleteCloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId="book",DeviceId="phone",
            Counter=200,SchemaVersion=1,Payload=null });
        Assert(deleteClient.Synchronize().ConflictCount==1,"Remote deletion was not a conflict");
        var deleteRow=deleteStore.ReadSyncConflicts()[0];
        var keptLocal=deleteClient.ResolveSeriesConflict("book",true,deleteRow.RemoteObject);
        Assert(keptLocal.Status=="resolved","Keep-local deletion decision failed");
        long deleteRevision;string restoredBookId=ExpectedConflictRestoreId("book");
        var deleteLive=deleteStore.ReadSnapshot(out deleteRevision);
        var restoredBook=deleteLive.Reminders.Find(row=>row.Id==restoredBookId);
        var oldBookTombstone=CurrentJournalRecord(Path.Combine(deleteFolder,"live.sqlite"),"reminders","book");
        Assert(restoredBook!=null&&!restoredBook.SyncLocalOnly&&restoredBook.Repeat=="daily"&&
            deleteLive.Reminders.Count(row=>row.Id==restoredBookId)==1&&
            !deleteLive.Reminders.Exists(row=>row.Id=="book"||row.ParentId=="book")&&
            oldBookTombstone!=null&&oldBookTombstone.Payload==null&&deleteCloud.FindObjectForRecord(restoredBookId,true)!=null,
            "Verified deletion did not synchronize a single restored root or resurrected the old identity");
        var quiet=deleteClient.Synchronize();
        Assert(quiet.ConflictCount==0&&quiet.Uploaded==0,"Restored root echoed or conflicted again");
        // An ordinary editor must keep the successor synchronized, not revive the deleted identity.
        var edited=restoredBook.Copy();
        edited.Title="Книга после правки";
        ReminderStore.PreserveReminderIntent(edited,restoredBook);
        var editDocument=deleteStore.ReadSnapshot(out deleteRevision);
        int editIndex=editDocument.Reminders.FindIndex(row=>row.Id==restoredBookId);
        editDocument.Reminders[editIndex]=edited;
        deleteStore.Save(editDocument);
        Assert(!deleteStore.ReadSnapshot(out deleteRevision).Reminders.Find(row=>row.Id==restoredBookId).SyncLocalOnly,
            "Editing a restored series made it local-only");
        var afterEdit=deleteClient.Synchronize();
        var liveCloud=ReminderSyncEnvelope.Decode(deleteCloud.FindObjectForRecord(restoredBookId,true),
            deleteCloud.Read(deleteCloud.FindObjectForRecord(restoredBookId,true)));
        Assert(afterEdit.ConflictCount==0&&afterEdit.Uploaded==1&&ReminderSyncPayload.DecodeSeries(liveCloud).Title==edited.Title&&
            CurrentJournalRecord(Path.Combine(deleteFolder,"live.sqlite"),"reminders","book").Payload==null&&
            !deleteStore.ReadSnapshot(out deleteRevision).Reminders.Exists(row=>row.Id=="book"||row.ParentId=="book"),
            "Editing a restored series did not publish the successor or recreated the deleted identity");

        Assert(deleteStore.DisconnectSync(deleteStore.ReadSyncBinding(),delegate { }),
            "The restored series blocked disconnect");
        var reconnect=deleteClient.PrepareFirstSync(Path.Combine(deleteFolder,"reconnect.sqlite"));
        Assert(reconnect.CanProceed&&reconnect.RemoteAdditions==0,
            "The old cloud deletion blocked the synchronized successor");
        deleteClient.ConfirmFirstSync(reconnect);
        deleteCloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId="book",DeviceId="tablet",
            Counter=250,SchemaVersion=1,Payload=null });
        var reconnected=deleteClient.Synchronize();
        var afterReconnect=deleteStore.ReadSnapshot(out deleteRevision);
        Assert(reconnected.ConflictCount==0&&reconnected.Uploaded==0&&
            afterReconnect.Reminders.Count(row=>row.Id==restoredBookId&&!row.SyncLocalOnly&&row.Title==edited.Title)==1&&
            !afterReconnect.Reminders.Exists(row=>row.Id=="book"||row.ParentId=="book"),
            "Reconnecting lost the restored series, duplicated it, or reopened a resolved deletion");
        Console.WriteLine("PASS: verified deletion successor remains synchronized when editing, reconnecting and receiving another tombstone");

        string acceptDeleteFolder=Path.Combine(ConfigStore.DirectoryPath,"series-conflict-delete-accept");
        Directory.CreateDirectory(acceptDeleteFolder);
        ReminderItem goneBook,goneClosed,gonePending;
        var acceptDeleteDoc=SeriesConflictDocument(morning,out goneBook,out goneClosed,out gonePending);
        SqliteReminderStore.Create(Path.Combine(acceptDeleteFolder,"live.sqlite"),acceptDeleteDoc);
        var acceptDeleteStore=new SqliteReminderStore(Path.Combine(acceptDeleteFolder,"live.sqlite"));
        var acceptDeleteCloud=new FakeSyncStore();
        var acceptDeleteClient=new ReminderSyncClient(acceptDeleteStore,acceptDeleteCloud);
        acceptDeleteClient.ConfirmFirstSync(acceptDeleteClient.PrepareFirstSync(Path.Combine(acceptDeleteFolder,"before.sqlite")));
        acceptDeleteClient.Synchronize();
        acceptDeleteCloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId="book",DeviceId="phone",
            Counter=300,SchemaVersion=1,Payload=null });
        // A concurrent live revision with a higher counter cannot undo a deletion.
        acceptDeleteCloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId="book",DeviceId="tablet",
            Counter=301,SchemaVersion=1,Payload=ReminderSyncSeries.Project(weekly).Encode() });
        Assert(acceptDeleteClient.Synchronize().ConflictCount==1,"Accept deletion fixture did not conflict");
        var acceptDeleteRow=acceptDeleteStore.ReadSyncConflicts()[0];
        Assert(acceptDeleteRow.SeriesKind=="delete"&&
            acceptDeleteRow.RemoteObject==acceptDeleteCloud.FindObjectForRecord("book",false),
            "Higher counter picked a live edit instead of the cloud deletion");
        Assert(acceptDeleteClient.ResolveSeriesConflict("book",false,acceptDeleteRow.RemoteObject).Status=="resolved",
            "Closed slots blocked explicit cloud deletion");
        long goneRevision;
        var gone=acceptDeleteStore.ReadSnapshot(out goneRevision);
        Assert(!gone.Reminders.Exists(row=>row.Id=="book"||row.ParentId=="book")&&acceptDeleteStore.ReadSyncConflicts().Count==0,
            "Deletion retained the series, its exceptions or the conflict");
        // Only an unconsumed future exception. This conflict is still safe to accept.
        string safeFolder=Path.Combine(ConfigStore.DirectoryPath,"series-delete-future-only");
        Directory.CreateDirectory(safeFolder);
        string safePath=Path.Combine(safeFolder,"live.sqlite");
        ReminderItem safeBook,safeClosed,safePending;
        var safeDoc=SeriesConflictDocument(DateTime.Today.AddDays(7).AddHours(8),out safeBook,out safeClosed,out safePending);
        safeDoc.Reminders.Remove(safeClosed);
        SqliteReminderStore.Create(safePath,safeDoc);
        var safeStore=new SqliteReminderStore(safePath);
        var safeCloud=new FakeSyncStore();
        var safeClient=new ReminderSyncClient(safeStore,safeCloud);
        safeClient.ConfirmFirstSync(safeClient.PrepareFirstSync(Path.Combine(safeFolder,"before.sqlite")));
        safeClient.Synchronize();
        safeCloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId="book",DeviceId="phone",
            Counter=300,SchemaVersion=1,Payload=null });
        Assert(safeClient.Synchronize().ConflictCount==1,"Future exception should require an explicit decision");
        var safeConflict=safeStore.ReadSyncConflicts()[0];
        Assert(safeClient.ResolveSeriesConflict("book",false,safeConflict.RemoteObject).Status=="resolved"&&
            safeStore.ReadSnapshot(out goneRevision).Reminders.Count==0,"Safe deletion left a dangling exception");
        safeCloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId="book",DeviceId="tablet",
            Counter=999,SchemaVersion=1,Payload=ReminderSyncSeries.Project(safeBook).Encode() });
        safeClient.Synchronize();
        Assert(safeStore.ReadSnapshot(out goneRevision).Reminders.Count==0,"Replayed schedule resurrected deleted series");
        Console.WriteLine("PASS: series conflicts keep or accept schedules and deletions without silent loss");
    }

    private static void ProtectedOneOffConflicts()
    {
        foreach(bool completed in new[]{true,false})
        foreach(bool deletion in new[]{true,false})
        {
            string folder=Path.Combine(ConfigStore.DirectoryPath,"one-off-history-"+completed+"-"+deletion);
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"live.sqlite");
            var date=DateTime.Today.AddDays(-1).AddHours(8);
            var initial=new ReminderDocument();
            var once=HistoryItem("once-history","once",date);
            once.ExplicitlyActive=true;
            once.Favorite=deletion;
            initial.Reminders.Add(once);
            SqliteReminderStore.Create(path,initial);
            var store=new SqliteReminderStore(path);
            var cloud=new FakeSyncStore();
            var client=new ReminderSyncClient(store,cloud);
            client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"before.sqlite")));
            client.Synchronize();
            long revision;
            var document=store.ReadSnapshot(out revision);
            var local=document.Reminders[0];
            local.Active=false;
            local.OnceDeliveryConsumed=true;
            local.TaskCompleted=completed;
            local.OriginalDueLocal=local.SyncAnchorLocal=local.DueLocal;
            if(completed) local.CompletedLocal=ReminderStore.ToValue(date.AddMinutes(8));
            store.Save(document);
            client.Synchronize();
            var previous=store.ReadSnapshot(out revision).Reminders[0].Copy();
            Assert(previous.Favorite==deletion&&previous.CompletedLocal==local.CompletedLocal&&previous.TaskCompleted==completed,
                "A completed or delivered one-off lost its original metadata");
            if(completed)
            {
                string slot=ReminderStore.OccurrenceId(once,date);
                var priorSlot=CurrentJournalRecord(path,"reminder_occurrences",slot);
                var priorSchedule=ReminderSyncPayload.DecodeSeries(CurrentJournalRecord(path,"reminders",once.Id));
                Assert(priorSlot!=null,"Completion was not synchronized before changing the star");
                var starred=store.ReadSnapshot(out revision);
                starred.Reminders[0].Favorite=!deletion;
                store.Save(starred);
                var queued=store.ReadPendingChanges(10);
                Assert(queued.Count==1&&queued[0].Collection=="reminders"&&queued[0].Payload!=null,
                    "Changing the star on a completed reminder should queue only a schedule field edit");
                var nextSchedule=ReminderSyncPayload.DecodeSeries(queued[0]);
                Assert(nextSchedule.Favorite!=deletion&&nextSchedule.Active==priorSchedule.Active&&
                    nextSchedule.DueLocal==priorSchedule.DueLocal&&nextSchedule.Title==priorSchedule.Title,
                    "Favorite changed the original schedule");
                Assert(client.Synchronize().Uploaded==1&&
                    CurrentJournalRecord(path,"reminder_occurrences",slot).SameEnvelope(priorSlot),
                    "Favorite replayed the completion or created an occurrence");
                previous=store.ReadSnapshot(out revision).Reminders[0].Copy();
                Assert(previous.Favorite!=deletion&&!previous.Active&&previous.TaskCompleted==true&&
                    previous.CompletedLocal==local.CompletedLocal,"Changing the star rearmed a completed reminder");
            }
            var replacement=HistoryItem(once.Id,"once",date.AddDays(5));
            var remote=new ReminderSyncEnvelope { Collection="reminders",RecordId=once.Id,DeviceId="phone",
                Counter=300,SchemaVersion=1,Payload=deletion?null:ReminderSyncSeries.Project(replacement).Encode() };
            cloud.Put(remote);
            Assert(client.Synchronize().ConflictCount==1&&store.ReadSyncConflicts().Count==1,
                "Missing conflict for a delivered root with no child");
            var conflict=store.ReadSyncConflicts()[0];
            Assert(conflict.SeriesKind==(deletion?"delete":"schedule")&&
                store.ReadSnapshot(out revision).Reminders[0].SameState(previous),"Incoming revision replaced delivery history");
            Assert(client.ResolveSeriesConflict(once.Id,true,conflict.RemoteObject).Status=="resolved",
                "Keep-local resolution failed for delivered root");
            cloud.Put(remote);
            Assert(client.Synchronize().ConflictCount==0,"An old cloud object reopened a resolved conflict");
            string expectedId=deletion?ExpectedConflictRestoreId(once.Id):once.Id;
            var kept=store.ReadSnapshot(out revision).Reminders.Single(r=>r.Id==expectedId);
            Assert(!kept.SyncLocalOnly&&kept.Favorite==previous.Favorite&&!kept.Active&&!kept.PendingAlert&&kept.TaskCompleted==completed&&
                kept.DueLocal==once.DueLocal&&kept.CompletedLocal==previous.CompletedLocal,
                "Old replay rearmed or overwrote the selected one-off");
            if(deletion)
            {
                Assert(!store.ReadSnapshot(out revision).Reminders.Exists(r=>r.Id==once.Id||r.ParentId==once.Id)&&
                    CurrentJournalRecord(path,"reminders",once.Id).Payload==null&&cloud.FindObjectForRecord(expectedId,true)!=null,
                    "Explicit restoration resurrected deleted identity or retained local-only state");
            }
            if(deletion && completed)
            {
                var keptDocument=store.ReadSnapshot(out revision);
                keptDocument.Reminders.Single(r=>r.Id==expectedId).Favorite=!kept.Favorite;
                store.Save(keptDocument);
                Assert(client.Synchronize().Uploaded==1&&CurrentJournalRecord(path,"reminders",once.Id).Payload==null&&
                    !store.ReadSnapshot(out revision).Reminders.Single(r=>r.Id==expectedId).Active&&
                    !store.ReadSnapshot(out revision).Reminders.Exists(r=>r.Id==once.Id),
                    "A favorite edit must publish the restored successor without recreating the deleted cloud reminder");
            }
        }
        Console.WriteLine("PASS: delivered and completed one-offs survive deletion, rescheduling and replay");
    }

    private static void CloudSyncOccurrenceHistory()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"cloud-sync-occurrence-history");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        var due=new DateTime(2027,7,1,9,0,0);
        var series=HistoryItem("history-series","daily",due);
        var completed=ClosedOccurrence("history-completed",series.Id,"daily",due.AddDays(-2),false);
        var skipped=ClosedOccurrence("history-skipped",series.Id,"daily",due.AddDays(-1),true);
        var document=new ReminderDocument { HistoryStartedLocal="2026-12-01T00:00:00" };
        document.Reminders.Add(series); document.Reminders.Add(completed); document.Reminders.Add(skipped);
        SqliteReminderStore.Create(path,document);
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        var preview=client.PrepareFirstSync(Path.Combine(folder,"before.sqlite"));
        Assert(preview.CanProceed,"Closed occurrence history blocked the first sync");
        client.ConfirmFirstSync(preview);
        client.Synchronize();

        var schedule=HistoryItem(series.Id,"weekly",due.AddDays(1));
        cloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId=series.Id,DeviceId="phone",
            Counter=40,SchemaVersion=1,Payload=ReminderSyncSeries.Project(schedule).Encode() });
        var applied=client.Synchronize();
        Assert(applied.ConflictCount==0&&applied.Applied==1,
            "Closed occurrence history blocked a schedule change");
        long afterSchedule; var scheduled=store.ReadSnapshot(out afterSchedule);
        var scheduledRoot=scheduled.Reminders.Find(delegate(ReminderItem row){return row.Id==series.Id;});
        var keptCompleted=scheduled.Reminders.Find(delegate(ReminderItem row){return row.Id==completed.Id;});
        var keptSkipped=scheduled.Reminders.Find(delegate(ReminderItem row){return row.Id==skipped.Id;});
        Assert(scheduledRoot.Repeat=="weekly"&&keptCompleted!=null&&keptSkipped!=null&&
            ReminderStore.IsTaskCompleted(keptCompleted)&&keptSkipped.TaskSkipped,
            "Schedule change removed or damaged closed occurrence history");

        var pending=HistoryItem("history-pending","once",due.AddDays(3));
        pending.ParentId=series.Id; pending.OccurrenceRepeat="daily";
        pending.OriginalDueLocal=ReminderStore.ToValue(due.AddDays(3));
        pending.Active=true; pending.PendingAlert=true; pending.Snoozed=true; pending.TaskCompleted=false;
        Assert(ReminderStore.IsValid(pending),"Invalid unfinished occurrence fixture");
        scheduled.Reminders.Add(pending);
        store.Save(scheduled);

        var nextSchedule=HistoryItem(series.Id,"monthly",due.AddDays(2));
        cloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId=series.Id,DeviceId="phone",
            Counter=50,SchemaVersion=1,Payload=ReminderSyncSeries.Project(nextSchedule).Encode() });
        var conflict=client.Synchronize();
        Assert(conflict.ConflictCount==1&&conflict.Applied==0&&conflict.Conflicts[0].Code=="occurrence",
            "Unfinished occurrence did not produce a per-record schedule conflict");
        long afterConflict; var conflicted=store.ReadSnapshot(out afterConflict);
        var conflictedRoot=conflicted.Reminders.Find(delegate(ReminderItem row){return row.Id==series.Id;});
        var stillPending=conflicted.Reminders.Find(delegate(ReminderItem row){return row.Id==pending.Id;});
        Assert(conflictedRoot.Repeat=="weekly"&&stillPending!=null&&stillPending.Active&&stillPending.PendingAlert&&
            conflicted.Reminders.Find(delegate(ReminderItem row){return row.Id==completed.Id;})!=null&&
            conflicted.Reminders.Find(delegate(ReminderItem row){return row.Id==skipped.Id;})!=null,
            "Conflicting schedule change damaged the series or its occurrence history");

        var resolvedPending=conflicted.Reminders.Find(delegate(ReminderItem row){return row.Id==pending.Id;});
        resolvedPending.Active=false; resolvedPending.PendingAlert=false; resolvedPending.Snoozed=false;
        resolvedPending.TaskCompleted=true; resolvedPending.CompletedLocal=ReminderStore.ToValue(due.AddDays(3).AddMinutes(5));
        Assert(ReminderStore.IsValid(resolvedPending),"Invalid resolved occurrence fixture");
        store.Save(conflicted);
        var resolved=client.Synchronize();
        long afterResolved; var resolvedLive=store.ReadSnapshot(out afterResolved);
        Assert(resolved.ConflictCount==0&&resolved.Applied==1&&
            resolvedLive.Reminders.Find(delegate(ReminderItem row){return row.Id==series.Id;}).Repeat=="monthly",
            "Closed occurrence history did not allow the resolved schedule change");
        Assert(resolvedLive.Reminders.FindAll(delegate(ReminderItem row){return row.ParentId==series.Id;}).Count==3,
            "Resolved schedule change lost occurrence history");
        Console.WriteLine("PASS: closed occurrence history survives schedule changes while unfinished occurrences conflict");
    }

    private static void CloudSyncPocketHubWire()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"cloud-sync-wire");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        var document=new ReminderDocument { HistoryStartedLocal="2026-12-01T00:00:00" };
        document.Reminders.Add(HistoryItem("pc-root","daily",new DateTime(2027,5,1,9,0,0)));
        SqliteReminderStore.Create(path,document);
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"before.sqlite")));
        client.Synchronize();
        // Exact shape emitted by PocketHub ReminderSyncCodec for a disabled series.
        string payload="{\"id\":\"phone-123\",\"title\":\"С телефона\",\"dueLocal\":\"2027-05-01T10:00:00\","+
            "\"repeat\":\"daily\",\"active\":false,\"repeatDay\":null,\"repeatMonth\":null,"+
            "\"hourInterval\":null,\"repeatWeekdays\":null,\"quietStartHour\":null,\"quietEndHour\":null}";
        var phone=new ReminderSyncEnvelope { Collection="reminders",RecordId="phone-123",
            DeviceId="android-device",Counter=1,SchemaVersion=1,Payload=payload };
        cloud.Put(phone);
        var applied=client.Synchronize();
        Assert(applied.Applied==1,"PocketHub wire record was not applied");
        long revision;
        var live=store.ReadSnapshot(out revision);
        Assert(revision>0,"Wire test snapshot revision missing");
        var row=live.Reminders.Find(delegate(ReminderItem item){ return item.Id=="phone-123"; });
        Assert(row!=null&&row.Title=="С телефона"&&row.ExplicitlyActive==false&&!row.Active&&
            row.SyncAnchorLocal=="2027-05-01T10:00:00","PocketHub wire payload lost intent or anchor");
        row=live.Reminders.Find(delegate(ReminderItem item){ return item.Id=="pc-root"; });
        row.Title="С ПК";
        store.Save(live);
        client.Synchronize();
        string uploaded=cloud.FindObjectForRecord("pc-root",true);
        Assert(uploaded!=null,"Windows edit was not uploaded in the shared format");
        var envelope=ReminderSyncEnvelope.Decode(uploaded,cloud.Read(uploaded));
        Assert(ReminderSyncPayload.DecodeSeries(envelope).Title=="С ПК",
            "Windows payload is not compatible with the PocketHub series schema");
        Console.WriteLine("PASS: PocketHub wire payload applies on Windows and the Windows payload round-trips");
    }

    private static void CloudDisconnectSafety()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"disconnect-safety");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        var doc=new ReminderDocument { HistoryStartedLocal="2026-12-01T00:00:00" };
        var item=HistoryItem("star","daily",new DateTime(2027,3,1,9,0,0));
        item.Favorite=true;
        doc.Reminders.Add(item);
        SqliteReminderStore.Create(path,doc);
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"before.sqlite")));
        string space=store.ReadSyncBinding();
        bool cleared=false;
        Assert(!store.DisconnectSync(space,delegate { cleared=true; })&&!cleared&&store.HasSyncBinding(),
            "Disconnected with pending edits");
        client.Synchronize();
        try { store.DisconnectSync(space,delegate { throw new IOException("test"); }); }
        catch(IOException) {}
        Assert(store.HasSyncBinding(),"Failed cleanup detached profile");
        Assert(store.DisconnectSync(space,delegate { cleared=true; })&&cleared&&!store.HasSyncBinding(),
            "Clean disconnect failed");
        long rev;
        Assert(store.ReadSnapshot(out rev).Reminders[0].Favorite&&cloud.ChangeCount()==1,"Disconnect deleted data");
        var nextCloud=new FakeSyncStore();
        var next=new ReminderSyncClient(store,nextCloud);
        var nextPreview=next.PrepareFirstSync(Path.Combine(folder,"next.sqlite"));
        Assert(nextPreview.RemoteAdditions==1,"New preview lost reminder");
        next.ConfirmFirstSync(nextPreview);
        next.Synchronize();
        var changed=store.ReadSnapshot(out rev);
        changed.Reminders[0].ExcludedSlots=new[]{item.DueLocal};
        store.Save(changed);
        nextCloud.Put(new ReminderSyncEnvelope { Collection="reminders",RecordId=item.Id,DeviceId="phone",
            Counter=100,SchemaVersion=1,Payload=null });
        Assert(next.Synchronize().ConflictCount==1&&store.ReadSyncConflicts().Count==1,
            "Expected an unresolved deletion before disconnect");
        Assert(store.DisconnectSync(store.ReadSyncBinding(),delegate { })&&store.ReadSyncConflicts().Count==0&&
            store.ReadSnapshot(out rev).Reminders[0].ExcludedSlots.Length==1,
            "Disconnect retained another account's conflict or discarded local data");
        Console.WriteLine("PASS: disconnect clears series conflict metadata and retains local data");
        Console.WriteLine("PASS: safe disconnect keeps local favorite and remote data, blocks pending uploads");
    }

    private static void DurableOccurrenceQueue()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"durable-actions");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"sender.sqlite"), peerPath=Path.Combine(folder,"receiver.sqlite");
        DateTime due=DateTime.Today.AddDays(2).AddHours(9);
        var once=HistoryItem("durable-once","once",due);
        once.ExplicitlyActive=true;
        var daily=HistoryItem("durable-daily","daily",due);
        var doc=new ReminderDocument { HistoryStartedLocal=ReminderStore.ToValue(due.Date) };
        doc.Reminders.Add(once);
        doc.Reminders.Add(daily);
        SqliteReminderStore.Create(path,doc);
        SqliteReminderStore.Create(peerPath,new ReminderDocument());
        var cloud=new FakeSyncStore();
        var sender=new SqliteReminderStore(path);
        var peer=new SqliteReminderStore(peerPath);
        var a=new ReminderSyncClient(sender,cloud);
        var b=new ReminderSyncClient(peer,cloud);
        a.ConfirmFirstSync(a.PrepareFirstSync(Path.Combine(folder,"a.sqlite")));
        Assert(a.Synchronize().Uploaded==2,"Initial durable series upload");
        b.ConfirmFirstSync(b.PrepareFirstSync(Path.Combine(folder,"b.sqlite")));
        b.Synchronize();
        long revision,after;
        var live=sender.ReadSnapshot(out revision);
        var row=live.Reminders.Find(x=>x.Id==once.Id);
        row.Snoozed=true; row.SyncAnchorLocal=row.OriginalDueLocal=once.DueLocal;
        row.DueLocal=ReminderStore.ToValue(due.AddMinutes(25).AddSeconds(42));
        using(var db=new ReminderSqlConnection(path,2))
            db.Exec("CREATE TRIGGER reject_slot BEFORE INSERT ON sync_outbox WHEN NEW.collection='reminder_occurrences' BEGIN SELECT RAISE(ABORT,'reject slot'); END;");
        bool rejected=false;
        try { sender.Save(live); } catch(IOException) { rejected=true; }
        Assert(rejected&&!sender.HasPendingChanges()&&sender.ReadSnapshot(out after).Reminders.Find(x=>x.Id==once.Id)
            .DueLocal==once.DueLocal&&revision==after,"Snooze survived rollback without its outbox row");
        using(var db=new ReminderSqlConnection(path,2)) db.Exec("DROP TRIGGER reject_slot;");
        sender.Save(live);
        var first=sender.ReadPendingChanges(10);
        string id=ReminderStore.OccurrenceId(once,due);
        Assert(first.Count==1&&first[0].RecordId==id&&ReminderSlotAction.Decode(first[0]).State=="snoozed"&&
            ReminderSlotAction.Decode(first[0]).Effective==ReminderStore.ToValue(due.AddMinutes(25))&&
            ReminderSlotAction.Decode(first[0]).ChangedLocal!=null,"Snooze was not durable before network I/O");
        cloud.FailList=true;
        for(int i=0;i<2;i++)
        {
            bool failed=false;
            try { a.Synchronize(); } catch(IOException) { failed=true; }
            Assert(failed&&cloud.ChangeCount()==2,"Unavailable inventory did not prevent upload");
            sender=new SqliteReminderStore(path);
            string warning; bool safe;
            live=sender.Load(out warning,out safe);
            a=new ReminderSyncClient(sender,cloud);
            Assert(safe&&sender.PendingChangeCount()==1&&sender.ReadPendingChanges(1)[0].SameEnvelope(first[0]),
                "Restart or read failure changed the original queued envelope");
        }
        cloud.FailList=false;
        Assert(b.Synchronize().Applied==0&&peer.ReadSnapshot(out after).Reminders.Find(x=>x.Id==once.Id)
            .DueLocal==once.DueLocal,"Receiver observed a private snooze");
        Assert(a.Synchronize().Uploaded==1&&b.Synchronize().Applied==1&&peer.ReadSnapshot(out after)
            .Reminders.Find(x=>x.Id==once.Id).DueLocal==ReminderStore.ToValue(due.AddMinutes(25)),
            "Snooze did not reach a second PC");
        row=live.Reminders.Find(x=>x.Id==once.Id);
        row.DueLocal=ReminderStore.ToValue(due.AddHours(1)); row.MovedByUser=true;
        sender.Save(live);
        row.Active=false; row.TaskSkipped=true; row.SkipReason="manual"; row.MovedByUser=false;
        sender.Save(live);
        row.Active=true; row.TaskSkipped=false; row.SkipReason=null; row.RestoredLocal=ReminderStore.ToValue(DateTime.Now);
        sender.Save(live);
        row.Active=false; row.TaskCompleted=true; row.RestoredLocal=null; row.CompletedLocal=ReminderStore.ToValue(DateTime.Now);
        sender.Save(live);
        var chain=sender.ReadPendingChanges(20);
        var expected=new[]{"moved","skipped","moved","completed"};
        Assert(chain.Count==expected.Length,"Subsequent offline actions were lost or duplicated");
        var parent=first[0];
        for(int i=0;i<chain.Count;i++)
        {
            var action=ReminderSlotAction.Decode(chain[i]);
            Assert(action.Id==id&&action.Original==once.DueLocal&&action.State==expected[i]&&
                action.BaseCounter==parent.Counter.ToString()&&action.BaseDevice==parent.DeviceId&&
                action.ChangedLocal!=null,"Broken occurrence origin at step "+i);
            parent=chain[i];
        }
        cloud.LoseReceipt=true;
        bool lost=false;
        try { a.Synchronize(); } catch(IOException) { lost=true; }
        Assert(lost&&cloud.ChangeCount()==4&&sender.PendingChangeCount()==4,"Lost write receipt discarded a link");
        cloud.LoseReceipt=false;
        // A conflicting older pending revision must be detected even though
        // sync_records points at the newer completed action.
        string name=chain[0].ObjectName();
        string exact=cloud.Read(name);
        int attempts=cloud.WriteAttempts;
        cloud.PutRaw(name,exact.Replace("moved","snoozed"));
        bool mismatch=false;
        try { a.Synchronize(); } catch(InvalidDataException) { mismatch=true; }
        Assert(mismatch&&cloud.WriteAttempts==attempts&&sender.PendingChangeCount()==4,
            "Mismatched intermediate receipt allowed publication or discarded pending work");
        cloud.PutRaw(name,exact);
        var pass=a.Synchronize();
        Assert(pass.Uploaded==3&&cloud.WriteAttempts==attempts+3&&pass.PendingCount==0&&pass.ConflictCount==0&&cloud.ChangeCount()==7,
            "Receipt recovery duplicated or rejected causal offline actions");
        var received=b.Synchronize();
        Assert(received.Applied==1&&received.ConflictCount==0&&b.Synchronize().Applied==0&&a.Synchronize().Uploaded==0&&
            ReminderStore.IsTaskCompleted(peer.ReadSnapshot(out after).Reminders.Find(x=>x.Id==once.Id)),
            "Second PC did not receive the final completion exactly once");

        // Simulate an edit committed after merge but before PUT selection.
        string slotId=ReminderStore.OccurrenceId(daily,due);
        var race=new ReminderSyncClient(sender,cloud,delegate(Func<SqliteReminderStore,object> operation) {
            object result=operation(sender);
            if(result is ReminderSyncApplyResult)
            {
                var changed=sender.ReadSnapshot(out revision);
                int index=changed.Reminders.FindIndex(x=>x.Id==daily.Id);
                changed.Reminders[index]=ReminderStore.AfterOccurrence(changed.Reminders[index],due);
                var detached=HistoryItem(slotId,"once",due.AddMinutes(10));
                detached.ParentId=daily.Id; detached.OriginalDueLocal=daily.DueLocal;
                detached.OccurrenceRepeat="daily"; detached.Snoozed=true;
                changed.Reminders.Add(detached);
                sender.Save(changed);
            }
            return result;
        });
        var deferred=race.Synchronize();
        Assert(deferred.Uploaded==0&&deferred.PendingCount==1&&cloud.ChangeCount()==7,
            "A mutation after merge bypassed the inventory check");
        var queued=sender.ReadPendingChanges(1)[0];
        ReminderDocument rolled; bool caughtUp;
        Assert(ReminderStore.PrepareHistoryRollover(sender.ReadSnapshot(out revision),due.AddDays(1),4096,
            out rolled,out caughtUp)&&caughtUp,"Rollover did not close the offline snooze");
        sender.Save(rolled);
        Assert(sender.PendingChangeCount()==1&&sender.ReadPendingChanges(1)[0].SameEnvelope(queued)&&
            sender.ReadSnapshot(out revision).Reminders.Find(x=>x.Id==slotId).SkipReason=="dayEnded",
            "Automatic accounting replaced the queued user action");
        Assert(a.Synchronize().Uploaded==1&&b.Synchronize().Applied==1&&a.Synchronize().Uploaded==0&&
            peer.ReadSnapshot(out after).Reminders.Find(x=>x.Id==slotId).DueLocal==ReminderStore.ToValue(due.AddMinutes(10))&&
            sender.ReadSnapshot(out revision).Reminders.Find(x=>x.Id==slotId).SkipReason=="dayEnded",
            "Rollover lost a postponed recurring occurrence or rewrote local history");
        Console.WriteLine("PASS: atomic offline actions, restart, causal retry, checked batch, rollover and a second Windows peer");
    }

    private static void DurableSeriesDecisions()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"queued-actions");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"sender.sqlite"), peerPath=Path.Combine(folder,"peer.sqlite");
        DateTime due=DateTime.Today.AddDays(4).AddHours(8);
        var first=HistoryItem("snoozed","once",due);
        var second=HistoryItem("deleted","once",due);
        var third=HistoryItem("decision","once",due);
        var doc=new ReminderDocument();
        foreach(var item in new[]{first,second,third}) { item.ExplicitlyActive=true; doc.Reminders.Add(item); }
        SqliteReminderStore.Create(path,doc);
        SqliteReminderStore.Create(peerPath,new ReminderDocument());
        var sender=new SqliteReminderStore(path);
        var receiver=new SqliteReminderStore(peerPath);
        var cloud=new FakeSyncStore();
        var a=new ReminderSyncClient(sender,cloud);
        var b=new ReminderSyncClient(receiver,cloud);
        a.ConfirmFirstSync(a.PrepareFirstSync(Path.Combine(folder,"a.sqlite")));
        a.Synchronize();
        b.ConfirmFirstSync(b.PrepareFirstSync(Path.Combine(folder,"b.sqlite")));
        b.Synchronize();
        long rev;
        var live=sender.ReadSnapshot(out rev);
        var row=live.Reminders.Find(x=>x.Id==first.Id);
        row.OriginalDueLocal=row.SyncAnchorLocal=row.DueLocal; row.Snoozed=true;
        row.DueLocal=ReminderStore.ToValue(due.AddMinutes(20));
        sender.Save(live);
        int index=live.Reminders.IndexOf(row);
        live.Reminders[index]=ReminderStore.WithReminderEnabled(row,false);
        sender.Save(live);
        live.Reminders[index].Favorite=true;
        live.Reminders[index].Title="New title";
        sender.Save(live);
        Assert(sender.PendingChangeCount()==3&&a.Synchronize().Uploaded==3&&b.Synchronize().ConflictCount==0,
            "An explicit change to an existing snoozed one-off did not enter the queue");
        var disabled=receiver.ReadSnapshot(out rev).Reminders.Find(x=>x.Id==first.Id);
        Assert(disabled.Favorite&&disabled.Title=="New title"&&!disabled.Active&&disabled.ExplicitlyActive==false&&
            disabled.DueLocal==row.DueLocal&&disabled.SyncAnchorLocal==first.DueLocal,
            "Snoozed one-off fields lost or reanchored");
        live.Reminders[index]=ReminderStore.WithReminderEnabled(live.Reminders[index],true);
        sender.Save(live);
        Assert(a.Synchronize().Uploaded==1&&b.Synchronize().Applied==1&&
            receiver.ReadSnapshot(out rev).Reminders.Find(x=>x.Id==first.Id).Active,
            "A disabled future snooze was treated as already delivered");

        live=sender.ReadSnapshot(out rev);
        var removed=live.Reminders.Find(x=>x.Id==second.Id);
        removed.OriginalDueLocal=removed.SyncAnchorLocal=removed.DueLocal;
        removed.Snoozed=true; removed.DueLocal=ReminderStore.ToValue(due.AddMinutes(40));
        sender.Save(live);
        live.Reminders.Remove(removed);
        sender.Save(live);
        Assert(sender.PendingChangeCount()==2,"Delete discarded the prior move before review");
        cloud.WriteStatus=503;
        bool failed=false;
        try { a.Synchronize(); } catch(IOException) { failed=true; }
        cloud.WriteStatus=0;
        Assert(failed&&sender.PendingChangeCount()==2,"Deletion failure erased the earlier occurrence");
        var deleted=a.Synchronize();
        Assert(deleted.Uploaded==1&&deleted.PendingCount==0&&
            cloud.FindObjectForRecord(ReminderStore.OccurrenceId(second,due),true)==null&&
            cloud.FindObjectForRecord(second.Id,false)!=null,"Confirmed future deletion left a stranded move");
        live=sender.ReadSnapshot(out rev);
        var completed=live.Reminders.Find(x=>x.Id==third.Id);
        completed.Active=false; completed.TaskCompleted=true;
        completed.CompletedLocal=ReminderStore.ToValue(DateTime.Now);
        sender.Save(live);
        cloud.Put(new ReminderSyncEnvelope {Collection="reminders",RecordId=third.Id,
            DeviceId="phone",Counter=200,SchemaVersion=1,Payload=null});
        var held=a.Synchronize();
        Assert(held.PendingCount==1&&held.Uploaded==0&&held.ConflictCount==1&&a.Synchronize().PendingCount==1,
            "Conflicting deletion lost or uploaded the pending action");
        var decision=a.ResolveSeriesConflict(third.Id,true,sender.ReadSyncConflicts()[0].RemoteObject);
        string restoredThirdId=ExpectedConflictRestoreId(third.Id);
        var kept=sender.ReadSnapshot(out rev).Reminders.Find(x=>x.Id==restoredThirdId);
        Assert(decision.Status=="resolved"&&decision.Pass.PendingCount==0&&decision.Pass.Uploaded>0&&kept!=null&&!kept.SyncLocalOnly&&
            ReminderStore.IsTaskCompleted(kept)&&kept.CompletedLocal==completed.CompletedLocal&&!kept.Active&&!kept.PendingAlert&&
            !sender.ReadSnapshot(out rev).Reminders.Exists(x=>x.Id==third.Id||x.ParentId==third.Id)&&
            CurrentJournalRecord(path,"reminders",third.Id).Payload==null&&cloud.FindObjectForRecord(restoredThirdId,true)!=null&&
            a.Synchronize().ConflictCount==0,"Explicit restored successor lost selected completion, stranded an action or rearmed old identity");
        Console.WriteLine("PASS: activation and favorite on snoozed one-offs, checked deletion and explicit synchronized completion restoration");
    }

    private static void UpgradePendingRollover()
    {
        foreach(string mode in new[]{"offline","published","received","foreign-space","competing","completed"})
        {
            string folder=Path.Combine(ConfigStore.DirectoryPath,"upgrade-rollover-"+mode);
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"live.sqlite");
            DateTime due=DateTime.Today.AddDays(3).AddHours(8);
            var once=HistoryItem("upgrade-once","once",due);
            once.ExplicitlyActive=true;
            var doc=new ReminderDocument { HistoryStartedLocal=ReminderStore.ToValue(due.Date) };
            doc.Reminders.Add(once);
            SqliteReminderStore.Create(path,doc);
            var store=new SqliteReminderStore(path);
            var cloud=new FakeSyncStore();
            var client=new ReminderSyncClient(store,cloud);
            client.ConfirmFirstSync(client.PrepareFirstSync(Path.Combine(folder,"backup.sqlite")));
            client.Synchronize();
            string id=ReminderStore.OccurrenceId(once,due);
            string dueLater=ReminderStore.ToValue(due.AddMinutes(30));
            string changed=ReminderStore.ToValue(due.AddMinutes(4));
            var remote=new ReminderSlotAction { Id=id,Series=once.Id,Original=once.DueLocal,
                State=mode=="completed"?"completed":"snoozed",Effective=ReminderStore.ToValue(due.AddHours(2)) };
            var foreign=new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId=id,DeviceId="phone",
                Counter=70,SchemaVersion=1,Payload=remote.Encode() };
            long revision;
            if(mode=="received")
            {
                cloud.Put(foreign);
                Assert(client.Synchronize().Applied==1,"Missing initial incoming snooze");
            }
            else
            {
                var live=store.ReadSnapshot(out revision);
                var row=live.Reminders[0];
                row.OriginalDueLocal=row.SyncAnchorLocal=once.DueLocal;
                row.Snoozed=true; row.DueLocal=dueLater;
                store.Save(live);
                if(mode=="published") Assert(client.Synchronize().Uploaded==1,"Missing initial snooze");
                else
                {
                    // The old writer saved the sealed local time change, but
                    // allocated no action revision until a successful listing.
                    using(var db=new ReminderSqlConnection(path,2))
                    {
                        db.Exec("BEGIN IMMEDIATE;");
                        var journal=new ReminderSqlSyncJournal(db);
                        journal.DeleteOutboxEntry("reminder_occurrences",id);
                        journal.DeleteRecord("reminder_occurrences",id);
                        // Inject a real legacy payload; the current writer must not create this data.
                        string capture=mode=="foreign-space"?Guid.NewGuid().ToString("D"):journal.BoundSpaceId();
                        string raw;
                        using(var read=db.Prepare("SELECT payload FROM reminders WHERE id=?1"))
                        {
                            read.Bind(1,once.Id); Assert(read.Next(),"Missing old one-off");
                            raw=System.Text.Encoding.UTF8.GetString(read.Blob(0));
                        }
                        Assert(!raw.Contains("timeChanges"),"The new writer retained an occurrence audit");
                        raw=raw.Substring(0,raw.Length-1)+",\"timeChanges\":[{\"kind\":\"snoozed\",\"fromLocal\":\""+
                            once.DueLocal+"\",\"toLocal\":\""+dueLater+"\",\"changedLocal\":\""+changed+
                            "\",\"captureSpace\":\""+capture+"\"}]}";
                        using(var write=db.Prepare("UPDATE reminders SET payload=?1 WHERE id=?2"))
                        {
                            write.Bind(1,System.Text.Encoding.UTF8.GetBytes(raw)); write.Bind(2,once.Id); write.Run();
                        }
                        db.Exec("COMMIT;");
                    }
                }
            }
            store=new SqliteReminderStore(path);
            client=new ReminderSyncClient(store,cloud);
            string warning; bool safe,caught;
            var loaded=store.Load(out warning,out safe);
            ReminderDocument rolled;
            Assert(safe&&!store.HasPendingChanges(),"Unexpected pre-upgrade outbox "+mode);
            Assert(ReminderStore.PrepareHistoryRollover(loaded,due.AddDays(1),4096,out rolled,out caught)&&caught,
                "Expected rollover "+mode);
            store.Save(rolled);
            bool recover=mode=="offline"||mode=="competing"||mode=="completed";
            var queue=store.ReadPendingChanges(10);
            Assert(queue.Count==(recover?1:0)&&rolled.Reminders[0].SkipReason=="dayEnded",
                "Inferred a foreign action or lost local intent "+mode);
            if(recover)
            {
                var action=ReminderSlotAction.Decode(queue[0]);
                Assert(action.State=="snoozed"&&action.Id==id&&action.Effective==dueLater&&action.ChangedLocal==changed&&
                    !action.HasOrigin,"Recovered old action fabricated an origin or lost its author time");
            }
            if(mode=="competing"||mode=="completed") cloud.Put(foreign);
            int writes=cloud.WriteAttempts;
            var pass=client.Synchronize();
            if(mode=="competing"||mode=="completed")
            {
                Assert(pass.ConflictCount==1&&pass.Uploaded==0&&pass.PendingCount==1&&
                    client.Synchronize().ConflictCount==1&&cloud.WriteAttempts==writes,
                    "Old snooze overwrote a competing device "+mode);
                var conflict=store.ReadSyncConflicts()[0];
                var decision=client.ResolveConflict(id,mode=="competing",conflict.RemoteObject);
                Assert(decision.Status=="resolved"&&decision.Pass.PendingCount==0,"Stuck rollover conflict "+mode);
                if(mode=="competing")
                {
                    var kept=ReminderSlotAction.Decode(CurrentJournalRecord(path,"reminder_occurrences",id));
                    Assert(kept.BaseCounter=="70"&&kept.BaseDevice=="phone"&&kept.Effective==dueLater,
                        "Explicit post-rollover decision lost its causal origin");
                }
                else
                {
                    var acceptedAction=CurrentJournalRecord(path,"reminder_occurrences",id);
                    var terminal=ReminderSlotAction.Decode(acceptedAction);
                    Assert(ReminderStore.IsTaskCompleted(store.ReadSnapshot(out revision).Reminders[0])&&
                        cloud.WriteAttempts==writes+1&&acceptedAction.Counter>foreign.Counter&&terminal.State=="completed"&&
                        terminal.BaseCounter==foreign.Counter.ToString()&&terminal.BaseDevice==foreign.DeviceId,
                        "Accepting the phone completion did not publish a single causal decision or lost its state");
                }
            }
            else Assert(pass.ConflictCount==0&&pass.PendingCount==0&&pass.Uploaded==(mode=="offline"?1:0)&&
                store.ReadSnapshot(out revision).Reminders[0].SkipReason=="dayEnded","Rollover changed history "+mode);
            var replay=client.Synchronize();
            Assert(replay.ConflictCount==0&&replay.Uploaded==0&&replay.Applied==0,"Rollover replay "+mode);
        }
        Console.WriteLine("PASS: sealed pre-upgrade local snooze, delivery from another device and explicit conflict decisions");
    }

    private static void CloudSyncCore()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"cloud-sync-core");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        long ignoredRevision;
        var due=new DateTime(2027,3,1,9,0,0);
        var daily=HistoryItem("pc-daily","daily",due);
        var once=HistoryItem("pc-once","once",due.AddHours(2));
        var document=new ReminderDocument { HistoryStartedLocal="2026-12-01T00:00:00" };
        document.Reminders.Add(daily); document.Reminders.Add(once);
        SqliteReminderStore.Create(path,document);
        var store=new SqliteReminderStore(path);
        var cloud=new FakeSyncStore();
        var client=new ReminderSyncClient(store,cloud);
        string backup=Path.Combine(folder,"before-first-sync.sqlite");
        var preview=client.PrepareFirstSync(backup);
        Assert(File.Exists(backup)&&preview.CanProceed&&preview.RemoteAdditions==2&&
            preview.LocalAdditions==0&&preview.RemoteDeletions==0,"First sync preview lost local additions");
        var merged=client.ConfirmFirstSync(preview);
        Assert(merged.Reminders.Count==2&&store.ReadSyncBinding()!=null&&
            cloud.Names().Contains(ReminderSyncSpace.ObjectName),"First sync did not bind the cloud space atomically");
        var uploaded=client.Synchronize();
        Assert(uploaded.Uploaded==2&&!store.HasPendingChanges()&&cloud.ChangeCount()==2,
            "Initial upload did not acknowledge both local reminders");
        string space=store.ReadSyncBinding();

        var live=store.ReadSnapshot(out ignoredRevision);
        var localDaily=live.Reminders.Find(delegate(ReminderItem row){ return row.Id==daily.Id; });
        localDaily.Title="Local edited title";
        store.Save(live);
        var pending=store.ReadPendingChanges(10);
        Assert(pending.Count==1&&pending[0].RecordId==daily.Id&&pending[0].Payload.Contains("Local edited title"),
            "Local edit did not enter the durable outbox");
        foreach(int status in new[]{401,403,503})
        {
            cloud.WriteStatus=status;
            bool rejected=false;
            try { client.Synchronize(); }
            catch(ReminderWebDavException ex) { rejected=ex.Status==status; }
            var retained=store.ReadPendingChanges(10);
            Assert(rejected&&cloud.ChangeCount()==2&&retained.Count==1&&retained[0].SameEnvelope(pending[0]),
                "Failed PUT lost the original outbox entry or created a duplicate");
        }
        cloud.WriteStatus=0;
        var recoveredWrite=client.Synchronize();
        Assert(recoveredWrite.Uploaded==1&&!store.HasPendingChanges()&&cloud.ChangeCount()==3,"Local edit was not uploaded");
        Assert(client.Synchronize().Uploaded==0&&cloud.ChangeCount()==3,"Recovered PUT was replayed");
        Console.WriteLine("PASS: WebDAV 401/403/503 retained the queue and recovery acknowledged one write");

        // Delivery never syncs. Completion is queued atomically as an occurrence,
        // but cannot be uploaded before a successful inventory and conflict check.
        live=store.ReadSnapshot(out ignoredRevision);
        int index=live.Reminders.FindIndex(delegate(ReminderItem row){ return row.Id==once.Id; });
        live.Reminders[index]=ReminderStore.AfterOccurrence(live.Reminders[index],due.AddHours(2));
        store.Save(live);
        Assert(!store.HasPendingChanges(),"One-off delivery became a synchronized change");
        live=store.ReadSnapshot(out ignoredRevision);
        index=live.Reminders.FindIndex(delegate(ReminderItem row){ return row.Id==once.Id; });
        live.Reminders[index].TaskCompleted=true; live.Reminders[index].CompletedLocal=ReminderStore.ToValue(due.AddHours(2));
        store.Save(live);
        var queuedCompletion=store.ReadPendingChanges(10);
        Assert(queuedCompletion.Count==1&&queuedCompletion[0].Collection=="reminder_occurrences"&&
            ReminderSlotAction.Decode(queuedCompletion[0]).State=="completed"&&cloud.ChangeCount()==3,
            "Completion was not queued locally or was sent before inventory validation");

        // A newer remote edit changes only the shared fields and preserves the
        // local delivery state of the same one-off reminder.
        var phoneOnce=HistoryItem(once.Id,"once",due.AddHours(2));
        phoneOnce.Title="Phone title";
        var remoteEdit=new ReminderSyncEnvelope { Collection="reminders",RecordId=once.Id,DeviceId="phone",
            Counter=50,SchemaVersion=1,Payload=ReminderSyncSeries.Project(phoneOnce).Encode() };
        cloud.Put(remoteEdit);
        var applied=client.Synchronize();
        Assert(applied.Applied==1,"Remote edit was not applied");
        live=store.ReadSnapshot(out ignoredRevision);
        var onceRow=live.Reminders.Find(delegate(ReminderItem row){ return row.Id==once.Id; });
        Assert(onceRow.Title=="Phone title"&&!onceRow.Active&&onceRow.OnceDeliveryConsumed==true&&onceRow.TaskCompleted==true,
            "Remote title edit replayed a delivered one-off reminder");

        // A higher counter alone cannot establish that the peer saw the rename.
        var remoteDelete=new ReminderSyncEnvelope { Collection="reminders",RecordId=daily.Id,DeviceId="phone",
            Counter=51,SchemaVersion=1,Payload=null };
        cloud.Put(remoteDelete);
        Assert(client.Synchronize().ConflictCount==1&&
            store.ReadSnapshot(out ignoredRevision).Reminders.Exists(row=>row.Id==daily.Id&&row.Title=="Local edited title"),
            "A higher-counter deletion silently discarded a published rename");
        var deletionConflict=store.ReadSyncConflicts()[0];
        Assert(client.ResolveSeriesConflict(daily.Id,false,deletionConflict.RemoteObject).Status=="resolved"&&
            client.Synchronize().ConflictCount==0,"Explicit deletion left a conflict on replay");
        live=store.ReadSnapshot(out ignoredRevision);
        Assert(live.Reminders.Find(delegate(ReminderItem row){ return row.Id==daily.Id; })==null,
            "Remote deletion did not remove the local reminder");

        // Missing acknowledged history must block the exchange before mutation.
        string missing=cloud.FindObjectForRecord(daily.Id,false);
        Assert(missing!=null,"Acknowledged tombstone was not found");
        string removed=cloud.Remove(missing);
        bool refused=false;
        try { client.Synchronize(); } catch(IOException) { refused=true; }
        Assert(refused,"Incomplete cloud history was accepted");
        cloud.PutRaw(missing,removed);

        // Invalid action IDs must not be treated
        // as corruption or silently applied to a different local model.
        var occurrence=new ReminderSyncEnvelope { Collection="reminder_occurrences",RecordId="occ-test",DeviceId="phone",
            Counter=60,SchemaVersion=1,Payload="{\"id\":\"occ-test\",\"seriesId\":\"pc-daily\",\"originalSlot\":\"2027-03-01T09:00:00\",\"state\":\"skipped\",\"effectiveLocal\":null}" };
        cloud.Put(occurrence);
        var skipped=client.Synchronize();
        Assert(skipped.SkippedOccurrences==1,"Occurrence action was not reported as unsupported");

        // A different space marker must not silently receive local history.
        string marker=cloud.Read(ReminderSyncSpace.ObjectName);
        cloud.PutRaw(ReminderSyncSpace.ObjectName,
            new ReminderSyncSpace { SpaceId=Guid.NewGuid().ToString("D") }.Encode());
        refused=false;
        try { client.Synchronize(); } catch(IOException) { refused=true; }
        Assert(refused,"A different cloud space was accepted");
        cloud.PutRaw(ReminderSyncSpace.ObjectName,marker);
        Assert(store.ReadSyncBinding()==space,"Cloud space binding changed after a rejected request");

        string secret=ReminderSyncSecret.Protect("app-password");
        Assert(secret!="app-password"&&ReminderSyncSecret.Unprotect(secret)=="app-password",
            "DPAPI round trip failed");
        Assert(ignoredRevision>0,"Snapshot revision missing");
        Console.WriteLine("PASS: cloud sync preview, verified backup, journal, merge, deletion, stale history and space binding");
    }

    private sealed class FakeSyncStore : IReminderSyncObjectStore
    {
        private readonly Dictionary<string,string> files=new Dictionary<string,string>(StringComparer.Ordinal);
        public IList<string> Names()
        {
            var result=new List<string>(files.Keys); result.Sort(StringComparer.Ordinal); return result;
        }
        public IList<string> ListNames() { if(FailList) throw new IOException("Offline"); return Names(); }
        public bool FailList;        public string Read(string name)
        {
            string value;
            if(!files.TryGetValue(name,out value)) throw new IOException("Missing fake object.");
            return value;
        }
        public void CreateIfAbsent(string name,string content)
        {
            WriteAttempts++;
            if(WriteStatus!=0) throw new ReminderWebDavException(WriteStatus);
            string existing;
            if(files.TryGetValue(name,out existing))
            {
                if(existing!=content) throw new InvalidDataException("Conflicting fake object.");
                return;
            }
            files[name]=content;
            if(LoseReceipt) throw new IOException("Receipt lost");
        }
        public int WriteStatus,WriteAttempts;
        public bool LoseReceipt;
        public void Put(ReminderSyncEnvelope envelope) { files[envelope.ObjectName()]=envelope.Encode(); }
        public void PutRaw(string name,string content) { files[name]=content; }
        public string Remove(string name)
        {
            string value=files[name]; files.Remove(name); return value;
        }
        public int ChangeCount()
        {
            int count=0; foreach(string name in files.Keys) if(ReminderSyncWire.IsChangeName(name)) count++;
            return count;
        }
        public string FindObjectForRecord(string id,bool live)
        {
            string best=null; long bestCounter=-1;
            foreach(var pair in files)
            {
                if(!ReminderSyncWire.IsChangeName(pair.Key)) continue;
                var envelope=ReminderSyncEnvelope.Decode(pair.Key,pair.Value);
                if(envelope.RecordId==id&&((envelope.Payload==null)!=live)&&envelope.Counter>bestCounter)
                {
                    best=pair.Key; bestCounter=envelope.Counter;
                }
            }
            return best;
        }
    }

    private static void PocketHubSeriesWirePayload()
    {
        var e=new ReminderSyncEnvelope { Collection="reminders",RecordId="phone-123",DeviceId="abc",
            Counter=8,SchemaVersion=1,
            Payload="{\"id\":\"phone-123\",\"title\":\"Напоминание\",\"dueLocal\":\"2027-02-28T09:00:00\",\"repeat\":\"monthly\",\"active\":false,\"repeatDay\":31,\"repeatMonth\":null,\"hourInterval\":null,\"repeatWeekdays\":null,\"quietStartHour\":null,\"quietEndHour\":null}" };
        var decoded=ReminderSyncPayload.DecodeSeries(e);
        Assert(decoded.Title=="Напоминание"&&decoded.RepeatDay==31&&!decoded.Active,
            "PocketHub monthly payload lost title, calendar anchor or disabled state");
        var row=decoded.ToLocalCandidate();
        Assert(row.RepeatDay==31&&row.ExplicitlyActive==false&&row.SyncAnchorLocal==decoded.DueLocal,
            "PocketHub payload did not become a compatible Windows candidate");
        string roundtrip=ReminderSyncSeries.Project(row).Encode();
        string original=e.Payload; e.Payload=roundtrip;
        Assert(ReminderSyncPayload.DecodeSeries(e).Encode()==roundtrip,
            "Windows encoded payload could not round-trip");
        foreach(string invalid in new[]{
            original.Replace("phone-123","other-id"),
            original.Replace("false","\"false\""),
            original.Replace("31","31.0"),
            original.Replace("31","32"),
            original.Replace(",\"repeatMonth\":null",""),
            original.Replace("\"active\":false","\"active\":false,\"active\":true"),
            original.Replace("\"active\":false","\"active\":false,\"unknown\":true")
        })
        {
            e.Payload=invalid; bool refused=false;
            try { ReminderSyncPayload.DecodeSeries(e); }
            catch(InvalidDataException) { refused=true; }
            catch(System.Xml.XmlException) { refused=true; }
            Assert(refused,"Invalid PocketHub payload became a Windows candidate.");
        }
        var weekdays=new ReminderSyncSeries { Id="weekday-remote",Title="Weekdays",
            DueLocal="2027-02-28T09:00:00",Repeat="custom_weekdays",RepeatWeekdays=1,Active=true };
        var weekdayCandidate=weekdays.ToLocalCandidate();
        Assert(weekdayCandidate.DueLocal=="2027-03-01T09:00:00"&&
            weekdayCandidate.SyncAnchorLocal==weekdays.DueLocal&&
            ReminderSyncSeries.Project(weekdayCandidate).Encode()==weekdays.Encode(),
            "Weekday lower bound was changed instead of advancing only the local cursor.");
        Console.WriteLine("PASS: PocketHub series payload decoding and fail-closed field validation");
    }

    private static void SqliteSyncJournalTransactions()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"sqlite-sync-journal");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        var doc=new ReminderDocument();
        var row=HistoryItem("journal-local","daily",new DateTime(2027,2,28,9,0,0));
        doc.Reminders.Add(row);
        SqliteReminderStore.Create(path,doc);
        var store=new SqliteReminderStore(path);
        string payload=ReminderSyncSeries.Project(row).Encode();
        ReminderSyncEnvelope local;
        using(var db=new ReminderSqlConnection(path,2))
        {
            bool blocked=false;
            try { new ReminderSqlSyncJournal(db); } catch(InvalidOperationException) { blocked=true; }
            Assert(blocked,"Sync journal permitted writes outside transaction");
            db.Exec("BEGIN IMMEDIATE;");
            var journal=new ReminderSqlSyncJournal(db);
            journal.RecordLocal("reminders",row.Id,payload);
            db.Exec("UPDATE metadata SET revision=2; ROLLBACK;");
            Assert(store.ReadRevision()==1,"Rolled-back domain mutation leaked");
            db.Exec("BEGIN IMMEDIATE;");
            journal=new ReminderSqlSyncJournal(db);
            Assert(journal.Pending(10).Count==0&&journal.Current("reminders",row.Id)==null,
                "Rolled-back journal leaked");
            local=journal.RecordLocal("reminders",row.Id,payload);
            db.Exec("UPDATE metadata SET revision=2; COMMIT;");
            Assert(local.Counter==1,"Failed operation consumed durable clock revision");
        }
        Assert(store.ReadRevision()==2,"Committed domain change missing");
        var remote=new ReminderSyncEnvelope { Collection="reminders",RecordId=row.Id,DeviceId="remote",
            Counter=10,SchemaVersion=1,Payload=null };
        using(var db=new ReminderSqlConnection(path,2))
        {
            db.Exec("BEGIN IMMEDIATE;");
            var journal=new ReminderSqlSyncJournal(db);
            Assert(journal.Pending(10).Count==1&&local.SameEnvelope(journal.Pending(10)[0]),
                "Outbox did not survive restart");
            bool failed=false;
            try { journal.ApplyRemote(remote,delegate { db.Exec("UPDATE metadata SET revision=3"); throw new IOException("Synthetic failure"); }); }
            catch(IOException) { failed=true; db.Exec("ROLLBACK;"); }
            Assert(failed&&store.ReadRevision()==2,"Failed remote operation changed domain revision");
            db.Exec("BEGIN IMMEDIATE;");
            journal=new ReminderSqlSyncJournal(db);
            Assert(local.SameEnvelope(journal.Current("reminders",row.Id)),"Failed remote change leaked");
            Assert(journal.ApplyRemote(remote,delegate { db.Exec("UPDATE metadata SET revision=3"); }),
                "New remote revision was not applied");
            Assert(!journal.ApplyRemote(remote,delegate { throw new Exception("Replayed domain mutation"); }),
                "Identical remote replay was not idempotent");
            Assert(journal.Pending(10).Count==1,"Remote change echoed into local outbox");
            journal.Acknowledge(local);
            Assert(journal.Pending(10).Count==0,"Confirmed local outbox item not removed");
            var newer=journal.RecordLocal("reminders",row.Id,payload);
            Assert(newer.DeviceId==local.DeviceId&&newer.Counter==11,"Clock did not observe remote revision");
            db.Exec("COMMIT;");
        }
        Assert(store.ReadRevision()==3,"Successful remote domain change missing");
        Console.WriteLine("PASS: transactional SQLite sync journal, rollback, outbox durability and idempotent replay");
    }

    private static void ImmutableSyncEnvelope()
    {
        // Known SHA-256("abc") fixture, independent of the Windows encoder.
        string expected="ph1-ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad-42.json";
        var change=new ReminderSyncEnvelope { Collection="reminders", RecordId="r-123", DeviceId="abc",
            Counter=42, SchemaVersion=1, Payload="{\"title\":\"Проверка / \\\"строка\\\"\",\"active\":true}" };
        Assert(change.ObjectName()==expected,"Immutable object name differed from PocketHub protocol");
        Assert(change.SameEnvelope(ReminderSyncEnvelope.Decode(expected,change.Encode())),
            "Wire envelope changed exact payload or identity during round-trip");
        // Phone encoding uses another field order. Preserve the payload as a
        // string, do not reserialize it as an object or normalize its spaces.
        string fromPhone="{\"collection\":\"reminders\",\"recordId\":\"r-123\",\"deviceId\":\"abc\",\"counter\":42,\"schemaVersion\":1,\"payload\":null}";
        var deletion=ReminderSyncEnvelope.Decode(expected,fromPhone);
        Assert(deletion.Payload==null&&deletion.Counter==42,"Remote tombstone could not be decoded");
        Assert(deletion.SameEnvelope(ReminderSyncEnvelope.Decode(expected,deletion.Encode())),
            "Tombstone changed during round-trip");
        Assert(!change.SameEnvelope(deletion),"Different payloads at one immutable revision were accepted as equal");
        var extendedDeletion=ReminderSyncEnvelope.Decode(expected,fromPhone.Replace("\"schemaVersion\":1","\"schemaVersion\":2"));
        Assert(extendedDeletion.SchemaVersion==2&&extendedDeletion.Payload==null&&
            extendedDeletion.SameEnvelope(ReminderSyncEnvelope.Decode(expected,extendedDeletion.Encode())),
            "Schema2 tombstone could not round-trip in v3 transport");
        foreach(string bad in new[]{
            fromPhone.Replace("42","\"42\""),
            fromPhone.Replace("42","42.0"),
            fromPhone.Replace("\"schemaVersion\":1","\"schemaVersion\":3"),
            fromPhone.Replace(",\"payload\":null",""),
            fromPhone.Replace("\"counter\":42","\"counter\":42,\"counter\":42")
        })
        {
            bool refused=false;
            try { ReminderSyncEnvelope.Decode(expected,bad); }
            catch(InvalidDataException) { refused=true; }
            catch(System.Xml.XmlException) { refused=true; }
            Assert(refused,"Invalid immutable envelope was accepted: "+bad);
        }
        bool wrongName=false;
        try { ReminderSyncEnvelope.Decode(expected.Replace("-42.json","-43.json"),fromPhone); }
        catch(InvalidDataException) { wrongName=true; }
        Assert(wrongName,"Object name mismatch accepted");
        Console.WriteLine("PASS: PocketHub immutable envelope naming, exact payload, tombstone and strict validation");
    }

    private static void SqliteFirstSyncSeriesPreview()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"sqlite-series-preview");
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"live.sqlite");
        var due=new DateTime(2027,2,28,9,0,0);
        var pc=HistoryItem("pc-only","daily",due);
        var shared=HistoryItem("shared","monthly",due); shared.RepeatDay=31;
        var history=HistoryItem("local-history","once",due.AddDays(-1));
        history.Active=false; history.TaskCompleted=true;
        var doc=new ReminderDocument();
        doc.Reminders.Add(pc); doc.Reminders.Add(shared); doc.Reminders.Add(history);
        SqliteReminderStore.Create(path,doc);
        var store=new SqliteReminderStore(path);
        var phone=new ReminderSyncSeries { Id="phone-only", Title=pc.Title, DueLocal=pc.DueLocal,
            Repeat="once", Active=false };
        var candidate=phone.ToLocalCandidate();
        Assert(candidate.ExplicitlyActive==false&&!ReminderStore.IsTaskClosed(candidate)&&
            !candidate.Active&&candidate.OnceDeliveryConsumed==false,"Remote disabled one-off became completed or enabled");
        var same=ReminderSyncSeries.Project(shared);
        var clean=ReminderFirstSyncSeriesPreview.Prepare(store,Path.Combine(folder,"clean.sqlite"),
            new[]{phone,same},new string[0],0);
        Assert(clean.CanProceed&&clean.UploadIds.Count==1&&clean.UploadIds[0]==pc.Id&&
            clean.DownloadIds.Count==1&&clean.DownloadIds[0]==phone.Id&&clean.MatchingIds.Count==1&&
            clean.RetainedLocalRows==1&&clean.Revision==1&&File.Exists(clean.BackupPath),
            "Nonempty profiles did not produce an additive preview");
        same.Title="Changed elsewhere";
        var conflict=ReminderFirstSyncSeriesPreview.Prepare(store,Path.Combine(folder,"conflict.sqlite"),
            new[]{phone,same},new[]{pc.Id},1);
        Assert(!conflict.CanProceed&&conflict.Conflicts.Count==3&&conflict.UploadIds.Count==0,
            "Same-ID changes, deletion or unmapped occurrence did not block merge");
        var invalid=new ReminderSyncSeries { Id="bad", Title="Bad", DueLocal=pc.DueLocal,
            Repeat="hourly", Active=true, HourInterval=24, QuietStartHour=8, QuietEndHour=10 };
        var blocked=ReminderFirstSyncSeriesPreview.Prepare(store,Path.Combine(folder,"invalid.sqlite"),
            new[]{invalid},new[]{history.Id},0);
        Assert(!blocked.CanProceed&&blocked.Conflicts.Count==2&&blocked.DownloadIds.Count==0,
            "Invalid schedule or local history deletion did not block merge");
        long revision;
        var unchanged=store.ReadSnapshot(out revision);
        Assert(revision==1&&unchanged.Reminders.Count==3&&unchanged.Reminders[0].SameState(pc)&&
            unchanged.Reminders[1].SameState(shared)&&unchanged.Reminders[2].SameState(history),
            "Read-only preview changed the live database");
        Console.WriteLine("PASS: first-sync additive series preview, conflicting records, tombstones and retained history");
    }

    private static void SqliteStartupSelection()
    {
        string directory=Path.Combine(ConfigStore.DirectoryPath,"sqlite-startup-selection");
        Directory.CreateDirectory(directory);
        var document=new ReminderDocument();
        document.Reminders.Add(HistoryItem("startup-selection","once",DateTime.Now.AddDays(1)));
        string legacy=Path.Combine(directory,"reminders.json");
        new JsonReminderStore(legacy).Save(document);
        string original=File.ReadAllText(legacy);
        Action unavailable=delegate { throw new DllNotFoundException("Test native library unavailable"); };
        var fallback=SqliteProfileReminderStore.ForStartup(directory,unavailable);
        Assert(fallback is JsonReminderStore,"Unavailable SQLite should retain legacy-only profile");
        Assert(!File.Exists(Path.Combine(directory,"reminders.sqlite.active"))&&File.ReadAllText(legacy)==original,
            "Fallback mutated profile");
        var backend=SqliteProfileReminderStore.ForStartup(directory);
        Assert(backend is SqliteProfileReminderStore,"System SQLite was not selected");
        string warning; bool safe;
        var loaded=backend.Load(out warning,out safe);
        Assert(safe&&loaded.Reminders.Count==1&&loaded.Reminders[0].SameState(document.Reminders[0]),"Startup migration failed");
        Assert(SqliteProfileReminderStore.ForStartup(directory,unavailable) is SqliteProfileReminderStore,
            "Activated database must not fall back to JSON");
        File.Delete(Path.Combine(directory,"reminders.sqlite.active"));
        Assert(SqliteProfileReminderStore.ForStartup(directory,unavailable) is SqliteProfileReminderStore,
            "Unmarked database must not fall back to JSON");
        Assert(File.ReadAllText(legacy)==original,"Startup selection changed JSON");
        Console.WriteLine("PASS: startup selects native SQLite; unavailable native library fallback only before activation");
    }

    private static void SqliteHistoryUi()
    {
        string directory=Path.Combine(ConfigStore.DirectoryPath,"sqlite-history-ui");
        Directory.CreateDirectory(directory);
        DateTime today=DateTime.Now.Date, from=today.AddDays(-220);
        var document=new ReminderDocument {HistoryStartedLocal=ReminderStore.ToValue(from)};
        for(int i=0;i<10000;i++)
        {
            var row=HistoryItem("ui-history-"+i,"once",from.AddMinutes(30L*i));
            row.Active=false; row.TaskCompleted=i%2==0; row.TaskSkipped=i%2!=0;
            row.CompletedLocal=row.TaskSkipped?null:ReminderStore.ToValue(from.AddMinutes(30L*i+1));
            row.SkipReason=row.TaskSkipped?"manual":null;
            row.ParentId="ui-series-"+(i%25); row.OccurrenceRepeat="daily";
            document.Reminders.Add(row);
        }
        string json=Path.Combine(directory,"reminders.json");
        new JsonReminderStore(json).Save(document);
        byte[] legacy=File.ReadAllBytes(json);
        IReminderStore previous=ReminderStore.SelectBackend(SqliteProfileReminderStore.ForStartup(directory));
        MainWindow window=null;
        try
        {
            Assert(ReminderStore.SupportsFirstMerge,"Active profile lacks SQLite support");
            window=Open();
            MethodInfo reconcile=typeof(MainWindow).GetMethod("ReconcileReminderHistory",Private);
            Assert((bool)reconcile.Invoke(window,new object[]{today.AddHours(12)}),"Active profile reconciliation");
            MethodInfo handler=typeof(MainWindow).GetMethod("CreatePluginHistoryResult",Private);
            var request=new PluginHistoryQuery {Sequence=1,From=from.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),
                Until=today.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)};
            Func<PluginHistoryResult> query=delegate {return (PluginHistoryResult)handler.Invoke(window,new object[]{request,today.AddHours(12)});};
            var first=query();
            Assert(first.Sequence==request.Sequence&&first.Status=="unavailable"&&first.Rows==null&&
                first.Series==null&&first.Days==null,"Legacy plugin obtained archived data");
            var capture=typeof(MainWindow).GetMethod("CreatePluginReminderSnapshot",Private);
            var snapshot=(PluginReminderSnapshot)capture.Invoke(window,new object[]{today.AddHours(12)});
            Assert(snapshot.Available&&snapshot.Rows.Length==0,"Plugin snapshot exposed legacy records");
            string warning; bool safe;
            var persisted=ReminderStore.ReadPersisted(out warning,out safe);
            Assert(safe&&persisted.Reminders.Count==document.Reminders.Count&&
                persisted.Reminders[0].SameState(document.Reminders[0]),"Legacy query altered SQLite");
            Assert(Convert.ToBase64String(legacy)==Convert.ToBase64String(File.ReadAllBytes(json)),"Active profile changed legacy JSON");
            Console.WriteLine("PASS: active SQLite profile rejects history IPC and preserves migration source");
        }
        finally
        {
            if(window!=null)window.Close();
            ReminderStore.SelectBackend(previous);
        }
    }

    private static void IsolatedDataDirectoryArguments()
    {
        string folder=Path.Combine(ConfigStore.DirectoryPath,"isolated-profile");
        Directory.CreateDirectory(folder);
        string[] withSpace = { "AppShelf.exe", "--data-dir", folder };
        Assert(AppProfile.ReadDataDirectory(withSpace)==folder,"Separate --data-dir value not parsed");
        Assert(AppProfile.RemoveDataDirectoryArgument(withSpace).Length==1,"--data-dir was not removed from arguments");
        string[] inline = { "AppShelf.exe", "--data-dir=" + folder, "--tray" };
        Assert(AppProfile.ReadDataDirectory(inline)==folder,"Inline --data-dir value not parsed");
        string[] stripped=AppProfile.RemoveDataDirectoryArgument(inline);
        Assert(stripped.Length==2&&stripped[1]=="--tray","Inline --data-dir removal damaged remaining arguments");
        string defaultMutex=AppProfile.MutexName("S-1-5-21-test");
        AppProfile.Configure(folder);
        string customMutex=AppProfile.MutexName("S-1-5-21-test");
        Assert(AppProfile.IsCustomDataDirectory&&customMutex!=defaultMutex&&customMutex.Contains("Test"),
            "Custom profile mutex is not independent from the main profile");
        string normalizedData=AppProfile.DataDirectory;
        string customHash=AppProfile.ProfileHash;
        AppProfile.Configure(folder+Path.DirectorySeparatorChar);
        Assert(AppProfile.ProfileHash==customHash&&
            AppProfile.MutexName("S-1-5-21-test")==customMutex&&AppProfile.DataDirectory==normalizedData,
            "Trailing separator changed the profile identity");
        string junctionTarget=Path.Combine(ConfigStore.DirectoryPath,"isolated-junction-target");
        string junction=Path.Combine(ConfigStore.DirectoryPath,"isolated-junction");
        Directory.CreateDirectory(junctionTarget);
        try
        {
            CreateJunction(junction,junctionTarget);
            bool junctionRejected=false;
            try { AppProfile.Configure(junction); }
            catch(ArgumentException) { junctionRejected=true; }
            Assert(junctionRejected,"A junction data directory was accepted as a separate profile");
            Directory.CreateDirectory(Path.Combine(junctionTarget,"profile"));
            junctionRejected=false;
            try { AppProfile.Configure(Path.Combine(junction,"profile")); }
            catch(ArgumentException) { junctionRejected=true; }
            Assert(junctionRejected,"A data directory below a junction was accepted as a separate profile");
        }
        finally
        {
            if(Directory.Exists(junction)) Directory.Delete(junction);
            if(Directory.Exists(junctionTarget)) Directory.Delete(junctionTarget,true);
        }
        AppProfile.Configure(folder);
        Assert(!AppProfile.IsInsideDataDirectory(Path.Combine(Path.GetTempPath(),"outside")),
            "Outside path was treated as part of the test profile");
        Assert(AppProfile.IsInsideDataDirectory(Path.Combine(folder,"Backups")),
            "Profile backup path was not recognized as isolated");
        string defaultFolder=ConfigStore.DirectoryPath;
        ConfigStore.UseDataDirectory(folder);
        Assert(ConfigStore.IsCustomDataDirectory&&
            ConfigStore.FilePath==Path.Combine(folder,"apps.json")&&
            ConfigStore.LogPath==Path.Combine(folder,"error.log")&&
            ConfigStore.ShortcutsDirectory==Path.Combine(folder,"Shortcuts"),
            "ConfigStore paths did not follow the isolated data directory");
        string isolatedBackups=Path.Combine(folder,"Backups");
        Assert(BackupAutomation.ValidateRoot(isolatedBackups)==isolatedBackups,
            "Isolated profile backup root was rejected");
        bool rejected=false;
        try { BackupAutomation.ValidateRoot(Path.Combine(Path.GetTempPath(),"outside-backups")); }
        catch(InvalidOperationException) { rejected=true; }
        Assert(rejected,"External backup root was accepted by the test profile");
        Assert(!AppUpdate.CanSelfUpdate,"Self-update was allowed in the test profile");
        Assert(!WindowsStartup.Read().Enabled,"Windows autostart was exposed in the test profile");
        ConfigStore.UseDataDirectory(defaultFolder);
        AppProfile.Configure(ConfigStore.DefaultDataDirectory);
        Assert(!AppProfile.IsCustomDataDirectory&&AppProfile.MutexName("S-1-5-21-test")==defaultMutex,
            "Default profile behavior changed after restoring the default root");
        Console.WriteLine("PASS: isolated --data-dir parsing, profile hash and mutex separation");
    }

    public static void Run()
    {
        Assert(ConfigStore.DirectoryPath == Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"),
            "Data isolation failed");
        // These scenarios simulate an actual process stop, not the title-bar X.
        ConfigStore.Save(new AppConfig { ShowWeather = false, ShowNetwork = false,
            ShowPomodoro = false, MinimizeToTray = false });
        foreach (string mode in new string[] { "once", "daily", "weekly" })
        {
            Scenario(false, mode);
            Scenario(true, mode);
        }
        Scenario(true, "once", "daily", "weekly");
        RestartBeforeRecovery();
        SameDayLateStartBoundary();
        HiddenStartupAfterDueShowsAlert();
        ReopenUnacknowledgedAlertAfterShutdown();
        TaskCompletion();
        FutureTaskActions();
        ReminderSnapshot();
        PluginWrites();
        PluginSchedules();
        FutureSlotExclusions();
        ProjectedPluginActions();
        SkipTasks();
        ProjectedDeliveryAndRestart();
        ProjectedSnapshotLoad();
        MovedSkipHistory();
        MovedSkipWriteback();
        HistoryRollover();
        IntegratedHistoryRollover();
        UpgradePendingRollover();
        StorageScale();
        SqliteStorage();
        SqliteProfileTransition();
        SqliteBackupAndRollback();
        SqliteFirstSyncPreparation();
        SqliteFirstSyncSeriesPreview();
        ImmutableSyncEnvelope();
        SqliteSyncJournalTransactions();
        PocketHubSeriesWirePayload();
        SqliteConfirmedInitialSeriesMerge();
        CloudSyncLocalOnlyRows();
        CloudSyncConflictIsolation();
        CloudSyncOccurrenceHistory();
        ReminderConflictButtonAfterSync();
        CloudFirstPhoneCompletion();
        CloudSlotMigration();
        CloudConflictResolution();
        OccurrenceWireCompatibility();
        CloudReviewRegressions();
        CloudActionCausality();
        CloudActionCausalityBenchmark();
        CloudSeriesConflicts();
        ProtectedOneOffConflicts();
        CloudScheduleWithPendingTitle();
        CloudSyncHealthState();
        CloudExchangeDiagnostics();
        CloudHistoryCache();
        CloudDisconnectSafety();
        CloudSyncFieldClocks();
        UpgradeDeleteOutbox();
        RestoreDeliveryCheck();
        CloudSyncDeleteWins();
        CloudSyncPocketHubWire();
        DurableOccurrenceQueue();
        DurableSeriesDecisions();
        CloudSyncCore();
        ExplicitReminderEnableIntent();
        CommonSyncScheduleProjection();
        SqliteHistoryUi();
        SqliteStartupSelection();
        IsolatedDataDirectoryArguments();
    }
}
'@
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateInMemory = $true
    $options.TreatWarningsAsErrors = $true
    $framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($reference in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll',
        'System.Drawing.dll','System.IO.Compression.dll','System.Xml.dll','System.Xaml.dll','WPF\WindowsBase.dll',
        'WPF\PresentationCore.dll','WPF\PresentationFramework.dll')) {
        [void]$options.ReferencedAssemblies.Add((Join-Path $framework $reference))
    }
    $result = $provider.CompileAssemblyFromSource($options, [string[]]$sources)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    $result.CompiledAssembly.GetType('DueReminderTests').GetMethod('Run').Invoke($null, @())
    Write-Output "PASS: all due reminder tests. Isolated data retained at $testRoot"
}
finally {
    $provider.Dispose()
    $env:APPSHELF_TEST_DATA = $previousRoot
}
