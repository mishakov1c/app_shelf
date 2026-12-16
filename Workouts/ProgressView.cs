// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Line = System.Windows.Shapes.Line;
using Polyline = System.Windows.Shapes.Polyline;
using System.Windows.Threading;

namespace AppShelf.Workouts
{
    internal sealed partial class Editor
    {
        private WorkoutStatistics statistics;
        private Journal statsSnapshot;
        private StatsPreferences statsPreferences;
        private string statsPreferencePath, selectedPointId;
        private StatsMetric statsMetric;
        private DateTime? statsMonth, statsDay;
        private bool statsExercises, statsRebuilding;
        private int statsPage;
        private ComboBox progressExercise;
        private ScrollViewer statsScroll, chartScroll;
        private StackPanel statsHeader, statsBody, statsControls;
        private TextBlock statsCount, statsEmpty;
        private Canvas progressBars;
        private ListBox statsDetails;
        private readonly List<Button> statsPoints = new List<Button>();
        private readonly List<Button> statsDays = new List<Button>();
        private readonly Dictionary<StatsPeriod,Button> statsPeriods = new Dictionary<StatsPeriod,Button>();
        private Palette statsColors;
        private Brush journalBackground, journalForeground;
        private Style statsFocusStyle;
        private DispatcherTimer statsClockTimer;
        // Tests inject a fixed clock/theme through the window; production follows Windows.
        private Func<DateTime> statsClock = delegate { return DateTime.Today; };
        private bool? statsLightOverride = null;
        private const int ChartPageSize = 48;

        private sealed class Palette
        {
            internal readonly Brush Surface, Raised, Text, Muted, Accent, OnAccent, Edge, Mark, Error;
            internal Palette(bool light)
            {
                if (SystemParameters.HighContrast)
                {
                    Surface = SystemColors.WindowBrush; Raised = SystemColors.WindowBrush;
                    Text = SystemColors.WindowTextBrush; Muted = Text; Accent = SystemColors.HighlightBrush;
                    OnAccent = SystemColors.HighlightTextBrush; Edge = Text; Mark = Text; Error = Text;
                    return;
                }
                Surface = Make(light ? "#EBF0F7" : "#171F2C");
                Raised = Make(light ? "#FFFFFF" : "#202B3D");
                Text = Make(light ? "#17243C" : "#F1F5FE");
                Muted = Make(light ? "#425775" : "#B5C6DB");
                Accent = Make(light ? "#205AB4" : "#95C0FF");
                OnAccent = Make(light ? "#FFFFFF" : "#162942");
                Edge = Make(light ? "#71849D" : "#526984");
                Mark = Make(light ? "#D6E6FC" : "#344C6F");
                Error = Make(light ? "#80281C" : "#FFBBAC");
            }
            private static Brush Make(string value)
            {
                Brush brush = (Brush)new BrushConverter().ConvertFromString(value);
                brush.Freeze();
                return brush;
            }
        }

        private bool StatsLight()
        {
            if (statsLightOverride.HasValue) return statsLightOverride.Value;
            try
            {
                object value = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 0);
                return value is int && (int)value == 1;
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.Security.SecurityException) { return false; }
            catch (IOException) { return false; }
        }

        private T StatsName<T>(string name, T element) where T : FrameworkElement
        {
            // This view is code-native; names make the real WPF entry and its controls testable.
            object old = Window.FindName(name);
            if (old != null) Window.UnregisterName(name);
            Window.RegisterName(name, element);
            element.Name = name;
            return element;
        }

