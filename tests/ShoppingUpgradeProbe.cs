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
        Check(config.BottomPanelOpacity == 79, "Lists upgrade/toggle changed panel opacity");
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
                    var add = Find<Button>(list, b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Shopping.NewList");
                    Check(add != null, "Shopping tool lacks Add list");
                    string createFailure = null;
                    list.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
                        var edit = list.OwnedWindows.Cast<Window>().SingleOrDefault(w => w.IsVisible);
                        if (edit == null) { createFailure = "Add list did not open a dialog"; return; }
                        try
                        {
                            var title = Find<TextBox>(edit, b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Shopping.DialogName");
                            var create = Find<Button>(edit, b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "Shopping.DialogAccept");
                            if (title == null || create == null || !create.IsEnabled)
                            { createFailure = "Create dialog is missing its enabled primary action or title field"; return; }
                            title.Text = "Synthetic pantry";
                            create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if (edit.IsVisible) createFailure = "Create did not accept a nonempty list name";
                        }
                        catch (Exception error) { createFailure = error.Message; }
                        finally { if (edit.IsVisible) edit.Close(); }
                    }));
                    add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(createFailure == null, "Create list failed: " + createFailure);
                    Check(File.Exists(local) && File.ReadAllText(local).Contains("Synthetic pantry"),
                        "Create dialog did not persist the list in the candidate profile");
                    list.UpdateLayout();
                    var item = Find<TextBox>(list, x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == "Shopping.QuickName");
                    Check(item != null && item.IsVisible && item.IsEnabled, "Created list did not enable its item editor");
                    item.Text = "Synthetic rice";
                    var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(item), 0, Key.Enter)
                        { RoutedEvent = Keyboard.KeyDownEvent };
                    item.RaiseEvent(enter);
                    Check(enter.Handled && item.Text == "", "Enter was not handled or quick entry was not cleared");
                    string before = File.ReadAllText(local);
                    Check(before.Contains("Synthetic pantry") && before.Contains("Synthetic rice"), "Tools UI did not save the item");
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
            Console.WriteLine("PASS published beta.7 profile → native shopping settings/Tools/Enter/toggle retains local board.");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
