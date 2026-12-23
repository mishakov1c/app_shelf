// Package management and process lifecycle UI.
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Windows.Threading;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using Microsoft.Win32;

namespace AppShelf
{
    internal sealed class PluginManagerWindow : Window
    {
        private readonly PluginPackageStore store;
        private readonly PluginRuntime runtime;
        private readonly string backupRoot;
        private readonly bool backupBeforeUpdate;
        private readonly Func<InstalledPlugin, Func<Task>> prepareEnable;
        private readonly Action<Window, bool, string> placeWidget;
        private readonly Func<bool> canPlaceWidget;
        private readonly Action<string, Exception> restartNotifier;
        private List<PluginBackupItem> recovered = new List<PluginBackupItem>();
        private readonly DispatcherTimer stateTimer;
        private readonly List<Action> stateUpdates = new List<Action>();
        private readonly StackPanel rows = new StackPanel();
        private readonly TextBlock status = new TextBlock();
        private readonly Button install;
        private bool busy;
        private bool catalogLoading, catalogSelected, closed;
        private readonly StackPanel installedHeader = new StackPanel();
        private readonly StackPanel catalogHeader = new StackPanel();
        private readonly StackPanel catalogRows = new StackPanel();
        private readonly TextBox catalogSearch = new TextBox();
        private readonly TextBlock catalogNotice = new TextBlock();
        private Button installedTab, catalogTab, catalogRefresh;
        private ScrollViewer installedScroll, catalogScroll;
        private AppUpdate.CatalogResult catalog;
        private readonly Dictionary<string, AppUpdate.PluginCheckResult> catalogReleases =
            new Dictionary<string, AppUpdate.PluginCheckResult>(StringComparer.Ordinal);
        internal Func<AppUpdate.CatalogResult> CatalogReader = AppUpdate.ReadPluginCatalog;
        internal Func<AppUpdate.CatalogEntry, AppUpdate.PluginCheckResult> CatalogReleaseReader = AppUpdate.CheckCatalogReleases;

        internal PluginManagerWindow(Window owner, PluginPackageStore packages, PluginRuntime controller, string selectedBackupRoot = null, Func<InstalledPlugin, Func<Task>> beforeEnable = null,
            Action<Window, bool, string> placement = null, Func<bool> widgetPlacementAvailable = null, bool archiveBeforeUpdate = true,
            Action<string, Exception> updateRestarted = null)
        {
            store = packages;
            runtime = controller;
            backupRoot = selectedBackupRoot;
            backupBeforeUpdate = archiveBeforeUpdate;
            prepareEnable = beforeEnable;
            placeWidget = placement;
            canPlaceWidget = widgetPlacementAvailable;
            restartNotifier = updateRestarted;
            Owner = owner;
            Title = UiLanguage.T("AppShelf — Плагины", "AppShelf — Plugins");
            Width = 760; Height = 580; MinWidth = 480; MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FluentUi.PrepareWindow(this);
            DockPanel root = new DockPanel { Margin = new Thickness(18) };
            Content = root;
            StackPanel heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
            TextBlock title = Label(UiLanguage.T("Плагины", "Plugins"), 24, FluentUi.Foreground);
            title.FontWeight = FontWeights.Bold;
            heading.Children.Add(title);
            heading.Children.Add(Label(UiLanguage.T("Устанавливайте дополнительные инструменты из доверенных источников.", "Install additional tools from trusted sources."), 12, FluentUi.Secondary));
            install = ButtonFor(UiLanguage.T("＋ Установить плагин…", "＋ Install plugin…"), true);
            install.MinHeight = 52;
            install.Margin = new Thickness(0, 12, 0, 4);
            install.Tag = "PluginInstall";
            install.Click += delegate { ChoosePackage(null); };
            StackPanel tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            installedTab = CatalogTab(UiLanguage.T("Установленные", "Installed"), true);
            installedTab.Tag = "PluginTabInstalled";
            catalogTab = CatalogTab(UiLanguage.T("Каталог", "Catalog"), false);
            catalogTab.Tag = "PluginTabCatalog";
            installedTab.Click += delegate { SelectCatalog(false); };
            catalogTab.Click += delegate { SelectCatalog(true); };
            tabs.Children.Add(installedTab); tabs.Children.Add(catalogTab);
            heading.Children.Add(tabs);
            heading.Children.Add(new Border { Height = 1, Background = FluentUi.BorderColor, Margin = new Thickness(0, 0, 0, 8) });
            heading.Children.Add(installedHeader);
            heading.Children.Add(catalogHeader);
            installedHeader.Children.Add(install);
            installedHeader.Children.Add(Label(UiLanguage.T("Или перетащите файл .asplugin в это окно.", "Or drop an .asplugin file into this window."), 12, FluentUi.Secondary));
            TextBlock phase = Label(UiLanguage.T("Фоновые плагины запускаются автоматически. Остальные — по требованию.", "Background plugins start automatically. Others start on demand."), 12, FluentUi.Secondary);
            phase.Margin = new Thickness(0, 8, 0, 0);
            installedHeader.Children.Add(phase);
            catalogHeader.Visibility = Visibility.Collapsed;
            DockPanel searchBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            catalogRefresh = CatalogAction(UiLanguage.T("Обновить", "Refresh"), false, "refresh-cw");
            catalogRefresh.Tag = "PluginCatalogRefresh";
            catalogRefresh.ToolTip = UiLanguage.T("Обновить каталог", "Refresh catalog");
            catalogRefresh.Margin = new Thickness(8, 0, 0, 0);
            catalogRefresh.Click += delegate { LoadCatalog(); };
            DockPanel.SetDock(catalogRefresh, Dock.Right); searchBar.Children.Add(catalogRefresh);
            catalogSearch.Height = 32; catalogSearch.MinHeight = 0;
            catalogSearch.Padding = new Thickness(30, 3, 8, 3);
            catalogSearch.FontSize = 12.5; catalogSearch.VerticalContentAlignment = VerticalAlignment.Center;
            catalogSearch.Background = FluentUi.Surface; catalogSearch.Foreground = FluentUi.Foreground;
            catalogSearch.BorderBrush = FluentUi.BorderColor; catalogSearch.CaretBrush = FluentUi.Foreground;
            catalogSearch.Tag = "PluginCatalogSearch";
            catalogSearch.ToolTip = UiLanguage.T("Поиск по названию и описанию", "Search by name and description");
            System.Windows.Automation.AutomationProperties.SetName(catalogSearch, UiLanguage.T("Поиск плагинов", "Search plugins"));
            Grid searchField = new Grid();
            searchField.Children.Add(catalogSearch);
            FrameworkElement searchIcon = CatalogGlyph("search");
            searchIcon.IsHitTestVisible = false; searchIcon.HorizontalAlignment = HorizontalAlignment.Left;
            searchIcon.VerticalAlignment = VerticalAlignment.Center; searchIcon.Margin = new Thickness(9, 0, 0, 0);
            searchField.Children.Add(searchIcon);
            TextBlock hint = Label(UiLanguage.T("Поиск плагинов…", "Search plugins…"), 12.5, FluentUi.Secondary);
            hint.Tag = "PluginCatalogSearchHint"; hint.IsHitTestVisible = false;
            hint.Margin = new Thickness(30, 0, 8, 0); hint.VerticalAlignment = VerticalAlignment.Center;
            hint.TextWrapping = TextWrapping.NoWrap; hint.TextTrimming = TextTrimming.CharacterEllipsis;
            searchField.Children.Add(hint);
            catalogSearch.TextChanged += delegate {
                hint.Visibility = catalogSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                RenderCatalog();
            };
            searchBar.Children.Add(searchField); catalogHeader.Children.Add(searchBar);
            catalogNotice.Foreground = FluentUi.Secondary; catalogNotice.TextWrapping = TextWrapping.Wrap;
            catalogHeader.Children.Add(catalogNotice);
            status.Foreground = FluentUi.Secondary; status.TextWrapping = TextWrapping.Wrap;
            status.Margin = new Thickness(0, 9, 0, 0);
            DockPanel.SetDock(status, Dock.Bottom); root.Children.Add(status);
            installedScroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            catalogScroll = new ScrollViewer { Content = catalogRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Visibility = Visibility.Collapsed };
            FluentUi.StyleSettingsScroll(installedScroll); FluentUi.StyleSettingsScroll(catalogScroll);
            Grid lists = new Grid(); lists.Children.Add(installedScroll); lists.Children.Add(catalogScroll); root.Children.Add(lists);
            AllowDrop = true;
            DragOver += OnDragOver;
            Drop += OnDrop;
            Closing += delegate(object sender, CancelEventArgs e) { if (busy) e.Cancel = true; };
            stateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            stateTimer.Tick += delegate { UpdateStates(); };
            Closed += delegate { closed = true; stateTimer.Stop(); };
            Refresh(); stateTimer.Start();
        }

        internal void OpenNotificationCatalog(string[] ids)
        {
            if (busy || closed) return;
            // One ID can be located by the existing search; multiple new
            // entries open the unfiltered catalog without hiding any of them.
            catalogSearch.Text = ids != null && ids.Length == 1 ? ids[0] ?? "" : "";
            SelectCatalog(true);
        }

        private void SelectCatalog(bool selected)
        {
            if (busy || closed) return;
            catalogSelected = selected;
            installedHeader.Visibility = installedScroll.Visibility = selected ? Visibility.Collapsed : Visibility.Visible;
            catalogHeader.Visibility = catalogScroll.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            SetCatalogTabActive(installedTab, !selected);
            SetCatalogTabActive(catalogTab, selected);
            if (selected) { RenderCatalog(); if (catalog == null) LoadCatalog(); }
            else Refresh();
        }

        private async void LoadCatalog()
        {
            if (catalogLoading || busy || closed) return;
            catalogLoading = true; catalogRefresh.IsEnabled = false;
            catalogNotice.Text = UiLanguage.T("Загрузка каталога…", "Loading catalog…");
            try
            {
                AppUpdate.CatalogResult result = await Task.Run(CatalogReader);
                if (closed) return;
                catalog = result;
                catalogReleases.Clear();
                RenderCatalog();
                // Sequential, bounded work on explicit catalog opening only.
                // Never query a hidden catalog or run a polling timer.
                foreach (AppUpdate.CatalogEntry entry in result.Entries)
                {
                    if (closed || !catalogSelected) break;
                    if (!entry.Compatible) continue;
                    AppUpdate.PluginCheckResult release;
                    try { release = await Task.Run(delegate { return CatalogReleaseReader(entry); }); }
                    catch (Exception error) { release = new AppUpdate.PluginCheckResult { Error = error.Message }; }
                    if (closed) return;
                    catalogReleases[entry.Id] = release;
                    if (catalogSelected) RenderCatalog();
                }
            }
            catch (Exception error) { if (!closed) catalogNotice.Text = UiLanguage.T("Каталог недоступен: ", "Catalog unavailable: ") + error.Message; }
            finally
            {
                catalogLoading = false;
                if (!closed) { catalogRefresh.IsEnabled = !busy; if (catalogSelected && catalog != null) RenderCatalog(); }
            }
        }

