// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AppShelf.Workouts
{
    internal sealed partial class Editor
    {
        // Local-only choices do not implicitly follow a new cloud binding.
        private const string LocalAliasSpace = "ed041de9-77af-45c2-9e2a-f97de265e28f";
        private ExerciseAliasStore localIdentities, scopedIdentities;
        private string viewedIdentityBinding, viewedIdentitySpace;
        // Production resolution is allowed only through the actual provider.
        // An independent synthetic factory is optional for the private WPF probe.
        private Func<WorkoutEndpoint> exerciseAliasEndpoint;

        private void PrepareExerciseCatalog()
        {
            On("ExerciseCatalogButton", UiLanguage.T("Справочник", "Exercises"), ShowExerciseCatalog);
            AutomationProperties.SetName(Get<Button>("ExerciseCatalogButton"),
                UiLanguage.T("Справочник упражнений", "Exercise catalog"));
        }

        private WorkoutEndpoint ExerciseEndpoint()
        {
            if (exerciseAliasEndpoint != null) return exerciseAliasEndpoint();
            // Injected workout tests or other hosts never accidentally pick up
            // the real alias provider by constructing the ordinary editor.
            if (selectedCloud != (Func<WorkoutEndpoint>)CloudProvider.Selected) return null;
            return CloudProvider.SelectedAliases();
        }

        private ExerciseAliasStore CurrentScopedIdentities()
        {
            var choice = vault == null ? null : vault.Choice;
            if (choice == null)
            { scopedIdentities = null; viewedIdentityBinding = viewedIdentitySpace = null; return null; }
            if (scopedIdentities == null || viewedIdentityBinding != choice.Key || viewedIdentitySpace != choice.Space)
            {
                var state = new ExerciseAliasStore(storage, choice.Space, choice.Key);
                scopedIdentities = state;
                viewedIdentityBinding = choice.Key; viewedIdentitySpace = choice.Space;
            }
            return scopedIdentities;
        }

        private ExerciseAliasStore LocalIdentities()
        {
            return localIdentities ?? (localIdentities = new ExerciseAliasStore(storage, LocalAliasSpace, "local"));
        }

        private static string AliasIssue()
        {
            return UiLanguage.T("Связи упражнений не обновились. Предыдущие записи сохранены; повторите обмен.",
                "Exercise links did not update. Existing workouts are unchanged; retry sync.");
        }

        private bool BeginExerciseAliasExchange(CloudJob job)
        {
            try
            {
                var endpoint = ExerciseEndpoint();
                if (endpoint == null || !endpoint.AliasArea || endpoint.Key != job.Target.Key || endpoint.Space != job.Target.Space)
                    return false;
                var state = CurrentScopedIdentities();
                if (state == null || !state.MatchesBinding(endpoint)) return false;
                int revision = state.Revision;
                Func<bool> allowed = delegate { return !job.Cancelled && vault.Active(endpoint.Key); };
                List<ExerciseAliasCacheFile> result = null;
                Exception problem = null;
                Work(job, delegate
                {
                    try { result = new ExerciseAliasTransfer(endpoint, allowed).Exchange(state); }
                    catch (Exception failure) { problem = failure; }
                }, delegate
                {
                    string warning = problem == null ? null : AliasIssue();
                    if (warning == null)
                    {
                        try
                        {
                            state.ApplyRemote(endpoint, revision, result, allowed); ReloadAfterSync();
                            if (state.Graph.HasConflicts) warning = UiLanguage.T(
                                "Есть спорные связи упражнений. Откройте справочник.",
                                "Exercise links need a decision. Open the exercise catalog.");
                        }
                        catch (Exception) { warning = AliasIssue(); }
                    }
                    FinishCloud(job, warning);
                });
                return true;
            }
            catch (Exception)
            {
                FinishCloud(job, AliasIssue());
                return true;
            }
        }

        private sealed class IdentityOption
        {
            internal readonly string Id, Label;
            internal IdentityOption(string id, string text) { Id = id; Label = text; }
            public override string ToString() { return Label; }
        }

        private string StandardLabel(string id)
        { return StandardExercise.Label(id, text.Culture.TwoLetterISOLanguageName == "ru"); }

        private List<IdentityOption> LegacyExerciseOptions()
        {
            var last = new Dictionary<string, Workout>(StringComparer.OrdinalIgnoreCase);
            foreach (Workout workout in storage.Current.History())
                foreach (Entry item in workout.Entries)
                    if (!last.ContainsKey(item.ExerciseId)) last.Add(item.ExerciseId, workout);
            var result = new List<IdentityOption>();
            foreach (Exercise item in storage.Current.Exercises.OrderBy(x => x.Name, StringComparer.Create(text.Culture,true))
                .ThenBy(x => x.Id, StringComparer.OrdinalIgnoreCase))
            {
                if (StandardExercise.IsStandard(item.Id.ToLowerInvariant())) continue;
                Workout seen;
                string date = last.TryGetValue(item.Id, out seen) ? " · " + ShortDay(Rules.Day(seen.LocalDate)) : "";
                result.Add(new IdentityOption(item.Id, item.Name + date + " · " + item.Id.Substring(item.Id.Length - 6)));
            }
            return result;
        }

        private ExerciseAliasProjection ProjectExerciseIdentities()
        {
            AliasGraph local = null, bound = null;
            // A damaged or newer alias file does not prevent looking at the
            // underlying journal. The catalog can report the separate error.
            try { local = LocalIdentities().Graph; } catch (Exception) { }
            try
            {
                ExerciseAliasStore scoped = CurrentScopedIdentities();
                if (scoped != null) bound = scoped.Graph;
            }
            catch (Exception) { }
            return new ExerciseAliasProjection(storage.Current, local, bound);
        }

        private void ShowExerciseCatalog()
        {
            if (DraftOpen)
            {
                Hint(UiLanguage.T("Сохраните или отмените черновик перед изменением справочника.",
                    "Save or cancel the draft before changing exercise identities."), true);
                return;
            }
            var list = LegacyExerciseOptions();
            var choices = StandardExercise.StandardIds.Select(id => new IdentityOption(id, StandardLabel(id) +
                UiLanguage.T(" · стандартное", " · standard"))).Concat(list).ToList();
            var pop = new Window { Owner = Window, Title = UiLanguage.T("Справочник упражнений", "Exercise catalog"),
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
                Width = Math.Min(580, SystemParameters.WorkArea.Width), Height = Math.Min(450, SystemParameters.WorkArea.Height),
                MinWidth = Math.Min(340, SystemParameters.WorkArea.Width), MinHeight = Math.Min(265, SystemParameters.WorkArea.Height),
                Background = Color("#172333"), Foreground = Color("#EAF3FF") };
            FluentUi.PrepareWindow(pop);
            var panel = new StackPanel { Margin = new Thickness(17) };
            pop.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
            Action<string> title = s => panel.Children.Add(new TextBlock { Text = s, Foreground = Color("#EAF3FF"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 5) });
            title(UiLanguage.T("Свяжите две записи только если это одно упражнение. Тренировки, подходы и веса не меняются.",
                "Link two entries only if they represent the same exercise. Workouts, sets and weights stay unchanged."));
            var scope = new ComboBox { Tag = "ExerciseAliasScope", MinHeight = 30 };
            var before = new ComboBox { Tag = "ExerciseAliasSource", MinHeight = 31, ItemsSource = list };
            var after = new ComboBox { Tag = "ExerciseAliasTarget", MinHeight = 31, ItemsSource = choices };
            foreach (ComboBox pick in new[] { scope, before, after }) pick.MaxDropDownHeight = 240;
            var local = new ComboBoxItem { Content = UiLanguage.T("Только на этом ПК", "Only on this PC") };
            var cloud = new ComboBoxItem { Content = UiLanguage.T("В выбранном облаке дневника", "Selected diary cloud") };
            scope.Items.Add(local);
            bool available = false;
            try
            {
                var endpoint = Connected ? ExerciseEndpoint() : null;
                available = endpoint != null && endpoint.AliasArea && vault.Active(endpoint.Key) && endpoint.Current();
            }
            catch (Exception) { /* Local editing remains available without a cloud. */ }
            if (available) scope.Items.Add(cloud);
            scope.SelectedItem = available ? cloud : local;
            title(UiLanguage.T("Где сохранить связь", "Where to keep the link")); panel.Children.Add(scope);
            title(UiLanguage.T("Исходная запись", "Original exercise")); panel.Children.Add(before);
            title(UiLanguage.T("С каким упражнением объединить", "Link to exercise")); panel.Children.Add(after);
            var current = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 0),
                Foreground = Color("#CADBF0") };
            panel.Children.Add(current);
            var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var link = new Button { Content = UiLanguage.T("Связать", "Link"), Tag = "ExerciseAliasLink", Padding = new Thickness(10,5,10,5) };
            var split = new Button { Content = UiLanguage.T("Разъединить", "Unlink"), Tag = "ExerciseAliasUnlink",
                Margin = new Thickness(6,0,0,0), Padding = new Thickness(10,5,10,5) };
            var close = new Button { Content = UiLanguage.T("Закрыть", "Close"), IsCancel = true,
                Margin = new Thickness(6,0,0,0), Padding = new Thickness(10,5,10,5) };
            row.Children.Add(link); row.Children.Add(split); row.Children.Add(close); panel.Children.Add(row);
            AutomationProperties.SetName(scope, UiLanguage.T("Где сохранить связь", "Where to keep the link"));
            AutomationProperties.SetName(before, UiLanguage.T("Исходная запись", "Original exercise"));
            AutomationProperties.SetName(after, UiLanguage.T("Целевое упражнение", "Target exercise"));
            Func<ExerciseAliasStore> chosenStore = delegate
            {
                if (scope.SelectedItem != cloud) return LocalIdentities();
                WorkoutEndpoint target = Connected ? ExerciseEndpoint() : null;
                var state = CurrentScopedIdentities();
                if (state == null || target == null || !state.MatchesBinding(target) || !vault.Active(target.Key) || !target.Current())
                    throw new OperationCanceledException();
                return state;
            };
            Action refresh = delegate
            {
                IdentityOption from = before.SelectedItem as IdentityOption, to = after.SelectedItem as IdentityOption;
                link.IsEnabled = from != null && to != null && !String.Equals(from.Id,to.Id,StringComparison.OrdinalIgnoreCase);
                split.IsEnabled = false;
                if (from == null) { current.Text = UiLanguage.T("Выберите исходную запись.", "Choose the original exercise."); return; }
                try
                {
                    var state = chosenStore();
                    split.IsEnabled = state.Graph.HeadIds(from.Id.ToLowerInvariant()).Length != 0 &&
                        !state.Graph.HasConsistentTarget(from.Id.ToLowerInvariant(), null);
                    var known = new HashSet<string>(storage.Current.Exercises.Select(x => x.Id), StringComparer.OrdinalIgnoreCase);
                    Resolution result;
                    string id = state.Graph.Effective(from.Id, known, out result);
                    IdentityOption option = choices.FirstOrDefault(x => String.Equals(x.Id,id,StringComparison.OrdinalIgnoreCase));
                    current.Text = result == Resolution.Linked ? UiLanguage.T("Сейчас связано с: ", "Currently linked to: ") + (option == null ? id : option.Label) :
                        result == Resolution.Separate ? UiLanguage.T("Сейчас это отдельное упражнение.", "Currently kept as a separate exercise.") :
                        UiLanguage.T("Есть конфликт или недоступная цель. Выберите связь или оставьте упражнение отдельным.",
                            "This link conflicts or points to an unavailable exercise. Choose a link or keep the exercise separate.");
                }
                catch (Exception) { link.IsEnabled = false; current.Text = AliasIssue(); }
            };
            bool changed = false;
            Action<bool> save = delegate(bool remove)
            {
                var from = before.SelectedItem as IdentityOption;
                var to = after.SelectedItem as IdentityOption;
                if (from == null || (!remove && to == null)) return;
                string decision = remove ? UiLanguage.T("Разъединить ", "Unlink ") + from.Label + "?"
                    : UiLanguage.T("Связать ", "Link ") + from.Label + UiLanguage.T(" с ", " to ") + to.Label + "?";
                if (AppDialog.Show(pop, decision, text.Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                try
                {
                    PauseForDraft(); // A slow older alias response must not overwrite this explicit choice.
                    changed |= chosenStore().RecordConfirmedChoice(from.Id, remove ? null : to.Id);
                    refresh();
                }
                catch (Exception)
                {
                    current.Text = UiLanguage.T("Не удалось сохранить связь. Тренировки не изменились. Проверьте резервную копию, доступ и выбранную цель.",
                        "Could not save the link. Workouts are unchanged. Check the recovery copy, access and selected target.");
                }
            };
            before.SelectionChanged += delegate { refresh(); };
            after.SelectionChanged += delegate { refresh(); };
            scope.SelectionChanged += delegate { refresh(); };
            link.Click += delegate { save(false); };
            split.Click += delegate { save(true); };
            close.Click += delegate { pop.Close(); };
            refresh();
            pop.ShowDialog();
            if (changed && Connected) StartCloud(false);
            else ResumeCloud();
        }
    }
}
