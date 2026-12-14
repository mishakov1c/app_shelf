// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Windows;
using AppShelf.Workouts;

namespace AppShelf
{
    public sealed partial class MainWindow
    {
        private Editor _workoutEditor;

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
                Editor editor = new Editor(storage, messages);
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
