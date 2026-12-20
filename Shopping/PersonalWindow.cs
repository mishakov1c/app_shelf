// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AppShelf.Shopping
{
    // Detached views only. The runtime must revalidate binding, role and
    // revision on every callback. These callbacks never enter PersonalLists.
    internal sealed class SharedShoppingView
    {
        internal bool Verified { get; set; }
        internal bool Writable { get; set; }
        internal bool ExportAllowed { get; set; }
        internal string Provider { get; set; }
        internal string Folder { get; set; }
        internal int? ParticipantCount { get; set; }
        internal string State { get; set; }
        internal LocalList[] Lists = new LocalList[0];
        internal IDictionary<string, string> Unread = new Dictionary<string, string>();
        internal ISet<string> NewItems = new HashSet<string>();
    }

    internal sealed class SharedShoppingUi
    {
        internal Func<SharedShoppingView> Read { get; set; }
        internal Action<Window> Configure { get; set; }
        internal Action<Window> ManageAccess { get; set; }
        internal Func<SharedShoppingNotices> ReadNotifications { get; set; }
        internal Action<SharedShoppingNotices> SaveNotifications { get; set; }
        internal Action<SharedShoppingView> Sync { get; set; }
        internal Func<SharedShoppingView, string, string> Create { get; set; }
        internal Action<SharedShoppingView, string, Action<LocalList>, string> Edit { get; set; }
        internal Action<SharedShoppingView, string> Delete { get; set; }
        internal Action<SharedShoppingView, string, string, bool> Move { get; set; }
        internal Action<SharedShoppingView, string, string> Observe { get; set; }
        // Move re-reads the personal source by ID and commits atomically/recoverably;
        // it must never silently downgrade into a copy or upload another list.
        internal Action<SharedShoppingView, string> MovePersonal { get; set; }
        internal Action<SharedShoppingView, string> CopyToPersonal { get; set; }
        internal Func<SharedShoppingView, string, bool?> Muted { get; set; }
        internal Action<SharedShoppingView, string, bool> SetMute { get; set; }
        internal event Action Changed;
        internal void Refresh() { var changed = Changed; if (changed != null) changed(); }
    }

    internal sealed class SharedShoppingNotices
    {
        internal bool Enabled = true, Added = true, Edited, Completed, Deleted, ShowNames = true;
    }

    internal sealed class PersonalWindow : Window
    {
        private readonly PersonalLists store;
        private readonly SharedShoppingUi shared;
        private SharedShoppingView sharedView;
        private string selectedShared;
        private readonly HashSet<string> sharedCollapsed = new HashSet<string>();
        private bool showingShared;
        private readonly TextBlock sharedCaption = new TextBlock();
        private bool SharedReady { get { return sharedView != null && sharedView.Verified; } }
        private bool SharedWritable { get { return SharedReady && sharedView.Writable; } }
        private bool SharedItemsEditable { get { return SharedWritable && shared.Edit != null; } }
        private LocalList[] SharedLists { get { return SharedReady && sharedView.Lists != null ? sharedView.Lists : new LocalList[0]; } }
        private readonly bool en;
        private readonly Brush background, sidebar, editorSurface, ink, muted, line, selected, accent, accentInk;
        private readonly TextBlock progressText = new TextBlock();
        private readonly ProgressBar progress = new ProgressBar { Height = 3, Maximum = 1 };
        private readonly DockPanel input = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        private readonly Button listActions;
        private readonly Action<Window> openCloud, prepareDialog;
        private readonly Func<string> providerDisplay;
        private string syncState;
        private DateTime? lastSync;
        private readonly StackPanel lists = new StackPanel(), rows = new StackPanel();
        private readonly TextBox entry = new TextBox { MaxLength = 100, MinHeight = 32 };
        private readonly TextBox entryQuantity = new TextBox { MaxLength = 40, MinHeight = 32, Width = 100, Margin = new Thickness(6, 0, 6, 0) };
        private readonly TextBlock heading = new TextBlock(), status = new TextBlock();
        private readonly Button undo = new Button();
        private readonly Button sync;
        private readonly ControlTemplate buttonTemplate;
        private readonly Func<ShoppingSession> capture;
        private readonly SyncCoordinator coordinator;
        private bool busy;
        private volatile bool closed;
        private LocalBoard board;
        private string purchaseList, purchaseItem;
        private readonly Func<string, bool> confirm;
        private string dragId;
        private Point dragStart;

        internal PersonalWindow(string profile, bool english, bool light, Func<string, bool> confirmation = null,
            Func<ShoppingSession> session = null, SyncCoordinator syncCoordinator = null, Action<Window> cloudSettings = null, Func<string> providerDisplay = null, Action<Window> dialogTheme = null, SharedShoppingUi sharedUi = null)
        {
            en = english; store = new PersonalLists(profile); capture = session; coordinator = syncCoordinator;
            confirm = confirmation ?? Confirm;
            shared = sharedUi;
            openCloud = cloudSettings; this.providerDisplay = providerDisplay; prepareDialog = dialogTheme;
            background = light ? Brush("#F6F7FC") : Brush("#141C29");
            sidebar = light ? Brush("#EEF0F8") : Brush("#192332");
            editorSurface = light ? Brushes.White : Brush("#192332");
            ink = light ? Brush("#192334") : Brush("#F1F5FF");
            muted = light ? Brush("#475872") : Brush("#A6B7D1");
            line = light ? Brush("#CCD8E9") : Brush("#34435A");
            selected = light ? Brush("#E9E2FA") : Brush("#332E48");
            accent = light ? Brush("#6044A6") : Brush("#C39BFA");
            accentInk = light ? Brushes.White : Brush("#221932");
            buttonTemplate = MakeButtonTemplate(light ? Brush("#6044A6") : Brush("#D9BFFF"));
            Title = T("Списки", "Lists");
            Width = 820; Height = 560; MinWidth = 510; MinHeight = 410;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 14;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = background; Foreground = ink;
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(172) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new DockPanel();
            var leftTop = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var newList = IconButton("plus", T("Создать список", "Create list"), NewList);
            AutomationProperties.SetAutomationId(newList, "Shopping.NewList");
            Put(leftTop, newList, Dock.Right);
            leftTop.Children.Add(new TextBlock { Text = T("Личные", "Personal"), FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            Put(left, leftTop, Dock.Top);
            left.Children.Add(Scroll(lists));
            root.Children.Add(new Border { BorderBrush = line, BorderThickness = new Thickness(0, 0, 1, 0),
                Background = sidebar, Padding = new Thickness(9), CornerRadius = new CornerRadius(8, 0, 0, 8),
                Margin = new Thickness(0, 0, 14, 0), Child = left });
            var right = new DockPanel(); Grid.SetColumn(right, 1); root.Children.Add(right);
            var top = new DockPanel();
            listActions = IconButton("menu", T("Действия списка", "List actions"), OpenListActions);
            AutomationProperties.SetAutomationId(listActions, "Shopping.ListMenu");
            Put(top, listActions, Dock.Right);
            sync = IconButton("disabled", T("Синхронизация списков", "List sync"), OpenSyncOptions);
            AutomationProperties.SetAutomationId(sync, "Shopping.Cloud");
            Put(top, sync, Dock.Right);
            if (coordinator != null) coordinator.Changed += SyncChanged;
            if (shared != null) shared.Changed += SharedChanged;
            Closed += delegate {
                closed = true;
                if (coordinator != null) coordinator.Changed -= SyncChanged;
                if (shared != null) shared.Changed -= SharedChanged;
            };
            heading.FontSize = 20; heading.FontWeight = FontWeights.SemiBold;
            heading.TextTrimming = TextTrimming.CharacterEllipsis; heading.VerticalAlignment = VerticalAlignment.Center;
            var stackedTitle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sharedCaption.Foreground = muted; sharedCaption.FontSize = 12;
            stackedTitle.Children.Add(heading); stackedTitle.Children.Add(sharedCaption);
            top.Children.Add(stackedTitle); Put(right, top, Dock.Top);
            var progressPanel = new StackPanel { Margin = new Thickness(0, 7, 0, 8) };
            progressText.Foreground = muted;
            progressText.Margin = new Thickness(0, 0, 0, 5);
            progress.Foreground = light ? Brush("#237364") : Brush("#9ED6C3"); progress.Background = line; progress.BorderThickness = new Thickness(0);
            AutomationProperties.SetAutomationId(progress, "Shopping.Progress");
            progressPanel.Children.Add(progressText); progressPanel.Children.Add(progress);
            Put(right, progressPanel, Dock.Top);
            var add = IconButton("plus", T("Добавить элемент", "Add item"), Add);
            add.Background = accent; add.Foreground = accentInk;
            add.MinWidth = 42; add.MinHeight = 36; add.Margin = new Thickness(0);
            ((System.Windows.Shapes.Path)add.Content).Stroke = accentInk;
            AutomationProperties.SetAutomationId(add, "Shopping.QuickAdd");
            Put(input, add, Dock.Right);
            entryQuantity.Background = Brushes.Transparent; entryQuantity.Foreground = ink; entryQuantity.BorderThickness = new Thickness(0);
            entryQuantity.Margin = new Thickness(0);
            entryQuantity.Padding = new Thickness(7, 4, 7, 4);
            entryQuantity.ToolTip = T("Количество (необязательно)", "Quantity (optional)");
            AutomationProperties.SetName(entryQuantity, (string)entryQuantity.ToolTip);
            AutomationProperties.SetAutomationId(entryQuantity, "Shopping.QuickQuantity");
            entryQuantity.KeyDown += AddOnEnter;
            var quantityInput = ComposerField(entryQuantity, T("Количество", "Quantity"));
            quantityInput.Margin = new Thickness(0, 0, 8, 0);
            Put(input, quantityInput, Dock.Right);
            entry.Background = Brushes.Transparent; entry.Foreground = ink; entry.BorderThickness = new Thickness(0);
            entry.Padding = new Thickness(7, 4, 7, 4);
            AutomationProperties.SetName(entry, T("Название элемента", "Item title"));
            AutomationProperties.SetAutomationId(entry, "Shopping.QuickName");
            entry.KeyDown += AddOnEnter;
            var nameInput = ComposerField(entry, T("Добавить элемент…", "Add an item…"));
            nameInput.Margin = new Thickness(0, 0, 8, 0); input.Children.Add(nameInput);
            Put(right, input, Dock.Bottom);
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
            var layer = new FrameworkElementFactory(typeof(Grid));
            var box = new FrameworkElementFactory(typeof(Border), "Surface");
            box.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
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
            layer.AppendChild(box);
            var outline = new FrameworkElementFactory(typeof(Border), "KeyboardOutline");
            outline.SetValue(UIElement.IsHitTestVisibleProperty, false);
            outline.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            outline.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            outline.SetValue(Border.BorderBrushProperty, focus);
            outline.SetValue(Border.BorderThicknessProperty, new Thickness(2));
            layer.AppendChild(outline);
            template.VisualTree = layer;
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, focus, "Surface"));
            template.Triggers.Add(hover);
            var keyboard = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            keyboard.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "KeyboardOutline"));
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
        private UIElement Hint(TextBox text, string hint, int inset)
        {
            var panel = new Grid();
            panel.Children.Add(text);
            var placeholder = new TextBlock { Text = hint, Foreground = muted, Margin = new Thickness(inset, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            Action refresh = () => placeholder.Visibility = String.IsNullOrEmpty(text.Text) ? Visibility.Visible : Visibility.Collapsed;
            text.TextChanged += delegate { refresh(); };
            refresh(); panel.Children.Add(placeholder); return panel;
        }

        private Border ComposerField(TextBox editor, string placeholder)
        {
            editor.MinHeight = 34;
            var surface = new Border { Background = editorSurface, BorderBrush = line,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Child = Hint(editor, placeholder, 8) };
            editor.IsKeyboardFocusWithinChanged += delegate { surface.BorderBrush = editor.IsKeyboardFocusWithin ? accent : line; };
            return surface;
        }

        private Button IconButton(string type, string name, Action action)
        {
            var button = Button("", action);
            button.Content = DrawListIcon(type, ink);
            button.ToolTip = name; AutomationProperties.SetName(button, name);
            button.BorderThickness = new Thickness(0);
            return button;
        }

        private static FrameworkElement DrawListIcon(string type, Brush stroke)
        {
            string data;
            switch (type)
            {
                case "shared": data = "M 6,4 A 2,2 0 1 0 6,8 A 2,2 0 1 0 6,4 M 12,4 A 2,2 0 1 0 12,8 A 2,2 0 1 0 12,4 M 2,14 C 2,9 10,9 10,14 M 9,10 C 13,9 16,10 16,14"; break;
                case "plus": data = "M 4,9 L 14,9 M 9,4 L 9,14"; break;
                case "list": data = "M 4,3 L 14,3 14,15 4,15 Z M 6,7 L 12,7 M 6,10 L 12,10"; break;
                case "menu": data = "M 9,4 L 9,5 M 9,8.5 L 9,9.5 M 9,13 L 9,14"; break;
                case "drag": data = "M 5,5 L 13,5 M 5,9 L 13,9 M 5,13 L 13,13"; break;
                case "running": data = "M 14,6 A 5,5 0 1 0 13.5,13.5 M 14,3 L 14,7 10,7"; break;
                default:
                    data = "M 5,13 L 4,13 A 3,3 0 0 1 4,7 A 5,5 0 0 1 13,6.5 A 3.5,3.5 0 0 1 14,13 L 12,13";
                    data += type == "done" ? " M 6.5,11.5 L 8.5,13.5 12,9.5" :
                        type == "error" ? " M 9,9 L 9,12 M 9,14 L 9,14.5" :
                        type == "disabled" ? " M 3,3 L 15,15" : " M 6.5,13 L 10.5,13";
                    break;
            }
            return new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Stroke = stroke, StrokeThickness = 1.45,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = 17, Height = 17,
                Stretch = Stretch.None, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        }

        private void PaintSync()
        {
            if (showingShared)
            {
                var state = SharedReady ? sharedView.State : null;
                sync.Content = DrawListIcon(!SharedReady ? "disabled" : state == "running" ? "running" :
                    state == "done" ? "done" : state == "error" ? "error" : "waiting", ink);
                sync.ToolTip = SharedStatus();
                AutomationProperties.SetHelpText(sync, (string)sync.ToolTip);
                sync.IsEnabled = true;
                return;
            }
            bool enabled = board != null && board.Link != null && board.Link.Enabled;
            int pending = enabled ? board.Link.Events.Count(x => !x.Confirmed) : 0;
            bool problem = syncState == "retry" || syncState == "blocked" || syncState == "conflicts";
            bool done = enabled && syncState == "done" && pending == 0;
            sync.Content = DrawListIcon(!enabled ? "disabled" : busy ? "running" : problem ? "error" : done ? "done" : "waiting",
                problem && enabled ? accent : ink);
            sync.IsEnabled = board != null;
            string detail = !enabled ? T("Синхронизация отключена", "Sync is off") :
                busy ? T("Синхронизация выполняется", "Syncing") :
                problem ? SyncMessage(syncState) :
                done ? T("Списки синхронизированы", "Lists synced") : pending > 0 ?
                T("Изменений в очереди: ", "Pending changes: ") + pending :
                T("Ожидает синхронизации", "Waiting for sync");
            sync.ToolTip = detail;
            AutomationProperties.SetHelpText(sync, detail);
        }

        private void OpenSyncOptions()
        {
            if (showingShared) { SharedFolder(); return; }
            if (board == null) return;
            if (capture == null)
            {
                status.Text = T("Данные хранятся на этом устройстве.", "Data stays on this device.");
                return;
            }
            var menu = ThemedMenu(sync);
            var state = new MenuItem { Header = sync.ToolTip, IsEnabled = false };
            menu.Items.Add(state);
            string provider = providerDisplay == null ? null : providerDisplay();
            if (!String.IsNullOrEmpty(provider))
                menu.Items.Add(new MenuItem { Header = T("Облако: ", "Cloud: ") + provider, IsEnabled = false });
            if (lastSync.HasValue && board.Link != null && board.Link.Enabled)
                menu.Items.Add(new MenuItem { Header = T("Последняя синхронизация: ", "Last sync: ") +
                    lastSync.Value.ToString("g"), IsEnabled = false });
            if (openCloud != null)
                AddMenu(menu, T("Настройки облака…", "Cloud settings…"), () => openCloud(this));
            bool enabled = board.Link != null && board.Link.Enabled;
            var change = new MenuItem { Header = enabled ? T("Отключить синхронизацию списков", "Disable list sync") :
                T("Включить синхронизацию списков…", "Enable list sync…") };
            change.Click += delegate {
                if (enabled)
                {
                    try { syncState = null; lastSync = null; board = store.ChangeSync(b => b.Link.Enabled = false); if (coordinator != null) coordinator.Retire(); Paint(); }
                    catch (Exception) { status.Text = T("Не удалось изменить настройку.", "Could not change the setting."); }
                }
                else if (confirm(T("Хранить копию этих списков в отдельной папке подключённого облака? Напоминания не изменятся.",
                    "Keep a copy of these lists in a separate folder of your connected cloud? Reminders will not change.")))
                {
                    try {
                        var selected = capture();
                        if (selected == null || !selected.Folder.IsCurrent()) throw new InvalidOperationException();
                        board = store.ChangeSync(b => JournalLocal.Bind(b, selected.Space, selected.Proof), true);
                        if (coordinator != null) coordinator.Retire();
                        status.Text = T("Синхронизация списков включена.", "List sync enabled.");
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
            menu.Closed += delegate { if (ReferenceEquals(sync.ContextMenu, menu)) sync.ContextMenu = null; };
            sync.ContextMenu = menu;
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
                                if (coordinator != null) coordinator.Request();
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
                ApplyDialogTheme(conflictWindow);
                conflictWindow.Content = Scroll(panel);
                conflictWindow.ShowDialog();
            }
            catch (Exception) { status.Text = T("Не удалось открыть расхождения.", "Could not open conflicting versions."); }
        }

        private void SyncNow() { if (coordinator != null) coordinator.Request(); }

        private void SyncChanged(string state)
        {
            if (closed || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(delegate {
                if (closed) return;
                busy = state == "running";
                syncState = state;
                if (state == "done") lastSync = DateTime.Now;
                try { board = store.Snapshot(); } catch (Exception) { }
                if (state == "done" || state == "conflicts") Paint(); else PaintSync();
                status.Text = "";
            }));
        }

        private string SyncMessage(string state)
        {
            return state == "conflicts" ? T("Есть расхождения. Выберите версию.", "Conflicts need your attention.") :
                state == "blocked" ? T("Синхронизация недоступна. Проверьте подключение облака.", "Sync unavailable. Check the cloud connection.") :
                T("Списки не отправлены. Облако не подтвердило безопасную запись или недоступно.", "Lists not sent. Safe writes were not confirmed or the cloud is unavailable.");
        }
        private LocalList Current { get { if (showingShared) return SharedLists.FirstOrDefault(x => x.Id == selectedShared); return board == null ? null : board.Lists.FirstOrDefault(x => x.Id == board.SelectedId) ?? board.Lists.FirstOrDefault(); } }
        private bool Change(Action<LocalBoard> apply, string moved = null)
        {
            try { board = store.Change(apply, moved); if (coordinator != null && board.Link != null && board.Link.Enabled && board.Link.Events.Any(x => !x.Confirmed)) coordinator.Request(); status.Text = ""; Paint(); return true; }
            catch (Exception) { status.Text = T("Изменение не сохранено. Проверьте ввод или повторите.", "Change not saved. Check the input or retry."); return false; }
        }
        private bool ChangeCurrent(Action<LocalList> change, string moved = null)
        {
            var current = Current;
            return current != null && ChangeFor(current.Id, showingShared, sharedView, change, moved);
        }
        private bool ChangeFor(string id, bool inShared, SharedShoppingView expected, Action<LocalList> change, string moved = null)
        {
            if (!inShared) return Change(b => change(b.Lists.Single(x => x.Id == id)), moved);
            if (shared == null || shared.Edit == null || expected == null || !expected.Verified || !expected.Writable) return false;
            return SharedAction(() => shared.Edit(expected, id, change, moved));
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
            string title = entry.Text, quantity = entryQuantity.Text;
            if (ChangeCurrent(l => l.Items.Add(new LocalItem {
                Id = PersonalLists.Identity(), Title = PersonalLists.Clean(title, 100, false), Quantity = PersonalLists.Clean(quantity, 40, true) })))
            { entry.Clear(); entryQuantity.Clear(); entry.Focus(); }
        }
        private bool Edit(string title, string initial, string amount, out string value, out string quantity, bool create = false)
        {
            var dialog = new Window { Owner = this, Title = title, Width = 370, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = background };
            ApplyDialogTheme(dialog);
            var content = new StackPanel { Margin = new Thickness(14) };
            content.Children.Add(new TextBlock { Text = title, FontSize = 18, Foreground = ink,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
            var name = new TextBox { Text = initial, MaxLength = 100, MinHeight = 32,
                Background = background, Foreground = ink, BorderBrush = line, Padding = new Thickness(7, 4, 7, 4) };
            AutomationProperties.SetName(name, T("Название", "Title"));
            AutomationProperties.SetAutomationId(name, "Shopping.DialogName");
            content.Children.Add(Hint(name, T("Введите название", "Enter a title"), 8));
            var qty = new TextBox { Text = amount ?? "", MaxLength = 40, Background = background, Foreground = ink, BorderBrush = line, Margin = new Thickness(0, 5, 0, 0) };
            if (amount != null)
            {
                content.Children.Add(new TextBlock { Text = T("Количество (необязательно)", "Quantity (optional)"), Foreground = ink });
                content.Children.Add(qty);
            }
            var save = Button(create ? T("Создать", "Create") : T("Сохранить", "Save"), delegate { if (!String.IsNullOrWhiteSpace(name.Text)) dialog.DialogResult = true; });
            AutomationProperties.SetAutomationId(save, "Shopping.DialogAccept");
            save.IsDefault = true;
            var cancel = Button(T("Отмена", "Cancel"), delegate { dialog.Close(); }); cancel.IsCancel = true;
            AutomationProperties.SetAutomationId(cancel, "Shopping.DialogCancel");
            content.Children.Add(DialogButtons(cancel, save));
            dialog.Content = content; dialog.Loaded += delegate { name.Focus(); name.SelectAll(); };
            bool accepted = dialog.ShowDialog() == true;
            value = name.Text; quantity = qty.Text; return accepted;
        }
        private void NewList()
        {
            string title, unused;
            if (Edit(T("Новый список", "New list"), "", null, out title, out unused, true))
            {
                if (showingShared) ClearComposer();
                showingShared = false;
                Change(b => { var l = new LocalList { Id = PersonalLists.Identity(), Title = PersonalLists.Clean(title, 100, false) };
                    b.Lists.Add(l); b.SelectedId = l.Id; });
            }
        }
        private void ConfirmDeleteList(LocalList list)
        {
            if (!confirm(T("Удалить список и все его элементы?", "Delete this list and all its items?"))) return;
            Change(b => { b.Lists.RemoveAll(x => x.Id == list.Id);
                if (b.SelectedId == list.Id) b.SelectedId = b.Lists.Select(x => x.Id).FirstOrDefault(); });
        }
        private void ApplyDialogTheme(Window dialog)
        {
            if (prepareDialog != null) prepareDialog(dialog);
            dialog.ShowInTaskbar = false;
            dialog.Background = background;
            dialog.Foreground = ink;
            dialog.FontFamily = FontFamily;
            dialog.FontSize = FontSize;
        }

        private StackPanel DialogButtons(Button cancel, Button primary)
        {
            primary.Background = accent; primary.Foreground = accentInk; primary.BorderBrush = accent;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(cancel); buttons.Children.Add(primary); return buttons;
        }

        private bool Confirm(string message)
        {
            var dialog = new Window { Owner = this, Title = Title, ShowInTaskbar = false, Width = 370,
                SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Background = background, Foreground = ink,
                FontFamily = FontFamily, FontSize = FontSize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            ApplyDialogTheme(dialog);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
            var cancel = Button(T("Отмена", "Cancel"), () => dialog.Close());
            var yes = Button(T("Подтвердить", "Confirm"), () => dialog.DialogResult = true);
            cancel.IsCancel = true; cancel.IsDefault = true;
            AutomationProperties.SetAutomationId(cancel, "Shopping.DialogCancel");
            AutomationProperties.SetAutomationId(yes, "Shopping.DialogAccept");
            panel.Children.Add(DialogButtons(cancel, yes));
            dialog.Content = panel;
            return dialog.ShowDialog() == true;
        }

        private ContextMenu ThemedMenu(FrameworkElement target = null)
        {
            var menu = new ContextMenu { PlacementTarget = target, Background = background, Foreground = ink,
                BorderBrush = line, BorderThickness = new Thickness(1), FontFamily = FontFamily, FontSize = FontSize };
            var style = new Style(typeof(MenuItem));
            style.Setters.Add(new Setter(Control.ForegroundProperty, ink));
            var hover = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BackgroundProperty, selected)); style.Triggers.Add(hover);
            menu.Resources[typeof(MenuItem)] = style;
            return menu;
        }

        private MenuItem AddMenu(ContextMenu menu, string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += delegate { action(); }; menu.Items.Add(item); return item;
        }

        private void Rename(LocalList list, bool inShared = false, SharedShoppingView expected = null)
        {
            string value, unused;
            if (Edit(T("Переименовать список", "Rename list"), list.Title, null, out value, out unused))
                ChangeFor(list.Id, inShared, expected, x => x.Title = PersonalLists.Clean(value, 100, false));
        }

        private ContextMenu ListMenu(LocalList current, bool inShared, FrameworkElement target = null)
        {
            var menu = ThemedMenu(target);
            var expected = sharedView;
            bool editable = !inShared || SharedItemsEditable;
            string label = current.Title.Length > 38 ? current.Title.Substring(0, 38) + "…" : current.Title;
            menu.Items.Add(new MenuItem { Header = label, IsEnabled = false });
            menu.Items.Add(new Separator());
            AddMenu(menu, T("Переименовать…", "Rename…"), () => Rename(current, inShared, expected)).IsEnabled = editable;
            if (!inShared)
            {
                AddMenu(menu, T("Создать копию", "Make a copy"), () => CopyPersonal(current.Id));
                if (SharedWritable && shared.MovePersonal != null)
                    AddMenu(menu, T("Сделать общим…", "Make shared…"), delegate {
                        if (confirm(T("Содержимое станет доступно участникам общей папки. Продолжить?",
                            "Members of the shared folder will see this list. Continue?")))
                            SharedAction(() => shared.MovePersonal(expected, current.Id));
                    });
            }
            else
            {
                if (SharedReady && expected.ExportAllowed && shared.CopyToPersonal != null)
                    AddMenu(menu, T("Создать личную копию", "Make a personal copy"),
                        () => SharedAction(() => shared.CopyToPersonal(expected, current.Id)));
                bool? mutedState = null;
                if (shared.Muted != null && shared.SetMute != null)
                    try { mutedState = shared.Muted(expected, current.Id); }
                    catch (Exception) { }
                if (mutedState.HasValue)
                    AddMenu(menu, mutedState.Value ? T("Включить уведомления", "Unmute notifications") :
                        T("Отключить уведомления", "Mute notifications"),
                        () => SharedAction(() => shared.SetMute(expected, current.Id, !mutedState.Value)));
            }
            var ids = current.Items.Where(x => x.Purchased).Select(x => x.Id).ToArray();
            AddMenu(menu, T("Очистить выполненные…", "Clear completed…"), delegate {
                if (confirm(T("Очистить выполненные элементы? Остальные останутся.", "Clear completed items? Remaining items stay.")))
                    ChangeFor(current.Id, inShared, expected, l => l.Items.RemoveAll(x => x.Purchased && ids.Contains(x.Id)));
            }).IsEnabled = editable && ids.Length > 0;
            menu.Items.Add(new Separator());
            AddMenu(menu, T("Удалить список…", "Delete list…"), delegate {
                if (!inShared) { ConfirmDeleteList(current); return; }
                if (confirm(T("Удалить общий список для всех участников?", "Delete this shared list for all members?")))
                    SharedAction(() => shared.Delete(expected, current.Id));
            }).IsEnabled = !inShared || (SharedWritable && shared.Delete != null);
            return menu;
        }

        private void OpenListActions()
        {
            var current = Current;
            if (current == null) return;
            var menu = ListMenu(current, showingShared, listActions);
            menu.Closed += delegate { if (ReferenceEquals(listActions.ContextMenu, menu)) listActions.ContextMenu = null; };
            listActions.ContextMenu = menu;
            menu.IsOpen = true;
        }

        private ContextMenu Menu(string edit, Action change, Action remove)
        {
            var m = ThemedMenu();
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
            if (shared != null && shared.Read != null)
            {
                try { sharedView = shared.Read(); }
                catch (Exception) { sharedView = null; }
            }
            PaintSync();
            lists.Children.Clear(); rows.Children.Clear(); var current = Current;
            foreach (var list in board.Lists) ListRow(list, current, false);

            if (board.Lists.Count != 0)
                lists.Children.Add(new Border { BorderBrush = line, BorderThickness = new Thickness(0, 0, 0, 1),
                    Margin = new Thickness(0, 8, 0, 6), IsHitTestVisible = false });
            var group = new DockPanel { Margin = new Thickness(0, 2, 0, 3) };
            var add = IconButton("plus", T("Создать общий список", "Create shared list"), NewSharedList);
            AutomationProperties.SetAutomationId(add, "Shopping.NewSharedList");
            add.IsEnabled = SharedWritable && shared.Create != null;
            Put(group, add, Dock.Right);
            var folder = IconButton("shared", T("Общая папка", "Shared folder"), SharedFolder);
            AutomationProperties.SetAutomationId(folder, "Shopping.SharedFolder");
            Put(group, folder, Dock.Right);
            if (SharedReady && SharedLists.Any(l => sharedView.Unread.ContainsKey(l.Id)))
                Put(group, Unread("Shopping.SharedUnread"), Dock.Right);
            group.Children.Add(new TextBlock { Text = T("Общие", "Shared"), FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            lists.Children.Add(group);
            foreach (var list in SharedLists) ListRow(list, current, true);
            if (SharedLists.Length == 0)
                lists.Children.Add(new TextBlock { Text = SharedReady ? T("Нет общих списков", "No shared lists") : SharedStatus(),
                    FontSize = 12, Foreground = muted, TextWrapping = TextWrapping.Wrap });

            heading.Text = current == null ? (showingShared ? T("Общие списки", "Shared lists") : "") : current.Title;
            sharedCaption.Visibility = showingShared && current != null ? Visibility.Visible : Visibility.Collapsed;
            sharedCaption.Text = T("Общий список", "Shared list");
            if (showingShared && SharedReady && sharedView.ParticipantCount.GetValueOrDefault() > 0)
                sharedCaption.Text += " · " + Participants(sharedView.ParticipantCount.Value);
            heading.ToolTip = heading.Text;
            input.Visibility = current == null || (showingShared && !SharedItemsEditable) ? Visibility.Collapsed : Visibility.Visible;
            listActions.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
            progressText.Visibility = progress.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
            if (showingShared) undo.Visibility = Visibility.Collapsed;
            else if (purchaseList != null && purchaseItem != null) undo.Visibility = Visibility.Visible;
            if (!board.Lists.Any(l => l.Id == purchaseList && l.Items.Any(x => x.Id == purchaseItem && x.Purchased)))
            { purchaseList = purchaseItem = null; undo.Visibility = Visibility.Collapsed; }
            if (current == null)
            {
                rows.Children.Add(new TextBlock { Text = showingShared ? SharedStatus() : T("У вас пока нет списков", "No lists yet"),
                    Foreground = muted, Margin = new Thickness(0, 24, 0, 8) });
                var create = Button(showingShared ? T("Общая папка", "Shared folder") :
                    T("Создать список", "Create list"), showingShared ? (Action)SharedFolder : NewList);
                create.Background = accent; create.Foreground = accentInk; create.HorizontalAlignment = HorizontalAlignment.Left;
                rows.Children.Add(create); return;
            }
            var purchased = current.Items.Where(x => x.Purchased).ToArray();
            int total = current.Items.Count;
            progressText.Text = en ? "Completed " + purchased.Length + " of " + total :
                "Выполнено " + purchased.Length + " из " + total;
            progress.Maximum = Math.Max(1, total); progress.Value = purchased.Length;
            if (total == 0)
                rows.Children.Add(new TextBlock { Text = T("Список пуст", "List is empty"),
                    Foreground = muted, Margin = new Thickness(0, 12, 0, 0) });
            foreach (var item in current.Items.Where(x => !x.Purchased)) ItemRow(item);
            if (purchased.Length == 0) return;
            bool collapsed = showingShared ? sharedCollapsed.Contains(current.Id) : current.Collapsed;
            var section = Button((collapsed ? "› " : "⌄ ") + T("Выполненные", "Completed") + " (" + purchased.Length + ")",
                delegate { if (showingShared) { if (!sharedCollapsed.Add(current.Id)) sharedCollapsed.Remove(current.Id); Paint(); }
                    else ChangeCurrent(x => x.Collapsed = !x.Collapsed); });
            AutomationProperties.SetAutomationId(section, "Shopping.Completed");
            section.HorizontalAlignment = HorizontalAlignment.Left; section.BorderThickness = new Thickness(0);
            section.Foreground = muted; section.Margin = new Thickness(0, 8, 0, 2);
            rows.Children.Add(section);
            if (!collapsed) foreach (var item in purchased) ItemRow(item);
        }
        private void SharedChanged()
        {
            if (!closed && !Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(delegate { if (!closed && board != null) Paint(); }));
        }
        private bool SharedAction(Action action)
        {
            try { action(); status.Text = ""; Paint(); return true; }
            catch (Exception)
            {
                Paint();
                status.Text = T("Действие недоступно. Проверьте общую папку.", "Action unavailable. Check the shared folder.");
                return false;
            }
        }
        private string SharedStatus()
        {
            if (!SharedReady) return T("Общая папка не подключена", "No shared folder connected");
            return sharedView.State == "running" ? T("Синхронизация выполняется", "Syncing") :
                sharedView.State == "done" ? T("Общие списки синхронизированы", "Shared lists synced") :
                sharedView.State == "error" ? T("Не удалось синхронизировать общие списки", "Could not sync shared lists") :
                T("Ожидает синхронизации", "Waiting for sync");
        }
        private void ClearComposer()
        {
            entry.Clear(); entryQuantity.Clear();
        }
        private FrameworkElement Unread(string id)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = accent,
                Margin = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(dot, id);
            AutomationProperties.SetName(dot, T("Непросмотренные изменения", "Unread changes"));
            return dot;
        }
        private string Participants(int n)
        {
            if (en) return n + (n == 1 ? " participant" : " participants");
            int tens = n % 100, ones = n % 10;
            return n + (tens >= 11 && tens <= 14 ? " участников" : ones == 1 ? " участник" :
                ones >= 2 && ones <= 4 ? " участника" : " участников");
        }
        private void ListRow(LocalList list, LocalList current, bool inShared)
        {
            var expected = sharedView;
            string observed = null;
            bool unread = inShared && expected.Unread.TryGetValue(list.Id, out observed);
            var button = Button(list.Title, delegate {
                if (inShared != showingShared || current == null || current.Id != list.Id) ClearComposer();
                showingShared = inShared;
                if (inShared)
                {
                    selectedShared = list.Id;
                    if (unread && shared.Observe != null)
                        SharedAction(() => shared.Observe(expected, list.Id, observed));
                    else Paint();
                }
                else Change(b => b.SelectedId = list.Id);
            });
            button.Background = ReferenceEquals(list, current) ? selected : sidebar;
            var content = new DockPanel();
            Put(content, DrawListIcon(inShared ? "shared" : "list", muted), Dock.Left);
            Put(content, new TextBlock { Text = list.Items.Count(x => x.Purchased) + "/" + list.Items.Count,
                Foreground = muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center }, Dock.Right);
            if (unread) Put(content, Unread("Shopping.SharedListUnread"), Dock.Right);
            content.Children.Add(new TextBlock { Text = list.Title, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
            button.Content = content; button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.BorderThickness = new Thickness(0); button.ToolTip = list.Title;
            AutomationProperties.SetName(button, list.Title + (unread ? T(", новые изменения", ", unread changes") : ""));
            if (inShared) AutomationProperties.SetAutomationId(button, "Shopping.SharedList." + list.Id);
            button.ContextMenu = ListMenu(list, inShared, button);
            if (!inShared)
                Drag(button, "list", list.Id, (source, after) => Change(b => PersonalLists.Move(b.Lists,
                    b.Lists.FirstOrDefault(x => x.Id == source), b.Lists.FirstOrDefault(x => x.Id == list.Id), after), source));
            else if (expected.Writable && shared.Move != null)
                Drag(button, "shared-list", list.Id, (source, after) => SharedAction(() => shared.Move(expected, source, list.Id, after)));
            lists.Children.Add(button);
        }
        private void NewSharedList()
        {
            var expected = sharedView;
            if (!SharedWritable || shared.Create == null) return;
            string title, unused;
            if (!Edit(T("Новый общий список", "New shared list"), "", null, out title, out unused, true)) return;
            SharedAction(delegate {
                selectedShared = shared.Create(expected, PersonalLists.Clean(title, 100, false));
                showingShared = true; ClearComposer();
            });
        }
        private void CopyPersonal(string id)
        {
            showingShared = false; ClearComposer();
            Change(b => {
                var source = b.Lists.Single(x => x.Id == id);
                string suffix = T(" (копия)", " (copy)");
                var copy = new LocalList { Id = PersonalLists.Identity(),
                    Title = source.Title.Substring(0, Math.Min(source.Title.Length, 100 - suffix.Length)) + suffix };
                foreach (var item in source.Items)
                    copy.Items.Add(new LocalItem { Id = PersonalLists.Identity(), Title = item.Title,
                        Quantity = item.Quantity, Purchased = item.Purchased });
                b.Lists.Add(copy); b.SelectedId = copy.Id;
            });
        }
        private void SharedFolder()
        {
            var expected = sharedView;
            var dialog = new Window { Title = T("Совместная синхронизация", "Shared list sync"), Owner = this, Width = 390,
                SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            ApplyDialogTheme(dialog);
            var panel = new StackPanel { Margin = new Thickness(16) };
            AutomationProperties.SetAutomationId(panel, "Shopping.SharedFolderPanel");
            panel.Children.Add(new TextBlock { Text = dialog.Title, FontWeight = FontWeights.SemiBold, FontSize = 18 });
            panel.Children.Add(new TextBlock { Text = SharedStatus(), Foreground = muted, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 8) });
            if (SharedReady)
            {
                if (!String.IsNullOrWhiteSpace(expected.Provider))
                    panel.Children.Add(new TextBlock { Text = T("Облачное хранилище: ", "Cloud: ") + expected.Provider, TextWrapping = TextWrapping.Wrap });
                if (!String.IsNullOrWhiteSpace(expected.Folder))
                    panel.Children.Add(new TextBlock { Text = T("Общая папка: ", "Shared folder: ") + expected.Folder, TextWrapping = TextWrapping.Wrap });
                if (expected.ParticipantCount.GetValueOrDefault() > 0)
                    panel.Children.Add(new TextBlock { Text = Participants(expected.ParticipantCount.Value) });
                if (shared.ManageAccess != null)
                    panel.Children.Add(Button(T("Управление доступом…", "Manage access…"), () => SharedAction(() => shared.ManageAccess(dialog))));
                if (shared.Sync != null)
                    panel.Children.Add(Button(T("Синхронизировать", "Sync now"), () => SharedAction(() => shared.Sync(expected))));
            }
            if (shared != null && shared.Configure != null)
                panel.Children.Add(Button(SharedReady ? T("Настроить общую папку…", "Set up shared folder…") :
                    T("Проверить вдвоём · Mail.ru", "Check with a partner · Mail.ru"), () => SharedAction(() => shared.Configure(dialog))));
            if (shared != null && shared.ReadNotifications != null && shared.SaveNotifications != null)
            {
                var settings = Button(T("Настройки уведомлений…", "Notification settings…"), () => NoticeSettings(dialog));
                AutomationProperties.SetAutomationId(settings, "Shopping.SharedNotifications");
                panel.Children.Add(settings);
            }
            var close = Button(T("Закрыть", "Close"), dialog.Close); close.IsCancel = true;
            AutomationProperties.SetAutomationId(close, "Shopping.SharedFolderClose");
            panel.Children.Add(close); dialog.Content = panel; dialog.ShowDialog();
        }

        private CheckBox NoticeOption(StackPanel panel, string title, string id, bool value)
        {
            var box = new CheckBox { Content = title, Foreground = ink, IsChecked = value,
                Margin = new Thickness(0, 5, 0, 4), MinHeight = 22 };
            AutomationProperties.SetAutomationId(box, "Shopping.SharedNotice." + id);
            panel.Children.Add(box); return box;
        }

        private void NoticeSettings(Window owner)
        {
            SharedShoppingNotices current;
            try { current = shared.ReadNotifications(); }
            catch (Exception) { current = null; }
            if (current == null) return;
            var title = T("Уведомления об общих списках", "Shared list notifications");
            var dialog = new Window { Title = title, Owner = owner, Width = 420, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            ApplyDialogTheme(dialog);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 18,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            var enabled = NoticeOption(panel, T("Получать уведомления", "Receive notifications"), "Enabled", current.Enabled);
            var added = NoticeOption(panel, T("Добавление новых элементов", "New items"), "Added", current.Added);
            var edited = NoticeOption(panel, T("Редактирование элементов", "Item edits"), "Edited", current.Edited);
            var completed = NoticeOption(panel, T("Отметки выполнения", "Completion changes"), "Completed", current.Completed);
            var deleted = NoticeOption(panel, T("Удаление элементов", "Item removals"), "Deleted", current.Deleted);
            var names = NoticeOption(panel, T("Показывать названия элементов", "Show item names"), "ShowNames", current.ShowNames);
            var note = new TextBlock { Foreground = muted, TextWrapping = TextWrapping.Wrap,
                Text = T("Эти настройки не отключают синхронизацию и отметки новых изменений.",
                    "These settings do not disable sync or unread indicators.") };
            panel.Children.Add(note);
            var accept = Button(T("Сохранить", "Save"), delegate {
                try
                {
                    shared.SaveNotifications(new SharedShoppingNotices { Enabled = enabled.IsChecked == true,
                        Added = added.IsChecked == true, Edited = edited.IsChecked == true,
                        Completed = completed.IsChecked == true, Deleted = deleted.IsChecked == true, ShowNames = names.IsChecked == true });
                    dialog.DialogResult = true;
                }
                catch (Exception)
                {
                    note.Text = T("Не удалось сохранить настройки.", "Could not save settings.");
                }
            });
            var cancel = Button(T("Отмена", "Cancel"), dialog.Close); cancel.IsCancel = true;
            accept.IsDefault = true;
            panel.Children.Add(DialogButtons(cancel, accept)); dialog.Content = panel; dialog.ShowDialog();
        }

        private ControlTemplate CompletionTemplate()
        {
            var t = new ControlTemplate(typeof(CheckBox));
            var hit = new FrameworkElementFactory(typeof(Border));
            hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var disc = new FrameworkElementFactory(typeof(Border), "Disc");
            disc.SetValue(Border.WidthProperty, 16.0); disc.SetValue(Border.HeightProperty, 16.0);
            disc.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            disc.SetValue(Border.BorderThicknessProperty, new Thickness(1.5));
            disc.SetValue(Border.BorderBrushProperty, muted);
            var tick = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path), "Tick");
            tick.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M 2,5 L 5,8 10,2"));
            tick.SetValue(System.Windows.Shapes.Path.StrokeProperty, accentInk);
            tick.SetValue(System.Windows.Shapes.Path.StrokeThicknessProperty, 1.5);
            tick.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            tick.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tick.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            disc.AppendChild(tick); hit.AppendChild(disc); t.VisualTree = hit;
            var on = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
            on.Setters.Add(new Setter(Border.BackgroundProperty, accent, "Disc"));
            on.Setters.Add(new Setter(Border.BorderBrushProperty, accent, "Disc"));
            on.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "Tick"));
            var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BorderBrushProperty, ink, "Disc"));
            t.Triggers.Add(on); t.Triggers.Add(focus);
            return t;
        }

        private void ItemRow(LocalItem item)
        {
            var row = new DockPanel { MinHeight = 32, Background = Brushes.Transparent };
            bool inShared = showingShared;
            var expected = sharedView;
            string listId = Current.Id;
            bool editable = !inShared || SharedItemsEditable;
            if (inShared && expected.NewItems.Contains(item.Id))
                Put(row, Unread("Shopping.SharedItemUnread"), Dock.Left);
            var box = new CheckBox { IsEnabled = editable, IsChecked = item.Purchased, Width = 32, Height = 32, Template = CompletionTemplate(), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            AutomationProperties.SetName(box, item.Title);
            box.Click += delegate {
                bool changed = ChangeFor(listId, inShared, expected, l => l.Items.Single(x => x.Id == item.Id).Purchased = box.IsChecked == true);
                if (!changed) box.IsChecked = item.Purchased;
                if (!inShared && changed && box.IsChecked == true)
                { purchaseList = listId; purchaseItem = item.Id; status.Text = T("Отмечено выполненным", "Marked complete"); undo.Visibility = Visibility.Visible; }
            };
            Put(row, box, Dock.Left);
            var menu = Menu(T("Изменить", "Edit"), delegate {
                string value, qty;
                if (Edit(T("Изменить элемент", "Edit item"), item.Title, item.Quantity, out value, out qty))
                    ChangeFor(listId, inShared, expected, l => { var target = l.Items.Single(x => x.Id == item.Id);
                        target.Title = PersonalLists.Clean(value, 100, false); target.Quantity = PersonalLists.Clean(qty, 40, true); });
            }, delegate { ChangeFor(listId, inShared, expected, l => l.Items.RemoveAll(x => x.Id == item.Id)); });
            AutomationProperties.SetAutomationId(row, "Shopping.ItemRow");
            if (editable) row.ContextMenu = menu;
            var grip = new Border { Child = DrawListIcon("drag", muted), Cursor = Cursors.SizeNS,
                Padding = new Thickness(6, 0, 4, 0), Background = Brushes.Transparent,
                ToolTip = T("Перетащить элемент", "Drag item") };
            if (editable) Put(row, grip, Dock.Right);
            if (!String.IsNullOrEmpty(item.Quantity))
                Put(row, new TextBlock { Text = item.Quantity, Foreground = muted, MaxWidth = 130,
                    TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 8, 0),
                    TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }, Dock.Right);
            row.Children.Add(new TextBlock { Text = item.Title, Foreground = item.Purchased ? muted : ink,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                ToolTip = item.Title, TextDecorations = item.Purchased ? TextDecorations.Strikethrough : null });
            if (editable) Drag(row, inShared ? "shared-item" : "item", item.Id, (source, after) => ChangeFor(listId, inShared, expected, l => {
                var from = l.Items.FirstOrDefault(x => x.Id == source);
                var to = l.Items.FirstOrDefault(x => x.Id == item.Id);
                if (from != null && to != null && from.Purchased == to.Purchased) PersonalLists.Move(l.Items, from, to, after);
            }, source));
            var border = new Border { CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Child = row };
            row.MouseEnter += delegate { border.Background = selected; };
            row.MouseLeave += delegate { border.Background = Brushes.Transparent; };
            rows.Children.Add(border);
            rows.Children.Add(new Border { BorderBrush = line, BorderThickness = new Thickness(0, 0, 0, 1),
                IsHitTestVisible = false });
        }
    }
}