        private void PrepareProgress()
        {
            journalBackground = Window.Background;
            journalForeground = Window.Foreground;
            statsPreferencePath = Path.Combine(ConfigStore.LocalDataDirectory, "Workouts", "statistics-view.json");
            var root = Get<Grid>("ProgressPane");
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            statsHeader = new StackPanel();
            root.Children.Add(statsHeader);
            statsScroll = StatsName("StatisticsScroll", new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
            FluentUi.StyleSettingsScroll(statsScroll);
            statsBody = new StackPanel { Margin = new Thickness(0, 0, 5, 0) };
            statsScroll.Content = statsBody;
            Grid.SetRow(statsScroll, 1);
            root.Children.Add(statsScroll);
            statsClockTimer = new DispatcherTimer(DispatcherPriority.Background, Window.Dispatcher) { Interval = TimeSpan.FromMinutes(1) };
            statsClockTimer.Tick += delegate { RefreshStatisticsDate(); };
            Window.Activated += delegate { RefreshStatisticsDate(); };
            Window.Closed += delegate { statsClockTimer.Stop(); };
        }

        private void LeaveProgress()
        {
            statsClockTimer.Stop();
            Window.Background = journalBackground;
            Window.Foreground = journalForeground;
        }

        private void RefreshStatisticsDate()
        {
            if (pane == Pane.Progress && statistics != null && statistics.Today != statsClock().Date)
                ShowProgress();
        }

        private void ShowProgress()
        {
            if (statsPreferences == null) statsPreferences = StatsPreferences.Read(statsPreferencePath);
            DateTime today = statsClock().Date;
            if (statistics == null || !Object.ReferenceEquals(statsSnapshot, storage.Current) || statistics.Today != today)
            {
                statsSnapshot = storage.Current;
                statistics = new WorkoutStatistics(statsSnapshot, today);
            }
            if (!statsDay.HasValue)
            {
                statsDay = today;
                statsMonth = new DateTime(today.Year, today.Month, 1);
            }
            statsColors = new Palette(StatsLight());
            statsFocusStyle = MakeStatsFocus();
            statsClockTimer.Start();
            Window.Background = statsColors.Surface;
            Window.Foreground = statsColors.Text;
            PaintStatisticNavigation();
            RenderStatistics();
        }

        private void PaintStatisticNavigation()
        {
            StatTone(Get<Button>("DiaryEntryTab"), false);
            StatTone(Get<Button>("ProgressTab"), true);
            StatTone(Get<Button>("CloudTab"), false);
            Get<Border>("WorkoutNavigation").Background = statsColors.Surface;
            Get<Border>("WorkoutNavigation").BorderBrush = statsColors.Edge;
            Get<TextBlock>("WorkoutBrandText").Foreground = statsColors.Muted;
        }

        private void RenderStatistics()
        {
            statsHeader.Children.Clear();
            statsBody.Children.Clear();
            statsPeriods.Clear();
            statsHeader.Children.Add(StatsLabel(UiLanguage.T("Дневник тренировок", "Workout journal"), 24, false, true));
            var sections = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
            sections.Children.Add(StatsName("StatsHistoryButton", StatButton(UiLanguage.T("История", "History"), !statsExercises,
                delegate { if (statsExercises) { statsExercises = false; RenderStatistics(); Get<Button>("StatsHistoryButton").Focus(); } })));
            sections.Children.Add(StatsName("StatsExercisesButton", StatButton(UiLanguage.T("Упражнения", "Exercises"), statsExercises,
                delegate { if (!statsExercises) { statsExercises = true; RenderStatistics(); Get<Button>("StatsExercisesButton").Focus(); } })));
            statsHeader.Children.Add(sections);
            var filters = new WrapPanel { Margin = new Thickness(0, 3, 0, 9) };
            foreach (StatsPeriod period in new [] { StatsPeriod.Week, StatsPeriod.Month, StatsPeriod.Year, StatsPeriod.All })
            {
                StatsPeriod pivot = period;
                Button button = StatsName("StatsPeriod" + period, StatButton(PeriodTitle(period), statsPreferences.Period == period,
                    delegate {
                        if (statsPreferences.Period == pivot) return;
                        statsPreferences.PeriodName = pivot.ToString();
                        statsPreferences.Write(statsPreferencePath);
                        selectedPointId = null;
                        RenderStatistics();
                        Get<Button>("StatsPeriod" + pivot).Focus();
                    }));
                statsPeriods.Add(period, button);
                filters.Children.Add(button);
            }
            statsHeader.Children.Add(filters);
            statsCount = StatsName("ProgressCount", StatsLabel(statistics.Count(statsPreferences.Period).ToString(text.Culture), 23, false, true));
            statsEmpty = StatsName("ProgressEmpty", StatsLabel("", 14, true));
            if (statsExercises) BuildExerciseStatistics(); else BuildHistoryStatistics();
            statsScroll.ScrollToTop();
        }

        // The cloud conflict UI also uses the existing localized short-date format.
        private string ShortDay(DateTime date)
        {
            return date.ToString(UiLanguage.T("dd.MM.yyyy", "MM/dd/yyyy"), text.Culture);
        }

        private string PeriodTitle(StatsPeriod period)
        {
            switch (period)
            {
                case StatsPeriod.Week: return UiLanguage.T("Неделя", "Week");
                case StatsPeriod.Month: return UiLanguage.T("Месяц", "Month");
                case StatsPeriod.Year: return UiLanguage.T("Год", "Year");
                default: return UiLanguage.T("Всё", "All");
            }
        }

        private TextBlock StatsLabel(string value, double size = 14, bool muted = false, bool bold = false)
        {
            return new TextBlock { Text = value, FontSize = size, Foreground = muted ? statsColors.Muted : statsColors.Text,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap };
        }

        private Border StatCard(UIElement content, int padding = 12)
        {
            return new Border { Child = content, Padding = new Thickness(padding), Margin = new Thickness(0,0,0,8),
                Background = statsColors.Raised, BorderBrush = statsColors.Edge, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8) };
        }

