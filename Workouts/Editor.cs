// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using Calendar = System.Windows.Controls.Calendar;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AppShelf.Workouts
{
    internal sealed class HistoryRow
    {
        public string Id { get; set; }
        public string When { get; set; }
        public string Summary { get; set; }
        public string Edit { get; set; }
        public string Delete { get; set; }
    }

    internal sealed partial class Editor
    {
        internal readonly Window Window;
        private bool closeApproved;
        private readonly Storage storage;
        private readonly Messages text;
        private readonly TextBox day, rest;
        private readonly ListBox history;
        private readonly Grid table;
        private readonly TextBlock status;
        private readonly List<TextBox[]> cells = new List<TextBox[]>();
        private Draft draft;
        private enum Pane { Workout, History, Progress, Cloud }
        private Pane pane;
        private Pane lastDiaryPane = Pane.Workout;
        private bool dirty, rendering;
        private TElement Get<TElement>(string name) where TElement : class { return (TElement)Window.FindName(name); }
        private Brush Color(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        internal Editor(Storage store, Messages messages) : this(store, messages, CloudProvider.Selected) { }

        internal Editor(Storage store, Messages messages, Func<WorkoutEndpoint> selected)
        {
            storage = store;
            text = messages;
            // No file path or user data is passed to the XAML parser.
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AppShelf.Workouts.Window.xaml"))
                Window = (Window)XamlReader.Load(stream);
            using (Stream image = Assembly.GetExecutingAssembly().GetManifestResourceStream("AppShelf.Tabata.png"))
            {
                BitmapFrame mark = BitmapFrame.Create(image, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (mark.CanFreeze) mark.Freeze();
                Get<Image>("JournalMark").Source = mark;
            }
            Window.Title = "AppShelf — " + text.Title;
            FluentUi.PrepareWindow(Window);
            Window.Language = XmlLanguage.GetLanguage(text.Culture.Name);
            Window.Width = Math.Min(Window.Width, SystemParameters.WorkArea.Width);
            Window.Height = Math.Min(Window.Height, SystemParameters.WorkArea.Height);
            Window.MinWidth = Math.Min(Window.MinWidth, SystemParameters.WorkArea.Width);
            Window.MinHeight = Math.Min(Window.MinHeight, SystemParameters.WorkArea.Height);
            day = Get<TextBox>("DayEditor");
            history = Get<ListBox>("HistoryList");
            table = Get<Grid>("Table");
            status = Get<TextBlock>("Status");
            day.ToolTip = UiLanguage.T("Дата тренировки, например 24.03.2027", "Workout date, e.g. 03/24/2027");
            AutomationProperties.SetName(day, UiLanguage.T("Дата тренировки", "Workout date"));
            day.TextChanged += delegate { Changed(); };
            day.GotKeyboardFocus += delegate { day.SelectAll(); };
            rest = Get<TextBox>("RestEditor");
            string label = UiLanguage.T("Отдых между подходами", "Rest between sets");
            Get<TextBlock>("RestLabel").Text = label;
            rest.Tag = UiLanguage.T("мин:сек", "min:sec");
            rest.ToolTip = UiLanguage.T("Необязательно, например 1:30. Время записывается без запуска таймера.",
                "Optional, e.g. 1:30. Records rest without starting a timer.");
            AutomationProperties.SetName(rest, label + ", " + rest.Tag);
            rest.TextChanged += delegate { if (!rendering) { draft.Rest = rest.Text; Changed(); } };
            rest.GotKeyboardFocus += delegate { rest.SelectAll(); };
            Button calendarButton = Get<Button>("CalendarButton");
            calendarButton.ToolTip = UiLanguage.T("Выбрать дату", "Choose date");
            AutomationProperties.SetName(calendarButton, (string)calendarButton.ToolTip);
            calendarButton.Click += delegate { ShowCalendar(calendarButton); };
            On("WorkoutTab", UiLanguage.T("Тренировка", "Workout"), delegate { Switch(Pane.Workout); });
            On("HistoryTab", UiLanguage.T("История", "History"), delegate { Switch(Pane.History); });
            On("DiaryEntryTab", UiLanguage.T("Дневник", "Diary"), delegate { Switch(lastDiaryPane); });
            On("ProgressTab", UiLanguage.T("Статистика", "Statistics"), delegate { Switch(Pane.Progress); });
            PrepareProgress();
            PrepareCloud(selected);
            On("AddRowButton", UiLanguage.T("+ Упражнение", "+ Exercise"), AddRow);
            On("AddSetButton", UiLanguage.T("+ Добавить подход", "+ Add set"), AddColumn);
            On("RepeatButton", UiLanguage.T("Повторить прошлую", "Repeat last workout"), Repeat);
            Get<Button>("RepeatButton").ToolTip = UiLanguage.T("Скопировать упражнения, повторы, вес и отдых в новую тренировку на сегодня",
                "Copy exercises, repetitions, weight and rest into a new draft for today");
            On("CancelButton", UiLanguage.T("Отмена", "Cancel"), Reset);
            On("SaveButton", UiLanguage.T("Сохранить тренировку", "Save workout"), Save);
            On("NewButton", UiLanguage.T("+ Новая тренировка", "+ New workout"), Reset);
            Get<TextBlock>("TabHint").Text = UiLanguage.T("Tab — следующая ячейка", "Tab — next cell");
            Get<TextBlock>("HistoryHeading").Text = UiLanguage.T("История", "History");
            Get<TextBlock>("EmptyHistory").Text = UiLanguage.T("Здесь появятся сохранённые тренировки.", "Saved workouts will appear here.");
            history.AddHandler(Button.ClickEvent, new RoutedEventHandler(HistoryClicked));
            Window.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (pane == Pane.Workout && e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
                { e.Handled = true; Save(); }
            };
            Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            { if (!closeApproved && !CanDiscard()) e.Cancel = true; };
            Load(new Draft(DateTime.Today), false);
            Window.ContentRendered += delegate { if (pane == Pane.Workout) FocusCell(0, 0); };
        }

        private void On(string name, string label, Action action)
        {
            Button button = Get<Button>(name);
            button.Content = label;
            button.Click += delegate { action(); };
        }

        private void Hint(string message = null, bool error = false)
        {
            status.Text = message ?? CloudFooter();
            status.Foreground = pane == Pane.Progress && statsColors != null ?
                (error ? statsColors.Error : statsColors.Muted) : Color(error ? "#FFBBAC" : "#B3C9E2");
        }

        private bool Ask(string question)
        {
            return AppDialog.Show(Window, question, text.Title, MessageBoxButton.YesNo,
                MessageBoxImage.Question) == MessageBoxResult.Yes;
        }

        internal bool HasUnsavedChanges { get { return dirty; } }

        // Called only after discard was accepted AND the disabled flag was persisted.
        internal void CloseApproved()
        {
            closeApproved = true;
            Window.Close();
        }

        private void Changed()
        {
            if (rendering) return;
            PauseForDraft();
            dirty = true;
            Hint(UiLanguage.T("Есть несохранённые изменения", "Unsaved changes"));
        }

        private bool CanDiscard()
        {
            return !dirty || Ask(UiLanguage.T("Отменить несохранённые изменения?", "Discard unsaved changes?"));
        }

        private string LongDay(DateTime d)
        {
            return d.ToString(UiLanguage.T("d MMMM yyyy", "MMMM d, yyyy"), text.Culture);
        }

        private bool ParseDay(out DateTime result)
        {
            string[] formats = new [] { UiLanguage.T("d MMMM yyyy", "MMMM d, yyyy"), UiLanguage.T("d.M.yyyy", "M/d/yyyy"), "yyyy-MM-dd" };
            return DateTime.TryParseExact(day.Text.Trim(), formats, text.Culture, DateTimeStyles.AllowWhiteSpaces, out result);
        }

        private void ShowCalendar(Button anchor)
        {
            DateTime selected;
            if (!ParseDay(out selected)) selected = draft.Day;
            Calendar calendar = new Calendar { DisplayDate = selected, SelectedDate = selected, Language = Window.Language,
                FirstDayOfWeek = text.Culture.DateTimeFormat.FirstDayOfWeek };
            Popup popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom,
                StaysOpen = false, Child = calendar };
            calendar.SelectedDatesChanged += delegate
            {
                if (calendar.SelectedDate.HasValue)
                {
                    day.Text = LongDay(calendar.SelectedDate.Value);
                    popup.IsOpen = false;
                }
            };
            calendar.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; }
            };
            popup.IsOpen = true;
            calendar.Focus();
        }

        private void Reset()
        {
            if (CanDiscard())
            {
                Load(new Draft(DateTime.Today), false);
                ResumeCloud();
            }
        }

        private void Repeat()
        {
            if (storage.Current.Workouts.Count == 0 || !CanDiscard()) return;
            Load(Draft.Repeat(storage.Current, DateTime.Today, text.Culture), true);
            Hint(UiLanguage.T("Копия на сегодня. Проверьте повторы, вес и отдых.",
                "Draft for today. Check repetitions, weight and rest."));
            FocusCell(0, 1);
        }

        private void Load(Draft value, bool unsaved)
        {
            if (unsaved || value.EditingId != null) PauseForDraft();
            draft = value;
            dirty = unsaved;
            rendering = true;
            day.Text = LongDay(draft.Day);
            rest.Text = draft.Rest;
            rendering = false;
            bool edit = draft.EditingId != null;
            Get<TextBlock>("Heading").Text = edit ? UiLanguage.T("Правка тренировки", "Edit workout") : UiLanguage.T("Новая тренировка", "New workout");
            Get<Button>("SaveButton").Content = edit ? UiLanguage.T("Сохранить изменения", "Save changes") : UiLanguage.T("Сохранить тренировку", "Save workout");
            Get<Button>("RepeatButton").IsEnabled = storage.Current.Workouts.Count != 0;
            RenderRows();
            Switch(Pane.Workout);
            Get<ScrollViewer>("TableScroll").ScrollToHome();
            FocusCell(0, 0);
        }

        private void Switch(Pane next)
        {
            if (pane == Pane.Progress && next != Pane.Progress)
            {
                LeaveProgress();
                Get<Border>("WorkoutNavigation").Background = Color("#0D1724");
                Get<Border>("WorkoutNavigation").BorderBrush = Color("#31435B");
                Get<TextBlock>("WorkoutBrandText").Foreground = Color("#A5BBD4");
            }
            pane = next;
            if (next == Pane.Workout || next == Pane.History) lastDiaryPane = next;
            bool statisticsOpen = next == Pane.Progress;
            Get<Button>("DiaryEntryTab").Visibility = statisticsOpen ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("WorkoutTab").Visibility = Get<Button>("HistoryTab").Visibility =
                statisticsOpen ? Visibility.Collapsed : Visibility.Visible;
            bool workout = next == Pane.Workout;
            Get<Grid>("WorkoutPane").Visibility = workout ? Visibility.Visible : Visibility.Collapsed;
            Get<StackPanel>("Actions").Visibility = workout ? Visibility.Visible : Visibility.Collapsed;
            Get<Grid>("HistoryPane").Visibility = next == Pane.History ? Visibility.Visible : Visibility.Collapsed;
            Get<Grid>("ProgressPane").Visibility = next == Pane.Progress ? Visibility.Visible : Visibility.Collapsed;
            PaintTab("WorkoutTab", workout);
            PaintTab("HistoryTab", next == Pane.History);
            PaintTab("ProgressTab", next == Pane.Progress);
            PaintTab("CloudTab", next == Pane.Cloud);
            Get<Grid>("CloudPane").Visibility = next == Pane.Cloud ? Visibility.Visible : Visibility.Collapsed;
            if (next == Pane.Cloud) RefreshCloud();
            if (next == Pane.Progress) ShowProgress();
            if (next == Pane.History)
            {
                List<HistoryRow> items = storage.Current.History().Select(ToHistory).ToList();
                history.ItemsSource = items;
                Get<TextBlock>("EmptyHistory").Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (items.Count > 0) history.ScrollIntoView(items[0]);
            }
            Hint(dirty ? UiLanguage.T("Есть несохранённые изменения", "Unsaved changes") : null);
        }

        private void PaintTab(string name, bool selected)
        {
            Button b = Get<Button>(name);
            b.Background = Color(selected ? "#284361" : "Transparent");
            b.Foreground = Color(selected ? "#EBF5FF" : "#BACDE3");
            b.BorderBrush = Color(selected ? "#36516E" : "Transparent");
            b.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }

        private void Save()
        {
            if (pane != Pane.Workout) return;
            DateTime date;
            if (!ParseDay(out date))
            {
                Hint(text.ProblemText(new Problem(Fault.Day)), true);
                day.Focus(); day.SelectAll();
                return;
            }
            if (BlockedByConflict(draft.EditingId)) return;
            draft.Day = date.Date;
            string id;
            try
            {
                Journal next = storage.Current.Save(draft, DateTime.UtcNow, out id);
                SaveLocal(next, id, false);
            }
            catch (Problem p)
            {
                Hint(text.ProblemText(p), true);
                if (p.Fault == Fault.Rest) { rest.Focus(); rest.SelectAll(); }
                else if (p.Row >= 0)
                    FocusCell(p.Row, p.Fault == Fault.Weight || p.Fault == Fault.Mixed ? draft.Columns + 1 : p.Cell + 1);
                return;
            }
            catch (Exception) { Hint(text.ProblemText(new Problem(Fault.IO)), true); return; }
            Load(new Draft(DateTime.Today), false);
            Switch(Pane.History);
            HistoryRow row = history.Items.Cast<HistoryRow>().First(x => x.Id == id);
            history.ScrollIntoView(row);
            Hint(UiLanguage.T("Тренировка сохранена", "Workout saved"));
            StartCloud(false);
        }

        private string SetSummary(IList<SetResult> sets)
        {
            string unit = UiLanguage.T(" кг", " kg");
            int? w = sets[0].WeightGrams;
            bool common = sets.All(s => s.WeightGrams == w);
            string reps = String.Join("  ·  ", sets.Select(s => s.Reps.ToString(CultureInfo.InvariantCulture)
                + (!common && s.WeightGrams.HasValue ? " × " + Rules.Kg(s.WeightGrams, text.Culture) + unit : "")));
            return reps + (common && w.HasValue ? "    |    " + Rules.Kg(w, text.Culture) + unit : "");
        }

        private HistoryRow ToHistory(Workout workout)
        {
            string when = LongDay(Rules.Day(workout.LocalDate));
            if (workout.RestSeconds.HasValue)
                when += UiLanguage.T("   ·   Отдых: ", "   ·   Rest: ") + Rules.FormatRest(workout.RestSeconds);
            IEnumerable<string> lines = workout.Entries.Select(e => e.NameAtTime + "   " + SetSummary(e.Sets));
            return new HistoryRow { Id = workout.Id, When = when,
                Summary = String.Join(Environment.NewLine, lines), Edit = UiLanguage.T("Изменить", "Edit"), Delete = UiLanguage.T("Удалить", "Delete") };
        }

        private void HistoryClicked(object sender, RoutedEventArgs e)
        {
            Button button = e.OriginalSource as Button;
            HistoryRow row = button == null ? null : button.DataContext as HistoryRow;
            if (row == null) return;
            e.Handled = true;
            if (BlockedByConflict(row.Id)) return;
            if ((string)button.Tag == "edit")
            {
                if (draft.EditingId == row.Id) { Switch(Pane.Workout); return; }
                if (CanDiscard()) Load(Draft.Edit(storage.Current.Find(row.Id), text.Culture), false);
            }
            else if ((string)button.Tag == "delete")
            {
                bool active = row.Id == draft.EditingId;
                string extra = active && dirty ? UiLanguage.T("\nНесохранённые правки этой записи тоже будут потеряны.",
                    "\nUnsaved edits to this workout will also be lost.") : "";
                string sample = row.Summary.Split('\n')[0].Trim();
                if (sample.Length > 90) sample = sample.Substring(0, 87) + "…";
                PauseForDraft();
                if (!Ask(UiLanguage.T("Удалить тренировку за ", "Delete the workout for ") + row.When + "?\n" + sample + extra)) { ResumeCloud(); return; }
                try { SaveLocal(storage.Current.Delete(row.Id), row.Id, true); }
                catch (Problem p) { Hint(text.ProblemText(p), true); return; }
                catch (Exception) { Hint(text.ProblemText(new Problem(Fault.IO)), true); return; }
                if (active) Load(new Draft(DateTime.Today), false);
                Get<Button>("RepeatButton").IsEnabled = storage.Current.Workouts.Count > 0;
                Switch(Pane.History);
                Hint(UiLanguage.T("Тренировка удалена", "Workout deleted"));
                StartCloud(false);
            }
        }
    }
}
