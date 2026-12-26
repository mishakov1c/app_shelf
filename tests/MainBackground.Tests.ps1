# Windows PowerShell 5.1 -STA. Real WPF windows; isolated data and no monitor/network startup.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$temp = Join-Path $env:LOCALAPPDATA ('Temp\opencode\AppShelf-Background-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$previous = $env:APPSHELF_TEST_DATA
$env:APPSHELF_TEST_DATA = $temp
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $sources = @()
    foreach ($file in @('AppShelf.cs','AppShelfExtras.cs','FluentUi.cs','Reminders.cs','SqliteReminderStore.cs','WeatherProviders.cs','BackupManager.cs','VersionInfo.cs','SiteLinks.cs','WindowsIntegration.cs','MediaPcRemote.cs','MediaPcRemoteUi.cs','ThirdParty/MediaQr/BitArrayExtensions.cs','ThirdParty/MediaQr/DataTooLongException.cs','ThirdParty/MediaQr/Objects.cs','ThirdParty/MediaQr/QrCode.cs','ThirdParty/MediaQr/QrSegment.cs','ThirdParty/MediaQr/ReedSolomonGenerator.cs','Collections.cs','CollectionsWindow.cs','AppUpdate.cs','AppUpdateWindow.cs','PluginPackages.cs','PluginManagerWindow.cs','PluginProtocol.cs','PluginRuntime.cs','PluginWidgetView.cs')) {
        $text = [IO.File]::ReadAllText((Join-Path $root $file))
        if ($file -eq 'AppShelf.cs') {
            $anchor = 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf"'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Data isolation anchor missing.' }
            $text = $text.Replace($anchor, 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"')
            $text = $text.Replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppShelf"', 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "Local"')
            $anchor = 'bool? savedSettings = dialog.ShowDialog();'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Settings boundary missing.' }
            $text = $text.Replace($anchor, 'bool? savedSettings = BackgroundTests.Settings(dialog);')
            $errorDialog = 'MessageBox.Show\(this, title \+ "\\n\\n" \+ error.Message \+\s*(?:"[^"\r\n]*"|UiLanguage\.T\("[^"\r\n]*", "[^"\r\n]*"\)) \+ ConfigStore.LogPath, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error\);'
            if ([regex]::Matches($text, $errorDialog).Count -ne 1) { throw 'Error dialog boundary missing.' }
            $text = [regex]::Replace($text, $errorDialog, 'BackgroundTests.SaveErrors++;')
        }
        if ($file -eq 'FluentUi.cs') {
            $anchors = @{
                'if (picker.ShowDialog(_dialog) == true) AddFiles(picker.FileNames, true);' = 'AddFiles(BackgroundTests.ImageSelection, true);'
                'if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;' = ''
                'BackgroundRotationSettings.LocalPath(picker.SelectedPath, false);' = 'BackgroundRotationSettings.LocalPath(BackgroundTests.FolderSelection, false);'
                'return Select(Candidates(settings, token), previous, new Random(seed), token, maxWidth, maxHeight);' = 'BackgroundTests.BeforeRotationDecode(token); return Select(Candidates(settings, token), previous, new Random(seed), token, maxWidth, maxHeight);'
            }
            foreach ($key in $anchors.Keys) {
                if ($text.Split(@($key), [StringSplitOptions]::None).Length -ne 2) { throw "Fixture boundary missing: $key" }
                $text = $text.Replace($key, $anchors[$key])
            }
        }
        $text = $text.Replace('WindowsStartup.Apply(enable, hidden);', '').Replace('WindowsStartup.WriteRaw(previousRunValue);', '')
        $sources += $text.Replace('SiteLinks.FetchFavicon(site)', 'false')
    }
    $sources += @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppShelf;

public static class BackgroundTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int passed, failed, unhandled;
    public static int SaveErrors;
    private static Action<Window> settings;
    private static object Get(MainWindow w, string name) { return typeof(MainWindow).GetField(name, Private).GetValue(w); }
    private static void Set(MainWindow w, string name, object value) { typeof(MainWindow).GetField(name, Private).SetValue(w, value); }
    private static object Call(MainWindow w, string name) {
        try { return typeof(MainWindow).GetMethod(name, Private).Invoke(w, null); }
        catch (TargetInvocationException ex) { throw ex.InnerException; }
    }
    private static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static void Drain() { Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {})); }
    private static void Case(string name, Action test) {
        try { test(); passed++; Console.WriteLine("PASS " + name); }
        catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex); }
    }
    private static List<T> Controls<T>(DependencyObject root) where T : DependencyObject {
        List<T> result = new List<T>(); if (root is T) result.Add((T)root);
        foreach (object child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject) result.AddRange(Controls<T>((DependencyObject)child));
        return result;
    }
    private static AppConfig Load() {
        string warning; bool safe; AppConfig c = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Config load failed: " + warning); return c;
    }
    private static void Seed(string preset) {
        AppConfig c = new AppConfig { MainBackgroundPreset = preset, ShowNetwork = false, ShowWeather = false,
            ShowPomodoro = false, RdpKeepAwake = false, MinimizeToTray = false, GroupingEnabled = true,
            SettingsLastSection = "appearance", TileDisplayMode = "normal", BottomPanelMode = "categories" };
        c.Groups.Add("Тестовая группа");
        Directory.CreateDirectory(ConfigStore.DirectoryPath);
        string path = Path.Combine(ConfigStore.DirectoryPath, "fixture.cmd");
        File.WriteAllText(path, "@echo off\r\n");
        c.Items.Add(new AppItem { Name = "Тестовое приложение", Path = path, Group = "Тестовая группа" });
        ConfigStore.Save(c);
    }
    private static MainWindow Open() {
        MainWindow w = new MainWindow();
        w.SourceInitialized -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), w,
            typeof(MainWindow).GetMethod("OnWindowSourceInitialized", Private));
        Set(w, "_weatherTimer", new DispatcherTimer());
        w.ShowInTaskbar = false; w.Show(); Drain();
        Assert(PresentationSource.FromVisual(w) != null, "No real WPF source");
        return w;
    }
    private static DockPanel Content(MainWindow w) { return (DockPanel)Get(w, "_mainBackgroundHost"); }
    private static void Background(MainWindow w, string preset) {
        DockPanel grid = Content(w); Brush brush = grid.Background;
        Assert(brush != null && brush.IsFrozen, "Background is missing or mutable");
        if (preset == "classic") Assert(Object.ReferenceEquals(brush, FluentUi.Background), "Classic background changed");
        else {
            DrawingBrush drawing = brush as DrawingBrush; Assert(drawing != null, "Drawing background missing");
            if (preset == "blue-arcs")
                Assert(Math.Abs(drawing.Viewbox.Width - grid.ActualWidth) < 0.01 &&
                    Math.Abs(drawing.Viewbox.Height - grid.ActualHeight) < 0.01, "Arcs use stale viewport dimensions");
        }
        List<Expander> groups = Controls<Expander>((DependencyObject)Get(w, "_tileHost"));
        Assert(groups.Count >= 1, "Grouped tiles disappeared");
        Border card = (Border)groups[0].Parent;
        Assert(card.Background.IsFrozen && card.BorderBrush.IsFrozen && card.BorderThickness.Left == 1,
            "Group surface/frame missing");
        if (preset == "classic")
            Assert(Object.ReferenceEquals(card.Background, FluentUi.Surface) &&
                Object.ReferenceEquals(card.BorderBrush, FluentUi.BorderColor), "Classic group styling changed");
        else {
            LinearGradientBrush fill = card.Background as LinearGradientBrush;
            Assert(fill != null && fill.GradientStops[0].Color.A < 255, "Translucent group gradient missing");
            Assert(((SolidColorBrush)card.BorderBrush).Color == ((SolidColorBrush)FluentUi.MainGroupBorder(preset)).Color,
                "Group border does not match preset");
        }
        Assert(Controls<Button>((DependencyObject)Get(w, "_tileHost")).Exists(b => b.Tag is AppItem),
            "Tiles disappeared");
    }
    private static void Picture(FrameworkElement view, string name) {
        view.UpdateLayout();
        RenderTargetBitmap bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),
            (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        DrawingVisual visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush(view), null, new Rect(0, 0, view.ActualWidth, view.ActualHeight));
        bitmap.Render(visual);
        PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (FileStream stream = File.Create(Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), name + ".png")))
            encoder.Save(stream);
    }
    private static void Click(Window dialog, string text) {
        foreach (Button b in Controls<Button>(dialog)) if (Convert.ToString(b.Content) == text) {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); return;
        }
        throw new Exception("Button missing: " + text);
    }
    private static ComboBox Presets(Window dialog) {
        foreach (ComboBox combo in Controls<ComboBox>(dialog))
            foreach (object entry in combo.Items) {
                ComboBoxItem item = entry as ComboBoxItem;
                if (item != null && Object.Equals(item.Tag, "blue-arcs")) return combo;
            }
        throw new Exception("Background selector missing");
    }
    private static Slider PanelSlider(Window dialog) {
        List<Slider> sliders = Controls<Slider>(dialog).FindAll(s => s.Name == "PanelOpacitySlider");
        Assert(sliders.Count == 1 && sliders[0].Minimum == 0 && sliders[0].Maximum == 100,
            "Expected one shared panel slider spanning 0 to 100");
        return sliders[0];
    }
    private static void CheckPanels(MainWindow w, int percent) {
        DockPanel host = Content(w);
        Border top = (Border)Get(w, "_headerBorder"), bottom = (Border)Get(w, "_footerBorder");
        Assert(host.Background != null && host.Background.Opacity == 1 &&
            top.Parent == host && bottom.Parent == host && ((FrameworkElement)Get(w, "_mainContentGrid")).Parent == host,
            "Wallpaper must span the header, content and footer");
        Border leftPlate = (Border)Get(w, "_headerLeftPlate"), rightPlate = (Border)Get(w, "_headerRightPlate");
        Assert(top.Background == Brushes.Transparent && leftPlate.Background is LinearGradientBrush &&
            rightPlate.Background == leftPlate.Background && bottom.Background is SolidColorBrush &&
            !leftPlate.IsHitTestVisible && !rightPlate.IsHitTestVisible && top.Opacity == 1 && top.Child.Opacity == 1,
            "Header must paint only the two command groups over the wallpaper");
        foreach (Border panel in new Border[] { leftPlate, rightPlate, bottom }) {
            Assert(panel.Background.IsFrozen && Math.Abs(panel.Background.Opacity - percent / 100.0) < 0.0001,
                "Unexpected panel background at " + percent);
            Assert(panel.Opacity == 1 && bottom.Child.Opacity == 1, "Panel controls faded with their background");
        }
        TextBox input = (TextBox)Get(w, "_search");
        Border search = (Border)Get(w, "_panelSearchCard");
        Assert(top.BorderBrush == Brushes.Transparent && bottom.BorderBrush == Brushes.Transparent &&
            search.BorderBrush != Brushes.Transparent &&
            top.BorderThickness.Bottom == 1 && bottom.BorderThickness.Top == 1,
            "Panel edges should not add visible lines or change the search border and panel spacing");
        Assert(input.Opacity == 1 && input.Foreground.Opacity == 1 && input.CaretBrush.Opacity == 1 &&
            input.Background == Brushes.Transparent && search.Opacity == 1 &&
            Math.Abs(search.Background.Opacity - (0.72 + percent * 0.0028)) < 0.0001,
            "The search background must fade without fading text or caret");
        foreach (string field in new string[] { "_panelAddButton", "_panelMoreButton", "_panelSearchButton", "_footerMuteButton" })
        {
            Button button = (Button)Get(w, field);
            double expected = field == "_panelAddButton" ? (0.84 + percent * 0.0016) : (0.80 + percent * 0.002);
            Assert(button.Opacity == 1 && button.Foreground.Opacity == 1 &&
                Math.Abs(button.Background.Opacity - expected) < 0.0001, "Unexpected button backdrop: " + field);
        }
        Panel strip = (Panel)Get(w, "_bottomCompactItems");
        Button mute = (Button)Get(w, "_footerMuteButton");
        w.UpdateLayout();
        Button searchButton = (Button)Get(w, "_panelSearchButton");
        Button moreButton = (Button)Get(w, "_panelMoreButton");
        Assert(Object.ReferenceEquals(mute.Parent, searchButton.Parent) &&
            Object.ReferenceEquals(mute.Parent, moreButton.Parent) &&
            ((Panel)Get(w, "_bottomIndicatorRow")).Children.Count == 1 &&
            ((Panel)Get(w, "_bottomIndicatorRow")).Children[0] == strip,
            "Mute must share the upper command row and consume no footer space");
        foreach (UIElement element in strip.Children)
        {
            Button button = element as Button;
            if (button != null)
                Assert(button.Opacity == 1 && button.Margin.Top == 0 && button.Margin.Bottom == 0 &&
                    button.BorderThickness == new Thickness(0) && button.Background == Brushes.Transparent,
                    "Main footer indicators must use the shared backdrop without individual frames");
        }
        Panel footerRow = (Panel)Get(w, "_bottomIndicatorRow");
        TextBlock ink = Controls<TextBlock>(strip).Find(t => t.IsVisible);
        Assert(ink != null && (ink.Effect != null) == (percent < 65) &&
            footerRow.Resources.Contains(typeof(TextBlock)) == (percent < 65),
            "Actual footer indicator ink must follow low-opacity readability");
        Assert(FluentUi.Surface.Opacity == 1 && FluentUi.SurfaceRaised.Opacity == 1,
            "Panel preview changed a shared brush");
    }
    private static Slider Opacity(Window dialog) {
        foreach (Slider control in Controls<Slider>(dialog))
            if (control.Minimum == 50 && control.Maximum == 100) return control;
        throw new Exception("Group opacity slider missing");
    }
    private static Slider TileSize(Window dialog) {
        foreach (Slider control in Controls<Slider>(dialog))
            if (control.Minimum == 75 && control.Maximum == 125) return control;
        throw new Exception("Tile-size slider missing");
    }
    public static bool? Settings(Window dialog) {
        Exception error = null; dialog.ShowInTaskbar = false;
        dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
            try { settings(dialog); } catch (Exception ex) { error = ex; }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }));
        bool? result = dialog.ShowDialog(); if (error != null) throw error; return result;
    }
    private static void ReopenProcess(string preset) {
        ProcessStartInfo start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--reopen " + preset);
        start.UseShellExecute = false;
        using (Process child = Process.Start(start)) {
            if (!child.WaitForExit(20000)) { child.Kill(); child.WaitForExit(); throw new Exception("Reopen process timed out"); }
            Assert(child.ExitCode == 0, "Preset did not survive process restart");
        }
    }

    public static string[] ImageSelection;
    public static string FolderSelection;
    public static System.Threading.ManualResetEventSlim HoldRotation;
    public static void BeforeRotationDecode(System.Threading.CancellationToken token)
    {
        var hold = HoldRotation;
        if (hold != null) hold.Wait(token);
    }
    private static T Tagged<T>(DependencyObject parent, string tag) where T : FrameworkElement
    {
        T value = Controls<T>(parent).Find(i => Object.Equals(i.Tag, tag));
        Assert(value != null, "Missing tagged control: " + tag);
        return value;
    }
    private static void Press(DependencyObject parent, string tag)
    {
        Button button = Tagged<Button>(parent, tag);
        Assert(button.IsEnabled, "Disabled button: " + tag);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void Until(Func<bool> predicate, string description)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        do
        {
            Drain();
            if (predicate()) return;
            System.Threading.Thread.Sleep(15);
        } while (elapsed.ElapsedMilliseconds < 5000);
        throw new Exception("Timed out: " + description);
    }
    private static void CallPower(MainWindow window, int code)
    {
        typeof(MainWindow).GetMethod("BackgroundPowerEvent", Private).Invoke(window, new object[] { code });
    }
    private static string StateFile { get { return Path.Combine(ConfigStore.LocalDataDirectory, "background-rotation-last.txt"); } }
    private static BackgroundRotationImage CurrentImage(MainWindow w) { return Get(w, "_backgroundImage") as BackgroundRotationImage; }
    private static void WaitForImage(MainWindow w, string expected, string reason)
    {
        Until(delegate { return CurrentImage(w) != null && CurrentImage(w).Name == expected &&
            Get(w, "_backgroundRequest") == null; }, reason);
    }
    private static void Next(MainWindow w)
    {
        MenuItem command = (MenuItem)Get(w, "_nextBackgroundMenuItem");
        Assert(command.Visibility == Visibility.Visible && command.IsEnabled, "Next background unavailable");
        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }
    private static void FixturePicture(string path, int width, int height, Color start, Color stop)
    {
        RenderTargetBitmap bmp = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        DrawingVisual surface = new DrawingVisual();
        using (DrawingContext stage = surface.RenderOpen())
        {
            stage.DrawRectangle(new LinearGradientBrush(start, stop, 32), null, new Rect(0,0,width,height));
            stage.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), null,
                new Point(width*0.7, height*0.31), width*0.22, height*0.36);
        }
        bmp.Render(surface);
        BitmapEncoder encoder = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            ? (BitmapEncoder)new JpegBitmapEncoder() : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (FileStream stream = File.Create(path)) encoder.Save(stream);
    }
    private static void BackgroundProof(FrameworkElement visual, string name)
    {
        string folder = Environment.GetEnvironmentVariable("APPSHELF_BACKGROUND_SHOTS");
        if (String.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        visual.UpdateLayout();
        int width = (int)Math.Ceiling(visual.ActualWidth), height = (int)Math.Ceiling(visual.ActualHeight);
        Assert(width > 0 && height > 0, "Could not render " + name);
        RenderTargetBitmap bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        DrawingVisual canvas = new DrawingVisual();
        using (DrawingContext dc = canvas.RenderOpen())
            dc.DrawRectangle(new VisualBrush(visual), null, new Rect(0, 0, width, height));
        bitmap.Render(canvas);
        PngBitmapEncoder png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using (FileStream stream = File.Create(Path.Combine(folder, name + ".png"))) png.Save(stream);
    }
    private static RenderTargetBitmap RenderMainUi(FrameworkElement visual)
    {
        visual.UpdateLayout();
        int width = (int)Math.Ceiling(visual.ActualWidth), height = (int)Math.Ceiling(visual.ActualHeight);
        Assert(width > 0 && height > 0, "Could not render main UI");
        RenderTargetBitmap bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (DrawingContext dc = drawing.RenderOpen())
            dc.DrawRectangle(new VisualBrush(visual), null, new Rect(0, 0, width, height));
        bitmap.Render(drawing);
        return bitmap;
    }

    private static void MainUiProof(FrameworkElement visual, string name)
    {
        string folder = Environment.GetEnvironmentVariable("APPSHELF_MAIN_SEARCH_SHOTS");
        if (String.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        PngBitmapEncoder png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(RenderMainUi(visual)));
        using (FileStream stream = File.Create(Path.Combine(folder, name + ".png"))) png.Save(stream);
    }

    private static double LinearSrgb(byte x)
    {
        double channel = x / 255.0;
        return channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4);
    }

    private static double Luminance(Color color)
    {
        return .2126 * LinearSrgb(color.R) + .7152 * LinearSrgb(color.G) + .0722 * LinearSrgb(color.B);
    }


    private static void WaitSearchMotion()
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(280);
        while (DateTime.UtcNow < deadline)
        {
            System.Threading.Thread.Sleep(10);
            Drain();
        }
    }

    private static DragEventArgs DockedGroupDrag(FrameworkElement target, DataObject data, RoutedEvent route, Point point)
    {
        var constructor = typeof(DragEventArgs).GetConstructor(Private, null,
            new[] { typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point) }, null);
        Assert(constructor != null, "Hosted WPF DragEventArgs constructor unavailable");
        var gesture = (DragEventArgs)constructor.Invoke(new object[] { data, DragDropKeyStates.LeftMouseButton,
            DragDropEffects.Move, target, point });
        gesture.RoutedEvent = route;
        target.RaiseEvent(gesture);
        Drain();
        return gesture;
    }

    private static void CheckOptInHeaderGroup()
    {
        Seed("graphite");
        AppConfig cfg = Load();
        cfg.InterfaceLanguage = UiLanguage.English;
        cfg.GroupLayoutMode = "canvas";
        cfg.CanvasInitialized = true;
        string name = cfg.Groups[0];
        string key = "app:" + name;
        cfg.Items[0].Name = "Shared fixture first";
        string second = "Second header fixture with a comparatively long group name";
        cfg.Groups.Add(second);
        string secondPath = Path.Combine(ConfigStore.DirectoryPath, "fixture-second.cmd");
        File.WriteAllText(secondPath, "@echo off\r\n");
        cfg.Items.Add(new AppItem { Name = "Shared fixture second", Path = secondPath, Group = second });
        cfg.CanvasPositions = new Dictionary<string, FreeCanvasRect> {
            { key, new FreeCanvasRect(1, 3, 10, 3) }
        };
        ConfigStore.Save(cfg);
        MainWindow w = Open();
        try
        {
            // CI runs on a 1024-wide synthetic desktop. Test a genuinely wide
            // DIP layout independently of Win32's maximum tracked window size.
            Content(w).LayoutTransform = new ScaleTransform(0.75, 0.75);
            w.Width = 1350; w.Height = 650; w.UpdateLayout(); Drain();
            StackPanel host = (StackPanel)Get(w, "_mainHeaderGroupHost");
            Grid reservation = (Grid)Get(w, "_mainHeaderSearchReservation");
            Assert(host.Children.Count == 0, "Existing saved group moved without explicit placement");
            DockPanel groupHeader = Controls<DockPanel>(Content(w)).Find(p =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(p) == "main-app-group-header");
            Assert(groupHeader != null && groupHeader.ContextMenu != null, "Group context menu unavailable");
            MenuItem place = null;
            foreach (object row in groupHeader.ContextMenu.Items)
            {
                var menu = row as MenuItem;
                if (menu != null && Object.Equals(menu.Header, "Place in the upper area")) place = menu;
            }
            Assert(place != null && place.IsEnabled, "Explicit upper area action not offered");
            place.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Until(delegate { return host.Children.Count > 0; }, "group mounted in actual upper area");
            w.UpdateLayout();
            Border realCard = (Border)host.Children[0];
            Assert(realCard.Child is Expander &&
                Controls<Button>(realCard).FindAll(b => b.Tag is AppItem).Count == 1 &&
                Controls<Button>(Content(w)).FindAll(b => b.Tag is AppItem).Count == 2,
                "Header placement duplicated or substituted the actual group or launcher");
            var box = realCard.TransformToAncestor(Content(w)).TransformBounds(new Rect(realCard.RenderSize));
            var searchBox = reservation.TransformToAncestor(Content(w)).TransformBounds(new Rect(reservation.RenderSize));
            Assert(box.Right <= searchBox.Left + 0.5 && box.Top < searchBox.Bottom,
                "Actual group sits below or overlaps the reserved upper search field");
            typeof(MainWindow).GetMethod("SetMainHeaderGroup", Private).Invoke(w, new object[] { second });
            w.UpdateLayout();
            var desiredHeaderWidths = (List<double>)Get(w, "_mainHeaderRequestedWidths");
            Grid middleHeader = (Grid)Get(w, "_mainHeaderMiddle");
            string geometry = String.Format("central {0:0.0} DIP, reserve {1:0.0}, requested [{2}], mounted {3}",
                middleHeader.ActualWidth, reservation.ActualWidth, String.Join(", ", desiredHeaderWidths), host.Children.Count);
            Assert(desiredHeaderWidths.Count == 2 &&
                middleHeader.ActualWidth - reservation.ActualWidth >= desiredHeaderWidths[0] + 8 + desiredHeaderWidths[1],
                "Wide fixture must offer space for two whole groups: " + geometry);
            Until(delegate { return host.Children.Count == 2; }, "two real groups in the free central area: " + geometry);
            w.UpdateLayout();
            Rect firstGroupBounds = ((Border)host.Children[0]).TransformToAncestor(Content(w)).TransformBounds(new Rect(((Border)host.Children[0]).RenderSize));
            Rect secondGroupBounds = ((Border)host.Children[1]).TransformToAncestor(Content(w)).TransformBounds(new Rect(((Border)host.Children[1]).RenderSize));
            Rect reservedSearchBounds = reservation.TransformToAncestor(Content(w)).TransformBounds(new Rect(reservation.RenderSize));
            Assert(firstGroupBounds.Right <= secondGroupBounds.Left + 0.5 && secondGroupBounds.Right <= reservedSearchBounds.Left + 0.5,
                "Two real header groups collide with each other or the search reservation");
            foreach (Border dockedGroup in host.Children)
            {
                var dockedHeader = (DockPanel)((Expander)dockedGroup.Child).Header;
                var label = (TextBlock)dockedHeader.Children[dockedHeader.Children.Count - 1];
                var countLabel = Controls<TextBlock>(dockedHeader).Find(control =>
                    Object.Equals(control.Tag, "MainHeaderGroupCount"));
                Assert(label.TextWrapping == TextWrapping.NoWrap &&
                    label.TextTrimming == TextTrimming.CharacterEllipsis &&
                    Convert.ToString(label.ToolTip).StartsWith(label.Text, StringComparison.Ordinal) &&
                    System.Windows.Automation.AutomationProperties.GetName(label) == Convert.ToString(label.ToolTip) &&
                    countLabel != null && countLabel.Text == "1",
                    "Docked title must keep its complete accessible caption and a separate visible count");
                Rect labelBounds = label.TransformToAncestor(dockedHeader).TransformBounds(new Rect(label.RenderSize));
                Rect countBounds = countLabel.TransformToAncestor(dockedHeader).TransformBounds(new Rect(countLabel.RenderSize));
                Assert(countBounds.Width > 0 && labelBounds.Right <= countBounds.Left + 0.5,
                    "Docked name overlaps the visible count");
            }
            MainUiProof(Content(w), "main-top-center-group");

            Button searchToggle = (Button)Get(w, "_panelSearchButton");
            Button addButton = (Button)Get(w, "_panelAddButton");
            Button muteButton = (Button)Get(w, "_footerMuteButton");
            Button menuButton = (Button)Get(w, "_panelMoreButton");
            FrameworkElement[] toolbarActions = { addButton, searchToggle, muteButton, menuButton };
            Func<FrameworkElement, Rect> bounds = element =>
                element.TransformToAncestor(Content(w)).TransformBounds(new Rect(element.RenderSize));
            Rect[] originalActions = Array.ConvertAll(toolbarActions, element => bounds(element));
            searchToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); WaitSearchMotion();
            TextBox input = (TextBox)Get(w, "_search");
            Assert(input.IsKeyboardFocusWithin, "Opening search beside docked groups did not focus the input");
            input.Text = "Shared fixture"; WaitSearchMotion(); w.UpdateLayout();
            Assert(host.Children.Count == 2 &&
                Controls<Button>(Content(w)).FindAll(button => button.Tag is AppItem).Count == 2,
                "Search matching both groups removed or duplicated a docked launcher");
            Border openSearchCard = (Border)Get(w, "_panelSearchCard");
            Rect openSearchBounds = bounds(openSearchCard);
            Rect openFirstGroup = bounds((Border)host.Children[0]);
            Rect openSecondGroup = bounds((Border)host.Children[1]);
            Assert(openSearchCard.IsVisible && Math.Abs(openFirstGroup.X - firstGroupBounds.X) < 0.5 &&
                Math.Abs(openFirstGroup.Y - firstGroupBounds.Y) < 0.5 &&
                Math.Abs(openSecondGroup.X - secondGroupBounds.X) < 0.5 &&
                Math.Abs(openSecondGroup.Y - secondGroupBounds.Y) < 0.5 &&
                openFirstGroup.Width == firstGroupBounds.Width && openFirstGroup.Height == firstGroupBounds.Height &&
                openSecondGroup.Width == secondGroupBounds.Width && openSecondGroup.Height == secondGroupBounds.Height &&
                openSecondGroup.Right <= openSearchBounds.Left + 0.5 &&
                openSearchBounds.Left >= reservedSearchBounds.Left - 0.5 &&
                openSearchBounds.Right <= bounds(searchToggle).Left + 0.5,
                "Opening or filtering search moved, resized or overlapped the docked groups");
            for (int actionIndex = 0; actionIndex < toolbarActions.Length; actionIndex++)
                Assert(bounds(toolbarActions[actionIndex]).Equals(originalActions[actionIndex]),
                    "Opening search moved or resized a toolbar action");
            MainUiProof(Content(w), "main-top-center-groups-search-open");
            searchToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); WaitSearchMotion();
            Assert(!openSearchCard.IsVisible && input.Text.Length == 0, "Search did not close and clear beside docked groups");

            var originalFirstCard = (Border)host.Children[0];
            var originalSecondCard = (Border)host.Children[1];
            var genuineTopData = new DataObject("AppShelf.InternalMainHeaderGroup", second);
            var forgedTopData = new DataObject("AppShelf.InternalMainHeaderGroup", name);
            var bodyDragData = new DataObject("AppShelf.InternalGroupName", second);
            Set(w, "_mainHeaderDragSource", second);
            try
            {
                var leftTarget = new Point(8, 10);
                var rightTarget = new Point(originalFirstCard.ActualWidth - 8, 10);
                Assert(DockedGroupDrag(originalFirstCard, forgedTopData, DragDrop.DragOverEvent, leftTarget).Effects == DragDropEffects.None &&
                    DockedGroupDrag(originalFirstCard, forgedTopData, DragDrop.DropEvent, leftTarget).Effects == DragDropEffects.None,
                    "Private drag payload that does not match the live source was accepted");
                DockedGroupDrag(originalFirstCard, bodyDragData, DragDrop.DragOverEvent, leftTarget);
                DockedGroupDrag(originalFirstCard, bodyDragData, DragDrop.DropEvent, leftTarget);
                Assert(host.Children[0] == originalFirstCard && Load().MainHeaderGroups[0] == name,
                    "Ordinary canvas payload mutated the docked order");

                Assert(DockedGroupDrag(originalFirstCard, genuineTopData, DragDrop.DragOverEvent, leftTarget).Effects == DragDropEffects.Move &&
                    host.Children[0] == originalFirstCard, "Valid left-half DragOver failed or wrote before Drop");
                Assert(DockedGroupDrag(originalFirstCard, genuineTopData, DragDrop.DropEvent, leftTarget).Effects == DragDropEffects.Move &&
                    host.Children[0] == originalSecondCard && host.Children[1] == originalFirstCard &&
                    Load().MainHeaderGroups[0] == second, "Routed left-half Drop did not reorder the same docked cards");
                Assert(DockedGroupDrag(originalFirstCard, genuineTopData, DragDrop.DropEvent, leftTarget).Effects == DragDropEffects.None,
                    "No-op docked Drop reported an accepted gesture");
                Assert(DockedGroupDrag(originalFirstCard, genuineTopData, DragDrop.DropEvent, rightTarget).Effects == DragDropEffects.Move &&
                    host.Children[0] == originalFirstCard && Load().MainHeaderGroups[1] == second,
                    "Routed right-half Drop did not restore the other insertion side");
                Assert(DockedGroupDrag(originalFirstCard, genuineTopData, DragDrop.DropEvent, leftTarget).Effects == DragDropEffects.Move &&
                    host.Children[1] == originalFirstCard, "Second routed left-half Drop failed");
            }
            finally { Set(w, "_mainHeaderDragSource", null); }
            w.UpdateLayout(); Drain();

            var grip = Controls<System.Windows.Controls.Primitives.Thumb>(originalFirstCard).Find(control =>
                Object.Equals(control.Tag, "MainHeaderGroupResize"));
            Assert(grip != null && grip.IsEnabled, "The real docked card has no resize handle");
            var firstDockedHeader = (DockPanel)((Expander)originalFirstCard.Child).Header;
            var titleInput = (TextBlock)firstDockedHeader.Children[firstDockedHeader.Children.Count - 1];
            var firstCaptionGrip = Controls<System.Windows.Controls.Primitives.Thumb>(firstDockedHeader).Find(control => control == grip);
            Assert(FluentUi.IsFreeGroupHeaderSource(firstDockedHeader, titleInput) && firstCaptionGrip != null &&
                !FluentUi.IsFreeGroupHeaderSource(firstDockedHeader, searchToggle),
                "Only the true docked title is available for title-source gestures");
            double originalWidth = originalFirstCard.Width;
            var resizeStart = new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragStartedEvent };
            grip.RaiseEvent(resizeStart);
            grip.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(15, 0)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
            grip.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(20, 0)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
            grip.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(20, 0, false)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
            w.UpdateLayout(); Drain();
            Assert(host.Children.Count == 2 && ((Border)host.Children[1]).Width == originalWidth + 20 &&
                Load().MainHeaderWidths[name] == originalWidth + 20,
                "Resize routed events failed to persist the precise, non-accumulated width");
            Assert(Load().CanvasPositions[key].Width == 10, "Resize modified the saved body width");

            var newGrip = Controls<System.Windows.Controls.Primitives.Thumb>((Border)host.Children[1]).Find(control =>
                Object.Equals(control.Tag, "MainHeaderGroupResize"));
            Assert(newGrip != null, "Resize handle missing after rebuild");
            newGrip.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
            newGrip.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(4000, 0)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
            newGrip.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(4000, 0, false)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
            Assert(Load().MainHeaderWidths[name] == originalWidth + 20 && host.Children.Count == 2,
                "Invalid resize altered the saved docked width or displaced another group");
            MainUiProof(Content(w), "main-top-center-groups-reordered-resized");
            Content(w).LayoutTransform = Transform.Identity;
            w.Width = w.MinWidth;
            Until(delegate { return host.Children.Count == 0; }, "narrow window fallback to body");
            Assert(Controls<Button>(Content(w)).FindAll(b => b.Tag is AppItem).Count == 2,
                "Narrow fallback lost or duplicated the launcher");
            AppConfig stored = Load();
            Assert(stored.MainHeaderGroups != null && stored.MainHeaderGroups.Contains(name) && stored.CanvasPositions[key].X == 1 &&
                stored.CanvasPositions[key].Y == 3 && stored.CanvasPositions[key].Width == 10,
                "Narrow fallback changed explicit intent or persisted body coordinates");
            Content(w).LayoutTransform = new ScaleTransform(0.75, 0.75);
            w.Width = 1350;
            Until(delegate { return host.Children.Count == 2; }, "wide window restores both upper groups");
            typeof(MainWindow).GetMethod("SetMainHeaderGroup", Private).Invoke(w, new object[] { name });
            Until(delegate { return host.Children.Count == 1; }, "explicit return of only one group to canvas");
            typeof(MainWindow).GetMethod("SetMainHeaderGroup", Private).Invoke(w, new object[] { second });
            Until(delegate { return host.Children.Count == 0; }, "explicit return of second group to canvas");
            Assert(Load().MainHeaderGroups == null, "Return did not clear explicit upper placement");
        }
        finally { w.Close(); }
    }

    private static void CheckMainSearchAndFooter(string preset, string locale)
    {
        Seed(preset);
        AppConfig cfg = Load();
        cfg.InterfaceLanguage = locale;
        cfg.ShowPomodoro = true;
        cfg.ShowWeather = false;
        cfg.BottomPanelMode = "compact";
        cfg.BottomPanelFavorites = new List<string> { "timers", "reminders" };
        cfg.BottomIndicatorOrder = new List<string> { "timers", "reminders" };
        cfg.Items[0].Name = "Alpha launcher";
        string betaPath = Path.Combine(ConfigStore.DirectoryPath, "fixture-beta.cmd");
        File.WriteAllText(betaPath, "@echo off\r\n");
        cfg.Items.Add(new AppItem { Name = "Beta tool", Path = betaPath, Group = cfg.Items[0].Group });
        ConfigStore.Save(cfg);
        MainWindow w = Open();
        PluginWidgetWorkspace plugin = null;
        try {
            w.Width = 1050; w.Height = 620; w.Activate(); Drain();
            Button toggle = (Button)Get(w, "_panelSearchButton");
            TextBox input = (TextBox)Get(w, "_search");
            Border search = (Border)Get(w, "_panelSearchCard");
            DependencyObject tiles = (DependencyObject)Get(w, "_tileHost");
            Assert(toggle.IsVisible && search.Visibility == Visibility.Collapsed && input.Text.Length == 0 &&
                Controls<Button>(tiles).FindAll(b => b.Tag is AppItem).Count == 2, "Search must start hidden with unfiltered tiles");

            AdaptiveFooterStrip footer = (AdaptiveFooterStrip)Get(w, "_bottomCompactItems");
            var state = new PluginRuntimeState { Status = "running", Version = "1.0.0", ProcessId = 42 };
            var snapshot = new PluginWidgetSnapshot { Version = state.Version, ProcessId = state.ProcessId,
                Widgets = new[] { new PluginWidget {
                    Id = "clipboard", Kind = "indicator", Title = "Clipboard",
                    Elements = new[] {
                        new PluginWidgetElement { Type = "text", Label = "Recording" },
                        new PluginWidgetElement { Type = "action", Label = "Open", CommandId = "open" }
                    }
                } }
            };
            int calls = 0;
            plugin = new PluginWidgetWorkspace(delegate { return state; }, delegate { return System.Threading.Tasks.Task.FromResult(snapshot); },
                delegate(string id, string version, int process, string command) {
                    if (command == "open") calls++;
                    return System.Threading.Tasks.Task.FromResult(true);
                }, delegate {});
            plugin.AttachIndicatorPanel(footer);
            Assert(plugin.AddIndicator("fixture.clipboard", state.Version, snapshot, "clipboard"), "Synthetic plugin indicator could not be placed");
            Drain();
            ContentControl pluginHost = null;
            foreach (UIElement child in footer.Children)
                if (MainWindow.GetBottomOrderKey(child) == MainWindow.PluginBottomOrderKey("fixture.clipboard", "clipboard"))
                    pluginHost = child as ContentControl;
            Assert(pluginHost != null && pluginHost.ContextMenu != null && footer.DividerCount > 0,
                "Shared footer lost separators or the plugin context menu");
            Border pluginFrame = (Border)((ScrollViewer)pluginHost.Content).Content;
            Button pluginAction = (Button)pluginFrame.Child;
            pluginAction.ApplyTemplate();
            Assert(pluginAction.Background == Brushes.Transparent && pluginAction.BorderThickness == new Thickness(0) &&
                ((Border)pluginAction.Template.FindName("Chrome", pluginAction)).BorderThickness == new Thickness(0),
                "Plugin action rendered an individual frame");
            pluginAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Drain();
            Assert(calls == 1 && plugin.CaptureIndicators().Count == 1, "Flattening lost plugin action or persistence");
            if (locale == UiLanguage.Russian) MainUiProof(Content(w), "main-footer-closed");
            Grid reservation = (Grid)search.Parent;
            Grid middle = (Grid)reservation.Parent;
            double freeWidth = middle.ActualWidth - reservation.ActualWidth;
            Assert(Math.Abs(reservation.ActualWidth - 290) < 0.5 && freeWidth > 80,
                "Wide header did not retain a distinct search reservation and central free space");
            double toggleLeft = toggle.TranslatePoint(new Point(), Content(w)).X;
            Border top = (Border)Get(w, "_headerBorder");
            Border leftPlate = (Border)Get(w, "_headerLeftPlate"), rightPlate = (Border)Get(w, "_headerRightPlate");
            double endLeft = leftPlate.TranslatePoint(new Point(leftPlate.ActualWidth, 0), top).X;
            double startRight = rightPlate.TranslatePoint(new Point(), top).X;
            Assert(startRight - endLeft >= freeWidth && top.Background == Brushes.Transparent &&
                top.InputHitTest(new Point((endLeft + startRight) / 2, 18)) == top,
                "The wallpaper gap should stay available for dragging the window");

            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); WaitSearchMotion();
            Assert(search.IsVisible && input.IsKeyboardFocusWithin, "Opening search did not focus the input");
            Assert(Math.Abs(toggle.TranslatePoint(new Point(), Content(w)).X - toggleLeft) < 0.5 &&
                Math.Abs(middle.ActualWidth - reservation.ActualWidth - freeWidth) < 0.5,
                "Opening search moved the controls or occupied the central free space");
            input.Text = "beta"; Drain();
            Assert(Controls<Button>(tiles).FindAll(b => b.Tag is AppItem).Count == 1, "Existing query did not filter tiles");
            if (locale == UiLanguage.Russian) MainUiProof(Content(w), "main-search-expanded");
            KeyEventArgs esc = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w), 0, Key.Escape);
            esc.RoutedEvent = Keyboard.PreviewKeyDownEvent;
            input.RaiseEvent(esc); WaitSearchMotion();
            Assert(esc.Handled && search.Visibility == Visibility.Collapsed && input.Text.Length == 0 &&
                toggle.IsKeyboardFocusWithin && Controls<Button>(tiles).FindAll(b => b.Tag is AppItem).Count == 2,
                "Escape did not collapse, clear and restore focus/tiles");

            w.Width = w.MinWidth;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); WaitSearchMotion();
            Assert(search.IsVisible && input.IsKeyboardFocusWithin &&
                search.TranslatePoint(new Point(search.ActualWidth, 0), Content(w)).X <= toggle.TranslatePoint(new Point(0, 0), Content(w)).X,
                "Search overlaps its toggle at the supported minimum width");
            Assert(reservation.ActualWidth <= middle.ActualWidth + 0.5 &&
                Math.Abs(reservation.ActualWidth - Math.Min(290, middle.ActualWidth)) < 0.5,
                "Search reservation did not shrink without overlapping left controls");
            if (locale == UiLanguage.English) MainUiProof(Content(w), "main-search-minimum-graphite");
            input.Text = "not present"; Drain();
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); WaitSearchMotion();
            Assert(search.Visibility == Visibility.Collapsed && input.Text.Length == 0, "Toggle close kept a stale query");
            Assert(Load().Items.Count == 2 && Load().BottomIndicatorOrder.Count == 2,
                "Searching changed stored tiles or footer order");
        } finally { if (plugin != null) plugin.Clear(); w.Close(); }
    }

    private static BackgroundRotationSettings Rotation(string mode, params string[] files)
    {
        return new BackgroundRotationSettings { Mode = mode, Minutes = 15, Files = new List<string>(files) };
    }
    private static void RotationSeed(string locale, BackgroundRotationSettings rotation)
    {
        Seed("graphite");
        AppConfig config = Load();
        config.InterfaceLanguage = locale;
        config.SettingsLastSection = "appearance-background";
        config.BackgroundRotation = rotation;
        config.AutomaticBackupsEnabled = false;
        config.CloseToTray = false;
        ConfigStore.Save(config);
    }
    private static void OrdinaryAppearanceReport(MainWindow w, string label)
    {
        Picture(Content(w), "plain-" + label);
        string folder = Environment.GetEnvironmentVariable("APPSHELF_BACKGROUND_SHOTS");
        if (String.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "plain-" + label + ".png"),
            Path.Combine(folder, "background-plain-" + label + ".png"), true);
    }
    private static int WallpaperEdge(FrameworkElement view, int y)
    {
        view.UpdateLayout();
        var width = (int)Math.Ceiling(view.ActualWidth);
        var height = (int)Math.Ceiling(view.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush(view), null, new Rect(0, 0, view.ActualWidth, view.ActualHeight));
        bitmap.Render(visual);
        var a = new byte[4]; var b = new byte[4];
        bitmap.CopyPixels(new Int32Rect(width/2-18,y,1,1),a,4,0);
        bitmap.CopyPixels(new Int32Rect(width/2+18,y,1,1),b,4,0);
        return b[0] - a[0];
    }
    private static void PlainAppearanceCases(string blue, string orange)
    {
        Case("AppShelf wallpapers: reuse the collection without writing or copying a rotation list", delegate {
            int beforeCount = CustomBackgroundStore.ListPresets().Count;
            string first = CustomBackgroundStore.Import(blue), second = CustomBackgroundStore.Import(orange);
            try {
                RotationSeed("ru", null);
                MainWindow w = Open(); try {
                    settings = delegate(Window d) {
                        Tagged<ComboBox>(d, "MainBackgroundMode").SelectedIndex = 1;
                        ComboBox source = Tagged<ComboBox>(d, "MainBackgroundSource");
                        Assert((string)((ComboBoxItem)source.SelectedItem).Tag == "library", "Existing collection is not the default");
                        Assert(Tagged<Button>(d, "AddMainBackgroundFiles").IsVisible == false, "Library asks for a duplicate selection");
                        Click(d, "Сохранить");
                    };
                    Call(w, "ShowSettings");
                    var saved = Load().BackgroundRotation;
                    Assert(saved != null && saved.Source == "library" && saved.Files == null && saved.Mode == "startup", "Collection was copied into config");
                    Until(delegate { return Content(w).Background is ImageBrush; }, "collection wallpaper");
                    var before = Content(w).Background;
                    Until(delegate { return ((MenuItem)Get(w, "_nextBackgroundMenuItem")).IsEnabled; }, "collection worker finishes");
                    Next(w);
                    Until(delegate { return !Object.ReferenceEquals(Content(w).Background, before); }, "second collection wallpaper");
                    Assert(CustomBackgroundStore.ListPresets().Count == beforeCount + 2, "Rotation wrote a duplicate file");
                } finally { w.Close(); }
            } finally { CustomBackgroundStore.Delete(first); CustomBackgroundStore.Delete(second); }
        });
        Case("main search expands with focus, clears on Escape, and preserves a shared adaptive footer", delegate {
            CheckMainSearchAndFooter("blue-arcs", UiLanguage.Russian);
            CheckMainSearchAndFooter("graphite", UiLanguage.English);
        });
        Case("main group explicitly occupies the free upper area and falls back without changing saved coordinates", CheckOptInHeaderGroup);
        Case("main timer and weather widgets keep their content without inset outlines", delegate {
            Seed("blue-arcs");
            AppConfig cfg = Load();
            cfg.InterfaceLanguage = UiLanguage.Russian;
            cfg.GroupLayoutMode = "canvas";
            cfg.ShowPomodoro = true;
            cfg.WeatherCity = "";
            ConfigStore.Save(cfg);
            MainWindow w = Open();
            try {
                w.Width = 1050; w.Height = 680; Drain();
                PluginWidgetWorkspace workspace = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                Assert(workspace.AddCore(CoreWidgetSource.Pomodoro) && workspace.AddCore(CoreWidgetSource.Weather),
                    "Cannot place the workspace timer and weather fixtures");
                Drain();
                Assert(workspace.CanvasCards().Count > 0, "No rendered widget group");
                TimerWidgetCard timer = null;
                Border weather = null;
                foreach (KeyValuePair<string, Border> group in workspace.CanvasCards()) {
                    Assert(group.Value.BorderThickness.Left == 1, "Outer group outline disappeared");
                    if (timer == null) timer = Controls<TimerWidgetCard>(group.Value).Find(x => x.IsVisible);
                    if (weather == null) weather = Controls<Border>(group.Value).Find(x =>
                        Object.Equals(x.Tag, CoreWidgetSource.Weather) && x.IsVisible);
                }
                Assert(timer != null && weather != null && timer.BorderThickness == new Thickness(0) &&
                    weather.BorderThickness == new Thickness(0) && timer.Background != null && weather.Background != null &&
                    Controls<Button>(timer).Count >= 2, "Workspace lost timer controls, widget fills or outline removal");
                MainUiProof(Content(w), "main-weather-timer-widgets");
            } finally { w.Close(); }
        });
        Case("very bright custom wallpaper preserves a saved five-percent footer alpha", delegate {
            Seed("graphite");
            AppConfig cfg = Load();
            cfg.ShowPomodoro = true;
            cfg.BottomPanelOpacity = 5;
            cfg.BottomPanelMode = "compact";
            cfg.BottomPanelFavorites = new List<string> { "timers" };
            ConfigStore.Save(cfg);
            MainWindow w = Open();
            try {
                w.Width = 900; w.Height = 550;
                var graphic = new DrawingImage(new GeometryDrawing(Brushes.White, null,
                    new RectangleGeometry(new Rect(0, 0, 100, 80))));
                var image = new ImageBrush(graphic) { Stretch = Stretch.UniformToFill };
                typeof(MainWindow).GetMethod("SetMainWallpaper", Private).Invoke(w, new object[] { image });
                Drain();
                DockPanel visual = Content(w);
                Border footer = (Border)Get(w, "_footerBorder");
                AdaptiveFooterStrip strip = (AdaptiveFooterStrip)Get(w, "_bottomCompactItems");
                Button timers = null;
                foreach (UIElement child in strip.Children)
                    if (MainWindow.GetBottomOrderKey(child) == "timers") timers = (Button)child;
                Assert(timers != null && timers.IsVisible, "No real timer text to measure");
                RenderTargetBitmap rendered = RenderMainUi(visual);
                Point blank = footer.TranslatePoint(new Point(footer.ActualWidth * .8, 2), visual);
                byte[] bg = new byte[4];
                rendered.CopyPixels(new Int32Rect((int)blank.X, (int)blank.Y, 1, 1), bg, 4, 0);
                Assert(bg[0] >= 230 && bg[1] >= 230 && bg[2] >= 230 &&
                    Math.Abs(footer.Background.Opacity - .05) < .0001 && Load().BottomPanelOpacity == 5,
                    "Bright artwork or a stored near-zero background alpha was overridden");
                TextBlock timerInk = (TextBlock)timers.Content;
                var halo = timerInk.Effect as System.Windows.Media.Effects.DropShadowEffect;
                Assert(halo != null && halo.ShadowDepth == 0 && halo.BlurRadius <= 3,
                    "Low alpha brightness protection must apply only a small halo to text");
                Color foreground = ((SolidColorBrush)timerInk.Foreground).Color;
                double f = Luminance(foreground), b = Luminance(Color.FromRgb(bg[2], bg[1], bg[0]));
                double contrast = (Math.Max(f,b)+.05) / (Math.Min(f,b)+.05);
                Console.WriteLine("Main footer nominal foreground contrast over bright wallpaper at five-percent alpha: " +
                    contrast.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                MainUiProof(visual, "main-footer-bright-five-percent");
                Point ink = timerInk.TranslatePoint(new Point(0, 0), visual);
                int x = Math.Max(0, (int)Math.Floor(ink.X) - 2), y = Math.Max(0, (int)Math.Floor(ink.Y) - 2);
                int width = Math.Min(rendered.PixelWidth - x, (int)Math.Ceiling(timerInk.ActualWidth) + 4);
                int height = Math.Min(rendered.PixelHeight - y, (int)Math.Ceiling(timerInk.ActualHeight) + 4);
                var inkRect = new Int32Rect(x, y, width, height);
                int stride = width * 4;
                byte[] withHalo = new byte[stride * height], noHalo = new byte[stride * height];
                rendered.CopyPixels(inkRect, withHalo, stride, 0);
                timerInk.Effect = null; Drain();
                RenderMainUi(visual).CopyPixels(inkRect, noHalo, stride, 0);
                MainUiProof(visual, "main-footer-bright-reference-no-halo");
                timerInk.ClearValue(UIElement.EffectProperty); Drain();
                int darker = 0;
                for (int i = 0; i < withHalo.Length; i += 4)
                    if (noHalo[i + 1] - withHalo[i + 1] >= 25) darker++;
                Assert(darker >= 8 && ((SolidColorBrush)timerInk.Foreground).Color == foreground &&
                    Math.Abs(footer.Background.Opacity - .05) < .0001 && Load().BottomPanelOpacity == 5,
                    "Halo failed to add rendered edge contrast without changing text color or saved opacity");
                Console.WriteLine("Bright wallpaper: readable dark halo is present at " + darker + " rendered pixels");
                typeof(MainWindow).GetMethod("ApplyPanelOpacity", Private).Invoke(w, new object[] { (int?)88 });
                Drain();
                Assert(timerInk.Effect == null && ((SolidColorBrush)timerInk.Foreground).Color == foreground &&
                    Math.Abs(footer.Background.Opacity - .88) < .0001 && Load().BottomPanelOpacity == 5,
                    "Normal opacity leaves the foreground unchanged and does not save the preview");
            } finally { w.Close(); }
        });
        Case("ordinary wallpaper remains sharp and appearance has only the existing controls", delegate {
            RotationSeed("ru", null);
            AppConfig config = Load();
            config.SettingsLastSection = "panel";
            config.BottomPanelOpacity = 67;
            config.GroupOpacity = 72;
            ConfigStore.Save(config);
            string json = File.ReadAllText(ConfigStore.FilePath).TrimEnd();
            Assert(json.EndsWith("}", StringComparison.Ordinal), "Invalid synthetic settings");
            File.WriteAllText(ConfigStore.FilePath, json.Substring(0, json.Length - 1) +
                ",\"mainAcrylic\":true,\"mainAcrylicTint\":87,\"mainAcrylicRadius\":49}");
            MainWindow w = Open();
            try {
                var host = Content(w);
                Border header = (Border)Get(w, "_headerBorder"), footer = (Border)Get(w, "_footerBorder");
                var art = new DrawingGroup();
                art.Children.Add(new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(0,0,120,80))));
                art.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(60,0,60,80))));
                var brush = new DrawingBrush(art) { Stretch=Stretch.Fill };
                brush.Freeze();
                typeof(MainWindow).GetMethod("SetMainWallpaper", Private).Invoke(w, new object[] { brush });
                w.UpdateLayout();
                int gap = (int)footer.TranslatePoint(new Point(0,0),host).Y-15;
                Assert(WallpaperEdge(host, gap) > 200, "The ordinary wallpaper edge was blurred");
                string headerBrush = System.Windows.Markup.XamlWriter.Save(((Border)Get(w, "_headerLeftPlate")).Background);
                settings = delegate(Window d) {
                    Assert(!Controls<FrameworkElement>(d).Exists(e =>
                        e.Tag is string && ((string)e.Tag).StartsWith("MainAcrylic", StringComparison.Ordinal)),
                        "Retired appearance controls are still present");
                    Click(d, "Отмена");
                };
                Call(w, "ShowSettings");
                Assert(Object.ReferenceEquals(host.Background, brush) &&
                    header.Background == Brushes.Transparent &&
                    System.Windows.Markup.XamlWriter.Save(((Border)Get(w, "_headerLeftPlate")).Background) == headerBrush &&
                    System.Windows.Markup.XamlWriter.Save(((Border)Get(w, "_headerRightPlate")).Background) == headerBrush &&
                    host.Effect == null && header.Effect == null && footer.Effect == null &&
                    WallpaperEdge(host,gap) > 200, "Settings cancel changed the ordinary wallpaper or blurred controls");
                Assert(Load().BottomPanelOpacity == 67 && Load().GroupOpacity == 72,
                    "Retired settings changed ordinary opacity");
            } finally { w.Close(); }
        });
        Case("normal and maximized windows keep rotating original wallpaper images", delegate {
            RotationSeed("ru", Rotation("startup", blue, orange));
            MainWindow w = Open();
            try {
                Until(delegate { return Content(w).Background is ImageBrush; }, "ordinary startup wallpaper");
                var first = (ImageBrush)Content(w).Background;
                var bitmap = first.ImageSource as BitmapSource;
                Assert(bitmap != null && bitmap.IsFrozen && (bitmap.PixelWidth == 560 || bitmap.PixelWidth == 540),
                    "The selected wallpaper was replaced by a processed copy");
                OrdinaryAppearanceReport(w, "normal");
                Until(delegate { return ((MenuItem)Get(w, "_nextBackgroundMenuItem")).IsEnabled; }, "rotation worker finishes");
                Next(w);
                Until(delegate { return Content(w).Background is ImageBrush && !Object.ReferenceEquals(Content(w).Background, first); },
                    "next ordinary wallpaper");
                var second = Content(w).Background;
                w.WindowState = WindowState.Maximized; Drain();
                Assert(Object.ReferenceEquals(Content(w).Background, second) && Content(w).Effect == null,
                    "Maximizing changed the selected wallpaper or added an effect");
                OrdinaryAppearanceReport(w, "maximized");
            } finally { w.Close(); }
        });
    }
    private static void BackgroundCases()
    {
        string root = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "synthetic-backgrounds");
        Directory.CreateDirectory(root);
        string separate = Path.Combine(root, "folder"); Directory.CreateDirectory(separate);
        string nested = Path.Combine(separate, "nested"); Directory.CreateDirectory(nested);
        string blue = Path.Combine(separate, "blue.png"), orange = Path.Combine(separate, "orange.png"),
            missing = Path.Combine(separate, "missing.png"), corrupt = Path.Combine(separate, "broken.png"),
            mismatched = Path.Combine(separate, "not-a-jpeg.jpg"), oversized = Path.Combine(root, "oversized.png"),
            jpg = Path.Combine(root, "jpeg.jpg");
        FixturePicture(blue, 560, 340, Colors.MidnightBlue, Colors.Teal);
        FixturePicture(orange, 540, 350, Colors.DarkRed, Colors.DarkGoldenrod);
        File.Copy(orange, Path.Combine(nested, "ignored.png"));
        File.Copy(orange, mismatched);
        File.WriteAllText(corrupt, "not a PNG");
        FixturePicture(oversized, 4200, 2400, Colors.Purple, Colors.Navy);
        FixturePicture(jpg, 460, 320, Colors.Wheat, Colors.DarkCyan);

        Case("rotation config keeps legacy static and discards unsafe paths without I/O", delegate {
            RotationSeed("ru-RU", null);
            Assert(Load().BackgroundRotation == null && !File.ReadAllText(ConfigStore.FilePath).Contains("backgroundRotation"),
                "Legacy static unexpectedly opted in");
            BackgroundRotationSettings value = Rotation("interval", blue, blue.ToLowerInvariant(),
                @"\\example.invalid\share\test.png", @"C:test.png", @"C:\images\test.png:alternate", @"C:\images\text.txt");
            value.Minutes = Int32.MaxValue;
            BackgroundRotationSettings normalized = BackgroundRotationSettings.Normalize(value);
            Assert(normalized.Files != null && normalized.Files.Count == 1 && normalized.Files[0] == blue &&
                normalized.Minutes == BackgroundRotationSettings.DefaultMinutes, "Config did not normalize unsafe or duplicated references");
            value = Rotation("unknown", blue);
            Assert(!BackgroundRotationSettings.Active(BackgroundRotationSettings.Normalize(value)), "Unknown mode was opted in");
            Assert(!BackgroundRotationSettings.Active(BackgroundRotationSettings.Normalize(Rotation("startup", @"C:bad.png"))),
                "Unconfigured rotation should remain static");
        });

        Case("bounded decoder iterates valid local JPG/PNG without recursion, repeated pictures or retained file locks", delegate {
            BackgroundRotationSettings folder = new BackgroundRotationSettings { Mode = "startup", Source = "folder", Folder = separate };
            var none = System.Threading.CancellationToken.None;
            BackgroundRotationImage a = BackgroundRotationImages.NextAsync(folder, null, null, 10, none).GetAwaiter().GetResult();
            BackgroundRotationImage b = BackgroundRotationImages.NextAsync(folder, a.Token, null, 10, none).GetAwaiter().GetResult();
            Assert(a.Token != b.Token && a.Brush.IsFrozen && b.Brush.IsFrozen &&
                ((BitmapSource)a.Brush.ImageSource).IsFrozen &&
                (a.Name == "blue.png" || a.Name == "orange.png") && (b.Name == "blue.png" || b.Name == "orange.png"),
                "Skipped extensions, corruption, recursion or repeat guard failed");
            BackgroundRotationImage only = BackgroundRotationImages.NextAsync(Rotation("startup", blue, missing, corrupt),
                BackgroundRotationImages.TokenFor(blue), null, 10, none).GetAwaiter().GetResult();
            Assert(only != null && only.Name == "blue.png", "The only usable image cannot be picked again");
            Assert(BackgroundRotationImages.NextAsync(Rotation("startup", missing, corrupt, mismatched),
                null, null, 10, none).GetAwaiter().GetResult() == null, "Invalid source became a wallpaper");
            BackgroundRotationImage jpeg = BackgroundRotationImages.NextAsync(Rotation("startup", jpg),
                null, null, 10, none).GetAwaiter().GetResult();
            Assert(jpeg != null && jpeg.Name == "jpeg.jpg", "Valid JPG did not decode");
            var large = BackgroundRotationImages.NextAsync(Rotation("startup", oversized), null, null, 10, none)
                .GetAwaiter().GetResult();
            BitmapSource pixels = large == null ? null : large.Brush.ImageSource as BitmapSource;
            Assert(pixels != null && pixels.PixelWidth <= 3840 && pixels.PixelHeight <= 2160 &&
                pixels.PixelWidth >= 3700 && pixels.PixelHeight == 2160, "Large fixture not decoded within pixel cap");
            using (FileStream unlocked = File.Open(oversized, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert(unlocked.Length > 0, "Decoded wallpaper retains a file lock");
            try
            {
                BackgroundRotationImages.NextAsync(folder, null, null, 0, new System.Threading.CancellationToken(true))
                    .GetAwaiter().GetResult();
                throw new Exception("Cancelled load ran");
            }
            catch (OperationCanceledException) {}
        });

        Case("RU appearance preview and Cancel never persist references, state or deletes and restore the actual brush", delegate {
            RotationSeed("ru-RU", null);
            MainWindow w = Open();
            try {
                Brush old = Content(w).Background;
                string original = File.ReadAllText(ConfigStore.FilePath);
                Assert(!File.Exists(StateFile), "Stale rotation state in isolated profile");
                settings = delegate(Window d) {
                    ComboBox mode = Tagged<ComboBox>(d, "MainBackgroundMode");
                    Assert(((ComboBoxItem)mode.Items[0]).Content.ToString() == "Статический", "RU labels missing");
                    mode.SelectedIndex = 2;
                    Tagged<ComboBox>(d, "MainBackgroundSource").SelectedIndex = 2;
                    ImageSelection = new string[] { blue, orange, blue };
                    Press(d, "AddMainBackgroundFiles");
                    ListBox list = Tagged<ListBox>(d, "MainBackgroundFiles");
                    Assert(list.Items.Count == 2, "Manual picker did not deduplicate");
                    list.SelectedIndex = 1;
                    Press(d, "RemoveMainBackgroundFiles");
                    Assert(list.Items.Count == 1 && File.Exists(orange), "Removal affected the source image");
                    Press(d, "PreviewMainBackground");
                    Border preview = Tagged<Border>(d, "MainBackgroundRotationPreview");
                    Until(delegate { return preview.Background is ImageBrush; }, "WPF live preview");
                    Assert(Object.ReferenceEquals(preview.Background, Content(w).Background), "No preview on the actual main window");
                    Assert(File.ReadAllText(ConfigStore.FilePath) == original && !File.Exists(StateFile), "Preview wrote to profile");
                    BackgroundProof(w, "background-main-preview");
                    preview.BringIntoView(); d.UpdateLayout(); Drain();
                    BackgroundProof(d, "background-settings-ru");
                    Click(d, "Отмена");
                };
                Call(w, "ShowSettings");
                Assert(Object.ReferenceEquals(old, Content(w).Background) && File.ReadAllText(ConfigStore.FilePath) == original &&
                    Load().BackgroundRotation == null && !File.Exists(StateFile) && File.Exists(blue) && File.Exists(orange),
                    "Cancel did not restore the former state");
            } finally { w.Close(); }
        });

        Case("EN real save incl interval validation, startup and restarts alternate, fallback and manual action stay local", delegate {
            RotationSeed("en-US", null);
            MainWindow w = Open(); string before = null;
            try {
                settings = delegate(Window d) {
                    ComboBox mode = Tagged<ComboBox>(d, "MainBackgroundMode");
                    Assert(((ComboBoxItem)mode.Items[1]).Content.ToString() == "Random on startup", "EN labels missing");
                    mode.SelectedIndex = 2;
                    Tagged<ComboBox>(d, "MainBackgroundSource").SelectedIndex = 1;
                    FolderSelection = separate;
                    Press(d, "ChooseMainBackgroundFolder");
                    TextBox minutes = Tagged<TextBox>(d, "MainBackgroundMinutes");
                    minutes.Text = "0"; Click(d, "Save");
                    Assert(d.IsVisible && Load().BackgroundRotation == null, "Invalid interval applied");
                    minutes.Text = "3";
                    Press(d, "PreviewMainBackground");
                    Border preview = Tagged<Border>(d, "MainBackgroundRotationPreview");
                    Until(delegate { return preview.Background is ImageBrush; }, "EN folder preview");
                    preview.BringIntoView(); d.UpdateLayout(); Drain();
                    BackgroundProof(d, "background-settings-en");
                    Click(d, "Save");
                };
                Call(w, "ShowSettings");
                Until(delegate { return CurrentImage(w) != null && Get(w, "_backgroundRequest") == null; }, "first active image");
                BackgroundRotationSettings cfg = Load().BackgroundRotation;
                Assert(cfg.Mode == "interval" && cfg.Source == "folder" && cfg.Folder == separate && cfg.Minutes == 3 &&
                    Load().MainBackgroundPreset == "graphite" && File.Exists(StateFile), "Saved values or fallback changed");
                DispatcherTimer timer = (DispatcherTimer)Get(w, "_backgroundTimer");
                Assert(timer != null && timer.IsEnabled && timer.Interval > TimeSpan.FromMinutes(2.9), "Configured interval not armed");
                before = CurrentImage(w).Name;
                Brush savedImage = Content(w).Background;
                string lastToken = File.ReadAllText(StateFile);
                settings = delegate(Window d) {
                    Press(d, "PreviewMainBackground");
                    Border preview = Tagged<Border>(d, "MainBackgroundRotationPreview");
                    Until(delegate { return preview.Background is ImageBrush; }, "preview another image before cancelling");
                    Assert(!Object.ReferenceEquals(savedImage, Content(w).Background), "Alternate preview was not rendered");
                    Click(d, "Cancel");
                };
                Call(w, "ShowSettings");
                Assert(Object.ReferenceEquals(savedImage, Content(w).Background) &&
                    lastToken == File.ReadAllText(StateFile) && timer.IsEnabled,
                    "Cancel changed the active background, persisted preview or stopped interval");
                Next(w);
                WaitForImage(w, before == "blue.png" ? "orange.png" : "blue.png", "manual next");
                Assert(CurrentImage(w).Name != before, "Manual Next repeated the current image");
                // A window resize must never replace the active wallpaper brush.
                Brush image = Content(w).Background;
                w.Width = w.MinWidth; w.Height = w.MinHeight; Drain();
                Assert(Object.ReferenceEquals(image, Content(w).Background), "Resize lost the active image");
                // An overdue suspend/resume rotates once, not once per missed interval.
                before = CurrentImage(w).Name;
                CallPower(w, 4);
                Assert(!timer.IsEnabled, "Interval timer ran during suspend");
                Set(w, "_backgroundDue", (DateTime?)DateTime.UtcNow.AddHours(-5));
                CallPower(w, 18); CallPower(w, 7);
                WaitForImage(w, before == "blue.png" ? "orange.png" : "blue.png", "resume overdue interval");
                before = CurrentImage(w).Name;
                Assert(timer.IsEnabled && timer.Interval > TimeSpan.FromMinutes(2.9), "Resume attempted catch-up");
                // Trigger the same single tick route with no wall-clock minutes to wait.
                Set(w, "_backgroundDue", (DateTime?)DateTime.UtcNow.AddMilliseconds(-1));
                typeof(MainWindow).GetMethod("BackgroundTimerTick", Private).Invoke(w, new object[] { null, EventArgs.Empty });
                WaitForImage(w, before == "blue.png" ? "orange.png" : "blue.png", "normal interval tick");
                before = CurrentImage(w).Name;
            } finally { w.Close(); }
            Assert(before != null, "No previous background for restart test");
            var reopenedConfig = Load();
            reopenedConfig.BackgroundRotation.Mode = "startup";
            ConfigStore.Save(reopenedConfig);
            MainWindow reopened = Open();
            try {
                WaitForImage(reopened, before == "blue.png" ? "orange.png" : "blue.png", "startup avoids previous run");
                Assert(Get(reopened, "_backgroundTimer") == null, "Startup-only mode started a repeating timer");
                settings = delegate(Window d) {
                    Tagged<ComboBox>(d, "MainBackgroundMode").SelectedIndex = 0;
                    Click(d, "Save");
                };
                Call(reopened, "ShowSettings");
                Assert(CurrentImage(reopened) == null && !(Content(reopened).Background is ImageBrush) &&
                    !BackgroundRotationSettings.Active(Load().BackgroundRotation) &&
                    Load().BackgroundRotation.Folder == separate &&
                    ((MenuItem)Get(reopened, "_nextBackgroundMenuItem")).Visibility == Visibility.Collapsed,
                    "Static mode did not restore the old fallback and preserve source preference");
            } finally { reopened.Close(); }
        });

        Case("typical WPF window downscales an oversized asset on demand without growing the bitmap when resized", delegate {
            RotationSeed("en-US", Rotation("startup", oversized));
            MainWindow w = Open();
            try {
                WaitForImage(w, "oversized.png", "scaled WPF wallpaper");
                Size cap = (Size)Call(w, "BackgroundPixelBudget");
                BitmapSource bitmap = CurrentImage(w).Brush.ImageSource as BitmapSource;
                Assert(bitmap != null && bitmap.PixelWidth <= cap.Width && bitmap.PixelHeight <= cap.Height &&
                    bitmap.PixelWidth < 3840 && bitmap.PixelHeight < 2160, "Launcher retained a full 4K bitmap");
                Console.WriteLine("Rotation image pixel budget for launcher: " + bitmap.PixelWidth + " x " + bitmap.PixelHeight);
                w.Width += 120; w.Height += 85; Drain();
                Assert(Object.ReferenceEquals(bitmap, ((ImageBrush)Content(w).Background).ImageSource),
                    "Resize decoded a second image for startup mode");
            } finally { w.Close(); }
        });

        Case("portable settings omit local image paths and do not change the current rotation", delegate {
            RotationSeed("ru-RU", Rotation("startup", jpg, blue));
            string file = Path.Combine(root, "settings-only.zip");
            BackupStore.ExportSelected(file, Load(), null, null, BackupComponents.Settings);
            using (FileStream input = File.OpenRead(file))
            using (System.IO.Compression.ZipArchive archive =
                new System.IO.Compression.ZipArchive(input, System.IO.Compression.ZipArchiveMode.Read))
            using (StreamReader settingsFile = new StreamReader(archive.GetEntry("apps.json").Open()))
                Assert(!settingsFile.ReadToEnd().Contains("backgroundRotation"), "Portable ZIP contains local source settings");
            Assert(Load().BackgroundRotation.Files.Count == 2 && File.Exists(jpg) && File.Exists(blue),
                "Export touched the live profile or its source files");
        });

        Case("WPF stays responsive while load is held, cancelled settings/closing reject the stale work", delegate {
            RotationSeed("ru-RU", Rotation("interval", missing, corrupt));
            HoldRotation = new System.Threading.ManualResetEventSlim(false);
            MainWindow w = null;
            try {
                w = Open();
                Assert(Content(w).Background != null && CurrentImage(w) == null && Get(w, "_backgroundRequest") != null,
                    "Main window awaited or skipped the slow background");
                Brush prior = Content(w).Background;
                settings = delegate(Window d) {
                    Press(d, "PreviewMainBackground");
                    Click(d, "Отмена");
                };
                Call(w, "ShowSettings");
                Assert(Object.ReferenceEquals(prior, Content(w).Background), "Cancel lost current static fallback");
                HoldRotation.Set();
                Until(delegate { return Get(w, "_backgroundRequest") == null; }, "failed wallpaper resolves to fallback");
                Assert(!(Content(w).Background is ImageBrush) && CurrentImage(w) == null, "Invalid images displaced the static fallback");
                HoldRotation.Reset();
                Next(w);
                w.Close();
                Assert(Get(w, "_backgroundRequest") == null && Get(w, "_backgroundTimer") == null,
                    "Closed window retained work or its timer");
            } finally {
                HoldRotation.Set();
                HoldRotation = null;
                if (w != null && w.IsVisible) w.Close();
            }
        });
        PlainAppearanceCases(blue, orange);
    }

    [STAThread] public static int Main(string[] args) {
        Assert(ConfigStore.DirectoryPath == Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"),
            "Data isolation failed");
        Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; FluentUi.Install(app);
        app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e) {
            unhandled++; Console.Error.WriteLine("UNHANDLED dispatcher: " + e.Exception); e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e) {
            Console.Error.WriteLine("UNHANDLED process: " + e.ExceptionObject);
        };
        if (args.Length == 2 && args[0] == "--reopen") {
            try {
                Assert(Load().MainBackgroundPreset == args[1], "Persisted preset mismatch");
                MainWindow w = Open(); try { Background(w, args[1]); } finally { w.Close(); }
                app.Shutdown(); return unhandled == 0 ? 0 : 1;
            } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        Case("all presets and invalid dimensions create frozen brushes without Transform exceptions", delegate {
            foreach (string preset in new string[] { "blue-arcs", "midnight", "graphite", "classic", null, "invalid" })
                foreach (double size in new double[] { 0, -1, Double.NaN, Double.PositiveInfinity, 1, 510, 850, 3840 })
                    Assert(FluentUi.MainWindowBackground(preset, size, size).IsFrozen, "Unfrozen brush");
        });
        string[] presets = new string[] { "blue-arcs", "graphite" };
        for (int index = 0; index < presets.Length; index++) { string preset = presets[index]; int selected = index;
            Case("native window, resize, groups, save and process restart " + preset, delegate {
                Seed("blue-arcs"); MainWindow w = Open(); try {
                    settings = delegate(Window d) {
                        ComboBox combo = Presets(d); Assert(combo.Items.Count == 2, "Preset choices missing");
                        combo.SelectedIndex = selected; Click(d, "Сохранить");
                    };
                    Call(w, "ShowSettings");
                    Assert(Load().MainBackgroundPreset == preset, "Preset not saved");
                    Background(w, preset); Picture(w, preset + "-normal");
                    w.Width = w.MinWidth; w.Height = w.MinHeight; Drain();
                    Background(w, preset); Picture(w, preset + "-minimum");
                    w.WindowState = WindowState.Maximized; Drain();
                    Background(w, preset); Picture(w, preset + "-maximized");
                    w.WindowState = WindowState.Normal; Drain();
                    for (int i = 0; i < 30; i++) {
                        w.Width = w.MinWidth + i * 13; w.Height = w.MinHeight + (i % 7) * 23; Drain(); Background(w, preset);
                    }
                    TextBox search = (TextBox)Get(w, "_search");
                    search.Text = "нет совпадений"; Drain(); Assert(((TextBlock)Get(w, "_empty")).IsVisible, "Search empty state broken");
                    search.Text = ""; Drain(); Background(w, preset);
                    settings = delegate(Window d) {
                        Assert(Presets(d).SelectedIndex == selected, "Settings reopened with wrong selection");
                        Presets(d).SelectedIndex = (selected + 1) % 2; Click(d, "Отмена");
                    };
                    Call(w, "ShowSettings"); Assert(Load().MainBackgroundPreset == preset, "Cancelled preset saved"); Background(w, preset);
                    settings = delegate(Window d) { Presets(d).SelectedIndex = (selected + 1) % 2; Click(d, "Сохранить"); };
                    int errors = SaveErrors;
                    using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        Call(w, "ShowSettings");
                    Assert(SaveErrors == errors + 1 && Load().MainBackgroundPreset == preset, "Failed save changed preset");
                    Background(w, preset);
                } finally { w.Close(); }
                ReopenProcess(preset);
            });
        }
        Case("legacy JSON without preset and unknown preset remain readable without load-time writes", delegate {
            Seed("blue-arcs");
            foreach (string extra in new string[] { "", ",\"mainBackgroundPreset\":\"unknown\"", ",\"mainBackgroundPreset\":null" }) {
                string json = "{\"version\":5,\"items\":[],\"groups\":[]" + extra + "}";
                File.WriteAllText(ConfigStore.FilePath, json);
                Assert(Load().MainBackgroundPreset == "blue-arcs", "Missing/unknown preset did not fall back");
                Assert(File.ReadAllText(ConfigStore.FilePath) == json, "Loading rewrote legacy JSON");
            }
        });
        Case("retired backgrounds migrate to blue arcs without rewriting stored JSON", delegate {
            foreach (string retired in new string[] { "classic", "midnight" }) {
                Seed(retired);
                string before = File.ReadAllText(ConfigStore.FilePath);
                Assert(Load().MainBackgroundPreset == "blue-arcs", "Retired preset did not normalize");
                Assert(File.ReadAllText(ConfigStore.FilePath) == before, "Load rewrote config");
                MainWindow w = Open(); try {
                    Background(w, "blue-arcs");
                    settings = delegate(Window d) {
                        ComboBox combo = Presets(d);
                        Assert(combo.Items.Count == 2 && Object.Equals(((ComboBoxItem)combo.SelectedItem).Tag, "blue-arcs"), "Retired selection not migrated");
                        Click(d, "Сохранить");
                    };
                    Call(w, "ShowSettings");
                    Assert(Load().MainBackgroundPreset == "blue-arcs", "Fallback was not persisted");
                } finally { w.Close(); }
            }
        });
        Case("group opacity alpha, normalization, and unchanged legacy default", delegate {
            Assert(FluentUi.NormalizeGroupOpacity(null) == 88 &&
                FluentUi.NormalizeGroupOpacity(-1) == 88 &&
                FluentUi.NormalizeGroupOpacity(105) == 88, "Invalid opacity default");
            foreach (string preset in new string[] { "blue-arcs", "graphite" }) {
                Brush standard = FluentUi.MainGroupBackground(preset);
                LinearGradientBrush defaultBrush = (LinearGradientBrush)standard;
                LinearGradientBrush restored = (LinearGradientBrush)FluentUi.MainGroupBackground(preset, 88);
                LinearGradientBrush light = (LinearGradientBrush)FluentUi.MainGroupBackground(preset, 50);
                LinearGradientBrush solid = (LinearGradientBrush)FluentUi.MainGroupBackground(preset, 100);
                Assert(defaultBrush.IsFrozen && light.IsFrozen && solid.IsFrozen,
                    "Group brush is mutable");
                Assert(defaultBrush.GradientStops[0].Color == restored.GradientStops[0].Color &&
                    defaultBrush.GradientStops[1].Color == restored.GradientStops[1].Color,
                    "Default group appearance changed");
                Assert(light.GradientStops[0].Color.A < restored.GradientStops[0].Color.A &&
                    solid.GradientStops[0].Color.A == 255 && solid.GradientStops[1].Color.A == 255,
                    "Opacity is not applied to group background");
            }
            Seed("blue-arcs");
            foreach (string extra in new string[] { "", ",\"groupOpacity\":0", ",\"groupOpacity\":120" }) {
                string json = "{\"version\":5,\"items\":[],\"groups\":[]" + extra + "}";
                File.WriteAllText(ConfigStore.FilePath, json);
                Assert(FluentUi.NormalizeGroupOpacity(Load().GroupOpacity) == 88,
                    "Old or invalid opacity was not normalized");
                Assert(File.ReadAllText(ConfigStore.FilePath) == json,
                    "Loading opacity unexpectedly rewrote JSON");
            }
        });
        Case("shared panel opacity, legacy profile, preview, cancel, failed save and reopen", delegate {
            Seed("blue-arcs");
            AppConfig legacy = Load();
            legacy.BottomPanelOpacity = 67;
            legacy.SettingsLastSection = "panel";
            ConfigStore.Save(legacy);
            MainWindow w = Open(); try {
                CheckPanels(w, 67);
                settings = delegate(Window d) {
                    Slider slider = PanelSlider(d);
                    Assert(slider.Value == 67, "Previous footer opacity not restored");
                    slider.Value = 0; CheckPanels(w, 0);
                    slider.Value = 100; CheckPanels(w, 100);
                    Click(d, "Отмена");
                };
                Call(w, "ShowSettings");
                CheckPanels(w, 67);
                Assert(Load().BottomPanelOpacity == 67, "Cancel persisted preview");
                settings = delegate(Window d) {
                    PanelSlider(d).Value = 35; CheckPanels(w, 35);
                    Click(d, "Сохранить");
                };
                int errors = SaveErrors;
                using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Call(w, "ShowSettings");
                Assert(SaveErrors == errors + 1 && Load().BottomPanelOpacity == 67, "Failed save changed panel opacity");
                CheckPanels(w, 67);
                Call(w, "ShowSettings");
                Assert(Load().BottomPanelOpacity == 35, "Shared opacity not saved");
                CheckPanels(w, 35);
            } finally { w.Close(); }
            w = Open(); try { CheckPanels(w, 35); } finally { w.Close(); }
        });
        Case("group opacity live preview, save, and cancel", delegate {
            Seed("blue-arcs");
            MainWindow w = Open(); try {
                Border group = Controls<Border>((DependencyObject)Get(w, "_tileHost"))
                    .Find(candidate => Object.Equals(candidate.Tag, "AppShelfMainGroupCard"));
                Assert(group != null, "No real group card to preview");
                Brush before = group.Background;
                settings = delegate(Window d) {
                    Slider slider = Opacity(d);
                    Assert(Math.Abs(slider.Value - 88) < 0.01, "Wrong default slider value");
                    slider.ApplyTemplate(); Drain();
                    System.Windows.Controls.Primitives.Track track =
                        (System.Windows.Controls.Primitives.Track)slider.Template.FindName("PART_Track", slider);
                    Assert(track != null && track.Thumb != null &&
                        track.Thumb.Width == 16 && track.Orientation == Orientation.Horizontal,
                        "Custom rounded opacity slider is missing");
                    slider.Value = 50; Drain();
                    bool percentage = false;
                    foreach (TextBlock t in Controls<TextBlock>(d))
                        if (t.Text == "50%") percentage = true;
                    Assert(percentage, "Opacity percentage did not refresh");
                    Border sampleBackdrop = null, sampleGroup = null;
                    foreach (Border b in Controls<Border>(d)) {
                        if (Object.Equals(b.Tag, "GroupOpacityPreviewBackdrop")) sampleBackdrop = b;
                        if (Object.Equals(b.Tag, "GroupOpacityPreviewCard")) sampleGroup = b;
                    }
                    Assert(sampleBackdrop != null && sampleGroup != null &&
                        sampleBackdrop.Height == 104 && sampleGroup.IsVisible,
                        "Compact in-dialog group preview is missing");
                    LinearGradientBrush sampleFill = sampleGroup.Background as LinearGradientBrush;
                    LinearGradientBrush sampleExpected =
                        (LinearGradientBrush)FluentUi.MainGroupBackground("blue-arcs", 50);
                    Assert(sampleFill != null &&
                        sampleFill.GradientStops[0].Color == sampleExpected.GradientStops[0].Color,
                        "In-dialog preview did not update opacity");
                    // Bring the in-dialog preview into the viewport before rendering
                    // the actual window: the settings dialog is intentionally scrollable.
                    sampleBackdrop.BringIntoView();
                    Drain();
                    Picture(d, "opacity-inline-50");
                    LinearGradientBrush preview = group.Background as LinearGradientBrush;
                    LinearGradientBrush expected = (LinearGradientBrush)FluentUi.MainGroupBackground("blue-arcs", 50);
                    Assert(preview != null &&
                        preview.GradientStops[0].Color == expected.GradientStops[0].Color,
                        "Real group surface did not update");
                    // The background selection is also preview-only until Save.
                    Presets(d).SelectedIndex = 1; Drain();
                    preview = (LinearGradientBrush)group.Background;
                    expected = (LinearGradientBrush)FluentUi.MainGroupBackground("graphite", 50);
                    Assert(preview.GradientStops[0].Color == expected.GradientStops[0].Color,
                        "Preset change did not refresh real group preview");
                    Click(d, "Отмена");
                };
                Call(w, "ShowSettings");
                Assert(FluentUi.NormalizeGroupOpacity(Load().GroupOpacity) == 88 &&
                    Load().MainBackgroundPreset == "blue-arcs",
                    "Cancel persisted preview-only values");
                LinearGradientBrush restored = (LinearGradientBrush)group.Background;
                LinearGradientBrush initial = (LinearGradientBrush)before;
                Assert(restored.GradientStops[0].Color == initial.GradientStops[0].Color &&
                    restored.GradientStops[1].Color == initial.GradientStops[1].Color,
                    "Cancel did not restore the original group colors");
                settings = delegate(Window d) {
                    Opacity(d).Value = 100;
                    TileSize(d).Value = 125;
                    Click(d, "Сохранить");
                };
                Call(w, "ShowSettings");
                Assert(FluentUi.NormalizeGroupOpacity(Load().GroupOpacity) == 100,
                    "Saved opacity not persisted");
                Assert(Load().TileScalePercent == 125,
                    "Saved tile size not persisted");
                Button scaledTile = null;
                foreach (Button b in Controls<Button>(w))
                    if (b.Tag is AppItem) { scaledTile = b; break; }
                Assert(scaledTile != null && Math.Abs(scaledTile.Width - 125) < 0.01,
                    "Tile size not applied to existing normal-mode tile");
                settings = delegate(Window d) {
                    Assert(Math.Abs(Opacity(d).Value - 100) < 0.01 &&
                        Math.Abs(TileSize(d).Value - 125) < 0.01,
                        "Opacity or tile size not restored when reopening Settings");
                    TileSize(d).Value = 75;
                    Click(d, "Отмена");
                };
                Call(w, "ShowSettings");
                Assert(Load().TileScalePercent == 125,
                    "Cancelled tile size changed persisted value");
            } finally { w.Close(); }
        });
        Case("clean arc silhouettes retain internal gradients and corner anchoring", delegate {
            Stopwatch clock = Stopwatch.StartNew();
            for (int i = 0; i < 100; i++) {
                DrawingBrush brush = (DrawingBrush)FluentUi.MainWindowBackground("blue-arcs", 510 + i * 17, 390 + i * 5);
                DrawingGroup drawing = (DrawingGroup)brush.Drawing;
                Assert(drawing.Children.Count == 4 && drawing.OpacityMask == null,
                    "Arc silhouettes were replaced with blurred layers");
                foreach (Drawing child in drawing.Children) Assert(child is GeometryDrawing, "Raster background introduced");
                for (int corner = 2; corner < 4; corner++) {
                    GeometryDrawing arc = (GeometryDrawing)drawing.Children[corner];
                    GradientBrush paint = arc.Brush as GradientBrush;
                    Assert(paint != null && paint.Opacity == 1 && paint.GradientStops.Count == 3,
                        "Internal arc gradient missing");
                    foreach (GradientStop stop in paint.GradientStops)
                        Assert(stop.Color.A == 255, "Arc edge is being faded through transparency");
                    Matrix transform = arc.Geometry.Transform.Value;
                    Assert(Math.Abs(transform.M11 - transform.M22) < 0.00001 &&
                        transform.M12 == 0 && transform.M21 == 0, "Arc proportions stretched");
                }
                Rect top = ((GeometryDrawing)drawing.Children[2]).Geometry.Bounds;
                Rect lower = ((GeometryDrawing)drawing.Children[3]).Geometry.Bounds;
                Assert(Math.Abs(top.Left) < 0.01 && Math.Abs(top.Top) < 0.01 &&
                    Math.Abs(lower.Right - brush.Viewbox.Width) < 0.01 &&
                    Math.Abs(lower.Bottom - brush.Viewbox.Height) < 0.01, "Arcs detached from corners");
            }
            Console.WriteLine("100 vector arc backgrounds: " + clock.ElapsedMilliseconds + "ms");
        });
        BackgroundCases();
        app.Shutdown();
        Console.WriteLine("Background cases passed=" + passed + "; failed=" + failed + "; unhandled=" + unhandled);
        return failed == 0 && unhandled == 0 ? 0 : 1;
    }
}
'@
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateExecutable = $true
    $options.OutputAssembly = Join-Path $temp 'BackgroundProbe.exe'
    $options.CompilerOptions = '/main:BackgroundTests'
    $options.TreatWarningsAsErrors = $true
    $framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($reference in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','System.Xml.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')) {
        [void]$options.ReferencedAssemblies.Add((Join-Path $framework $reference))
    }
    $result = $provider.CompileAssemblyFromSource($options, [string[]]$sources)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    & $options.OutputAssembly
    if ($LASTEXITCODE -ne 0) { throw "Background checks failed. Isolated data: $temp" }
    Write-Output "PASS background tests. Isolated data and WPF images: $temp"
} finally { $provider.Dispose(); $env:APPSHELF_TEST_DATA = $previous }