        private void StatTone(Button button, bool selected)
        {
            button.Background = selected ? statsColors.Accent : statsColors.Raised;
            button.Foreground = selected ? statsColors.OnAccent : statsColors.Text;
            button.BorderBrush = selected ? statsColors.Accent : statsColors.Edge;
            button.FontWeight = selected ? FontWeights.Bold : FontWeights.SemiBold;
            AutomationProperties.SetItemStatus(button, selected ? UiLanguage.T("Выбрано", "Selected") : "");
        }

        private Style MakeStatsFocus()
        {
            var focus = new Style(typeof(Control));
            var template = new ControlTemplate(typeof(Control));
            var ring = new FrameworkElementFactory(typeof(Border));
            ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
            ring.SetValue(Border.BorderBrushProperty, statsColors.Edge);
            ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            ring.SetValue(FrameworkElement.MarginProperty, new Thickness(-2));
            template.VisualTree = ring;
            focus.Setters.Add(new Setter(Control.TemplateProperty, template));
            return focus;
        }

        private Button StatButton(string caption, bool selected, Action action)
        {
            Button button = new Button { Content = caption, MinWidth = 60, MinHeight = 34,
                Margin = new Thickness(0, 0, 6, 3), Padding = new Thickness(9,3,9,3), FocusVisualStyle = statsFocusStyle };
            button.Click += delegate { action(); };
            StatTone(button, selected);
            return button;
        }

        private void MetricCard(Panel row, TextBlock value, string caption)
        {
            StackPanel contents = new StackPanel();
            contents.Children.Add(value);
            contents.Children.Add(StatsLabel(caption, 13, true));
            var card = StatCard(contents, 9);
            card.Margin = new Thickness(0,0,7,8);
            row.Children.Add(card);
        }

