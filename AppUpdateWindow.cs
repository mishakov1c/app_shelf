// Manual installation and optional background release checks.
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Documents;
using System.Text.RegularExpressions;

namespace AppShelf
{
    // Render a deliberately small Markdown subset using native WPF elements.
    // Remote notes are text, never HTML/XAML or executable content.
    internal static class ReleaseNotesView
    {
        private static readonly Regex InlinePattern = new Regex(
            @"\x60([^\x60\r\n]+)\x60|\*\*([^*\r\n]+)\*\*|__([^_\r\n]+)__|\*([^*\r\n]+)\*|_([^_\r\n]+)_|\[([^\]\r\n]+)\]\(([^)\s]+)\)",
            RegexOptions.CultureInvariant);
        private static readonly Regex HeadingPattern = new Regex(@"^(#{1,6})\s+(.+)$");
        private static readonly Regex ListPattern = new Regex(@"^(\s*)([-+*]|\d{1,9}[.)])\s+(.+)$");

        private static readonly Regex FenceLine = new Regex(@"^ {0,3}(\x60{3,}|~{3,})(.*)$");

        // Select only an unambiguous pair of sibling headings in the original release
        // body. Never modify the shared feed, the selected release or plain UI messages.
        internal static string LocalizedNotes(string source)
        {
            if (String.IsNullOrEmpty(source)) return source;
            string[] lines = source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int first = -1, second = -1, depth = 0, prefixDepth = 0;
            bool firstEnglish = false;
            string fence = null;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                Match marker = FenceLine.Match(line);
                if (fence != null)
                {
                    if (marker.Success && marker.Groups[1].Value[0] == fence[0] &&
                        marker.Groups[1].Length >= fence.Length && String.IsNullOrWhiteSpace(marker.Groups[2].Value))
                        fence = null;
                    continue;
                }
                if (marker.Success) { fence = marker.Groups[1].Value; continue; }

                // Indented code is not a Markdown heading.
                if (line.StartsWith("    ", StringComparison.Ordinal)) continue;
                Match heading = HeadingPattern.Match(line.TrimStart(' '));
                if (!heading.Success) continue;
                int level = heading.Groups[1].Length;
                if (first >= 0 && level > depth) continue; // Nested headings belong to the section.
                string label = heading.Groups[2].Value.Trim();
                bool english = String.Equals(label, UiLanguage.EnglishName, StringComparison.OrdinalIgnoreCase);
                bool russian = String.Equals(label, UiLanguage.RussianName, StringComparison.OrdinalIgnoreCase);
                if ((level != 2 && level != 3) || (!english && !russian))
                {
                    if (first >= 0) return source; // Unknown sibling or enclosing section.
                    prefixDepth = Math.Max(prefixDepth, level);
                    continue;
                }
                if (first < 0)
                {
                    if (prefixDepth >= level) return source;
                    first = i;
                    depth = level;
                    firstEnglish = english;
                }
                else if (second < 0 && level == depth && firstEnglish != english) second = i;
                else return source;
            }
            if (second < 0 || fence != null) return source;
            string a = String.Join("\n", lines, first + 1, second - first - 1).Trim('\n');
            string b = String.Join("\n", lines, second + 1, lines.Length - second - 1).Trim('\n');
            if (String.IsNullOrWhiteSpace(a) || String.IsNullOrWhiteSpace(b)) return source;
            string title = String.Join("\n", lines, 0, first).TrimEnd('\n');
            string selected = (UiLanguage.Current == UiLanguage.English) == firstEnglish ? a : b;
            return String.IsNullOrWhiteSpace(title) ? selected : title + "\n\n" + selected;
        }

