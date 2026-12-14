// SPDX-License-Identifier: GPL-3.0-only
// Runs the shipped AppShelf.exe, without rewriting the launcher's sources or dialog handlers.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AppShelf;

public static class WorkoutJournalProbe
{
    private static readonly Assembly Host = typeof(MainWindow).Assembly;
    private static readonly BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    // Backups must be under the profile but never under the program directory.
    private static readonly string Folder = Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "..", "profile-" + Guid.NewGuid().ToString("N")));
    private static readonly string FilePath = Path.Combine(Folder, "WorkoutJournal", "journal.json");
    private static bool ru;
    private static int passed;
    private static volatile string phase = "profile setup";
    private static volatile string markupError;
    private static void Trace(string message)
    {
        phase = message;
        Console.WriteLine("WORKOUT: " + message);
        Console.Out.Flush();
    }
    private static string T(string russian, string english) { return ru ? russian : english; }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL " + label);
        phase = label;
        Console.WriteLine("PASS " + label);
        Console.Out.Flush();
        passed++;
    }

    private static AppConfig Read()
    {
        string warning;
        bool canSave;
        AppConfig config = ConfigStore.Load(out warning, out canSave);
        if (!canSave || warning != null) throw new Exception("Unsafe temporary configuration: " + warning);
        return config;
    }

    private static void Drain()
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
    }

    private static IEnumerable<TElement> Logical<TElement>(DependencyObject root) where TElement : DependencyObject
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            DependencyObject obj = child as DependencyObject;
            if (obj == null) continue;
            if (obj is TElement) yield return (TElement)obj;
            foreach (TElement nested in Logical<TElement>(obj)) yield return nested;
        }
    }

    private static IEnumerable<TElement> Visual<TElement>(DependencyObject root) where TElement : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is TElement) yield return (TElement)child;
            foreach (TElement nested in Visual<TElement>(child)) yield return nested;
        }
    }

    private static void Click(Button b)
    {
        if (!b.IsEnabled || !b.IsVisible) throw new InvalidOperationException("Button unavailable: " + b.Content);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, b));
    }

    private static void Click(Window window, string name)
    {
        Trace("click " + name);
        Click((Button)window.FindName(name));
        Drain();
        window.UpdateLayout();
    }

    private static void MenuClick(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
    }

    private static Button Caption(Window window, string caption)
    {
        return Logical<Button>(window).First(b => Convert.ToString(b.Content) == caption && b.IsVisible);
    }

    private static void Modal(Action show, Action<Window> use, string expectedTitle = null)
    {
        Window[] old = Application.Current.Windows.Cast<Window>().ToArray();
        bool reached = false;
        string title = expectedTitle ?? T("Дневник тренировок", "Workout Journal");
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
        {
            try
            {
                Window dialog = Application.Current.Windows.Cast<Window>().Single(w => w.IsVisible && !old.Contains(w));
                if (dialog.Title != title) throw new Exception("Unexpected dialog: " + dialog.Title + " instead of " + title);
                reached = true;
                use(dialog);
                if (dialog.IsVisible) throw new Exception("Dialog remained open: " + title);
            }
            catch (Exception ex) { Fail(ex.ToString()); }
        }));
        show();
        Drain();
        if (!reached) throw new Exception("Expected a visible dialog: " + title);
    }

    private static void Answer(Action show, bool yes)
    {
        Modal(show, delegate(Window dialog) { Click(Caption(dialog, yes ? T("Да", "Yes") : T("Нет", "No"))); });
    }

    private static MenuItem Command(MainWindow main)
    {
        return (MenuItem)typeof(MainWindow).GetField("_workoutMenuItem", Private).GetValue(main);
    }

    private static void Change(MainWindow main, bool enable, bool save, bool? discard)
    {
        Trace("settings: enabled=" + enable + ", save=" + save + ", discard=" + discard);
        Button more = (Button)typeof(MainWindow).GetField("_panelMoreButton", Private).GetValue(main);
        Click(more);
        Drain();
        MenuItem journal = Command(main);
        ContextMenu menu = (ContextMenu)ItemsControl.ItemsControlFromItemContainer(journal);
        Check(menu != null && menu.Items.Contains(journal), "journal is in the real overflow menu");
        MenuItem settings = menu.Items.OfType<MenuItem>().Single(x => Convert.ToString(x.Header) == T("Настройки…", "Settings…"));
        menu.IsOpen = false;
        Modal(delegate { MenuClick(settings); }, delegate(Window dialog)
        {
            Button section = Logical<Button>(dialog).Single(x => Object.Equals(x.Tag, "collections"));
            CheckBox check = Logical<CheckBox>(dialog).Single(x => Object.Equals(x.Tag, "ShowWorkoutJournal"));
            if (!check.IsVisible) Click(section);
            dialog.UpdateLayout();
            Check(check.IsVisible && check.IsChecked == Read().ShowWorkoutJournal, "setting reflects persisted flag");
            check.IsChecked = enable;
            Button command = Caption(dialog, save ? T("Сохранить", "Save") : T("Отмена", "Cancel"));
            if (discard.HasValue) Answer(delegate { Click(command); }, discard.Value);
            else Click(command);
            if (discard == false)
            {
                Check(dialog.IsVisible, "declining discard keeps settings open");
                Click(Caption(dialog, T("Отмена", "Cancel")));
            }
        }, T("AppShelf — настройки", "AppShelf — settings"));
    }

    private static Window Open(MainWindow main)
    {
        Trace("opening journal");
        MenuItem menu = Command(main);
        Check(menu.Visibility == Visibility.Visible && Convert.ToString(menu.Header) == T("Дневник тренировок", "Workout Journal"),
            "localized menu is visible");
        // A known load-error dialog fails the probe; never click through unexpected prompts.
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
        {
            foreach (Window item in main.OwnedWindows.Cast<Window>().ToArray())
                if (item.IsVisible && item.Title == T("Дневник тренировок", "Workout Journal"))
                {
                    Fail("Journal failed to open: " + String.Join(" ", Logical<TextBlock>(item).Select(t => t.Text)));
                }
        }));
        MenuClick(menu);
        Drain();
        Window window = main.OwnedWindows.Cast<Window>().Single(w => w.IsVisible &&
            w.Title == "AppShelf — " + T("Дневник тренировок", "Workout Journal"));
        window.UpdateLayout();
        return window;
    }

    private static TextBox Cell(Window w, int row, int column)
    {
        string id = "cell_" + row + "_" + column;
        return Visual<TextBox>((Grid)w.FindName("Table")).Single(x => AutomationProperties.GetAutomationId(x) == id);
    }

    private static Button History(Window w, string tag, string sample)
    {
        w.UpdateLayout();
        foreach (Button b in Visual<Button>((ListBox)w.FindName("HistoryList")))
        {
            if ((string)b.Tag != tag || b.DataContext == null) continue;
            string summary = (string)b.DataContext.GetType().GetProperty("Summary").GetValue(b.DataContext, null);
            if (summary.Contains(sample)) return b;
        }
        throw new Exception("History row not found: " + sample);
    }

    private static MainWindow Start()
    {
        Trace("opening launcher");
        MainWindow main = new MainWindow { ShowInTaskbar = false };
        main.Show();
        Drain();
        return main;
    }

    private static void Exercise()
    {
        string plugin = Path.Combine(Folder, "Plugins", "Data", "appshelf.workout", "journal.json");
        Directory.CreateDirectory(Path.GetDirectoryName(plugin));
        File.WriteAllText(plugin, "unrelated synthetic file");
        AppConfig initial = new AppConfig { ShowCollections = false, SettingsLastSection = "collections",
            InterfaceLanguage = "ru-RU", ShowWeather = false, ShowNetwork = false,
            AutomaticBackupsEnabled = false, MinimizeToTray = false, CloseToTray = false, RdpKeepAwake = false };
        ConfigStore.Save(initial);
        Check(!File.ReadAllText(ConfigStore.FilePath).Contains("showWorkoutJournal") &&
            !Read().ShowWorkoutJournal && !new AppConfig().ShowWorkoutJournal,
            "legacy profile missing the new key and new profiles both default to off");
        ru = true;
        MainWindow main = Start();
        Check(Command(main).Visibility == Visibility.Collapsed && !Directory.Exists(Path.GetDirectoryName(FilePath)),
            "no data directory or menu when disabled");
        MenuClick(Command(main)); Drain();
        Check(!File.Exists(FilePath), "hidden command has a second disabled guard");
        Change(main, true, false, null);
        Check(!Read().ShowWorkoutJournal && Command(main).Visibility == Visibility.Collapsed, "settings cancel has no effect");
        Change(main, true, true, null);
        Check(Read().ShowWorkoutJournal && Read().ShowCollections == false && !File.Exists(FilePath),
            "enabled only after save; Collections left unchanged; no implicit training");
        Window w = Open(main);
        Check(w == Open(main) && Cell(w, 0, 0).Text == "" && !((Button)w.FindName("RepeatButton")).IsEnabled,
            "one empty journal window; no old data imported");
        Cell(w, 0, 0).Text = "Synthetic-A";
        Cell(w, 0, 1).Text = "23"; Cell(w, 0, 2).Text = "31"; Cell(w, 0, 4).Text = "2,345";
        Cell(w, 1, 0).Text = "Synthetic-B"; Cell(w, 1, 2).Text = "37";
        Click(w, "SaveButton");
        Check(!File.Exists(FilePath), "gap rejected through real save button");
        Cell(w, 1, 1).Text = "29";
        Click(w, "AddSetButton");
        Click(w, "AddRowButton");
        Check(Cell(w, 0, 5).Text == "2,345" && Cell(w, 4, 4).Text == "", "extra cell per set; kg preserved");
        Cell(w, 0, 3).Text = "41"; Cell(w, 0, 4).Text = "43";
        ((TextBox)w.FindName("DayEditor")).Text = "not-a-date";
        Click(w, "SaveButton");
        Check(!File.Exists(FilePath), "invalid date cannot silently default");
        ((TextBox)w.FindName("DayEditor")).Text = "2021-02-14";
        Click(w, "SaveButton");
        string original = File.ReadAllText(FilePath);
        Check(original.Contains("\"weightGrams\":2345") && original.Contains("\"weightGrams\":null") &&
            History(w, "edit", "23").IsVisible, "workout saved to local history");
        Click(w, "WorkoutTab");
        Click(w, "RepeatButton");
        Check(Cell(w, 0, 4).Text == "43" && Cell(w, 0, 5).Text == "2,345" &&
            File.ReadAllText(FilePath) == original, "repeat includes reps and weight without saving");
        Cell(w, 0, 1).Text = "47";
        Answer(delegate { Click(w, "CancelButton"); }, false);
        Check(Cell(w, 0, 1).Text == "47", "declined discard preserves draft");
        Click(w, "SaveButton");
        Check(History(w, "edit", "47").IsVisible && History(w, "edit", "23").IsVisible,
            "edited copy leaves the original intact");
        Click(History(w, "edit", "47")); Drain();
        Cell(w, 0, 1).Text = "53"; Click(w, "SaveButton");
        Check(History(w, "edit", "53").IsVisible, "edit exact entry in history");
        Answer(delegate { Click(History(w, "delete", "53")); }, false);
        Check(History(w, "edit", "53").IsVisible, "delete declined");
        Answer(delegate { Click(History(w, "delete", "53")); }, true);
        Check(((ListBox)w.FindName("HistoryList")).Items.Count == 1, "delete confirmed");
        Click(w, "NewButton");
        w.Width = 720; w.Height = 460; w.UpdateLayout();
        Check(((Button)w.FindName("SaveButton")).IsVisible &&
            ((ScrollViewer)w.FindName("TableScroll")).ViewportHeight > 30, "compact window keeps editor and actions");
        Cell(w, 0, 0).Text = "Draft";
        Change(main, false, true, false);
        Check(Read().ShowWorkoutJournal && w.IsVisible && Cell(w, 0, 0).Text == "Draft", "declining disable retains edits and flag");
        string before = File.ReadAllText(FilePath);
        Change(main, false, true, true);
        Check(!Read().ShowWorkoutJournal && !w.IsVisible && Command(main).Visibility == Visibility.Collapsed &&
            File.ReadAllText(FilePath) == before, "disable closes window; no deletion or implicit draft write");
        Change(main, true, true, null);
        w = Open(main); Click(w, "HistoryTab");
        Check(History(w, "edit", "23").IsVisible && ((ListBox)w.FindName("HistoryList")).Items.Count == 1,
            "re-enable reopens the serialized history");
        Check(!File.ReadAllText(ConfigStore.FilePath).Contains("Synthetic-A") && File.ReadAllText(plugin) == "unrelated synthetic file",
            "personal values are not in apps.json; separate plugin data untouched");
        string archive = Path.Combine(Folder, "test.zip");
        Trace("exporting and opening the application backup");
        BackupStore.ExportAll(archive, Read(), new ReminderDocument());
        using (ZipArchive zip = new ZipArchive(File.OpenRead(archive), ZipArchiveMode.Read))
        {
            Check(zip.GetEntry("apps.json") != null && zip.GetEntry("apps.json").Length > 0, "backup contains actual profile settings");
            Check(zip.Entries.All(x => x.FullName.IndexOf("journal", StringComparison.OrdinalIgnoreCase) < 0),
                "backup does not include journal.json");
            foreach (ZipArchiveEntry entry in zip.Entries.Where(x => x.FullName.EndsWith(".json")))
                using (StreamReader input = new StreamReader(entry.Open()))
                    if (input.ReadToEnd().Contains("Synthetic-A")) throw new Exception("Journal leaked into backup");
        }
        w.Close(); main.Close(); Drain();

        AppConfig english = Read();
        english.InterfaceLanguage = "en-US";
        ConfigStore.Save(english);
        ru = false;
        const string unsupported = "{\"schemaVersion\":77,\"exercises\":[],\"workouts\":[]}";
        File.WriteAllText(FilePath, unsupported);
        main = Start();
        Check(main.IsVisible && Command(main).Visibility == Visibility.Visible, "unsupported journal never blocks launcher startup");
        Modal(delegate { MenuClick(Command(main)); }, delegate(Window dialog)
        {
            Check(Logical<TextBlock>(dialog).Any(x => x.Text.Contains("Unsupported journal version")), "unsupported schema reported on explicit open");
            Click(Caption(dialog, "OK"));
        });
        Check(File.ReadAllText(FilePath) == unsupported, "failed open cannot overwrite journal");
        File.WriteAllText(FilePath, before);
        w = Open(main); Click(w, "HistoryTab"); Click(History(w, "edit", "23")); Drain();
        Check(Cell(w, 0, 5).Text == "2.345" && Cell(w, 0, 1).Text == "23", "restart and language change preserve results");
        w.Close(); main.Close();
    }

    // Never leave an orphaned UI or modal confirmation after a failed assertion. The
    // external CI timeout kills PowerShell, not necessarily its child processes.
    private static void Fail(string details)
    {
        Console.Error.WriteLine("FAIL Workout UI at " + phase + ": " + details);
        if (markupError != null) Console.Error.WriteLine(markupError);
        Console.Error.Flush();
        Environment.Exit(1);
    }

    [STAThread]
    private static int Main()
    {
        using (var watchdog = new System.Threading.Timer(delegate { Fail("probe exceeded 120 seconds"); }, null, 120000, -1))
        {
            try
            {
                Run();
                return 0;
            }
            catch (Exception ex) { Fail(ex.ToString()); return 1; }
        }
    }

    private static void Run()
    {
        Directory.CreateDirectory(Folder);
        Host.GetType("AppShelf.AppProfile", true).GetMethod("Configure", Static).Invoke(null, new object[] { Folder });
        typeof(ConfigStore).GetMethod("UseDataDirectory", Static).Invoke(null, new object[] { Folder });
        Check(ConfigStore.DirectoryPath == Folder && ConfigStore.LocalDataDirectory.StartsWith(Folder),
            "isolated roaming and local storage");
        Check(Host.GetManifestResourceNames().Contains("AppShelf.Workouts.Window.xaml"), "window embedded in the one production executable");
        Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Host.GetType("AppShelf.FluentUi", true).GetMethod("Install", Static).Invoke(null, new object[] { app });
        AppDomain.CurrentDomain.FirstChanceException += delegate(object sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if (args.Exception is System.Windows.Markup.XamlParseException)
                markupError = "WPF markup: " + args.Exception.Message;
        };
        DispatcherTimer stall = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(90) };
        stall.Tick += delegate
        {
            Fail("Unexpected modal state: " + String.Join(" | ", app.Windows.Cast<Window>()
                .Where(w => w.IsVisible).Select(w => w.Title + ": " + String.Join(", ",
                    Logical<Button>(w).Where(b => b.IsVisible).Select(b => Convert.ToString(b.Content)).Take(12)))));
        };
        stall.Start();
        Exercise();
        app.Shutdown();
        stall.Stop();
        Console.WriteLine("PASS AppShelf Workout Journal Windows route: " + passed + " checks.");
    }
}