        private void BuildHistoryStatistics()
        {
            UniformGrid summaries = new UniformGrid { Columns = 3 };
            MetricCard(summaries, statsCount, UiLanguage.T("Тренировок за период", "Workouts in period"));
            MetricCard(summaries, StatsName("StatisticsCurrentStreak",
                StatsLabel(statistics.CurrentStreak.ToString(text.Culture), 23, false, true)), UiLanguage.T("Текущая серия, дни", "Current streak, days"));
            MetricCard(summaries, StatsName("StatisticsLongestStreak",
                StatsLabel(statistics.LongestStreak.ToString(text.Culture), 23, false, true)), UiLanguage.T("Лучшая серия, дни", "Longest streak, days"));
            statsBody.Children.Add(summaries);
            StackPanel calendar = new StackPanel();
            WrapPanel top = new WrapPanel { Margin = new Thickness(0,0,0,6) };
            Button back = StatsName("StatsCalendarPrevious", StatButton("‹", false, delegate { MoveStatisticsCalendar(-1); }));
            AutomationProperties.SetName(back, UiLanguage.T("Предыдущий месяц", "Previous month"));
            top.Children.Add(back);
            TextBlock month = StatsName("StatsCalendarMonth", StatsLabel("", 17, false, true));
            month.Margin = new Thickness(5,4,14,0); month.MinWidth = 136;
            top.Children.Add(month);
            Button next = StatsName("StatsCalendarNext", StatButton("›", false, delegate { MoveStatisticsCalendar(1); }));
            AutomationProperties.SetName(next, UiLanguage.T("Следующий месяц", "Next month"));
            top.Children.Add(next);
            calendar.Children.Add(top);
            UniformGrid weekdays = new UniformGrid { Columns = 7 };
            for (int i = 0; i < 7; i++)
            {
                var day = StatsLabel(text.Culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((i + 1) % 7)), 13, true);
                day.HorizontalAlignment = HorizontalAlignment.Center;
                weekdays.Children.Add(day);
            }
            calendar.Children.Add(weekdays);
            calendar.Children.Add(StatsName("StatsCalendarDays", new UniformGrid { Columns = 7 }));
            statsBody.Children.Add(StatCard(calendar));
            statsBody.Children.Add(StatCard(StatsName("StatsDayDetails", new StackPanel())));
            DrawStatisticsCalendar();
        }

        private void MoveStatisticsCalendar(int step)
        {
            DateTime month = statsMonth.Value;
            if ((step < 0 && month.Year == 1 && month.Month == 1) ||
                (step > 0 && month >= new DateTime(statistics.Today.Year, statistics.Today.Month, 1))) return;
            statsMonth = month.AddMonths(step);
            DateTime limit = statsMonth.Value.AddDays(DateTime.DaysInMonth(statsMonth.Value.Year, statsMonth.Value.Month) - 1);
            statsDay = limit <= statistics.Today ? limit : statistics.Today;
            DrawStatisticsCalendar();
        }

        private void DrawStatisticsCalendar()
        {
            DateTime month = statsMonth.Value;
            Get<TextBlock>("StatsCalendarMonth").Text = month.ToString("MMMM yyyy", text.Culture);
            Get<Button>("StatsCalendarPrevious").IsEnabled = month.Year > 1 || month.Month > 1;
            Get<Button>("StatsCalendarNext").IsEnabled = month < new DateTime(statistics.Today.Year, statistics.Today.Month, 1);
            var grid = Get<UniformGrid>("StatsCalendarDays"); grid.Children.Clear(); statsDays.Clear();
            int before = ((int)month.DayOfWeek + 6) % 7;
            for (int i = 0; i < before; i++) grid.Children.Add(new Border());
            for (int i = 1; i <= DateTime.DaysInMonth(month.Year, month.Month); i++)
            {
                DateTime date = month.AddDays(i - 1);
                int number = statistics.On(date).Count;
                Button button = StatButton(number == 0 ? i.ToString(text.Culture) :
                    i.ToString(text.Culture) + "  ◆", date == statsDay, delegate { statsDay = date; HighlightStatsDay(); });
                button.MinWidth = 0; button.Margin = new Thickness(2); button.Tag = date;
                button.Padding = new Thickness(2);
                button.IsEnabled = date <= statistics.Today;
                string label = LongDay(date) + " · " + (number == 0
                    ? UiLanguage.T("Нет тренировок", "No workouts") :
                    UiLanguage.T("Тренировок: ", "Workouts: ") + number.ToString(text.Culture));
                if (date == statistics.Today) label += UiLanguage.T(" · Сегодня", " · Today");
                AutomationProperties.SetName(button, label); button.ToolTip = label;
                statsDays.Add(button); grid.Children.Add(button);
            }
            HighlightStatsDay();
        }

        private void HighlightStatsDay()
        {
            foreach (Button button in statsDays)
            {
                DateTime date = (DateTime)button.Tag;
                bool chosen = date == statsDay;
                StatTone(button, chosen);
                if (!chosen && statistics.On(date).Count != 0) button.Background = statsColors.Mark;
            }
            StackPanel detail = Get<StackPanel>("StatsDayDetails");
            detail.Children.Clear();
            detail.Children.Add(StatsLabel(LongDay(statsDay.Value), 17, false, true));
            IList<Workout> workouts = statistics.On(statsDay.Value);
            if (workouts.Count == 0)
            {
                statsEmpty.Text = statistics.TrainingDays == 0 ? UiLanguage.T("Пока нет сохранённых тренировок.", "No saved workouts yet.") :
                    UiLanguage.T("В этот день нет тренировок.", "No workouts on this day.");
                detail.Children.Add(statsEmpty);
            }
            for (int i = 0; i < workouts.Count; i++)
                detail.Children.Add(WorkoutStatisticDetail(workouts[i], workouts.Count > 1 ? i + 1 : 0));
        }

        private StackPanel WorkoutStatisticDetail(Workout workout, int index)
        {
            StackPanel panel = new StackPanel { Margin = new Thickness(0,5,0,4) };
            string header = UiLanguage.T("Тренировка", "Workout") + (index == 0 ? "" : " " + index.ToString(text.Culture));
            if (workout.RestSeconds.HasValue) header += UiLanguage.T(" · Отдых: ", " · Rest: ") + Rules.FormatRest(workout.RestSeconds);
            panel.Children.Add(StatsLabel(header, 14, false, true));
            string kg = UiLanguage.T(" кг", " kg");
            foreach (Entry entry in workout.Entries)
            {
                var title = StatsLabel(entry.NameAtTime + " · " + entry.Sets.Count.ToString(text.Culture)
                    + StatSets(entry.Sets.Count) + " / " + entry.Sets.Sum(s => (long)s.Reps).ToString(text.Culture)
                    + StatReps(entry.Sets.Sum(s => (long)s.Reps)), 14, true, true);
                title.Margin = new Thickness(0,4,0,0);
                panel.Children.Add(title);
                var sets = StatsLabel(String.Join("   ·   ", entry.Sets.Select((set,indexInRow) =>
                    (indexInRow + 1).ToString(text.Culture) + ") " + set.Reps.ToString(text.Culture) +
                     (set.WeightGrams.HasValue ? " × " + Rules.Kg(set.WeightGrams, text.Culture) + kg : ""))), 13, true);
                panel.Children.Add(sets);
            }
            return panel;
        }

        private string StatsExercise()
        {
            var saved = statistics.Names.FirstOrDefault(s => String.Equals(s, statsPreferences.Exercise, StringComparison.OrdinalIgnoreCase));
            return saved ?? statistics.Names.FirstOrDefault();
        }

        private void BuildExerciseStatistics()
        {
            string name = StatsExercise();
            progressExercise = StatsName("ProgressExercise", new ComboBox {
                Margin = new Thickness(0,0,0,8), MinHeight = 35, IsTextSearchEnabled = true,
                ItemsSource = statistics.Names, SelectedItem = name, Background = statsColors.Raised, Foreground = statsColors.Text,
                Visibility = name == null ? Visibility.Collapsed : Visibility.Visible });
            if (SystemParameters.HighContrast)
            {
                progressExercise.Style = new Style(typeof(ComboBox));
                progressExercise.ItemContainerStyle = new Style(typeof(ComboBoxItem));
            }
            else FluentUi.StyleComboBox(progressExercise, StatsLight());
            AutomationProperties.SetName(progressExercise, UiLanguage.T("Выберите упражнение", "Choose exercise"));
            progressExercise.SelectionChanged += delegate {
                if (statsRebuilding || progressExercise.SelectedItem == null) return;
                statsPreferences.Exercise = (string)progressExercise.SelectedItem;
                statsPreferences.Write(statsPreferencePath);
                selectedPointId = null; DrawExerciseStatistics(true);
            };
            statsBody.Children.Add(progressExercise);
            statsControls = new StackPanel(); statsBody.Children.Add(statsControls);
            DrawExerciseStatistics(false);
        }

        private string MetricTitle(StatsMetric metric, bool longTitle)
        {
            if (metric == StatsMetric.Weight) return longTitle ? UiLanguage.T("Максимальный записанный вес за тренировку", "Heaviest recorded weight per workout") : UiLanguage.T("Вес", "Weight");
            if (metric == StatsMetric.SetReps) return longTitle ? UiLanguage.T("Максимум повторов за подход", "Most reps in one set") : UiLanguage.T("Макс. подход", "Best set");
            return longTitle ? UiLanguage.T("Сумма повторов за тренировку", "Total reps per workout") : UiLanguage.T("Сумма повторов", "Total reps");
        }

        private void DrawExerciseStatistics(bool fromChoice)
        {
            statsRebuilding = true;
            try
            {
                statsControls.Children.Clear();
                statsPoints.Clear();
                statsEmpty = StatsName("ProgressEmpty", StatsLabel("", 14, true));
                string name = progressExercise.SelectedItem as string;
                if (name == null)
                {
                    statsEmpty.Text = UiLanguage.T("Пока нет сохранённых тренировок.", "No saved workouts yet.");
                    statsControls.Children.Add(statsEmpty); return;
                }
                bool hasWeight = statistics.Record(name, StatsMetric.Weight) != null;
                if (!hasWeight && statsMetric == StatsMetric.Weight) statsMetric = StatsMetric.SessionReps;
                var chart = new StackPanel();
                chart.Children.Add(StatsLabel(MetricTitle(statsMetric, true), 16, false, true));
                var metrics = new WrapPanel { Margin = new Thickness(0,5,0,2) };
                foreach (StatsMetric value in new[] { StatsMetric.SessionReps, StatsMetric.SetReps, StatsMetric.Weight })
                {
                    StatsMetric chosen = value;
                    Button button = StatsName("StatsMetric" + chosen, StatButton(MetricTitle(chosen, false), statsMetric == chosen,
                        delegate { statsMetric = chosen; DrawExerciseStatistics(false); Get<Button>("StatsMetric" + chosen).Focus(); }));
                    button.IsEnabled = chosen != StatsMetric.Weight || hasWeight;
                    if (!button.IsEnabled) button.ToolTip = UiLanguage.T("Вес в истории не записан", "No recorded weights for this exercise");
                    metrics.Children.Add(button);
                }
                chart.Children.Add(metrics);
                StatsSeries full = statistics.Exercise(name, statsPreferences.Period);
                var visible = full.Points.Where(p => p.Value(statsMetric).HasValue).ToList();
                int preferred = visible.FindIndex(p => p.Workout.Id == selectedPointId);
                if (preferred < 0) preferred = visible.Count - 1;
                int pages = (visible.Count + ChartPageSize - 1) / ChartPageSize;
                statsPage = preferred < 0 ? 0 : preferred / ChartPageSize;
                if (pages > 1)
                {
                    var paginate = new WrapPanel();
                    Button earlier = StatButton(UiLanguage.T("‹ Старые", "‹ Older"), false, delegate { ChangeChartPage(visible, -1); });
                    Button later = StatButton(UiLanguage.T("Новые ›", "Newer ›"), false, delegate { ChangeChartPage(visible, 1); });
                    earlier.IsEnabled = statsPage > 0; later.IsEnabled = statsPage < pages - 1;
                    paginate.Children.Add(earlier);
                    var progress = StatsLabel((statsPage + 1).ToString(text.Culture) + " / " + pages.ToString(text.Culture), 13, true);
                    progress.Margin = new Thickness(0,6,6,0); paginate.Children.Add(progress);
                    paginate.Children.Add(later); chart.Children.Add(paginate);
                }
                chartScroll = StatsName("ChartScroll", new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
                FluentUi.StyleSettingsScroll(chartScroll);
                progressBars = StatsName("ProgressBars", new Canvas { Height = 146, ClipToBounds = false, HorizontalAlignment = HorizontalAlignment.Left });
                chartScroll.Content = progressBars;
                chart.Children.Add(chartScroll);
                if (visible.Count == 0)
                {
                    chartScroll.Visibility = Visibility.Collapsed;
                    statsEmpty.Text = full.Points.Count == 0 ? UiLanguage.T("За выбранный период нет подходов.", "No sets in the selected period.") :
                        UiLanguage.T("За выбранный период вес не записан.", "No recorded weight in the selected period.");
                    chart.Children.Add(statsEmpty);
                }
                else RenderChart(visible.Skip(statsPage * ChartPageSize).Take(ChartPageSize).ToList());
                statsControls.Children.Add(StatCard(chart));
                statsControls.Children.Add(StatsName("StatisticsPeriodTotals", StatsLabel(
                    UiLanguage.T("За период: ", "In this period: ") + full.Sets.ToString(text.Culture) + StatSets(full.Sets) + " · "
                    + full.Reps.ToString(text.Culture) + StatReps(full.Reps), 15, false, true)));
                statsDetails = StatsName("ProgressDetails", new ListBox { Background = statsColors.Raised, Foreground = statsColors.Text,
                    BorderThickness = new Thickness(0), IsTabStop = false });
                ScrollViewer.SetHorizontalScrollBarVisibility(statsDetails, ScrollBarVisibility.Disabled);
                statsControls.Children.Add(StatCard(statsDetails));
                if (preferred >= 0) SelectStatsPoint(visible[preferred], false);
                else statsDetails.Visibility = Visibility.Collapsed;
                statsControls.Children.Add(StatsLabel(UiLanguage.T("Личные рекорды за всё время", "All-time personal records"), 18, false, true));
                AddRecord(name, StatsMetric.SetReps, UiLanguage.T("За подход", "One set"));
                AddRecord(name, StatsMetric.SessionReps, UiLanguage.T("За тренировку", "One workout"));
                if (hasWeight) AddRecord(name, StatsMetric.Weight, UiLanguage.T("Максимальный вес", "Maximum weight"));
                if (!fromChoice && preferred >= 0)
                {
                    ScrollViewer drawn = chartScroll;
                    drawn.Dispatcher.BeginInvoke(new Action(delegate {
                        if (chartScroll != drawn || statsPoints.Count == 0) return;
                        int withinPage = preferred % ChartPageSize;
                        drawn.ScrollToHorizontalOffset(Math.Max(0, withinPage * 71 - 180));
                    }), DispatcherPriority.Loaded);
                }
            }
            finally { statsRebuilding = false; }
        }

        private void ChangeChartPage(List<StatsPoint> points, int shift)
        {
            int target = (statsPage + shift) * ChartPageSize;
            if (target < 0 || target >= points.Count) return;
            selectedPointId = points[target].Workout.Id;
            DrawExerciseStatistics(false);
            if (statsPoints.Count != 0) statsPoints[0].Focus();
        }

        private static string StatSets(long n) { return UiLanguage.T(" подх.", n == 1 ? " set" : " sets"); }
        private static string StatReps(long n) { return UiLanguage.T(" повт.", n == 1 ? " rep" : " reps"); }

        private string PointValue(long value, StatsMetric metric)
        {
            return metric == StatsMetric.Weight ? Rules.Kg((int)value, text.Culture) + UiLanguage.T(" кг", " kg") : value.ToString(text.Culture);
        }

        private void RenderChart(List<StatsPoint> points)
        {
            const double minimumPointWidth = 71, baseline = 113, height = 86;
            double left = statsMetric == StatsMetric.Weight ? 68 : 44;
            double minimum = left + points.Count * minimumPointWidth + 14;
            Canvas surface = progressBars;
            ScrollViewer viewport = chartScroll;
            List<Line> guides = new List<Line>();
            List<Action<double, double>> layoutPoints = new List<Action<double, double>>();
            long max = Math.Max(1, points.Max(p => p.Value(statsMetric).Value));
            for (int guide = 0; guide <= 2; guide++)
            {
                double y = baseline - guide * height / 2;
                Line gridline = new Line { X1 = left, Y1 = y, Y2 = y,
                    Stroke = statsColors.Edge, StrokeThickness = 1, Opacity = 0.55, IsHitTestVisible = false };
                guides.Add(gridline); surface.Children.Add(gridline);
                var label = StatsLabel(PointValue(max * guide / 2, statsMetric), 11, true);
                Canvas.SetLeft(label, 1); Canvas.SetTop(label, y - 8); progressBars.Children.Add(label);
            }
            var line = new Polyline { Stroke = statsColors.Accent, StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
            progressBars.Children.Add(line);
            for (int index = 0; index < points.Count; index++)
            {
                StatsPoint point = points[index];
                double y = baseline - height * point.Value(statsMetric).Value / max;
                string value = PointValue(point.Value(statsMetric).Value, statsMetric);
                Button target = StatButton("●", point.Workout.Id == selectedPointId, delegate { SelectStatsPoint(point, true); });
                target.MinWidth = target.MinHeight = 26; target.Width = target.Height = 27;
                target.Padding = new Thickness(0); target.Margin = new Thickness(0); target.Tag = point;
                target.GotKeyboardFocus += delegate { SelectStatsPoint(point, false); };
                string description = LongDay(point.Date) + " · " + MetricTitle(statsMetric, true) + ": " + value
                    + " · " + UiLanguage.T("Тренировка ", "Workout ") + (index + statsPage * ChartPageSize + 1).ToString(text.Culture);
                target.ToolTip = description;
                AutomationProperties.SetName(target, description);
                Canvas.SetTop(target, y - 13.5);
                surface.Children.Add(target); statsPoints.Add(target);
                var number = StatsLabel(value, 11, false, true); number.TextAlignment = TextAlignment.Center;
                Canvas.SetTop(number, Math.Max(1, y - 27)); surface.Children.Add(number);
                var date = StatsLabel(point.Date.ToString(UiLanguage.T("dd.MM", "MM/dd"), text.Culture), 11, true);
                date.TextAlignment = TextAlignment.Center;
                Canvas.SetTop(date, 126); surface.Children.Add(date);
                layoutPoints.Add(delegate(double x, double columnWidth) {
                    Canvas.SetLeft(target, x - 13.5);
                    double labelWidth = Math.Min(columnWidth, 96);
                    date.Width = number.Width = labelWidth;
                    Canvas.SetLeft(number, x - labelWidth / 2);
                    Canvas.SetLeft(date, x - labelWidth / 2);
                    line.Points.Add(new Point(x, y));
                });
            }
            Action<double> arrange = delegate(double available) {
                if (progressBars != surface) return;
                if (Double.IsInfinity(available) || Double.IsNaN(available)) available = 0;
                double total = Math.Max(minimum, available - 2);
                if (!Double.IsNaN(surface.Width) && Math.Abs(total - surface.Width) < 0.5) return;
                surface.Width = total;
                double width = (total - left - 14) / points.Count;
                foreach (Line guide in guides) guide.X2 = total - 6;
                line.Points.Clear();
                for (int i = 0; i < layoutPoints.Count; i++) layoutPoints[i](left + width * (i + .5), width);
            };
            // SizeChanged runs before ScrollViewer.ViewportWidth is recalculated.
            // The new outer width is authoritative here: the graph has no vertical
            // scrollbar and reserves two DIPs inside that width.
            viewport.SizeChanged += delegate(object sender, SizeChangedEventArgs e) { arrange(e.NewSize.Width); };
            viewport.Loaded += delegate { arrange(viewport.ActualWidth); };
            arrange(viewport.ActualWidth);
            progressBars.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key != Key.Left && args.Key != Key.Right) return;
                int current = statsPoints.FindIndex(p => p.IsKeyboardFocusWithin);
                int next = current + (args.Key == Key.Left ? -1 : 1);
                if (current >= 0 && next >= 0 && next < statsPoints.Count)
                { statsPoints[next].BringIntoView(); statsPoints[next].Focus(); args.Handled = true; }
            };
        }

        private void SelectStatsPoint(StatsPoint point, bool bring)
        {
            selectedPointId = point.Workout.Id;
            foreach (Button target in statsPoints) StatTone(target, ((StatsPoint)target.Tag).Workout.Id == selectedPointId);
            if (statsDetails == null) return;
            statsDetails.Items.Clear();
            var panel = new StackPanel();
            panel.Children.Add(StatsLabel(LongDay(point.Date) + " · " + point.Sets.ToString(text.Culture) +
                StatSets(point.Sets) + " / " + point.Reps.ToString(text.Culture) + StatReps(point.Reps), 15, false, true));
            panel.Children.Add(WorkoutStatisticDetail(point.Workout, 0));
            statsDetails.Items.Add(new ListBoxItem { Content = panel, IsTabStop = false, Focusable = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = statsColors.Raised, Foreground = statsColors.Text });
            statsDetails.Visibility = Visibility.Visible;
            if (bring) statsDetails.BringIntoView();
        }

        private void AddRecord(string name, StatsMetric metric, string label)
        {
            StatsRecord record = statistics.Record(name, metric);
            if (record == null) return;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(StatsLabel(label));
            string date = LongDay(record.Dates[0]);
            if (record.Dates.Count > 1) date += "  +" + (record.Dates.Count - 1).ToString(text.Culture);
            string result = PointValue(record.Value, metric) + (metric == StatsMetric.Weight ? "" : StatReps(record.Value));
            var summary = StatsName("StatsRecord" + metric, StatsLabel(result + " · " + date, 14, false, true));
            string allDates = String.Join(Environment.NewLine, record.Dates.Select(LongDay));
            summary.ToolTip = allDates;
            AutomationProperties.SetName(summary, label + ": " + result + " · " + allDates);
            Grid.SetColumn(summary, 1);
            row.Children.Add(summary);
            statsControls.Children.Add(StatCard(row, 8));
        }
    }
}
