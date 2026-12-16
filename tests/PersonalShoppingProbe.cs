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
        double width = Math.Ceiling(content.ActualWidth + content.Margin.Left + content.Margin.Right);
        double height = Math.Ceiling(content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
        var frame = new DrawingVisual();
        using (var dc = frame.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, content.ActualWidth, content.ActualHeight) }, null,
                new Rect(content.Margin.Left, content.Margin.Top, content.ActualWidth, content.ActualHeight));
        }
        var target = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        target.Render(frame);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(target));
        using (var bytes = new MemoryStream()) {
            png.Save(bytes);
            Console.WriteLine("SHOPPING-PNG " + name + " " + Convert.ToBase64String(bytes.ToArray()));
        }
    }
    [STAThread]
    private static void Main(string[] args)
    {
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
        var entry = Find<TextBox>(w, x => true);
        var add = Find<Button>(w, x => (x.Content as string) == "Add");
        Check(entry != null && add != null);
        entry.Text = "Apples";
        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(entry), 0, Key.Enter)
            { RoutedEvent = Keyboard.KeyDownEvent };
        entry.RaiseEvent(enter);
        Check(enter.Handled);
        w.UpdateLayout();
        var sync = Find<Button>(w, x => System.Windows.Automation.AutomationProperties.GetName(x) == "Shopping lists sync");
        Check(sync != null && sync.ToolTip as string == "On this device");
        var right = ((FrameworkElement)w.Content).ActualWidth;
        Check(sync.TranslatePoint(new Point(sync.ActualWidth, 0), (UIElement)w.Content).X <= right);
        Check(add.TranslatePoint(new Point(add.ActualWidth, 0), (UIElement)w.Content).X <= right);
        Check(store.Snapshot().Lists[1].Items.Last().Title == "Apples");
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
        var dark = new PersonalWindow(args[0], false, false);
        dark.Show(); dark.UpdateLayout();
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