        private void RenderCatalog()
        {
            if (closed || !catalogSelected) return;
            catalogRows.Children.Clear();
            if (catalog == null) return;
            string notice = catalog.Bundled ? UiLanguage.T("Встроенный список (источник недоступен).", "Bundled list (source unavailable).") :
                catalog.FromCache ? UiLanguage.T("Сохранённый каталог (источник недоступен).", "Cached catalog (source unavailable).") :
                UiLanguage.T("Каталог получен с GitHub.", "Catalog retrieved from GitHub.");
            if (catalog.CheckedUtc.HasValue) notice += " " + catalog.CheckedUtc.Value.ToLocalTime().ToString("g");
            if (catalogLoading) notice += " " + UiLanguage.T("Проверяются версии…", "Checking versions…");
            catalogNotice.Text = notice;
            List<InstalledPlugin> installed;
            try { installed = store.List(); }
            catch (Exception error) { catalogNotice.Text += "\n" + error.Message; return; }
            string query = catalogSearch.Text.Trim();
            bool any = false;
            foreach (AppUpdate.CatalogEntry entry in catalog.Entries)
            {
                string name = UiLanguage.T(entry.NameRu, entry.NameEn);
                string description = UiLanguage.T(entry.DescriptionRu, entry.DescriptionEn);
                if (query.Length != 0 && (name + " " + description + " " + entry.Id).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                any = true;
                InstalledPlugin local = installed.Find(delegate(InstalledPlugin p) { return String.Equals(p.Id, entry.Id, StringComparison.OrdinalIgnoreCase); });
                AddCatalogRow(entry, name, description, local);
            }
            if (!any) catalogRows.Children.Add(Label(UiLanguage.T("Плагины не найдены.", "No matching plugins."), 14, FluentUi.Secondary));
        }

        private void AddCatalogRow(AppUpdate.CatalogEntry entry, string name, string description, InstalledPlugin local)
        {
            StackPanel body = new StackPanel();
            Border frame = new Border { Child = body, Background = FluentUi.Surface, BorderBrush = FluentUi.BorderColor,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 8), Tag = "PluginCatalog:" + entry.Id };
            catalogRows.Children.Add(frame);
            DockPanel summary = new DockPanel { LastChildFill = true };
            Border icon = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(7),
                Background = FluentUi.SurfaceRaised, Child = CatalogGlyph(entry.Id), Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(icon, Dock.Left); summary.Children.Add(icon);
            StackPanel details = new StackPanel();
            summary.Children.Add(details); body.Children.Add(summary);
            TextBlock heading = Label(name, 16, FluentUi.Foreground); heading.FontWeight = FontWeights.SemiBold; details.Children.Add(heading);
            details.Children.Add(Label(description, 12.5, FluentUi.Secondary));
            if (local != null)
            {
                bool valid = local.Manifest != null && local.Error == null;
                details.Children.Add(Label(valid ?
                    UiLanguage.T("✓ Установлена версия ", "✓ Installed version ") + local.Manifest.Version :
                    UiLanguage.T("Установленный пакет требует проверки.", "Installed package needs attention."),
                    12, valid ? FluentUi.Green : FluentUi.Amber));
            }
            if (!entry.Compatible)
                body.Children.Add(Label(UiLanguage.T("Требуется AppShelf ", "Requires AppShelf ") + entry.MinCore, 12, FluentUi.Amber));
            AppUpdate.PluginCheckResult check;
            catalogReleases.TryGetValue(entry.Id, out check);
            ComboBox versions = new ComboBox { Height = 32, MinHeight = 0, MinWidth = 0,
                FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center,
                Tag = "PluginCatalogVersion:" + entry.Id };
            FluentUi.StyleComboBox(versions);
            if (check != null && check.Releases != null)
                foreach (AppUpdate.PluginRelease release in check.Releases)
                    if (release.Repository == entry.Repository)
                        versions.Items.Add(new ComboBoxItem { Tag = release, Content = release.Version +
                            (release.Preview ? UiLanguage.T(" — предварительная", " — preview") : UiLanguage.T(" — стабильная", " — stable")) });
            if (check != null && (check.FromCache || check.Error != null || check.RetryUtc.HasValue))
                body.Children.Add(Label(UiLanguage.T("Источник релизов недоступен или ограничен; сохранённые версии требуют проверки файла.", "Release source unavailable or limited; cached versions require file verification."), 12, FluentUi.Secondary));
            if (versions.Items.Count == 0 && entry.Compatible) body.Children.Add(Label(catalogLoading && check == null ?
                UiLanguage.T("Проверка версий…", "Checking versions…") :
                UiLanguage.T("Нет проверенных версий. Обновите каталог.", "No verified versions. Refresh the catalog."), 12, FluentUi.Secondary));
            Grid actionRow = new Grid { Margin = new Thickness(0, 8, 0, 0), Tag = "PluginCatalogActions:" + entry.Id };
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actionRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            actionRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            WrapPanel actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            if (versions.Items.Count != 0) actionRow.Children.Add(versions);
            actionRow.Children.Add(actions); body.Children.Add(actionRow);
            Button download = CatalogAction(UiLanguage.T("Скачать", "Download"), false, "download");
            download.Tag = "PluginCatalogDownload:" + entry.Id;
            Button add = local == null
                ? CatalogAction(UiLanguage.T("Установить", "Install"), true, "file-down")
                : CatalogAction(UiLanguage.T("Обновить", "Update"), true, "refresh-cw");
            add.Tag = "PluginCatalogInstall:" + entry.Id;
            Button source = CatalogAction("GitHub", false, "github");
            source.Tag = "PluginCatalogSource:" + entry.Id;
            download.Margin = new Thickness(0, 0, 8, 0);
            add.Margin = new Thickness(0, 0, 8, 0);
            source.Click += delegate
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/" + entry.Repository) { UseShellExecute = true }); }
                catch (Exception error) { status.Text = error.Message; }
            };
            actions.Children.Add(download);
            actions.Children.Add(add);
            actions.Children.Add(source);
            Action arrange = delegate {
                // Preserve readable version text and all actions at the minimum window width.
                bool narrow = versions.Items.Count != 0 && frame.ActualWidth < 540;
                Grid.SetColumnSpan(versions, narrow ? 2 : 1);
                Grid.SetColumn(actions, narrow || versions.Items.Count == 0 ? 0 : 1);
                Grid.SetColumnSpan(actions, narrow || versions.Items.Count == 0 ? 2 : 1);
                Grid.SetRow(actions, narrow ? 1 : 0);
                actions.Margin = narrow ? new Thickness(0, 8, 0, 0) :
                    versions.Items.Count == 0 ? new Thickness(0) : new Thickness(8, 0, 0, 0);
                actions.HorizontalAlignment = narrow || versions.Items.Count == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            };
            frame.SizeChanged += delegate { arrange(); };
            arrange();
            Func<AppUpdate.PluginRelease> selected = delegate
            {
                ComboBoxItem item = versions.SelectedItem as ComboBoxItem;
                return item == null ? null : item.Tag as AppUpdate.PluginRelease;
            };
            TextBlock downgrade = Label("", 12, FluentUi.Amber);
            downgrade.Tag = "PluginCatalogDowngrade:" + entry.Id;
            downgrade.Visibility = Visibility.Collapsed;
            body.Children.Add(downgrade);
            Action update = delegate
            {
                AppUpdate.PluginRelease picked = selected();
                download.IsEnabled = !busy && entry.Compatible && picked != null;
                int order = CatalogVersionOrder(local, entry, picked);
                bool canRequestOlder = order < 0 && CatalogSourceMatches(local, entry);
                bool showInstall = local == null || order > 0 || canRequestOlder;
                add.Visibility = showInstall ? Visibility.Visible : Visibility.Collapsed;
                add.IsEnabled = download.IsEnabled && showInstall;
                if (local != null)
                    SetCatalogActionContent(add,
                        canRequestOlder ? UiLanguage.T("Установить старую версию…", "Install older version…") : UiLanguage.T("Обновить", "Update"),
                        canRequestOlder ? "rotate-ccw" : "refresh-cw");
                downgrade.Visibility = order < 0 ? Visibility.Visible : Visibility.Collapsed;
                downgrade.Text = canRequestOlder
                    ? UiLanguage.T("Установка возможна без данных или с проверенной копией данных этой версии. Иначе доступно только скачивание.",
                        "Installation requires no existing data or a verified data snapshot of this version. Otherwise you can only download it.")
                    : UiLanguage.T("Старую версию из другого источника можно только скачать.", "An older version from a different source can only be downloaded.");
            };
            versions.SelectionChanged += delegate { update(); };
            download.Click += delegate { AcquireCatalog(entry, selected(), true); };
            add.Click += delegate { AcquireCatalog(entry, selected(), false); };
            versions.SelectedIndex = versions.Items.Count == 0 ? -1 : 0;
            update();
        }

        private static bool CatalogSourceMatches(InstalledPlugin installed, AppUpdate.CatalogEntry entry)
        {
            var source = installed == null || installed.Manifest == null ? null : installed.Manifest.Update;
            return source != null && source.Provider == "github" &&
                String.Equals(source.Repository, entry.Repository, StringComparison.OrdinalIgnoreCase);
        }

        private static int CatalogVersionOrder(InstalledPlugin installed, AppUpdate.CatalogEntry entry, AppUpdate.PluginRelease release)
        {
            if (installed == null || installed.Error != null || installed.Manifest == null ||
                release == null || release.Repository != entry.Repository) return 0;
            string current = installed.Manifest.Version;
            if (AppUpdate.CanInstallPlugin(current, release.Version) &&
                !AppUpdate.CanInstallPlugin(release.Version, current)) return -1;
            return CatalogSourceMatches(installed, entry) && AppUpdate.CanInstallPlugin(release.Version, current) &&
                !AppUpdate.CanInstallPlugin(current, release.Version) ? 1 : 0;
        }

        private async void AcquireCatalog(AppUpdate.CatalogEntry entry, AppUpdate.PluginRelease release, bool downloadOnly)
        {
            if (busy || closed || release == null || !entry.Compatible || release.Repository != entry.Repository) return;
            string olderCurrentVersion = null;
            if (!downloadOnly)
            {
                InstalledPlugin installed = store.List().Find(delegate(InstalledPlugin p) { return String.Equals(p.Id, entry.Id, StringComparison.OrdinalIgnoreCase); });
                if (installed != null)
                {
                    int order = CatalogVersionOrder(installed, entry, release);
                    if (order == 0 || (order < 0 && !CatalogSourceMatches(installed, entry))) { RenderCatalog(); return; }
                    if (order < 0) olderCurrentVersion = installed.Manifest.Version;
                }
            }
            busy = true; install.IsEnabled = false; rows.IsEnabled = false; catalogHeader.IsEnabled = false; catalogRows.IsEnabled = false;
            try
            {
                status.Text = await AcquireRelease(this, store, runtime, backupRoot, backupBeforeUpdate, entry.Id, release, downloadOnly,
                    delegate(string message) { status.Text = message; }, null, restartNotifier, olderCurrentVersion);
            }
            catch (Exception error) { status.Text = UiLanguage.T("Не удалось получить плагин: ", "Could not acquire plugin: ") + error.Message; }
            finally
            {
                busy = false; install.IsEnabled = true; rows.IsEnabled = true; catalogHeader.IsEnabled = true; catalogRows.IsEnabled = true;
                Refresh(); RenderCatalog();
            }
        }

