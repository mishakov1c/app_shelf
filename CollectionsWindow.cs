// Collections workspace: separate from the launcher and from reminder scheduling.
// This is the first functional slice. JSON import, cover management and full-backup integration
// are deliberately separate slices before the Collections module is released.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32;
using System.Windows;
// Ordinary messages follow AppShelf's dark dialog; no native startup errors here.
using MessageBox = AppShelf.AppDialog;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AppShelf
{
    internal sealed class CollectionsWindow : Window
    {
        private CollectionDocument _document;
        private bool _canSave;
        private bool _refreshing;
        private string _selectedCollectionId;
        private string _selectedEntryId;
        private string _lastRandomEntryId;
        private readonly Random _random = new Random();
        private ListBox _collectionsList;
        private ListBox _entriesList;
        private TextBox _search;
        private TextBox _tags;
        private StackPanel _details;
        private TextBlock _entryHeading;
        private TextBlock _hint;
        private Button _addEntry;


        private MenuItem _exportCollections;

        private MenuItem _editEntry;
        private MenuItem _deleteEntry;
        private Button _choose;
        private Button _confirm;

        private static string TemplateIcon(string key)
        {
            switch (key)
            {
                case "recipes": return "utensils";
                case "movies": return "film";
                case "games": return "gamepad-2";
                case "places": return "map-pin";
                case "books": return "book-open";
                case "activities": return "lightbulb";
                case "shopping": return "shopping-cart";
                case "wishlist": return "gift";
                default: return "folder";
            }
        }

        private static UIElement CollectionIconLabel(string icon, string title)
        {
            DockPanel row = new DockPanel();
            UIElement vector;
            try { vector = LucideIcons.Icon(icon, 15, FluentUi.Secondary); }
            catch (ArgumentException) { vector = LucideIcons.Icon("folder-plus", 15, FluentUi.Secondary); }
            DockPanel.SetDock(vector, Dock.Left);
            row.Children.Add(vector);
            var caption = Label(title, 12, FluentUi.Foreground);
            caption.Margin = new Thickness(7, 0, 0, 0);
            row.Children.Add(caption);
            System.Windows.Automation.AutomationProperties.SetName(row, title);
            return row;
        }

        private static TextBlock Label(string text, double size, Brush color)
        {
            return new TextBlock
            {
                Text = text, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private static Button ActionButton(string label, bool primary)
        {
            return new Button
            {
                Content = label, MinHeight = 34, Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand,
                Foreground = primary ? FluentUi.Background : FluentUi.Foreground,
                Background = primary ? FluentUi.Accent : FluentUi.SurfaceRaised,
                BorderBrush = primary ? FluentUi.Accent : FluentUi.BorderColor,
                BorderThickness = new Thickness(1)
            };
        }

        private static Border Card(UIElement content)
        {
            return new Border
            {
                Background = FluentUi.Surface, CornerRadius = new CornerRadius(12),
                BorderBrush = FluentUi.BorderColor, BorderThickness = new Thickness(1),
                Padding = new Thickness(13), Child = content
            };
        }

        private static TextBox Input(string value, bool multiline)
        {
            TextBox box = new TextBox
            {
                Text = value ?? "", MinHeight = multiline ? 90 : 34,
                Padding = new Thickness(9, 6, 9, 6),
                VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                AcceptsReturn = multiline, VerticalScrollBarVisibility =
                    multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled
            };
            return box;
        }

        private static void FormRow(StackPanel panel, string caption, UIElement input)
        {
            TextBlock label = Label(caption, 12, FluentUi.Secondary);
            label.Margin = new Thickness(0, 8, 0, 5);
            panel.Children.Add(label);
            panel.Children.Add(input);
        }

        private static Window Dialog(Window owner, string title, double width, double height)
        {
            Window dialog = new Window
            {
                Title = "AppShelf — " + title, Owner = owner, Width = width, Height = height,
                MinWidth = 390, MinHeight = 320,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            FluentUi.PrepareWindow(dialog);
            FluentUi.StyleReminderInputs(dialog);
            dialog.Background = FluentUi.Background;
            dialog.FontFamily = new FontFamily("Segoe UI");
            dialog.Foreground = FluentUi.Foreground;
            return dialog;
        }

        public CollectionsWindow(Window owner)
        {
            Owner = owner;
            Title = UiLanguage.T("AppShelf — Подборки", "AppShelf — Collections");
            Width = 1080; Height = 700;
            MinWidth = 760; MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = FluentUi.Background;
            Foreground = FluentUi.Foreground;
            FontFamily = new FontFamily("Segoe UI");
            FluentUi.PrepareWindow(this);
            FluentUi.StyleReminderInputs(this);

            string warning;
            _document = CollectionStore.Load(out warning, out _canSave);
            BuildLayout();
            RefreshCollections();
            if (!String.IsNullOrWhiteSpace(warning))
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    MessageBox.Show(this, warning, UiLanguage.T("AppShelf — подборки", "AppShelf — Collections"),
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }));
        }

        private static string ColumnLayoutPath
        {
            get { return Path.Combine(CollectionStore.DirectoryPath, "columns-v1.txt"); }
        }

        private static void RestoreColumnLayout(Grid grid, double availableWidth)
        {
            try
            {
                if (!File.Exists(ColumnLayoutPath) || new FileInfo(ColumnLayoutPath).Length > 80) return;
                string[] fields = File.ReadAllText(ColumnLayoutPath).Split(';');
                double left, right;
                if (fields.Length != 2 ||
                    !Double.TryParse(fields[0], NumberStyles.Number, CultureInfo.InvariantCulture, out left) ||
                    !Double.TryParse(fields[1], NumberStyles.Number, CultureInfo.InvariantCulture, out right) ||
                    left < 155 || right < 235 || left > 600 || right > 600) return;
                grid.ColumnDefinitions[0].Width = new GridLength(Math.Min(left, Math.Max(155, availableWidth - 479)));
                grid.ColumnDefinitions[4].Width = new GridLength(Math.Min(right, Math.Max(235,
                    availableWidth - grid.ColumnDefinitions[0].Width.Value - 244)));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void SaveColumnLayout(Grid grid)
        {
            string temporary = null;
            try
            {
                Directory.CreateDirectory(CollectionStore.DirectoryPath);
                temporary = ColumnLayoutPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                double left = Math.Min(600, grid.ColumnDefinitions[0].ActualWidth);
                double right = Math.Min(600, grid.ColumnDefinitions[4].ActualWidth);
                File.WriteAllText(temporary, left.ToString("0.###", CultureInfo.InvariantCulture) +
                    ";" + right.ToString("0.###", CultureInfo.InvariantCulture));
                if (File.Exists(ColumnLayoutPath)) File.Replace(temporary, ColumnLayoutPath, null);
                else File.Move(temporary, ColumnLayoutPath);
            }
            catch (IOException error) { ConfigStore.Log(error); }
            catch (UnauthorizedAccessException error) { ConfigStore.Log(error); }
            finally
            {
                if (temporary != null)
                    try { if (File.Exists(temporary)) File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }
        }

        private void BuildLayout()
        {
            DockPanel root = new DockPanel { Margin = new Thickness(18) };
            Content = root;
            StackPanel heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(heading, Dock.Top);
            root.Children.Add(heading);
            TextBlock title = Label(UiLanguage.T("Подборки", "Collections"), 24, FluentUi.Foreground);
            title.FontWeight = FontWeights.Bold;
            heading.Children.Add(title);
            _hint = Label(UiLanguage.T("Собственные коллекции без предустановленных записей · все данные хранятся локально", "Personal collections with no preloaded entries · all data is stored locally"), 12,
                FluentUi.Secondary);
            _hint.Margin = new Thickness(0, 3, 0, 0);
            heading.Children.Add(_hint);

            Grid workspace = new Grid();
            workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220), MinWidth = 155 });
            workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
            workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 230 });
            workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
            workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(310), MinWidth = 235 });
            RestoreColumnLayout(workspace, Width - 56);
            root.Children.Add(workspace);
            foreach (int column in new int[] { 1, 3 })
            {
                var splitter = new GridSplitter
                {
                    Width = 7, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                    Background = FluentUi.Background, ShowsPreview = true, Cursor = Cursors.SizeWE
                };
                if (_canSave) splitter.DragCompleted += delegate { SaveColumnLayout(workspace); };
                Grid.SetColumn(splitter, column);
                workspace.Children.Add(splitter);
            }

            DockPanel sidebar = new DockPanel();
            Border left = Card(sidebar);

            Grid.SetColumn(left, 0);
            workspace.Children.Add(left);
            StackPanel sidebarHeader = new StackPanel();
            DockPanel.SetDock(sidebarHeader, Dock.Top);
            sidebar.Children.Add(sidebarHeader);
            TextBlock collectionsTitle = Label(UiLanguage.T("МОИ ПОДБОРКИ", "MY COLLECTIONS"), 12, FluentUi.Accent);
            collectionsTitle.FontWeight = FontWeights.SemiBold;
            sidebarHeader.Children.Add(collectionsTitle);
            Button createCollection = ActionButton(UiLanguage.T("+ Новая подборка", "+ New collection"), true);
            createCollection.Margin = new Thickness(0, 12, 0, 6);
            createCollection.IsEnabled = _canSave;
            createCollection.Click += delegate { EditCollection(true); };
            sidebarHeader.Children.Add(createCollection);
            var exchange = new ContextMenu();
            var import = new MenuItem {
                Header = UiLanguage.T("Импорт JSON…", "Import JSON…"), IsEnabled = _canSave };
            import.Click += delegate { ImportCollections(); };
            exchange.Items.Add(import);
            _exportCollections = new MenuItem { Header = UiLanguage.T("Экспорт JSON…", "Export JSON…") };
            _exportCollections.Click += delegate { ExportSelectedCollection(); };
            exchange.Items.Add(_exportCollections);
            var exchangeButton = ActionButton("⋮", false);
            exchangeButton.ToolTip = UiLanguage.T("Импорт и экспорт JSON", "Import and export JSON");
            System.Windows.Automation.AutomationProperties.SetName(exchangeButton, (string)exchangeButton.ToolTip);
            exchangeButton.HorizontalAlignment = HorizontalAlignment.Left;
            exchangeButton.ContextMenu = exchange;
            exchangeButton.Click += delegate { exchange.PlacementTarget = exchangeButton; exchange.IsOpen = true; };
            DockPanel.SetDock(exchangeButton, Dock.Bottom);
            sidebar.Children.Add(exchangeButton);
            _collectionsList = new ListBox
            {
                Background = FluentUi.Surface, Foreground = FluentUi.Foreground,
                BorderThickness = new Thickness(0), MinHeight = 135
            };
            _collectionsList.SelectionChanged += delegate
            {
                if (_refreshing) return;
                ListBoxItem selected = _collectionsList.SelectedItem as ListBoxItem;
                _selectedCollectionId = selected == null ? null : selected.Tag as string;
                _selectedEntryId = null;
                _lastRandomEntryId = null;
                RefreshEntries();
            };
            sidebar.Children.Add(_collectionsList);

            DockPanel middle = new DockPanel();
            Border center = Card(middle);

            Grid.SetColumn(center, 2);
            workspace.Children.Add(center);
            StackPanel filters = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(filters, Dock.Top);
            middle.Children.Add(filters);
            _entryHeading = Label(UiLanguage.T("Записи", "Entries"), 17, FluentUi.Foreground);
            _entryHeading.FontWeight = FontWeights.SemiBold;
            filters.Children.Add(_entryHeading);
            _search = Input("", false);
            _search.Margin = new Thickness(0, 9, 0, 6);
            _search.ToolTip = UiLanguage.T("Поиск по названию и описанию", "Search by name and description");
            filters.Children.Add(_search);
            _tags = Input("", false);
            _tags.ToolTip = UiLanguage.T("Укажи несколько тегов через запятую. Записи должны содержать каждый тег.", "Enter multiple comma-separated tags. Entries must contain every tag.");
            filters.Children.Add(_tags);
            TextBlock tagHint = Label(UiLanguage.T("Поиск · теги через запятую (совпадение всех)", "Search · comma-separated tags (match all)"), 10.5, FluentUi.Secondary);
            tagHint.Margin = new Thickness(0, 4, 0, 8);
            filters.Children.Add(tagHint);
            WrapPanel entryActions = new WrapPanel();
            filters.Children.Add(entryActions);
            _addEntry = ActionButton(UiLanguage.T("+ Добавить запись", "+ Add entry"), true);
            _addEntry.Click += delegate { EditEntry(true); };
            entryActions.Children.Add(_addEntry);
            _choose = ActionButton(UiLanguage.T("Случайный вариант", "Random choice"), false);
            _choose.Click += delegate { ChooseRandom(); };
            entryActions.Children.Add(_choose);

            _entriesList = new ListBox
            {
                Background = FluentUi.Surface, Foreground = FluentUi.Foreground,
                BorderThickness = new Thickness(0)
            };
            _entriesList.SelectionChanged += delegate
            {
                if (_refreshing) return;
                ListBoxItem selected = _entriesList.SelectedItem as ListBoxItem;
                _selectedEntryId = selected == null ? null : selected.Tag as string;
                _lastRandomEntryId = null;
                _choose.Content = UiLanguage.T("Случайный вариант", "Random choice");
                RefreshDetails();
            };
            middle.Children.Add(_entriesList);
            _search.TextChanged += delegate
            { _selectedEntryId = null; _lastRandomEntryId = null; RefreshEntries(); };
            _tags.TextChanged += delegate
            { _selectedEntryId = null; _lastRandomEntryId = null; RefreshEntries(); };

            DockPanel rightPanel = new DockPanel();
            Border right = Card(rightPanel);
            Grid.SetColumn(right, 4);
            workspace.Children.Add(right);
            TextBlock detailsTitle = Label(UiLanguage.T("ВЫБРАННАЯ ЗАПИСЬ", "SELECTED ENTRY"), 12, FluentUi.Accent);
            detailsTitle.FontWeight = FontWeights.SemiBold;
            DockPanel.SetDock(detailsTitle, Dock.Top);
            detailsTitle.Margin = new Thickness(0, 0, 0, 12);
            rightPanel.Children.Add(detailsTitle);
            WrapPanel itemActions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(itemActions, Dock.Bottom);
            rightPanel.Children.Add(itemActions);
            var detailMenu = new ContextMenu();
            _editEntry = new MenuItem { Header = UiLanguage.T("Изменить", "Edit") };
            _editEntry.Click += delegate { EditEntry(false); };
            detailMenu.Items.Add(_editEntry);
            _deleteEntry = new MenuItem { Header = UiLanguage.T("Удалить", "Delete") };
            _deleteEntry.Click += delegate { DeleteEntry(); };
            detailMenu.Items.Add(_deleteEntry);
            var detailOverflow = ActionButton("⋮", false);
            detailOverflow.ToolTip = UiLanguage.T("Действия записи", "Entry actions");
            System.Windows.Automation.AutomationProperties.SetName(detailOverflow, (string)detailOverflow.ToolTip);
            detailOverflow.ContextMenu = detailMenu;
            detailOverflow.Click += delegate { detailMenu.PlacementTarget = detailOverflow; detailMenu.IsOpen = true; };
            itemActions.Children.Add(detailOverflow);
            _confirm = ActionButton(UiLanguage.T("Подтвердить", "Confirm"), true);
            _confirm.Click += delegate { ConfirmEntry(); };
            itemActions.Children.Add(_confirm);
            ScrollViewer scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            FluentUi.StyleSettingsScroll(scroll);
            _details = new StackPanel();
            scroll.Content = _details;
            rightPanel.Children.Add(scroll);
            RefreshDetails();
        }

        private CollectionDefinition CurrentCollection()
        {
            return _document.Collections.Find(delegate(CollectionDefinition item)
            { return item.Id == _selectedCollectionId; });
        }

        private CollectionEntry CurrentEntry(CollectionDefinition collection)
        {
            return collection == null ? null : collection.Entries.Find(delegate(CollectionEntry entry)
            { return entry.Id == _selectedEntryId; });
        }

        private bool SaveChanges(CollectionDocument pending)
        {
            if (!_canSave) return false;
            try
            {
                CollectionStore.Save(pending);
                _document = pending;
                return true;
            }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                MessageBox.Show(this, UiLanguage.T("Не удалось сохранить подборки:\n", "Could not save collections:\n") + error.Message,
                    "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private static void AddCollectionAction(ContextMenu menu, string title, Action handler)
        {
            var item = new MenuItem { Header = title };
            item.Click += delegate { handler(); };
            menu.Items.Add(item);
        }

        private static BitmapImage ReadCollectionCoverPreview(string localPath, int edge, long limit)
        {
            try
            {
                if (String.IsNullOrWhiteSpace(localPath)) return null;
                using (var input = File.OpenRead(localPath))
                {
                    if (input.Length == 0 || input.Length > limit) return null;
                    // Read dimensions before decoding and downsample on the longer axis.
                    var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
                    if (decoder.Frames.Count == 0) return null;
                    int width = decoder.Frames[0].PixelWidth, height = decoder.Frames[0].PixelHeight;
                    if (width <= 0 || height <= 0 || width > 50000 || height > 50000) return null;
                    input.Position = 0;
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    if (width >= height) image.DecodePixelWidth = edge;
                    else image.DecodePixelHeight = edge;
                    image.StreamSource = input;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (FormatException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (ArgumentException) { return null; }
            catch (System.Runtime.InteropServices.COMException) { return null; }
        }

        private static BitmapImage ReadSavedCoverPreview(string coverFile, int edge)
        {
            if (String.IsNullOrEmpty(coverFile)) return null;
            try { return ReadCollectionCoverPreview(CollectionStore.CoverPath(coverFile), edge, 8L * 1024 * 1024); }
            catch (ArgumentException) { return null; }
            catch (InvalidDataException) { return null; }
        }

        private UIElement EntryListContent(CollectionEntry entry, string title)
        {
            var row = new DockPanel();
            BitmapImage cover = ReadSavedCoverPreview(entry.CoverFile, 64);
            if (cover == null) return CollectionIconLabel("image", title);
            var thumb = new Image { Source = cover, Width = 34, Height = 34,
                Margin = new Thickness(0, 0, 8, 0), Stretch = Stretch.UniformToFill };
            DockPanel.SetDock(thumb, Dock.Left);
            row.Children.Add(thumb);
            row.Children.Add(Label(title, 12, FluentUi.Foreground));
            System.Windows.Automation.AutomationProperties.SetName(row, title);
            return row;
        }

        private void RefreshCollections()
        {
            _refreshing = true;
            try
            {
                _collectionsList.Items.Clear();
                foreach (CollectionDefinition collection in _document.Collections)
                {
                    ListBoxItem row = new ListBoxItem
                    {
                        Content = CollectionIconLabel(TemplateIcon(collection.Template), collection.Name), Tag = collection.Id,
                        Padding = new Thickness(7, 9, 7, 9)
                    };
                    if (_canSave)
                    {
                        var menu = new ContextMenu();
                        AddCollectionAction(menu, UiLanguage.T("Изменить", "Edit"), delegate { _collectionsList.SelectedItem = row; EditCollection(false); });
                        AddCollectionAction(menu, UiLanguage.T("Поля", "Fields"), delegate { _collectionsList.SelectedItem = row; ManageFields(); });
                        AddCollectionAction(menu, UiLanguage.T("Удалить", "Delete"), delegate { _collectionsList.SelectedItem = row; DeleteCollection(); });
                        row.ContextMenu = menu;
                    }
                    _collectionsList.Items.Add(row);
                    if (collection.Id == _selectedCollectionId) _collectionsList.SelectedItem = row;
                }
                if (_collectionsList.SelectedItem == null && _collectionsList.Items.Count > 0)
                    _collectionsList.SelectedIndex = 0;
                ListBoxItem selected = _collectionsList.SelectedItem as ListBoxItem;
                _selectedCollectionId = selected == null ? null : selected.Tag as string;
            }
            finally { _refreshing = false; }
            RefreshEntries();
        }

        private static bool HasTag(CollectionEntry entry, string tag)
        {
            foreach (string stored in entry.Tags)
                if (String.Equals(stored, tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private List<CollectionEntry> FilteredEntries(CollectionDefinition collection)
        {
            List<CollectionEntry> result = new List<CollectionEntry>();
            if (collection == null) return result;
            string search = (_search.Text ?? "").Trim();
            string[] tags = (_tags.Text ?? "").Split(',');
            foreach (CollectionEntry entry in collection.Entries)
            {
                if (search.Length > 0 &&
                    (entry.Title ?? "").IndexOf(search, StringComparison.CurrentCultureIgnoreCase) < 0 &&
                    (entry.Description ?? "").IndexOf(search, StringComparison.CurrentCultureIgnoreCase) < 0)
                    continue;
                bool accepted = true;
                foreach (string raw in tags)
                {
                    string tag = raw.Trim();
                    if (tag.Length > 0 && !HasTag(entry, tag)) { accepted = false; break; }
                }
                if (accepted) result.Add(entry);
            }
            return result;
        }

        private void RefreshEntries()
        {
            CollectionDefinition collection = CurrentCollection();
            List<CollectionEntry> entries = FilteredEntries(collection);
            _refreshing = true;
            try
            {
                _entriesList.Items.Clear();
                foreach (CollectionEntry entry in entries)
                {
                    string text = entry.Completed ? "✓ " + entry.Title : entry.Title;
                    ListBoxItem row = new ListBoxItem
                    {
                        Content = EntryListContent(entry, text), Tag = entry.Id, Padding = new Thickness(8, 9, 8, 9)
                    };
                    if (_canSave)
                    {
                        var menu = new ContextMenu();
                        AddCollectionAction(menu, UiLanguage.T("Изменить", "Edit"), delegate { _entriesList.SelectedItem = row; EditEntry(false); });
                        AddCollectionAction(menu, UiLanguage.T("Удалить", "Delete"), delegate { _entriesList.SelectedItem = row; DeleteEntry(); });
                        row.ContextMenu = menu;
                    }
                    _entriesList.Items.Add(row);
                    if (entry.Id == _selectedEntryId) _entriesList.SelectedItem = row;
                }
                if (_entriesList.SelectedItem == null && _entriesList.Items.Count > 0)
                    _entriesList.SelectedIndex = 0;
                ListBoxItem selected = _entriesList.SelectedItem as ListBoxItem;
                _selectedEntryId = selected == null ? null : selected.Tag as string;
            }
            finally { _refreshing = false; }
            _entryHeading.Text = collection == null ? UiLanguage.T("Записи", "Entries") : collection.Name + " · " + entries.Count;
            bool canEditGroup = _canSave && collection != null;



            _exportCollections.IsEnabled = collection != null;
            _addEntry.IsEnabled = canEditGroup;
            _choose.IsEnabled = entries.Count > 0;
            _choose.Content = _lastRandomEntryId == null ? UiLanguage.T("Случайный вариант", "Random choice") : UiLanguage.T("Другой вариант", "Another choice");
            RefreshDetails();
        }

        private void DetailText(string value, double size, Brush foreground, Thickness margin)
        {
            TextBlock text = Label(value, size, foreground);
            text.Margin = margin;
            _details.Children.Add(text);
        }

        private Button CollectionLinkButton(string address)
        {
            var button = ActionButton(UiLanguage.T("Открыть ссылку", "Open link"), false);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.ToolTip = address;
            button.Click += delegate
            {
                if (!IsValidWebAddress(address)) return;
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true }); }
                catch (Exception error)
                {
                    ConfigStore.Log(error);
                    MessageBox.Show(this, UiLanguage.T("Не удалось открыть ссылку: ", "Could not open link: ") + error.Message,
                        "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            };
            return button;
        }

        private void RefreshDetails()
        {
            if (_details == null) return;
            _details.Children.Clear();
            CollectionDefinition collection = CurrentCollection();
            CollectionEntry entry = CurrentEntry(collection);
            bool selected = collection != null && entry != null;
            if (!selected)
            {
                DetailText(collection == null
                    ? UiLanguage.T("Создай первую подборку. Шаблоны добавляют поля, но не создают записи.", "Create your first collection. Templates add fields, not entries.")
                    : UiLanguage.T("Добавь запись или выбери вариант из списка.", "Add an entry or select an item from the list."),
                    13, FluentUi.Secondary, new Thickness(0));
            }
            else
            {
                TextBlock title = Label(entry.Title, 18, FluentUi.Foreground);
                title.FontWeight = FontWeights.SemiBold;
                _details.Children.Add(title);
                if (!String.IsNullOrEmpty(entry.CoverFile))
                {
                    try
                    {
                        BitmapImage image = new BitmapImage();
                        using (FileStream input = File.OpenRead(CollectionStore.CoverPath(entry.CoverFile)))
                        {
                            image.BeginInit();
                            image.CacheOption = BitmapCacheOption.OnLoad;
                            image.DecodePixelWidth = 640;
                            image.StreamSource = input;
                            image.EndInit();
                            image.Freeze();
                        }
                        Border imageFrame = new Border
                        {
                            BorderBrush = FluentUi.BorderColor,
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(8),
                            Margin = new Thickness(0, 12, 0, 4),
                            Padding = new Thickness(7),
                            Background = FluentUi.SurfaceRaised,
                            Child = new Image
                            {
                                Source = image, Height = 170, Stretch = Stretch.Uniform
                            }
                        };
                        _details.Children.Add(imageFrame);
                    }
                    catch (Exception error)
                    {
                        ConfigStore.Log(error);
                        DetailText(UiLanguage.T("Обложка недоступна на этом компьютере.", "Cover is unavailable on this computer."), 11,
                            FluentUi.Amber, new Thickness(0, 9, 0, 0));
                    }
                }
                if (entry.Completed)
                    DetailText(UiLanguage.T("Отмечено как приобретённое / выполненное", "Marked as acquired / completed"), 12, FluentUi.Accent,
                        new Thickness(0, 8, 0, 0));
                if (!String.IsNullOrWhiteSpace(entry.Description))
                    DetailText(entry.Description, 12, FluentUi.Foreground,
                        new Thickness(0, 12, 0, 3));
                if (!String.IsNullOrWhiteSpace(entry.SourceUrl))
                    _details.Children.Add(CollectionLinkButton(entry.SourceUrl));
                if (entry.Tags.Count > 0)
                {
                    var badges = new WrapPanel { Margin = new Thickness(0, 10, 0, 5) };
                    foreach (string tag in entry.Tags)
                    {
                        badges.Children.Add(new Border
                        {
                            Background = FluentUi.SurfaceRaised, CornerRadius = new CornerRadius(8),
                            Margin = new Thickness(0, 0, 5, 5), Padding = new Thickness(8, 2, 8, 2),
                            Child = Label(tag, 11, FluentUi.Secondary)
                        });
                    }
                    _details.Children.Add(badges);
                }
                foreach (CollectionField field in collection.Fields)
                {
                    CollectionValue value = entry.Values.Find(delegate(CollectionValue fieldValue)
                    { return fieldValue.Key == field.Key; });
                    if (value == null || String.IsNullOrWhiteSpace(value.Value)) continue;
                    DetailText(field.Name, 11, FluentUi.Secondary, new Thickness(0, 12, 0, 3));
                    if (field.Type == "url" && IsValidWebAddress(value.Value))
                        _details.Children.Add(CollectionLinkButton(value.Value));
                    else
                        DetailText(value.Value, 12, FluentUi.Foreground, new Thickness(0));
                }
                if (entry.History.Count > 0)
                {
                    DetailText(UiLanguage.T("Последние подтверждения", "Recent confirmations"), 11, FluentUi.Accent,
                        new Thickness(0, 18, 0, 5));
                    for (int i = entry.History.Count - 1; i >= 0 && i >= entry.History.Count - 5; i--)
                    {
                        CollectionAction action = entry.History[i];
                        DateTime date;
                        string when = DateTime.TryParse(action.AtUtc, CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out date)
                            ? date.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : action.AtUtc;
                        DetailText(when + " · " + action.Label, 11,
                            FluentUi.Secondary, new Thickness(0, 0, 0, 5));
                    }
                }
            }
            _editEntry.IsEnabled = _canSave && selected;
            _deleteEntry.IsEnabled = _canSave && selected;
            _confirm.IsEnabled = _canSave && selected;
            _confirm.Content = collection == null ? UiLanguage.T("Подтвердить", "Confirm")
                : collection.ConfirmationLabel;
        }

        private static bool ValidTitle(string value, int maxLength)
        {
            return !String.IsNullOrWhiteSpace(value) && value.Trim().Length <= maxLength;
        }

        private void EditCollection(bool isNew)
        {
            CollectionDefinition existing = isNew ? null : CurrentCollection();
            if (!_canSave || (!isNew && existing == null)) return;
            Window dialog = Dialog(this, isNew ? UiLanguage.T("Новая подборка", "New collection") : UiLanguage.T("Настройки подборки", "Collection settings"), 470, 420);
            DockPanel dock = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = dock;
            WrapPanel actions = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            DockPanel.SetDock(actions, Dock.Bottom);
            dock.Children.Add(actions);
            StackPanel body = new StackPanel();
            ScrollViewer scroll = new ScrollViewer { Content = body,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            FluentUi.StyleSettingsScroll(scroll);
            dock.Children.Add(scroll);
            TextBox name = Input(existing == null ? "" : existing.Name, false);
            name.MaxLength = 120;
            FormRow(body, UiLanguage.T("Название подборки", "Collection name"), name);
            string templateKey = existing == null ? CollectionTemplates.All[0].Key : existing.Template;
            TextBox confirmation = Input(existing == null
                ? CollectionTemplates.All[0].Confirmation : existing.ConfirmationLabel, false);
            confirmation.MaxLength = 60;
            if (isNew)
            {
                var templates = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
                foreach (CollectionTemplate option in CollectionTemplates.All)
                {
                    var radio = new RadioButton
                    {
                        Content = CollectionIconLabel(TemplateIcon(option.Key), option.Title),
                        GroupName = "CollectionTemplate", MinHeight = 46, Margin = new Thickness(3),
                        Padding = new Thickness(7), IsChecked = option.Key == templateKey,
                        ToolTip = option.Title
                    };
                    radio.Checked += delegate { templateKey = option.Key; confirmation.Text = option.Confirmation; };
                    templates.Children.Add(radio);
                }
                FormRow(body, UiLanguage.T("Шаблон", "Template"), templates);
            }
            FormRow(body, UiLanguage.T("Название действия подтверждения", "Confirmation action name"), confirmation);
            TextBlock error = Label("", 11, FluentUi.Amber);
            error.Margin = new Thickness(0, 9, 0, 0);
            body.Children.Add(error);
            Button save = ActionButton(UiLanguage.T("Сохранить", "Save"), true);
            save.IsDefault = true;
            save.Click += delegate
            {
                if (!ValidTitle(name.Text, 120) || !ValidTitle(confirmation.Text, 60))
                {
                    error.Text = UiLanguage.T("Укажи название (до 120 символов) и действие подтверждения (до 60).", "Enter a name (up to 120 characters) and confirmation action (up to 60).");
                    return;
                }
                CollectionDocument pending = _document.Copy();
                CollectionDefinition target;
                if (isNew)
                {
                    string key = templateKey;
                    target = CollectionTemplates.Create(key, name.Text.Trim());
                    pending.Collections.Add(target);
                }
                else
                    target = pending.Collections.Find(delegate(CollectionDefinition item)
                    { return item.Id == existing.Id; });
                if (target == null) return;
                target.Name = name.Text.Trim();
                target.ConfirmationLabel = confirmation.Text.Trim();
                if (!SaveChanges(pending)) return;
                _selectedCollectionId = target.Id;
                _selectedEntryId = null;
                RefreshCollections();
                dialog.DialogResult = true;
            };
            actions.Children.Add(save);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.IsCancel = true;
            cancel.Click += delegate { dialog.DialogResult = false; };
            actions.Children.Add(cancel);
            dialog.Loaded += delegate { name.Focus(); name.SelectAll(); };
            dialog.ShowDialog();
        }

        private static bool IsValidWebAddress(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        // Changes only the in-memory draft; cancelling either dialog preserves the file.
        private static bool EditFieldDialog(Window owner, CollectionField field)
        {
            Window dialog = Dialog(owner, UiLanguage.T("Поле подборки", "Collection field"), 450, 320);
            DockPanel root = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = root;
            WrapPanel buttons = new WrapPanel { Margin = new Thickness(0, 13, 0, 0) };
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);
            StackPanel form = new StackPanel();
            root.Children.Add(form);
            TextBox name = Input(field.Name, false);
            name.MaxLength = 120;
            FormRow(form, UiLanguage.T("Название поля", "Field name"), name);
            ComboBox type = new ComboBox { MinHeight = 36 };
            type.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Текст", "Text"), Tag = "text" });
            type.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Многострочный текст", "Multiline text"), Tag = "multiline" });
            type.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Ссылка", "Link"), Tag = "url" });
            type.SelectedIndex = field.Type == "multiline" ? 1 : field.Type == "url" ? 2 : 0;
            FormRow(form, UiLanguage.T("Тип поля", "Field type"), type);
            TextBlock error = Label("", 11, FluentUi.Amber);
            error.Margin = new Thickness(0, 10, 0, 0);
            form.Children.Add(error);
            Button save = ActionButton(UiLanguage.T("Сохранить", "Save"), true);
            save.IsDefault = true;
            save.Click += delegate
            {
                if (!ValidTitle(name.Text, 120))
                {
                    error.Text = UiLanguage.T("Укажи название поля длиной до 120 символов.", "Enter a field name up to 120 characters.");
                    return;
                }
                field.Name = name.Text.Trim();
                field.Type = (string)((ComboBoxItem)type.SelectedItem).Tag;
                dialog.DialogResult = true;
            };
            buttons.Children.Add(save);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.IsCancel = true;
            cancel.Click += delegate { dialog.DialogResult = false; };
            buttons.Children.Add(cancel);
            dialog.Loaded += delegate { name.Focus(); name.SelectAll(); };
            return dialog.ShowDialog() == true;
        }

        private static UIElement FieldRowTitle(CollectionField field, string kind)
        {
            var panel = new StackPanel();
            panel.Children.Add(CollectionIconLabel(field.Type == "url" ? "link" :
                field.Type == "multiline" ? "align-left" : "type", field.Name));
            var typeLabel = Label(kind, 11, FluentUi.Secondary);
            typeLabel.Margin = new Thickness(22, 2, 0, 0);
            panel.Children.Add(typeLabel);
            return panel;
        }

        private void ManageFields()
        {
            CollectionDefinition original = CurrentCollection();
            if (!_canSave || original == null) return;
            List<CollectionField> draft = new List<CollectionField>();
            foreach (CollectionField field in original.Fields) draft.Add(field.Copy());

            Window dialog = Dialog(this, UiLanguage.T("Поля — ", "Fields — ") + original.Name, 510, 525);
            DockPanel root = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = root;
            WrapPanel saveButtons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(saveButtons, Dock.Bottom);
            root.Children.Add(saveButtons);
            StackPanel header = new StackPanel();
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            TextBlock explanation = Label(UiLanguage.T("Поля доступны каждой записи этой подборки. ", "Fields are available for every entry in this collection. ") +
                UiLanguage.T("Переименование сохраняет заполненные значения. Удаление поля удалит его значения во всех записях.", "Renaming retains existing values. Deleting a field removes its values from every entry."),
                12, FluentUi.Secondary);
            explanation.Margin = new Thickness(0, 0, 0, 12);
            header.Children.Add(explanation);
            WrapPanel fieldActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
            header.Children.Add(fieldActions);
            ListBox list = new ListBox
            {
                Background = FluentUi.Surface, Foreground = FluentUi.Foreground,
                BorderBrush = FluentUi.BorderColor, BorderThickness = new Thickness(1)
            };
            root.Children.Add(list);
            Action<string> refresh = delegate(string selectedKey)
            {
                list.Items.Clear();
                foreach (CollectionField field in draft)
                {
                    string kind = field.Type == "url" ? UiLanguage.T("Ссылка", "Link") :
                        field.Type == "multiline" ? UiLanguage.T("Многострочный текст", "Multiline text") : UiLanguage.T("Текст", "Text");
                    ListBoxItem row = new ListBoxItem
                    {
                        Content = FieldRowTitle(field, kind), Tag = field.Key,
                        Padding = new Thickness(8, 9, 8, 9)
                    };
                    list.Items.Add(row);
                    if (field.Key == selectedKey) list.SelectedItem = row;
                }
            };
            Func<CollectionField> selected = delegate
            {
                ListBoxItem row = list.SelectedItem as ListBoxItem;
                string key = row == null ? null : row.Tag as string;
                return draft.Find(delegate(CollectionField field) { return field.Key == key; });
            };

            Button add = ActionButton(UiLanguage.T("+ Поле", "+ Field"), true);
            add.Click += delegate
            {
                if (draft.Count >= 40)
                {
                    MessageBox.Show(dialog, UiLanguage.T("В подборке может быть не более 40 дополнительных полей.", "A collection can have up to 40 additional fields."),
                        "AppShelf", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                CollectionField field = new CollectionField { Key = Guid.NewGuid().ToString("N"),
                    Name = "", Type = "text" };
                if (!EditFieldDialog(dialog, field)) return;
                draft.Add(field);
                refresh(field.Key);
            };
            fieldActions.Children.Add(add);
            Button edit = ActionButton(UiLanguage.T("Изменить", "Edit"), false);
            edit.Click += delegate
            {
                CollectionField field = selected();
                if (field == null) return;
                CollectionField proposed = field.Copy();
                if (!EditFieldDialog(dialog, proposed)) return;
                field.Name = proposed.Name;
                field.Type = proposed.Type;
                refresh(field.Key);
            };
            fieldActions.Children.Add(edit);
            list.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs e)
            {
                var row = ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListBoxItem;
                if (row == null || e.ChangedButton != MouseButton.Left) return;
                list.SelectedItem = row;
                edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                e.Handled = true;
            };
            Button remove = ActionButton(UiLanguage.T("Удалить", "Delete"), false);
            remove.Click += delegate
            {
                CollectionField field = selected();
                if (field == null) return;
                draft.Remove(field);
                refresh(null);
            };
            fieldActions.Children.Add(remove);
            Action updateSelection = delegate
            {
                edit.IsEnabled = selected() != null;
                remove.IsEnabled = selected() != null;
            };
            list.SelectionChanged += delegate { updateSelection(); };
            refresh(null);
            updateSelection();

            Button save = ActionButton(UiLanguage.T("Сохранить поля", "Save fields"), true);
            save.IsDefault = true;
            save.Click += delegate
            {
                HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (CollectionField field in draft)
                    if (!names.Add(field.Name.Trim()))
                    {
                        MessageBox.Show(dialog, UiLanguage.T("Названия полей должны быть уникальными: ", "Field names must be unique: ") + field.Name,
                            UiLanguage.T("AppShelf — поля", "AppShelf — Fields"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                CollectionDocument pending = _document.Copy();
                CollectionDefinition group = pending.Collections.Find(
                    delegate(CollectionDefinition item) { return item.Id == original.Id; });
                if (group == null) return;
                HashSet<string> retained = new HashSet<string>(StringComparer.Ordinal);
                foreach (CollectionField field in draft) retained.Add(field.Key);
                int removedValues = 0;
                foreach (CollectionEntry entry in group.Entries)
                    foreach (CollectionValue value in entry.Values)
                        if (!retained.Contains(value.Key)) removedValues++;

                // A new URL type must not make already entered free-form data invalid.
                foreach (CollectionField field in draft)
                {
                    if (field.Type != "url") continue;
                    foreach (CollectionEntry entry in group.Entries)
                    {
                        CollectionValue value = entry.Values.Find(
                            delegate(CollectionValue item) { return item.Key == field.Key; });
                        if (value != null && !String.IsNullOrWhiteSpace(value.Value) &&
                            !IsValidWebAddress(value.Value))
                        {
                            MessageBox.Show(dialog, UiLanguage.T("Нельзя сделать поле «", "Cannot convert field «") + field.Name +
                                UiLanguage.T("» ссылкой: в некоторых записях сохранён обычный текст.", "» to a link: some entries contain plain text."),
                                "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }
                    }
                }
                if (removedValues > 0 &&
                    MessageBox.Show(dialog, UiLanguage.T("Будет удалено ", "This will delete ") + removedValues +
                        UiLanguage.T(" сохранённых значений в удалённых полях. Продолжить?", " saved values in removed fields. Continue?"),
                        UiLanguage.T("AppShelf — поля", "AppShelf — Fields"), MessageBoxButton.YesNo,
                        MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

                group.Fields = new List<CollectionField>();
                foreach (CollectionField field in draft) group.Fields.Add(field.Copy());
                foreach (CollectionEntry entry in group.Entries)
                    entry.Values.RemoveAll(delegate(CollectionValue value)
                    { return !retained.Contains(value.Key); });

                if (!SaveChanges(pending)) return;
                RefreshEntries();
                dialog.DialogResult = true;
            };
            saveButtons.Children.Add(save);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.IsCancel = true;
            cancel.Click += delegate { dialog.DialogResult = false; };
            saveButtons.Children.Add(cancel);
            dialog.ShowDialog();
        }

        private void DeleteCollection()
        {
            CollectionDefinition collection = CurrentCollection();
            if (!_canSave || collection == null) return;
            string question = UiLanguage.T("Удалить подборку «", "Delete collection «") + collection.Name + UiLanguage.T("» и все её записи (", "» and all its entries (") +
                collection.Entries.Count + UiLanguage.T(")? Отменить удаление нельзя.", ")? Deletion cannot be undone.");
            if (MessageBox.Show(this, question, UiLanguage.T("AppShelf — подборки", "AppShelf — Collections"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            CollectionDocument pending = _document.Copy();
            pending.Collections.RemoveAll(delegate(CollectionDefinition item)
            { return item.Id == collection.Id; });
            if (!SaveChanges(pending)) return;
            _selectedCollectionId = null; _selectedEntryId = null;
            RefreshCollections();
        }

        private static Dictionary<string, string> MapImportFields(
            CollectionDefinition source, CollectionDefinition destination)
        {
            Dictionary<string, string> mapping = new Dictionary<string, string>(StringComparer.Ordinal);
            HashSet<string> targetKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (CollectionField field in source.Fields)
            {
                CollectionField matched = destination.Fields.Find(delegate(CollectionField candidate)
                {
                    return candidate.Key == field.Key;
                });
                if (matched == null)
                    matched = destination.Fields.Find(delegate(CollectionField candidate)
                    {
                        return String.Equals(candidate.Name, field.Name, StringComparison.OrdinalIgnoreCase);
                    });
                if (matched == null || matched.Type != field.Type || !targetKeys.Add(matched.Key))
                    throw new InvalidDataException(UiLanguage.T("Поле «", "Field «") + field.Name +
                        UiLanguage.T("» отсутствует, имеет другой тип или неоднозначно в выбранной подборке.", "» is missing, has a different type or is ambiguous in the selected collection."));
                mapping.Add(field.Key, matched.Key);
            }
            return mapping;
        }

        private static bool SameEntryTitle(CollectionEntry entry, string title)
        {
            return String.Equals(entry.Title.Trim(), title.Trim(), StringComparison.CurrentCultureIgnoreCase);
        }

        private static void CountImport(CollectionDefinition source, CollectionDefinition target,
            out int added, out int existing)
        {
            added = 0; existing = 0;
            HashSet<string> seen = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            foreach (CollectionEntry entry in source.Entries)
            {
                if (!seen.Add(entry.Title.Trim()))
                    throw new InvalidDataException(UiLanguage.T("В файле повторяется название записи: ", "Duplicate entry name in the file: ") + entry.Title);
                if (target != null && target.Entries.Exists(
                    delegate(CollectionEntry item) { return SameEntryTitle(item, entry.Title); }))
                    existing++;
                else added++;
            }
        }

        private void ExportSelectedCollection()
        {
            CollectionDefinition group = CurrentCollection();
            if (group == null) return;
            SaveFileDialog picker = new SaveFileDialog
            {
                Title = UiLanguage.T("Экспорт подборки", "Export collection"), Filter = UiLanguage.T("Подборка JSON (*.json)|*.json", "Collection JSON (*.json)|*.json"),
                FileName = "AppShelf-collection.json"
            };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                CollectionStore.ExportJson(picker.FileName, group);
                MessageBox.Show(this,
                    UiLanguage.T("Подборка экспортирована в JSON.\nОбложки не включены в JSON. ", "Collection exported to JSON.\nCovers are not included in JSON. ") +
                    UiLanguage.T("Для переноса обложек используй полную ZIP-копию AppShelf.", "Use a full AppShelf ZIP backup to transfer covers."),
                    UiLanguage.T("AppShelf — подборки", "AppShelf — Collections"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                MessageBox.Show(this, UiLanguage.T("Не удалось экспортировать JSON:\n", "Could not export JSON:\n") + error.Message,
                    UiLanguage.T("AppShelf — подборки", "AppShelf — Collections"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ImportCollections()
        {
            if (!_canSave) return;
            OpenFileDialog picker = new OpenFileDialog
            {
                Title = UiLanguage.T("Импорт подборки из JSON", "Import collection from JSON"), CheckFileExists = true,
                Filter = UiLanguage.T("Подборки (*.json)|*.json", "Collections (*.json)|*.json")
            };
            if (picker.ShowDialog(this) != true) return;
            List<CollectionDefinition> imported;
            try { imported = CollectionStore.ImportJson(picker.FileName); }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                MessageBox.Show(this, UiLanguage.T("Не удалось прочитать подборку:\n", "Could not read collection:\n") + error.Message,
                    UiLanguage.T("AppShelf — импорт", "AppShelf — Import"), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (imported.Count == 0) return;

            Window dialog = Dialog(this, UiLanguage.T("Импорт подборок", "Import collections"), 540, 440);
            DockPanel root = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = root;
            WrapPanel bottom = new WrapPanel { Margin = new Thickness(0, 13, 0, 0) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            StackPanel form = new StackPanel();
            ScrollViewer scroll = new ScrollViewer
            {
                Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            FluentUi.StyleSettingsScroll(scroll);
            root.Children.Add(scroll);
            TextBlock note = Label(UiLanguage.T("Проверь содержимое перед записью. Внешний JSON ", "Review the content before saving. External JSON ") +
                UiLanguage.T("не переносит файлы обложек и не меняет существующие данные без выбора назначения.", "does not transfer cover files or change existing data without selecting a destination."),
                12, FluentUi.Secondary);
            note.Margin = new Thickness(0, 0, 0, 10);
            form.Children.Add(note);
            ComboBox sources = new ComboBox { MinHeight = 35 };
            foreach (CollectionDefinition group in imported)
                sources.Items.Add(new ComboBoxItem
                {
                    Content = group.Name + " · " + group.Entries.Count + UiLanguage.T(" записей", " entries"), Tag = group
                });
            sources.SelectedIndex = 0;
            FormRow(form, UiLanguage.T("Подборка из файла", "Collection from file"), sources);

            CollectionDefinition current = CurrentCollection();
            ComboBox destination = new ComboBox { MinHeight = 35 };
            destination.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Создать новую подборку", "Create new collection"), Tag = "new" });
            if (current != null)
                destination.Items.Add(new ComboBoxItem
                {
                    Content = UiLanguage.T("Добавить записи в «", "Add entries to «") + current.Name + "»", Tag = "existing"
                });
            destination.SelectedIndex = 0;
            FormRow(form, UiLanguage.T("Куда импортировать", "Import destination"), destination);

            ComboBox conflict = new ComboBox { MinHeight = 35 };
            conflict.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Пропустить совпадающие записи", "Skip matching entries"), Tag = "skip" });
            conflict.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Заменить совпадающие записи", "Replace matching entries"), Tag = "replace" });
            conflict.SelectedIndex = 0;
            FormRow(form, UiLanguage.T("Если название уже существует", "If a name already exists"), conflict);

            TextBlock preview = Label("", 12, FluentUi.Foreground);
            preview.Margin = new Thickness(0, 15, 0, 8);
            form.Children.Add(preview);
            Button apply = ActionButton(UiLanguage.T("Импортировать", "Import"), true);
            apply.IsDefault = true;
            Action refresh = delegate
            {
                CollectionDefinition source =
                    (CollectionDefinition)((ComboBoxItem)sources.SelectedItem).Tag;
                bool existingTarget = (string)((ComboBoxItem)destination.SelectedItem).Tag == "existing";
                conflict.IsEnabled = existingTarget;
                try
                {
                    int added, duplicates;
                    if (existingTarget) MapImportFields(source, current);
                    CountImport(source, existingTarget ? current : null, out added, out duplicates);
                    preview.Foreground = FluentUi.Foreground;
                    preview.Text = (existingTarget ? UiLanguage.T("Добавление в «", "Adding to «") + current.Name + "»"
                        : UiLanguage.T("Новая подборка «", "New collection «") + source.Name + "»") +
                        UiLanguage.T("\nНовых записей: ", "\nNew entries: ") + added + UiLanguage.T("; совпадений по названию: ", "; matching names: ") + duplicates +
                        UiLanguage.T("\nПолей: ", "\nFields: ") + source.Fields.Count + UiLanguage.T(". Обложки не импортируются.", ". Covers are not imported.");
                    apply.IsEnabled = true;
                }
                catch (Exception error)
                {
                    preview.Foreground = FluentUi.Amber;
                    preview.Text = error.Message;
                    apply.IsEnabled = false;
                }
            };
            sources.SelectionChanged += delegate { refresh(); };
            destination.SelectionChanged += delegate { refresh(); };
            conflict.SelectionChanged += delegate { refresh(); };
            refresh();

            apply.Click += delegate
            {
                CollectionDefinition source =
                    (CollectionDefinition)((ComboBoxItem)sources.SelectedItem).Tag;
                bool append = (string)((ComboBoxItem)destination.SelectedItem).Tag == "existing";
                bool replace = (string)((ComboBoxItem)conflict.SelectedItem).Tag == "replace";
                try
                {
                    CollectionDocument pending = _document.Copy();
                    CollectionDefinition target;
                    if (!append)
                    {
                        target = source.Copy();
                        pending.Collections.Add(target);
                    }
                    else
                    {
                        target = pending.Collections.Find(delegate(CollectionDefinition group)
                        { return group.Id == current.Id; });
                        if (target == null) throw new InvalidDataException(UiLanguage.T("Подборка назначения не найдена.", "Destination collection not found."));
                        Dictionary<string, string> map = MapImportFields(source, target);
                        foreach (CollectionEntry incoming in source.Entries)
                        {
                            CollectionEntry known = target.Entries.Find(delegate(CollectionEntry item)
                            { return SameEntryTitle(item, incoming.Title); });
                            if (known != null && !replace) continue;
                            CollectionEntry copy = incoming.Copy();
                            foreach (CollectionValue value in copy.Values)
                                value.Key = map[value.Key];
                            if (known != null)
                            {
                                int position = target.Entries.IndexOf(known);
                                copy.Id = known.Id;
                                copy.CoverFile = known.CoverFile;
                                copy.History = known.History;
                                copy.Completed = known.Completed;
                                target.Entries[position] = copy;
                            }
                            else target.Entries.Add(copy);
                        }
                    }
                    if (!SaveChanges(pending)) return;
                    _selectedCollectionId = target.Id;
                    _selectedEntryId = null;
                    RefreshCollections();
                    dialog.DialogResult = true;
                }
                catch (Exception error)
                {
                    ConfigStore.Log(error);
                    preview.Foreground = FluentUi.Amber;
                    preview.Text = UiLanguage.T("Импорт не выполнен: ", "Import failed: ") + error.Message;
                }
            };
            bottom.Children.Add(apply);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.IsCancel = true;
            cancel.Click += delegate { dialog.DialogResult = false; };
            bottom.Children.Add(cancel);
            dialog.ShowDialog();
        }

        private static bool IsPurchaseCollection(CollectionDefinition collection)
        {
            return collection.Template == "shopping" || collection.Template == "wishlist";
        }

        private void EditEntry(bool isNew)
        {
            CollectionDefinition collection = CurrentCollection();
            CollectionEntry existing = isNew ? null : CurrentEntry(collection);
            if (!_canSave || collection == null || (!isNew && existing == null)) return;
            Window dialog = Dialog(this, isNew ? UiLanguage.T("Новая запись", "New entry") : UiLanguage.T("Изменить запись", "Edit entry"), 540, 620);
            DockPanel root = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = root;
            WrapPanel actions = new WrapPanel { Margin = new Thickness(0, 11, 0, 0) };
            DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);
            StackPanel fields = new StackPanel();
            ScrollViewer scroll = new ScrollViewer { Content = fields,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            FluentUi.StyleSettingsScroll(scroll);
            root.Children.Add(scroll);
            TextBox title = Input(existing == null ? "" : existing.Title, false);
            title.MaxLength = 200;
            FormRow(fields, UiLanguage.T("Название", "Name"), title);
            TextBox productUrl = Input(existing == null ? "" : existing.SourceUrl, false);
            productUrl.MaxLength = 2048;

            TextBox description = Input(existing == null ? "" : existing.Description, true);
            description.MaxLength = 5000;
            FormRow(fields, UiLanguage.T("Описание (необязательно)", "Description (optional)"), description);
            TextBox tags = Input(existing == null ? "" : String.Join(", ", existing.Tags.ToArray()), false);
            var shortFields = new Grid();
            shortFields.ColumnDefinitions.Add(new ColumnDefinition());
            shortFields.ColumnDefinitions.Add(new ColumnDefinition());
            var linkForm = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            var tagForm = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            FormRow(linkForm, UiLanguage.T("Ссылка (необязательно)", "Link (optional)"), productUrl);
            FormRow(tagForm, UiLanguage.T("Теги (через запятую)", "Tags (comma-separated)"), tags);
            Grid.SetColumn(tagForm, 1);
            shortFields.Children.Add(linkForm);
            shortFields.Children.Add(tagForm);
            fields.Children.Add(shortFields);
            shortFields.SizeChanged += delegate
            {
                bool compact = shortFields.ActualWidth < 410;
                if (shortFields.RowDefinitions.Count == 0)
                {
                    shortFields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    shortFields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }
                Grid.SetColumn(tagForm, compact ? 0 : 1);
                Grid.SetRow(tagForm, compact ? 1 : 0);
                Grid.SetColumnSpan(linkForm, compact ? 2 : 1);
                Grid.SetColumnSpan(tagForm, compact ? 2 : 1);
                linkForm.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 6, 0);
                tagForm.Margin = compact ? new Thickness(0) : new Thickness(6, 0, 0, 0);
            };
            if (collection.Fields.Count > 0)
            {
                var extraHeading = Label(UiLanguage.T("Поля подборки", "Collection fields"), 14, FluentUi.Foreground);
                extraHeading.Margin = new Thickness(0, 13, 0, 0);
                extraHeading.FontWeight = FontWeights.SemiBold;
                fields.Children.Add(extraHeading);
            }
            Dictionary<string, TextBox> values = new Dictionary<string, TextBox>(StringComparer.Ordinal);
            foreach (CollectionField field in collection.Fields)
            {
                CollectionValue existingValue = existing == null ? null :
                    existing.Values.Find(delegate(CollectionValue value) { return value.Key == field.Key; });
                TextBox input = Input(existingValue == null ? "" : existingValue.Value, field.Type == "multiline");
                input.MaxLength = field.Type == "multiline" ? 10000 : 1000;
                FormRow(fields, field.Name + (field.Type == "url" ? " (URL)" : ""), input);
                values.Add(field.Key, input);
            }
            // A new file/URL is copied to the private Images folder only when saving.
            // The source path or URL itself is never persisted in collections.json.
            string coverChoice = null;
            string coverSource = null;
            TextBlock coverStatus = Label(existing != null && !String.IsNullOrEmpty(existing.CoverFile)
                ? UiLanguage.T("Сейчас используется сохранённая обложка.", "Currently using the saved cover.")
                : UiLanguage.T("Обложка не выбрана.", "No cover selected."), 11, FluentUi.Secondary);
            coverStatus.Margin = new Thickness(0, 6, 0, 10);
            var coverDisplay = new StackPanel();
            var coverPreview = new Image
            {
                Width = 120, Height = 82, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            System.Windows.Automation.AutomationProperties.SetName(coverPreview,
                UiLanguage.T("Предпросмотр обложки", "Cover preview"));
            var coverPlaceholder = CollectionIconLabel("image-plus",
                UiLanguage.T("Нет изображения для предпросмотра", "No image to preview"));
            coverDisplay.Children.Add(coverPreview);
            coverDisplay.Children.Add(coverPlaceholder);
            coverDisplay.Children.Add(coverStatus);
            FormRow(fields, UiLanguage.T("Обложка записи (необязательно)", "Entry cover (optional)"), coverDisplay);
            WrapPanel coverButtons = new WrapPanel();
            fields.Children.Add(coverButtons);
            Button clearCover = ActionButton(UiLanguage.T("Убрать обложку", "Remove cover"), false);
            bool savedCover = existing != null && !String.IsNullOrEmpty(existing.CoverFile);
            Action<BitmapImage, bool> showCover = delegate(BitmapImage preview, bool canRemove)
            {
                coverPreview.Source = preview;
                coverPreview.Visibility = preview != null ? Visibility.Visible : Visibility.Collapsed;
                coverPlaceholder.Visibility = preview == null ? Visibility.Visible : Visibility.Collapsed;
                clearCover.Visibility = canRemove ? Visibility.Visible : Visibility.Collapsed;
            };
            showCover(savedCover ? ReadSavedCoverPreview(existing.CoverFile, 240) : null, savedCover);
            Button coverFile = ActionButton(UiLanguage.T("Выбрать файл…", "Select file…"), false);
            coverFile.Click += delegate
            {
                OpenFileDialog picker = new OpenFileDialog
                {
                    Title = UiLanguage.T("Обложка для записи", "Entry cover"), CheckFileExists = true,
                    Filter = UiLanguage.T("Изображения (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif", "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif")
                };
                if (picker.ShowDialog(dialog) != true) return;
                BitmapImage preview = ReadCollectionCoverPreview(picker.FileName, 240, 6L * 1024 * 1024);
                if (preview == null)
                {
                    MessageBox.Show(dialog, UiLanguage.T("Не удалось прочитать изображение. Выбери исправный файл не больше 6 МБ.",
                        "Could not read the image. Choose a valid file no larger than 6 MB."),
                        "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                coverChoice = "file"; coverSource = picker.FileName;
                showCover(preview, true);
                coverStatus.Text = UiLanguage.T("Новая обложка из файла: ", "New cover from file: ") + Path.GetFileName(picker.FileName);
            };
            coverButtons.Children.Add(coverFile);
            Button coverUrl = ActionButton(UiLanguage.T("Загрузить по ссылке…", "Load from link…"), false);
            coverUrl.Click += delegate
            {
                Window addressDialog = Dialog(dialog, UiLanguage.T("Обложка по ссылке", "Cover from link"), 470, 300);
                DockPanel addressRoot = new DockPanel { Margin = new Thickness(18) };
                addressDialog.Content = addressRoot;
                WrapPanel addressButtons = new WrapPanel { Margin = new Thickness(0, 13, 0, 0) };
                DockPanel.SetDock(addressButtons, Dock.Bottom);
                addressRoot.Children.Add(addressButtons);
                StackPanel addressForm = new StackPanel();
                addressRoot.Children.Add(addressForm);
                TextBox input = Input(coverChoice == "url" ? coverSource : "", false);
                FormRow(addressForm, UiLanguage.T("Прямая HTTP(S)-ссылка на изображение", "Direct HTTP(S) image link"), input);
                TextBlock addressError = Label("", 11, FluentUi.Amber);
                addressError.Margin = new Thickness(0, 9, 0, 0);
                addressForm.Children.Add(addressError);
                Button apply = ActionButton(UiLanguage.T("Использовать", "Use"), true);
                apply.IsDefault = true;
                apply.Click += delegate
                {
                    if (!IsValidWebAddress(input.Text.Trim()))
                    {
                        addressError.Text = UiLanguage.T("Укажи полный HTTP(S)-адрес изображения.", "Enter a complete HTTP(S) image address.");
                        return;
                    }
                    coverChoice = "url"; coverSource = input.Text.Trim();
                    showCover(null, true);
                    coverStatus.Text = UiLanguage.T("Новая обложка будет загружена при сохранении.", "The new cover will be downloaded when saving.");
                    addressDialog.DialogResult = true;
                };
                addressButtons.Children.Add(apply);
                Button close = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
                close.IsCancel = true;
                close.Click += delegate { addressDialog.DialogResult = false; };
                addressButtons.Children.Add(close);
                addressDialog.ShowDialog();
            };
            coverButtons.Children.Add(coverUrl);
            clearCover.Click += delegate
            {
                coverChoice = savedCover ? "remove" : null; coverSource = null;
                showCover(null, false);
                coverStatus.Text = UiLanguage.T("Обложка будет удалена из записи после сохранения.", "The cover will be removed from the entry after saving.");
            };
            coverButtons.Children.Add(clearCover);

            Button pasteProduct = ActionButton(UiLanguage.T("Заполнить из скопированного текста…", "From copied text…"), false);
            TextBlock fillStatus = Label(UiLanguage.T("Выдели на странице нужное название и описание, ", "Select the relevant name and description on the webpage, ") +
                UiLanguage.T("нажми Ctrl+C и открой импорт. Сайт из приложения не запрашивается.", "press Ctrl+C and open import. The app does not request the website."), 11,
                FluentUi.Secondary);
            fillStatus.Margin = new Thickness(0, 5, 0, 10);
            pasteProduct.Content = CollectionIconLabel("clipboard-paste", UiLanguage.T("Заполнить из скопированного текста…", "Fill from copied text…"));
            fields.Children.Insert(0, pasteProduct);
            fields.Children.Insert(1, fillStatus);
            pasteProduct.Click += delegate
            {
                Window pasted = Dialog(dialog, UiLanguage.T("Импорт из текста страницы", "Import from page text"), 620, 660);
                DockPanel pasteRoot = new DockPanel { Margin = new Thickness(18) };
                pasted.Content = pasteRoot;
                WrapPanel pasteButtons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
                DockPanel.SetDock(pasteButtons, Dock.Bottom);
                pasteRoot.Children.Add(pasteButtons);
                ScrollViewer pasteScroll = new ScrollViewer
                {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                };
                FluentUi.StyleSettingsScroll(pasteScroll);
                pasteRoot.Children.Add(pasteScroll);
                StackPanel pasteForm = new StackPanel();
                pasteScroll.Content = pasteForm;
                TextBlock howTo = Label(
                    UiLanguage.T("1. Открой страницу в браузере и выдели нужный текст. ", "1. Open the page in your browser and select the relevant text. ") +
                    UiLanguage.T("2. Скопируй выделение (Ctrl+C). 3. Вставь сюда и нажми «Распознать». ", "2. Copy the selection (Ctrl+C). 3. Paste it here and click Recognize. ") +
                    UiLanguage.T("4. Исправь предложенные данные и нажми «Применить».", "4. Correct the suggested values and click Apply."), 12, FluentUi.Secondary);
                howTo.Margin = new Thickness(0, 0, 0, 10);
                pasteForm.Children.Add(howTo);
                TextBox copied = Input("", true);
                copied.Height = 140;
                copied.MaxLength = 120000;
                FormRow(pasteForm, UiLanguage.T("Текст страницы или выбранного блока", "Page or selected block text"), copied);
                WrapPanel clipboardActions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                pasteForm.Children.Add(clipboardActions);
                Button fromClipboard = ActionButton(UiLanguage.T("Вставить из буфера", "Paste from clipboard"), false);
                fromClipboard.Click += delegate
                {
                    try
                    {
                        if (!Clipboard.ContainsText())
                        {
                            copied.Text = "";
                            return;
                        }
                        copied.Text = Clipboard.GetText();
                    }
                    catch (Exception clipboardError)
                    {
                        MessageBox.Show(pasted, UiLanguage.T("Не удалось прочитать буфер обмена: ", "Could not read clipboard: ") +
                            clipboardError.Message, "AppShelf",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                };
                clipboardActions.Children.Add(fromClipboard);
                Button recognize = ActionButton(UiLanguage.T("Распознать", "Recognize"), true);
                clipboardActions.Children.Add(recognize);

                TextBlock warning = Label(UiLanguage.T("Это предварительные значения. ", "These values are preliminary. ") +
                    UiLanguage.T("При копировании целой страницы заголовок и цена могут определиться неверно; ", "When copying an entire page, title and price may be identified incorrectly; ") +
                    UiLanguage.T("перед применением проверь их. Обложка добавляется отдельно.", "check them before applying. Add the cover separately."),
                    11, FluentUi.Secondary);
                warning.Margin = new Thickness(0, 9, 0, 12);
                pasteForm.Children.Add(warning);
                TextBox parsedTitle = Input("", false);
                parsedTitle.MaxLength = 200;
                FormRow(pasteForm, UiLanguage.T("Предполагаемое название", "Suggested name"), parsedTitle);
                TextBox parsedDescription = Input("", true);
                parsedDescription.Height = 95;
                parsedDescription.MaxLength = 5000;
                FormRow(pasteForm, UiLanguage.T("Описание", "Description"), parsedDescription);
                TextBox parsedPrice = Input("", false);
                parsedPrice.MaxLength = 120;
                FormRow(pasteForm, UiLanguage.T("Цена (ориентировочная)", "Estimated price"), parsedPrice);
                TextBox parsedBrand = Input("", false);
                parsedBrand.MaxLength = 200;
                FormRow(pasteForm, UiLanguage.T("Бренд", "Brand"), parsedBrand);
                TextBox parsedSku = Input("", false);
                parsedSku.MaxLength = 200;
                FormRow(pasteForm, UiLanguage.T("Артикул", "SKU"), parsedSku);
                TextBox parsedUrl = Input("", false);
                parsedUrl.MaxLength = 2048;
                FormRow(pasteForm, UiLanguage.T("Ссылка, если была в тексте", "Link, if present in text"), parsedUrl);

                TextBlock result = Label("", 11, FluentUi.Amber);
                result.Margin = new Thickness(0, 10, 0, 0);
                pasteForm.Children.Add(result);
                Button apply = ActionButton(UiLanguage.T("Применить к пустым полям", "Apply to empty fields"), true);
                apply.IsEnabled = false;
                pasteButtons.Children.Add(apply);
                Button cancelPaste = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
                cancelPaste.IsCancel = true;
                cancelPaste.Click += delegate { pasted.DialogResult = false; };
                pasteButtons.Children.Add(cancelPaste);
                recognize.Click += delegate
                {
                    try
                    {
                        PastedProductPreview product = ProductTextReader.Parse(copied.Text);
                        parsedTitle.Text = product.Title ?? "";
                        parsedDescription.Text = product.Description ?? "";
                        parsedPrice.Text = product.Price ?? "";
                        parsedBrand.Text = product.Brand ?? "";
                        parsedSku.Text = product.Sku ?? "";
                        parsedUrl.Text = product.SourceUrl ?? "";
                        result.Foreground = FluentUi.Secondary;
                        result.Text = UiLanguage.T("Проверь распознанные значения. Незаполненные поля можно дописать вручную.", "Review recognized values. You can fill remaining fields manually.");
                        apply.IsEnabled = true;
                    }
                    catch (Exception parseError)
                    {
                        ConfigStore.Log(parseError);
                        result.Foreground = FluentUi.Amber;
                        result.Text = UiLanguage.T("Не удалось распознать текст: ", "Could not recognize text: ") + parseError.Message;
                        apply.IsEnabled = false;
                    }
                };
                apply.Click += delegate
                {
                    if (!String.IsNullOrWhiteSpace(parsedUrl.Text) &&
                        !IsValidWebAddress(parsedUrl.Text.Trim()))
                    {
                        result.Foreground = FluentUi.Amber;
                        result.Text = UiLanguage.T("В поле ссылки нужен полный адрес HTTP(S).", "The link field requires a complete HTTP(S) address.");
                        return;
                    }
                    List<string> applied = new List<string>();
                    if (String.IsNullOrWhiteSpace(title.Text) &&
                        !String.IsNullOrWhiteSpace(parsedTitle.Text))
                    {
                        title.Text = parsedTitle.Text.Trim();
                        applied.Add(UiLanguage.T("название", "name"));
                    }
                    if (String.IsNullOrWhiteSpace(description.Text) &&
                        !String.IsNullOrWhiteSpace(parsedDescription.Text))
                    {
                        description.Text = parsedDescription.Text.Trim();
                        applied.Add(UiLanguage.T("описание", "description"));
                    }
                    if (String.IsNullOrWhiteSpace(productUrl.Text) &&
                        !String.IsNullOrWhiteSpace(parsedUrl.Text))
                    {
                        productUrl.Text = parsedUrl.Text.Trim();
                        applied.Add(UiLanguage.T("ссылка", "link"));
                    }
                    foreach (CollectionField field in collection.Fields)
                    {
                        TextBox target = values[field.Key];
                        if (!String.IsNullOrWhiteSpace(target.Text)) continue;
                        string key = (field.Key + " " + field.Name).ToLowerInvariant();
                        string supplied = null;
                        if (field.Type == "url" && (key.Contains("link") ||
                            key.Contains("url") || key.Contains("ссыл") ||
                            key.Contains("товар")))
                            supplied = !String.IsNullOrWhiteSpace(productUrl.Text)
                                ? productUrl.Text.Trim() : parsedUrl.Text.Trim();
                        else if (key.Contains("price") || key.Contains("cost") ||
                            key.Contains("цена") || key.Contains("стоимость"))
                            supplied = parsedPrice.Text.Trim();
                        else if (key.Contains("brand") || key.Contains("бренд") ||
                            key.Contains("производитель"))
                            supplied = parsedBrand.Text.Trim();
                        else if (key.Contains("sku") || key.Contains("артикул"))
                            supplied = parsedSku.Text.Trim();
                        if (String.IsNullOrWhiteSpace(supplied)) continue;
                        if (target.MaxLength > 0 && supplied.Length > target.MaxLength)
                            supplied = supplied.Substring(0, target.MaxLength);
                        target.Text = supplied;
                        applied.Add(field.Name);
                    }
                    fillStatus.Foreground = FluentUi.Secondary;
                    fillStatus.Text = applied.Count > 0
                        ? UiLanguage.T("Подставлено: ", "Filled: ") + String.Join(", ", applied.ToArray()) +
                          UiLanguage.T(". Проверь запись и сохрани её.", ". Review the entry and save it.")
                        : UiLanguage.T("Ничего не перезаписано: подходящие поля уже заполнены или отсутствуют.", "Nothing overwritten: matching fields are already filled or missing.");
                    pasted.DialogResult = true;
                };
                pasted.ShowDialog();
            };

            CheckBox completed = null;
            if (IsPurchaseCollection(collection))
            {
                completed = new CheckBox
                {
                    Content = collection.Template == "shopping" ? UiLanguage.T("Куплено", "Purchased") : UiLanguage.T("Приобретено", "Acquired"),
                    IsChecked = existing != null && existing.Completed,
                    Foreground = FluentUi.Foreground, Margin = new Thickness(0, 15, 0, 8)
                };
                fields.Children.Add(completed);
            }
            TextBlock error = Label("", 11, FluentUi.Amber);
            error.Margin = new Thickness(0, 10, 0, 0);
            fields.Children.Add(error);
            Button save = ActionButton(UiLanguage.T("Сохранить", "Save"), true);
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            save.IsDefault = true;
            bool saving = false;
            dialog.Closing += delegate(object sender, CancelEventArgs args)
            { if (saving) args.Cancel = true; };
            save.Click += async delegate
            {
                if (!ValidTitle(title.Text, 200))
                {
                    error.Text = UiLanguage.T("Название должно содержать от 1 до 200 символов.", "The name must contain 1 to 200 characters.");
                    return;
                }
                if (!String.IsNullOrWhiteSpace(productUrl.Text) &&
                    (productUrl.Text.Trim().Length > 2048 ||
                     !IsValidWebAddress(productUrl.Text.Trim())))
                {
                    error.Text = UiLanguage.T("Ссылка должна быть полным адресом HTTP(S).", "The link must be a complete HTTP(S) address.");
                    return;
                }
                List<string> uniqueTags = new List<string>();
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string rawTag in tags.Text.Split(','))
                {
                    string tag = rawTag.Trim();
                    if (tag.Length == 0) continue;
                    if (tag.Length > 60) { error.Text = UiLanguage.T("Тег не должен быть длиннее 60 символов.", "A tag must not exceed 60 characters."); return; }
                    if (seen.Add(tag)) uniqueTags.Add(tag);
                }
                foreach (CollectionField field in collection.Fields)
                {
                    string value = values[field.Key].Text.Trim();
                    if (field.Type == "url" && value.Length > 0)
                    {
                        Uri uri;
                        if (!Uri.TryCreate(value, UriKind.Absolute, out uri) ||
                            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                        {
                            error.Text = UiLanguage.T("Поле «", "Field «") + field.Name + UiLanguage.T("»: используй полный HTTP(S)-адрес.", "»: enter a complete HTTP(S) address.");
                            return;
                        }
                    }
                }
                CollectionDocument pending = _document.Copy();
                CollectionDefinition targetCollection = pending.Collections.Find(
                    delegate(CollectionDefinition item) { return item.Id == collection.Id; });
                if (targetCollection == null) return;
                CollectionEntry target;
                if (isNew)
                {
                    target = new CollectionEntry { Id = Guid.NewGuid().ToString("N") };
                    targetCollection.Entries.Add(target);
                }
                else
                    target = targetCollection.Entries.Find(
                        delegate(CollectionEntry entry) { return entry.Id == existing.Id; });
                if (target == null) return;
                target.Title = title.Text.Trim();
                target.SourceUrl = productUrl.Text.Trim();
                target.Description = description.Text.Trim();
                target.Tags = uniqueTags;
                target.Values.Clear();
                foreach (CollectionField field in collection.Fields)
                {
                    string value = values[field.Key].Text.Trim();
                    if (value.Length > 0)
                        target.Values.Add(new CollectionValue { Key = field.Key, Value = value });
                }
                if (completed != null) target.Completed = completed.IsChecked == true;
                string preparedCover = null;
                bool committed = false;
                saving = true;
                save.IsEnabled = false;
                cancel.IsEnabled = false;
                try
                {
                    if (coverChoice == "file")
                    {
                        string path = coverSource;
                        preparedCover = await Task.Run(delegate
                        { return CollectionStore.ImportCoverFile(path); });
                    }
                    else if (coverChoice == "url")
                    {
                        string url = coverSource;
                        preparedCover = await Task.Run(delegate
                        { return CollectionStore.ImportCoverUrl(url); });
                    }
                    if (coverChoice == "remove") target.CoverFile = null;
                    else if (preparedCover != null) target.CoverFile = preparedCover;
                    if (!SaveChanges(pending))
                    {
                        if (preparedCover != null) CollectionStore.DiscardPreparedCover(preparedCover);
                        return;
                    }
                    committed = true;
                    _selectedEntryId = target.Id;
                    RefreshEntries();
                    saving = false;
                    dialog.DialogResult = true;
                }
                catch (Exception imageError)
                {
                    ConfigStore.Log(imageError);
                    if (!committed && preparedCover != null)
                        CollectionStore.DiscardPreparedCover(preparedCover);
                    error.Text = committed ? UiLanguage.T("Запись сохранена, но обновление окна завершилось с ошибкой.", "Entry saved, but refreshing the window failed.")
                        : UiLanguage.T("Не удалось сохранить обложку: ", "Could not save cover: ") + imageError.Message;
                }
                finally
                {
                    saving = false;
                    save.IsEnabled = true;
                    cancel.IsEnabled = true;
                }
            };
            actions.Children.Add(save);
            cancel.IsCancel = true;
            cancel.Click += delegate { dialog.DialogResult = false; };
            actions.Children.Add(cancel);
            dialog.Loaded += delegate { title.Focus(); title.CaretIndex = title.Text.Length; };
            dialog.ShowDialog();
        }

        private void DeleteEntry()
        {
            CollectionDefinition collection = CurrentCollection();
            CollectionEntry entry = CurrentEntry(collection);
            if (!_canSave || entry == null) return;
            if (MessageBox.Show(this, UiLanguage.T("Удалить запись «", "Delete entry «") + entry.Title + "»?",
                UiLanguage.T("AppShelf — подборки", "AppShelf — Collections"), MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            CollectionDocument pending = _document.Copy();
            CollectionDefinition destination = pending.Collections.Find(
                delegate(CollectionDefinition item) { return item.Id == collection.Id; });
            if (destination == null) return;
            destination.Entries.RemoveAll(delegate(CollectionEntry item) { return item.Id == entry.Id; });
            if (!SaveChanges(pending)) return;
            _selectedEntryId = null;
            RefreshEntries();
        }

        private void ConfirmEntry()
        {
            CollectionDefinition group = CurrentCollection();
            CollectionEntry entry = CurrentEntry(group);
            if (!_canSave || entry == null) return;
            CollectionDocument pending = _document.Copy();
            CollectionDefinition selectedGroup = pending.Collections.Find(
                delegate(CollectionDefinition item) { return item.Id == group.Id; });
            CollectionEntry selectedEntry = selectedGroup.Entries.Find(
                delegate(CollectionEntry item) { return item.Id == entry.Id; });
            selectedEntry.History.Add(new CollectionAction
            {
                AtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Label = group.ConfirmationLabel
            });
            if (IsPurchaseCollection(group)) selectedEntry.Completed = true;
            if (!SaveChanges(pending)) return;
            RefreshEntries();
        }

        // All selected tags must match. Recent confirmations reduce the chance but
        // never remove an entry from the random draw.
        private static double Weight(CollectionEntry entry, DateTime nowUtc)
        {
            if (entry.History.Count == 0) return 1.0;
            DateTime last;
            if (!DateTime.TryParse(entry.History[entry.History.Count - 1].AtUtc,
                CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out last))
                return 1.0;
            double days = Math.Max(0.0, (nowUtc - last.ToUniversalTime()).TotalDays);
            return 0.25 + 0.75 * (1.0 - Math.Exp(-days / 14.0));
        }

        private void ChooseRandom()
        {
            CollectionDefinition group = CurrentCollection();
            List<CollectionEntry> choices = FilteredEntries(group);
            if (choices.Count == 0) return;
            List<CollectionEntry> eligible = new List<CollectionEntry>(choices);
            // Avoid showing the same item twice in a row when alternatives exist.
            if (eligible.Count > 1 && _lastRandomEntryId != null) eligible.RemoveAll(
                delegate(CollectionEntry item) { return item.Id == _lastRandomEntryId; });
            double total = 0;
            DateTime now = DateTime.UtcNow;
            foreach (CollectionEntry item in eligible) total += Weight(item, now);
            double target = _random.NextDouble() * total;
            CollectionEntry chosen = eligible[eligible.Count - 1];
            foreach (CollectionEntry item in eligible)
            {
                target -= Weight(item, now);
                if (target <= 0) { chosen = item; break; }
            }
            _selectedEntryId = chosen.Id;
            _lastRandomEntryId = chosen.Id;
            _choose.Content = UiLanguage.T("Другой вариант", "Another choice");
            _refreshing = true;
            try
            {
                foreach (ListBoxItem row in _entriesList.Items)
                    if ((string)row.Tag == chosen.Id) { _entriesList.SelectedItem = row; break; }
            }
            finally { _refreshing = false; }
            RefreshDetails();
        }
    }

    public sealed partial class MainWindow
    {
        private CollectionsWindow _collectionsWindow;

        private void ShowCollectionsWindow()
        {
            if (_config.ShowCollections == false) return;
            if (_collectionsWindow != null)
            {
                if (_collectionsWindow.WindowState == WindowState.Minimized)
                    _collectionsWindow.WindowState = WindowState.Normal;
                _collectionsWindow.Activate();
                return;
            }
            _collectionsWindow = new CollectionsWindow(this);
            _collectionsWindow.Closed += delegate { _collectionsWindow = null; };
            _collectionsWindow.Show();
        }
    }
}
