// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading.Tasks;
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
        private readonly TextBox entryQuantity = new TextBox { MaxLength = 40, MinHeight = 32, Width = 100, Margin = new Thickness(6, 0, 6, 0) };
        private readonly TextBlock heading = new TextBlock(), status = new TextBlock();
        private readonly Button undo = new Button();
        private readonly Button sync;
        private readonly ControlTemplate buttonTemplate;
        private readonly Func<ShoppingSession> capture;
        private bool busy;
        private volatile bool closed;
        private LocalBoard board;
        private string purchaseList, purchaseItem;
        private readonly Func<string, bool> confirm;
        private string dragId;
        private Point dragStart;

        internal PersonalWindow(string profile, bool english, bool light, Func<string, bool> confirmation = null,
            Func<ShoppingSession> session = null)
        {
            en = english; store = new PersonalLists(profile); capture = session;
            confirm = confirmation ?? (s => MessageBox.Show(this, s, Title, MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);
            background = light ? Brush("#F1F5FC") : Brush("#192334");
            ink = light ? Brush("#192334") : Brush("#F1F5FF");
            muted = light ? Brush("#475872") : Brush("#A6B7D1");
            line = light ? Brush("#CCD8E9") : Brush("#34435A");
            selected = light ? Brush("#DEEAFF") : Brush("#29486A");
            buttonTemplate = MakeButtonTemplate(light ? Brush("#335EAA") : Brush("#9BBDFC"));
            Title = T("Списки", "Lists");
            Width = 710; Height = 580; MinWidth = 510; MinHeight = 410;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 14;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = background; Foreground = ink;
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(152) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
            Put(left, Button(T("+ Список", "+ List"), NewList), Dock.Top);
            left.Children.Add(Scroll(lists)); root.Children.Add(left);
            var right = new DockPanel(); Grid.SetColumn(right, 1); root.Children.Add(right);
            var top = new DockPanel();
            sync = Button("○", OpenSyncOptions);
            Put(top, sync, Dock.Right);
            Closed += delegate { closed = true; };
            heading.FontSize = 20; heading.FontWeight = FontWeights.SemiBold;
            heading.TextTrimming = TextTrimming.CharacterEllipsis; heading.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(heading); Put(right, top, Dock.Top);
            var input = new DockPanel { Margin = new Thickness(0, 9, 0, 10) };
            Put(input, Button(T("Добавить", "Add"), Add), Dock.Right);
            entryQuantity.Background = background; entryQuantity.Foreground = ink; entryQuantity.BorderBrush = line;
            entryQuantity.Padding = new Thickness(7, 4, 7, 4);
            entryQuantity.ToolTip = T("Количество (необязательно)", "Quantity (optional)");
            AutomationProperties.SetName(entryQuantity, (string)entryQuantity.ToolTip);
            entryQuantity.KeyDown += AddOnEnter;
            var quantityInput = new Grid();
            quantityInput.Children.Add(entryQuantity);
            var quantityHint = new TextBlock { Text = T("Количество", "Quantity"), Foreground = muted,
                Margin = new Thickness(13, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false };
            quantityInput.Children.Add(quantityHint);
            entryQuantity.TextChanged += delegate {
                quantityHint.Visibility = entryQuantity.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            };
            Put(input, quantityInput, Dock.Right);
            entry.Background = background; entry.Foreground = ink; entry.BorderBrush = line;
            entry.Padding = new Thickness(7, 4, 7, 4);
            AutomationProperties.SetName(entry, T("Название элемента", "Item title"));
            entry.KeyDown += AddOnEnter;
            input.Children.Add(entry); Put(right, input, Dock.Top);
            var bottom = new DockPanel();
            undo.Content = T("Отменить", "Undo"); undo.Visibility = Visibility.Collapsed;
            undo.Template = buttonTemplate; undo.Foreground = ink; undo.Background = background; undo.BorderBrush = line;
            undo.Click += delegate { Undo(); };
            Put(bottom, undo, Dock.Right);
            status.TextWrapping = TextWrapping.Wrap; status.Foreground = muted;
            bottom.Children.Add(status); Put(right, bottom, Dock.Bottom);
            right.Children.Add(Scroll(rows));
            Content = new Border { Padding = new Thickness(14), Background = background, Child = root };
            try { board = store.Snapshot(); Paint(); }
            catch (Exception) { PaintSync(); status.Text = T("Не удалось открыть списки. Данные не изменены.", "Could not open lists. Data was not changed."); }
        }

        private static Brush Brush(string value) { return (Brush)new BrushConverter().ConvertFromString(value); }
        private string T(string ru, string english) { return en ? english : ru; }
        private static void Put(DockPanel p, UIElement e, Dock side) { DockPanel.SetDock(e, side); p.Children.Add(e); }
        private static ScrollViewer Scroll(Panel panel) { return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; }
        private static ControlTemplate MakeButtonTemplate(Brush focus)
        {
            var template = new ControlTemplate(typeof(Button));
            var box = new FrameworkElementFactory(typeof(Border), "Surface");
            box.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            box.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            box.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            box.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            content.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            box.AppendChild(content);
            template.VisualTree = box;
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, focus, "Surface"));
            template.Triggers.Add(hover);
            var keyboard = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            keyboard.Setters.Add(new Setter(Border.BorderBrushProperty, focus, "Surface"));
            template.Triggers.Add(keyboard);
            var press = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            press.Setters.Add(new Setter(UIElement.OpacityProperty, 0.76, "Surface"));
            template.Triggers.Add(press);
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.48, "Surface"));
            template.Triggers.Add(disabled);
            return template;
        }

        private Button Button(string title, Action action)
        {
            var b = new Button { Content = title, Margin = new Thickness(0, 2, 4, 2), Padding = new Thickness(7, 4, 7, 4),
                Foreground = ink, Background = background, BorderBrush = line, MinHeight = 28, Template = buttonTemplate };
            b.Click += delegate { action(); }; return b;
        }
        private void PaintSync()
        {
            bool enabled = board != null && board.Link != null && board.Link.Enabled;
            int pending = enabled ? board.Link.Events.Count(x => !x.Confirmed) : 0;
            sync.Content = busy ? "…" : enabled ? "↻" : "○";
            sync.IsEnabled = !busy && board != null;
            string detail = busy ? T("Идёт обмен", "Syncing") : enabled ?
                T("В очереди: ", "Pending: ") + pending : T("На этом устройстве", "On this device");
            sync.ToolTip = detail;
            AutomationProperties.SetName(sync, T("Обмен списками", "Lists sync"));
            AutomationProperties.SetHelpText(sync, detail);
        }

        private void OpenSyncOptions()
        {
            if (busy || board == null) return;
            if (capture == null)
            {
                status.Text = T("Данные хранятся на этом устройстве.", "Data stays on this device.");
                return;
            }
            var menu = new ContextMenu { PlacementTarget = sync };
            var state = new MenuItem { Header = sync.ToolTip, IsEnabled = false };
            menu.Items.Add(state);
            bool enabled = board.Link != null && board.Link.Enabled;
            var change = new MenuItem { Header = enabled ? T("Отключить обмен списками", "Disable list sync") :
                T("Включить обмен списками…", "Enable list sync…") };
            change.Click += delegate {
                if (enabled)
                {
                    try { board = store.ChangeSync(b => b.Link.Enabled = false); Paint(); }
                    catch (Exception) { status.Text = T("Не удалось изменить настройку.", "Could not change the setting."); }
                }
                else if (confirm(T("Хранить копию этих списков в отдельной папке подключённого облака? Напоминания не изменятся.",
                    "Keep a copy of these lists in a separate folder of your connected cloud? Reminders will not change.")))
                {
                    try {
                        var selected = capture();
                        if (selected == null || !selected.Folder.IsCurrent()) throw new InvalidOperationException();
                        board = store.ChangeSync(b => JournalLocal.Bind(b, selected.Space, selected.Proof), true);
                        status.Text = T("Обмен включён. Нажмите «Синхронизировать».", "Sync enabled. Choose Sync now.");
                        Paint();
                    } catch (Exception) { status.Text = T("Подключите прежнее облако в настройках синхронизации.",
                        "Connect the original cloud account in Sync settings."); }
                }
            };
            if (enabled)
            {
                var now = new MenuItem { Header = T("Синхронизировать", "Sync now") };
                now.Click += delegate { SyncNow(); }; menu.Items.Add(now);
                var conflicts = new MenuItem { Header = T("Расхождения…", "Conflicting versions…") };
                conflicts.Click += delegate { OpenConflicts(); }; menu.Items.Add(conflicts);
            }
            menu.Items.Add(change);
            menu.IsOpen = true;
        }

        private static string TitleFor(ShoppingEvent[] events, string id)
        {
            var e = events.LastOrDefault(x => x.Entity == id && x.Title != null);
            return e == null ? null : e.Title;
        }

        private string ChoiceValue(ShoppingChoice choice, ShoppingEvent e, ShoppingEvent[] events)
        {
            switch (choice.Field)
            {
                case "title": return e.Title;
                case "quantity": return String.IsNullOrEmpty(e.Quantity) ? T("Без количества", "No quantity") : e.Quantity;
                case "purchased": return e.Purchased == true ? T("Выполнено", "Completed") : T("Осталось", "Remaining");
                case "deleted":
                case "delete/edit": return e.Deleted == true ? T("Оставить удалённым", "Leave deleted") : T("Сохранить запись", "Keep the entry");
                case "place":
                    var p = e.Placement;
                    string left = TitleFor(events, p.Left);
                    string right = TitleFor(events, p.Right);
                    if (left != null && right != null) return left + " / … / " + right;
                    if (left != null) return T("После: ", "After: ") + left;
                    if (right != null) return T("Перед: ", "Before: ") + right;
                    return T("В конец", "At the end");
                default: return "";
            }
        }

        private void OpenConflicts()
        {
            if (busy || board == null || board.Link == null || !board.Link.Enabled) return;
            try
            {
                board = store.Snapshot();
                var events = JournalLocal.Read(board.Link);
                var projection = ShoppingGraph.Project(board.Link.Space, events);
                if (projection.Conflicts.Count == 0)
                { status.Text = T("Расхождений нет.", "No conflicting versions."); return; }
                var conflictWindow = new Window { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Title = T("Расхождения в списках", "Conflicting versions"), FontFamily = FontFamily, FontSize = FontSize,
                    Background = background, Foreground = ink, Width = 480, Height = 420, MinWidth = 350, MinHeight = 250,
                    ShowInTaskbar = false };
                var panel = new StackPanel { Margin = new Thickness(14) };
                panel.Children.Add(new TextBlock { Text = T("Выберите, какую версию сохранить.", "Choose which version to keep."),
                    TextWrapping = TextWrapping.Wrap, Foreground = muted });
                foreach (var conflict in projection.Conflicts)
                {
                    var choice = conflict;
                    string entity = choice.Item ?? choice.List;
                    string label = TitleFor(events, entity) ?? "";
                    panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 12, 0, 3), TextWrapping = TextWrapping.Wrap,
                        FontWeight = FontWeights.SemiBold });
                    var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                    foreach (var id in choice.EventIds)
                    {
                        var candidate = events.Single(e => e.Id == id);
                        string value = ChoiceValue(choice, candidate, events);
                        if (!seen.Add(value) && choice.Field != "place") continue;
                        string selected = id;
                        panel.Children.Add(Button(value, delegate {
                            try
                            {
                                board = store.ChangeSync(b => JournalLocal.Resolve(b, choice, selected));
                                Paint();
                                status.Text = T("Выбор сохранён. Синхронизируйте списки, чтобы отправить его.",
                                    "Choice saved. Sync lists to send it.");
                                conflictWindow.Close();
                            }
                            catch (Exception)
                            {
                                status.Text = T("Расхождение уже изменилось. Откройте список снова.", "The conflict changed. Open the list again.");
                                conflictWindow.Close();
                            }
                        }));
                    }
                }
                conflictWindow.Content = Scroll(panel);
                conflictWindow.ShowDialog();
            }
            catch (Exception) { status.Text = T("Не удалось открыть расхождения.", "Could not open conflicting versions."); }
        }

        private void SyncNow()
        {
            if (closed || busy || capture == null) return;
            LocalBoard before;
            ShoppingSession session;
            try
            {
                before = store.Snapshot(); session = capture();
                if (before.Link == null || !before.Link.Enabled || session == null || !session.Matches(before.Link) ||
                    !session.Folder.IsCurrent()) throw new InvalidOperationException();
            }
            catch (Exception)
            {
                status.Text = T("Обмен недоступен. Проверьте подключение облака.", "Sync unavailable. Check the cloud connection.");
                return;
            }
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            busy = true; PaintSync();
            status.Text = T("Обмен с облаком…", "Syncing with cloud…");
            Task.Factory.StartNew(() => JournalLocal.Transfer(new OpenWindowFolder(session.Folder, () => !closed && elapsed.Elapsed < TimeSpan.FromMinutes(3)),
                before.Link), System.Threading.CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default)
                .ContinueWith(task =>
                {
                    // Always observe the exception; only a still-current
                    // window can check the binding and apply the result.
                    bool succeeded = task.Status == TaskStatus.RanToCompletion;
                    if (!succeeded) { var observed = task.Exception; if (observed != null) GC.KeepAlive(observed); }
                    if (closed) return;
                    Dispatcher.BeginInvoke(new Action(delegate {
                        if (closed) return;
                        busy = false;
                        try
                        {
                            if (!succeeded || !session.Folder.IsCurrent()) throw new InvalidOperationException();
                            board = store.ChangeSync(b => JournalLocal.Accept(b, before.Revision, task.Result));
                            int conflicts = task.Result.Projection.Conflicts.Count;
                            status.Text = conflicts == 0 ? T("Списки синхронизированы.", "Lists synced.") :
                                T("Расхождения сохранены: ", "Conflicting versions kept: ") + conflicts;
                            Paint();
                        }
                        catch (Exception) {
                            status.Text = T("Обмен не завершён. Локальные данные сохранены.", "Sync did not finish. Local data was kept.");
                            PaintSync();
                        }
                    }));
                }, TaskScheduler.Default);
        }

        private sealed class OpenWindowFolder : IShoppingFolderV2
        {
            private readonly IShoppingFolderV2 inner;
            private readonly Func<bool> active;
            internal OpenWindowFolder(IShoppingFolderV2 inner, Func<bool> active) { this.inner = inner; this.active = active; }
            public bool IsCurrent() { return active() && inner.IsCurrent(); }
            public string ReadConfirmedParentSpace() { return inner.ReadConfirmedParentSpace(); }
            public void Open(bool allowFolderCreation) { inner.Open(allowFolderCreation); }
            public System.Collections.Generic.IList<string> Inventory() { return inner.Inventory(); }
            public byte[] Read(string name, int maxBytes) { return inner.Read(name, maxBytes); }
            public bool CreateIfAbsent(string name, byte[] body) { return inner.CreateIfAbsent(name, body); }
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
        private void AddOnEnter(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Add();
        }

        private void Add()
        {
            if (Current == null || String.IsNullOrWhiteSpace(entry.Text)) return;
            string id = Current.Id, title = entry.Text, quantity = entryQuantity.Text;
            if (Change(b => b.Lists.Single(x => x.Id == id).Items.Add(new LocalItem {
                Id = PersonalLists.Identity(), Title = PersonalLists.Clean(title, 100, false), Quantity = PersonalLists.Clean(quantity, 40, true) })))
            { entry.Clear(); entryQuantity.Clear(); entry.Focus(); }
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
            if (!confirm(T("Удалить список и все его элементы?", "Delete this list and all its items?"))) return;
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
            PaintSync();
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
            entryQuantity.IsEnabled = current != null;
            if (!board.Lists.Any(l => l.Id == purchaseList && l.Items.Any(x => x.Id == purchaseItem && x.Purchased)))
            { purchaseList = purchaseItem = null; undo.Visibility = Visibility.Collapsed; }
            if (current == null) return;
            rows.Children.Add(new TextBlock { Text = T("Осталось", "Remaining") + " · " + current.Items.Count(x => !x.Purchased), Foreground = muted });
            foreach (var item in current.Items.Where(x => !x.Purchased)) ItemRow(item);
            var purchased = current.Items.Where(x => x.Purchased).ToArray();
            var section = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var clear = Button(T("Очистить выполненное…", "Clear completed…"), delegate {
                if (!confirm(T("Очистить выполненные элементы? Остальные останутся.", "Clear completed items? Remaining items stay."))) return;
                var ids = purchased.Select(x => x.Id).ToArray();
                ChangeCurrent(l => l.Items.RemoveAll(x => x.Purchased && ids.Contains(x.Id)));
            });
            clear.IsEnabled = purchased.Length != 0; Put(section, clear, Dock.Right);
            section.Children.Add(Button((current.Collapsed ? "› " : "⌄ ") + T("Выполнено", "Completed") + " · " + purchased.Length,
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
                { purchaseList = listId; purchaseItem = item.Id; status.Text = T("Отмечено выполненным", "Marked complete"); undo.Visibility = Visibility.Visible; }
            };
            Put(row, box, Dock.Left);
            var menu = Menu(T("Изменить", "Edit"), delegate {
                string value, qty;
                if (Edit(T("Изменить элемент", "Edit item"), item.Title, item.Quantity, out value, out qty))
                    ChangeCurrent(l => { var target = l.Items.Single(x => x.Id == item.Id);
                        target.Title = PersonalLists.Clean(value, 100, false); target.Quantity = PersonalLists.Clean(qty, 40, true); });
            }, delegate { ChangeCurrent(l => l.Items.RemoveAll(x => x.Id == item.Id)); });
            var more = Button("⋯", delegate { }); more.ContextMenu = menu;
            AutomationProperties.SetName(more, T("Действия элемента", "Item actions"));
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
