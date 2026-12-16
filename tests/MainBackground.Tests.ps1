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
    foreach ($file in @('AppShelf.cs','AppShelfExtras.cs','FluentUi.cs','Reminders.cs','SqliteReminderStore.cs','WeatherProviders.cs','BackupManager.cs','VersionInfo.cs','SiteLinks.cs','WindowsIntegration.cs','Collections.cs','CollectionsWindow.cs','AppUpdate.cs','AppUpdateWindow.cs','PluginPackages.cs','PluginManagerWindow.cs','PluginProtocol.cs','PluginRuntime.cs','PluginWidgetView.cs')) {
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
        Assert(top.Background is LinearGradientBrush && bottom.Background is SolidColorBrush,
            "Original panel styles were lost");
        foreach (Border panel in new Border[] { top, bottom }) {
            Assert(panel.Background.IsFrozen && Math.Abs(panel.Background.Opacity - percent / 100.0) < 0.0001,
                "Unexpected panel background at " + percent);
            Assert(panel.Opacity == 1 && panel.Child.Opacity == 1, "Panel controls faded with their background");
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
        foreach (string field in new string[] { "_panelAddButton", "_panelMoreButton", "_panelOverflowButton", "_footerMuteButton" })
        {
            Button button = (Button)Get(w, field);
            double expected = field == "_panelAddButton" ? (0.84 + percent * 0.0016) : (0.80 + percent * 0.002);
            Assert(button.Opacity == 1 && button.Foreground.Opacity == 1 &&
                Math.Abs(button.Background.Opacity - expected) < 0.0001, "Unexpected button backdrop: " + field);
        }
        Panel strip = (Panel)Get(w, "_bottomCompactItems");
        Button mute = (Button)Get(w, "_footerMuteButton");
        w.UpdateLayout();
        Point muteTop = mute.TranslatePoint(new Point(0, 0), bottom);
        double muteBottom = bottom.ActualHeight - muteTop.Y - mute.ActualHeight;
        Assert(Math.Abs(muteTop.Y - 5) < 0.1 && Math.Abs(muteBottom - 5) < 0.1 &&
            Math.Abs(mute.ActualHeight - 32) < 0.1 &&
            ((Border)Get(w, "_monitorBorder")).Padding.Bottom == 0,
            "Footer must have equal five-DIP insets and preserve indicator height");
        foreach (UIElement element in strip.Children)
        {
            Button button = element as Button;
            if (button != null)
                Assert(button.Opacity == 1 && button.Margin.Top == 0 && button.Margin.Bottom == 0 &&
                    Math.Abs(button.Background.Opacity - (0.80 + percent * 0.002)) < 0.0001,
                    "Unexpected built-in footer indicator opacity");
        }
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
    private static void GlassReport(MainWindow w, string label)
    {
        Picture(Content(w), "glass-" + label);
        string folder = Environment.GetEnvironmentVariable("APPSHELF_BACKGROUND_SHOTS");
        if (String.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "glass-" + label + ".png"),
            Path.Combine(folder, "background-acrylic-" + label + ".png"), true);
    }
    private static void GlassResources(string stage)
    {
        using (Process process = Process.GetCurrentProcess())
        {
            process.Refresh(); TimeSpan cpu = process.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 450) { Drain(); System.Threading.Thread.Sleep(12); }
            process.Refresh();
            Console.WriteLine("MAIN-GLASS-RESOURCES {0} sampleMs={1} cpuMs={2:0.0} privateBytes={3} workingSet={4}",
                stage, clock.ElapsedMilliseconds, (process.TotalProcessorTime - cpu).TotalMilliseconds,
                process.PrivateMemorySize64, process.WorkingSet64);
        }
    }
    private static bool IsBlurred(MainWindow w)
    {
        var brush = Content(w).Background as ImageBrush;
        var frame = Get(w, "_mainGlassFrame") as BitmapSource;
        return brush != null && frame != null && Object.ReferenceEquals(brush.ImageSource, frame);
    }
    private static int GlassEdge(FrameworkElement view, int y)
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
    private static double GlassLuminance(byte r, byte g, byte b)
    {
        Func<byte,double> linear = value => {
            double s = value / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        };
        return .2126 * linear(r) + .7152 * linear(g) + .0722 * linear(b);
    }
    private static void GlassCases(string blue, string orange)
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
        Case("Acrylic performs actual spatial blur and keeps wallpaper sample bounded", delegate {
            int w, h;
            var fixture = new DrawingGroup();
            fixture.Children.Add(new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(0,0,120,80))));
            fixture.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(60,0,60,80))));
            var bytes = MainWallpaperGlass.Sample(new DrawingBrush(fixture), 120, 80, out w, out h);
            Assert(bytes[(40*w+59)*4] == 0 && bytes[(40*w+61)*4] == 255, "Fixture is not a sharp edge");
            MainWallpaperGlass.Blur(bytes, w, h, 9, System.Threading.CancellationToken.None);
            Assert(bytes[(40*w+59)*4] > 80 && bytes[(40*w+61)*4] < 180, "Blur did not mix neighbouring pixels");
            Assert(bytes[(40*w+10)*4] == 0 && bytes[(40*w+109)*4] == 255, "Blur sampled outside wallpaper geometry");
            var large = MainWallpaperGlass.Sample(new DrawingBrush(fixture), 3840, 2160, out w, out h);
            Assert(w == MainWallpaperGlass.MaxRaster && h <= MainWallpaperGlass.MaxRaster && large.Length == w*h*4, "Raster budget changed");
        });
        Case("Main Acrylic secondary text contrast over a white wallpaper at the weakest tint", delegate {
            var tint = (Color)MainWallpaperGlass.Tint(MainWallpaperGlass.Alpha(0)).Color;
            byte[] pixel = new byte[] {
                (byte)((255*(255-tint.A)+tint.B*tint.A)/255),
                (byte)((255*(255-tint.A)+tint.G*tint.A)/255),
                (byte)((255*(255-tint.A)+tint.R*tint.A)/255)
            };
            Color muted = ((SolidColorBrush)FluentUi.Secondary).Color;
            double contrast = (GlassLuminance(muted.R, muted.G, muted.B) + .05) /
                (GlassLuminance(pixel[2], pixel[1], pixel[0]) + .05);
            Assert(contrast >= 4.5, "Insufficient secondary-text contrast: " + contrast);
            Console.WriteLine("MAIN-GLASS-CONTRAST ratio=" + contrast.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        });
        Case("native wallpaper edge blurs continuously across a panel boundary and an open gap", delegate {
            RotationSeed("ru", null);
            MainWindow w = Open(); try {
                var host = Content(w);
                Border header = (Border)Get(w, "_headerBorder"), footer = (Border)Get(w, "_footerBorder");
                var art = new DrawingGroup();
                art.Children.Add(new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(0,0,120,80))));
                art.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(60,0,60,80))));
                var brush = new DrawingBrush(art) { Stretch=Stretch.Fill }; brush.Freeze();
                var set = typeof(MainWindow).GetMethod("SetMainWallpaper", Private);
                var preview = typeof(MainWindow).GetMethod("PreviewMainGlass", Private);
                set.Invoke(w, new object[] { brush });
                w.UpdateLayout();
                int band = (int)header.ActualHeight-3;
                int gap = (int)footer.TranslatePoint(new Point(0,0),host).Y-15;
                Assert(GlassEdge(host, gap) > 200, "Synthetic edge is not in a visible background gap");
                GlassReport(w,"wallpaper-off");
                preview.Invoke(w, new object[] { true, 78, 8 });
                Until(delegate { return IsBlurred(w) && (int)Get(w,"_mainGlassTakeRadius")==8; }, "wallpaper at small radius");
                var headerTint = header.Background;
                var original = Get(w, "_mainGlassFrame");
                int lowGap = GlassEdge(host,gap), lowPanel = GlassEdge(host,band);
                GlassReport(w,"wallpaper-radius-8");
                preview.Invoke(w, new object[] { true, 78, 60 });
                Until(delegate { return IsBlurred(w) && (int)Get(w,"_mainGlassTakeRadius")==60; }, "wallpaper at large radius");
                int highGap = GlassEdge(host,gap), highPanel = GlassEdge(host,band);
                Assert(lowGap - highGap > 40 && lowPanel - highPanel > 4 && highGap > 10 && highPanel > 0,
                    "Radius did not soften the same edge beneath the panel and visible gap: " + lowGap+"/"+highGap+"; "+lowPanel+"/"+highPanel);
                Assert(header.Background is SolidColorBrush && Object.ReferenceEquals(headerTint,header.Background) &&
                    host.Effect == null && header.Effect == null && footer.Effect == null && header.Opacity == 1 && footer.Opacity == 1 &&
                    !Object.ReferenceEquals(original,Get(w,"_mainGlassFrame")), "A radius replaced the panel tint or blurred a panel/text");
                GlassReport(w,"wallpaper-radius-60");
                var wide = Get(w,"_mainGlassFrame");
                preview.Invoke(w, new object[] { true, 92, 60 });
                Until(delegate { return (int)Get(w,"_mainGlassTint")==92; }, "tint-only preview");
                Assert(Object.ReferenceEquals(wide,Get(w,"_mainGlassFrame")) && !Object.ReferenceEquals(headerTint,header.Background),
                    "Changing tint unnecessarily reprocessed wallpaper");
                preview.Invoke(w, new object[] { false, 78, 30 });
                Until(delegate { return Object.ReferenceEquals(host.Background,brush) && Get(w,"_mainBlurredWallpaper")==null; },
                    "reset uses untouched source and releases processed brush");
            } finally { w.Close(); }
        });
        Case("Main wallpaper preview/save/reset, separate tint, live wallpaper switching and maximize", delegate {
            RotationSeed("ru", Rotation("startup", blue, orange));
            AppConfig config = Load();
            config.SettingsLastSection = "panel";
            config.BottomPanelOpacity = 67;
            ConfigStore.Save(config);
            MainWindow w = Open(); try {
                Border header = (Border)Get(w, "_headerBorder"), footer = (Border)Get(w, "_footerBorder");
                Until(delegate { return Content(w).Background is ImageBrush; }, "old rotating profile opens");
                Assert(!(header.Background is DrawingBrush), "Legacy profile silently enabled Acrylic");
                var workspace = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                Assert(workspace.AddCore(CoreWidgetSource.Countdown), "Native countdown widget was not placed");
                Assert(workspace.CanvasCards().Count == 1, "No native widget card");
                Border widget = workspace.CanvasCards()[0].Value;
                w.UpdateLayout();
                GlassResources("normal-off");
                GlassReport(w, "before");
                settings = delegate(Window d) {
                    Tagged<CheckBox>(d, "MainAcrylicEnabled").IsChecked = true;
                    Tagged<Slider>(d, "MainAcrylicAlpha").Value = 76;
                    Tagged<Slider>(d, "MainAcrylicRadius").Value = 40;
                    Until(delegate { return IsBlurred(w); }, "live wallpaper-only preview");
                    Assert(Load().MainGlass == null, "Preview saved profile");
                    Click(d, "Отмена");
                };
                Call(w, "ShowSettings");
                Until(delegate { return !IsBlurred(w); }, "Cancel restores original source wallpaper");
                settings = delegate(Window d) {
                    Tagged<CheckBox>(d, "MainAcrylicEnabled").IsChecked = true;
                    Tagged<Slider>(d, "MainAcrylicRadius").Value = 42;
                    Click(d, "Сохранить");
                };
                Call(w, "ShowSettings");
                Until(delegate { return IsBlurred(w) && header.Background is SolidColorBrush && footer.Background is SolidColorBrush; }, "saved main wallpaper blur");
                var group = Controls<Border>((DependencyObject)Get(w, "_tileHost")).Find(b =>
                    (b.Tag as string) == "AppShelfMainGroupCard");
                widget = workspace.CanvasCards()[0].Value;
                Assert(group != null, "Native launcher group is missing");
                Assert(group.Background is SolidColorBrush && widget.Background is SolidColorBrush &&
                    group.Background == header.Background && widget.Background == header.Background && footer.Background == header.Background &&
                    header.Opacity == 1 && group.Opacity == 1 && header.Effect == null && group.Effect == null,
                    "Panels and widget have more than the shared flat tint, or foreground faded");
                GlassResources("normal-on");
                GlassReport(w, "normal");
                var original = Get(w, "_mainGlassFrame");
                Next(w);
                Until(delegate { var current = Get(w, "_mainGlassFrame"); return current != null && !Object.ReferenceEquals(original, current); }, "Acrylic follows changed wallpaper");
                w.WindowState = WindowState.Maximized; Drain();
                Until(delegate { return IsBlurred(w) && Math.Abs((int)Get(w,"_mainGlassTakeWidth") -
                    Content(w).ActualWidth) <= 12; }, "wallpaper resamples while maximized");
                GlassResources("maximized-on");
                GlassReport(w, "maximized");
                w.WindowState = WindowState.Normal; Drain();
                Assert(Load().MainGlass == true && Load().MainGlassRadius == 42 && Load().BottomPanelOpacity == 67,
                    "Main Acrylic unexpectedly changed old panel controls");
                var grouping = typeof(MainWindow).GetMethod("SetGrouping", Private);
                grouping.Invoke(w, new object[] { false });
                Until(delegate { return !((System.Collections.IDictionary)Get(w, "_mainGlassPanes")).Contains(widget); },
                    "detached widget releases its raster");
                grouping.Invoke(w, new object[] { true });
                settings = delegate(Window d) { Press(d, "MainAcrylicReset"); Click(d, "Сохранить"); };
                Call(w, "ShowSettings");
                Until(delegate { return !IsBlurred(w); }, "reset restores original wallpaper");
                Assert(Load().MainGlass == null && Load().MainGlassRadius == null && Load().BottomPanelOpacity == 67, "Reset was not scoped");
                MethodInfo preview = typeof(MainWindow).GetMethod("PreviewMainGlass", Private);
                for (int cycle = 0; cycle < 5; ++cycle)
                {
                    preview.Invoke(w, new object[] { true, 78, 30 + cycle });
                    Until(delegate { return Get(w, "_mainGlassFrame") != null; }, "toggle builds one capped frame");
                    preview.Invoke(w, new object[] { false, 78, 30 });
                    Until(delegate { return Get(w, "_mainGlassFrame") == null && Get(w, "_mainBlurredWallpaper") == null && Object.ReferenceEquals(Content(w).Background,Get(w,"_mainWallpaperSource")); },
                        "toggle releases the source frame");
                }
                GlassResources("normal-after-five-cycles");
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
        GlassCases(blue, orange);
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
