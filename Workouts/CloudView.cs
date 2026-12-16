// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AppShelf.Workouts
{
    internal sealed partial class Editor
    {
        private SyncVault vault;
        private Func<WorkoutEndpoint> selectedCloud;
        private string cloudNote;
        private bool cloudWarning;
        private readonly List<string> conflictIds = new List<string>();
        private bool Connected { get { return vault != null && vault.Enabled; } }
        private bool DraftOpen { get { return dirty || (draft != null && draft.EditingId != null); } }

        // Use the journal's one controller even when the editor isn't open.
        // This path is created only on an explicit settings command. It needs a
        // dispatcher and consent owner, but no hidden editor, window or timer.
        private readonly Window settingsHost;
        internal Action ShowSyncSettings;
        internal event Action SyncSettingsChanged;

        internal Editor(Storage source, Window host, Func<WorkoutEndpoint> selected)
        {
            if (host == null) throw new ArgumentNullException("host");
            settingsHost = host;
            text = new Messages();
            storage = source;
            selectedCloud = selected;
            vault = new SyncVault(source);
            host.Closed += delegate
            {
                cloudClosed = true;
                if (running != null) running.Cancelled = true;
            };
        }

        internal SyncChoice SettingsChoice
        {
            get
            {
                if (vault == null) throw new InvalidDataException();
                return vault.Choice;
            }
        }

        internal bool SettingsBusy { get { return running != null; } }
        internal WorkoutEndpoint SettingsEndpoint() { return selectedCloud(); }
        internal void SyncFromSettings() { StartCloud(true); }

        internal string SettingsSummary()
        {
            string note = cloudNote ?? "";
            if (!Connected) return note;
            string when = vault.Last == null ? UiLanguage.T("ещё не было", "not yet") :
                Rules.Instant(vault.Last).ToLocalTime().ToString("g", text.Culture);
            return UiLanguage.T("Последний успешный обмен: ", "Last successful sync: ") + when +
                UiLanguage.T(" · К отправке: ", " · Pending: ") + vault.Graph.Pending.Count() +
                UiLanguage.T(" · Конфликты: ", " · Conflicts: ") + vault.Graph.Conflicts.Count() +
                (String.IsNullOrEmpty(note) ? "" : "\n" + note);
        }

        private void NotifySettings()
        {
            Action changed = SyncSettingsChanged;
            if (changed != null) changed();
        }

        private void PrepareCloud(Func<WorkoutEndpoint> selected)
        {
            selectedCloud = selected;
            On("CloudTab", UiLanguage.T("Обмен", "Sync"), delegate { Switch(Pane.Cloud); });
            On("CloudToggle", UiLanguage.T("Настройки…", "Settings…"), delegate
            {
                if (ShowSyncSettings != null) ShowSyncSettings();
            });
            Get<Button>("CloudToggle").ToolTip = UiLanguage.T("Настройки → Синхронизация", "Settings → Synchronization");
            On("CloudNow", UiLanguage.T("Синхронизировать", "Sync now"), delegate { StartCloud(true); });
            On("CloudResolve", UiLanguage.T("Оставить выбранное", "Keep selected"), ResolveWorkout);
            ComboBox conflicts = Get<ComboBox>("CloudConflict");
            AutomationProperties.SetName(conflicts, UiLanguage.T("Конфликт тренировки", "Workout conflict"));
            conflicts.SelectionChanged += delegate { ShowVariants(); };
            Get<ListBox>("CloudVariants").SelectionChanged += delegate { UpdateResolve(); };
            try { vault = new SyncVault(storage); }
            catch (Exception)
            {
                cloudWarning = true;
                cloudNote = UiLanguage.T("Состояние обмена недоступно. Записи остались на ПК. Перезагрузите дневник.",
                    "Sync state unavailable. The local journal is intact. Reopen the journal.");
            }
            Window.ContentRendered += delegate { if (Connected) StartCloud(false); };
            Window.Closed += delegate { cloudClosed = true; if (running != null) running.Cancelled = true; };
            UpdateCloudTab();
        }

        private static string ProviderTitle(string provider)
        {
            return provider == "yandex" ? UiLanguage.T("Яндекс Диск", "Yandex Disk") : "WebDAV";
        }

        private string CloudFooter()
        {
            if (vault == null) return UiLanguage.T("Проблема обмена. Откройте «Обмен».", "Sync issue. Open Sync.");
            if (!Connected) return UiLanguage.T("Записи хранятся на этом ПК", "Entries are stored on this PC");
            if (vault.Graph.Conflicts.Any()) return UiLanguage.T("Есть конфликты. Откройте «Обмен».", "Conflicts found. Open Sync.");
            return cloudWarning ? UiLanguage.T("Проверьте вкладку «Обмен».", "Check the Sync tab.") :
                UiLanguage.T("Обмен: ", "Sync: ") + ProviderTitle(vault.Choice.Provider);
        }

        private void UpdateCloudTab()
        {
            int count = Connected ? vault.Graph.Conflicts.Count() : 0;
            Get<Button>("CloudTab").Content = UiLanguage.T("Обмен", "Sync") +
                (count > 0 ? " · " + count : cloudWarning ? " !" : running != null ? "…" : "");
        }

        private void CloudMessage(string note, bool warning)
        {
            cloudNote = note;
            cloudWarning = warning;
            NotifySettings();
            if (settingsHost != null) return;
            UpdateCloudTab();
            if (pane == Pane.Cloud) RefreshCloud();
            if (!DraftOpen) Hint(null, warning);
        }

        private void RefreshCloud()
        {
            Get<Button>("CloudNow").IsEnabled = Connected && running == null;
            Get<TextBlock>("CloudTitle").Text = Connected ? UiLanguage.T("Дневник · ", "Journal · ") + ProviderTitle(vault.Choice.Provider) :
                UiLanguage.T("Обмен дневником", "Journal sync");
            string info = UiLanguage.T("Обмен выключен. Используется уже подключённое облако, отдельно от напоминаний.",
                "Sync is off. The journal uses your connected cloud separately from reminders.");
            if (Connected)
            {
                string when = vault.Last == null ? UiLanguage.T("ещё не было", "not yet") :
                    Rules.Instant(vault.Last).ToLocalTime().ToString("g", text.Culture);
                info = UiLanguage.T("Успешный обмен: ", "Last successful sync: ") + when +
                    UiLanguage.T("   ·   К отправке: ", "   ·   Pending: ") + vault.Graph.Pending.Count() +
                    UiLanguage.T("   ·   Конфликты: ", "   ·   Conflicts: ") + vault.Graph.Conflicts.Count();
            }
            else if (vault == null) info = UiLanguage.T("Обмен приостановлен.", "Sync is paused.");
            Get<TextBlock>("CloudInfo").Text = info;
            TextBlock statusText = Get<TextBlock>("CloudStatus");
            statusText.Foreground = Color(cloudWarning ? "#FFBBAC" : "#B3C9E2");
            statusText.Text = cloudNote ?? UiLanguage.T("Ваши тренировки остаются на этом ПК до подключения.",
                "Workouts stay on this PC until you connect.");
            ComboBox conflicts = Get<ComboBox>("CloudConflict");
            conflicts.Items.Clear();
            conflictIds.Clear();
            Get<ListBox>("CloudVariants").Items.Clear();
            if (Connected)
                foreach (string key in vault.Graph.Conflicts)
                {
                    Workout sample = vault.Graph.Heads(key).First(n => n.Event.Workout != null).Event.Workout;
                    conflictIds.Add(key);
                    conflicts.Items.Add(conflictIds.Count + ". " + ShortDay(Rules.Day(sample.LocalDate)) + " · " + sample.Entries[0].NameAtTime);
                }
            Get<Grid>("CloudChoices").Visibility = conflictIds.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (conflictIds.Count > 0) conflicts.SelectedIndex = 0;
            UpdateResolve();
        }

        private void ShowVariants()
        {
            ListBox versions = Get<ListBox>("CloudVariants");
            versions.Items.Clear();
            int index = Get<ComboBox>("CloudConflict").SelectedIndex;
            if (index < 0 || !Connected) return;
            string selectedId = conflictIds[index];
            string local = SyncWire.Payload(storage.Current.Workouts.FirstOrDefault(x => x.Id == selectedId));
            foreach (CloudNode node in vault.Graph.Heads(selectedId))
            {
                string description = UiLanguage.T("Запись удалена", "Deleted workout");
                if (node.Event.Workout != null)
                {
                    HistoryRow summary = ToHistory(node.Event.Workout);
                    string modified = Rules.Instant(node.Event.Workout.UpdatedAtUtc).ToLocalTime().ToString("g", text.Culture);
                    description = summary.When + UiLanguage.T("   ·   Изменено: ", "   ·   Edited: ") + modified +
                        Environment.NewLine + summary.Summary;
                }
                if (node.Payload == local) description = UiLanguage.T("На этом ПК: ", "On this PC: ") + description;
                var item = new ListBoxItem { Tag = node.Event.Id, Content = new TextBlock {
                    Text = (versions.Items.Count + 1) + ". " + description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3,3,3,6)
                }};
                AutomationProperties.SetName(item, description);
                versions.Items.Add(item);
            }
            versions.SelectedIndex = -1;
        }

        private void UpdateResolve()
        {
            Get<Button>("CloudResolve").IsEnabled = running == null && Connected && Get<ListBox>("CloudVariants").SelectedIndex >= 0;
        }

        internal void ChangeCloudConsent(Window owner)
        {
            if (vault == null) return;
            try
            {
                if (Connected)
                {
                    if (running != null) running.Cancelled = true;
                    retryOnIdle = false;
                    SyncChoice old = vault.Choice;
                    vault.Set(new SyncChoice { Key = old.Key, Space = old.Space, Provider = old.Provider, Enabled = false });
                    CloudMessage(UiLanguage.T("Обмен отключён. Данные на ПК и в облаке не удалены.",
                        "Disconnected. Files on this PC and in the cloud are unchanged."), false);
                    return;
                }
                WorkoutEndpoint target = selectedCloud();
                if (target == null)
                {
                    CloudMessage(UiLanguage.T("Подключите облако в разделе «Настройки → Синхронизация». Дневник пока не отправлен.",
                        "Connect a cloud in Settings → Synchronization first. The journal has not been uploaded."), true);
                    return;
                }
                string title = ProviderTitle(target.Provider);
                if (AppDialog.Show(owner, UiLanguage.T("Включить обмен дневником через ", "Enable journal sync via ") + title + "?\n\n" +
                    UiLanguage.T("Истории объединятся. Записи и изменения хранятся в workout-v1/, связи упражнений — отдельно, без дополнительного шифрования. Перед первым изменением непустого дневника из облака останется копия на ПК. Обмен при открытии и сохранении. Удаление тренировки передаётся на другие устройства.",
                        "Histories will merge. Workouts and changes are stored in workout-v1/; exercise links are separate, without additional encryption. A local copy is kept before the first cloud change to a nonempty journal. Sync runs on open and save. Deleting a workout also syncs to other devices."),
                    text.Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                if (!target.Current()) throw new OperationCanceledException();
                vault.Set(target.Choice(true));
                StartCloud(true);
            }
            catch (Exception ex) { CloudError(ex); }
        }

        private bool BlockedByConflict(string id)
        {
            if (id == null || !Connected || !vault.Graph.Conflict(id)) return false;
            Switch(Pane.Cloud);
            Get<ComboBox>("CloudConflict").SelectedIndex = conflictIds.IndexOf(id);
            Hint(UiLanguage.T("Сначала выберите версию тренировки.", "Choose a workout version first."), true);
            return true;
        }

        private void ResolveWorkout()
        {
            int index = Get<ComboBox>("CloudConflict").SelectedIndex;
            ListBoxItem chosen = Get<ListBox>("CloudVariants").SelectedItem as ListBoxItem;
            if (chosen == null || index < 0 || !Connected || running != null) return;
            if (DraftOpen) { WarnDraft(); return; }
            try
            {
                string id = conflictIds[index], eventId = (string)chosen.Tag;
                CloudNode option = vault.Graph.Find(eventId);
                if (!Ask(option.Event.Workout == null
                    ? UiLanguage.T("Подтвердить удаление этой тренировки на всех устройствах?", "Confirm deletion of this workout on all devices?")
                    : UiLanguage.T("Оставить выбранную версию тренировки на всех устройствах?", "Keep this workout version on all devices?"))) return;
                RequireEndpoint();
                SyncGraph selected = vault.Graph.Resolve(id,eventId);
                vault.Commit(selected.Project(storage.Current),selected,false);
                ReloadAfterSync();
                StartCloud(false);
            }
            catch (Exception error) { CloudError(error); }
        }
    }
}
