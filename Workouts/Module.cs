// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AppShelf.Workouts;

namespace AppShelf
{
    public sealed partial class MainWindow
    {
        private Editor _workoutEditor;
        private Func<WorkoutEndpoint> _workoutCloudProvider = CloudProvider.Selected;

        partial void AddWorkoutSyncControls(Window owner, StackPanel card, ref Action refresh)
        {
            var toggle = new CheckBox { Content = UiLanguage.T("Обмен дневником", "Journal sync"),
                Foreground = WhiteBrush, Tag = "WorkoutSyncToggle", Margin = new Thickness(0, 1, 0, 5) };
            var mode = SyncCaption("");
            mode.Tag = "WorkoutSyncMode";
            var details = SyncCaption("");
            details.Tag = "WorkoutSyncStatus";
            var now = SyncButton("WorkoutSyncNow", UiLanguage.T("Синхронизировать", "Sync now"));
            System.Windows.Automation.AutomationProperties.SetName(now,
                UiLanguage.T("Синхронизировать дневник тренировок", "Sync workout journal now"));
            card.Children.Add(toggle);
            card.Children.Add(mode);
            card.Children.Add(details);
            card.Children.Add(now);

            string profile = ConfigStore.DirectoryPath;
            string folder = Path.Combine(profile, "WorkoutJournal");
            // If a real editor exists, keep using its draft guard, connection
            // and in-flight job rather than making a parallel copy of the state.
            Editor session = _workoutEditor;
            Action draw = delegate
            {
                try
                {
                    if (ConfigStore.DirectoryPath != profile) throw new IOException();
                    SyncChoice choice = session == null ? SyncVault.InspectChoice(folder) : session.SettingsChoice;
                    bool enabled = choice != null && choice.Enabled;
                    toggle.IsChecked = enabled;
                    toggle.IsEnabled = false;
                    now.IsEnabled = false;
                    details.Text = session == null ? "" : session.SettingsSummary();
                    if (!_config.ShowWorkoutJournal)
                    {
                        mode.Text = UiLanguage.T("Модуль выключен. Включите его во «Встроенных модулях» и сохраните настройки.",
                            "Module off. Enable it in Built-in modules and save settings first.");
                        return;
                    }
                    WorkoutEndpoint target = session == null ? _workoutCloudProvider() : session.SettingsEndpoint();
                    bool matched = target != null && (!enabled || choice.Key == target.Key);
                    toggle.IsEnabled = enabled || matched;
                    now.IsEnabled = enabled && matched && (session == null || !session.SettingsBusy);
                    mode.Text = enabled && !matched
                        ? UiLanguage.T("Подключение изменилось. Обмен приостановлен. Отключите дневник и подключите его заново.",
                            "Connection changed. Sync paused. Disconnect the journal and reconnect it.")
                        : !matched ? UiLanguage.T("Сначала подключите облако выше. Записи пока остаются на ПК.",
                            "Connect a cloud above first. Entries stay on this PC.")
                        : enabled ? UiLanguage.T("Включено · при открытии и сохранении дневника.",
                            "On · when you open or save the journal.")
                        : UiLanguage.T("Выключено. Записи на этом ПК не отправляются.",
                            "Off. Entries on this PC are not uploaded.");
                }
                catch (Exception)
                {
                    toggle.IsEnabled = now.IsEnabled = false;
                    details.Text = "";
                    mode.Text = UiLanguage.T("Не удалось прочитать состояние обмена. Проверьте подключение и откройте дневник.",
                        "Cannot read sync status. Check the connection and open the journal.");
                }
            };
            refresh = draw;
            if (session != null) session.SyncSettingsChanged += draw;
            owner.Closed += delegate { if (session != null) session.SyncSettingsChanged -= draw; };
            Action<bool> run = delegate(bool change)
            {
                try
                {
                    if (!_config.ShowWorkoutJournal || ConfigStore.DirectoryPath != profile)
                        throw new IOException();
                    if (session == null)
                    {
                        session = new Editor(new Storage(folder), owner, _workoutCloudProvider);
                        session.SyncSettingsChanged += draw;
                    }
                    if (change)
                    {
                        var before = session.SettingsChoice;
                        if ((before != null && before.Enabled) != (toggle.IsChecked == true))
                            session.ChangeCloudConsent(owner);
                    }
                    else session.SyncFromSettings();
                    draw();
                }
                catch (Exception)
                {
                    draw();
                    details.Text = UiLanguage.T("Не удалось открыть дневник. Проверьте его записи и повторите попытку.",
                        "Could not open the journal. Check the entries and retry.");
                }
            };
            toggle.Click += delegate { run(true); };
            now.Click += delegate { run(false); };
        }

        partial void ShowWorkoutJournal()
        {
            if (!_config.ShowWorkoutJournal) return;
            if (_workoutEditor != null)
            {
                Window existing = _workoutEditor.Window;
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }

            // Do not touch the journal during startup, settings, menu construction or background work.
            Messages messages = new Messages();
            try
            {
                Storage storage = new Storage(Path.Combine(ConfigStore.DirectoryPath, "WorkoutJournal"));
                Editor editor = new Editor(storage, messages, _workoutCloudProvider);
                editor.ShowSyncSettings = delegate { ShowSettingsSection("sync"); };
                Window journal = editor.Window;
                journal.Owner = this;
                journal.Icon = Icon;
                journal.Closed += delegate { if (_workoutEditor == editor) _workoutEditor = null; };
                _workoutEditor = editor;
                journal.Show();
            }
            catch (Exception ex)
            {
                _workoutEditor = null;
                // No raw exception or personal data in the shared application log.
                Problem problem = ex as Problem;
                string message = problem != null ? messages.ProblemText(problem) :
                    ex is IOException || ex is UnauthorizedAccessException ? messages.ProblemText(new Problem(Fault.IO)) :
                    UiLanguage.T("Не удалось открыть окно дневника.", "Could not open the workout journal.");
                AppDialog.Show(this, message, messages.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        partial void CheckWorkoutDraft(Window owner, ref bool cancel)
        {
            if (_workoutEditor == null || !_workoutEditor.HasUnsavedChanges) return;
            cancel = AppDialog.Show(owner,
                UiLanguage.T("Отменить несохранённые изменения в дневнике тренировок?",
                    "Discard unsaved changes in the workout journal?"),
                UiLanguage.T("Дневник тренировок", "Workout Journal"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes;
        }

        partial void CloseDisabledWorkoutJournal()
        {
            if (_workoutEditor != null) _workoutEditor.CloseApproved();
        }
    }
}
