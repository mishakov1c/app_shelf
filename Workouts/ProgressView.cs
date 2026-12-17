// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AppShelf.Workouts
{
    internal sealed class ProgressDetail
    {
        public string When { get; set; }
        public string Sets { get; set; }
        public string Reps { get; set; }
    }

    internal sealed partial class Editor
    {
        private WorkoutProgress progress;
        private ComboBox progressExercise;
        private bool updatingProgress;

        private void PrepareProgress()
        {
            progressExercise = Get<ComboBox>("ProgressExercise");
            AutomationProperties.SetName(progressExercise, UiLanguage.T("Выберите упражнение", "Choose exercise"));
            progressExercise.SelectionChanged += delegate
            {
                if (!updatingProgress && pane == Pane.Progress) DrawProgress();
            };
            CheckBox trend = Get<CheckBox>("WeightTrend");
            trend.Content = UiLanguage.T("Макс. вес", "Peak load");
            trend.Click += delegate { if (pane == Pane.Progress) DrawProgress(); };
            Get<TextBlock>("ProgressDateTitle").Text = UiLanguage.T("Дата", "Date");
            Get<TextBlock>("ProgressSetsTitle").Text = UiLanguage.T("Подходы и вес", "Sets and weight");
            Get<TextBlock>("ProgressTotalTitle").Text = UiLanguage.T("Повторы", "Reps");
        }

        private string ShortDay(DateTime d)
        {
            return d.ToString(UiLanguage.T("dd.MM.yyyy", "MM/dd/yyyy"), text.Culture);
        }

        private void ShowProgress()
        {
            // Always rebuild from saved records, not the current (possibly unsaved) form.
            var projection = ProjectExerciseIdentities();
            bool russian = text.Culture.TwoLetterISOLanguageName == "ru";
            progress = new WorkoutProgress(storage.Current, DateTime.Today, projection.Resolve,
                delegate(string id, string name) { return projection.Label(id, name, russian); });
            Get<TextBlock>("ProgressCount").Text = UiLanguage.T("Тренировок за 30 дней: ", "Workouts in 30 days: ")
                + progress.Count.ToString(CultureInfo.InvariantCulture);
            Get<TextBlock>("ProgressRange").Text = ShortDay(progress.Start) + " – " + ShortDay(progress.End);
            var previous = progressExercise.SelectedItem as ProgressExerciseChoice;
            int index = previous == null ? -1 : progress.ExerciseChoices.FindIndex(x =>
                String.Equals(x.Key, previous.Key, StringComparison.OrdinalIgnoreCase));
            updatingProgress = true;
            try
            {
                progressExercise.ItemsSource = progress.ExerciseChoices;
                progressExercise.SelectedIndex = progress.Names.Count == 0 ? -1 : Math.Max(index, 0);
                progressExercise.Visibility = progress.Names.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            finally { updatingProgress = false; }
            DrawProgress();
        }

        private string Kilograms(long gramUnits)
        {
            return (gramUnits / 1000m).ToString("0.###", text.Culture) + UiLanguage.T(" кг", " kg");
        }

        private void DrawProgress()
        {
            var choice = progressExercise.SelectedItem as ProgressExerciseChoice;
            progressExercise.ToolTip = choice == null ? null : choice.Title;
            List<ProgressDay> days = progress.SeriesByIdentity(choice == null ? "" : choice.Key);
            WeightRecord record = progress.RecordByIdentity(choice == null ? "" : choice.Key);
            bool weighted = days.Any(d => d.MaxGrams.HasValue);
            var trend = Get<CheckBox>("WeightTrend");
            trend.Visibility = weighted ? Visibility.Visible : Visibility.Collapsed;
            bool loadChart = weighted && trend.IsChecked == true;
            Get<TextBlock>("ChartHeading").Text = loadChart
                ? UiLanguage.T("Максимальный вес по дням, кг", "Peak load by training day, kg")
                : UiLanguage.T("Сумма повторов по дням тренировок", "Total reps by training day");
            var summary = Get<TextBlock>("WeightSummary");
            summary.Visibility = record == null ? Visibility.Collapsed : Visibility.Visible;
            summary.Text = record == null ? "" : UiLanguage.T("Рекорд за всё время: ", "All-time record: ") +
                Kilograms(record.Grams) + " (" + ShortDay(record.Day) + ")" +
                (weighted ? UiLanguage.T("  ·  Объём за 30 дней: ", "  ·  Volume in 30 days: ") +
                    Kilograms(days.Sum(d => d.VolumeGramReps)) : "");
            UniformGrid bars = Get<UniformGrid>("ProgressBars");
            ListBox details = Get<ListBox>("ProgressDetails");
            TextBlock empty = Get<TextBlock>("ProgressEmpty");
            bars.Children.Clear();
            details.ItemsSource = null;
            empty.Visibility = days.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Get<Grid>("ProgressContent").Visibility = days.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (days.Count == 0)
            {
                empty.Text = progress.Names.Count == 0
                    ? UiLanguage.T("Пока нет сохранённых тренировок.", "No saved workouts yet.")
                    : UiLanguage.T("За последние 30 дней это упражнение не выполнялось.", "No sets for this exercise in the last 30 days.");
                return;
            }

            // Date labels and exact totals stay readable even with 30 distinct days.
            // A horizontal scroll bar appears if the minimum column widths do not fit.
            var plotted = days.Where(day => !loadChart || day.MaxGrams.HasValue).ToList();
            long peak = plotted.Max(x => loadChart ? x.MaxGrams.Value : x.Reps);
            foreach (ProgressDay point in plotted) bars.Children.Add(ProgressBarFor(point, peak, loadChart));

            List<ProgressDetail> rows = new List<ProgressDetail>();
            foreach (ProgressDay dayPoint in days.AsEnumerable().Reverse())
                for (int i = 0; i < dayPoint.Sessions.Count; i++)
                {
                    ProgressSession session = dayPoint.Sessions[i];
                    string suffix = dayPoint.Sessions.Count > 1 ? "  ·  " + (i + 1) + "/" + dayPoint.Sessions.Count : "";
                    rows.Add(new ProgressDetail
                    {
                        When = ShortDay(dayPoint.Day) + suffix,
                        Sets = String.Join(Environment.NewLine, session.Rows.Select(row => SetSummary(row))) +
                            (session.MaxGrams.HasValue ? Environment.NewLine +
                                UiLanguage.T("Объём: ", "Volume: ") + Kilograms(session.VolumeGramReps) : ""),
                        Reps = session.Reps.ToString(CultureInfo.InvariantCulture)
                    });
                }
            details.ItemsSource = rows;
            details.ScrollIntoView(rows[0]);
            Get<ScrollViewer>("ChartScroll").ScrollToRightEnd();
        }

        private FrameworkElement ProgressBarFor(ProgressDay point, long peak, bool loadChart)
        {
            long value = loadChart ? point.MaxGrams.Value : point.Reps;
            string total = loadChart ? Rules.Kg(point.MaxGrams, text.Culture) : point.Reps.ToString(CultureInfo.InvariantCulture);
            string date = point.Day.ToString(UiLanguage.T("dd.MM", "MM/dd"), text.Culture);
            string description = ShortDay(point.Day) + UiLanguage.T(" · Повторы: ", " · Reps: ") + point.Reps +
                (point.MaxGrams.HasValue ? UiLanguage.T(" · Макс.: ", " · Peak: ") + Kilograms(point.MaxGrams.Value) +
                    UiLanguage.T(" · Объём: ", " · Volume: ") + Kilograms(point.VolumeGramReps) : "");
            StackPanel column = new StackPanel { MinWidth = 56, Margin = new Thickness(3, 0, 3, 0), ToolTip = description };
            AutomationProperties.SetName(column, description);
            column.Children.Add(new TextBlock { Text = total, FontWeight = FontWeights.SemiBold, FontSize = 14,
                Foreground = Color("#EAF3FF"), HorizontalAlignment = HorizontalAlignment.Center });
            Grid plot = new Grid { Height = 50, Margin = new Thickness(0, 3, 0, 2) };
            plot.Children.Add(new Border { Background = Color("#8DCBFF"), Width = 26, Height = Math.Max(2, 50.0 * value / peak),
                VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(4, 4, 0, 0) });
            column.Children.Add(plot);
            column.Children.Add(new TextBlock { Text = date, FontSize = 13, Foreground = Color("#C4D5E9"),
                HorizontalAlignment = HorizontalAlignment.Center });
            return column;
        }
    }
}