        private static Button CatalogTab(string text, bool active)
        {
            Button tab = new Button { Content = text, Height = 32, MinHeight = 0, FontSize = 13,
                Margin = new Thickness(0, 0, 12, 0), Padding = new Thickness(4, 0, 4, 0),
                Background = Brushes.Transparent, Cursor = Cursors.Hand, BorderThickness = new Thickness(0, 0, 0, 2) };
            ControlTemplate template = new ControlTemplate(typeof(Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            border.AppendChild(presenter); template.VisualTree = border;
            tab.Template = template;
            SetCatalogTabActive(tab, active);
            return tab;
        }

        private static void SetCatalogTabActive(Button tab, bool active)
        {
            tab.BorderBrush = active ? FluentUi.Accent : Brushes.Transparent;
            tab.Foreground = active ? FluentUi.Accent : FluentUi.Secondary;
            tab.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        private static FrameworkElement CatalogGlyph(string kind, Brush ink = null)
        {
            string name = kind == "download" ? "file-down" :
                kind == "appshelf.network" ? "globe" :
                kind == "mishakov1c.clipboard" ? "clipboard" :
                kind == "appshelf.myday" ? "calendar-days" :
                LucideIcons.Contains(kind) ? kind : "puzzle";
            return LucideIcons.Icon(name, 15, ink ?? FluentUi.Foreground);
        }

        private static Button CatalogAction(string text, bool primary, string glyph)
        {
            Button button = ButtonFor(text, primary);
            button.Height = 32; button.MinHeight = 0; button.Margin = new Thickness(0);
            button.FontSize = 12.5; button.Padding = new Thickness(8, 3, 8, 3);
            SetCatalogActionContent(button, text, glyph);
            return button;
        }

        private static void SetCatalogActionContent(Button button, string text, string glyph)
        {
            StackPanel content = new StackPanel { Orientation = Orientation.Horizontal };
            FrameworkElement icon = CatalogGlyph(glyph, button.Foreground);
            icon.Margin = new Thickness(0, 0, 6, 0); icon.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(icon);
            content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            button.Content = content;
            System.Windows.Automation.AutomationProperties.SetName(button, text);
        }

        private static TextBlock Label(string text, double size, Brush brush)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap };
        }

        private static Button ButtonFor(string text, bool primary)
        {
            return new Button { Content = text, MinHeight = 32, Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 6, 4), Background = primary ? FluentUi.Accent : FluentUi.SurfaceRaised,
                Foreground = primary ? FluentUi.Background : FluentUi.Foreground,
                BorderBrush = primary ? FluentUi.Accent : FluentUi.BorderColor, BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand };
        }

        private static string CapabilityLabels(string[] capabilities)
        {
            return String.Join(", ", Array.ConvertAll(capabilities, delegate(string capability)
            {
                switch (capability)
                {
                    case "command": return UiLanguage.T("команды", "commands");
                    case "window": return UiLanguage.T("собственные окна", "custom windows");
                    case "settings": return UiLanguage.T("настройки", "settings");
                    case "notification": return UiLanguage.T("уведомления", "notifications");
                    case "background": return UiLanguage.T("фоновая работа", "background operation");
                    case "widget": return UiLanguage.T("виджеты", "widgets");
                    case "reminders.read": return UiLanguage.T("чтение напоминаний за сегодня", "read today's reminders");
                    case "reminders.history": return UiLanguage.T("устаревшее разрешение, доступ отключён", "retired permission, access disabled");
                    case "reminders.write": return UiLanguage.T("создание и изменение напоминаний", "create and modify reminders");
                    default: return capability;
                }
            }));
        }