        internal static bool SafeLink(string value, out Uri uri)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) &&
                !String.IsNullOrWhiteSpace(uri.Host) && String.IsNullOrEmpty(uri.UserInfo);
        }

        private static void AddInlines(TextBlock block, string value, Brush accent)
        {
            MatchCollection matches = InlinePattern.Matches(value);
            if (matches.Count == 0)
            {
                block.Text = value;
                return;
            }
            int previous = 0;
            foreach (Match match in matches)
            {
                if (match.Index > previous)
                    block.Inlines.Add(new Run(value.Substring(previous, match.Index - previous)));
                if (match.Groups[1].Success)
                    block.Inlines.Add(new Run(match.Groups[1].Value) {
                        FontFamily = new FontFamily("Consolas"), Background = FluentUi.Brush("#222E43") });
                else if (match.Groups[2].Success || match.Groups[3].Success)
                    block.Inlines.Add(new Bold(new Run(match.Groups[2].Success ?
                        match.Groups[2].Value : match.Groups[3].Value)));
                else if (match.Groups[4].Success || match.Groups[5].Success)
                    block.Inlines.Add(new Italic(new Run(match.Groups[4].Success ?
                        match.Groups[4].Value : match.Groups[5].Value)));
                else
                {
                    Uri uri;
                    if (SafeLink(match.Groups[7].Value, out uri))
                    {
                        Hyperlink link = new Hyperlink(new Run(match.Groups[6].Value)) {
                            NavigateUri = uri, Foreground = accent, ToolTip = uri.AbsoluteUri };
                        link.RequestNavigate += delegate(object sender,
                            System.Windows.Navigation.RequestNavigateEventArgs e)
                        {
                            e.Handled = true;
                            Uri safe;
                            if (!SafeLink(e.Uri.AbsoluteUri, out safe)) return;
                            try { Process.Start(new ProcessStartInfo(safe.AbsoluteUri) { UseShellExecute = true }); }
                            catch (Exception error) { ConfigStore.Log(error); }
                        };
                        block.Inlines.Add(link);
                    }
                    else block.Inlines.Add(new Run(match.Value));
                }
                previous = match.Index + match.Length;
            }
            if (previous < value.Length) block.Inlines.Add(new Run(value.Substring(previous)));
        }

        internal static void Render(StackPanel panel, string source, Brush foreground,
            Brush accent, bool markdown)
        {
            panel.Children.Clear();
            if (String.IsNullOrEmpty(source)) return;
            if (!markdown)
            {
                panel.Children.Add(new TextBlock { Text = source, FontSize = 12,
                    Foreground = foreground, TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Top });
                return;
            }

            bool fenced = false, gap = false;
            foreach (string line in source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith(new string((char)96, 3), StringComparison.Ordinal))
                {
                    fenced = !fenced;
                    gap = true;
                    continue;
                }
                if (trimmed.Length == 0 && !fenced) { gap = true; continue; }
                Match heading = HeadingPattern.Match(trimmed);
                Match list = ListPattern.Match(line);
                TextBlock block = new TextBlock { Foreground = foreground,
                    FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, gap && panel.Children.Count > 0 ? 7 : 0, 0, 4) };
                gap = false;
                if (fenced)
                {
                    block.FontFamily = new FontFamily("Consolas");
                    block.Background = FluentUi.Brush("#222E43");
                    block.Text = line;
                    panel.Children.Add(block);
                }
                else if (heading.Success)
                {
                    block.FontSize = heading.Groups[1].Length <= 2 ? 16 : 14;
                    block.FontWeight = FontWeights.SemiBold;
                    block.Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 9, 0, 5);
                    AddInlines(block, heading.Groups[2].Value, accent);
                    panel.Children.Add(block);
                }
                else if (list.Success)
                {
                    Grid row = new Grid { Margin = new Thickness(
                        Math.Min(48, list.Groups[1].Length * 5), block.Margin.Top, 0, 4) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    string marker = list.Groups[2].Value;
                    TextBlock bullet = new TextBlock { Text = marker.Length == 1 ? "•" : marker,
                        FontSize = 12, Foreground = foreground, Margin = new Thickness(0, 0, 8, 0) };
                    row.Children.Add(bullet);
                    block.Margin = new Thickness(0);
                    Grid.SetColumn(block, 1);
                    AddInlines(block, list.Groups[3].Value, accent);
                    row.Children.Add(block);
                    panel.Children.Add(row);
                }
                else
                {
                    AddInlines(block, trimmed, accent);
                    panel.Children.Add(block);
                }
            }
        }
    }

    public sealed partial class MainWindow
    {
        private DispatcherTimer _automaticUpdateTimer;
        private CancellationTokenSource _automaticUpdateCancel;
        private AppUpdate.AutoState _automaticUpdateState;
        private AppUpdate.AutoBatch _automaticUpdateBatch;
        private bool _automaticUpdateBusy, _automaticUpdateFirst = true, _automaticUpdateStopped;
        private int _automaticPluginGeneration;
        private bool _automaticPluginManagerOpen, _automaticInventoryChanged;
        private Window _automaticUpdateWindow;
        private Button _automaticUpdateIndicator;

        private int AutomaticUpdateCount
        {
            get { return _automaticUpdateBatch == null ? 0 : _automaticUpdateBatch.Available.Count; }
        }

        private void DetachAutomaticUpdateIndicator()
        {
            if (_automaticUpdateIndicator == null) return;
            Panel parent = _automaticUpdateIndicator.Parent as Panel;
            if (parent != null) parent.Children.Remove(_automaticUpdateIndicator);
        }

        private void PlaceAutomaticUpdateIndicator()
        {
            if (AutomaticUpdateCount == 0) return;
            WrapPanel target = _bottomCompactItems;
            if (target == null) return;
            if (_automaticUpdateIndicator == null)
            {
                Button card = ActionButton("", false);
                card.Tag = "AutomaticUpdateIndicator";
                SetBottomOrderKey(card, "updates");
                card.Margin = BottomIndicatorMargin;
                card.MinHeight = BottomIndicatorHeight;
                card.Padding = new Thickness(11, 6, 11, 6);
                card.Foreground = FluentUi.Accent;
                FluentUi.ApplyMainFooterButton(card);
                card.Click += delegate { ShowAutomaticUpdateWindow(this); };
                ContextMenu menu = new ContextMenu();
                menu.Items.Add(MenuAction(UiLanguage.T("Открыть обновления…", "Open updates…"), delegate { ShowAutomaticUpdateWindow(this); }));
                AttachBottomContextMenu(card, menu);
                _automaticUpdateIndicator = card;
            }
            UpdateAutomaticIndicatorText();
            if (_automaticUpdateIndicator.Parent != target)
            {
                DetachAutomaticUpdateIndicator();
                target.Children.Add(_automaticUpdateIndicator);
            }
            SortBottomIndicatorPanel(target, true);
        }

        private static string AutomaticNoticeCaption(AppUpdate.UpdateNotice notice)
        {
            return notice.Name + ": " + notice.Installed + " → " + notice.Version +
                (notice.Preview ? UiLanguage.T(" (предварительная)", " (preview)") : "");
        }

        private void UpdateAutomaticIndicatorText()
        {
            if (_automaticUpdateIndicator == null || AutomaticUpdateCount == 0) return;
            string caption = UiLanguage.T("Обновления (", "Updates (") + AutomaticUpdateCount + ")";
            _automaticUpdateIndicator.Content = caption;
            System.Windows.Automation.AutomationProperties.SetName(_automaticUpdateIndicator, caption);
            _automaticUpdateIndicator.ToolTip = String.Join("\n",
                _automaticUpdateBatch.Available.ConvertAll(delegate(AppUpdate.UpdateNotice n) { return AutomaticNoticeCaption(n); }).ToArray()) +
                UiLanguage.T("\nНажми, чтобы открыть обновления.", "\nClick to open updates.");
        }

        private void RefreshAutomaticUpdateIndicator()
        {
            if (_bottomPanelLayout == null || _automaticUpdateStopped) return;
            bool attached = _automaticUpdateIndicator != null && _automaticUpdateIndicator.Parent != null;
            if (attached != (AutomaticUpdateCount != 0)) ApplyBottomPanelMode();
            else if (attached) UpdateAutomaticIndicatorText();
        }
        private Action _refreshAutomaticUpdateWindow;
        private string AutomaticUpdateStatePath { get { return Path.Combine(ConfigStore.DirectoryPath, "update-monitor.json"); } }

        private static bool NotifyNewPlugins(AppConfig c)
        {
            // Respect an existing user's decision to disable notifications.
            return c.AutoNotifyNewPlugins ?? (c.AutoNotifyUpdates != false);
        }

        private static string AutomaticPolicy(AppConfig c)
        {
            return (c.AutoCheckCoreUpdates != false) + "|" + (c.AutoCheckPluginUpdates != false) + "|" +
                (c.AutoCheckUpdatesAtStartup != false) + "|" + (c.AutoNotifyUpdates != false) + "|" +
                AppUpdate.AutoState.Interval(c.AutoUpdateIntervalHours) + "|" + c.CheckBetaUpdates + "|" + c.AutoCheckPluginPreviews + "|" + NotifyNewPlugins(c);
        }

        private void EnsureAutomaticUpdateState()
        {
            if (_automaticUpdateState != null) return;
            _automaticUpdateState = _canSave ? AppUpdate.LoadAutoState(AutomaticUpdateStatePath) : new AppUpdate.AutoState();
            _automaticUpdateState.EnsureAnchor(DateTime.UtcNow);
            SaveAutomaticUpdateState();
        }

        private void SaveAutomaticUpdateState()
        {
            if (!_canSave || _automaticUpdateState == null) return;
            try { AppUpdate.SaveAutoState(AutomaticUpdateStatePath, _automaticUpdateState); }
            catch (Exception error) { ConfigStore.Log(error); }
        }

        private void StartAutomaticUpdateMonitor()
        {
            if (_automaticUpdateTimer != null || _automaticUpdateStopped || !_canSave) return;
            EnsureAutomaticUpdateState();
            _automaticUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _automaticUpdateTimer.Tick += async delegate
            {
                if (_automaticUpdateBusy || _automaticUpdateStopped || !_canSave || _automaticPluginManagerOpen ||
                    (_config.AutoCheckCoreUpdates == false && _config.AutoCheckPluginUpdates == false)) return;
                DateTime now = DateTime.UtcNow;
                DateTime? retry = AppUpdate.AutoState.Time(_automaticUpdateState.RetryTicks);
                // The plugin manager invalidates its old inventory. Refresh on
                // the next tick if plugin auto-checks are enabled, respecting
                // the existing retry/cooldown even when the normal interval is long.
                bool inventoryDue = _automaticInventoryChanged && _config.AutoCheckPluginUpdates != false &&
                    (!retry.HasValue || retry.Value <= now);
                if (inventoryDue || _automaticUpdateState.Due(now, _config.AutoUpdateIntervalHours,
                    _config.AutoCheckUpdatesAtStartup != false, _automaticUpdateFirst, _config.AutoNotifyUpdates != false))
                    await RunAutomaticUpdateCheck(false);
            };
            // Delay startup requests and never block initial rendering.
            _automaticUpdateTimer.Start();
        }

        private void StopAutomaticUpdateMonitor()
        {
            _automaticUpdateStopped = true;
            if (_automaticUpdateTimer != null) _automaticUpdateTimer.Stop();
            if (_automaticUpdateCancel != null) _automaticUpdateCancel.Cancel();
        }

        private void RefreshAutomaticUpdateWindow()
        {
            RefreshAutomaticUpdateIndicator();
            if (_refreshAutomaticUpdateWindow != null) _refreshAutomaticUpdateWindow();
        }

        private void InvalidateAutomaticPluginResults()
        {
            _automaticPluginGeneration++;
            _automaticInventoryChanged = true;
            if (_automaticUpdateBatch != null)
                _automaticUpdateBatch.InvalidatePluginResults();
            RefreshAutomaticUpdateWindow();
        }

        private void AutomaticUpdatePolicyChanged()
        {
            _automaticUpdateBatch = null;
            _automaticUpdateFirst = true;
            if (_automaticUpdateState != null)
            {
                _automaticUpdateState.LastAttemptTicks = 0;
                _automaticUpdateState.AnchorTicks = DateTime.UtcNow.Ticks;
                _automaticUpdateState.RetryTicks = 0;
                if (_config.AutoNotifyUpdates == false) _automaticUpdateState.SnoozeTicks = 0;
                SaveAutomaticUpdateState();
            }
            RefreshAutomaticUpdateWindow();
        }

        private void ObserveNewCatalogPlugins(AppUpdate.CatalogResult observation, bool notify)
        {
            if (!_canSave || _automaticUpdateState == null) return;
            List<string> previous = _automaticUpdateState.KnownCatalogIds;
            List<AppUpdate.CatalogEntry> added;
            try
            {
                added = _automaticUpdateState.ObserveCatalog(observation);
                if (Object.ReferenceEquals(previous, _automaticUpdateState.KnownCatalogIds)) return;
                // Save before notifying; if storage is unavailable, fail closed
                // rather than announcing the same plugin at every restart.
                AppUpdate.SaveAutoState(AutomaticUpdateStatePath, _automaticUpdateState, true);
            }
            catch (Exception error)
            {
                _automaticUpdateState.KnownCatalogIds = previous;
                ConfigStore.Log(error);
                return;
            }
            if (!notify || added.Count == 0) return;
            string message = String.Join("\n", added.ConvertAll(delegate(AppUpdate.CatalogEntry item) {
                return UiLanguage.T(item.NameRu, item.NameEn);
            }).ToArray());
            if (message.Length > 190) message = message.Substring(0, 189) + "…";
            message += UiLanguage.T("\nПодробнее: каталог плагинов.", "\nDetails: plugin catalog.");
            try
            {
                if (!DeliverNotification(new NotificationRequest(NotificationKind.NewPlugin, 6000,
                    UiLanguage.T("AppShelf · Новые плагины", "AppShelf · New plugins"), message,
                    added.ConvertAll(delegate(AppUpdate.CatalogEntry item) { return item.Id; }).ToArray())))
                    ShowStatusMessage(UiLanguage.T("Новые плагины в каталоге: ", "New plugins in catalog: ") + added.Count);
            }
            catch (Exception error) { ConfigStore.Log(error); }
        }

        private async Task RunAutomaticUpdateCheck(bool manual)
        {
            if (_automaticUpdateBusy || _automaticUpdateStopped || (!manual && !_canSave)) return;
            EnsureAutomaticUpdateState();
            AppConfig snapshot = _config.Copy();
            string policy = AutomaticPolicy(snapshot);
            bool core = manual || snapshot.AutoCheckCoreUpdates != false;
            bool plugins = manual || snapshot.AutoCheckPluginUpdates != false;
            int inventory = _automaticPluginGeneration;
            int muteGeneration = _notificationMuteGeneration;
            AppUpdate.CatalogResult catalogObservation = null;
            CancellationTokenSource cancel = new CancellationTokenSource();
            _automaticUpdateCancel = cancel;
            _automaticUpdateBusy = true;
            _automaticUpdateFirst = false;
            _automaticUpdateState.LastAttemptTicks = DateTime.UtcNow.Ticks;
            SaveAutomaticUpdateState();
            RefreshAutomaticUpdateWindow();
            try
            {
                AppUpdate.AutoBatch batch = await Task.Run(delegate
                {
                    List<AppUpdate.AutoTarget> targets = new List<AppUpdate.AutoTarget>();
                    bool inventoryFailed = false;
                    if (plugins)
                        try
                        {
                            foreach (InstalledPlugin plugin in new PluginPackageStore(ConfigStore.DirectoryPath).List())
                            {
                                PluginManifest m = plugin.Manifest;
                                if (plugin.Error != null || m == null || m.Update == null ||
                                    m.Update.Provider != "github" || !AppUpdate.ValidPluginRepository(m.Update.Repository)) continue;
                                targets.Add(new AppUpdate.AutoTarget { Id = m.Id, Name = m.DisplayName,
                                    Repository = m.Update.Repository, Installed = m.Version });
                            }
                        }
                        catch (Exception error) { ConfigStore.Log(error); inventoryFailed = true; }
                    Func<bool, AppUpdate.CheckResult> checkCore = manual ? (Func<bool, AppUpdate.CheckResult>)AppUpdate.CheckManually : AppUpdate.CheckWithDetails;
                    Func<string, string, AppUpdate.PluginRelease[]> checkPlugins = manual ? (Func<string, string, AppUpdate.PluginRelease[]>)AppUpdate.CheckPluginManualReleases : AppUpdate.CheckPluginReleases;
                    AppUpdate.AutoBatch result = AppUpdate.CollectAutomatic(AppUpdate.InstalledVersionText(), core,
                        snapshot.CheckBetaUpdates, snapshot.AutoCheckPluginPreviews, targets,
                        checkCore, checkPlugins, cancel.Token);
                    if (inventoryFailed) result.Failed++;
                    // Reuse the plugin auto-check cadence. Do not fetch release
                    // feeds for catalog entries, or add them to update counts.
                    if (!manual && plugins)
                    {
                        cancel.Token.ThrowIfCancellationRequested();
                        try { catalogObservation = AppUpdate.ReadPluginCatalog(); }
                        catch (Exception error) { ConfigStore.Log(error); }
                    }
                    return result;
                });
                if (_automaticUpdateStopped || cancel.IsCancellationRequested) return;
                if (policy != AutomaticPolicy(_config))
                {
                    // A channel or policy changed during the request. Do not
                    // announce obsolete results or defer the new policy.
                    _automaticUpdateState.LastAttemptTicks = 0;
                    _automaticUpdateState.RetryTicks = 0;
                    _automaticUpdateFirst = true;
                    SaveAutomaticUpdateState();
                    return;
                }
                _automaticInventoryChanged = inventory != _automaticPluginGeneration || _automaticPluginManagerOpen;
                if (_automaticInventoryChanged)
                {
                    batch.InvalidatePluginResults();
                    batch.Failed++;
                }
                _automaticUpdateBatch = batch;
                DateTime now = DateTime.UtcNow;
                _automaticUpdateState.Complete(batch, now);
                if (!manual && plugins && !_automaticInventoryChanged)
                    ObserveNewCatalogPlugins(catalogObservation, NotifyNewPlugins(snapshot) &&
                        !_notificationsMuted && muteGeneration == _notificationMuteGeneration);
                if (!manual && snapshot.AutoNotifyUpdates != false)
                {
                    List<AppUpdate.UpdateNotice> notices = _automaticUpdateState.Pending(batch, now);
                    if (notices.Count > 0)
                    {
                        string message = String.Join("\n", notices.ConvertAll(delegate(AppUpdate.UpdateNotice n) { return AutomaticNoticeCaption(n); }).ToArray());
                        if (message.Length > 190) message = message.Substring(0, 189) + "…";
                        message += UiLanguage.T("\nПодробнее: меню AppShelf → Обновления…", "\nDetails: AppShelf menu → Updates…");
                        bool hasCore = notices.Exists(delegate(AppUpdate.UpdateNotice n) { return n.Key == "core"; });
                        bool hasPlugins = notices.Exists(delegate(AppUpdate.UpdateNotice n) { return n.Key != "core"; });
                        NotificationKind kind = hasCore ? (hasPlugins ? NotificationKind.MixedUpdates : NotificationKind.CoreUpdate) : NotificationKind.PluginUpdate;
                        if (!DeliverNotification(new NotificationRequest(kind, 6000,
                            UiLanguage.T("AppShelf · Доступны обновления", "AppShelf · Updates available"), message,
                            notices.ConvertAll(delegate(AppUpdate.UpdateNotice n) { return n.Key; }).ToArray())))
                            ShowStatusMessage(UiLanguage.T("Доступны обновления (", "Updates available (") + notices.Count + UiLanguage.T("). Меню → Обновления…", "). Menu → Updates…"), true);
                        _automaticUpdateState.MarkNotified(notices);
                    }
                }
                SaveAutomaticUpdateState();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                if (!_automaticUpdateStopped)
                {
                    _automaticUpdateBatch = new AppUpdate.AutoBatch { Failed = 1 };
                    _automaticUpdateState.Complete(_automaticUpdateBatch, DateTime.UtcNow);
                    SaveAutomaticUpdateState();
                }
            }
            finally
            {
                _automaticUpdateBusy = false;
                _automaticUpdateCancel = null;
                cancel.Dispose();
                if (!_automaticUpdateStopped) RefreshAutomaticUpdateWindow();
            }
        }

        private void ShowAutomaticUpdateWindow(Window owner)
        {
            ShowUpdateCenter(owner, "core");
        }

        // Compact update cards use the same palette in both languages.
        private static readonly Brush UpdateCardBrush = FluentUi.Brush("#1C2839");
        private static readonly Brush UpdateCardBorder = FluentUi.Brush("#29374B");
        private static readonly Brush UpdateSelectedBrush = FluentUi.Brush("#34465E");
        private static readonly Brush UpdateSuccessBrush = FluentUi.Brush("#80C9A2");

        private static Border UpdateCard(UIElement content)
        {
            return new Border { Child = content, Background = UpdateCardBrush,
                BorderBrush = UpdateCardBorder, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 10) };
        }

        private static FrameworkElement UpdateGlyph(string id)
        {
            string geometry;
            switch (id)
            {
                case "core": geometry = "M3,4 H21 V16 H3 Z M9,20 H15 M12,16 V20"; break;
                case "refresh": geometry = "M21,3 V9 H15 M21,9 A9,9 0 1 0 20,17"; break;
                case "bell": geometry = "M4,17 H20 L18,14 V9 A6,6 0 0 0 6,9 V14 Z M10,20 Q12,23 14,20"; break;
                case "preview": geometry = "M9,3 H15 M10,3 V10 L4,20 Q4,21 6,21 H18 Q20,21 20,20 L14,10 V3 M7,15 H17"; break;
                case "mishakov1c.clipboard":
                case "mishakov1c.clipboard.rustpreview":
                    geometry = "M8,5 H5 V21 H19 V5 H16 M8,3 H16 V7 H8 Z M8,11 H16 M8,15 H16"; break;
                case "appshelf.network":
                    geometry = "M12,2 A10,10 0 1 1 12,22 A10,10 0 1 1 12,2 M2,12 H22 M12,2 C6,7 6,17 12,22 M12,2 C18,7 18,17 12,22"; break;
                default: geometry = "M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z"; break;
            }
            return new System.Windows.Shapes.Path { Data = Geometry.Parse(geometry),
                Stroke = FluentUi.Brush("#A6C1E4"), StrokeThickness = 1.5, Stretch = Stretch.Uniform,
                Width = 24, Height = 24, Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        }

        private static Button UpdateCenterButton(string caption, bool selected)
        {
            Button button = ActionButton(caption, false);
            button.MinHeight = 34;
            button.Margin = new Thickness(0, 0, 8, 0);
            button.Background = selected ? UpdateSelectedBrush : FluentUi.SurfaceRaised;
            button.BorderBrush = UpdateCardBorder;
            button.Foreground = WhiteBrush;
            return button;
        }

        private static void UpdateTargetStatus(TextBlock label, AppUpdate.AutoBatch batch, string key,
            string installed, bool checking, bool invalidated)
        {
            label.Foreground = MutedBrush;
            if (checking) { label.Text = UiLanguage.T("Проверка…", "Checking…"); return; }
            if (batch == null || invalidated) { label.Text = UiLanguage.T("Не проверено", "Not checked"); return; }
            AppUpdate.UpdateNotice available = batch.Available.Find(delegate(AppUpdate.UpdateNotice n)
                { return n.Key == key && n.Installed == installed; });
            if (available != null)
            {
                label.Text = UiLanguage.T("Доступно обновление: ", "Update available: ") + available.Version;
                label.Foreground = FluentUi.Accent;
            }
            else if (batch.FailedTargets.Contains(key))
            {
                label.Text = UiLanguage.T("Ошибка проверки", "Check failed");
                label.Foreground = FluentUi.Amber;
            }
            else if (batch.WasChecked(key, installed))
            {
                label.Text = key == "core" ? UiLanguage.T("Установлена актуальная версия", "Up to date") :
                    UiLanguage.T("Нет обновлений", "No updates");
                label.Foreground = UpdateSuccessBrush;
            }
            else label.Text = UiLanguage.T("Не проверено", "Not checked");
        }

        // Preserve CheckBox semantics and automation while rendering a full-width switch row.
        private static Style UpdateSwitchStyle()
        {
            ControlTemplate template = new ControlTemplate(typeof(CheckBox));
            FrameworkElementFactory row = new FrameworkElementFactory(typeof(DockPanel));
            row.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
            row.SetValue(DockPanel.LastChildFillProperty, true);
            FrameworkElementFactory track = new FrameworkElementFactory(typeof(Border));
            track.Name = "UpdateSwitchTrack";
            track.SetValue(DockPanel.DockProperty, Dock.Right);
            track.SetValue(FrameworkElement.WidthProperty, 36.0);
            track.SetValue(FrameworkElement.HeightProperty, 22.0);
            track.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 0, 0));
            track.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            track.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            track.SetValue(Border.BackgroundProperty, FluentUi.Brush("#354154"));
            track.SetValue(Border.BorderBrushProperty, FluentUi.BorderColor);
            track.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            FrameworkElementFactory knob = new FrameworkElementFactory(typeof(Border));
            knob.Name = "UpdateSwitchKnob";
            knob.SetValue(FrameworkElement.WidthProperty, 16.0);
            knob.SetValue(FrameworkElement.HeightProperty, 16.0);
            knob.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 2, 0));
            knob.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            knob.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            knob.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            knob.SetValue(Border.BackgroundProperty, WhiteBrush);
            track.AppendChild(knob);
            row.AppendChild(track);
            FrameworkElementFactory caption = new FrameworkElementFactory(typeof(ContentPresenter));
            caption.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            caption.SetBinding(ContentPresenter.ContentProperty, new System.Windows.Data.Binding("Content") {
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            row.AppendChild(caption);
            template.VisualTree = row;
            Trigger on = new Trigger { Property = CheckBox.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(Border.BackgroundProperty, FluentUi.Brush("#5179AD"), "UpdateSwitchTrack"));
            on.Setters.Add(new Setter(Border.BorderBrushProperty, FluentUi.Brush("#5179AD"), "UpdateSwitchTrack"));
            on.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right, "UpdateSwitchKnob"));
            template.Triggers.Add(on);
            Trigger focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BorderBrushProperty, WhiteBrush, "UpdateSwitchTrack"));
            focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "UpdateSwitchTrack"));
            template.Triggers.Add(focus);
            Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5));
            template.Triggers.Add(disabled);
            Style style = new Style(typeof(CheckBox));
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            style.Setters.Add(new Setter(Control.ForegroundProperty, WhiteBrush));
            style.Setters.Add(new Setter(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand));
            style.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
            return style;
        }

        private static StackPanel UpdateSettingsCard(StackPanel parent, string tag, string glyph, string title)
        {
            StackPanel body = new StackPanel();
            DockPanel heading = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
            FrameworkElement icon = UpdateGlyph(glyph);
            icon.Width = icon.Height = 18;
            DockPanel.SetDock(icon, Dock.Left); heading.Children.Add(icon);
            TextBlock label = Text(title, 15, WhiteBrush);
            label.FontWeight = FontWeights.SemiBold; label.TextWrapping = TextWrapping.Wrap;
            heading.Children.Add(label); body.Children.Add(heading);
            Border card = UpdateCard(body);
            card.Tag = tag;
            parent.Children.Add(card);
            return body;
        }

        // Use the same controls and defaults in both windows. The caller owns
        // the Save transaction, so cancelling Settings never changes channels.
        private Action<AppConfig> BuildUpdatePreferences(StackPanel settingsPanel, Action onChanged,
            out Func<bool> canSnooze)
        {
            settingsPanel.Margin = new Thickness(0, 6, 0, 0);
            StackPanel checkSettings = UpdateSettingsCard(settingsPanel, "UpdateSettingsChecks", "refresh",
                UiLanguage.T("Автоматическая проверка", "Automatic checks"));
            Style switchStyle = UpdateSwitchStyle();
            Func<StackPanel, string, bool, string, CheckBox> option = delegate(StackPanel parent, string label, bool value, string tag)
            {
                CheckBox box = new CheckBox { Content = new TextBlock { Text = label, FontSize = 13,
                        Foreground = WhiteBrush, TextWrapping = TextWrapping.Wrap },
                    IsChecked = value, Style = switchStyle, Tag = tag, MinHeight = 30,
                    Margin = new Thickness(0, 2, 0, 3) };
                System.Windows.Automation.AutomationProperties.SetName(box, label);
                parent.Children.Add(box); return box;
            };
            CheckBox core = option(checkSettings, UiLanguage.T("Обновления AppShelf", "AppShelf updates"), _config.AutoCheckCoreUpdates != false, "AutoUpdateCore");
            CheckBox plugins = option(checkSettings, UiLanguage.T("Обновления плагинов", "Plugin updates"), _config.AutoCheckPluginUpdates != false, "AutoUpdatePlugins");
            checkSettings.Children.Add(new Border { Height = 1, Background = UpdateCardBorder, Margin = new Thickness(0, 6, 0, 8) });
            DockPanel cadence = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 4) };
            TextBlock intervalLabel = Text(UiLanguage.T("Периодичность", "Check interval"), 13, WhiteBrush);
            intervalLabel.TextWrapping = TextWrapping.Wrap;
            intervalLabel.Margin = new Thickness(0, 0, 8, 0);
            ComboBox interval = new ComboBox { Tag = "AutoUpdateInterval", MinHeight = 30, Width = 150 };
            System.Windows.Automation.AutomationProperties.SetName(interval, intervalLabel.Text);
            foreach (int hours in new[] { 1, 3, 6, 12, 24 })
            {
                ComboBoxItem item = new ComboBoxItem { Content = hours == 24 ? UiLanguage.T("Раз в сутки", "Once a day") : hours == 1 ? UiLanguage.T("Каждый час", "Every hour") : UiLanguage.T("Каждые ", "Every ") + hours + UiLanguage.T(" ч.", " h"), Tag = hours };
                interval.Items.Add(item);
                if (hours == AppUpdate.AutoState.Interval(_config.AutoUpdateIntervalHours)) interval.SelectedItem = item;
            }
            FluentUi.StyleComboBox(interval);
            DockPanel.SetDock(interval, Dock.Right); cadence.Children.Add(interval); cadence.Children.Add(intervalLabel);
            checkSettings.Children.Add(cadence);
            StackPanel extra = onChanged == null ? new StackPanel() : settingsPanel;
            CheckBox startup = option(checkSettings, UiLanguage.T("Проверять при запуске", "Check at startup"), _config.AutoCheckUpdatesAtStartup != false, "AutoUpdateStartup");
            startup.ToolTip = UiLanguage.T("Первая фоновая проверка через минуту после запуска; повторный запуск не создаёт запросы чаще пяти минут.", "The first background check runs a minute after startup; restarting does not trigger requests more often than every five minutes.");
            StackPanel notificationSettings = UpdateSettingsCard(extra, "UpdateSettingsNotifications", "bell",
                UiLanguage.T("Уведомления", "Notifications"));
            CheckBox notify = option(notificationSettings, UiLanguage.T("Уведомлять о новых версиях", "Notify about new versions"), _config.AutoNotifyUpdates != false, "AutoUpdateNotify");
            CheckBox newPlugins = option(notificationSettings, UiLanguage.T("Уведомлять о новых плагинах в каталоге", "Notify about new plugins in the catalog"), NotifyNewPlugins(_config), "AutoNotifyNewPlugins");
            newPlugins.ToolTip = UiLanguage.T("В рамках автоматической проверки плагинов.", "During automatic plugin checks.");
            StackPanel previewSettings = UpdateSettingsCard(extra, "UpdateSettingsPreviews", "preview",
                UiLanguage.T("Предварительные версии", "Pre-releases"));
            CheckBox beta = option(previewSettings, UiLanguage.T("Бета-версии AppShelf", "AppShelf beta releases"), _config.CheckBetaUpdates, "AutoUpdateBeta");
            CheckBox previews = option(previewSettings, UiLanguage.T("Предварительные версии плагинов", "Plugin previews"), _config.AutoCheckPluginPreviews, "AutoUpdatePreviews");
            TextBlock previewHelp = Text(UiLanguage.T("Предварительные версии могут содержать ошибки.", "Pre-releases may contain bugs."), 12, MutedBrush);
            previewHelp.TextWrapping = TextWrapping.Wrap; previewHelp.Margin = new Thickness(0, 6, 0, 0);
            previewSettings.Children.Add(previewHelp);
            DockPanel helpRow = new DockPanel { Margin = new Thickness(0, 2, 0, 8), LastChildFill = true };
            TextBlock helpIcon = Text("ⓘ", 16, MutedBrush);
            helpIcon.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(helpIcon, Dock.Left); helpRow.Children.Add(helpIcon);
            TextBlock help = Text(UiLanguage.T("Обновления устанавливаются только вручную.", "Updates are installed manually only."), 12, MutedBrush);
            help.TextWrapping = TextWrapping.Wrap;
            help.ToolTip = UiLanguage.T("«Проверить сейчас» проверяет ядро и все установленные плагины по сохранённым каналам.", "Check now checks the core and all installed plugins using the saved channels.");
            helpRow.Children.Add(help); settingsPanel.Children.Add(helpRow);
            if (extra != settingsPanel) settingsPanel.Children.Add(AdvancedSettings(new UIElement[] { extra }, false));
            Action refreshOptions = delegate
            {
                interval.IsEnabled = startup.IsEnabled = notify.IsEnabled = core.IsChecked == true || plugins.IsChecked == true;
                newPlugins.IsEnabled = plugins.IsChecked == true;
            };
            refreshOptions();
            RoutedEventHandler changed = delegate
            {
                refreshOptions();
                if (onChanged != null) onChanged();
            };
            core.Checked += changed; core.Unchecked += changed; plugins.Checked += changed; plugins.Unchecked += changed;
            notify.Checked += changed; notify.Unchecked += changed;
            canSnooze = delegate { return notify.IsEnabled && notify.IsChecked == true; };
            return delegate(AppConfig next)
            {
                next.AutoCheckCoreUpdates = core.IsChecked == true; next.AutoCheckPluginUpdates = plugins.IsChecked == true;
                next.AutoCheckUpdatesAtStartup = startup.IsChecked == true; next.AutoNotifyUpdates = notify.IsChecked == true;
                next.AutoNotifyNewPlugins = newPlugins.IsChecked == true;
                next.AutoUpdateIntervalHours = (int)((ComboBoxItem)interval.SelectedItem).Tag;
                next.CheckBetaUpdates = beta.IsChecked == true; next.AutoCheckPluginPreviews = previews.IsChecked == true;
            };
        }

        private void ShowUpdateCenter(Window owner, string initialSection)
        {
            if (_automaticUpdateWindow != null) { _automaticUpdateWindow.Activate(); return; }
            EnsureAutomaticUpdateState();
            Window dialog = new Window { Title = UiLanguage.T("AppShelf — Обновления", "AppShelf — Updates"), Owner = owner ?? this,
                Width = 650, Height = 700, MinWidth = 420, MinHeight = 360,
                WindowStartupLocation = WindowStartupLocation.CenterOwner };
            FluentUi.PrepareWindow(dialog);
            dialog.Background = FluentUi.Brush("#101722");
            DockPanel root = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = root;
            DockPanel footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = true };
            DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
            WrapPanel actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(actions, Dock.Right); footer.Children.Add(actions);
            TextBlock footerStatus = Text("", 12, MutedBrush);
            footerStatus.TextWrapping = TextWrapping.Wrap;
            footerStatus.Margin = new Thickness(0, 0, 8, 0);
            footer.Children.Add(footerStatus);
            Button save = UpdateCenterButton(UiLanguage.T("Сохранить настройки", "Save settings"), true);
            Button check = UpdateCenterButton(UiLanguage.T("Проверить сейчас", "Check now"), true);
            Button close = UpdateCenterButton(UiLanguage.T("Закрыть", "Close"), false);
            close.Margin = new Thickness(0);
            actions.Children.Add(check); actions.Children.Add(save); actions.Children.Add(close);
            close.Click += delegate { dialog.Close(); };
            StackPanel layout = new StackPanel();
            ScrollViewer scroll = new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            FluentUi.StyleSettingsScroll(scroll); root.Children.Add(scroll);
            TextBlock title = Text(UiLanguage.T("Обновления", "Updates"), 23, WhiteBrush); title.FontWeight = FontWeights.Bold;
            layout.Children.Add(title);
            bool coreBusy = false, pluginBusy = false;
            Action refresh = null;
            Action resetCoreChannel;
            Action<AppUpdate.AutoBatch, bool> refreshCoreStatus;
            StackPanel corePanel = BuildCoreUpdatePanel(dialog, delegate(bool value) {
                coreBusy = value; if (refresh != null) refresh();
            }, out resetCoreChannel, out refreshCoreStatus);
            string currentSection = initialSection;
            StackPanel pluginPanel = new StackPanel { Tag = "UpdateCenterPlugins" };
            StackPanel settingsPanel = new StackPanel { Tag = "UpdateCenterSettings" };
            WrapPanel tabs = new WrapPanel { Margin = new Thickness(0, 8, 0, 6) };
            layout.Children.Add(tabs);
            Button coreTab = UpdateCenterButton("AppShelf", false);
            Button pluginsTab = UpdateCenterButton(UiLanguage.T("Плагины", "Plugins"), false);
            Button settingsTab = UpdateCenterButton(UiLanguage.T("Автопроверка", "Automatic checks"), false);
            tabs.Children.Add(coreTab); tabs.Children.Add(pluginsTab); tabs.Children.Add(settingsTab);
            if (owner != null && Object.Equals(owner.Tag, "AppShelfSettings")) settingsTab.Visibility = Visibility.Collapsed;
            Action<string> selectSection = delegate(string section)
            {
                currentSection = section;
                corePanel.Visibility = section == "core" ? Visibility.Visible : Visibility.Collapsed;
                pluginPanel.Visibility = section == "plugins" ? Visibility.Visible : Visibility.Collapsed;
                settingsPanel.Visibility = section == "settings" ? Visibility.Visible : Visibility.Collapsed;
                save.Visibility = section == "settings" ? Visibility.Visible : Visibility.Collapsed;
                coreTab.FontWeight = section == "core" ? FontWeights.Bold : FontWeights.Normal;
                pluginsTab.FontWeight = section == "plugins" ? FontWeights.Bold : FontWeights.Normal;
                settingsTab.FontWeight = section == "settings" ? FontWeights.Bold : FontWeights.Normal;
                coreTab.Background = section == "core" ? UpdateSelectedBrush : FluentUi.SurfaceRaised;
                pluginsTab.Background = section == "plugins" ? UpdateSelectedBrush : FluentUi.SurfaceRaised;
                settingsTab.Background = section == "settings" ? UpdateSelectedBrush : FluentUi.SurfaceRaised;
                check.Visibility = section == "core" ? Visibility.Collapsed : Visibility.Visible;
                check.Content = section == "plugins" ? UiLanguage.T("Проверить все", "Check all") :
                    UiLanguage.T("Проверить сейчас", "Check now");
                check.ToolTip = UiLanguage.T("Проверить AppShelf и все плагины", "Check AppShelf and all plugins");
                if (refresh != null) refresh();
            };
            coreTab.Click += delegate { if (!coreBusy && !pluginBusy) selectSection("core"); };
            pluginsTab.Click += delegate { if (!coreBusy && !pluginBusy) selectSection("plugins"); };
            settingsTab.Click += delegate { if (!coreBusy && !pluginBusy) selectSection("settings"); };
            StackPanel pluginRows = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            List<Action> pluginStatusRefreshers = new List<Action>();
            // Only a successfully committed update in this window grants the shortcut.
            Dictionary<string, string> updatedPlugins = new Dictionary<string, string>(StringComparer.Ordinal);
            TextBlock pluginStatus = Text("", 12, MutedBrush); pluginStatus.TextWrapping = TextWrapping.Wrap;
            pluginStatus.Margin = new Thickness(0, 0, 0, 4);
            pluginPanel.Children.Add(pluginStatus);
            pluginPanel.Children.Add(pluginRows);
            dialog.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { if (pluginBusy) e.Cancel = true; };
            Action refreshPlugins = null;
            refreshPlugins = delegate
            {
                pluginRows.Children.Clear();
                pluginStatusRefreshers.Clear();
                try
                {
                    PluginPackageStore store = new PluginPackageStore(ConfigStore.DirectoryPath);
                    foreach (InstalledPlugin entry in store.List())
                    {
                        InstalledPlugin plugin = entry;
                        if (plugin.Manifest == null || plugin.Error != null) continue;
                        DockPanel row = new DockPanel { LastChildFill = true };
                        StackPanel info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                        TextBlock name = Text(plugin.Manifest.DisplayName, 15, WhiteBrush);
                        name.FontWeight = FontWeights.SemiBold; name.TextWrapping = TextWrapping.Wrap;
                        info.Children.Add(name);
                        TextBlock version = Text(UiLanguage.T("Версия ", "Version ") + plugin.Manifest.Version, 12, MutedBrush);
                        version.Margin = new Thickness(0, 3, 0, 3);
                        info.Children.Add(version);
                        TextBlock targetState = Text("", 12, MutedBrush);
                        targetState.TextWrapping = TextWrapping.Wrap;
                        info.Children.Add(targetState);
                        string updatedVersion;
                        bool justUpdated = updatedPlugins.TryGetValue(plugin.Id, out updatedVersion) &&
                            updatedVersion == plugin.Manifest.Version;
                        StackPanel cardActions = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
                        DockPanel.SetDock(cardActions, Dock.Right); row.Children.Add(cardActions);
                        if (justUpdated)
                        {
                            TextBlock updatedState = Text(plugin.Enabled ?
                                UiLanguage.T("Обновлён · Включён", "Updated · Enabled") :
                                UiLanguage.T("Обновлён · Отключён", "Updated · Disabled"), 12,
                                plugin.Enabled ? FluentUi.Green : FluentUi.Amber);
                            updatedState.Tag = "CenterPluginActivationState:" + plugin.Id;
                            updatedState.TextWrapping = TextWrapping.Wrap;
                            info.Children.Add(updatedState);
                            if (!plugin.Enabled)
                            {
                                Button enable = UpdateCenterButton(UiLanguage.T("Включить", "Enable"), true);
                                enable.Tag = "CenterPluginEnable:" + plugin.Id;
                                enable.ToolTip = UiLanguage.T("Включить обновлённый плагин", "Enable the updated plugin");
                                enable.Margin = new Thickness(0, 0, 0, 5);
                                enable.Click += async delegate
                                {
                                    if (coreBusy || pluginBusy || _automaticUpdateBusy) return;
                                    InstalledPlugin current = store.List().Find(delegate(InstalledPlugin item) { return item.Id == plugin.Id; });
                                    if (current == null || current.Error != null || current.Manifest == null ||
                                        current.Manifest.Version != updatedVersion || current.Enabled)
                                    {
                                        refreshPlugins(); refresh(); return;
                                    }
                                    pluginBusy = true; _automaticPluginManagerOpen = true; refresh();
                                    try
                                    {
                                        bool attempted = false, failed = false;
                                        try
                                        {
                                            // Use the same explicit enable path as the manager, including migration consent.
                                            Func<Task> action = PrepareNetworkPluginEnable(dialog, current);
                                            if (action == null) return;
                                            attempted = true;
                                            await action();
                                            pluginStatus.Text = UiLanguage.T("Плагин включён: ", "Plugin enabled: ") + current.Manifest.DisplayName;
                                        }
                                        catch (Exception error)
                                        {
                                            failed = true;
                                            ConfigStore.Log(error);
                                            pluginStatus.Text = UiLanguage.T("Не удалось включить плагин: ", "Could not enable plugin: ") + error.Message;
                                        }
                                        // SetEnabledAsync can persist enabled before a background handshake fails.
                                        // C# 5 permits await here, not inside catch/finally.
                                        if (attempted && failed)
                                        {
                                            try { await GetPluginRuntime().SetEnabledAsync(plugin.Id, false); }
                                            catch (Exception rollback) { ConfigStore.Log(rollback); pluginStatus.Text += "\n" + rollback.Message; }
                                        }
                                    }
                                    finally
                                    {
                                        pluginBusy = false; _automaticPluginManagerOpen = false;
                                        if (_pluginWidgets != null) _pluginWidgets.InvalidateStopped();
                                        refreshPlugins(); refresh();
                                    }
                                };
                                cardActions.Children.Add(enable);
                            }
                        }
                        if (plugin.Manifest.Update != null && plugin.Manifest.Update.Provider == "github")
                        {
                            string key = "plugin:" + plugin.Id + "@" + plugin.Manifest.Update.Repository.ToLowerInvariant();
                            pluginStatusRefreshers.Add(delegate { UpdateTargetStatus(targetState, _automaticUpdateBatch,
                                key, plugin.Manifest.Version, _automaticUpdateBusy, _automaticInventoryChanged); });
                            Button update = UpdateCenterButton(UiLanguage.T("Подробнее", "Details"), true);
                            update.Margin = new Thickness(0);
                            update.VerticalAlignment = VerticalAlignment.Center;
                            update.ToolTip = UiLanguage.T("Проверить, скачать или установить обновление", "Check, download or install an update");
                            update.Tag = "CenterPluginUpdate:" + plugin.Id;
                            update.Click += async delegate
                            {
                                if (coreBusy || pluginBusy || _automaticUpdateBusy) return;
                                pluginBusy = true; _automaticPluginManagerOpen = true; refresh();
                                try
                                {
                                    pluginStatus.Text = await PluginManagerWindow.RunOnlineUpdate(dialog, store, GetPluginRuntime(),
                                        _config.BackupDirectory, BackupAutomation.BeforeUpdateEnabled(_config), plugin,
                                        delegate(string message) { pluginStatus.Text = message; },
                                        delegate(PluginManifest installed) { updatedPlugins[installed.Id] = installed.Version; },
                                        HandlePluginUpdateRestart);
                                }
                                catch (Exception error) { ConfigStore.Log(error); pluginStatus.Text = error.Message; }
                                finally
                                {
                                    pluginBusy = false; _automaticPluginManagerOpen = false;
                                    InvalidateAutomaticPluginResults();
                                    if (_pluginWidgets != null) _pluginWidgets.InvalidateStopped();
                                    refreshPlugins(); refresh();
                                }
                            };
                            cardActions.Children.Add(update);
                        }
                        else targetState.Text = UiLanguage.T("Обновление из файла — в менеджере плагинов.", "Update from a file in the plugin manager.");
                        FrameworkElement glyph = UpdateGlyph(plugin.Id);
                        DockPanel.SetDock(glyph, Dock.Left); row.Children.Add(glyph);
                        row.Children.Add(info);
                        Border card = UpdateCard(row);
                        card.Tag = "UpdateCenterPluginCard:" + plugin.Id;
                        pluginRows.Children.Add(card);
                    }
                    if (pluginRows.Children.Count == 0) pluginRows.Children.Add(Text(UiLanguage.T("Нет установленных плагинов.", "No installed plugins."), 13, MutedBrush));
                }
                catch (Exception error) { ConfigStore.Log(error); pluginStatus.Text = error.Message; }
            };
            Func<bool> canSnooze;
            Action<AppConfig> applyPreferences = BuildUpdatePreferences(settingsPanel, delegate { refresh(); }, out canSnooze);
            DockPanel summaryBody = new DockPanel { LastChildFill = true };
            System.Windows.Shapes.Path summaryIcon = new System.Windows.Shapes.Path {
                Width = 24, Height = 24, Stretch = Stretch.Uniform, StrokeThickness = 1.6,
                Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false };
            DockPanel.SetDock(summaryIcon, Dock.Left); summaryBody.Children.Add(summaryIcon);
            StackPanel summaryInfo = new StackPanel();
            TextBlock summaryTitle = Text("", 15, WhiteBrush);
            summaryTitle.FontWeight = FontWeights.SemiBold; summaryTitle.TextWrapping = TextWrapping.Wrap;
            summaryTitle.Tag = "UpdateSettingsSummaryTitle";
            TextBlock summaryTime = Text("", 12, MutedBrush);
            summaryTime.TextWrapping = TextWrapping.Wrap; summaryTime.Margin = new Thickness(0, 4, 0, 0);
            TextBlock summaryDetail = Text("", 12, MutedBrush);
            summaryDetail.TextWrapping = TextWrapping.Wrap; summaryDetail.Margin = new Thickness(0, 4, 0, 0);
            summaryInfo.Children.Add(summaryTitle); summaryInfo.Children.Add(summaryTime); summaryInfo.Children.Add(summaryDetail);
            summaryBody.Children.Add(summaryInfo);
            Border settingsSummary = UpdateCard(summaryBody);
            settingsSummary.Tag = "UpdateSettingsSummary";
            settingsSummary.Margin = new Thickness(0, 6, 0, 4);
            layout.Children.Add(settingsSummary);
            TextBlock status = Text("", 12, MutedBrush); status.TextWrapping = TextWrapping.Wrap; status.Tag = "AutoUpdateStatus";
            status.Margin = new Thickness(0, 4, 0, 8);
            layout.Children.Add(status);
            StackPanel results = new StackPanel { Tag = "AutoUpdateResults", Margin = new Thickness(0, 8, 0, 8) };
            layout.Children.Add(results);
            WrapPanel details = new WrapPanel();
            Button snooze = UpdateCenterButton(UiLanguage.T("Напомнить через 6 часов", "Remind me in 6 hours"), false);
            snooze.Tag = "UpdateCenterSnooze";
            details.Margin = new Thickness(0, 0, 0, 8);
            details.Children.Add(snooze);
            layout.Children.Add(details);
            layout.Children.Add(corePanel); layout.Children.Add(pluginPanel); layout.Children.Add(settingsPanel);
            selectSection(initialSection); refreshPlugins();
            snooze.Click += delegate
            {
                _automaticUpdateState.Snooze(DateTime.UtcNow);
                SaveAutomaticUpdateState(); RefreshAutomaticUpdateWindow();
            };
            refresh = delegate
            {
                check.IsEnabled = !_automaticUpdateBusy && !coreBusy && !pluginBusy;
                save.IsEnabled = _canSave && !coreBusy && !pluginBusy;
                close.IsEnabled = !coreBusy && !pluginBusy;
                tabs.IsEnabled = !coreBusy && !pluginBusy;
                corePanel.IsEnabled = !_automaticUpdateBusy && !pluginBusy;
                pluginPanel.IsEnabled = !_automaticUpdateBusy && !coreBusy && !pluginBusy;
                settingsPanel.IsEnabled = !coreBusy && !pluginBusy;
                DateTime? last = AppUpdate.AutoState.Time(_automaticUpdateState.LastSuccessTicks);
                string checkedAt = UiLanguage.T("Последняя успешная проверка: ", "Last successful check: ") + (last.HasValue ? last.Value.ToLocalTime().ToString("g") : UiLanguage.T("ещё не было", "not yet"));
                status.Text = checkedAt;
                footerStatus.Text = checkedAt;
                footerStatus.Visibility = currentSection == "core" ? Visibility.Visible : Visibility.Collapsed;
                status.Visibility = currentSection == "plugins" ? Visibility.Visible : Visibility.Collapsed;
                settingsSummary.Visibility = currentSection == "settings" ? Visibility.Visible : Visibility.Collapsed;
                if (_automaticUpdateBusy) status.Text += UiLanguage.T("\nПроверка выполняется…", "\nChecking…");
                else if (_automaticInventoryChanged && currentSection != "core")
                    status.Text += UiLanguage.T("\nПроверьте плагины для обновления статусов.", "\nCheck plugins to refresh their status.");
                else if (_automaticUpdateBatch != null)
                    status.Text += _automaticUpdateBatch.Failed > 0 ? UiLanguage.T("\nЧасть источников недоступна. Следующая фоновая попытка не ранее чем через 30 минут.", "\nSome sources are unavailable. The next background attempt is in at least 30 minutes.") :
                        _automaticUpdateBatch.Available.Count == 0 ? UiLanguage.T("\nБолее новых версий в проверенных каналах нет.", "\nNo newer versions in the checked channels.") : UiLanguage.T("\nДоступны обновления: ", "\nUpdates available: ") + _automaticUpdateBatch.Available.Count;
                DateTime? retry = AppUpdate.AutoState.Time(_automaticUpdateState.RetryTicks);
                if (retry.HasValue && retry.Value > DateTime.UtcNow) status.Text += UiLanguage.T("\nСледующая попытка после ", "\nNext attempt after ") + retry.Value.ToLocalTime().ToString("g");
                DateTime? later = AppUpdate.AutoState.Time(_automaticUpdateState.SnoozeTicks);
                if (later.HasValue && later.Value > DateTime.UtcNow) status.Text += UiLanguage.T("\nУведомления отложены до ", "\nNotifications postponed until ") + later.Value.ToLocalTime().ToString("g");
                summaryTime.Text = checkedAt;
                summaryTitle.Foreground = MutedBrush;
                summaryIcon.Data = Geometry.Parse("M12,2 A10,10 0 1 1 12,22 A10,10 0 1 1 12,2 M12,7 V13 M12,17 H12.2");
                if (_automaticUpdateBusy)
                    summaryTitle.Text = UiLanguage.T("Проверка выполняется…", "Checking…");
                else if (_automaticInventoryChanged)
                    summaryTitle.Text = UiLanguage.T("Требуется повторная проверка", "Check again to refresh");
                else if (_automaticUpdateBatch == null || _automaticUpdateBatch.Checked == 0 && _automaticUpdateBatch.Failed == 0)
                    summaryTitle.Text = UiLanguage.T("Нет актуальных результатов проверки", "No current check results");
                else if (_automaticUpdateBatch.Failed > 0)
                {
                    summaryTitle.Text = UiLanguage.T("Часть источников недоступна", "Some sources are unavailable");
                    summaryTitle.Foreground = FluentUi.Amber;
                }
                else if (_automaticUpdateBatch.Available.Count > 0)
                {
                    summaryTitle.Text = UiLanguage.T("Доступны обновления: ", "Updates available: ") + _automaticUpdateBatch.Available.Count;
                    summaryTitle.Foreground = FluentUi.Accent;
                }
                else
                {
                    summaryTitle.Text = UiLanguage.T("Все проверенные компоненты актуальны", "All checked components are up to date");
                    summaryTitle.Foreground = UpdateSuccessBrush;
                    summaryIcon.Data = Geometry.Parse("M12,2 A10,10 0 1 1 12,22 A10,10 0 1 1 12,2 M7,12 L10,15 L17,8");
                }
                summaryIcon.Stroke = summaryTitle.Foreground;
                summaryDetail.Text = "";
                if (_automaticInventoryChanged && !_automaticUpdateBusy)
                    summaryDetail.Text = UiLanguage.T("Проверьте плагины для обновления статусов.", "Check plugins to refresh their status.");
                if (retry.HasValue && retry.Value > DateTime.UtcNow)
                    summaryDetail.Text += (summaryDetail.Text.Length == 0 ? "" : "\n") + UiLanguage.T("Следующая попытка после ", "Next attempt after ") + retry.Value.ToLocalTime().ToString("g");
                else if (!_automaticUpdateBusy && _automaticUpdateBatch != null && _automaticUpdateBatch.Failed > 0)
                    summaryDetail.Text += (summaryDetail.Text.Length == 0 ? "" : "\n") + UiLanguage.T("Следующая фоновая попытка не ранее чем через 30 минут.", "The next background attempt is in at least 30 minutes.");
                if (later.HasValue && later.Value > DateTime.UtcNow)
                    summaryDetail.Text += (summaryDetail.Text.Length == 0 ? "" : "\n") + UiLanguage.T("Уведомления отложены до ", "Notifications postponed until ") + later.Value.ToLocalTime().ToString("g");
                summaryDetail.Visibility = summaryDetail.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                results.Children.Clear();
                results.Visibility = currentSection == "settings" && _automaticUpdateBatch != null &&
                    _automaticUpdateBatch.Available.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                refreshCoreStatus(_automaticUpdateBatch, _automaticUpdateBusy);
                foreach (Action updateStatus in pluginStatusRefreshers) updateStatus();
                if (_automaticUpdateBatch != null)
                    foreach (AppUpdate.UpdateNotice notice in _automaticUpdateBatch.Available)
                    {
                        TextBlock line = Text(AutomaticNoticeCaption(notice), 13, WhiteBrush);
                        line.TextWrapping = TextWrapping.Wrap; line.Margin = new Thickness(0, 3, 0, 3);
                        results.Children.Add(line);
                    }
                bool hasUpdates = _automaticUpdateBatch != null && _automaticUpdateBatch.Available.Count > 0;
                details.Visibility = hasUpdates ? Visibility.Visible : Visibility.Collapsed;
                snooze.IsEnabled = _canSave && canSnooze() && !_automaticUpdateBusy && hasUpdates;
            };
            save.Click += delegate
            {
                AppConfig next = _config.Copy();
                applyPreferences(next);
                bool changedPolicy = AutomaticPolicy(next) != AutomaticPolicy(_config);
                bool changedChannel = next.CheckBetaUpdates != _config.CheckBetaUpdates;
                if (!SaveConfigChanges(next)) return;
                if (changedChannel) resetCoreChannel();
                if (changedPolicy) AutomaticUpdatePolicyChanged();
                refresh(); status.Text += UiLanguage.T("\nНастройки сохранены.", "\nSettings saved.");
                summaryDetail.Text += (summaryDetail.Text.Length == 0 ? "" : "\n") + UiLanguage.T("Настройки сохранены.", "Settings saved.");
                summaryDetail.Visibility = Visibility.Visible;
            };
            check.Click += async delegate { if (!coreBusy && !pluginBusy) await RunAutomaticUpdateCheck(true); };
            _automaticUpdateWindow = dialog;
            _refreshAutomaticUpdateWindow = refresh;
            refresh();
            try { dialog.ShowDialog(); } // Automatic update center boundary.
            finally { _refreshAutomaticUpdateWindow = null; _automaticUpdateWindow = null; }
        }

        private StackPanel BuildCoreUpdatePanel(Window dialog, Action<bool> onBusy, out Action resetChannel,
            out Action<AppUpdate.AutoBatch, bool> refreshSummary)
        {
            StackPanel root = new StackPanel { Tag = "UpdateCenterCore", Margin = new Thickness(0, 8, 0, 0) };
            StackPanel top = new StackPanel();
            Border card = UpdateCard(top);
            card.Tag = "UpdateCenterCoreCard";
            root.Children.Add(card);
            DockPanel heading = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 12) };
            FrameworkElement glyph = UpdateGlyph("core");
            DockPanel.SetDock(glyph, Dock.Left); heading.Children.Add(glyph);
            StackPanel info = new StackPanel();
            TextBlock name = Text("AppShelf", 15, WhiteBrush);
            name.FontWeight = FontWeights.SemiBold; info.Children.Add(name);
            TextBlock installed = Text(UiLanguage.T("Установлена версия ", "Installed version ") +
                AppUpdate.InstalledVersionText(), 12, MutedBrush);
            installed.Margin = new Thickness(0, 3, 0, 0);
            info.Children.Add(installed);
            heading.Children.Add(info);
            top.Children.Add(heading);

            TextBlock help = Text(UiLanguage.T("Источник: github.com/", "Source: github.com/") + AppUpdate.Owner + "/" +
                AppUpdate.Repository + UiLanguage.T(". Проверяются опубликованные релизы.", ". Published releases are checked."),
                12, MutedBrush);
            help.TextWrapping = TextWrapping.Wrap;
            card.ToolTip = help.Text;

            ComboBox versions = new ComboBox { Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 0, 0, 8), MinHeight = 28 };
            top.Children.Add(versions);

            TextBlock state = Text(UiLanguage.T("Не проверено", "Not checked"), 13, MutedBrush);
            state.Tag = "UpdateCenterCoreState";
            bool manualResult = false;
            refreshSummary = delegate(AppUpdate.AutoBatch batch, bool checking)
            {
                if (!manualResult) UpdateTargetStatus(state, batch, "core", AppUpdate.InstalledVersionText(), checking, false);
            };
            state.TextWrapping = TextWrapping.Wrap;
            state.Margin = new Thickness(0, 0, 0, 10);
            top.Children.Add(state);
            TextBlock lastCheck = Text("", 12, MutedBrush);
            lastCheck.TextWrapping = TextWrapping.Wrap;
            lastCheck.Margin = new Thickness(0, 0, 0, 8);
            top.Children.Add(lastCheck);
            top.Children.Add(new Border { Height = 1, Background = UpdateCardBorder, Margin = new Thickness(0, 2, 0, 10) });

            WrapPanel actions = new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Left
            };
            top.Children.Add(actions);
            Button check = UpdateCenterButton(UiLanguage.T("Проверить", "Check"), true);
            check.Tag = "CenterCoreCheck";
            Button install = UpdateCenterButton(UiLanguage.T("Обновить", "Update"), true);
            install.ToolTip = UiLanguage.T("Скачать, проверить и установить", "Download, verify and install");
            Button downloadOnly = UpdateCenterButton(UiLanguage.T("Скачать", "Download"), false);
            downloadOnly.ToolTip = UiLanguage.T("Скачать файл без установки", "Download the file without installing");
            install.IsEnabled = false;
            downloadOnly.IsEnabled = false;
            actions.Children.Add(check);
            actions.Children.Add(install);
            actions.Children.Add(downloadOnly);
            foreach (Button button in new[] { check, install, downloadOnly })
                button.Margin = new Thickness(0, 0, 8, 4);

            ScrollViewer notesScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 250
            };
            FluentUi.StyleSettingsScroll(notesScroll);
            TextBlock notesTitle = Text(UiLanguage.T("Список изменений", "Release notes"), 15, WhiteBrush);
            notesTitle.FontWeight = FontWeights.SemiBold;
            notesTitle.Margin = new Thickness(0, 4, 0, 8);
            root.Children.Add(notesTitle);
            Border notesBorder = new Border { Child = notesScroll, BorderBrush = UpdateCardBorder,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12),
                MinHeight = 100, Tag = "UpdateCenterNotes" };
            root.Children.Add(notesBorder);
            StackPanel notes = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            notesScroll.VerticalContentAlignment = VerticalAlignment.Top;
            notesScroll.Content = notes;
            Action<string> plainNotes = delegate(string value)
            {
                ReleaseNotesView.Render(notes, value, WhiteBrush, AccentBrush, false);
                notesScroll.ScrollToHome();
            };
            Action<string> releaseNotes = delegate(string value)
            {
                ReleaseNotesView.Render(notes, value, WhiteBrush, AccentBrush, true);
                notesScroll.ScrollToHome();
            };
            plainNotes(UiLanguage.T("Здесь появится описание доступного обновления.", "Release notes will appear here."));

            bool busy = false;
            bool installing = false;
            dialog.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (busy && !installing) e.Cancel = true;
            };
            AppUpdate.Release selected = null;
            string metadataNotice = "";
            Action<bool> setBusy = delegate(bool value)
            {
                busy = value;
                check.IsEnabled = !busy;
                install.IsEnabled = !busy && selected != null && AppUpdate.CanInstallCore(selected.VersionText, AppUpdate.InstalledVersionText());
                downloadOnly.IsEnabled = !busy && selected != null;
                versions.IsEnabled = !busy;
                onBusy(busy);
            };

            Action<AppUpdate.Release> showRelease = delegate(AppUpdate.Release latest)
            {
                selected = latest;
                if (latest == null) { install.IsEnabled = false; downloadOnly.IsEnabled = false; return; }
                int relation = AppUpdate.CompareReleaseVersions(latest.VersionText, AppUpdate.InstalledVersionText());
                state.Foreground = metadataNotice.Length > 0 ? FluentUi.Amber : relation > 0 ? FluentUi.Accent :
                    relation == 0 ? UpdateSuccessBrush : MutedBrush;
                state.Text = (relation <= 0 ? UiLanguage.T("Доступна для скачивания версия ", "Version available for download: ") :
                    latest.IsBeta ? UiLanguage.T("Доступна бета-версия ", "Pre-release available: ") : UiLanguage.T("Доступно обновление до ", "Update available: ")) + latest.VersionText +
                    " (" + (latest.Size / 1024) + UiLanguage.T(" КБ).", " KB).") + metadataNotice +
                    (latest.VersionText == AppUpdate.InstalledVersionText() && metadataNotice.Length == 0 ?
                        UiLanguage.T("\nУстановлена актуальная версия. Доступно повторное скачивание.", "\nUp to date. Repeat download available.") :
                        latest.VersionText == AppUpdate.InstalledVersionText() ? UiLanguage.T("\nУстановленная версия: доступно повторное скачивание.", "\nInstalled version: repeat download available.") : "") +
                    (AppUpdate.CanInstallCore(latest.VersionText, AppUpdate.InstalledVersionText()) ? "" : UiLanguage.T("\nВерсия старее установленной: доступно только скачивание файла.", "\nOlder than installed: file download only."));
                releaseNotes(UiLanguage.T("### Изменения версии ", "### Changes in version ") + latest.VersionText + "\n\n" + ReleaseNotesView.LocalizedNotes(latest.Notes));
                install.IsEnabled = !busy && AppUpdate.CanInstallCore(latest.VersionText, AppUpdate.InstalledVersionText());
                downloadOnly.IsEnabled = !busy;
            };
            versions.SelectionChanged += delegate
            {
                ComboBoxItem item = versions.SelectedItem as ComboBoxItem;
                if (item != null) showRelease(item.Tag as AppUpdate.Release);
            };
            Action clearVersions = delegate
            {
                versions.Items.Clear();
                versions.Visibility = Visibility.Collapsed;
                selected = null;
                metadataNotice = "";
            };

            resetChannel = delegate
            {
                clearVersions();
                manualResult = false;
                setBusy(false);
                lastCheck.Text = "";
                state.Foreground = MutedBrush;
                state.Text = UiLanguage.T("Канал обновлений изменён. Нажмите «Проверить».", "Update channel changed. Click Check.");
                plainNotes("");
            };

            check.Click += async delegate
            {
                if (busy) return;
                manualResult = true;
                state.Foreground = MutedBrush;
                clearVersions();
                setBusy(true);
                bool includeBeta = _config.CheckBetaUpdates;
                state.Text = includeBeta ? UiLanguage.T("Проверяю стабильные и бета-релизы GitHub…", "Checking stable releases and pre-releases on GitHub…") :
                    UiLanguage.T("Проверяю стабильный релиз GitHub…", "Checking the stable release on GitHub…");
                plainNotes("");
                lastCheck.Text = "";
                try
                {
                    AppUpdate.CheckResult result = await Task.Run<AppUpdate.CheckResult>(
                        delegate { return AppUpdate.CheckManually(includeBeta); });
                    if (!dialog.IsVisible) return;
                    lastCheck.Text = result.CheckedUtc.HasValue
                        ? UiLanguage.T("Последняя успешная проверка: ", "Last successful check: ") +
                            result.CheckedUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss") +
                            (result.FromCache ? UiLanguage.T(" (из кэша)", " (cached)") : "")
                        : UiLanguage.T("Успешных проверок этого канала пока нет.", "No successful checks for this channel yet.");
                    if (result.RetryUtc.HasValue)
                    {
                        metadataNotice = "\n" + UiLanguage.T("Источник ограничил запросы до ", "Source limited requests until ") +
                            result.RetryUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss") + ".";
                    }
                    if (result.Error != null)
                    {
                        metadataNotice += "\n" + UiLanguage.T("Источник недоступен: ", "Source unavailable: ") + result.Error;
                    }
                    if (result.FromCache && result.CheckedUtc.HasValue)
                        metadataNotice += "\n" + UiLanguage.T("Используются проверенные метаданные от ", "Using verified metadata from ") + result.CheckedUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss") +
                            UiLanguage.T(". Файл будет заново проверен по SHA-256.", ". The file will be checked against SHA-256 again.");
                    AppUpdate.Release[] releases = result.Releases;
                    if (releases == null || releases.Length == 0)
                    {
                        state.Foreground = FluentUi.Amber;
                        state.Text = UiLanguage.T("Нет проверенных метаданных для скачивания.", "No verified metadata for downloading.") + metadataNotice;
                        return;
                    }
                    string installedVersion = AppUpdate.InstalledVersionText();
                    foreach (AppUpdate.Release latest in releases)
                    {
                        versions.Items.Add(new ComboBoxItem
                        {
                            Content = latest.VersionText + (latest.VersionText == installedVersion ? UiLanguage.T(" — установлена", " — installed") : "") + (latest.IsBeta ? UiLanguage.T(" — бета", " — pre-release") : UiLanguage.T(" — стабильная", " — stable")),
                            Tag = latest
                        });
                    }
                    if (versions.Items.Count == 0)
                    {
                        state.Text = UiLanguage.T("Нет более новой версии в выбранном канале. Последний релиз: ", "No newer version in the selected channel. Latest release: ") +
                            releases[0].VersionText + ".";
                        releaseNotes(ReleaseNotesView.LocalizedNotes(releases[0].Notes));
                    }
                    else
                    {
                        versions.Visibility = versions.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                        versions.SelectedIndex = 0;
                    }
                }
                catch (Exception error)
                {
                    ConfigStore.Log(error);
                    if (dialog.IsVisible)
                    {
                        state.Foreground = FluentUi.Amber;
                        state.Text = UiLanguage.T("Не удалось проверить обновления: ", "Could not check for updates: ") + error.Message;
                        plainNotes(UiLanguage.T("Проверьте доступ к GitHub и наличие опубликованного ", "Check access to GitHub and make sure there is a published ") +
                            UiLanguage.T("Release с AppShelf.exe. Установленная версия не изменена.", "release containing AppShelf.exe. The installed version has not changed."));
                    }
                }
                finally { if (dialog.IsVisible) setBusy(false); }
            };

            downloadOnly.Click += async delegate
            {
                AppUpdate.Release release = selected;
                if (busy || release == null) return;
                Microsoft.Win32.SaveFileDialog picker = new Microsoft.Win32.SaveFileDialog {
                    Filter = UiLanguage.T("Приложение Windows (*.exe)|*.exe", "Windows application (*.exe)|*.exe"),
                    FileName = "AppShelf-" + release.VersionText + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".exe",
                    OverwritePrompt = false };
                if (picker.ShowDialog(dialog) != true) return;
                setBusy(true);
                AppUpdate.PreparedUpdate prepared = null;
                try
                {
                    state.Text = UiLanguage.T("Скачивание и проверка EXE…", "Downloading and verifying EXE…");
                    prepared = await Task.Run(delegate { return AppUpdate.Download(release, null); });
                    await Task.Run(delegate { AppUpdate.SavePreparedUpdate(prepared, picker.FileName); });
                    state.Text = UiLanguage.T("EXE скачан и проверен. Установка не запускалась: ", "EXE downloaded and verified. Installation was not started: ") + picker.FileName;
                }
                catch (Exception error) { state.Text = UiLanguage.T("Не удалось скачать EXE: ", "Could not download EXE: ") + error.Message; }
                finally { if (prepared != null) AppUpdate.Discard(prepared); if (dialog.IsVisible) setBusy(false); }
            };

            install.Click += async delegate
            {
                AppUpdate.Release release = selected;
                if (busy || release == null) return;
                if (!AppUpdate.CanInstallCore(release.VersionText, AppUpdate.InstalledVersionText()))
                {
                    state.Text = UiLanguage.T("Установка более старой версии запрещена. Можно скачать файл отдельно.", "Installing an older version is blocked. You can download the file separately.");
                    return;
                }
                if (MessageBox.Show(dialog,
                    UiLanguage.T("Скачать AppShelf ", "Download AppShelf ") + release.VersionText + UiLanguage.T(" и установить после ", " and install it after ") +
                    UiLanguage.T("закрытия текущей версии?\n\n", "closing the current version?\n\n") +
                    (release.IsBeta ? UiLanguage.T("Это бета-версия: возможны ошибки и нестабильная работа.\n\n", "This is a pre-release and may contain bugs or be unstable.\n\n") : "") +
                    UiLanguage.T("Приложение перезапустится. Пользовательские данные не меняются.", "AppShelf will restart. User data will not change."),
                    UiLanguage.T("AppShelf — установка обновления", "AppShelf — Install update"), MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;

                setBusy(true);
                state.Text = UiLanguage.T("Скачивание обновления…", "Downloading update…");
                AppUpdate.PreparedUpdate prepared = null;
                try
                {
                    prepared = await Task.Run<AppUpdate.PreparedUpdate>(
                        delegate
                        {
                            return AppUpdate.Download(release, delegate(long received, long total)
                            {
                                dialog.Dispatcher.BeginInvoke(new Action(delegate
                                {
                                    if (dialog.IsVisible)
                                        state.Text = UiLanguage.T("Скачивание обновления: ", "Downloading update: ") +
                                            (received * 100 / total) + "%";
                                }));
                            });
                        });
                    if (!dialog.IsVisible) return;
                    // Persistent user archives are optional; the installer still
                    // retains its independent staged rollback executable.
                    bool backupRequested = BackupAutomation.BeforeUpdateEnabled(_config);
                    bool backupReady = false;
                    while (backupRequested && !backupReady)
                    {
                        if (!EnsureBackupDirectory(dialog))
                        {
                            if (MessageBox.Show(dialog,
                                UiLanguage.T("Папка резервных копий не выбрана. Установить обновление без копии данных и EXE?", "No backup folder is selected. Install the update without backing up data and the EXE?"),
                                UiLanguage.T("AppShelf — резервная копия", "AppShelf — Backup"), MessageBoxButton.YesNo,
                                MessageBoxImage.Warning) != MessageBoxResult.Yes)
                                return;
                            break; // Explicit user approval to proceed without a backup.
                        }
                        state.Text = UiLanguage.T("Создаю и проверяю резервную копию перед обновлением…", "Creating and verifying a backup before updating…");
                        AppConfig backupConfig = _config.Copy();
                        string oldVersion = AppUpdate.InstalledVersionText();
                        string oldExecutable = Process.GetCurrentProcess().MainModule.FileName;
                        try
                        {
                            await Task.Run(delegate
                            {
                                BackupAutomation.CreateBeforeUpdate(backupConfig,
                                    oldExecutable, oldVersion, release.VersionText);
                            });
                            backupReady = true;
                        }
                        catch (Exception backupError)
                        {
                            ConfigStore.Log(backupError);
                            MessageBoxResult answer = MessageBox.Show(dialog,
                                UiLanguage.T("Не удалось сохранить резервную копию:\n", "Could not save the backup:\n") +
                                backupError.Message + UiLanguage.T("\n\nДа — повторить.\nНет — установить без копии.\nОтмена — отказаться от установки.", "\n\nYes — retry.\nNo — install without a backup.\nCancel — abort installation."),
                                UiLanguage.T("AppShelf — резервная копия", "AppShelf — Backup"), MessageBoxButton.YesNoCancel,
                                MessageBoxImage.Warning);
                            if (answer == MessageBoxResult.Yes) continue;
                            if (answer != MessageBoxResult.No) return;
                            break; // The skip is a deliberate, explicitly confirmed choice.
                        }
                    }
                    state.Text = backupReady
                        ? UiLanguage.T("Копия сохранена. Запускаю установщик…", "Backup saved. Starting the installer…")
                        : (backupRequested ? UiLanguage.T("Установка без резервной копии по твоему подтверждению…", "Installing without a backup as confirmed…")
                            : UiLanguage.T("Резервирование перед обновлением выключено. Запускаю установщик…", "Backup before updating is disabled. Starting the installer…"));
                    AppUpdate.StartInstaller(prepared);
                    // The staged helper waits for this process to exit before replacing EXE.
                    installing = true;
                    dialog.Close();
                    Application.Current.Shutdown();
                }
                catch (Exception error)
                {
                    ConfigStore.Log(error);
                    if (dialog.IsVisible)
                    {
                        state.Text = UiLanguage.T("Обновление не установлено: ", "Update was not installed: ") + error.Message;
                        plainNotes(UiLanguage.T("Текущий EXE не изменён. Можно повторить попытку.", "The current EXE has not changed. You can try again."));
                    }
                }
                finally
                {
                    if (!installing) AppUpdate.Discard(prepared);
                    if (dialog.IsVisible) setBusy(false);
                }
            };
            check.IsEnabled = true;
            return root;
        }
    }
}
