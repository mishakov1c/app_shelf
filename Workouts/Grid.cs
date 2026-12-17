// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace AppShelf.Workouts
{
    internal sealed partial class Editor
    {
        private ContextMenu approachMenu;
        private MenuItem removeApproach;
        private DraftRow approachMenuRow;
        private int approachMenuIndex;
        private readonly List<MenuItem> approachTextCommands = new List<MenuItem>();

        private void AddRow()
        {
            if (draft.Rows.Count >= Rules.MaxRows) return;
            draft.AddRow();
            RenderRows();
            FocusCell(draft.Rows.Count - 1, 0);
        }

        private int lastSetRow;
        private void AddColumn()
        {
            if (draft.Rows.Count != 0) AddSet(Math.Min(lastSetRow, draft.Rows.Count - 1));
        }

        private void AddSet(int index)
        {
            DraftRow row = draft.Rows[index];
            if (row.Sets.Count >= Rules.MaxSets) return;
            int slot = row.Sets.FindLastIndex(s => s.HasInput()) + 1;
            // Short existing rows have blank placeholders. Use the next one, not
            // the fourth field beyond a gap. A copied value alone is not a set.
            if (slot > 0 && slot < row.Sets.Count) row.Sets[slot].Suggest(row.Sets[slot - 1].Weight);
            else row.AppendSet();
            RenderRows();
            FocusCell(index, slot * 2 + 1);
        }

        private void Move(int index, int delta)
        {
            int target = index + delta;
            if (target < 0 || target >= draft.Rows.Count) return;
            DraftRow row = draft.Rows[index];
            draft.Rows.RemoveAt(index); draft.Rows.Insert(target, row);
            Changed(); RenderRows(); FocusCell(target, 0);
        }

        private void Remove(int index)
        {
            bool hasValue = !draft.Rows[index].Blank();
            if (hasValue && !Ask(UiLanguage.T("Убрать строку из этой тренировки?", "Remove this row from the workout?"))) return;
            draft.Rows.RemoveAt(index);
            if (draft.Rows.Count == 0) draft.AddRow();
            if (hasValue) Changed();
            RenderRows(); FocusCell(Math.Min(index, draft.Rows.Count - 1), 0);
        }

        private void FocusCell(int row, int column)
        {
            if (row < 0 || row >= cells.Count || column < 0 || column >= cells[row].Length) return;
            TextBox box = cells[row][column];
            box.Focus(); box.SelectAll(); box.BringIntoView();
        }

        private void RenderRows()
        {
            rendering = true;
            table.Children.Clear();
            table.ColumnDefinitions.Clear();
            table.RowDefinitions.Clear();
            cells.Clear();
            for (int i = 0; i < draft.Rows.Count; i++) RenderRow(i);
            Get<Button>("AddRowButton").IsEnabled = draft.Rows.Count < Rules.MaxRows;
            RefreshAddSetButton();
            rendering = false;
        }

        private void RefreshAddSetButton()
        {
            Get<Button>("AddSetButton").IsEnabled = draft.Rows.Count != 0 &&
                draft.Rows[Math.Min(lastSetRow, draft.Rows.Count - 1)].Sets.Count < Rules.MaxSets;
        }

        private TextBlock Caption(string value, int size, string foreground)
        {
            return new TextBlock { Text = value, FontSize = size, Foreground = Color(foreground),
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        }

        private void RenderRow(int index)
        {
            DraftRow row = draft.Rows[index];
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var body = new StackPanel();
            var card = new Border { Child = body, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1),
                BorderBrush = Color("#344A63"), Background = Color(index % 2 == 0 ? "#131D2B" : "#182436"),
                Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(4, 4, 4, 3) };
            Grid.SetRow(card, index);
            table.Children.Add(card);

            var fields = new TextBox[1 + 2 * row.Sets.Count]; cells.Add(fields);
            var header = new DockPanel();
            Button more = Small("•••", UiLanguage.T("Действия со строкой ", "Row actions ") + (index + 1));
            more.Margin = new Thickness(6, 0, 0, 0);
            more.Click += delegate { RowMenu(more, index); };
            DockPanel.SetDock(more, Dock.Right); header.Children.Add(more);
            var namePanel = new Grid { VerticalAlignment = VerticalAlignment.Center };
            TextBox name = Cell(index, 0, "cell_" + index + "_0",
                UiLanguage.T("Упражнение", "Exercise"), row.Name, row.NameTyped);
            name.Margin = new Thickness(0);
            name.HorizontalContentAlignment = HorizontalAlignment.Left;
            name.TextAlignment = TextAlignment.Left;
            name.FontWeight = FontWeights.SemiBold;
            name.Background = Color("#1C2A3D");
            namePanel.Children.Add(name);
            Button choose = Small("⌄", UiLanguage.T("Выбрать стандартное или своё упражнение", "Choose a standard or custom exercise"));
            choose.HorizontalAlignment = HorizontalAlignment.Right;
            choose.Width = 32;
            choose.Margin = new Thickness(0, 0, 2, 0);
            choose.Click += delegate { Choose(choose, name, row); };
            name.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.System && e.SystemKey == Key.Down)
                { e.Handled = true; Choose(choose, name, row); }
            };
            name.Padding = new Thickness(9, 4, 33, 4);
            namePanel.Children.Add(choose);
            name.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
                { e.Handled = true; RowMenu(more, index); }
            };
            header.Children.Add(namePanel); body.Children.Add(header);

            var horizontal = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            body.Children.Add(horizontal);
            for (int j = 0; j < row.Sets.Count; j++)
            {
                DraftSet set = row.Sets[j];
                int number = j + 1;
                // Four pairs still fit the minimum window. Give the load enough
                // space for the full precision of 9999.999 at the normal font size.
                var pair = new StackPanel { Width = 140 };
                if (j != 0) pair.Margin = new Thickness(9, 0, 0, 0);
                var heading = Caption(UiLanguage.T("Подход ", "Set ") + number, 12, set.Carried ? "#8EDBF0" : "#B9CBE1");
                heading.FontWeight = FontWeights.SemiBold;
                pair.Children.Add(heading);
                var values = new Grid { Margin = new Thickness(0, 2, 0, 0) };
                values.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
                values.ColumnDefinitions.Add(new ColumnDefinition());
                pair.Children.Add(values);
                var repStack = new StackPanel { Margin = new Thickness(0, 0, 4, 0) };
                var weightStack = new StackPanel { Margin = new Thickness(4, 0, 0, 0) };
                Grid.SetColumn(weightStack, 1);
                values.Children.Add(repStack); values.Children.Add(weightStack);
                repStack.Children.Add(Caption(UiLanguage.T("Повторы", "Reps"), 11, "#AABAD0"));
                weightStack.Children.Add(Caption(UiLanguage.T("Вес, кг", "Weight, kg"), 11, "#AABAD0"));
                TextBox reps = Cell(index, j * 2 + 1, "cell_" + index + "_" + number,
                    UiLanguage.T("Повторы, подход ", "Repetitions, set ") + number, set.Reps, value => set.Reps = value);
                reps.MaxLength = 4;
                reps.Padding = new Thickness(3, 4, 3, 4);
                EnableApproachActions(reps, row, j);
                bool suggesting = false;
                TextBox kg = Cell(index, j * 2 + 2, "weight_" + index + "_" + number,
                    UiLanguage.T("Вес в кг, необязательно, подход ", "Weight in kg, optional, set ") + number,
                    set.Weight, value =>
                    {
                        if (suggesting) return;
                        set.Weight = value;
                        heading.Foreground = Color("#B9CBE1");
                    });
                kg.MaxLength = 16;
                kg.Padding = new Thickness(3, 4, 3, 4);
                // Typing directly into a pristine placeholder is also a new set.
                // Do not derive a weight for an existing, explicitly unloaded set.
                reps.TextChanged += delegate
                {
                    if (!set.Unused || String.IsNullOrWhiteSpace(reps.Text)) return;
                    DraftSet prior = number == 1 ? null : row.Sets[number - 2];
                    set.Suggest(prior == null || String.IsNullOrWhiteSpace(prior.Reps) ? "" : prior.Weight);
                    if (!set.Carried) return;
                    suggesting = true;
                    try { kg.Text = set.Weight; }
                    finally { suggesting = false; }
                    heading.Foreground = Color("#8EDBF0");
                };
                if (set.Carried) kg.ToolTip = UiLanguage.T("Вес взят из подхода ", "Weight copied from set ") + j;
                EnableApproachActions(kg, row, j);
                repStack.Children.Add(reps); weightStack.Children.Add(kg);
                horizontal.Children.Add(pair);
            }
            Button append = Small(UiLanguage.T("+ Подход", "+ Set"), UiLanguage.T("Добавить подход к этому упражнению", "Add a set to this exercise"));
            append.Tag = "workout-add-set-" + index;
            append.IsTabStop = true; append.HorizontalAlignment = HorizontalAlignment.Left;
            append.Margin = new Thickness(0, 4, 0, 0);
            append.IsEnabled = row.Sets.Count < Rules.MaxSets;
            append.Click += delegate { AddSet(index); };
            body.Children.Add(append);
        }

        private TextBox Cell(int row, int col, string id, string label, string value, Action<string> update)
        {
            TextBox input = new TextBox { Style = (Style)Window.FindResource("Cell"), Text = value, ToolTip = label,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 0),
                TextAlignment = TextAlignment.Center, Tag = col == 0 ? "" : "—" };
            AutomationProperties.SetAutomationId(input, id);
            AutomationProperties.SetName(input, UiLanguage.T("Строка ", "Row ") + (row + 1) + ", " + label);
            cells[row][col] = input;
            input.TextChanged += delegate { update(input.Text); Changed(); };
            input.GotKeyboardFocus += delegate { lastSetRow = row; RefreshAddSetButton(); input.SelectAll(); };
            input.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Tab && e.Key != Key.Enter) return;
                if (Keyboard.Modifiers != ModifierKeys.None && Keyboard.Modifiers != ModifierKeys.Shift) return;
                int step = Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1;
                int target = col + step, targetRow = row;
                if (target < 0) { targetRow--; if (targetRow >= 0) target = cells[targetRow].Length - 1; }
                else if (target >= cells[row].Length) { targetRow++; target = 0; }
                if (targetRow >= 0 && targetRow < cells.Count)
                {
                    e.Handled = true;
                    FocusCell(targetRow, target);
                }
                else if (step > 0 && e.Key == Key.Tab)
                {
                    // The explicit append button follows the final weight at the
                    // end; do not create an unsaved set merely by pressing Tab.
                    e.Handled = true;
                    Get<Button>("AddSetButton").Focus();
                }
            };
            return input;
        }

        private void EnableApproachActions(TextBox input, DraftRow row, int position)
        {
            if (approachMenu == null) CreateApproachMenu();
            input.ContextMenu = approachMenu;
            string hint = UiLanguage.T("Удалить подход: меню по правому клику или Ctrl+Shift+Delete.",
                "Remove set: right-click or press Ctrl+Shift+Delete.");
            input.ToolTip = (string)input.ToolTip + "\n" + hint;
            AutomationProperties.SetHelpText(input, hint);
            input.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Delete || Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return;
                e.Handled = true;
                if (!e.IsRepeat) RemoveApproach(row, position);
            };
        }

        private void CreateApproachMenu()
        {
            // One reusable menu instead of a permanent control or popup tree
            // per cell on a 40-by-30 journal grid.
            approachMenu = new ContextMenu();
            removeApproach = new MenuItem { Tag = "WorkoutRemoveSet", InputGestureText = "Ctrl+Shift+Delete" };
            removeApproach.Click += delegate
            {
                DraftRow row = approachMenuRow;
                int index = approachMenuIndex;
                approachMenu.IsOpen = false;
                if (row != null) RemoveApproach(row, index);
            };
            approachMenu.Items.Add(removeApproach);
            approachMenu.Items.Add(new Separator());
            AddApproachTextCommand(UiLanguage.T("Отменить ввод", "Undo"), ApplicationCommands.Undo);
            AddApproachTextCommand(UiLanguage.T("Повторить ввод", "Redo"), ApplicationCommands.Redo);
            approachMenu.Items.Add(new Separator());
            AddApproachTextCommand(UiLanguage.T("Вырезать", "Cut"), ApplicationCommands.Cut);
            AddApproachTextCommand(UiLanguage.T("Копировать", "Copy"), ApplicationCommands.Copy);
            AddApproachTextCommand(UiLanguage.T("Вставить", "Paste"), ApplicationCommands.Paste);
            approachMenu.Items.Add(new Separator());
            AddApproachTextCommand(UiLanguage.T("Выделить всё", "Select all"), ApplicationCommands.SelectAll);
            approachMenu.Opened += delegate
            {
                TextBox target = approachMenu.PlacementTarget as TextBox;
                foreach (MenuItem item in approachTextCommands) item.CommandTarget = target;
                approachMenuRow = null;
                for (int i = 0; target != null && approachMenuRow == null && i < cells.Count; i++)
                    for (int j = 0; j < draft.Rows[i].Sets.Count; j++)
                        if (Object.ReferenceEquals(cells[i][j * 2 + 1], target) || Object.ReferenceEquals(cells[i][j * 2 + 2], target))
                        {
                            approachMenuRow = draft.Rows[i];
                            approachMenuIndex = j;
                            break;
                        }
                bool available = approachMenuRow != null && !String.IsNullOrWhiteSpace(approachMenuRow.Sets[approachMenuIndex].Reps);
                bool only = available && approachMenuRow.Sets.Count(v => v.HasInput()) == 1;
                removeApproach.IsEnabled = available;
                removeApproach.Header = only ? UiLanguage.T("Удалить подход и строку упражнения", "Remove set and exercise row")
                    : UiLanguage.T("Удалить подход", "Remove set");
            };
            approachMenu.Closed += delegate
            {
                // WPF closes the popup before dispatching Click at Render priority.
                Window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    if (approachMenu.IsOpen) return;
                    approachMenuRow = null;
                    foreach (MenuItem item in approachTextCommands) item.CommandTarget = null;
                }));
            };
        }

        private void AddApproachTextCommand(string title, RoutedUICommand command)
        {
            var item = new MenuItem { Header = title, Command = command };
            approachTextCommands.Add(item);
            approachMenu.Items.Add(item);
        }

        private void RemoveApproach(DraftRow row, int position)
        {
            int index = draft.Rows.IndexOf(row);
            if (!draft.RemoveSet(row, position)) return;
            Changed();
            RenderRows();
            int next = Math.Min(index, draft.Rows.Count - 1);
            int used = row.Sets.Count(v => v.HasInput());
            FocusCell(next, Object.ReferenceEquals(draft.Rows[next], row) && used > 0 ? Math.Min(position, used - 1) * 2 + 1 : 0);
        }

        private Button Small(string glyph, string title)
        {
            Button b = new Button { Style = (Style)Window.FindResource("Plain"), ToolTip = title, Content = glyph,
                VerticalAlignment = VerticalAlignment.Center, IsTabStop = false };
            AutomationProperties.SetName(b, title);
            return b;
        }

        private static void Option(ContextMenu menu, string title, Action run, bool enabled = true)
        {
            MenuItem option = new MenuItem { Header = new TextBlock { Text = title }, IsEnabled = enabled };
            option.Click += delegate { run(); };
            menu.Items.Add(option);
        }

        private void Choose(Button anchor, TextBox name, DraftRow row)
        {
            ContextMenu menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom, MaxHeight = 340 };
            Action<string, string> select = delegate(string id, string label)
            {
                name.Text = label;
                row.ChooseExercise(id, label);
                Changed(); // A different exact exercise may have the same visible label.
                name.Focus(); name.SelectAll();
            };
            foreach (string id in StandardExercise.StandardIds)
            {
                string standard = id, label = StandardExercise.Label(standard, text.Culture.TwoLetterISOLanguageName == "ru");
                Option(menu, label + UiLanguage.T(" · стандартное", " · standard"), delegate { select(standard, label); });
            }
            var projection = ProjectExerciseIdentities();
            bool russian = text.Culture.TwoLetterISOLanguageName == "ru";
            var custom = storage.Current.Exercises.Select(x => new Exercise { Id = projection.Resolve(x.Id), Name = x.Name })
                .Where(x => !StandardExercise.IsStandard(x.Id.ToLowerInvariant()))
                .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => new Exercise { Id = g.Key, Name = projection.Label(g.Key, g.First().Name, russian) })
                .OrderBy(x => x.Name, StringComparer.Create(text.Culture, true)).ThenBy(x => x.Id, StringComparer.Ordinal).ToList();
            if (custom.Count > 0) menu.Items.Add(new Separator());
            var labelCounts = custom.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            foreach (Exercise item in custom)
            {
                string id = item.Id, label = item.Name;
                string caption = label;
                if (labelCounts[label] > 1 || StandardExercise.IsStandardLabel(label))
                {
                    var prior = storage.Current.History().FirstOrDefault(w => w.Entries.Any(x => String.Equals(x.ExerciseId, id, StringComparison.OrdinalIgnoreCase)));
                    caption += UiLanguage.T(" · своё", " · custom") + (prior == null ? "" : " · " + ShortDay(Rules.Day(prior.LocalDate))) +
                        " · " + id.Substring(id.Length - 6);
                }
                Option(menu, caption, delegate { select(id, label); });
            }
            string typed = name.Text.Trim();
            if (Rules.ValidName(typed))
            {
                menu.Items.Add(new Separator());
                Option(menu, UiLanguage.T("Создать своё: ", "Create custom: ") + typed, delegate { select(null, typed); });
            }
            menu.IsOpen = true;
        }

        private void RowMenu(Button anchor, int index)
        {
            ContextMenu menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
            Option(menu, UiLanguage.T("Выше", "Move up"), delegate { Move(index, -1); }, index > 0);
            Option(menu, UiLanguage.T("Ниже", "Move down"), delegate { Move(index, 1); }, index + 1 < draft.Rows.Count);
            menu.Items.Add(new Separator());
            Option(menu, UiLanguage.T("Убрать строку", "Remove row"), delegate { Remove(index); });
            menu.IsOpen = true;
        }
    }
}