        // Only the plugin enable control uses this switch; backup consent stays a checkbox.
        private static Style PluginSwitchStyle()
        {
            ControlTemplate template = new ControlTemplate(typeof(CheckBox));
            FrameworkElementFactory line = new FrameworkElementFactory(typeof(StackPanel));
            line.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            line.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            line.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            FrameworkElementFactory track = new FrameworkElementFactory(typeof(Border));
            track.Name = "SwitchTrack";
            track.SetValue(FrameworkElement.WidthProperty, 42.0);
            track.SetValue(FrameworkElement.HeightProperty, 24.0);
            track.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            track.SetValue(Border.BackgroundProperty, FluentUi.SurfaceRaised);
            track.SetValue(Border.BorderBrushProperty, FluentUi.Secondary);
            track.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            FrameworkElementFactory knob = new FrameworkElementFactory(typeof(Border));
            knob.Name = "SwitchKnob";
            knob.SetValue(FrameworkElement.WidthProperty, 16.0);
            knob.SetValue(FrameworkElement.HeightProperty, 16.0);
            knob.SetValue(FrameworkElement.MarginProperty, new Thickness(3, 0, 3, 0));
            knob.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            knob.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            knob.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            knob.SetValue(Border.BackgroundProperty, FluentUi.Secondary);
            track.AppendChild(knob);
            line.AppendChild(track);
            FrameworkElementFactory caption = new FrameworkElementFactory(typeof(ContentPresenter));
            caption.SetValue(FrameworkElement.MarginProperty, new Thickness(9, 0, 0, 0));
            caption.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            caption.SetBinding(ContentPresenter.ContentProperty, new Binding("Content") { RelativeSource = RelativeSource.TemplatedParent });
            line.AppendChild(caption);
            template.VisualTree = line;
            Trigger on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(Border.BackgroundProperty, FluentUi.Accent, "SwitchTrack"));
            on.Setters.Add(new Setter(Border.BorderBrushProperty, FluentUi.Accent, "SwitchTrack"));
            on.Setters.Add(new Setter(Border.BackgroundProperty, FluentUi.Background, "SwitchKnob"));
            on.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right, "SwitchKnob"));
            template.Triggers.Add(on);
            Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BorderBrushProperty, FluentUi.Foreground, "SwitchTrack"));
            focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "SwitchTrack"));
            template.Triggers.Add(focus);
            Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5));
            template.Triggers.Add(disabled);
            Style style = new Style(typeof(CheckBox));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            style.Setters.Add(new Setter(Control.ForegroundProperty, FluentUi.Foreground));
            style.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
            style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
            style.Setters.Add(new Setter(ContentControl.ContentProperty, UiLanguage.T("Плагин выключен", "Plugin disabled")));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, UiLanguage.T("Нажмите, чтобы включить плагин.", "Click to enable the plugin.")));
            Trigger checkedLabel = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            checkedLabel.Setters.Add(new Setter(ContentControl.ContentProperty, UiLanguage.T("Плагин включён", "Plugin enabled")));
            checkedLabel.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, UiLanguage.T("Нажмите, чтобы выключить плагин.", "Click to disable the plugin.")));
            style.Triggers.Add(checkedLabel);
            return style;
        }

        private void Refresh()
        {
            stateUpdates.Clear();
            rows.Children.Clear();
            try
            {
                var plugins = store.List();
                try { recovered = store.ReadRecovered(); }
                catch (Exception error)
                {
                    recovered = new List<PluginBackupItem>();
                    status.Text = UiLanguage.T("Не удалось прочитать восстановленные данные плагинов: ", "Could not read restored plugin data: ") + error.Message;
                }
                if (plugins.Count == 0)
                {
                    TextBlock empty = Label(UiLanguage.T("Плагины пока не установлены.", "No plugins installed yet."), 14, FluentUi.Secondary);
                    empty.Margin = new Thickness(0, 20, 0, 0);
                    rows.Children.Add(empty);
                }
                foreach (InstalledPlugin plugin in plugins) AddRow(plugin);
                foreach (PluginBackupItem item in recovered)
                {
                    if (plugins.Exists(delegate(InstalledPlugin p) { return p.Id == item.Id; })) continue;
                    TextBlock missing = Label(UiLanguage.T("Из резервной копии: ", "From backup: ") + PluginPackageStore.GetDisplayName(item.Id, item.Name) + " · " + item.Version +
                        " (" + item.Id + UiLanguage.T("). Установите пакет вручную.", "). Install the package manually.") +
                        (item.Files.Count > 0 ? UiLanguage.T(" Сохранённые данные доступны после установки.", " Saved data is available after installation.") : ""), 13, FluentUi.Secondary);
                    missing.Margin = new Thickness(0, 9, 0, 5);
                    rows.Children.Add(missing);
                }
                UpdateStates();
            }
            catch (Exception error) { status.Text = UiLanguage.T("Не удалось прочитать список: ", "Could not read the list: ") + error.Message; }
        }

        private void UpdateStates()
        {
            foreach (Action update in stateUpdates) update();
        }

        private async void RunAction(Func<Task> action, string success)
        {
            if (busy) return;
            busy = true; install.IsEnabled = false; rows.IsEnabled = false; catalogHeader.IsEnabled = false; catalogRows.IsEnabled = false;
            status.Text = UiLanguage.T("Выполнение…", "Working…");
            try { await action(); status.Text = success; }
            catch (Exception error) { status.Text = error.Message; }
            finally { busy = false; install.IsEnabled = true; rows.IsEnabled = true; catalogHeader.IsEnabled = true; catalogRows.IsEnabled = true; Refresh(); RenderCatalog(); }
        }

        private void AddRow(InstalledPlugin plugin)
        {
            PluginManifest manifest = plugin.Manifest;
            StackPanel body = new StackPanel();
            Border border = new Border { Child = body, Background = FluentUi.Surface,
                BorderBrush = FluentUi.BorderColor, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(13), Margin = new Thickness(0, 0, 0, 8) };
            border.Tag = "PluginRow:" + plugin.Id;
            rows.Children.Add(border);
            TextBlock name = Label(manifest == null ? plugin.Id : manifest.DisplayName, 17, FluentUi.Foreground);
            name.FontWeight = FontWeights.SemiBold;
            DockPanel heading = new DockPanel();
            FrameworkElement glyph = FluentUi.MenuGlyph("puzzle");
            glyph.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(glyph, Dock.Left); heading.Children.Add(glyph);
            heading.Children.Add(name); body.Children.Add(heading);
            if (manifest != null) body.Children.Add(Label(manifest.Version, 12, FluentUi.Secondary));
            StackPanel technical = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
            string detail = plugin.Id;
            if (manifest != null) detail += " · " + manifest.Version + " · API " + manifest.ApiVersion;
            technical.Children.Add(Label(detail, 12, FluentUi.Secondary));
            if (manifest != null && !String.IsNullOrWhiteSpace(manifest.Publisher))
                technical.Children.Add(Label(UiLanguage.T("Издатель (указан автором): ", "Publisher (as declared by the author): ") + manifest.Publisher, 12, FluentUi.Secondary));
            if (manifest != null && !String.IsNullOrWhiteSpace(manifest.Description))
                body.Children.Add(Label(manifest.Description, 13, FluentUi.Foreground));
            if (manifest != null) technical.Children.Add(Label(UiLanguage.T("Возможности: ", "Capabilities: ") + CapabilityLabels(manifest.Capabilities), 12, FluentUi.Secondary));
            TextBlock liveState = Label("", 12, FluentUi.Secondary);
            liveState.Tag = "PluginState:" + plugin.Id;
            CheckBox enabled = new CheckBox { Style = PluginSwitchStyle(),
                IsChecked = plugin.Enabled, IsEnabled = plugin.Error == null,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 5), Tag = "PluginEnabled:" + plugin.Id };
            System.Windows.Automation.AutomationProperties.SetName(enabled, UiLanguage.T("Включить плагин ", "Enable plugin ") + name.Text);
            enabled.Click += delegate
            {
                bool enable = enabled.IsChecked == true;
                Func<Task> action = delegate { return runtime.SetEnabledAsync(plugin.Id, enable); };
                if (enable && prepareEnable != null)
                {
                    try
                    {
                        action = prepareEnable(plugin);
                        if (action == null) { enabled.IsChecked = false; return; }
                    }
                    catch (Exception error) { enabled.IsChecked = false; status.Text = error.Message; return; }
                }
                RunAction(action, UiLanguage.T("Состояние сохранено.", "State saved."));
            };
            body.Children.Add(enabled);
            body.Children.Add(liveState);
            WrapPanel actions = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
            body.Children.Add(actions);
            ContextMenu extra = new ContextMenu();
            Button start = ButtonFor(UiLanguage.T("Запустить", "Start"), false);
            start.Tag = "PluginStart:" + plugin.Id;
            start.Click += delegate
            {
                bool restart = runtime.State(plugin.Id).Status != "idle";
                RunAction(delegate { return runtime.StartAsync(plugin.Id, restart); }, UiLanguage.T("Плагин запущен.", "Plugin started."));
            };
            MenuItem startAction = AddPluginMenuAction(extra, start, "play");
            bool restartGlyph = false;
            if (manifest != null && (Array.IndexOf(manifest.Capabilities, "command") >= 0 ||
                Array.IndexOf(manifest.Capabilities, "window") >= 0))
            {
                Button commands = ButtonFor(UiLanguage.T("Команды…", "Commands…"), false);
                commands.Tag = "PluginCommands:" + plugin.Id;
                commands.IsEnabled = plugin.Enabled && plugin.Error == null;
                commands.Click += delegate
                {
                    RunAction(delegate { return PluginUiActions.ChooseAsync(this, runtime, plugin.Id, manifest.Version); },
                        UiLanguage.T("Готово.", "Done."));
                };
                actions.Children.Add(commands);
            }
            if (manifest != null && Array.IndexOf(manifest.Capabilities, "settings") >= 0)
            {
                Button settings = ButtonFor(UiLanguage.T("Настройки…", "Settings…"), false);
                settings.Tag = "PluginSettings:" + plugin.Id;
                settings.IsEnabled = plugin.Enabled && plugin.Error == null;
                settings.Click += delegate
                {
                    RunAction(delegate { return runtime.OpenSettingsAsync(plugin.Id, manifest.Version); },
                        UiLanguage.T("Запрос открытия настроек выполнен.", "Settings request completed."));
                };
                actions.Children.Add(settings);
            }
            if (placeWidget != null && manifest != null && Array.IndexOf(manifest.Capabilities, "widget") >= 0)
            {
                foreach (bool indicator in new[] { true, false })
                {
                    bool chosen = indicator;
                    Button place = ButtonFor(chosen ? UiLanguage.T("Добавить индикатор…", "Add indicator…") : UiLanguage.T("Добавить виджет…", "Add widget…"), false);
                    place.Tag = (chosen ? "PluginAddIndicator:" : "PluginAddWidget:") + plugin.Id;
                    place.IsEnabled = plugin.Enabled && plugin.Error == null && (chosen || canPlaceWidget == null || canPlaceWidget());
                    place.Click += delegate { if (!busy && place.IsEnabled) placeWidget(this, chosen, plugin.Id); };
                    AddPluginMenuAction(extra, place, chosen ? "panel-bottom" : "layout-grid");
                }
            }
            stateUpdates.Add(delegate
            {
                PluginRuntimeState state = runtime.State(plugin.Id);
                string value;
                Brush color = FluentUi.Secondary;
                if (plugin.Error != null) { value = UiLanguage.T("Ошибка: ", "Error: ") + plugin.Error; color = Brushes.Salmon; }
                else if (state.Status == "running") { value = UiLanguage.T("Работает", "Running"); color = Brushes.LightGreen; }
                else if (state.Status == "starting") value = UiLanguage.T("Запускается…", "Starting…");
                else if (state.Status == "stopping") value = UiLanguage.T("Останавливается…", "Stopping…");
                else if (state.Status == "error") { value = UiLanguage.T("Ошибка: ", "Error: ") + state.Error; color = Brushes.Salmon; }
                else value = UiLanguage.T("Остановлен", "Stopped");
                liveState.Text = UiLanguage.T("Состояние процесса: ", "Process status: ") + value; liveState.Foreground = color;
                bool restarting = state.Status != "idle";
                start.Content = restarting ? UiLanguage.T("Перезапустить", "Restart") : UiLanguage.T("Запустить", "Start");
                if (restartGlyph != restarting)
                {
                    restartGlyph = restarting;
                    startAction.Icon = CatalogGlyph(restarting ? "rotate-cw" : "play");
                }
                start.IsEnabled = plugin.Enabled && plugin.Error == null &&
                    state.Status != "starting" && state.Status != "stopping";
            });
            if (manifest != null && manifest.Update != null)
            {
                technical.Children.Add(Label(UiLanguage.T("Источник обновлений: ", "Update source: ") + manifest.Update.Repository, 12, FluentUi.Secondary));
                Button online = ButtonFor(UiLanguage.T("Проверить обновления…", "Check for updates…"), false);
                online.Tag = "PluginCheckUpdate:" + plugin.Id;
                online.IsEnabled = plugin.Error == null;
                online.Click += delegate { CheckOnlineUpdate(plugin); };
                AddPluginMenuAction(extra, online, "refresh-cw");
                Button checkpoint = ButtonFor(UiLanguage.T("Создать точку возврата…", "Create rollback point…"), false);
                checkpoint.Tag = "PluginRollbackPoint:" + plugin.Id;
                checkpoint.IsEnabled = plugin.Error == null;
                checkpoint.Click += delegate
                {
                    if (busy || AppDialog.Show(this,
                        UiLanguage.T("Сохранить проверенную локальную копию пакета и файлов из папки данных плагина в профиле AppShelf? Внешние папки не копируются. Копия не отправляется в облако и не шифруется. На время копирования плагин будет остановлен. Может потребоваться до 400 МиБ свободного места.",
                            "Save a verified local copy of the plugin package and files in its AppShelf profile data folder? External folders are not copied. The copy is not uploaded or encrypted. The plugin will stop during copying. Up to 400 MiB of free space may be required."),
                        UiLanguage.T("AppShelf — Точка возврата", "AppShelf — Rollback point"),
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                    RunAction(delegate { return CaptureRollbackPointAsync(plugin); },
                        UiLanguage.T("Локальная точка возврата проверена и сохранена.", "Local rollback point verified and saved."));
                };
                AddPluginMenuAction(extra, checkpoint, "archive");
            }
            Button update = ButtonFor(UiLanguage.T("Обновить из файла…", "Update from file…"), false);
            update.IsEnabled = plugin.Error == null; update.Click += delegate { ChoosePackage(plugin.Id); };
            AddPluginMenuAction(extra, update, "file-up");
            Button remove = ButtonFor(UiLanguage.T("Удалить…", "Remove…"), false);
            remove.Click += delegate
            {
                if (AppDialog.Show(this, UiLanguage.T("Удалить плагин ", "Remove plugin ") + (manifest == null ? plugin.Id : manifest.DisplayName) +
                    UiLanguage.T("?\nПользовательские данные плагина останутся на диске.", "?\nThe plugin's user data will remain on disk."), UiLanguage.T("AppShelf — Плагины", "AppShelf — Plugins"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                RunAction(delegate { return runtime.RemoveAsync(plugin.Id); }, UiLanguage.T("Плагин удалён. Данные сохранены.", "Plugin removed. Data retained."));
            };
            extra.Items.Add(new Separator());
            AddPluginMenuAction(extra, remove, "trash-2");
            Button more = ButtonFor("⋮", false);
            string moreLabel = UiLanguage.T("Действия с плагином", "Plugin actions");
            more.ToolTip = moreLabel;
            System.Windows.Automation.AutomationProperties.SetName(more, moreLabel);
            more.Tag = "PluginActions:" + plugin.Id;
            more.ContextMenu = extra;
            more.Click += delegate
            {
                if (busy) return;
                extra.PlacementTarget = more;
                extra.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                extra.IsOpen = true;
            };
            actions.Children.Add(more);
            if (manifest != null && plugin.Error == null && manifest.BackupFiles != null && manifest.BackupFiles.Length != 0)
            {
                CheckBox backup = new CheckBox { Content = UiLanguage.T("Включать данные в резервные копии", "Include data in backups"),
                    IsChecked = store.BackupDataEnabled(plugin.Id), Foreground = FluentUi.Foreground,
                    Margin = new Thickness(0, 8, 0, 4), Tag = "PluginBackup:" + plugin.Id };
                backup.Click += delegate
                {
                    bool enableBackup = backup.IsChecked == true;
                    if (enableBackup && AppDialog.Show(this,
                        UiLanguage.T("Включать следующие файлы в ручные, автоматические копии и копии перед обновлением?\n\n", "Include the following files in manual, automatic and pre-update backups?\n\n") +
                        String.Join("\n", manifest.BackupFiles) +
                        UiLanguage.T("\n\nАрхив может синхронизироваться с облаком. Содержимое не шифруется.", "\n\nThe archive may be synced to the cloud. Its contents are not encrypted."),
                        UiLanguage.T("AppShelf — Данные плагина", "AppShelf — Plugin data"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    { backup.IsChecked = false; return; }
                    RunAction(delegate { return Task.Run(delegate { store.SetBackupDataEnabled(plugin.Id, enableBackup); }); },
                        UiLanguage.T("Настройка резервирования сохранена.", "Backup preference saved."));
                };
                technical.Children.Add(backup);
            }
            Expander disclosure = new Expander
            {
                Header = UiLanguage.T("Подробнее", "Details"), Content = technical,
                Foreground = FluentUi.Foreground, Margin = new Thickness(0, 6, 0, 0)
            };
            body.Children.Add(disclosure);
            PluginBackupItem saved = recovered.Find(delegate(PluginBackupItem item) { return item.Id == plugin.Id; });
            if (saved != null)
            {
                body.Children.Add(Label(UiLanguage.T("Резервная копия: ", "Backup: ") + saved.Version + " · " + saved.Files.Count + UiLanguage.T(" файлов", " files") +
                    (saved.Enabled ? UiLanguage.T(" · был включён", " · was enabled") : UiLanguage.T(" · был отключён", " · was disabled")), 12, FluentUi.Secondary));
                if (saved.Files.Count != 0)
                {
                    Button restore = ButtonFor(UiLanguage.T("Восстановить данные…", "Restore data…"), false);
                    restore.Margin = new Thickness(0, 10, 6, 4);
                    restore.Tag = "PluginRestore:" + plugin.Id;
                    restore.IsEnabled = manifest != null && plugin.Error == null && manifest.Version == saved.Version;
                    restore.Click += delegate
                    {
                        // An explicit restore always retains a safety copy, even without automatic backups.
                        string restoreRoot;
                        try
                        {
                            restoreRoot = String.IsNullOrWhiteSpace(backupRoot) ?
                                Path.Combine(ConfigStore.DirectoryPath, "Backups") : BackupAutomation.ValidateRoot(backupRoot);
                        }
                        catch (Exception error)
                        {
                            AppDialog.Show(this, error.Message, UiLanguage.T("AppShelf — Плагины", "AppShelf — Plugins"), MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }
                        if (AppDialog.Show(this, UiLanguage.T("Остановить и отключить плагин, затем заменить перечисленные файлы сохранёнными данными?\n\n", "Stop and disable the plugin, then replace the listed files with saved data?\n\n") +
                            String.Join("\n", saved.Files.ConvertAll(delegate(PluginBackupFile file) { return file.Path; }).ToArray()) +
                            UiLanguage.T("\n\nТекущие файлы будут сохранены в папке резервных копий. Остальные данные не изменятся.", "\n\nCurrent files will be saved in the backup folder. Other data will not change."),
                            UiLanguage.T("AppShelf — Восстановление данных плагина", "AppShelf — Restore plugin data"), MessageBoxButton.YesNo, MessageBoxImage.Warning)
                            != MessageBoxResult.Yes) return;
                        RunAction(delegate { return runtime.RestoreDataAsync(plugin.Id, saved.Version,
                            restoreRoot); }, UiLanguage.T("Данные восстановлены. Плагин отключён; включите его при необходимости.", "Data restored. The plugin is disabled; enable it if needed."));
                    };
                    body.Children.Add(restore);
                }
            }
        }

        private static string DroppedPackage(IDataObject data)
        {
            if (!data.GetDataPresent(DataFormats.FileDrop)) return null;
            string[] files = data.GetData(DataFormats.FileDrop) as string[];
            return files != null && files.Length == 1 &&
                String.Equals(Path.GetExtension(files[0]), ".asplugin", StringComparison.OrdinalIgnoreCase) ? files[0] : null;
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Effects = !busy && DroppedPackage(e.Data) != null ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            string path = DroppedPackage(e.Data);
            if (!busy && path != null) Install(path, null);
        }

        private void ChoosePackage(string expectedId)
        {
            if (busy) return;
            OpenFileDialog picker = new OpenFileDialog { Filter = UiLanguage.T("Пакеты AppShelf (*.asplugin)|*.asplugin", "AppShelf packages (*.asplugin)|*.asplugin"),
                CheckFileExists = true, Multiselect = false, Title = UiLanguage.T("Выберите пакет плагина", "Select a plugin package") };
            if (picker.ShowDialog(this) == true) Install(picker.FileName, expectedId);
        }

        private static AppUpdate.PluginRelease ChooseOnlineRelease(Window owner, PluginManifest installed, AppUpdate.PluginRelease[] releases, string metadataNotice, out bool downloadOnly)
        {
            Window dialog = new Window { Owner = owner, Title = UiLanguage.T("AppShelf — Обновление плагина", "AppShelf — Plugin update"),
                Width = 540, Height = 450, MinWidth = 360, MinHeight = 280,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            FluentUi.PrepareWindow(dialog);
            DockPanel layout = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = layout;
            StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(buttons, Dock.Bottom); layout.Children.Add(buttons);
            Button installRelease = ButtonFor(UiLanguage.T("Скачать и установить…", "Download and install…"), true);
            Button download = ButtonFor(UiLanguage.T("Скачать файл…", "Download file…"), false);
            Button cancel = ButtonFor(UiLanguage.T("Отмена", "Cancel"), false);
            buttons.Children.Add(installRelease); buttons.Children.Add(download); buttons.Children.Add(cancel);
            StackPanel header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            DockPanel.SetDock(header, Dock.Top); layout.Children.Add(header);
            header.Children.Add(Label(installed.DisplayName + UiLanguage.T(" · установлена ", " · installed version ") + installed.Version, 18, FluentUi.Foreground));
            header.Children.Add(Label(UiLanguage.T("Источник: ", "Source: ") + installed.Update.Repository, 12, FluentUi.Secondary));
            if (!String.IsNullOrWhiteSpace(metadataNotice))
                header.Children.Add(Label(metadataNotice, 12, FluentUi.Secondary));
            ComboBox choices = new ComboBox { MinHeight = 34, Margin = new Thickness(0, 8, 0, 0) };
            FluentUi.StyleComboBox(choices);
            foreach (AppUpdate.PluginRelease item in releases)
                choices.Items.Add(new ComboBoxItem { Content = item.Version + (item.Version == installed.Version ? UiLanguage.T(" — установлена, повторное скачивание", " — installed, repeat download") : "") + (item.Preview ? UiLanguage.T(" (предварительный выпуск)", " (pre-release)") : UiLanguage.T(" (стабильный)", " (stable)")), Tag = item });
            header.Children.Add(choices);
            StackPanel notes = new StackPanel();
            ScrollViewer scroll = new ScrollViewer { Content = notes, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            FluentUi.StyleSettingsScroll(scroll); layout.Children.Add(scroll);
            AppUpdate.PluginRelease selected = null, result = null;
            bool saveOnly = false;
            choices.SelectionChanged += delegate
            {
                ComboBoxItem item = choices.SelectedItem as ComboBoxItem;
                selected = item == null ? null : (AppUpdate.PluginRelease)item.Tag;
                installRelease.IsEnabled = selected != null && AppUpdate.CanInstallPlugin(selected.Version, installed.Version);
                download.IsEnabled = selected != null;
                notes.Children.Clear();
                if (selected != null) ReleaseNotesView.Render(notes, ReleaseNotesView.LocalizedNotes(selected.Notes), FluentUi.Foreground, FluentUi.Accent, false);
            };
            installRelease.Click += delegate { if (selected != null) { result = selected; dialog.DialogResult = true; } };
            download.Click += delegate { if (selected != null) { result = selected; saveOnly = true; dialog.DialogResult = true; } };
            cancel.Click += delegate { dialog.DialogResult = false; };
            choices.SelectedIndex = 0;
            dialog.ShowDialog();
            downloadOnly = saveOnly;
            return result;
        }

        private static MenuItem AddPluginMenuAction(ContextMenu menu, Button action, string icon)
        {
            MenuItem item = new MenuItem { Tag = action.Tag, Icon = CatalogGlyph(icon) };
            item.SetBinding(HeaderedItemsControl.HeaderProperty, new System.Windows.Data.Binding("Content") { Source = action });
            item.SetBinding(UIElement.IsEnabledProperty, new System.Windows.Data.Binding("IsEnabled") { Source = action });
            item.Click += delegate
            {
                if (action.IsEnabled) action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            menu.Items.Add(item);
            return item;
        }

        private async Task CaptureRollbackPointAsync(InstalledPlugin plugin)
        {
            bool wasRunning = false;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo captureFailure = null;
            try
            {
                await Task.Run(delegate
                {
                    store.CreateCatalogRollbackPoint(plugin.Id, plugin.Manifest.Version,
                        delegate(string id) { return runtime.BeforeCatalogDowngrade(id, out wasRunning); });
                });
            }
            catch (Exception error) { captureFailure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error); }
            if (wasRunning)
            {
                try { await runtime.StartAsync(plugin.Id, false); }
                catch (Exception error)
                {
                    if (captureFailure == null)
                        throw new InvalidOperationException(UiLanguage.T("Копия сохранена, но плагин не перезапустился.", "Snapshot saved, but the plugin did not restart."), error);
                }
            }
            if (captureFailure != null) captureFailure.Throw();
        }

        private async void CheckOnlineUpdate(InstalledPlugin plugin)
        {
            if (busy || plugin.Manifest == null || plugin.Manifest.Update == null) return;
            busy = true; install.IsEnabled = false; rows.IsEnabled = false; catalogHeader.IsEnabled = false; catalogRows.IsEnabled = false;
            try
            {
                status.Text = await RunOnlineUpdate(this, store, runtime, backupRoot, backupBeforeUpdate, plugin,
                    delegate(string message) { status.Text = message; }, null, restartNotifier);
            }
            finally { busy = false; install.IsEnabled = true; rows.IsEnabled = true; catalogHeader.IsEnabled = true; catalogRows.IsEnabled = true; Refresh(); RenderCatalog(); }
        }

        internal static async Task<string> RunOnlineUpdate(Window owner, PluginPackageStore store, PluginRuntime runtime,
            string backupRoot, bool backupBeforeUpdate, InstalledPlugin plugin, Action<string> report, Action<PluginManifest> installed = null,
            Action<string, Exception> restarted = null)
        {
            try
            {
                report(UiLanguage.T("Проверка источника обновлений…", "Checking update source…"));
                AppUpdate.PluginCheckResult check = await Task.Run(delegate {
                    return AppUpdate.CheckPluginManually(plugin.Manifest.Update.Repository, plugin.Manifest.Version);
                });
                string metadataNotice = check.CheckedUtc.HasValue
                    ? UiLanguage.T("Метаданные проверены: ", "Metadata verified: ") + check.CheckedUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss") : "";
                if (check.FromCache) metadataNotice += UiLanguage.T("\nИспользуется сохранённый результат; файл будет проверен по SHA-256.", "\nUsing cached metadata; the file will be verified against SHA-256.");
                if (check.RetryUtc.HasValue) metadataNotice += UiLanguage.T("\nИсточник ограничил запросы до ", "\nSource limited requests until ") + check.RetryUtc.Value.ToLocalTime().ToString("g");
                if (check.Error != null) metadataNotice += UiLanguage.T("\nИсточник недоступен: ", "\nSource unavailable: ") + check.Error;
                AppUpdate.PluginRelease[] releases = check.Releases;
                if (releases == null || releases.Length == 0) { return UiLanguage.T("Нет проверенных метаданных для скачивания. ", "No verified metadata for downloading. ") + metadataNotice; }
                bool downloadOnly;
                AppUpdate.PluginRelease chosen = ChooseOnlineRelease(owner, plugin.Manifest, releases, metadataNotice, out downloadOnly);
                if (chosen == null) { return UiLanguage.T("Обновление отменено.", "Update canceled."); }
                if (!downloadOnly && !AppUpdate.CanInstallPlugin(chosen.Version, plugin.Manifest.Version))
                    throw new InvalidDataException(UiLanguage.T("Установка более старой версии запрещена.", "Installing an older version is blocked."));
                return await AcquireRelease(owner, store, runtime, backupRoot, backupBeforeUpdate, plugin.Id, chosen, downloadOnly, report, installed, restarted);
            }
            catch (AppUpdate.GithubRateLimitException error) { return UiLanguage.T("GitHub временно ограничил запросы. Повторите после ", "GitHub temporarily limited requests. Try again after ") + error.RetryUtc.ToLocalTime().ToString("g") + "."; }
            catch (Exception error) { return UiLanguage.T("Не удалось обновить плагин: ", "Could not update plugin: ") + error.Message; }
        }

        private static async Task<string> AcquireRelease(Window owner, PluginPackageStore store, PluginRuntime runtime,
            string backupRoot, bool backupBeforeUpdate, string expectedId, AppUpdate.PluginRelease chosen, bool downloadOnly,
            Action<string> report, Action<PluginManifest> installed = null, Action<string, Exception> restarted = null,
            string olderCurrentVersion = null)
        {
            string folder = null;
            try
            {
                string destination = null;
                if (downloadOnly)
                {
                    Microsoft.Win32.SaveFileDialog picker = new Microsoft.Win32.SaveFileDialog {
                        Filter = UiLanguage.T("Пакеты AppShelf (*.asplugin)|*.asplugin", "AppShelf packages (*.asplugin)|*.asplugin"),
                        FileName = Path.GetFileNameWithoutExtension(chosen.Asset) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".asplugin",
                        OverwritePrompt = false };
                    if (picker.ShowDialog(owner) != true) return UiLanguage.T("Скачивание отменено.", "Download canceled.");
                    destination = picker.FileName;
                }
                folder = Path.Combine(Path.GetTempPath(), "AppShelf-PluginUpdate-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, chosen.Asset);
                report(UiLanguage.T("Загрузка и проверка SHA-256…", "Downloading and verifying SHA-256…"));
                await Task.Run(delegate { AppUpdate.DownloadPluginRelease(chosen, path); });
                report(UiLanguage.T("Проверка пакета…", "Validating package…"));
                if (downloadOnly)
                {
                    await Task.Run(delegate {
                        PluginManifest candidate = PluginPackageStore.ReadArchivedManifest(path, expectedId);
                        ValidateReleaseManifest(candidate, chosen);
                        AppUpdate.SaveVerifiedFile(path, chosen.Sha256, destination);
                    });
                    return UiLanguage.T("Пакет скачан и проверен, без установки: ", "Package downloaded and verified, without installation: ") + destination;
                }
                if (olderCurrentVersion != null)
                {
                    PluginManifest older = await Task.Run(delegate
                    {
                        bool wasRunning = false;
                        return store.InstallOlderCatalogWithRecovery(path, expectedId, chosen.Version, chosen.Repository, olderCurrentVersion, chosen.Sha256,
                            delegate(PluginManifest candidate)
                            {
                                ValidateReleaseManifest(candidate, chosen);
                                return owner.Dispatcher.Invoke(new Func<bool>(delegate
                                {
                                    return AppDialog.Show(owner, candidate.DisplayName + " " + olderCurrentVersion + " → " + candidate.Version +
                                        "\nID: " + candidate.Id + "\nGitHub: " + chosen.Repository +
                                        UiLanguage.T("\nИздатель не проверен: ", "\nUnverified publisher: ") + (candidate.Publisher ?? "—") +
                                        UiLanguage.T("\nВозможности: ", "\nCapabilities: ") + CapabilityLabels(candidate.Capabilities) +
                                        UiLanguage.T("\n\nБудут использованы данные этой версии, если проверенная копия найдена. Текущий пакет и данные из папки плагина в профиле AppShelf сохранятся на этом компьютере. Внешние папки не копируются. Старая версия останется выключенной.",
                                            "\n\nA verified data snapshot for this version will be used if required. The current package and data in its AppShelf profile folder stay in a separate local copy. External folders are not copied. The older plugin stays disabled.") +
                                        UiLanguage.T("\n\nПлагин — сторонняя программа с правами вашей учётной записи. Установить именно эту старую версию?",
                                            "\n\nA plugin is third-party software running with your account permissions. Install this specific older version?"),
                                        UiLanguage.T("AppShelf — Установка старой версии", "AppShelf — Install older version"),
                                        MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
                                }));
                            }, delegate(string id) { return runtime.BeforeCatalogDowngrade(id, olderCurrentVersion, out wasRunning); },
                            delegate(string id)
                            {
                                if (wasRunning) runtime.ResumePriorCatalogPluginWithinReservation(id, olderCurrentVersion);
                            });
                    });
                    if (older == null) return UiLanguage.T("Установка старой версии отменена.", "Older version installation canceled.");
                    if (installed != null) installed(older);
                    return UiLanguage.T("Установлена старая версия ", "Installed older version ") + older.DisplayName + " " + older.Version +
                        UiLanguage.T(". Плагин выключен. Прежняя пара пакета и данных сохранена в профиле: ",
                            ". The plugin is disabled. The previous package and data pair is retained in the profile: ") +
                        Path.Combine("Plugins", "CatalogRollback-v2", expectedId);
                }
                PluginManifest manifest = await InstallPackageAsync(owner, store, runtime, backupRoot, backupBeforeUpdate, path, expectedId, chosen);
                if (manifest == null) return UiLanguage.T("Установка отменена.", "Installation canceled.");
                string completion = await CompleteInstallAsync(store, runtime, manifest, restarted);
                if (installed != null) installed(manifest);
                return UiLanguage.T("Установлен ", "Installed ") + manifest.DisplayName + " " + manifest.Version + UiLanguage.T(". ", ". ") + completion;
            }
            finally
            {
                if (folder != null) try { Directory.Delete(folder, true); } catch (Exception error) { ConfigStore.Log(error); }
            }
        }

        // Restore the user's pre-update enable state after a successful installation.
        // A first installation stays disabled; an enabled plugin restarts automatically;
        // a failed automatic start keeps the plugin enabled for a manual restart.
        // The await stays on the caller's UI context: the restart callback owns UI state.
        private static async Task<string> CompleteInstallAsync(PluginPackageStore store, PluginRuntime runtime,
            PluginManifest manifest, Action<string, Exception> restarted)
        {
            Exception failure = null;
            bool attempted = false;
            try { attempted = await runtime.StartUpdatedAsync(manifest.Id); }
            catch (Exception error) { failure = error; }
            if (restarted != null)
            {
                try { restarted(manifest.Id, failure); }
                catch (Exception callback) { ConfigStore.Log(callback); }
            }
            if (failure != null)
                return UiLanguage.T("Плагин включён, но не запустился автоматически: ", "The plugin is enabled but did not start automatically: ") +
                    failure.Message + UiLanguage.T(" Запустите его вручную.", " Start it manually.");
            if (!attempted)
                return UiLanguage.T("Плагин остался выключенным; включите его переключателем в списке.", "The plugin remains disabled; enable it using the switch in the list.");
            return UiLanguage.T("Плагин снова включён; индикаторы обновятся автоматически.", "The plugin is enabled again; indicators refresh automatically.");
        }

        // Confirmation applies to the validated staged bytes, not to a second read.
        private static void ValidateReleaseManifest(PluginManifest candidate, AppUpdate.PluginRelease release)
        {
            if (release != null && (candidate.Version != release.Version || candidate.Update == null ||
                candidate.Update.Provider != "github" || !String.Equals(candidate.Update.Repository, release.Repository, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(UiLanguage.T("Версия или источник пакета не соответствует выбранному релизу.", "The package version or source does not match the selected release."));
        }

        private Task<PluginManifest> InstallCoreAsync(string path, string expectedId, AppUpdate.PluginRelease release)
        {
            return InstallPackageAsync(this, store, runtime, backupRoot, backupBeforeUpdate, path, expectedId, release);
        }

        private static Task<PluginManifest> InstallPackageAsync(Window owner, PluginPackageStore store, PluginRuntime runtime,
            string backupRoot, bool backupBeforeUpdate, string path, string expectedId, AppUpdate.PluginRelease release)
        {
            return Task.Run(delegate
            {
                return store.Install(path, delegate(PluginManifest candidate)
                {
                    ValidateReleaseManifest(candidate, release);
                    return owner.Dispatcher.Invoke(new Func<bool>(delegate
                    {
                        return AppDialog.Show(owner, candidate.DisplayName + " " + candidate.Version +
                            "\nID: " + candidate.Id +
                            UiLanguage.T("\nИздатель (не проверен): ", "\nPublisher (unverified): ") + (String.IsNullOrWhiteSpace(candidate.Publisher) ? UiLanguage.T("не указан", "not specified") : candidate.Publisher) +
                            UiLanguage.T("\nФайл: ", "\nFile: ") + Path.GetFileName(path) +
                            UiLanguage.T("\nИсточник обновлений: ", "\nUpdate source: ") + (candidate.Update == null ? UiLanguage.T("не указан", "not specified") : candidate.Update.Repository) +
                            UiLanguage.T("\nВозможности: ", "\nCapabilities: ") + CapabilityLabels(candidate.Capabilities) +
                            UiLanguage.T("\n\nПлагин — сторонняя программа с правами вашей учётной записи. ", "\n\nA plugin is a third-party program running with your account's permissions. ") +
                            UiLanguage.T("Устанавливайте только пакеты из доверенных источников. ", "Install packages only from trusted sources. ") +
                            UiLanguage.T("Новый плагин после установки будет выключен; обновление ранее включённого плагина запустит его снова.\n\nДоверять этому пакету и установить его?", "A newly installed plugin stays disabled; updating a previously enabled plugin restarts it.\n\nTrust and install this package?"),
                            UiLanguage.T("AppShelf — Доверие к плагину", "AppShelf — Trust plugin"), MessageBoxButton.YesNo,
                            MessageBoxImage.Warning) == MessageBoxResult.Yes;
                    }));
                }, expectedId, runtime.BeforePackageCommit,
                    !backupBeforeUpdate || String.IsNullOrWhiteSpace(backupRoot) ? null : BackupAutomation.ValidateRoot(backupRoot),
                    backupBeforeUpdate, release == null ? null : release.Sha256, true);
            });
        }

        private async void Install(string path, string expectedId)
        {
            if (busy) return;
            busy = true; install.IsEnabled = false; rows.IsEnabled = false; catalogHeader.IsEnabled = false; catalogRows.IsEnabled = false;
            status.Text = UiLanguage.T("Проверка пакета…", "Validating package…");
            try
            {
                PluginManifest manifest = await InstallCoreAsync(path, expectedId, null);
                status.Text = manifest == null ? UiLanguage.T("Установка отменена.", "Installation canceled.") :
                    UiLanguage.T("Установлен ", "Installed ") + manifest.DisplayName + " " + manifest.Version + UiLanguage.T(". ", ". ") +
                    await CompleteInstallAsync(store, runtime, manifest, restartNotifier);
            }
            catch (Exception error) { status.Text = UiLanguage.T("Не удалось установить пакет: ", "Could not install package: ") + error.Message; }
            finally { busy = false; install.IsEnabled = true; rows.IsEnabled = true; catalogHeader.IsEnabled = true; catalogRows.IsEnabled = true; Refresh(); RenderCatalog(); }
        }
    }

    internal static class PluginUiActions
    {
        internal static string LiteralMenuText(string value)
        {
            // WPF menu headers otherwise interpret underscores as access keys.
            return (value ?? "").Replace("_", "__");
        }

        internal static async Task ChooseAsync(Window owner, PluginRuntime runtime, string id, string version)
        {
            PluginCommand[] commands = await runtime.GetCommandsAsync(id, version);
            if (commands.Length == 0)
            {
                AppDialog.Show(owner, UiLanguage.T("Плагин не предоставил команд.", "The plugin provided no commands."), UiLanguage.T("AppShelf — Плагины", "AppShelf — Plugins"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            PluginCommand chosen = commands.Length == 1 ? commands[0] : null;
            if (chosen == null)
            {
                Window dialog = new Window { Owner = owner, Title = UiLanguage.T("AppShelf — Команды плагина", "AppShelf — Plugin commands"),
                    Width = 420, Height = 360, MinWidth = 300, MinHeight = 220,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner };
                FluentUi.PrepareWindow(dialog);
                StackPanel list = new StackPanel { Margin = new Thickness(15) };
                ScrollViewer scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                FluentUi.StyleSettingsScroll(scroll);
                dialog.Content = scroll;
                foreach (PluginCommand command in commands)
                {
                    PluginCommand item = command;
                    Button button = new Button { Content = new TextBlock { Text = item.Label, TextWrapping = TextWrapping.Wrap },
                        Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 6),
                        Foreground = FluentUi.Foreground, Background = FluentUi.SurfaceRaised,
                        BorderBrush = FluentUi.BorderColor, MinHeight = 34 };
                    button.Click += delegate { chosen = item; dialog.DialogResult = true; };
                    list.Children.Add(button);
                }
                if (dialog.ShowDialog() != true) return;
            }
            await runtime.InvokeAsync(id, version, chosen.Id);
        }
    }

    // The only special migration is an explicit user-approved transition from the
    // historical built-in monitor to its separately installed replacement.
    internal static class NetworkPluginMigration
    {
        internal const string Id = "appshelf.network";
        [DataContract]
        private sealed class Seed
        {
            [DataMember(Name = "showNetwork")] public bool Enabled;
            [DataMember(Name = "networkCheck1Mode", EmitDefaultValue = false)] public string Mode1;
            [DataMember(Name = "networkCheck1Target", EmitDefaultValue = false)] public string Target1;
            [DataMember(Name = "networkCheck2Mode", EmitDefaultValue = false)] public string Mode2;
            [DataMember(Name = "networkCheck2Target", EmitDefaultValue = false)] public string Target2;
        }

        internal static AppConfig Prepare(AppConfig source, string version, IEnumerable<string> keys, string directory)
        {
            AppConfig next = source.Copy();
            if (next.NetworkPluginMigrated) return next;
            if (next.WidgetIndicators == null) next.WidgetIndicators = new List<PluginWidgetPlacementConfig>();
            foreach (string key in keys)
            {
                if (key != "network1" && key != "network2" && key != "route") continue;
                if (next.WidgetIndicators.Exists(delegate(PluginWidgetPlacementConfig item) {
                    return item.PluginId == Id && item.WidgetId == key;
                })) continue;
                if (next.WidgetIndicators.Count >= 6)
                    throw new InvalidOperationException(UiLanguage.T("Недостаточно места для переноса сетевых индикаторов. Освободите место в нижней панели и повторите.", "Not enough room to migrate network indicators. Free up space in the bottom panel and try again."));
                string title = key == "route" ? UiLanguage.T("Сеть", "Network") :
                    LegacyNetworkTargets.Label(LegacyNetworkTargets.Resolve(source, key == "network1" ? 1 : 2), key == "network1" ? 1 : 2);
                if (title.Length > 100) title = title.Substring(0, 99) + "…";
                next.WidgetIndicators.Add(new PluginWidgetPlacementConfig {
                    PluginId = Id, WidgetId = key, Version = version, Title = title, Size = "indicator"
                });
            }
            PluginWidgetGroupConfig.Validate(next.WidgetGroups, next.WidgetIndicators);
            string path = Path.Combine(directory, "network-settings.json");
            if (!File.Exists(path))
            {
                LegacyNetworkTargets.Target target; string error;
                if (!LegacyNetworkTargets.TryParse(source.NetworkCheck1Mode, source.NetworkCheck1Target, 1, out target, out error) ||
                    !LegacyNetworkTargets.TryParse(source.NetworkCheck2Mode, source.NetworkCheck2Target, 2, out target, out error))
                    throw new InvalidDataException(error);
                string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (FileStream stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        new DataContractJsonSerializer(typeof(Seed)).WriteObject(stream, new Seed {
                            Enabled = source.ShowNetwork, Mode1 = source.NetworkCheck1Mode, Target1 = source.NetworkCheck1Target,
                            Mode2 = source.NetworkCheck2Mode, Target2 = source.NetworkCheck2Target
                        });
                        stream.Flush(true);
                    }
                    // Never overwrite a plugin's independently created or restored settings.
                    try { File.Move(temp, path); }
                    catch (IOException) { if (!File.Exists(path)) throw; }
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            next.NetworkPluginMigrated = true;
            return next;
        }
    }

    public sealed partial class MainWindow
    {
        private PluginRuntime _pluginRuntime;
        private DispatcherTimer _pluginHealthTimer;
        private DispatcherTimer _pluginReminderTimer;
        private bool _pluginReminderSyncBusy;
        private DispatcherTimer _pluginNoticeTimer;
        private readonly Queue<PluginDelivery> _pluginNotices = new Queue<PluginDelivery>();
        private bool _pluginRuntimeStopping;
        private bool _pluginResumeInProgress;
        private PowerModeChangedEventHandler _pluginPowerHandler;

        private Func<Task> PrepareNetworkPluginEnable(Window owner, InstalledPlugin plugin)
        {
            PluginRuntime runtime = GetPluginRuntime();
            if (plugin.Id != NetworkPluginMigration.Id || _config.NetworkPluginMigrated)
                return delegate { return runtime.SetEnabledAsync(plugin.Id, true); };
            if (!_canSave) { ShowSaveDisabled(); return null; }
            foreach (string capability in new[] { "background", "widget", "settings", "command" })
                if (Array.IndexOf(plugin.Manifest.Capabilities, capability) < 0)
                    throw new InvalidDataException(UiLanguage.T("Пакет не поддерживает перенос прежних сетевых проверок.", "The package does not support migration of legacy network checks."));
            if (AppDialog.Show(owner, UiLanguage.T("Перенести прежние настройки сетевых проверок в плагин «Сеть»?\n\n", "Migrate legacy network check settings to the Network plugin?\n\n") +
                UiLanguage.T("Существующий файл настроек плагина не будет заменён. Сетевые индикаторы перейдут в панель индикаторов плагинов; ", "The existing plugin settings file will not be replaced. Network indicators will move to the plugin indicator panel; ") +
                UiLanguage.T("встроенный монитор больше не входит в ядро. Настройки прежней версии сохранятся для отката.", "the built-in monitor is no longer part of the core. Legacy settings will be retained for rollback."),
                UiLanguage.T("AppShelf — перенос сети", "AppShelf — Network migration"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return null;
            List<string> keys = new List<string>();
            if (_config.ShowNetwork)
            {
                // Read the original persisted mode for legacy network migration, not the current adaptive presentation.
                string mode = _config.BottomPanelMode;
                if (mode == "compact") keys.AddRange(BottomPanelFavorites(_config));
                else if (mode != "categories" || BottomPanelCategories(_config).Contains("network"))
                    keys.AddRange(new[] { "network1", "network2", "route" });
            }
            PluginPackageStore store = new PluginPackageStore(ConfigStore.DirectoryPath);
            string directory = store.GetDataDirectory(plugin.Id);
            // Validate capacity and seed data before launching the replacement.
            // Only commit placement/marker after the plugin successfully starts.
            NetworkPluginMigration.Prepare(_config, plugin.Manifest.Version, keys, directory);
            return async delegate
            {
                Exception failure = null;
                try
                {
                    await runtime.SetEnabledAsync(plugin.Id, true);
                    // Rebase on live config: geometry/reminder timers may have saved
                    // unrelated fields while the plugin process was starting.
                    AppConfig pending = NetworkPluginMigration.Prepare(_config, plugin.Manifest.Version, keys, directory);
                    if (!SaveConfigChanges(pending, false))
                        throw new IOException(UiLanguage.T("Не удалось сохранить раскладку после переноса сети.", "Could not save the layout after network migration."));
                }
                catch (Exception original) { failure = original; }
                // C# 5 does not permit await inside a catch block.
                if (failure != null)
                {
                    try { await runtime.SetEnabledAsync(plugin.Id, false); }
                    catch (Exception rollback)
                    {
                        ConfigStore.Log(failure);
                        ConfigStore.Log(rollback);
                        throw new IOException(UiLanguage.T("Перенос не завершён, не удалось отключить плагин: ", "Migration incomplete; could not disable the plugin: ") + rollback.Message, failure);
                    }
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                }
                if (_pluginWidgets != null) _pluginWidgets.RestoreLayout(_config.WidgetGroups, _config.WidgetIndicators);
                UpdateMonitorVisibility();
                RenderTiles();
                if (_pluginWidgets != null && !_pluginRuntimeStopping)
                    await _pluginWidgets.RefreshVisibleAsync(
                        delegate { return !_pluginRuntimeStopping && WidgetsInFreeLayout() && IsVisible && WindowState != WindowState.Minimized; },
                        delegate { return !_pluginRuntimeStopping && IsVisible && WindowState != WindowState.Minimized; });
            };
        }

        private PluginRuntime GetPluginRuntime()
        {
            if (_pluginRuntime == null)
                _pluginRuntime = new PluginRuntime(new PluginPackageStore(ConfigStore.DirectoryPath), 5000,
                    UiLanguage.Current, PluginForeground.Begin, SystemPluginTimeSource.Instance, PluginDiagnostics.Write);
            return _pluginRuntime;
        }

        private async void StartPluginRuntime()
        {
            if (_pluginHealthTimer != null) return;
            PluginRuntime runtime = GetPluginRuntime();
            runtime.PluginRecovered = HandlePluginRecovered;
            try
            {
                _pluginPowerHandler = OnPluginPowerModeChanged;
                Microsoft.Win32.SystemEvents.PowerModeChanged += _pluginPowerHandler;
            }
            catch (Exception error) { ConfigStore.Log(error); }
            _pluginHealthTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _pluginHealthTimer.Tick += async delegate
            {
                if (_pluginRuntimeStopping || _pluginResumeInProgress) return;
                try { if (runtime.DetectWake()) return; } catch (Exception error) { ConfigStore.Log(error); }
                if (runtime.IsSuspended || runtime.IsResumeRecoveryPending) return;
                try
                {
                    int muteGeneration = _notificationMuteGeneration;
                    List<PluginDelivery> deliveries = await runtime.CheckHealthAsync();
                    if (_pluginRuntimeStopping) return;
                    if (_pluginWidgets != null)
                    {
                        _pluginWidgets.InvalidateStopped();
                        await _pluginWidgets.RefreshVisibleAsync(delegate { return !_pluginRuntimeStopping && WidgetsInFreeLayout() && IsVisible && WindowState != WindowState.Minimized; },
                            delegate { return !_pluginRuntimeStopping && IsVisible && WindowState != WindowState.Minimized; });
                        if (_pluginRuntimeStopping) return;
                    }
                    // Discard a batch spanning a mute transition; no stale
                    // queued notification may leak out after unmuting.
                    if (!_notificationsMuted && muteGeneration == _notificationMuteGeneration)
                        foreach (PluginDelivery delivery in deliveries)
                            if (_pluginNotices.Count < 12) _pluginNotices.Enqueue(delivery);
                    if (_pluginNotices.Count > 0 && _pluginNoticeTimer != null && !_pluginNoticeTimer.IsEnabled)
                    {
                        DeliverPluginNotice();
                        if (_pluginNotices.Count > 0) _pluginNoticeTimer.Start();
                    }
                }
                catch (Exception error) { ConfigStore.Log(error); }
            };
            _pluginNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _pluginNoticeTimer.Tick += delegate { DeliverPluginNotice(); };
            _pluginHealthTimer.Start();
            _pluginReminderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _pluginReminderTimer.Tick += async delegate
            {
                if (_pluginRuntimeStopping || _pluginResumeInProgress) return;
                try { if (runtime.DetectWake()) return; } catch (Exception error) { ConfigStore.Log(error); }
                if (runtime.IsSuspended || runtime.IsResumeRecoveryPending ||
                    _pluginReminderSyncBusy || !runtime.HasReminderReaders()) return;
                _pluginReminderSyncBusy = true;
                try
                {
                    PluginReminderSnapshot snapshot = CreatePluginReminderSnapshot(DateTime.Now);
                    await runtime.SyncReminderReadersAsync(snapshot, delegate(PluginReminderAction action, System.Threading.CancellationToken cancel)
                    {
                        return Dispatcher.InvokeAsync(new Func<PluginReminderResult>(delegate
                        {
                            cancel.ThrowIfCancellationRequested();
                            if (_pluginRuntimeStopping)
                                return new PluginReminderResult { Sequence = action.Sequence, Status = "unavailable" };
                            return ConfirmPluginReminderAction(action, cancel);
                        }), DispatcherPriority.Normal, cancel).Task.GetAwaiter().GetResult();
                    }, delegate(PluginHistoryQuery query, System.Threading.CancellationToken cancel)
                    {
                        return Dispatcher.InvokeAsync(new Func<PluginHistoryResult>(delegate
                        {
                            cancel.ThrowIfCancellationRequested();
                            return CreatePluginHistoryResult(query,DateTime.Now);
                        }), DispatcherPriority.Normal, cancel).Task.GetAwaiter().GetResult();
                    });
                }
                catch (Exception error) { ConfigStore.Log(error); }
                finally { _pluginReminderSyncBusy = false; }
            };
            _pluginReminderTimer.Start();
            try
            {
                await runtime.StartBackgroundsAsync();
                if (!_pluginRuntimeStopping && _pluginWidgets != null)
                    await _pluginWidgets.RefreshVisibleAsync(delegate { return !_pluginRuntimeStopping && WidgetsInFreeLayout() && IsVisible && WindowState != WindowState.Minimized; },
                            delegate { return !_pluginRuntimeStopping && IsVisible && WindowState != WindowState.Minimized; });
            }
            catch (Exception error) { ConfigStore.Log(error); }
        }

        private void OnPluginPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (_pluginRuntimeStopping) return;
            try
            {
                if (e.Mode == PowerModes.Suspend)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (!_pluginRuntimeStopping) GetPluginRuntime().NotifySuspend();
                    }));
                }
                else if (e.Mode == PowerModes.Resume)
                {
                    Dispatcher.BeginInvoke(new Action(delegate { BeginPluginResumeRecovery(); }));
                }
            }
            catch (Exception error) { ConfigStore.Log(error); }
        }

        private async void BeginPluginResumeRecovery()
        {
            if (_pluginRuntimeStopping || _pluginResumeInProgress) return;
            _pluginResumeInProgress = true;
            try
            {
                PluginRuntime runtime = GetPluginRuntime();
                // The gap detector may already have processed this wake; a late or
                // duplicate broadcast must not start a second recovery cycle.
                if (!runtime.NotifyResume()) return;
                await runtime.RecoverAfterResumeAsync();
                if (_pluginRuntimeStopping) return;
                await RefreshPluginIndicatorsAfterRecovery();
            }
            catch (Exception error) { ConfigStore.Log(error); }
            finally { _pluginResumeInProgress = false; }
        }

        private void HandlePluginRecovered(string id)
        {
            if (_pluginRuntimeStopping) return;
            Dispatcher.BeginInvoke(new Action(delegate { RefreshPluginIndicatorsAfterRecoverySafe(); }));
        }

        private async void RefreshPluginIndicatorsAfterRecoverySafe()
        {
            try { await RefreshPluginIndicatorsAfterRecovery(); }
            catch (Exception error) { ConfigStore.Log(error); }
        }

        private async Task RefreshPluginIndicatorsAfterRecovery()
        {
            if (_pluginRuntimeStopping || _pluginWidgets == null) return;
            // Restore live indicator content immediately after a successful recovery.
            _pluginWidgets.InvalidateStopped();
            await _pluginWidgets.RefreshVisibleAsync(
                delegate { return !_pluginRuntimeStopping && WidgetsInFreeLayout() && IsVisible && WindowState != WindowState.Minimized; },
                delegate { return !_pluginRuntimeStopping && IsVisible && WindowState != WindowState.Minimized; });
        }

        private void StopPluginRuntime()
        {
            _pluginRuntimeStopping = true;
            if (_pluginPowerHandler != null)
            {
                try { Microsoft.Win32.SystemEvents.PowerModeChanged -= _pluginPowerHandler; }
                catch (Exception error) { ConfigStore.Log(error); }
                _pluginPowerHandler = null;
            }
            if (_pluginWidgets != null) _pluginWidgets.Clear();
            if (_pluginHealthTimer != null) _pluginHealthTimer.Stop();
            if (_pluginReminderTimer != null) _pluginReminderTimer.Stop();
            if (_pluginNoticeTimer != null) _pluginNoticeTimer.Stop();
            _pluginNotices.Clear();
            if (_pluginRuntime != null)
            {
                _pluginRuntime.PluginRecovered = null;
                _pluginRuntime.Dispose();
            }
        }

        private void DeliverPluginNotice()
        {
            if (_pluginRuntimeStopping) return;
            if (_notificationsMuted)
            {
                _pluginNotices.Clear();
                if (_pluginNoticeTimer != null) _pluginNoticeTimer.Stop();
                return;
            }
            while (_pluginNotices.Count != 0)
            {
                PluginDelivery item = _pluginNotices.Dequeue();
                PluginRuntimeState state = GetPluginRuntime().State(item.Id);
                if (state.Status != "running" || state.Version != item.Version || state.ProcessId != item.ProcessId) continue;
                string title = "AppShelf · " + item.Name + " · " + item.Notice.Title;
                if (title.Length > 63) title = title.Substring(0, 63);
                string message = item.Notice.Message;
                if (message.Length > 255) message = message.Substring(0, 254) + "…";
                try
                {
                    if (!DeliverNotification(new NotificationRequest(NotificationKind.Plugin, 6000, title, message, item.Id)))
                        ShowStatusMessage(title + ": " + message);
                }
                catch (Exception error) { ConfigStore.Log(error); }
                // Keep the timer running for one more tick to guarantee a gap even
                // when a new batch arrives just after the last item was shown.
                if (_pluginNoticeTimer != null) _pluginNoticeTimer.Start();
                return;
            }
            if (_pluginNoticeTimer != null) _pluginNoticeTimer.Stop();
        }

        // Footer and notification follow-up for the automatic post-update plugin
        // restart; invoked from install flows, normally on the UI dispatcher.
        private void HandlePluginUpdateRestart(string id, Exception error)
        {
            // Install flows may resume on a worker context; UI state needs the dispatcher.
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { HandlePluginUpdateRestart(id, error); }));
                return;
            }
            HandlePluginUpdateRestartOnDispatcher(id, error);
        }

        private async void HandlePluginUpdateRestartOnDispatcher(string id, Exception error)
        {
            try
            {
                if (_pluginRuntimeStopping) return;
                if (error != null)
                {
                    // A closed dialog may take its status line with it; the
                    // notification keeps a failed restart visible for manual action.
                    try
                    {
                        if (!DeliverNotification(new NotificationRequest(NotificationKind.Plugin, 8000,
                            UiLanguage.T("AppShelf · Обновление плагина", "AppShelf · Plugin update"),
                            UiLanguage.T("Не удалось автоматически запустить обновлённый плагин. Откройте менеджер плагинов и запустите его вручную.", "Could not start the updated plugin automatically. Open the plugin manager and start it manually."), id), false))
                            ShowStatusMessage(UiLanguage.T("Не удалось автоматически запустить обновлённый плагин.", "Could not start the updated plugin automatically."));
                    }
                    catch (Exception delivery) { ConfigStore.Log(delivery); }
                }
                if (_pluginWidgets != null && !_pluginRuntimeStopping)
                {
                    // Restore live indicator data immediately after a successful start.
                    _pluginWidgets.InvalidateStopped();
                    await _pluginWidgets.RefreshVisibleAsync(
                        delegate { return !_pluginRuntimeStopping && WidgetsInFreeLayout() && IsVisible && WindowState != WindowState.Minimized; },
                        delegate { return !_pluginRuntimeStopping && IsVisible && WindowState != WindowState.Minimized; });
                }
            }
            catch (Exception failure) { ConfigStore.Log(failure); }
        }

        private void ShowPluginManager(Window owner)
        {
            ShowPluginManagerSection(owner, false, null);
        }

        private void ShowPluginManagerSection(Window owner, bool catalog, string[] ids)
        {
            if (_automaticPluginManagerOpen) return;
            try
            {
                PluginManagerWindow manager = null;
                manager = new PluginManagerWindow(owner, new PluginPackageStore(ConfigStore.DirectoryPath), GetPluginRuntime(), _config.BackupDirectory,
                    delegate(InstalledPlugin plugin) { return PrepareNetworkPluginEnable(manager, plugin); },
                    delegate(Window dialogOwner, bool indicator, string id) { ShowPluginWidgetPickerFor(dialogOwner, indicator, id); },
                    delegate { return WidgetsInFreeLayout(); }, BackupAutomation.BeforeUpdateEnabled(_config),
                    HandlePluginUpdateRestart);
                _automaticPluginManagerOpen = true;
                InvalidateAutomaticPluginResults();
                try
                {
                    if (catalog) manager.OpenNotificationCatalog(ids);
                    manager.ShowDialog();
                }
                finally
                {
                    _automaticPluginManagerOpen = false;
                    InvalidateAutomaticPluginResults();
                }
                if (_pluginWidgets != null) _pluginWidgets.InvalidateStopped();
            }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                AppDialog.Show(owner, UiLanguage.T("Не удалось открыть менеджер плагинов:\n", "Could not open the plugin manager:\n") + error.Message,
                    UiLanguage.T("AppShelf — Плагины", "AppShelf — Plugins"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    // Bounded lifecycle diagnostics; never contains clipboard, reminder or VPN data.
    internal static class PluginDiagnostics
    {
        internal static void Write(PluginDiagnosticEvent item)
        {
            try
            {
                PluginDiagnosticLog.Write(
                    Path.Combine(ConfigStore.DirectoryPath, PluginDiagnosticLog.FileName), item);
            }
            catch (Exception) { }
        }
    }
}
