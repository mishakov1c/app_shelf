// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace AppShelf.Workouts
{
    internal sealed partial class Editor
    {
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
            row.AppendSet();
            RenderRows();
            FocusCell(index, row.Sets.Count * 2 - 1);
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
                UiLanguage.T("Упражнение", "Exercise"), row.Name, value => row.Name = value);
            name.Margin = new Thickness(0);
            name.HorizontalContentAlignment = HorizontalAlignment.Left;
            name.TextAlignment = TextAlignment.Left;
            name.FontWeight = FontWeights.SemiBold;
            name.Background = Color("#1C2A3D");
            namePanel.Children.Add(name);
            if (storage.Current.Exercises.Count > 0)
            {
                Button choose = Small("⌄", UiLanguage.T("Выбрать упражнение из истории", "Choose an earlier exercise"));
                choose.HorizontalAlignment = HorizontalAlignment.Right;
                choose.Width = 32;
                choose.Margin = new Thickness(0, 0, 2, 0);
                choose.Click += delegate { Choose(choose, name); };
                name.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.Key == Key.System && e.SystemKey == Key.Down)
                    { e.Handled = true; Choose(choose, name); }
                };
                name.Padding = new Thickness(9, 4, 33, 4);
                namePanel.Children.Add(choose);
            }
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
                var pair = new StackPanel { Width = 132 };
                if (j != 0) pair.Margin = new Thickness(9, 0, 0, 0);
                var heading = Caption(UiLanguage.T("Подход ", "Set ") + number, 12, set.Carried ? "#8EDBF0" : "#B9CBE1");
                heading.FontWeight = FontWeights.SemiBold;
                pair.Children.Add(heading);
                var values = new Grid { Margin = new Thickness(0, 2, 0, 0) };
                values.ColumnDefinitions.Add(new ColumnDefinition());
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
                TextBox kg = Cell(index, j * 2 + 2, "weight_" + index + "_" + number,
                    UiLanguage.T("Вес в кг, необязательно, подход ", "Weight in kg, optional, set ") + number,
                    set.Weight, value => { set.Weight = value; heading.Foreground = Color("#B9CBE1"); });
                kg.MaxLength = 16;
                if (set.Carried) kg.ToolTip = UiLanguage.T("Вес взят из подхода ", "Weight copied from set ") + j;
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

        private void Choose(Button anchor, TextBox name)
        {
            ContextMenu menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom, MaxHeight = 340 };
            foreach (Exercise item in storage.Current.Exercises.OrderBy(x => x.Name, StringComparer.Create(text.Culture, true)))
            {
                string chosen = item.Name;
                Option(menu, chosen, delegate { name.Text = chosen; name.Focus(); name.SelectAll(); });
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
