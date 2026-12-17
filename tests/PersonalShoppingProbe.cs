// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using AppShelf.Shopping;

internal static class PersonalShoppingProbe
{
    private static void Check(bool success) { if (!success) throw new Exception("Shopping assertion failed"); }
    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject
    {
        return Find<T>(root, x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == id);
    }
    private static T Find<T>(DependencyObject root, Predicate<T> test) where T : DependencyObject
    {
        var element = root as T;
        if (element != null && test(element)) return element;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var item = Find<T>(VisualTreeHelper.GetChild(root, i), test);
            if (item != null) return item;
        }
        return null;
    }
    private static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        CaptureVisual((FrameworkElement)window.Content, name, window is PersonalWindow);
    }
    private static void CaptureVisual(FrameworkElement content, string name, bool opaque = false)
    {
        var output = Environment.GetEnvironmentVariable("APPSHELF_SHOPPING_CI_IMAGES");
        if (String.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        content.UpdateLayout();
        var target = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        target.Render(content);
        var corner = new byte[4];
        target.CopyPixels(new Int32Rect(1, 1, 1, 1), corner, 4, 0);
        if (opaque) Check(corner[3] == 255);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(target));
        using (var bytes = File.Create(Path.Combine(output, name + ".png")))
            png.Save(bytes);
    }
    private sealed class SyncFolder : IShoppingFolderV2
    {
        internal readonly System.Threading.ManualResetEventSlim Entered = new System.Threading.ManualResetEventSlim();
        internal readonly System.Threading.ManualResetEventSlim Release = new System.Threading.ManualResetEventSlim();
        private readonly System.Collections.Generic.Dictionary<string, byte[]> files =
            new System.Collections.Generic.Dictionary<string, byte[]>();
        private readonly string space;
        private readonly bool rejectWrites;
        internal SyncFolder(string space, bool rejectWrites = false) { this.space = space; this.rejectWrites = rejectWrites; }
        public bool IsCurrent() { return true; }
        public string ReadConfirmedParentSpace()
        {
            Entered.Set();
            if (!Release.Wait(10000)) throw new IOException("Fake transfer not released");
            return space;
        }
        public void Open(bool allowFolderCreation) { }
        public System.Collections.Generic.IList<string> Inventory() { return files.Keys.ToList(); }
        public byte[] Read(string name, int maxBytes) { return files[name]; }
        public bool CreateIfAbsent(string name, byte[] body)
        {
            if (rejectWrites || files.ContainsKey(name)) return false;
            files.Add(name, body);
            return true;
        }
    }

    private static void AutomaticSync(string profile)
    {
        var store = new PersonalLists(Path.Combine(profile, "automatic"));
        var space = PersonalLists.Identity();
        var proof = new string('a', 64);
        var folder = new SyncFolder(space);
        using (var done = new System.Threading.ManualResetEventSlim())
        using (var sync = new SyncCoordinator(store, () => new ShoppingSession(space, proof, folder), () => true))
        {
            sync.Changed += state => { if (state == "done") done.Set(); };
            sync.Request();
            Check(!folder.Entered.Wait(850));
            store.Change(b => b.Lists.Add(new LocalList { Id = PersonalLists.Identity(), Title = "Before" }));
            store.ChangeSync(b => JournalLocal.Bind(b, space, proof));
            sync.Request();
            Check(folder.Entered.Wait(5000));
            store.Change(b => b.Lists[0].Title = "During");
            sync.Request();
            sync.Request();
            folder.Release.Set();
            Check(done.Wait(10000));
            var after = store.Snapshot();
            Check(after.Lists[0].Title == "During" && after.Link.Events.Count == 2 &&
                after.Link.Events.All(e => e.Confirmed));
        }
        folder.Release.Dispose();
        folder.Entered.Dispose();
    }

    private static void CaptureCloudMenu(PersonalWindow window, Button button, string expected, string name)
    {
        Check(((string)button.ToolTip).Contains(expected));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var menu = button.ContextMenu;
        Check(menu != null && menu.IsOpen);
        Check(menu.Items.OfType<MenuItem>().Any(x => (x.Header as string ?? "").Contains(expected)));
        CaptureVisual(menu, name);
        menu.IsOpen = false;
        window.Dispatcher.Invoke(new Action(delegate { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static void LiveCloudStates(string profile, bool rejectWrites)
    {
        string dir = Path.Combine(profile, rejectWrites ? "cloud-refused-ui" : "cloud-success-ui");
        var store = new PersonalLists(dir);
        var space = PersonalLists.Identity();
        var proof = new string('b', 64);
        var folder = new SyncFolder(space, rejectWrites);
        store.Change(b => b.Lists.Add(new LocalList { Id = PersonalLists.Identity(), Title = "Продукты" }));
        store.ChangeSync(b => JournalLocal.Bind(b, space, proof));
        Func<ShoppingSession> capture = () => new ShoppingSession(space, proof, folder);
        using (var finished = new System.Threading.ManualResetEventSlim())
        using (var coordinator = new SyncCoordinator(store, capture, () => true))
        {
            var window = new PersonalWindow(dir, false, false, null, capture, coordinator, null, () => "WebDAV");
            string terminal = rejectWrites ? "retry" : "done";
            coordinator.Changed += state => { if (state == terminal) finished.Set(); };
            window.Show(); window.UpdateLayout();
            var button = ById<Button>(window, "Shopping.Cloud");
            try
            {
                Check(button != null && !((string)button.ToolTip).Contains("синхронизированы"));
                coordinator.Request();
                Check(folder.Entered.Wait(5000));
                window.Dispatcher.Invoke(new Action(delegate { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if (!rejectWrites)
                    CaptureCloudMenu(window, button, "Синхронизация выполняется", "06-cloud-running-dark");
                folder.Release.Set();
                Check(finished.Wait(5000));
                window.Dispatcher.Invoke(new Action(delegate { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var linked = store.Snapshot();
                Check(linked.Link.Enabled && linked.Lists.Single().Title == "Продукты");
                Check(linked.Link.Events.Any() && linked.Link.Events.All(e => e.Confirmed != rejectWrites));
                if (rejectWrites) Check(folder.Inventory().Count == 0);
                CaptureCloudMenu(window, button, rejectWrites ? "Облако не подтвердило безопасную запись" : "Списки синхронизированы",
                    rejectWrites ? "08-cloud-refused-dark" : "07-cloud-success-dark");
            }
            finally
            {
                folder.Release.Set();
                window.Close();
            }
        }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        AutomaticSync(args[0]);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        LiveCloudStates(args[0], false);
        LiveCloudStates(args[0], true);
        var store = new PersonalLists(args[0]);
        Check(store.Snapshot().Lists.Count == 0);

        {
            var empty = new PersonalWindow(args[0], false, false);
            empty.Show(); empty.UpdateLayout();
            Check(ById<Button>(empty, "Shopping.NewList") != null);
            var input = ById<TextBox>(empty, "Shopping.QuickName");
            Check(input == null || !input.IsVisible);
            Capture(empty, "01-empty-dark");
            Exception dialogFailure = null;
            empty.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(delegate {
                var dialog = app.Windows.Cast<Window>().FirstOrDefault(x => x.Owner == empty);
                try {
                    Check(dialog != null && dialog.IsVisible);
                    var field = ById<TextBox>(dialog, "Shopping.DialogName");
                    var accept = ById<Button>(dialog, "Shopping.DialogAccept");
                    Check(field != null && accept != null && accept.IsDefault);
                    Capture(dialog, "02-create-dark");
                } catch (Exception failure) { dialogFailure = failure; }
                finally { if (dialog != null) dialog.Close(); }
            }));
            ById<Button>(empty, "Shopping.NewList").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (dialogFailure != null) throw dialogFailure;
            Check(store.Snapshot().Lists.Count == 0);
            empty.Close();
        }
        store.Change(b => {
            var a = new LocalList { Id = PersonalLists.Identity(), Title = "Week", Collapsed = true };
            var c = new LocalList { Id = PersonalLists.Identity(), Title = "Home" };
            a.Items.Add(new LocalItem { Id = PersonalLists.Identity(), Title = "Milk", Quantity = "2,5 кг" });
            a.Items.Add(new LocalItem { Id = PersonalLists.Identity(), Title = "Bread", Quantity = "" });
            PersonalLists.Move(a.Items, a.Items[1], a.Items[0], false);
            b.Lists.Add(a); b.Lists.Add(c); b.SelectedId = a.Id;
            PersonalLists.Move(b.Lists, c, a, false);
        });
        var reopened = new PersonalLists(args[0]).Snapshot();
        Check(reopened.Lists[0].Title == "Home" && reopened.Lists[1].Collapsed &&
            reopened.Lists[1].Id == reopened.SelectedId && reopened.Lists[1].Items[0].Title == "Bread");
        var w = new PersonalWindow(args[0], true, true, delegate { return false; }, () => null);
        w.Show(); w.UpdateLayout();
        var entry = Find<TextBox>(w, x => System.Windows.Automation.AutomationProperties.GetName(x) == "Item title");
        var quantity = Find<TextBox>(w, x => System.Windows.Automation.AutomationProperties.GetName(x) == "Quantity (optional)");
        Check(w.Title == "Lists" && quantity != null);
        var add = ById<Button>(w, "Shopping.QuickAdd");
        Check(entry != null && add != null);
        entry.Text = "Apples";
        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(entry), 0, Key.Enter)
            { RoutedEvent = Keyboard.KeyDownEvent };
        entry.RaiseEvent(enter);
        Check(enter.Handled);
        w.UpdateLayout();
        var sync = ById<Button>(w, "Shopping.Cloud");
        Check(sync != null && ById<FrameworkElement>(w, "Shopping.Progress") != null);
        var right = ((FrameworkElement)w.Content).ActualWidth;
        Check(sync.TranslatePoint(new Point(sync.ActualWidth, 0), (UIElement)w.Content).X <= right);
        Check(add.TranslatePoint(new Point(add.ActualWidth, 0), (UIElement)w.Content).X <= right);
        Check(store.Snapshot().Lists[1].Items.Last().Title == "Apples" &&
            String.IsNullOrEmpty(store.Snapshot().Lists[1].Items.Last().Quantity));
        entry.Text = "Spare cable"; quantity.Text = "2 шт.";
        var quantityEnter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(quantity), 0, Key.Enter)
            { RoutedEvent = Keyboard.KeyDownEvent };
        quantity.RaiseEvent(quantityEnter);
        var added = store.Snapshot().Lists[1].Items.Last();
        Check(quantityEnter.Handled && added.Title == "Spare cable" && added.Quantity == "2 шт." && quantity.Text == "");
        var purchased = Find<CheckBox>(w, x => System.Windows.Automation.AutomationProperties.GetName(x) == "Bread");
        Check(purchased != null);
        purchased.IsChecked = true; purchased.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        w.UpdateLayout();
        Check(store.Snapshot().Lists[1].Items[0].Purchased);
        if (store.Snapshot().Lists[1].Collapsed)
        {
            var completed = ById<Button>(w, "Shopping.Completed");
            Check(completed != null);
            completed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); w.UpdateLayout();
        }
        Capture(w, "03-completed-light");
        var actions = ById<Button>(w, "Shopping.ListMenu");
        Check(actions != null);
        actions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var actionMenu = actions.ContextMenu;
        Check(actionMenu != null && actionMenu.IsOpen);
        CaptureVisual(actionMenu, "04-management-light");
        actionMenu.IsOpen = false;
        sync.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var syncMenu = sync.ContextMenu;
        Check(syncMenu != null && syncMenu.IsOpen);
        CaptureVisual(syncMenu, "05-cloud-off-light");
        syncMenu.IsOpen = false;
        purchased = Find<CheckBox>(w, x => System.Windows.Automation.AutomationProperties.GetName(x) == "Bread");
        Check(purchased != null);
        purchased.IsChecked = false; purchased.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!store.Snapshot().Lists[1].Items[0].Purchased);
        Capture(w, "light");
        w.Close();
        var dark = new PersonalWindow(args[0], false, false) { Width = 530, Height = 450 };
        dark.Show(); dark.UpdateLayout();
        Check(dark.Title == "Списки" && ById<FrameworkElement>(dark, "Shopping.Progress") != null);
        var darkAdd = ById<Button>(dark, "Shopping.QuickAdd");
        Check(darkAdd != null && darkAdd.TranslatePoint(new Point(darkAdd.ActualWidth, 0), (UIElement)dark.Content).X
            <= ((FrameworkElement)dark.Content).ActualWidth);
        Capture(dark, "dark");
        dark.Close();
        string file = Path.Combine(args[0], "ShoppingLists", "personal-v1.json");
        File.WriteAllText(file, "{invalid");
        bool blocked = false;
        try { store.Change(b => b.Lists.Clear()); } catch (Exception) { blocked = true; }
        Check(blocked && File.ReadAllText(file) == "{invalid");
        app.Shutdown(); Console.WriteLine("PASS local Shopping Lists durability, exact order, real WPF add/purchase/undo and fail-closed profile.");
    }
}
