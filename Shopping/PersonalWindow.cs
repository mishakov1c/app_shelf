// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AppShelf.Shopping
{
    internal sealed class PersonalWindow : Window
    {
        private readonly PersonalLists store;
        private readonly bool en;
        private readonly Brush background, ink, muted, line, selected;
        private readonly StackPanel lists = new StackPanel(), rows = new StackPanel();
        private readonly TextBox entry = new TextBox { MaxLength = 100, MinHeight = 32 };
        private readonly TextBlock heading = new TextBlock(), status = new TextBlock();
        private readonly Button undo = new Button();
        private LocalBoard board;
        private string purchaseList, purchaseItem;
        private readonly Func<string, bool> confirm;
        private string dragId;
        private Point dragStart;

        internal PersonalWindow(string profile, bool english, bool light, Func<string, bool> confirmation = null)
        {
            en = english; store = new PersonalLists(profile);
            confirm = confirmation ?? (s => MessageBox.Show(this, s, Title, MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);
            background = light ? Brush("#F1F5FC") : Brush("#192334");
            ink = light ? Brush("#192334") : Brush("#F1F5FF");
            muted = light ? Brush("#475872") : Brush("#A6B7D1");
            line = light ? Brush("#CCD8E9") : Brush("#34435A");
            selected = light ? Brush("#DEEAFF") : Brush("#29486A");
            Title = T("Списки покупок", "Shopping lists");
            Width = 710; Height = 580; MinWidth = 510; MinHeight = 410;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 14;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = background; Foreground = ink;
            var root = new Grid { Margin = new Thickness(14) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(152) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
            Put(left, Button(T("+ Список", "+ List"), NewList), Dock.Top);
            left.Children.Add(Scroll(lists)); root.Children.Add(left);
            var right = new DockPanel(); Grid.SetColumn(right, 1); root.Children.Add(right);
            var top = new DockPanel();
            var local = Button("○", delegate { MessageBox.Show(this, T("Данные хранятся на этом устройстве.", "Data stays on this device."), Title); });
            local.ToolTip = T("На этом устройстве", "On this device");
            AutomationProperties.SetName(local, (string)local.ToolTip);
            Put(top, local, Dock.Right);
            heading.FontSize = 20; heading.FontWeight = FontWeights.SemiBold;
            heading.TextTrimming = TextTrimming.CharacterEllipsis; heading.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(heading); Put(right, top, Dock.Top);
            var input = new DockPanel { Margin = new Thickness(0, 9, 0, 10) };
            Put(input, Button(T("Добавить", "Add"), Add), Dock.Right);
            Put(input, Button(T("С количеством…", "With quantity…"), delegate {
                if (Current == null) return;
                string value, quantity;
                if (Edit(T("Добавить товар", "Add item"), entry.Text, "", out value, out quantity))
                {
                    string id = Current.Id;
                    if (Change(b => b.Lists.Single(x => x.Id == id).Items.Add(new LocalItem {
                        Id = PersonalLists.Identity(), Title = PersonalLists.Clean(value, 100, false),
                        Quantity = PersonalLists.Clean(quantity, 40, true) }))) entry.Clear();
                }
            }), Dock.Right);
            entry.Background = background; entry.Foreground = ink; entry.BorderBrush = line;
            entry.Padding = new Thickness(7, 4, 7, 4);
            AutomationProperties.SetName(entry, T("Название товара", "Item title"));
            entry.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; Add(); } };
            input.Children.Add(entry); Put(right, input, Dock.Top);
            var bottom = new DockPanel();
            undo.Content = T("Отменить", "Undo"); undo.Visibility = Visibility.Collapsed;
            undo.Click += delegate { Undo(); };
            Put(bottom, undo, Dock.Right);
            status.TextWrapping = TextWrapping.Wrap; status.Foreground = muted;
            bottom.Children.Add(status); Put(right, bottom, Dock.Bottom);
            right.Children.Add(Scroll(rows)); Content = root;
            try { board = store.Snapshot(); Paint(); }
            catch (Exception) { status.Text = T("Не удалось открыть списки. Данные не изменены.", "Could not open lists. Data was not changed."); }
        }

        private static Brush Brush(string value) { return (Brush)new BrushConverter().ConvertFromString(value); }
        private string T(string ru, string english) { return en ? english : ru; }
        private static void Put(DockPanel p, UIElement e, Dock side) { DockPanel.SetDock(e, side); p.Children.Add(e); }
        private static ScrollViewer Scroll(Panel panel) { return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; }
        private Button Button(string title, Action action)
        {
            var b = new Button { Content = title, Margin = new Thickness(0, 2, 4, 2), Padding = new Thickness(7, 4, 7, 4),
                Foreground = ink, Background = background, BorderBrush = line, MinHeight = 28 };
            b.Click += delegate { action(); }; return b;
        }
        private LocalList Current { get { return board == null ? null : board.Lists.FirstOrDefault(x => x.Id == board.SelectedId) ?? board.Lists.FirstOrDefault(); } }
        private bool Change(Action<LocalBoard> apply, string moved = null)
        {
            try { board = store.Change(apply, moved); status.Text = ""; Paint(); return true; }
            catch (Exception) { status.Text = T("Изменение не сохранено. Проверьте ввод или повторите.", "Change not saved. Check the input or retry."); return false; }
        }
        private void ChangeCurrent(Action<LocalList> change, string moved = null)
        {
            var current = Current; if (current == null) return;
            Change(b => change(b.Lists.Single(x => x.Id == current.Id)), moved);
        }
        private void Add()
        {
            if (Current == null || String.IsNullOrWhiteSpace(entry.Text)) return;
            string id = Current.Id, title = entry.Text;
            if (Change(b => b.Lists.Single(x => x.Id == id).Items.Add(new LocalItem {
                Id = PersonalLists.Identity(), Title = PersonalLists.Clean(title, 100, false), Quantity = "" })))
            { entry.Clear(); entry.Focus(); }
        }
        private bool Edit(string title, string initial, string amount, out string value, out string quantity)
        {
            var dialog = new Window { Owner = this, Title = title, Width = 370, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = background };
            var content = new StackPanel { Margin = new Thickness(14) };
            var name = new TextBox { Text = initial, MaxLength = 100 };
            AutomationProperties.SetName(name, T("Название", "Title")); content.Children.Add(name);
            var qty = new TextBox { Text = amount ?? "", MaxLength = 40, Margin = new Thickness(0, 5, 0, 0) };
            if (amount != null)
            {
                content.Children.Add(new TextBlock { Text = T("Количество (необязательно)", "Quantity (optional)"), Foreground = ink });
                content.Children.Add(qty);
            }
            var save = Button(T("Сохранить", "Save"), delegate { if (!String.IsNullOrWhiteSpace(name.Text)) dialog.DialogResult = true; });
            save.IsDefault = true; content.Children.Add(save);
            var cancel = Button(T("Отмена", "Cancel"), delegate { dialog.Close(); }); cancel.IsCancel = true; content.Children.Add(cancel);
            dialog.Content = content; dialog.Loaded += delegate { name.Focus(); name.SelectAll(); };
            bool accepted = dialog.ShowDialog() == true;
            value = name.Text; quantity = qty.Text; return accepted;
        }
        private void NewList()
        {
            string title, unused;
            if (Edit(T("Новый список", "New list"), "", null, out title, out unused))
                Change(b => { var l = new LocalList { Id = PersonalLists.Identity(), Title = PersonalLists.Clean(title, 100, false) };
                    b.Lists.Add(l); b.SelectedId = l.Id; });
        }
        private void ConfirmDeleteList(LocalList list)
        {
            if (!confirm(T("Удалить список и все его товары?", "Delete this list and all its items?"))) return;
            Change(b => { b.Lists.RemoveAll(x => x.Id == list.Id);
                if (b.SelectedId == list.Id) b.SelectedId = b.Lists.Select(x => x.Id).FirstOrDefault(); });
        }
        private ContextMenu Menu(string edit, Action change, Action remove)
        {
            var m = new ContextMenu();
            var e = new MenuItem { Header = edit }; e.Click += delegate { change(); }; m.Items.Add(e);
            var x = new MenuItem { Header = T("Удалить", "Delete") }; x.Click += delegate { remove(); }; m.Items.Add(x);
            return m;
        }
        private void Drag(FrameworkElement handle, string kind, string id, Action<string,bool> move)
        {
            handle.AllowDrop = true;
            handle.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { dragId = id; dragStart = e.GetPosition(this); };
            handle.PreviewMouseMove += delegate(object s, MouseEventArgs e) {
                if (e.LeftButton != MouseButtonState.Pressed || dragId != id) return;
                Point now = e.GetPosition(this);
                if (Math.Abs(now.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(now.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                dragId = null; DragDrop.DoDragDrop(handle, new DataObject("AppShelf.Shopping." + kind, id), DragDropEffects.Move);
            };
            handle.Drop += delegate(object s, DragEventArgs e) {
                var source = e.Data.GetData("AppShelf.Shopping." + kind) as string;
                if (source == null || source == id) return;
                e.Handled = true; move(source, e.GetPosition(handle).Y >= handle.ActualHeight / 2);
            };
        }
        private void Undo()
        {
            string list = purchaseList, item = purchaseItem;
            if (list == null || item == null) return;
            if (Change(b => b.Lists.Single(x => x.Id == list).Items.Single(x => x.Id == item).Purchased = false))
            { purchaseList = purchaseItem = null; undo.Visibility = Visibility.Collapsed; }
        }
        private void Paint()
        {
            lists.Children.Clear(); rows.Children.Clear(); var current = Current;
            foreach (var list in board.Lists)
            {
                var button = Button(list.Title, delegate { Change(b => b.SelectedId = list.Id); });
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                if (list == current) button.Background = selected;
                button.ContextMenu = Menu(T("Переименовать", "Rename"), delegate {
                    string value, unused;
                    if (Edit(T("Имя списка", "List name"), list.Title, null, out value, out unused))
                        Change(b => b.Lists.Single(x => x.Id == list.Id).Title = PersonalLists.Clean(value, 100, false));
                }, delegate { ConfirmDeleteList(list); });
                Drag(button, "list", list.Id, (source, after) => Change(b => PersonalLists.Move(b.Lists,
                    b.Lists.FirstOrDefault(x => x.Id == source), b.Lists.FirstOrDefault(x => x.Id == list.Id), after), source));
                lists.Children.Add(button);
            }
            heading.Text = current == null ? T("Создайте список", "Create a list") : current.Title;
            entry.IsEnabled = current != null;
            if (!board.Lists.Any(l => l.Id == purchaseList && l.Items.Any(x => x.Id == purchaseItem && x.Purchased)))
            { purchaseList = purchaseItem = null; undo.Visibility = Visibility.Collapsed; }
            if (current == null) return;
            rows.Children.Add(new TextBlock { Text = T("Осталось", "Remaining") + " · " + current.Items.Count(x => !x.Purchased), Foreground = muted });
            foreach (var item in current.Items.Where(x => !x.Purchased)) ItemRow(item);
            var purchased = current.Items.Where(x => x.Purchased).ToArray();
            var section = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var clear = Button(T("Очистить купленное…", "Clear purchased…"), delegate {
                if (!confirm(T("Очистить купленные товары? Остальные останутся.", "Clear purchased items? Remaining items stay."))) return;
                var ids = purchased.Select(x => x.Id).ToArray();
                ChangeCurrent(l => l.Items.RemoveAll(x => x.Purchased && ids.Contains(x.Id)));
            });
            clear.IsEnabled = purchased.Length != 0; Put(section, clear, Dock.Right);
            section.Children.Add(Button((current.Collapsed ? "› " : "⌄ ") + T("Куплено", "Purchased") + " · " + purchased.Length,
                delegate { ChangeCurrent(x => x.Collapsed = !x.Collapsed); }));
            rows.Children.Add(section);
            if (!current.Collapsed) foreach (var item in purchased) ItemRow(item);
        }
        private void ItemRow(LocalItem item)
        {
            var row = new DockPanel { MinHeight = 32, Background = Brushes.Transparent };
            var box = new CheckBox { IsChecked = item.Purchased, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
            AutomationProperties.SetName(box, item.Title);
            box.Click += delegate {
                string listId = Current.Id;
                if (Change(b => b.Lists.Single(l => l.Id == listId).Items.Single(x => x.Id == item.Id).Purchased = box.IsChecked == true) && box.IsChecked == true)
                { purchaseList = listId; purchaseItem = item.Id; status.Text = T("Отмечено купленным", "Marked purchased"); undo.Visibility = Visibility.Visible; }
            };
            Put(row, box, Dock.Left);
            var menu = Menu(T("Изменить", "Edit"), delegate {
                string value, qty;
                if (Edit(T("Изменить товар", "Edit item"), item.Title, item.Quantity, out value, out qty))
                    ChangeCurrent(l => { var target = l.Items.Single(x => x.Id == item.Id);
                        target.Title = PersonalLists.Clean(value, 100, false); target.Quantity = PersonalLists.Clean(qty, 40, true); });
            }, delegate { ChangeCurrent(l => l.Items.RemoveAll(x => x.Id == item.Id)); });
            var more = Button("⋯", delegate { }); more.ContextMenu = menu;
            AutomationProperties.SetName(more, T("Действия товара", "Item actions"));
            more.Click += delegate { menu.PlacementTarget = more; menu.IsOpen = true; };
            Put(row, more, Dock.Right);
            if (!String.IsNullOrEmpty(item.Quantity))
                Put(row, new TextBlock { Text = item.Quantity, Foreground = muted, MaxWidth = 130,
                    TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 8, 0),
                    TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }, Dock.Right);
            row.Children.Add(new TextBlock { Text = item.Title, Foreground = item.Purchased ? muted : ink,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            Drag(row, "item", item.Id, (source, after) => ChangeCurrent(l => {
                var from = l.Items.FirstOrDefault(x => x.Id == source);
                var to = l.Items.FirstOrDefault(x => x.Id == item.Id);
                if (from != null && to != null && from.Purchased == to.Purchased) PersonalLists.Move(l.Items, from, to, after);
            }, source));
            rows.Children.Add(new Border { BorderBrush = line, BorderThickness = new Thickness(0, 0, 0, 1), Child = row });
        }
    }
}
