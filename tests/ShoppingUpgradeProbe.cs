// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AppShelf;

internal static class ShoppingUpgradeProbe
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void CheckAppearance(AppConfig config)
    {
        Check(config.BottomPanelOpacity == 79 && Equals(Product.GetField("MainGlass", Hidden).GetValue(config), true) &&
              Equals(Product.GetField("MainGlassAlpha", Hidden).GetValue(config), 74) &&
              Equals(Product.GetField("MainGlassRadius", Hidden).GetValue(config), 32),
              "Shopping upgrade/toggle moved beta.7 appearance settings");
    }
    private static readonly Type Product = typeof(AppConfig);
    private static void Check(bool valid, string name) { if (!valid) throw new InvalidOperationException(name); }
    private static AppConfig Load()
    {
        string error;
        bool canSave;
        var c = ConfigStore.Load(out error, out canSave);
        Check(error == null && canSave, "Cannot load synthetic profile");
        return c;
    }

    private static T Find<T>(DependencyObject root, Func<T, bool> test) where T : DependencyObject
    {
        var hit = root as T;
        if (hit != null && test(hit)) return hit;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var nested = Find(VisualTreeHelper.GetChild(root, i), test);
            if (nested != null) return nested;
        }
        return null;
    }

    private static void Module(MainWindow owner, bool enabled)
    {
        Exception failure = null;
        owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
            Window dialog = null;
            try
            {
                dialog = Application.Current.Windows.Cast<Window>().SingleOrDefault(w => w.Owner == owner && w.IsVisible && w.GetType() == typeof(Window));
                Check(dialog != null, "Settings modal missing");
                dialog.UpdateLayout();
                var checkbox = Find<CheckBox>(dialog, c => (c.Tag as string) == "ShowShoppingLists");
                Check(checkbox != null, "Optional shopping module checkbox missing");
                checkbox.IsChecked = enabled;
                var save = Find<Button>(dialog, b => (b.Content as string) == "Сохранить" || (b.Content as string) == "Save");
                Check(save != null, "Settings Save missing");
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { failure = ex; }
            finally { if (dialog != null && dialog.IsVisible) dialog.Close(); }
        }));
        typeof(MainWindow).GetMethod("ShowSettingsSection", Hidden).Invoke(owner, new object[] { "collections" });
        if (failure != null) throw failure;
    }

    private static Window OpenList(MainWindow owner, MenuItem menu)
    {
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var child = owner.OwnedWindows.Cast<Window>().SingleOrDefault(x => x.IsVisible && x.GetType().Name == "PersonalWindow");
        Check(child != null && PresentationSource.FromVisual(child) != null, "Normal Tools entry did not open a native shopping window");
        child.UpdateLayout();
        return child;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Check(args.Length == 2 && ConfigStore.DirectoryPath == args[1], "Wrong synthetic profile");
            if (args[0] == "seed")
            {
                Check(Product.GetField("ShowShoppingLists") == null, "Baseline unexpectedly has the new module");
                var previous = new AppConfig { BottomPanelOpacity = 79, WeatherCity = "Synthetic shopping upgrade", CloseToTray = false,
                    ShowNetwork = false, ShowWeather = false, ShowPomodoro = false, RdpKeepAwake = false,
                    AutomaticBackupsEnabled = false, AutoCheckUpdatesAtStartup = false, AutoCheckCoreUpdates = false,
                    AutoCheckPluginUpdates = false, CheckBetaUpdates = true };
                Product.GetField("MainGlass", Hidden).SetValue(previous, true);
                Product.GetField("MainGlassAlpha", Hidden).SetValue(previous, 74);
                Product.GetField("MainGlassRadius", Hidden).SetValue(previous, 32);
                ConfigStore.Save(previous);
                CheckAppearance(Load());
                return 0;
            }
            var config = Load();
            CheckAppearance(config);
            var flag = Product.GetField("ShowShoppingLists");
            Check(flag != null && !(bool)flag.GetValue(config) && config.CheckBetaUpdates &&
                config.WeatherCity == "Synthetic shopping upgrade", "Candidate lost profile settings or did not default to disabled");
            string local = Path.Combine(ConfigStore.DirectoryPath, "ShoppingLists", "personal-v1.json");
            Check(!File.Exists(local), "Disabled module created shopping storage on startup");
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                var owner = new MainWindow();
                owner.SourceInitialized -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), owner,
                    typeof(MainWindow).GetMethod("OnWindowSourceInitialized", Hidden));
                owner.ShowInTaskbar = false; owner.Show(); owner.UpdateLayout();
                try
                {
                    var menu = (MenuItem)typeof(MainWindow).GetField("_shoppingMenuItem", Hidden).GetValue(owner);
                    Check(menu.Visibility == Visibility.Collapsed, "Module exposed before opt-in");
                    Module(owner, true);
                    Check((bool)flag.GetValue(Load()) && menu.Visibility == Visibility.Visible, "Setting did not persist or reveal Tools entry");
                    var list = OpenList(owner, menu);
                    var add = Find<Button>(list, b => (b.Content as string) == "+ Список" || (b.Content as string) == "+ List");
                    Check(add != null, "Shopping tool lacks Add list");
                    list.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
                        var edit = list.OwnedWindows.Cast<Window>().SingleOrDefault(w => w.IsVisible);
                        if (edit == null) return;
                        var title = Find<TextBox>(edit, _ => true);
                        var save = Find<Button>(edit, b => (b.Content as string) == "Сохранить" || (b.Content as string) == "Save");
                        if (title != null && save != null) { title.Text = "Synthetic pantry"; save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                        if (edit.IsVisible) edit.Close();
                    }));
                    add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var item = Find<TextBox>(list, _ => true);
                    Check(item != null, "Missing item editor");
                    item.Text = "Synthetic rice";
                    item.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(item), 0, Key.Enter)
                        { RoutedEvent = Keyboard.KeyDownEvent });
                    string before = File.ReadAllText(local);
                    Check(before.Contains("Synthetic pantry") && before.Contains("Synthetic rice"), "Tools UI did not save the list");
                    Module(owner, false);
                    Check(!(bool)flag.GetValue(Load()) && menu.Visibility == Visibility.Collapsed && !list.IsVisible,
                        "Disabling the module did not hide the tool");
                    Check(File.ReadAllText(local) == before, "Disabling rewrote or removed shopping data");
                    Module(owner, true);
                    CheckAppearance(Load());
                    list = OpenList(owner, menu);
                    Check(Find<TextBlock>(list, t => t.Text == "Synthetic rice") != null, "Previously saved item did not reopen");
                }
                finally { owner.Close(); }
            }
            finally { app.Shutdown(); }
            Console.WriteLine("PASS published beta.6 profile → native shopping settings/Tools/Enter/toggle retains local board.");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
