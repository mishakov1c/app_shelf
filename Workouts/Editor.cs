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
        private readonly TextBox day;
        private readonly ListBox history;
        private readonly Grid table;
        private readonly TextBlock status;
        private readonly List<TextBox[]> cells = new List<TextBox[]>();
        private Draft draft;
        private bool dirty, rendering, inHistory;
        private TElement Get<TElement>(string name) where TElement : class { return (TElement)Window.FindName(name); }
        private Brush Color(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        internal Editor(Storage store, Messages messages)
        {
            storage = store;
            text = messages;
            // No file path or user data is passed to the XAML parser.
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AppShelf.Workouts.Window.xaml"))
                Window = (Window)XamlReader.Load(stream);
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
            Button calendarButton = Get<Button>("CalendarButton");
            calendarButton.ToolTip = UiLanguage.T("Выбрать дату", "Choose date");
            AutomationProperties.SetName(calendarButton, (string)calendarButton.ToolTip);
            calendarButton.Click += delegate { ShowCalendar(calendarButton); };
            On("WorkoutTab", UiLanguage.T("Тренировка", "Workout"), delegate { Switch(false); });
            On("HistoryTab", UiLanguage.T("История", "History"), delegate { Switch(true); });
            On("AddRowButton", UiLanguage.T("+ Упражнение", "+ Exercise"), AddRow);
            On("AddSetButton", UiLanguage.T("+ Добавить подход", "+ Add set"), AddColumn);
            On("RepeatButton", UiLanguage.T("Повторить прошлую", "Repeat last workout"), Repeat);
            Get<Button>("RepeatButton").ToolTip = UiLanguage.T("Скопировать упражнения, повторы и вес в новую тренировку на сегодня",
                "Copy exercises, repetitions and weights into a new draft for today");
            On("CancelButton", UiLanguage.T("Отмена", "Cancel"), Reset);
            On("SaveButton", UiLanguage.T("Сохранить тренировку", "Save workout"), Save);
            On("NewButton", UiLanguage.T("+ Новая тренировка", "+ New workout"), Reset);
            Get<TextBlock>("TabHint").Text = UiLanguage.T("Tab — следующая ячейка", "Tab — next cell");
            Get<TextBlock>("HistoryHeading").Text = UiLanguage.T("История", "History");
            Get<TextBlock>("EmptyHistory").Text = UiLanguage.T("Здесь появятся сохранённые тренировки.", "Saved workouts will appear here.");
            history.AddHandler(Button.ClickEvent, new RoutedEventHandler(HistoryClicked));
            Window.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (!inHistory && e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
                { e.Handled = true; Save(); }
            };
            Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            { if (!closeApproved && !CanDiscard()) e.Cancel = true; };
            Load(new Draft(DateTime.Today), false);
            Window.ContentRendered += delegate { if (!inHistory) FocusCell(0, 0); };
        }

        private void On(string name, string label, Action action)
        {
            Button button = Get<Button>(name);
            button.Content = label;
            button.Click += delegate { action(); };
        }

        private void Hint(string message = null, bool error = false)
        {
            status.Text = message ?? UiLanguage.T("Записи хранятся на этом ПК", "Entries are stored on this PC");
            status.Foreground = Color(error ? "#FFBBAC" : "#B3C9E2");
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
            if (CanDiscard()) Load(new Draft(DateTime.Today), false);
        }

        private void Repeat()
        {
            if (storage.Current.Workouts.Count == 0 || !CanDiscard()) return;
            Load(Draft.Repeat(storage.Current, DateTime.Today, text.Culture), true);
            Hint(UiLanguage.T("Копия на сегодня. Проверьте повторы и вес перед сохранением.",
                "Draft for today. Check repetitions and weights before saving."));
            FocusCell(0, 1);
        }

        private void Load(Draft value, bool unsaved)
        {
            draft = value;
            dirty = unsaved;
            rendering = true;
            day.Text = LongDay(draft.Day);
            rendering = false;
            bool edit = draft.EditingId != null;
            Get<TextBlock>("Heading").Text = edit ? UiLanguage.T("Правка тренировки", "Edit workout") : UiLanguage.T("Новая тренировка", "New workout");
            Get<Button>("SaveButton").Content = edit ? UiLanguage.T("Сохранить изменения", "Save changes") : UiLanguage.T("Сохранить тренировку", "Save workout");
            Get<Button>("RepeatButton").IsEnabled = storage.Current.Workouts.Count != 0;
            RenderRows();
            Switch(false);
            Get<ScrollViewer>("TableScroll").ScrollToHome();
            FocusCell(0, 0);
        }

        private void Switch(bool showHistory)
        {
            inHistory = showHistory;
            Get<Grid>("WorkoutPane").Visibility = showHistory ? Visibility.Collapsed : Visibility.Visible;
            Get<StackPanel>("Actions").Visibility = showHistory ? Visibility.Collapsed : Visibility.Visible;
            Get<Grid>("HistoryPane").Visibility = showHistory ? Visibility.Visible : Visibility.Collapsed;
            PaintTab("WorkoutTab", !showHistory);
            PaintTab("HistoryTab", showHistory);
            if (showHistory)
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
            if (inHistory) return;
            DateTime date;
            if (!ParseDay(out date))
            {
                Hint(text.ProblemText(new Problem(Fault.Day)), true);
                day.Focus(); day.SelectAll();
                return;
            }
            draft.Day = date.Date;
            string id;
            try
            {
                Journal next = storage.Current.Save(draft, DateTime.UtcNow, out id);
                storage.Commit(next);
            }
            catch (Problem p)
            {
                Hint(text.ProblemText(p), true);
                if (p.Row >= 0)
                    FocusCell(p.Row, p.Fault == Fault.Weight || p.Fault == Fault.Mixed ? draft.Columns + 1 : p.Cell + 1);
                return;
            }
            catch (Exception) { Hint(text.ProblemText(new Problem(Fault.IO)), true); return; }
            Load(new Draft(DateTime.Today), false);
            Switch(true);
            HistoryRow row = history.Items.Cast<HistoryRow>().First(x => x.Id == id);
            history.ScrollIntoView(row);
            Hint(UiLanguage.T("Тренировка сохранена", "Workout saved"));
        }

        private HistoryRow ToHistory(Workout workout)
        {
            string unit = UiLanguage.T(" кг", " kg");
            IEnumerable<string> lines = workout.Entries.Select(e =>
            {
                int? w = e.Sets[0].WeightGrams;
                bool common = e.Sets.All(s => s.WeightGrams == w);
                string reps = String.Join("  ·  ", e.Sets.Select(s => s.Reps.ToString(CultureInfo.InvariantCulture)
                    + (!common && s.WeightGrams.HasValue ? " × " + Rules.Kg(s.WeightGrams, text.Culture) + unit : "")));
                return e.NameAtTime + "   " + reps + (common && w.HasValue ? "    |    " + Rules.Kg(w, text.Culture) + unit : "");
            });
            return new HistoryRow { Id = workout.Id, When = LongDay(Rules.Day(workout.LocalDate)),
                Summary = String.Join(Environment.NewLine, lines), Edit = UiLanguage.T("Изменить", "Edit"), Delete = UiLanguage.T("Удалить", "Delete") };
        }

        private void HistoryClicked(object sender, RoutedEventArgs e)
        {
            Button button = e.OriginalSource as Button;
            HistoryRow row = button == null ? null : button.DataContext as HistoryRow;
            if (row == null) return;
            e.Handled = true;
            if ((string)button.Tag == "edit")
            {
                if (draft.EditingId == row.Id) { Switch(false); return; }
                if (CanDiscard()) Load(Draft.Edit(storage.Current.Find(row.Id), text.Culture), false);
            }
            else if ((string)button.Tag == "delete")
            {
                bool active = row.Id == draft.EditingId;
                string extra = active && dirty ? UiLanguage.T("\nНесохранённые правки этой записи тоже будут потеряны.",
                    "\nUnsaved edits to this workout will also be lost.") : "";
                string sample = row.Summary.Split('\n')[0].Trim();
                if (sample.Length > 90) sample = sample.Substring(0, 87) + "…";
                if (!Ask(UiLanguage.T("Удалить тренировку за ", "Delete the workout for ") + row.When + "?\n" + sample + extra)) return;
                try { storage.Commit(storage.Current.Delete(row.Id)); }
                catch (Problem p) { Hint(text.ProblemText(p), true); return; }
                catch (Exception) { Hint(text.ProblemText(new Problem(Fault.IO)), true); return; }
                if (active) Load(new Draft(DateTime.Today), false);
                Get<Button>("RepeatButton").IsEnabled = storage.Current.Workouts.Count > 0;
                Switch(true);
                Hint(UiLanguage.T("Тренировка удалена", "Workout deleted"));
            }
        }
    }
}
