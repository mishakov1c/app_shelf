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
        if (window is PersonalWindow)
        {
            CaptureVisual((FrameworkElement)window.Content, name, true);
            return;
        }
        var client = VisualTreeHelper.GetChild(window, 0) as FrameworkElement;
        Check(client != null);
        CaptureVisual(client, name, true, window.Background);
    }
    private static void CaptureVisual(FrameworkElement content, string name, bool opaque = false, Brush clientBackground = null)
    {
        var output = Environment.GetEnvironmentVariable("APPSHELF_SHOPPING_CI_IMAGES");
        if (String.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        content.UpdateLayout();
        var target = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        if (clientBackground == null) target.Render(content);
        else
        {
            // Render the real arranged client visual over the Window's own
            // background. Capturing just its StackPanel loses the margin.
            var bounds = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
            var composite = new DrawingVisual();
            using (var dc = composite.RenderOpen())
            {
                dc.DrawRectangle(clientBackground, null, bounds);
                var client = new VisualBrush(content) {
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds,
                    Stretch = Stretch.Fill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top
                };
                dc.DrawRectangle(client, null, bounds);
            }
            target.Render(composite);
        }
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

    private static void SharedVisual(string profile, bool light)
    {
        string dir = Path.Combine(profile, light ? "shared-window-light" : "shared-window-dark");
        var local = new PersonalLists(dir);
        local.Change(board => board.Lists.Add(new LocalList { Id = PersonalLists.Identity(), Title = "Личный черновик" }));
        var food = new LocalList { Id = PersonalLists.Identity(), Title = "Продукты" };
        var trip = new LocalList { Id = PersonalLists.Identity(), Title = "В поездку" };
        var milk = new LocalItem { Id = PersonalLists.Identity(), Title = "Молоко", Quantity = "2 л" };
        food.Items.Add(milk);
        food.Items.Add(new LocalItem { Id = PersonalLists.Identity(), Title = "Яйца", Quantity = "10 шт." });
        food.Items.Add(new LocalItem { Id = PersonalLists.Identity(), Title = "Хлеб", Purchased = true });
        var view = new SharedShoppingView { Lists = new[] { food, trip }, Provider = "Synthetic WebDAV",
            Folder = "Семейные списки", State = "waiting" };
        view.Unread.Add(food.Id, "view-1");
        view.Unread.Add(trip.Id, "view-2");
        view.NewItems.Add(milk.Id);
        var prefs = new SharedShoppingNotices();
        string observed = null;
        bool edited = false;
        var adapter = new SharedShoppingUi {
            Read = () => view,
            Create = (state, title) => { throw new InvalidOperationException("Unexpected fixture creation"); },
            Edit = (state, id, mutation, moved) => {
                Check(state == view && id == food.Id && state.Verified && state.Writable);
                mutation(food); edited = true;
            },
            Observe = (state, id, cursor) => {
                Check(state == view && id == food.Id && cursor == "view-1");
                observed = cursor;
                state.Unread[id] = "concurrent-view-3";
            },
            ReadNotifications = () => prefs,
            SaveNotifications = input => prefs = input
        };
        var window = new PersonalWindow(dir, false, light, null, null, null, null, null, null, adapter);
        string theme = light ? "light" : "dark";
        window.Show(); window.UpdateLayout();
        try
        {
            Check(!ById<Button>(window, "Shopping.NewSharedList").IsEnabled);
            Check(ById<Button>(window, "Shopping.SharedList." + food.Id) == null);
            Capture(window, "09-shared-unbound-" + theme);

            view.Verified = true; view.Writable = true; view.ParticipantCount = 2;
            adapter.Refresh();
            window.Dispatcher.Invoke(new Action(delegate { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(ById<Button>(window, "Shopping.NewSharedList").IsEnabled);
            Check(ById<FrameworkElement>(window, "Shopping.SharedUnread") != null);
            Capture(window, "10-shared-unread-" + theme);
            ById<Button>(window, "Shopping.SharedList." + food.Id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Check(observed == "view-1" && view.Unread[food.Id] == "concurrent-view-3");
            Check(ById<FrameworkElement>(window, "Shopping.SharedUnread") != null);
            Check(ById<FrameworkElement>(window, "Shopping.SharedItemUnread") != null);
            Capture(window, "11-shared-selected-" + theme);

            var quantity = ById<TextBox>(window, "Shopping.QuickQuantity");
            var entry = ById<TextBox>(window, "Shopping.QuickName");
            entry.Text = "Кофе"; quantity.Text = "1 пачка";
            ById<Button>(window, "Shopping.QuickAdd").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(edited && food.Items.Any(x => x.Title == "Кофе" && x.Quantity == "1 пачка"));
            Check(local.Snapshot().Lists.Count == 1 && local.Snapshot().Lists[0].Items.Count == 0);

            Exception modalError = null;
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(delegate {
                var folder = window.OwnedWindows.Cast<Window>().FirstOrDefault();
                try
                {
                    Check(folder != null);
                    Capture(folder, "12-shared-folder-" + theme);
                    var settings = ById<Button>(folder, "Shopping.SharedNotifications");
                    Check(settings != null);
                    window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(delegate {
                        var notice = folder.OwnedWindows.Cast<Window>().FirstOrDefault();
                        try
                        {
                            Check(notice != null);
                            Check(ById<CheckBox>(notice, "Shopping.SharedNotice.Added").IsChecked == true);
                            Check(ById<CheckBox>(notice, "Shopping.SharedNotice.Edited").IsChecked == false);
                            Capture(notice, "13-shared-notices-" + theme);
                        }
                        catch (Exception ex) { modalError = ex; }
                        finally { if (notice != null) notice.Close(); }
                    }));
                    settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { modalError = ex; }
                finally { if (folder != null) folder.Close(); }
            }));
            ById<Button>(window, "Shopping.SharedFolder").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (modalError != null) throw modalError;
        }
        finally { window.Close(); }
    }

    [STAThread]
    private static void Main(string[] args)
    {
        AutomaticSync(args[0]);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SharedVisual(args[0], false);
        SharedVisual(args[0], true);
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
        var entrySurface = System.Windows.Media.VisualTreeHelper.GetParent(
            System.Windows.Media.VisualTreeHelper.GetParent(entry)) as Border;
        var quantitySurface = System.Windows.Media.VisualTreeHelper.GetParent(
            System.Windows.Media.VisualTreeHelper.GetParent(quantity)) as Border;
        Check(entrySurface != null && quantitySurface != null &&
            entrySurface.CornerRadius.TopLeft >= 6 && quantitySurface.CornerRadius.TopLeft >= 6);
        var outline = add.Template.FindName("KeyboardOutline", add) as Border;
        Check(outline != null && outline.BorderThickness.Left >= 2 && !outline.IsHitTestVisible);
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
        var dark = new PersonalWindow(args[0], false, false) { Width = 510, Height = 450 };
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
