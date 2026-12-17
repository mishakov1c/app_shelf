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
    private static void Capture(PersonalWindow window, string name)
    {
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var target = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        target.Render(content);
        var corner = new byte[4];
        target.CopyPixels(new Int32Rect(1, 1, 1, 1), corner, 4, 0);
        Check(corner[3] == 255);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(target));
        using (var bytes = new MemoryStream()) {
            png.Save(bytes);
            Console.WriteLine("SHOPPING-PNG " + name + " " + Convert.ToBase64String(bytes.ToArray()));
        }
    }
    private sealed class SyncFolder : IShoppingFolderV2
    {
        internal readonly System.Threading.ManualResetEventSlim Entered = new System.Threading.ManualResetEventSlim();
        internal readonly System.Threading.ManualResetEventSlim Release = new System.Threading.ManualResetEventSlim();
        private readonly System.Collections.Generic.Dictionary<string, byte[]> files =
            new System.Collections.Generic.Dictionary<string, byte[]>();
        private readonly string space;
        internal SyncFolder(string space) { this.space = space; }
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
            if (files.ContainsKey(name)) return false;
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

    [STAThread]
    private static void Main(string[] args)
    {
        AutomaticSync(args[0]);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var store = new PersonalLists(args[0]);
        Check(store.Snapshot().Lists.Count == 0);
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
        var w = new PersonalWindow(args[0], true, true, delegate { return false; });
        w.Show(); w.UpdateLayout();
        var entry = Find<TextBox>(w, x => System.Windows.Automation.AutomationProperties.GetName(x) == "Item title");
        var quantity = Find<TextBox>(w, x => System.Windows.Automation.AutomationProperties.GetName(x) == "Quantity (optional)");
        Check(w.Title == "Lists" && quantity != null);
        var add = Find<Button>(w, x => (x.Content as string) == "Add");
        Check(entry != null && add != null);
        entry.Text = "Apples";
        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(entry), 0, Key.Enter)
            { RoutedEvent = Keyboard.KeyDownEvent };
        entry.RaiseEvent(enter);
        Check(enter.Handled);
        w.UpdateLayout();
        var sync = Find<Button>(w, x => System.Windows.Automation.AutomationProperties.GetName(x) == "Lists sync");
        Check(sync != null && sync.ToolTip as string == "On this device");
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
        Check(Find<Button>(w, x => ((x.Content as string) ?? "").Contains("Completed")) != null);
        var purchased = Find<CheckBox>(w, x => System.Windows.Automation.AutomationProperties.GetName(x) == "Bread");
        Check(purchased != null);
        purchased.IsChecked = true; purchased.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        w.UpdateLayout();
        var undo = Find<Button>(w, x => (x.Content as string) == "Undo");
        Check(undo != null && store.Snapshot().Lists[1].Items[0].Purchased);
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!store.Snapshot().Lists[1].Items[0].Purchased);
        Capture(w, "light");
        w.Close();
        var dark = new PersonalWindow(args[0], false, false) { Width = 530, Height = 450 };
        dark.Show(); dark.UpdateLayout();
        Check(dark.Title == "Списки" && Find<Button>(dark, x => ((x.Content as string) ?? "").Contains("Выполнено")) != null);
        var darkAdd = Find<Button>(dark, x => (x.Content as string) == "Добавить");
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
