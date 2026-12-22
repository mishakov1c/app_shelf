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
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppShelf;

public static partial class WorkoutJournalProbe
{
    private static readonly Assembly Host = typeof(MainWindow).Assembly;
    private static readonly BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    // Backups must be under the profile but never under the program directory.
    private static string Folder = Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "..", "profile-" + Guid.NewGuid().ToString("N")));
    private static string FilePath { get { return Path.Combine(Folder, "WorkoutJournal", "journal.json"); } }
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
            Button section = SettingsLink(dialog, "collections");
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

    private static TextBox Kg(Window window, int row, int set)
    {
        string id = "weight_" + row + "_" + set;
        return Visual<TextBox>((Grid)window.FindName("Table")).Single(x => AutomationProperties.GetAutomationId(x) == id);
    }

    private static void TabFrom(TextBox source, TextBox destination)
    {
        Window.GetWindow(source).Activate();
        source.Focus();
        Drain();
        var tab = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(source), 0, Key.Tab) {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        source.RaiseEvent(tab);
        Check(tab.Handled && destination.IsKeyboardFocused, "Tab orders repetitions, weight and next set");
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

    private static bool HasBottomStroke(Button button, double scale)
    {
        // Render the actual templated control at the chosen pixel density. The last
        // four DIPs contain the lower outline and inset, not the label or corner arcs.
        Rect area = new Rect(button.RenderSize);
        DrawingVisual drawing = new DrawingVisual();
        using (DrawingContext dc = drawing.RenderOpen())
        {
            VisualBrush brush = new VisualBrush(button) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area };
            dc.DrawRectangle(brush, null, area);
        }
        int width = (int)Math.Ceiling(area.Width * scale), height = (int)Math.Ceiling(area.Height * scale);
        RenderTargetBitmap image = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        image.Render(drawing);
        byte[] pixels = new byte[width * height * 4];
        image.CopyPixels(pixels, width * 4, 0);
        for (int y = (int)Math.Floor((area.Height - 4.5) * scale); y < height; y++)
        {
            int found = 0;
            for (int x = width / 4; x < width * 3 / 4; x++)
            {
                int offset = (y * width + x) * 4;
                // The fill is #172436, the outline #4B759E (brighter when focused).
                if (pixels[offset] >= 100 && pixels[offset + 1] >= 70 && pixels[offset + 2] >= 42) found++;
            }
            if (found >= width * 0.4) return true;
        }
        return false;
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement ancestor)
    {
        return element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));
    }

    private static void Compact(Window w)
    {
        FrameworkElement root = (FrameworkElement)w.Content;
        double width = w.Width, height = w.Height;
        Transform original = root.LayoutTransform;
        foreach (double scale in new double[] { 1, 1.25, 1.5 })
        {
            w.Width = 720 * scale; w.Height = 460 * scale;
            root.LayoutTransform = new ScaleTransform(scale, scale);
            Drain(); w.UpdateLayout();
            Button add = (Button)w.FindName("AddSetButton");
            Border border = (Border)add.Template.FindName("SetOutline", add);
            ScrollViewer table = (ScrollViewer)w.FindName("TableScroll");
            Button save = (Button)w.FindName("SaveButton");
            Rect action = Bounds(add, root), below = Bounds(save, root);
            string label = " at " + (int)(100 * scale) + "%";
            Check(table.ViewportHeight > 30 && table.ScrollableHeight > 0 && Bounds(table, root).Bottom < action.Top &&
                save.IsVisible && below.Bottom <= root.ActualHeight + 1 && below.Top > action.Bottom &&
                action.Left >= -1 && action.Right <= root.ActualWidth + 1 && Bounds(border, add).Bottom <= add.ActualHeight - 1,
                "compact view separates scrollable table, add set and save" + label);
            Check(HasBottomStroke(add, scale), "rendered add-set bottom outline spans the button" + label);
            table.ScrollToBottom(); Drain();
            Check(table.VerticalOffset > 0 && Bounds(add, root) == action, "scrolling leaves action in place" + label);
        }
        root.LayoutTransform = original;
        w.Width = width; w.Height = height;
        Drain(); w.UpdateLayout();
    }

    private static bool Shows(DependencyObject container, string label)
    {
        return Visual<TextBlock>(container).Any(block => block.IsVisible && block.Text.Contains(label));
    }

    private static void CheckProgress(Window w)
    {
        double width = w.Width, height = w.Height;
        w.Width = 720; w.Height = 460;
        Click(w, "ProgressTab");
        ComboBox choice = (ComboBox)w.FindName("ProgressExercise");
        Panel bars = (Panel)w.FindName("ProgressBars");
        ListBox details = (ListBox)w.FindName("ProgressDetails");
        Check(choice.Items.Count == 2 && Convert.ToString(choice.SelectedItem) == "Synthetic-A" &&
            ((TextBlock)w.FindName("ProgressCount")).Text == "Тренировок за 30 дней: 1", "saved workouts only in the rolling calendar range");
        Check(bars.IsVisible && bars.Children.Count == 1 && Shows(bars, "162") &&
            Shows(bars, DateTime.Today.ToString("dd.MM")) && Visual<TextBlock>(bars).All(t => t.ActualHeight > 10 && t.ActualWidth > 5),
            "readable daily sum and date on a compact window");
        Check(details.ActualHeight >= 30 && details.Items.Count == 1 && Shows(details, "47 × 2,345 кг") &&
            Shows(details, "31 × 3,25 кг") && Shows(details, "41 × 4,125 кг") &&
            Shows(details, "43 × 4,125 кг") && Shows(details, "162"), "compact details show individual sets, recorded kg and total");
        var trend = (CheckBox)w.FindName("WeightTrend");
        var summary = (TextBlock)w.FindName("WeightSummary");
        Check(trend.IsVisible && summary.IsVisible && summary.Text.Contains("4,125 кг") &&
            summary.Text.Contains("557,465 кг") && Shows(details, "Объём: 557,465 кг"),
            "all-time peak and 30-day/session volume reflect each saved set, not the final load");
        trend.IsChecked = true;
        trend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, trend)); Drain(); w.UpdateLayout();
        Check(Shows(bars, "4,125") && !Shows(bars, "162"), "working load trend uses the selected exercise peak");
        trend.IsChecked = false;
        trend.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, trend)); Drain(); w.UpdateLayout();
        choice.SelectedItem = choice.Items.Cast<object>().Single(x => Convert.ToString(x) == "Synthetic-B"); Drain(); w.UpdateLayout();
        Check(!summary.IsVisible && !trend.IsVisible, "unloaded exercise does not invent a weight or record");
        Check(Shows(bars, "66") && Shows(details, "29  ·  37") && !Shows(details, "кг"), "changing selection refreshes totals; no inferred kg");
        choice.SelectedItem = choice.Items.Cast<object>().Single(x => Convert.ToString(x) == "Synthetic-A");
        w.Width = width; w.Height = height;
        Click(w, "HistoryTab");
    }

    private static void SameDay(Window w)
    {
        // Use the journal's real new-workout route, not injected exercise history.
        Click(w, "HistoryTab"); Click(w, "NewButton");
        Cell(w, 0, 0).Text = "Example  X"; Cell(w, 0, 1).Text = "71";
        Kg(w, 0, 1).Text = "1.25";
        Click(w, "SaveButton"); Click(w, "NewButton");
        Cell(w, 0, 0).Text = "example  x"; Cell(w, 0, 1).Text = "73";
        Kg(w, 0, 1).Text = "2.75";
        Click(w, "SaveButton"); Click(w, "ProgressTab");
        ListBox details = (ListBox)w.FindName("ProgressDetails");
        Panel bars = (Panel)w.FindName("ProgressBars");
        Check(((TextBlock)w.FindName("ProgressCount")).Text == "Workouts in 30 days: 2" &&
            ((ComboBox)w.FindName("ProgressExercise")).Items.Count == 3 && bars.Children.Count == 1 && Shows(bars, "144"),
            "English progress combines same-day repetitions for the same exact catalog identity");
        Check(details.Items.Count == 2 && Shows(details, "1/2") && Shows(details, "2/2") && Shows(details, "71")
            && Shows(details, "73") && Shows(details, "1.25 kg") && Shows(details, "2.75 kg"),
            "same-day workouts each retain their recorded sets and different weights");
    }

    private static void DenseChart(Window w)
    {
        w.Width = 720; w.Height = 460;
        Click(w, "HistoryTab");
        for (int i = 1; i <= 12; i++)
        {
            Click(w, "NewButton");
            ((TextBox)w.FindName("DayEditor")).Text = DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd");
            // Same saved exercise as today, not a second custom ID with different spaces.
            Cell(w, 0, 0).Text = "Example  X";
            Cell(w, 0, 1).Text = (i * 3).ToString();
            Click(w, "SaveButton");
        }
        Click(w, "ProgressTab");
        ScrollViewer chart = (ScrollViewer)w.FindName("ChartScroll");
        Panel bars = (Panel)w.FindName("ProgressBars");
        ListBox list = (ListBox)w.FindName("ProgressDetails");
        Check(bars.Children.Count == 13 && list.Items.Count == 14 && list.ActualHeight >= 30 && chart.ScrollableWidth > 0 &&
            bars.Children.Cast<FrameworkElement>().All(column => column.ActualWidth >= 56),
            "compact chart scrolls instead of compressing training-day labels and session details");
        chart.ScrollToLeftEnd(); Drain();
        Check(chart.HorizontalOffset == 0 && Shows(bars.Children[0], "36"), "oldest training day accessible");
        chart.ScrollToRightEnd(); Drain();
        Check(chart.HorizontalOffset > 0 && Shows(bars.Children[12], "144"), "newest training day accessible");
    }

    // Only the account/provider dependency is in memory. The entry point, WPF
    // controls, durable profile, background requests and conflict handlers are real.
    private sealed class SyntheticCloud
    {
        private const string Space = "00000000-0000-4000-8000-000000000001";
        private const string Workout = "00000000-0000-4000-8000-000000000002";
        internal readonly Dictionary<string,string> Items = new Dictionary<string,string>();
        internal readonly System.Threading.ManualResetEvent Entered = new System.Threading.ManualResetEvent(false);
        internal readonly System.Threading.ManualResetEvent Proceed = new System.Threading.ManualResetEvent(true);
        internal volatile bool Offline, Switched;
        internal int Uploads;

        internal void Add(int number, int reps)
        {
            string id = "00000000-0000-4000-8000-0000000000" + number;
            string parents = number == 10 ? "[]" : "[\"00000000-0000-4000-8000-000000000010\"]";
            string value = reps == 0 ? "null" : "{\"id\":\"" + Workout +
                "\",\"localDate\":\"2031-02-01\",\"updatedAtUtc\":\"2031-02-01T04:05:06.123456789Z\"," +
                "\"entries\":[{\"exerciseId\":\"00000000-0000-4000-8000-000000000003\",\"nameAtTime\":\"Remote-A\"," +
                "\"sets\":[{\"reps\":" + reps + ",\"weightGrams\":null}]}],\"restSeconds\":91,\"future\":{\"flag\":true}}";
            Items.Add("phw1-" + id + ".json", "{\"schemaVersion\":1,\"spaceId\":\"" + Space + "\",\"eventId\":\"" +
                id + "\",\"workoutId\":\"" + Workout + "\",\"parents\":" + parents + ",\"workout\":" + value + "}");
        }

        internal void Block() { Entered.Reset(); Proceed.Reset(); }

        internal void Provide(object editor)
        {
            Type endpointType = Host.GetType("AppShelf.Workouts.WorkoutEndpoint",true);
            object endpoint = endpointType.GetConstructors(Private).Single().Invoke(new object[] {
                "webdav", Space, "synthetic",
                new Func<bool>(() => !Switched),
                new Func<string>(delegate { if (Offline) throw new IOException("synthetic-offline"); return Space; }),
                new Action<bool>(delegate { }),
                new Func<IList<string>>(delegate {
                    Entered.Set();
                    if (!Proceed.WaitOne(12000)) throw new TimeoutException();
                    return Items.Keys.ToList();
                }),
                new Func<string,string>(name => Items[name]),
                new Action<string,string>(delegate(string name, string body) {
                    if (!name.StartsWith("phw1-") || name.Contains("/") || !name.EndsWith(".json")) throw new InvalidDataException();
                    if (!Items.ContainsKey(name)) { Items.Add(name,body); Uploads++; }
                }), false // This recorder is only the pre-existing workout namespace.
            });
            var field = editor.GetType().GetField(editor is MainWindow ? "_workoutCloudProvider" : "selectedCloud",Private);
            field.SetValue(editor, System.Linq.Expressions.Expression.Lambda(field.FieldType,
                System.Linq.Expressions.Expression.Constant(endpoint,endpointType)).Compile());
        }
    }

    private static void PumpUntil(Func<bool> done)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (!done())
        {
            Drain();
            if (DateTime.UtcNow > deadline) throw new TimeoutException("WPF sync did not finish in time.");
            System.Threading.Thread.Sleep(10);
        }
        Drain();
    }

    private static string ObjectAddress(object store, bool dav, string name)
    {
        try
        {
            MethodInfo method = store.GetType().GetMethod(dav ? "ObjectUrl" : "LinkRequest",Private);
            object[] args = dav ? new object[] {name} : new object[] {"download",name,null};
            return Uri.UnescapeDataString(method.Invoke(store,args).ToString());
        }
        catch (TargetInvocationException error)
        {
            if (error.InnerException is InvalidDataException) return null;
            throw;
        }
    }

    private static void ProviderRequests(object settings, bool dav, string name, bool aliasArea = false)
    {
        // Only construct requests. All responses come from this recorder; no
        // live account, DNS resolution or HTTP connection is ever needed.
        int calls = 0;
        bool incomplete = false, foreign = false, absent = false;
        string subdirectory = aliasArea ? "workout-exercise-alias-v1" : "workout-v1";
        string folder = "/Synthetic/" + subdirectory + "/";
        var utf8 = new System.Text.UTF8Encoding(false, true);
        Func<System.Net.HttpWebRequest,byte[],int,int[],byte[]> record = delegate(
            System.Net.HttpWebRequest request, byte[] body, int limit, int[] expected)
        {
            calls++;
            Uri address = request.RequestUri;
            string verb = request.Method;
            bool api = address.Host == "cloud-api.yandex.net";
            if (request.AllowAutoRedirect || address.Scheme != "https" ||
                (request.Headers["Authorization"] != null) != (api || dav))
                throw new Exception("Unsafe credential route.");
            if (dav)
            {
                if (address.Host != "example.invalid" || !address.AbsolutePath.StartsWith(folder,StringComparison.Ordinal))
                    throw new Exception("Unexpected WebDAV directory.");
                if (verb == "MKCOL" && address.AbsolutePath == folder && expected.Contains(405)) return null;
                if (verb == "PROPFIND" && request.Headers["Depth"] == "1")
                {
                    if (absent && expected.Contains(404)) return null;
                    string entry = "<d:response><d:href>{0}</d:href><d:propstat><d:status>HTTP/1.1 200 OK</d:status>" +
                        "<d:prop><d:resourcetype>{1}</d:resourcetype></d:prop></d:propstat></d:response>";
                    return utf8.GetBytes("<d:multistatus xmlns:d='DAV:'>" +
                        (incomplete ? "" : String.Format(entry,folder,"<d:collection/>")) +
                        String.Format(entry,(foreign ? "https://other.invalid" : "") + folder + name,"") +
                        "</d:multistatus>");
                }
                if (address.AbsolutePath != folder + name) throw new Exception("Unexpected WebDAV filename.");
                if (verb == "PUT" && (request.Headers["If-None-Match"] != "*" || !expected.Contains(412)))
                    throw new Exception("WebDAV did not request create-only.");
            }
            else if (api)
            {
                string query = Uri.UnescapeDataString(address.Query);
                if (!query.StartsWith("?path=disk:/Synthetic/" + subdirectory,StringComparison.Ordinal))
                    throw new Exception("Unexpected Disk directory.");
                if (verb == "PUT" && expected.Contains(409)) return null;
                if (address.AbsolutePath.EndsWith("/resources",StringComparison.Ordinal))
                {
                    if (absent && expected.Contains(404)) return null;
                    return utf8.GetBytes("{\"type\":\"dir\",\"_embedded\":{\"total\":1,\"offset\":" +
                        (incomplete ? "3" : "0") + ",\"items\":[{\"type\":\"file\",\"name\":\"" + name + "\"}]}}");
                }
                bool upload = address.AbsolutePath.EndsWith("/upload",StringComparison.Ordinal);
                if (!query.Contains("/" + name) || (upload && !query.EndsWith("&overwrite=false",StringComparison.Ordinal)))
                    throw new Exception("Unexpected Disk filename or overwrite flag.");
                return utf8.GetBytes("{\"href\":\"https://" + (foreign ? "other.invalid" : "test.yandex.net") +
                    "/object\",\"method\":\"" + (upload ? "PUT" : "GET") + "\"}");
            }
            else if (address.Host != "test.yandex.net") throw new Exception("Unexpected content host.");
            if (verb == "PUT" && utf8.GetString(body) == "{}") return null;
            if (verb == "GET" && limit == (aliasArea ? 4096 : 1048576)) return utf8.GetBytes("{}");
            throw new Exception("Unexpected workout request.");
        };
        Type type = Host.GetType("AppShelf.Workouts.WorkoutFolder",true);
        object[] opening = aliasArea ? new object[] {settings,true,record,true} : new object[] {settings,true,record};
        object child = Activator.CreateInstance(type,Private,null,opening,null);
        MethodInfo list = type.GetMethod("ListNames"), read = type.GetMethod("Read");
        var names = (IList<string>)list.Invoke(child,null);
        type.GetMethod("CreateIfAbsent").Invoke(child,new object[] {name,"{}"});
        string text = (string)read.Invoke(child,new object[] {name});
        string provider = (dav ? "WebDAV" : "Yandex Disk") + (aliasArea ? " alias sibling" : "");
        Check(names.SequenceEqual(new [] {name}) && text == "{}" && calls == (dav ? 4 : 6),
            provider + " synthetic create-only route, inventory, upload and safe read-back");
        bool badPage = false, badHost = false;
        incomplete = true;
        try { list.Invoke(child,null); }
        catch (TargetInvocationException e) { badPage = e.InnerException is InvalidDataException; }
        incomplete = false;
        foreign = true;
        try { if (dav) list.Invoke(child,null); else read.Invoke(child,new object[] {name}); }
        catch (TargetInvocationException e) { badHost = e.InnerException is InvalidDataException; }
        Check(badPage && badHost,provider + " rejects partial inventory and foreign hosts before any transfer");
        if (aliasArea)
        {
            foreign = false; absent = true; bool missing = false;
            try { list.Invoke(child,null); }
            catch (TargetInvocationException e) { missing = e.InnerException is FileNotFoundException; }
            Check(missing, provider + " distinguishes missing sibling from a valid empty list");
        }
    }

    private static void VerifyCredentialScope(object saved, bool dav)
    {
        Type settingsType = saved.GetType();
        int provider = dav ? 1 : 2; // Actual shared settings indices: Nextcloud/WebDAV and Yandex Disk.
        string folder = (string)settingsType.GetField("FolderUrl").GetValue(saved);
        string user = (string)settingsType.GetField("Username").GetValue(saved);
        MethodInfo form = typeof(MainWindow).GetMethod("ReadReminderSyncForm",Static);
        if (form == null) throw new MissingMethodException("Shared cloud form parser.");
        MethodInfo identity = Host.GetType("AppShelf.Workouts.WorkoutEndpoint",true).GetMethod("BindingIdentity",Static);
        const string deviceId = "00000000-0000-4000-8000-000000000033";
        FieldInfo envelope = settingsType.GetField("ProtectedPassword");
        Func<object,string> scope = settings => (string)identity.Invoke(null,
            new object[] {folder,user,deviceId,envelope.GetValue(settings)});
        object[] args = {provider,folder,user,"",saved,null};
        object unchanged = form.Invoke(null,args);
        // Same DataContract serializer as Settings.Save(), kept in memory so
        // the launcher never gets a configured account or background request.
        var serializer = new System.Runtime.Serialization.Json.DataContractJsonSerializer(settingsType);
        using (var buffer = new MemoryStream())
        {
            serializer.WriteObject(buffer,unchanged);
            buffer.Position = 0;
            unchanged = serializer.ReadObject(buffer);
        }
        args[3] = "replacement-synthetic";
        object replaced = form.Invoke(null,args);
        Check(Object.Equals(envelope.GetValue(unchanged),envelope.GetValue(saved)) &&
            scope(unchanged) == scope(saved) && scope(replaced) != scope(saved),
            (dav ? "WebDAV" : "Yandex Disk") + " real settings form preserves opt-in on an ordinary save but renews it after credential change");
        if (!dav)
        {
            const string publicId = "synthetic-public-app-client";
            long expires = DateTime.UtcNow.AddMinutes(5).Ticks;
            args[3] = "";
            args[5] = Activator.CreateInstance(Host.GetType("AppShelf.YandexOAuthGrant",true),Private,null,
                new object[] {publicId,"synthetic-browser-token",expires},null);
            object browser = form.Invoke(null,args);
            using (var buffer = new MemoryStream())
            {
                serializer.WriteObject(buffer,browser);
                buffer.Position = 0;
                browser = serializer.ReadObject(buffer);
            }
            Check(scope(browser) != scope(saved) &&
                (string)settingsType.GetField("YandexPublicClient").GetValue(browser) == publicId &&
                (long)settingsType.GetField("YandexAccessExpiresUtc").GetValue(browser) == expires,
                "Browser sign-in preserves only the shared settings and requires renewed workout consent");
        }
    }

    private static void ProviderPaths()
    {
        // Synthetic credentials and a recording transport only.
        string marker = "ph-space-v1.json", name = "phw1-00000000-0000-4000-8000-000000000010.json";
        Type settingsType = Host.GetType("AppShelf.ReminderSyncSettings",true);
        object protectedValue = Host.GetType("AppShelf.ReminderSyncSecret",true).GetMethod("Protect",Static)
            .Invoke(null,new object[] {"synthetic"});
        foreach (bool dav in new [] {true,false})
        {
            object settings = Activator.CreateInstance(settingsType,true);
            string provider = dav ? "webdav" : "yandex";
            string folder = dav ? "https://example.invalid/Synthetic" : "disk:/Synthetic";
            settingsType.GetField("Provider").SetValue(settings,provider);
            settingsType.GetField("FolderUrl").SetValue(settings,folder);
            settingsType.GetField("Username").SetValue(settings,dav ? "synthetic" : "yandex");
            settingsType.GetField("ProtectedPassword").SetValue(settings,protectedValue);
            object parent = settingsType.GetMethod("CreateStore",Private).Invoke(settings,null);
            object child = Host.GetType("AppShelf.Workouts.WorkoutFolder",true).GetMethod("Open",Static).Invoke(null,new object[] {settings,false});
            Check(ObjectAddress(parent,dav,marker).Contains(folder + "/" + marker) && ObjectAddress(parent,dav,name) == null &&
                ObjectAddress(child,dav,name).Contains(folder + "/workout-v1/" + name) &&
                ObjectAddress(child,dav,marker) == null && ObjectAddress(child,dav,"../" + name) == null,
                provider + " parent and workout folders have disjoint addressing policies");
            ProviderRequests(settings,dav,name);
            const string aliasName = "pha1-00000000-0000-4000-8000-000000000010.json";
            object aliases = Host.GetType("AppShelf.Workouts.WorkoutFolder",true).GetMethod("OpenAliases",Static)
                .Invoke(null,new object[] {settings,false});
            Check(ObjectAddress(aliases,dav,aliasName).Contains(folder + "/workout-exercise-alias-v1/" + aliasName) &&
                ObjectAddress(aliases,dav,name) == null && ObjectAddress(aliases,dav,marker) == null &&
                ObjectAddress(aliases,dav,"../" + aliasName) == null && ObjectAddress(child,dav,aliasName) == null &&
                ObjectAddress(parent,dav,aliasName) == null, "Exercise aliases and previous cloud areas cannot address each other's objects");
            ProviderRequests(settings,dav,aliasName,true);
            VerifyCredentialScope(settings,dav);
        }
    }

    private static TElement Tagged<TElement>(Window window, string name) where TElement : FrameworkElement
    {
        return Logical<TElement>(window).Single(x => Object.Equals(x.Tag,name));
    }

    private static void Press(CheckBox control)
    {
        if (!control.IsVisible || !control.IsEnabled) throw new Exception("Unavailable checkbox: " + control.Tag);
        typeof(System.Windows.Controls.Primitives.ToggleButton).GetMethod("OnClick", Private).Invoke(control, null);
        Drain();
    }

    private static Button SettingsLink(Window dialog, string key)
    {
        return Logical<Button>(dialog).Single(x => x.IsVisible && x.IsEnabled &&
            (Object.Equals(x.Tag, key) || Object.Equals(x.Tag, "SettingsNav:" + key)));
    }

    private static void SyncPage(Action enter, Action<Window> inspect, bool fromMainMenu = false, bool pinnedPeer = false)
    {
        Modal(enter, delegate(Window page)
        {
            if (fromMainMenu && !Tagged<StackPanel>(page,"Synchronization").IsVisible)
                Click(SettingsLink(page, "sync"));
            Drain(); page.UpdateLayout();
            foreach (string tag in new[] { "ReminderSyncCard", "WorkoutSyncCard" })
            {
                var content = Tagged<Border>(page, tag).Child;
                if (pinnedPeer)
                {
                    Check(content is StackPanel && content.IsVisible, "beta.12 peer must show the original sync section: " + tag);
                    continue;
                }
                var section = (Expander)content;
                Check(section.IsVisible && !section.IsExpanded, "unbound sync section should start collapsed: " + tag);
                var header = (System.Windows.Controls.Primitives.ToggleButton)section.Template.FindName("HeaderSite", section);
                Check(header.IsEnabled && header.IsVisible && header.IsTabStop, "inaccessible sync section: " + tag);
                typeof(System.Windows.Controls.Primitives.ToggleButton).GetMethod("OnClick", Private).Invoke(header, null);
                Drain();
                Check(section.IsExpanded && ((FrameworkElement)section.Content).IsVisible, "sync section did not expand: " + tag);
            }
            Check(Tagged<Border>(page,"ReminderSyncCard").IsVisible &&
                Tagged<Border>(page,"WorkoutSyncCard").IsVisible &&
                Tagged<Button>(page,"ReminderSyncNow").Content.ToString() == T("Синхронизировать","Sync now") &&
                Tagged<Button>(page,"WorkoutSyncNow").Content.ToString() == T("Синхронизировать","Sync now") &&
                Tagged<CheckBox>(page,"ReminderSyncAuto").Content.ToString() == T(pinnedPeer ? "Автообмен напоминаний" : "Автосинхронизация","Automatic reminder sync") &&
                !Logical<PasswordBox>(page).Any(x => x.IsVisible), "one localized section, two sync cards, no credentials");
            inspect(page);
            Click(Caption(page,T("Отмена","Cancel")));
        }, T("AppShelf — настройки","AppShelf — settings"));
    }

    private static void ReminderLink(MainWindow main)
    {
        var open = typeof(MainWindow).GetMethod("ToggleBottomModuleWindow",Private);
        open.Invoke(main,new object[] {"reminders"}); Drain();
        Window reminders = (Window)typeof(MainWindow).GetField("_remindersWindow",Private).GetValue(main);
        string previous = Read().SettingsLastSection;
        Check(!Logical<CheckBox>(reminders).Any(x=>Object.Equals(x.Tag,"ReminderSyncAuto")),
            "no duplicate switch on reminder list");
        SyncPage(delegate {
            Button status = Tagged<Button>(reminders,"ReminderSyncSettingsLink");
            Click(status);
            Check(status.ContextMenu.IsOpen && status.ContextMenu.Items.OfType<MenuItem>()
                .Any(x => Object.Equals(x.Tag,"ReminderHeaderSyncNow") && !x.IsEnabled),
                "unbound cloud does not offer a transfer");
            MenuClick(status.ContextMenu.Items.OfType<MenuItem>()
                .Single(x => Object.Equals(x.Tag,"ReminderHeaderSyncSettings")));
        },delegate(Window settings)
        {
            Check(!Tagged<CheckBox>(settings,"ReminderSyncAuto").IsEnabled &&
                !Tagged<Button>(settings,"ReminderSyncNow").IsEnabled &&
                !Tagged<Button>(settings,"WorkoutSyncNow").IsEnabled &&
                Tagged<TextBlock>(settings,"SyncBoundary").Text.Contains(T("предварительный просмотр","preview")),
                "unbound reminder shortcut opens the preview explanation, not a transfer");
            Modal(delegate { Click(Tagged<Button>(settings,"SyncManage")); },delegate(Window connection)
            {
                var check = Tagged<Button>(connection, "CloudCheck");
                var preview = Tagged<Button>(connection, "CloudContinue");
                Check(Logical<PasswordBox>(connection).Count() == 1 &&
                    !Logical<CheckBox>(connection).Any(x => Object.Equals(x.Tag, "ReminderSyncAuto")) &&
                    check.IsVisible && preview.IsVisible && !Object.ReferenceEquals(check, preview) &&
                    !Logical<Button>(connection).Any(x => Object.Equals(x.Tag, "CloudConfirm")),
                    "account dialog separates read-only check and preview, with no premature merge or duplicate auto switch");
                Click(Caption(connection,T("Закрыть","Close")));
            },"AppShelf — " + T("Подключение облака","Cloud connection"));
        });
        Check(Read().SettingsLastSection == previous && !File.Exists(Path.Combine(Folder,"reminders-sync.json")) &&
            !File.Exists(Path.Combine(Folder,"reminders-sync-status.json")),
            "shortcut and Cancel keep settings, keys and opt-ins untouched");
        reminders.Close(); Drain();
    }

    private static void SetCloud(Window journal, bool? approval, bool pinnedPeer = false)
    {
        SyncPage(delegate { Click(journal,"CloudToggle"); },delegate(Window page)
        {
            CheckBox toggle = Tagged<CheckBox>(page,"WorkoutSyncToggle");
            bool wasOn = toggle.IsChecked == true;
            Check(wasOn != approval.HasValue && toggle.IsEnabled,"existing journal consent reflected in shared settings");
            if (approval.HasValue) Answer(delegate { Press(toggle); },approval.Value);
            else Press(toggle);
            Check((toggle.IsChecked == true) == (approval == true) &&
                !Tagged<CheckBox>(page,"ReminderSyncAuto").IsEnabled &&
                !File.Exists(Path.Combine(Folder,"reminders-sync-status.json")),
                "journal decision leaves reminder preferences alone");
        }, pinnedPeer: pinnedPeer);
    }

    private static void ClosedJournalSync(MainWindow main, SyntheticCloud cloud)
    {
        cloud.Provide(main);
        int writes = cloud.Uploads;
        string folder = Path.GetDirectoryName(FilePath);
        byte[] entries = File.ReadAllBytes(FilePath);
        byte[] consent = File.ReadAllBytes(Path.Combine(folder,"cloud-v1.json"));
        Button more = (Button)typeof(MainWindow).GetField("_panelMoreButton", Private).GetValue(main);
        Click(more); Drain();
        ContextMenu menu = (ContextMenu)ItemsControl.ItemsControlFromItemContainer(Command(main));
        MenuItem settings = menu.Items.OfType<MenuItem>().Single(x=>Convert.ToString(x.Header)==T("Настройки…","Settings…"));
        menu.IsOpen=false;
        SyncPage(delegate { MenuClick(settings); },delegate(Window page)
        {
            var toggle=Tagged<CheckBox>(page,"WorkoutSyncToggle");
            var now=Tagged<Button>(page,"WorkoutSyncNow");
            var message=Tagged<TextBlock>(page,"WorkoutSyncStatus");
            Check(toggle.IsEnabled && toggle.IsChecked==false && !now.IsEnabled &&
                consent.SequenceEqual(File.ReadAllBytes(Path.Combine(folder,"cloud-v1.json"))) && cloud.Uploads==writes,
                "opening shared settings with journal closed is read-only");
            Answer(delegate { Press(toggle); },true);
            PumpUntil(()=>now.IsEnabled && message.Text.Contains("Journal synchronized."));
            cloud.Entered.Reset();
            Click(now);
            PumpUntil(()=>now.IsEnabled && cloud.Entered.WaitOne(0));
            Check(Tagged<CheckBox>(page,"ReminderSyncAuto").IsChecked==false &&
                typeof(MainWindow).GetField("_workoutEditor",Private).GetValue(main)==null &&
                !Application.Current.Windows.Cast<Window>().Any(x=>x.Title=="AppShelf — Workout Journal") &&
                entries.SequenceEqual(File.ReadAllBytes(FilePath)) && cloud.Uploads==writes,
                "closed journal sync reuses opt-in and graph without a hidden window, duplicate upload or rewrite");
            Press(toggle);
            Check(!now.IsEnabled && toggle.IsChecked==false,"disconnect journal only from shared settings");
        },true);
    }

    private static void CloudRoute(MainWindow main, Window w)
    {
        Click(w, "CloudTab");
        string preference = Path.Combine(Path.GetDirectoryName(FilePath),"cloud-v1.json");
        byte[] original = File.ReadAllBytes(FilePath);
        Func<string[]> copies = () => Directory.GetFiles(Path.GetDirectoryName(FilePath),"before-sync-*.json");
        var now = (Button)w.FindName("CloudNow");
        var note = (TextBlock)w.FindName("CloudStatus");
        Check(!now.IsEnabled && !File.Exists(preference), "sync is a separate opt-in in the launched journal");
        ReminderLink(main);
        SyncPage(delegate { Click(w,"CloudToggle"); },delegate(Window page)
        {
            Check(!Tagged<CheckBox>(page,"WorkoutSyncToggle").IsEnabled &&
                Tagged<TextBlock>(page,"WorkoutSyncMode").Text.Contains("Connect a cloud") &&
                !File.Exists(preference), "no cloud configured; no implicit enable or upload");
        });
        object editor = typeof(MainWindow).GetField("_workoutEditor",Private).GetValue(main);
        var cloud = new SyntheticCloud();
        cloud.Add(10,83);
        cloud.Provide(editor);
        FieldInfo running = editor.GetType().GetField("running",Private);
        Action wait = delegate { PumpUntil(() => running.GetValue(editor) == null); w.UpdateLayout(); };
        SetCloud(w,false);
        Check(!now.IsEnabled && !File.Exists(preference) && cloud.Uploads == 0, "declining connection sends nothing");
        Check(copies().Length == 0, "no local import copy before consent");
        Click(w,"WorkoutTab"); Click(w,"AddSetButton"); Click(w,"CloudTab");
        SetCloud(w,true); wait();
        Trace("synthetic connection: status=" + note.Text + ", enabled=" + now.IsEnabled +
            ", consent=" + File.Exists(preference) + ", sent=" + cloud.Uploads + ", inventory=" + cloud.Items.Count);
        Check(now.IsEnabled && note.Text == "Journal synchronized." && File.Exists(preference) &&
            File.ReadAllText(FilePath).Contains("Remote-A") && File.ReadAllText(FilePath).Contains("Synthetic-A") &&
            cloud.Uploads == 15 && cloud.Items.Count == 16, "opt-in merges both histories through the real journal window");
        Click(w,"WorkoutTab");
        Check(Cell(w,0,4).Text == "" && Kg(w,0,4).Text == "", "sync preserves an extra empty paired set");
        Click(w,"CloudTab");
        Click(w,"CloudNow"); wait();
        Check(cloud.Uploads == 15, "manual exchange is idempotent");
        Check(copies().Length == 1 && File.ReadAllBytes(copies()[0]).SequenceEqual(original),
            "first WPF import retains exact local journal once across manual sync");
        cloud.Add(11,89); cloud.Add(12,0);
        Click(w,"CloudNow"); wait();
        ListBox versions = (ListBox)w.FindName("CloudVariants");
        Check(versions.IsVisible && versions.Items.Count == 2 && Shows(versions,"Remote-A") && Shows(versions,"Deleted workout") &&
            !((Button)w.FindName("CloudResolve")).IsEnabled, "conflict shows edit and deletion without preselecting a winner");
        versions.SelectedIndex = 0; Drain();
        Answer(delegate { Click(w,"CloudResolve"); },true); wait();
        Check(!versions.IsVisible && cloud.Uploads == 16 && File.ReadAllText(FilePath).Contains("\"reps\":89") &&
            File.ReadAllText(FilePath).Contains("\"future\""), "explicit resolution retains the chosen workout and unknown fields");

        cloud.Offline = true;
        Click(w,"HistoryTab"); Click(w,"NewButton"); Cell(w,0,0).Text = "Offline-X"; Cell(w,0,1).Text = "97";
        Click(w,"SaveButton"); wait(); Click(w,"CloudTab");
        Check(File.ReadAllText(FilePath).Contains("Offline-X") && note.Text.Contains("Sync incomplete") &&
            !note.Text.Contains("synthetic-offline") && now.IsEnabled && cloud.Uploads == 16,
            "offline save remains local, reports safe error and does not disconnect");
        cloud.Offline = false;
        Click(w,"CloudNow"); wait();
        Check(cloud.Uploads == 17 && cloud.Items.Values.Any(x => x.Contains("Offline-X")), "retry posts only the saved offline workout");

        string saved = File.ReadAllText(FilePath);
        cloud.Block(); Click(w,"CloudNow"); PumpUntil(() => cloud.Entered.WaitOne(0));
        Click(w,"WorkoutTab"); Cell(w,0,0).Text = "Unsaved-X";
        cloud.Proceed.Set(); wait();
        Check(Cell(w,0,0).Text == "Unsaved-X" && File.ReadAllText(FilePath) == saved && cloud.Uploads == 17,
            "in-flight sync result cannot overwrite a draft");
        Answer(delegate { Click(w,"CancelButton"); },true); wait();
        Click(w,"CloudTab"); cloud.Block(); Click(w,"CloudNow"); PumpUntil(() => cloud.Entered.WaitOne(0));
        cloud.Switched = true; cloud.Proceed.Set(); wait();
        Check(note.Text.Contains("Cloud changed") && now.IsEnabled && File.ReadAllText(FilePath) == saved && cloud.Uploads == 17,
            "account change aborts an in-flight pass without toggling opt-in");
        SetCloud(w,null);
        Check(!now.IsEnabled && File.ReadAllText(FilePath) == saved && cloud.Items.Count == 20,
            "explicit opt-out preserves both histories");
        Check(copies().Length == 1 && File.ReadAllBytes(copies()[0]).SequenceEqual(original),
            "resolution, offline edit, retry and disconnect retain the first copy");
        string archive = Path.Combine(Folder,"after-sync.zip");
        BackupStore.ExportAll(archive,Read(),new ReminderDocument());
        using (ZipArchive zip = new ZipArchive(File.OpenRead(archive),ZipArchiveMode.Read))
            Check(zip.GetEntry("apps.json") != null && zip.Entries.All(entry =>
                entry.FullName.IndexOf("journal",StringComparison.OrdinalIgnoreCase) < 0 &&
                entry.FullName.IndexOf("before-sync-",StringComparison.OrdinalIgnoreCase) < 0 &&
                entry.Name.IndexOf("cloud-",StringComparison.OrdinalIgnoreCase) != 0),
                "ordinary profile ZIP excludes the journal, cloud state and local import copy");
        cloud.Entered.Close(); cloud.Proceed.Close();
    }

    // A clean process and a separate temporary profile. The exact journal bytes
    // below came from the beta.15 serializer at 2ea7e9c, using synthetic data.
    private static void UpgradeFromBeta15()
    {
        Trace("beta.15 profile: one workout, one reminder, timer widget beside a retired GIF");
        ru = false;
        string folder = Path.GetDirectoryName(FilePath);
        Directory.CreateDirectory(folder);
        const string legacy = @"{""schemaVersion"":1,""exercises"":[{""id"":""b11e51cc-a73b-47e1-b264-78970bb0857e"",""name"":""Test W""}],""workouts"":[{""id"":""22bbbf66-27a4-47cc-9c42-5d90182c1c42"",""localDate"":""2026-02-01"",""updatedAtUtc"":""2026-02-01T07:00:00.000Z"",""entries"":[{""exerciseId"":""b11e51cc-a73b-47e1-b264-78970bb0857e"",""nameAtTime"":""Test W"",""sets"":[{""reps"":9,""weightGrams"":1500}]}],""restSeconds"":75}]}";
        byte[] source = new System.Text.UTF8Encoding(false).GetBytes(legacy);
        File.WriteAllBytes(FilePath,source);
        var config = new AppConfig { ShowWorkoutJournal = true, InterfaceLanguage = "en-US",
            ShowWeather = false, ShowNetwork = false, MinimizeToTray = false, CloseToTray = false,
            AutomaticBackupsEnabled = false, RdpKeepAwake = false, AutoCheckUpdatesAtStartup = false,
            AutoCheckCoreUpdates = false, AutoCheckPluginUpdates = false, CheckBetaUpdates = true,
            CountdownDurationSeconds = 253, GroupingEnabled = true, GroupLayoutMode = "canvas" };
        config.Groups.Add("Synthetic group");
        ConfigStore.Save(config);
        File.WriteAllText(Path.Combine(Folder,"plugins-settings.json"),
            @"{""version"":1,""widgetGroups"":[{""number"":7,""title"":""Timers"",""zone"":""middle-right"",""order"":2,""widgets"":[
            {""pluginId"":""appshelf.core"",""widgetId"":""gif"",""builtIn"":true,""version"":""1.0.0"",""title"":""GIF"",""size"":""half-horizontal"",""row"":0,""column"":0},
            {""pluginId"":""appshelf.core"",""widgetId"":""countdown"",""builtIn"":true,""version"":""1.0.0"",""title"":""Countdown"",""size"":""half-horizontal"",""row"":1,""column"":0}]}]}");
        Check(ReminderStore.FilePath == Path.Combine(Folder,"reminders.json"),"isolated reminder file for upgrade");
        var reminders = new ReminderDocument { HistoryStartedLocal = ReminderStore.ToValue(DateTime.Today.AddDays(-1)) };
        reminders.Reminders.Add(new ReminderItem { Id = "synthetic-daily", Title = "Synthetic daily",
            Active = true, Repeat = "daily", DueLocal = ReminderStore.ToValue(DateTime.Today.AddDays(10).AddHours(9)) });
        ReminderStore.Save(reminders);
        byte[] priorReminders = File.ReadAllBytes(ReminderStore.FilePath);
        MainWindow main = Start();
        Window w = Open(main);
        Click(w,"HistoryTab");
        Check(((ListBox)w.FindName("HistoryList")).Items.Count == 1 && History(w,"edit","Test W").IsVisible &&
            File.ReadAllBytes(FilePath).SequenceEqual(source) && !File.Exists(Path.Combine(folder,"cloud-v1.json")),
            "upgrade: exact beta.15 journal opens via the launcher with sync still off");
        var cloud = new SyntheticCloud();
        cloud.Add(10,83);
        object editor = typeof(MainWindow).GetField("_workoutEditor",Private).GetValue(main);
        cloud.Provide(editor);
        FieldInfo running = editor.GetType().GetField("running",Private);
        Click(w,"CloudTab");
        SetCloud(w,true);
        PumpUntil(() => running.GetValue(editor) == null);
        Check(((TextBlock)w.FindName("CloudStatus")).Text == "Journal synchronized." && cloud.Uploads == 1 &&
            cloud.Items.Count == 2 && cloud.Items.Values.Any(x => x.Contains("22bbbf66-27a4-47cc-9c42-5d90182c1c42") &&
            x.Contains("b11e51cc-a73b-47e1-b264-78970bb0857e") && x.Contains("\"restSeconds\":75")),
            "upgrade: exact legacy workout and exercise UUIDs and rest uploaded once to the test endpoint");
        Click(w,"CloudNow"); PumpUntil(() => running.GetValue(editor) == null);
        SetCloud(w,null); w.Close(); main.Close(); Drain();
        main = Start(); w = Open(main); Click(w,"HistoryTab");
        Check(((ListBox)w.FindName("HistoryList")).Items.Count == 2 && History(w,"edit","Remote-A").IsVisible &&
            cloud.Uploads == 1 && File.ReadAllBytes(Directory.GetFiles(folder,"before-sync-*.json").Single()).SequenceEqual(source),
            "upgrade: both workouts and one immutable pre-import copy after repeat, disconnect and restart");
        Click(History(w,"edit","Test W")); Drain();
        Check(Cell(w,0,1).Text == "9" && Kg(w,0,1).Text == "1.5" &&
            ((TextBox)w.FindName("RestEditor")).Text == "1:15","upgrade: legacy set, weight and rest in the editor");
        object widgets = typeof(MainWindow).GetField("_pluginWidgets",Private).GetValue(main);
        MethodInfo contains = widgets.GetType().GetMethod("Contains",Private);
        AppConfig after = Read();
        Check((bool)contains.Invoke(widgets,new object[] {"@core","countdown"}) &&
            !(bool)contains.Invoke(widgets,new object[] {"@core","gif"}) &&
            after.WidgetGroups.Single().Widgets.Any(p => p.BuiltIn && p.WidgetId == "countdown" && p.Row == 1) &&
            after.ShowWorkoutJournal && after.CheckBetaUpdates && after.CountdownDurationSeconds == 253 &&
            after.Groups.Contains("Synthetic group") && File.ReadAllBytes(ReminderStore.FilePath).SequenceEqual(priorReminders),
            "upgrade: timer widget, group, settings and unrelated daily reminder survive; no built-in GIF");
        w.Close(); Drain();
        ClosedJournalSync(main,cloud);
        main.Close(); cloud.Entered.Close(); cloud.Proceed.Close();
    }

    private static void RemoveSetFromMenu(Window w, int row, int column, bool only = false)
    {
        TextBox box = Cell(w,row,column);
        var menu = box.ContextMenu;
        Check(menu != null && Object.ReferenceEquals(menu,Cell(w,row,column == 1 ? 2 : 1).ContextMenu) &&
            AutomationProperties.GetHelpText(box).Contains("Ctrl+Shift+Delete"), "sets share one discoverable WPF context menu");
        menu.PlacementTarget = box;
        menu.IsOpen = true; Drain();
        var item = menu.Items.OfType<MenuItem>().Single(x => Object.Equals(x.Tag,"WorkoutRemoveSet"));
        Check(menu.IsOpen && item.IsEnabled && item.InputGestureText == "Ctrl+Shift+Delete" &&
            (string)item.Header == (only ? T("Удалить подход и строку упражнения","Remove set and exercise row") : T("Удалить подход","Remove set")) &&
            menu.Items.OfType<MenuItem>().Any(x => x.Command == System.Windows.Input.ApplicationCommands.Copy),
            "actual menu explains removal and keeps normal text commands");
        // Exercise the framework PreviewClick, close and deferred Click sequence.
        typeof(MenuItem).GetMethod("OnClick",Private).Invoke(item,null);
        Drain(); w.UpdateLayout();
    }

    private static void CheckSetEditing(Window w)
    {
        Trace("specific set removal, cancellation and progress");
        Click(w,"HistoryTab");
        Click(History(w,"edit","23")); Drain();
        string before = File.ReadAllText(FilePath);
        RemoveSetFromMenu(w,0,2);
        Check(Cell(w,0,1).Text == "23" && Cell(w,0,2).Text == "41" && Cell(w,0,3).Text == "43" &&
            Cell(w,0,4).Text == "" && Kg(w,0,1).Text == "2.345" && Kg(w,0,2).Text == "4.125" &&
            Kg(w,0,3).Text == "4.125" && Kg(w,0,4).Text == "" &&
            Cell(w,1,1).Text == "29" && Cell(w,1,2).Text == "37" && File.ReadAllText(FilePath) == before,
            "middle removal shifts same row only and does not save");
        Answer(delegate { Click(w,"CancelButton"); },true);
        Click(w,"HistoryTab"); Click(History(w,"edit","23")); Drain();
        Check(Cell(w,0,2).Text == "31" && File.ReadAllText(FilePath) == before, "cancel restores the entire saved set sequence");

        Click(w,"HistoryTab"); Click(w,"NewButton");
        Cell(w,0,0).Text = "Temporary set-only exercise"; Cell(w,0,1).Text = "17";
        RemoveSetFromMenu(w,0,1,true);
        Check(Cell(w,0,0).Text == "" && Cell(w,0,1).Text == "", "last set removed the unsaved row");
        Click(w,"SaveButton");
        Check(File.ReadAllText(FilePath) == before, "empty draft cannot erase the saved history or create a workout");
        Cell(w,0,0).Text = "Synthetic set editor";
        Cell(w,0,1).Text = "4"; Cell(w,0,2).Text = "12"; Cell(w,0,3).Text = "6";
        Click(w,"SaveButton");
        Button saved = History(w,"edit","Synthetic set editor");
        var idProperty = saved.DataContext.GetType().GetProperty("Id");
        string id = (string)idProperty.GetValue(saved.DataContext,null);
        Click(saved); Drain();
        RemoveSetFromMenu(w,0,2);
        Check(Cell(w,0,1).Text == "4" && Cell(w,0,2).Text == "6" && Cell(w,0,3).Text == "",
            "saved record is editable without manual cramming or shifting");
        Click(w,"SaveButton");
        Check((string)idProperty.GetValue(History(w,"edit","Synthetic set editor").DataContext,null) == id,
            "saving after set removal retains the original workout UUID");
        Click(w,"ProgressTab");
        var selector = (ComboBox)w.FindName("ProgressExercise");
        selector.SelectedItem = selector.Items.Cast<object>().Single(x => Convert.ToString(x) == "Synthetic set editor"); Drain();
        Check(Shows((Panel)w.FindName("ProgressBars"),"10"), "progress is recomputed from the saved surviving approaches");
        Click(w,"HistoryTab");
        Answer(delegate { Click(History(w,"delete","Synthetic set editor")); },true);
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
        ReminderLink(main);
        Check(!Directory.Exists(Path.GetDirectoryName(FilePath)), "disabled journal settings do not touch storage");
        Change(main, true, false, null);
        Check(!Read().ShowWorkoutJournal && Command(main).Visibility == Visibility.Collapsed, "settings cancel has no effect");
        Change(main, true, true, null);
        Check(Read().ShowWorkoutJournal && Read().ShowCollections == false && !File.Exists(FilePath),
            "enabled only after save; Collections left unchanged; no implicit training");
        Window w = Open(main);
        Check(w == Open(main) && Cell(w, 0, 0).Text == "" && !((Button)w.FindName("RepeatButton")).IsEnabled,
            "one empty journal window; no old data imported");
        BitmapSource mark = ((Image)w.FindName("JournalMark")).Source as BitmapSource;
        Check(mark != null && mark.PixelWidth == 480 && mark.PixelHeight == 256 && mark.IsFrozen,
            "original Tabata mark loaded from the executable");
        TextBox rest = (TextBox)w.FindName("RestEditor");
        Check(rest.IsVisible && rest.Text == "" && (string)rest.Tag == "мин:сек", "rest is optional on a blank workout");
        Click(w, "ProgressTab");
        Check(((TextBlock)w.FindName("ProgressEmpty")).IsVisible &&
            ((TextBlock)w.FindName("ProgressEmpty")).Text.Contains("нет сохранённых") &&
            !((ComboBox)w.FindName("ProgressExercise")).IsVisible && !File.Exists(FilePath), "empty progress creates no journal");
        Click(w, "WorkoutTab");
        Cell(w, 0, 0).Text = "Synthetic-A";
        Cell(w, 0, 1).Text = "23"; Kg(w, 0, 1).Text = "2,345";
        Click(Visual<Button>((Grid)w.FindName("Table")).Single(b => (b.Tag as string) == "workout-add-set-0"));
        Check(Cell(w, 0, 2).IsKeyboardFocused && Kg(w, 0, 2).Text == "2,345",
            "append after only one set reuses the next pair without a gap");
        Cell(w, 0, 2).Text = "31";
        Kg(w, 0, 2).Text = "3,25";
        Cell(w, 1, 0).Text = "Synthetic-B"; Cell(w, 1, 2).Text = "37";
        Click(w, "SaveButton");
        Check(!File.Exists(FilePath), "gap rejected through real save button");
        Cell(w, 1, 1).Text = "29";
        Cell(w, 0, 3).Text = "41";
        Check(Kg(w, 0, 3).Text == "3,25", "direct entry into a new pair also suggests the preceding weight");
        Kg(w, 0, 3).Text = "4,125";
        TabFrom(Cell(w, 0, 1), Kg(w, 0, 1));
        TabFrom(Kg(w, 0, 1), Cell(w, 0, 2));
        Button rowAppend = Visual<Button>((Grid)w.FindName("Table")).Single(b => (b.Tag as string) == "workout-add-set-0");
        Click(rowAppend);
        Check(Kg(w, 0, 4).Text == "4,125" && Cell(w, 0, 4).Text == "" && Cell(w, 0, 4).IsKeyboardFocused,
            "per-row append inherits the immediately preceding load and focuses repetitions");
        Click(w, "AddRowButton");
        Check(Kg(w, 0, 1).Text == "2,345" && Kg(w, 0, 2).Text == "3,25" && Kg(w, 4, 3).Text == "",
            "adding a set or an exercise does not flatten or copy unrelated sets");
        Cell(w, 0, 4).Text = "43";
        Compact(w);
        ((TextBox)w.FindName("DayEditor")).Text = "not-a-date";
        Click(w, "SaveButton");
        Check(!File.Exists(FilePath), "invalid date cannot silently default");
        ((TextBox)w.FindName("DayEditor")).Text = "2021-02-14";
        rest.Text = "1:61"; Click(w, "SaveButton");
        Check(!File.Exists(FilePath) && ((TextBlock)w.FindName("Status")).Text.Contains("мин:сек"), "invalid rest cannot silently default");
        rest.Text = "1:30";
        Click(w, "SaveButton");
        string original = File.ReadAllText(FilePath);
        Check(original.Contains("\"weightGrams\":2345") && original.Contains("\"weightGrams\":null") &&
            History(w, "edit", "23").IsVisible, "workout saved to local history");
        Check(original.Contains("\"restSeconds\":90") && Shows((ListBox)w.FindName("HistoryList"), "Отдых: 1:30"),
            "rest shown in saved history in minutes and seconds");
        Click(w, "ProgressTab");
        Check(((TextBlock)w.FindName("ProgressCount")).Text.EndsWith(": 0") &&
            ((TextBlock)w.FindName("ProgressEmpty")).Text.Contains("30 дней") &&
            !((Panel)w.FindName("ProgressBars")).IsVisible, "old exercise has an explicit empty-period message");
        Click(w, "WorkoutTab");
        Click(w, "RepeatButton");
        Check(rest.Text == "1:30", "repeat includes rest in editable draft");
        Click(w, "ProgressTab");
        Check(((TextBlock)w.FindName("ProgressCount")).Text.EndsWith(": 0") && File.ReadAllText(FilePath) == original,
            "repeat stays unsaved and does not change progress");
        Click(w, "WorkoutTab");
        Check(Cell(w, 0, 4).Text == "43" && Kg(w, 0, 1).Text == "2,345" && Kg(w, 0, 2).Text == "3,25" &&
            Kg(w, 0, 4).Text == "4,125" &&
            File.ReadAllText(FilePath) == original, "repeat includes reps and weight without saving");
        Cell(w, 0, 1).Text = "47";
        Answer(delegate { Click(w, "CancelButton"); }, false);
        Check(Cell(w, 0, 1).Text == "47", "declined discard preserves draft");
        Click(w, "SaveButton");
        Check(History(w, "edit", "47").IsVisible && History(w, "edit", "23").IsVisible,
            "edited copy leaves the original intact");
        CheckProgress(w);
        Click(History(w, "edit", "47")); Drain();
        Check(rest.Text == "1:30", "rest opens with exact history record");
        rest.Text = "2:05";
        Cell(w, 0, 1).Text = "53"; Kg(w, 0, 2).Text = "12.125"; Click(w, "SaveButton");
        Check(History(w, "edit", "53").IsVisible, "edit exact entry in history");
        Click(History(w, "edit", "53")); Drain();
        Check(Kg(w, 0, 1).Text == "2,345" && Kg(w, 0, 2).Text == "12,125" && Kg(w, 0, 3).Text == "4,125",
            "one saved edit changes only the chosen set weight");
        Click(w, "HistoryTab");
        Check(Shows((ListBox)w.FindName("HistoryList"), "Отдых: 2:05") && Shows((ListBox)w.FindName("HistoryList"), "Отдых: 1:30"),
            "edited copy has independent rest");
        Click(w, "ProgressTab");
        Check(Shows((Panel)w.FindName("ProgressBars"), "168"), "saved edit refreshes progress");
        Click(w, "HistoryTab");
        Answer(delegate { Click(History(w, "delete", "53")); }, false);
        Check(History(w, "edit", "53").IsVisible, "delete declined");
        Answer(delegate { Click(History(w, "delete", "53")); }, true);
        Check(((ListBox)w.FindName("HistoryList")).Items.Count == 1, "delete confirmed");
        Click(w, "ProgressTab");
        Check(((Panel)w.FindName("ProgressBars")).Children.Count == 0 && ((ListBox)w.FindName("ProgressDetails")).Items.Count == 0 &&
            ((TextBlock)w.FindName("ProgressEmpty")).IsVisible, "no stale points or details after history changes");
        Click(w, "HistoryTab");
        Click(w, "NewButton");
        w.Width = 720; w.Height = 460; w.UpdateLayout();
        Check(((Button)w.FindName("SaveButton")).IsVisible &&
            ((ScrollViewer)w.FindName("TableScroll")).ViewportHeight > 30, "compact window keeps editor and actions");
        Check(rest.Text == "", "new session resets rest");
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
        Check(Kg(w, 0, 1).Text == "2.345" && Kg(w, 0, 2).Text == "3.25" && Cell(w, 0, 1).Text == "23", "restart and language change preserve results");
        Check(((TextBox)w.FindName("RestEditor")).Text == "1:30" && ((TextBlock)w.FindName("RestLabel")).Text == "Rest between sets",
            "restart and language change preserve optional rest");
        CheckSetEditing(w);
        SameDay(w);
        DenseChart(w);
        ProviderPaths();
        CloudRoute(main, w);
        w.Close(); main.Close();
    }

    private static void ConfirmCatalogLink(Window editor, bool unlink)
    {
        Click(editor, "HistoryTab");
        Modal(delegate { Click(editor, "ExerciseCatalogButton"); }, delegate(Window dialog)
        {
            var source = Tagged<ComboBox>(dialog, "ExerciseAliasSource");
            source.SelectedItem = source.Items.Cast<object>().Single(x => Convert.ToString(x).StartsWith("Synthetic  row · "));
            if (!unlink)
            {
                var target = Tagged<ComboBox>(dialog, "ExerciseAliasTarget");
                target.SelectedItem = target.Items.Cast<object>().Single(x => Convert.ToString(x).StartsWith("Synthetic row · "));
            }
            Button apply = Tagged<Button>(dialog, unlink ? "ExerciseAliasUnlink" : "ExerciseAliasLink");
            Check(apply.IsEnabled, "actual exercise catalog accepts the exact chosen row");
            Answer(delegate { Click(apply); }, true);
            Click(Caption(dialog, "Close"));
        }, "Exercise catalog");
    }

    private static void CatalogAliases()
    {
        string path = Path.Combine(Folder, "exercise-alias-ui");
        typeof(ConfigStore).GetMethod("UseDataDirectory", Static).Invoke(null, new object[] { path });
        string journal = Path.Combine(path, "WorkoutJournal", "journal.json");
        string recovery = Path.Combine(path, "WorkoutJournal", "before-exercise-aliases-v1.json");
        ru = false;
        ConfigStore.Save(new AppConfig { InterfaceLanguage = "en-US", ShowWorkoutJournal = true,
            ShowWeather = false, ShowNetwork = false, AutomaticBackupsEnabled = false,
            MinimizeToTray = false, CloseToTray = false, RdpKeepAwake = false });
        MainWindow main = Start();
        Window w = Open(main);
        Cell(w,0,0).Text = "Synthetic  row"; Cell(w,0,1).Text = "5"; Click(w,"SaveButton");
        Click(w,"NewButton"); Cell(w,0,0).Text = "Synthetic row"; Cell(w,0,1).Text = "7"; Click(w,"SaveButton");
        Click(w,"ProgressTab");
        Check(((ComboBox)w.FindName("ProgressExercise")).Items.Count == 2,
            "two different IDs with the same normalized name remain separate in the actual chart");
        byte[] original = File.ReadAllBytes(journal);
        ConfirmCatalogLink(w, false);
        Click(w,"ProgressTab");
        Check(((ComboBox)w.FindName("ProgressExercise")).Items.Count == 1 &&
            Shows((Panel)w.FindName("ProgressBars"),"12") && ((ListBox)w.FindName("ProgressDetails")).Items.Count == 2,
            "a confirmed alias combines progress but leaves both actual workouts");
        Check(File.ReadAllBytes(journal).SequenceEqual(original) && File.ReadAllBytes(recovery).SequenceEqual(original),
            "catalog operation is durable metadata, with a verified exact journal backup");
        w.Close(); Drain(); w = Open(main); Click(w,"ProgressTab");
        Check(((ComboBox)w.FindName("ProgressExercise")).Items.Count == 1 &&
            Shows((Panel)w.FindName("ProgressBars"),"12"), "reopening the journal does not resurrect the old duplicate");
        ConfirmCatalogLink(w, true);
        Click(w,"ProgressTab");
        Check(((ComboBox)w.FindName("ProgressExercise")).Items.Count == 2 &&
            File.ReadAllBytes(journal).SequenceEqual(original), "explicit unlink restores separate identities without touching either training");
        w.Close(); main.Close(); Drain();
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
    private static int Main(string[] args)
    {
        using (var watchdog = new System.Threading.Timer(delegate { Fail("probe exceeded 120 seconds"); }, null, 120000, -1))
        {
            try
            {
                if (args.Length == 3 && (args[0] == "--diary-upgrade-seed" || args[0] == "--diary-upgrade-verify") &&
                    (args[2] == "2.36.0-beta.8" || args[2] == "2.36.0-beta.9"))
                {
                    Folder = HostedUpgradeProfile(args[1]);
                    Run(false, args[0], args[2]);
                }
                else if (args.Length == 2 && (args[0] == "--weights-seed" || args[0] == "--weights-verify" ||
                    args[0] == "--weights-peer" || args[0] == "--weights-return"))
                {
                    Folder = HostedUpgradeProfile(args[1]);
                    if (args[0] == "--weights-peer")
                    {
                        Folder = Path.Combine(Path.GetDirectoryName(Folder), "legacy-peer");
                        if (Directory.Exists(Folder)) throw new IOException("Peer profile must be fresh.");
                    }
                    Run(false, null, null, args[0]);
                }
                else
                {
                    if (args.Length != 0 && (args.Length != 1 || args[0] != "--beta15")) throw new ArgumentException();
                    Run(args.Length == 1);
                }
                return 0;
            }
            catch (Exception ex) { Fail(ex.ToString()); return 1; }
        }
    }

    private static void Run(bool upgrade, string combinedPhase = null, string baseline = null, string weights = null)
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
        if (weights != null)
        {
            if (weights == "--weights-peer" || weights == "--weights-return")
                PerSetPeer(weights == "--weights-peer");
            else PerSetUpgrade(weights == "--weights-seed");
            // Assertions read flushed files from production Save/Sync. End this
            // isolated probe without WPF shutdown callbacks, to prove the next
            // process reads disk state rather than a close-time save.
            stall.Stop();
            Console.WriteLine("PASS AppShelf pinned previous release mixed-weight " + weights + ": " + passed + " checks.");
            Console.Out.Flush();
            Environment.Exit(0);
            return;
        }
        if (combinedPhase != null) RunCombinedDiary(combinedPhase, baseline);
        else if (upgrade) UpgradeFromBeta15(); else { Exercise(); CatalogAliases(); }
        if (combinedPhase != null) Trace("application shutdown after verified " + baseline + " " + combinedPhase);
        app.Shutdown();
        stall.Stop();
        Console.WriteLine((combinedPhase != null ? "PASS AppShelf pinned " + baseline + " diary " + combinedPhase + ": " :
            upgrade ? "PASS AppShelf beta.15 profile upgrade: " :
            "PASS AppShelf Workout Journal Windows route: ") + passed + " checks.");
    }
}
