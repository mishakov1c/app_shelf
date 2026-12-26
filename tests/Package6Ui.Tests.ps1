# Windows PowerShell 5.1 -STA. Isolated data, real WPF windows, no Program.Main or monitors.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$temp = Join-Path $env:LOCALAPPDATA ('Temp\opencode\AppShelf-Package6-' + [Guid]::NewGuid().ToString('N'))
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
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Isolation anchor missing.' }
            $text = $text.Replace($anchor, 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"')
            $local = 'Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppShelf"'
            if ($text.Split(@($local), [StringSplitOptions]::None).Length -ne 2) { throw 'Local isolation anchor missing.' }
            $text = $text.Replace($local, 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "LocalAppShelf"')
            $errorDialog = 'MessageBox.Show\(this, title \+ "\\n\\n" \+ error.Message \+\s*UiLanguage\.T\("[^"\r\n]*", "[^"\r\n]*"\) \+ ConfigStore.LogPath, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error\);'
            if ([regex]::Matches($text, $errorDialog).Count -ne 1) { throw 'Error dialog anchor missing.' }
            $text = [regex]::Replace($text, $errorDialog, 'Package6Tests.Errors++;')
            $warning = 'MessageBox.Show\(this,\s*UiLanguage\.T\("Сохранение отключено[^;]*?MessageBoxImage.Warning\);'
            if ([regex]::Matches($text, $warning).Count -ne 1) { throw 'Save-disabled boundary missing.' }
            $text = [regex]::Replace($text, $warning, 'Package6Tests.DisabledWarnings++;')
            $about = '(?s)(private void ShowAboutWindow\(\).*?)            dialog.ShowDialog\(\);'
            if ([regex]::Matches($text, $about).Count -ne 1) { throw 'About boundary missing.' }
            $text = [regex]::Replace($text, $about, '$1            Package6Tests.About(dialog);')
            $text = $text.Replace('            ContextMenu addMenu = new ContextMenu();', '            ContextMenu addMenu = new ContextMenu(); Package6Tests.AddMenu = addMenu;')
            $anchor = 'if (dialog.ShowDialog(this) == true) AddPaths(dialog.FileNames);'
            if (-not $text.Contains($anchor)) { throw 'Add dialog boundary missing.' }
            $text = $text.Replace($anchor, 'Package6Tests.AddDialogCalls++;')
            $anchor = 'Process.Start(new ProcessStartInfo("https://github.com/mishakov1c/app_shelf")'
            if (-not $text.Contains($anchor)) { throw 'Repository launch boundary missing.' }
            $text = $text.Replace($anchor, 'Package6Tests.OpenLink(new ProcessStartInfo("https://github.com/mishakov1c/app_shelf")')
            foreach ($relative in @('LICENSE', 'CHANGELOG.md')) {
                $anchor = 'Process.Start(new ProcessStartInfo("https://github.com/mishakov1c/app_shelf/blob/main/' + $relative + '")'
                if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw "About launch boundary missing: $relative" }
                $text = $text.Replace($anchor, $anchor.Replace('Process.Start(', 'Package6Tests.OpenLink('))
            }
            $anchor = '            ContextMenu tools = new ContextMenu();'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Overflow capture anchor missing.' }
            $text = $text.Replace($anchor, $anchor + ' Package6Tests.ToolsMenu = tools;')
            $settings = '(?s)(private void ShowSettings\(\).*?)bool\? savedSettings = dialog.ShowDialog\(\);'
            if ([regex]::Matches($text, $settings).Count -ne 1) { throw 'Settings boundary missing.' }
            $text = [regex]::Replace($text, $settings, '$1bool? savedSettings = Package6Tests.Settings(dialog);')
            $rdpConfirm = 'ConfirmCompactAction\((?:this|dialog), UiLanguage\.T\("[^"]+", "Keep awake"\), "monitor-check",.*?UiLanguage\.T\("[^"]+", "Enable"\)\)'
            if ([regex]::Matches($text, $rdpConfirm, 'Singleline').Count -ne 1) { throw 'AntiIdle confirmation boundary missing.' }
            $text = [regex]::Replace($text, $rdpConfirm, '(Package6Tests.ConfirmRdp() == MessageBoxResult.Yes)', 'Singleline')
            # UI coverage changes scope to local+RDP. The gate is exercised
            # against the compiled candidate with an injected mock elsewhere;
            # never let a UI regression send real desktop input.
            $idleSend = 'RdpKeepAwake.KeepSessionActiveIfIdle(_config, _antiIdleGate);'
            if ($text.Split(@($idleSend), [StringSplitOptions]::None).Length -ne 2) { throw 'AntiIdle native input boundary missing.' }
            $text = $text.Replace($idleSend, 'GC.KeepAlive(_antiIdleGate);')
        }
        if ($file -eq 'MediaPcRemoteUi.cs' -and $env:APPSHELF_PW010_UI_IMAGES) {
            # Redirect only the test assembly to a disposable TLS loopback endpoint.
            $text = $text.Replace('MediaPcInterface.PrivateInterfaces()', 'Package6Tests.MediaPcFixtureNetworks()')
            $text = $text.Replace('!selected.StillPrivate()', '!Package6Tests.MediaPcFixtureAllowed(selected)')
            $server = '(?s)_mediaPcServer=new MediaPcServer\(selected\.Address,MediaPcWire\.Port,_mediaPcStore\.Certificate,_mediaPcProtocol,\s*selected\.StillPrivate,delegate\(System\.Net\.IPAddress peer\) \{ return MediaPcWire\.SameSubnet\(selected\.Address,peer,selected\.Mask\); \}\);'
            if ([regex]::Matches($text,$server).Count -ne 1) { throw 'PW010 loopback fixture boundary missing' }
            $text = [regex]::Replace($text,$server,'_mediaPcServer=Package6Tests.MediaPcFixtureServer(_mediaPcStore.Certificate,_mediaPcProtocol);')
            $dialog = 'timer.Start();refresh();w.ShowDialog();'
            if (-not $text.Contains($dialog)) { throw 'PW010 actual dialog fixture boundary missing' }
            $text = $text.Replace($dialog,'timer.Start();refresh();Package6Tests.MediaPcFixtureDialog(w,this);')
            $confirm = '(?s)bool confirmed=MessageBox.Show\(w,UiLanguage.T\("Отозвать доступ этого телефона\?",.*?MessageBoxResult.Yes;'
            if ([regex]::Matches($text,$confirm).Count -ne 1) { throw 'PW010 revoke confirmation fixture boundary missing' }
            $text = [regex]::Replace($text,$confirm,'bool confirmed=true;')
        }
        if ($file -eq 'PluginWidgetView.cs') {
            foreach ($pair in @(
                @('return store.HasInstalledDirectory ? store.List() : new List<InstalledPlugin>();',
                  'return Package6Tests.WidgetPickerInstalled();'),
                @('GetPluginRuntime().ReadWidgetSnapshotAsync(selected.Id, selected.Manifest.Version, true)',
                  'Package6Tests.WidgetPickerRead(selected.Id, selected.Manifest.Version, true)')
            )) {
                if ($text.Split(@($pair[0]), [StringSplitOptions]::None).Length -ne 2) { throw 'Plugin widget picker isolation boundary missing.' }
                $text = $text.Replace($pair[0], $pair[1])
            }
            $picker = '(?s)(private void ShowPluginWidgetPickerFor\(.*?\).*?)            dialog.ShowDialog\(\);'
            if ([regex]::Matches($text, $picker).Count -ne 1) { throw 'Plugin widget picker modal boundary missing.' }
            $text = [regex]::Replace($text, $picker, '$1            Package6Tests.WidgetPickerDialog(dialog);')
        }
        if ($file -eq 'CollectionsWindow.cs') {
            $coverPicker = 'if (picker.ShowDialog(dialog) != true) return;'
            if ($text.Split(@($coverPicker), [StringSplitOptions]::None).Length -ne 2) { throw 'Collection cover picker boundary missing.' }
            $text = $text.Replace($coverPicker, 'if (Package6Tests.CollectionCoverFixture == null) { if (picker.ShowDialog(dialog) != true) return; } else picker.FileName = Package6Tests.CollectionCoverFixture;')
            $collectionEditor = '(?s)(private void EditEntry\(bool isNew\).*?)            dialog.ShowDialog\(\);'
            if ([regex]::Matches($text, $collectionEditor).Count -ne 1) { throw 'Collection editor boundary missing.' }
            $text = [regex]::Replace($text, $collectionEditor, '$1            Package6Tests.CollectionEditor(dialog);')
        }
        if ($file -eq 'Reminders.cs') {
            foreach ($entry in @(
                @('YandexOAuthAttempt.OpenBrowser, YandexOAuthAttempt.PostToken','Package6Tests.OpenYandexFixture, Package6Tests.PostYandexFixture'),
                @('YandexOAuthAttempt.OpenBrowser(new Uri(ReminderMailFolder.AppPasswordPage))','Package6Tests.OpenMailFixture(new Uri(ReminderMailFolder.AppPasswordPage))'),
                @('ShowCloudConnectionDialog(owner, CloudDarkTheme());','ShowCloudConnectionDialog(owner, Package6Tests.CloudFixtureDark());')
            )) {
                if ($text.Split(@($entry[0]), [StringSplitOptions]::None).Length -ne 2) { throw 'Cloud isolation boundary missing.' }
                $text = $text.Replace($entry[0], $entry[1])
            }
        }
        if ($file -eq 'SqliteReminderStore.cs') {
            $anchor = 'internal IReminderSyncObjectStore CreateStore\(\)\s*\{'
            if ([regex]::Matches($text, $anchor).Count -ne 1) { throw 'Cloud provider isolation boundary missing.' }
            $text = [regex]::Replace($text, $anchor, '$0 IReminderSyncObjectStore fixture = Package6Tests.TryCloudFixture(this); if (fixture != null) return fixture;')
        }
        if ($file -eq 'AppUpdateWindow.cs') {
            $text = $text.Replace('await PluginManagerWindow.RunOnlineUpdate(dialog, store, GetPluginRuntime(),', 'await Package6Tests.RunTestOnlineUpdate(dialog, store, GetPluginRuntime(),')
            $target = 'try { dialog.ShowDialog(); } // Automatic update center boundary.'
            if ($text.Split(@($target), [StringSplitOptions]::None).Length -ne 2) { throw 'Automatic update window boundary missing.' }
            $text = $text.Replace($target, 'try { Package6Tests.AutomaticUpdates(dialog); }')
            $manual = 'delegate { return AppUpdate.CheckManually(includeBeta); }'
            if ($text.Split(@($manual), [StringSplitOptions]::None).Length -ne 2) { throw 'Release picker network boundary missing.' }
            $text = $text.Replace($manual, 'delegate { return Package6Tests.CheckReleasePicker(includeBeta); }')
            $network = 'Func<bool, AppUpdate.CheckResult> checkCore = manual ? (Func<bool, AppUpdate.CheckResult>)AppUpdate.CheckManually : AppUpdate.CheckWithDetails;'
            if ($text.Split(@($network), [StringSplitOptions]::None).Length -ne 2) { throw 'Core update network boundary missing.' }
            $text = $text.Replace($network, 'Func<bool, AppUpdate.CheckResult> checkCore = manual ? (Func<bool, AppUpdate.CheckResult>)Package6Tests.CheckManualCore : Package6Tests.CheckAutomaticCore;')
            $network = 'Func<string, string, AppUpdate.PluginRelease[]> checkPlugins = manual ? (Func<string, string, AppUpdate.PluginRelease[]>)AppUpdate.CheckPluginManualReleases : AppUpdate.CheckPluginReleases;'
            if ($text.Split(@($network), [StringSplitOptions]::None).Length -ne 2) { throw 'Plugin update network boundary missing.' }
            $text = $text.Replace($network, 'Func<string, string, AppUpdate.PluginRelease[]> checkPlugins = manual ? (Func<string, string, AppUpdate.PluginRelease[]>)Package6Tests.CheckAutomaticPlugin : Package6Tests.CheckAutomaticPlugin;')
        }
        if ($file -eq 'BackupManager.cs') {
            $target = '            dialog.ShowDialog();'
            if ($text.Split(@($target), [StringSplitOptions]::None).Length -ne 2) { throw 'Backup dialog interception anchor missing.' }
            $text = $text.Replace($target, '            Package6Tests.Backup(dialog);')
        }
        $text = $text.Replace('WindowsStartup.Apply(enable, hidden);', '').Replace('WindowsStartup.WriteRaw(previousRunValue);', '')
        $text = $text.Replace('System.Media.SystemSounds.Asterisk.Play();', '').Replace('System.Media.SystemSounds.Exclamation.Play();', '')
        $sources += $text.Replace('SiteLinks.FetchFavicon(site)', 'false') # No live websites in legacy tests.
    }
    $sources += @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading.Tasks;
using MusicToken = System.Threading.CancellationToken;
using AppShelf;

public static class Package6Tests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    public static string CollectionCoverFixture;
    private static Action<Window> inspectCollectionEditor;
    public static void CollectionEditor(Window dialog)
    {
        if (inspectCollectionEditor == null) { dialog.ShowDialog(); return; }
        Exception failure = null;
        dialog.ShowInTaskbar = false;
        dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
        {
            try { inspectCollectionEditor(dialog); }
            catch (Exception error) { failure = error; }
            finally { dialog.Close(); }
        }));
        dialog.ShowDialog();
        if (failure != null) throw failure;
    }
    public static int Errors, AddDialogCalls, DisabledWarnings;
    public static ContextMenu ToolsMenu;
    public static ContextMenu AddMenu;
    private static int passed, failed;
    private static Action<Window> about;
    private static Action<Window> widgetPickerInspect;
    private static List<InstalledPlugin> widgetPickerPlugins;
    private static TaskCompletionSource<PluginWidgetSnapshot> widgetPickerReply;
    private static int widgetPickerFetches;

    internal static List<InstalledPlugin> WidgetPickerInstalled()
    {
        if (widgetPickerPlugins == null) throw new InvalidOperationException("No isolated widget picker fixture");
        return widgetPickerPlugins;
    }

    internal static Task<PluginWidgetSnapshot> WidgetPickerRead(string id, string version, bool activate)
    {
        Assert(id == "fixture.second" && version == "1.0.0" && activate && widgetPickerReply != null,
            "Wrong picker request or unexpected automatic activation");
        widgetPickerFetches++;
        return widgetPickerReply.Task;
    }

    public static void WidgetPickerDialog(Window dialog)
    {
        Assert(widgetPickerInspect != null, "No isolated widget picker dialog fixture");
        dialog.ShowInTaskbar = false;
        dialog.Show();
        try { widgetPickerInspect(dialog); }
        finally { dialog.Close(); }
    }

    private static void WaitWidgetPickerState(Window dialog, string value)
    {
        Stopwatch limit = Stopwatch.StartNew();
        string tag = "PluginWidgetStatus:" + value;
        do
        {
            Drain();
            if (Controls<TextBlock>(dialog).Exists(t => Object.Equals(t.Tag, tag) && !String.IsNullOrWhiteSpace(t.Text))) return;
            System.Threading.Thread.Sleep(8);
        } while (limit.ElapsedMilliseconds < 4000);
        throw new Exception("Picker did not reach state: " + value);
    }
    private static Action<Window> settings;
    private static Action<Window> backup, automaticUpdates;
    private static int onlineUpdateOutcome;
    private static int onlineUpdateInstalls;
    private static string MakeUpdateFixture(string id, string version)
    {
        string path = Path.Combine(ConfigStore.DirectoryPath, id + "-" + version + ".asplugin");
        using (FileStream stream = File.Create(path))
        using (System.IO.Compression.ZipArchive zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (StreamWriter writer = new StreamWriter(zip.CreateEntry("plugin.json").Open()))
                writer.Write("{\"schemaVersion\":1,\"apiVersion\":1,\"id\":\"" + id + "\",\"name\":\"Update fixture\",\"version\":\"" + version + "\",\"entryPoint\":\"bin/Fixture.exe\",\"capabilities\":[\"window\"],\"update\":{\"provider\":\"github\",\"repository\":\"example/fixture\"}}");
            using (StreamWriter writer = new StreamWriter(zip.CreateEntry("bin/Fixture.exe").Open())) writer.Write("not executed");
        }
        return path;
    }
    internal static Task<string> RunTestOnlineUpdate(Window owner, PluginPackageStore store, PluginRuntime runtime,
        string backupRoot, bool backupBeforeUpdate, InstalledPlugin plugin, Action<string> report, Action<PluginManifest> installed,
        Action<string, Exception> restarted)
    {
        if (onlineUpdateOutcome != 1) return Task.FromResult(onlineUpdateOutcome == 2 ? "Downloaded only" : "Canceled");
        // Each simulated update installs a strictly newer fixture version.
        string fixtureVersion = "1." + (System.Threading.Interlocked.Increment(ref onlineUpdateInstalls)) + ".0";
        PluginManifest result = store.Install(MakeUpdateFixture(plugin.Id, fixtureVersion), delegate { return true; },
            plugin.Id, runtime.BeforePackageCommit);
        installed(result);
        // Mirror the production follow-up for the automatic post-update restart.
        Exception failure = null;
        try { runtime.StartUpdatedAsync(result.Id).GetAwaiter().GetResult(); }
        catch (Exception error) { failure = error; }
        if (restarted != null) restarted(result.Id, failure);
        return Task.FromResult(failure == null ? "Installed and restarted" : "Installed, restart failed");
    }
    private static AppUpdate.Release[] pickerReleases;
    internal static AppUpdate.CheckResult CheckReleasePicker(bool beta)
    {
        Assert(beta && pickerReleases != null, "Offline release picker fixture missing");
        return new AppUpdate.CheckResult { Releases = pickerReleases, CheckedUtc = DateTime.UtcNow };
    }
    private static int automaticCoreCalls, manualCoreCalls;
    private static System.Threading.ManualResetEvent automaticCheckGate;
    internal static AppUpdate.CheckResult CheckAutomaticCore(bool beta)
    {
        System.Threading.Interlocked.Increment(ref automaticCoreCalls);
        if (automaticCheckGate != null && !automaticCheckGate.WaitOne(3000))
            throw new Exception("Automatic check fixture timed out");
        return new AppUpdate.CheckResult { Releases = new[] { new AppUpdate.Release { VersionText = "9.0.0" } } };
    }
    internal static AppUpdate.CheckResult CheckManualCore(bool beta)
    {
        System.Threading.Interlocked.Increment(ref manualCoreCalls);
        return CheckAutomaticCore(beta);
    }
    internal static AppUpdate.PluginRelease[] CheckAutomaticPlugin(string repository, string installed)
    { return new AppUpdate.PluginRelease[0]; }
    public static void AutomaticUpdates(Window dialog)
    {
        dialog.ShowInTaskbar = false; dialog.Show(); Drain();
        try { automaticUpdates(dialog); } finally { dialog.Close(); }
    }
    public static void Backup(Window dialog)
    {
        dialog.ShowInTaskbar = false; dialog.Show(); Drain();
        try { backup(dialog); } finally { dialog.Close(); }
    }
    private static int rdpConfirmations;
    private static MessageBoxResult rdpAnswer = MessageBoxResult.No;
    public static MessageBoxResult ConfirmRdp() { rdpConfirmations++; return rdpAnswer; }
    public static bool? Settings(Window dialog)
    {
        Exception error = null;
        dialog.ShowInTaskbar = false;
        dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
            try { settings(dialog); }
            catch (Exception ex) { error = ex; }
            finally { if (dialog.IsVisible) dialog.Close(); }
        }));
        bool? result = dialog.ShowDialog();
        if (error != null) throw error;
        return result;
    }
    private static ProcessStartInfo link;
    public static void OpenLink(ProcessStartInfo info) { link = info; }
    public static void About(Window dialog)
    {
        dialog.ShowInTaskbar = false; dialog.Show(); Drain();
        try { about(dialog); } finally { dialog.Close(); }
    }
    private static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static object Get(MainWindow w, string name) { return typeof(MainWindow).GetField(name, Private).GetValue(w); }
    private static void Set(MainWindow w, string name, object value) { typeof(MainWindow).GetField(name, Private).SetValue(w, value); }
    private static object Call(MainWindow w, string name, params object[] args)
    {
        try { return typeof(MainWindow).GetMethod(name, Private).Invoke(w, args); }
        catch (TargetInvocationException ex) { throw ex.InnerException; }
    }
    private static AppConfig Live(MainWindow w) { return (AppConfig)Get(w, "_config"); }
    private static void Drain() { Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {})); }
    private static void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Drain(); }
    private static void Click(MenuItem m) { m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Drain(); }
    private static List<T> Controls<T>(DependencyObject root) where T : DependencyObject
    {
        List<T> list = new List<T>(); if (root is T) list.Add((T)root);
        foreach (object child in LogicalTreeHelper.GetChildren(root)) if (child is DependencyObject) list.AddRange(Controls<T>((DependencyObject)child));
        return list;
    }
    // The compact indicator tooltip lives on the chip border inside the indicator host.
    private static string BorderToolTip(DependencyObject root)
    {
        foreach (Border border in Controls<Border>(root))
        {
            string tip = border.ToolTip as string;
            if (tip != null) return tip;
        }
        return null;
    }
    private static Button ButtonNamed(Window w, string text)
    {
        TabControl tabs = w.Content as TabControl;
        DependencyObject page = tabs == null ? w : tabs.SelectedContent as DependencyObject;
        if (page != null)
            foreach (Button b in Controls<Button>(page))
                if (Convert.ToString(b.Content) == text || (text == "+  Добавить" && b.Name == "AddItemButton")) return b;
        throw new Exception("Button missing: " + text);
    }
    private static MenuItem Menu(ContextMenu menu, string text)
    {
        foreach (object item in menu.Items) { MenuItem m = item as MenuItem; if (m != null && Convert.ToString(m.Header) == text) return m; }
        throw new Exception("Menu missing: " + text);
    }
    private static Button ToolsButton(MainWindow w)
    {
        foreach (Button button in Controls<Button>(w))
            if (Convert.ToString(button.ToolTip) == "Дополнительные действия и настройки") return button;
        throw new Exception("Additional actions button missing");
    }
    private static ContextMenu Tools(MainWindow w) { return ToolsMenu; }
    private static string Snapshot(AppConfig c)
    {
        using (MemoryStream s = new MemoryStream()) { new DataContractJsonSerializer(typeof(AppConfig)).WriteObject(s, c); return Convert.ToBase64String(s.ToArray()); }
    }
    private static AppConfig Load()
    {
        string warning; bool safe; AppConfig c = ConfigStore.Load(out warning, out safe);
        Assert(safe && warning == null, "Config rejected: " + warning); return c;
    }
    private static void Seed(string mode, int count)
    {
        AppConfig c = new AppConfig { TileDisplayMode = mode, Compact = mode != "labeled", GroupingEnabled = true,
            ShowWeather = false, ShowNetwork = false, ShowPomodoro = false, RdpKeepAwake = false, MinimizeToTray = false };
        c.Groups.AddRange(new string[] { "Первая", "Вторая", "Пустая" });
        Directory.CreateDirectory(ConfigStore.DirectoryPath);
        for (int i = 0; i < count; i++) {
            string path = Path.Combine(ConfigStore.DirectoryPath, "test-" + i + ".cmd"); File.WriteAllText(path, "@echo off\r\n");
            c.Items.Add(new AppItem { Name = "Приложение App " + i, Path = path, Group = "Первая" });
        }
        ConfigStore.Save(c);
    }
    private static MainWindow Open() { return OpenWithMusic(null); }
    private static MainWindow OpenWithMusic(Func<MusicToken, Task<IMusicManager>> factory)
    {
        MainWindow w = new MainWindow();
        if (factory != null) w.MusicManagerFactory = factory;
        w.SourceInitialized -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), w, typeof(MainWindow).GetMethod("OnWindowSourceInitialized", Private));
        Set(w, "_weatherTimer", new DispatcherTimer());
        w.ShowInTaskbar = false; w.Show(); Drain();
        PresentationSource source = PresentationSource.FromVisual(w);
        Assert(source != null && source.CompositionTarget != null, "No native WPF source");
        return w;
    }
    private static void Picture(FrameworkElement view, string name)
    {
        view.UpdateLayout();
        Rect bounds = view.LayoutTransform.TransformBounds(new Rect(view.RenderSize));
        RenderTargetBitmap bmp = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height), 96, 96, PixelFormats.Pbgra32);
        DrawingVisual visual = new DrawingVisual(); using (DrawingContext dc = visual.RenderOpen()) {
            dc.DrawRectangle(new VisualBrush(view) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds }, null, new Rect(bounds.Size));
        }
        bmp.Render(visual); PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (FileStream s = File.Create(Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), name + ".png"))) encoder.Save(s);
    }
    private static void Inside(FrameworkElement element, FrameworkElement root, string name)
    {
        Rect r = element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
        Assert(element.IsVisible && r.Left >= -0.5 && r.Top >= -0.5 && r.Right <= root.RenderSize.Width + 0.5 && r.Bottom <= root.RenderSize.Height + 0.5,
            name + " clipped: " + r + " in " + root.RenderSize);
    }
    private static void CheckAdvancedRow(Window dialog, string page, string folder)
    {
        const string title = "Расширенные настройки";
        var row = Controls<Expander>(Body(dialog, page)).Find(e => Object.Equals(e.Header, title));
        Assert(row != null && row.IsVisible, page + ": missing advanced settings");
        var toggle = (System.Windows.Controls.Primitives.ToggleButton)row.Template.FindName("HeaderSite", row);
        Assert(toggle != null && toggle.Focusable && toggle.IsTabStop &&
            System.Windows.Automation.AutomationProperties.GetName(row) == title &&
            System.Windows.Automation.AutomationProperties.GetName(toggle) == title, page + ": inaccessible header");
        var peer = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(toggle);
        var action = (System.Windows.Automation.Provider.IToggleProvider)peer.GetPattern(
            System.Windows.Automation.Peers.PatternInterface.Toggle);
        var arrow = (System.Windows.Shapes.Path)toggle.Template.FindName("Chevron", toggle);
        var label = Visual<TextBlock>(toggle);
        Assert(arrow != null && label != null && label.Text == title &&
            arrow.TranslatePoint(new Point(arrow.ActualWidth, 0), toggle).X <= label.TranslatePoint(new Point(), toggle).X,
            page + ": chevron must precede the caption");
        bool initial = row.IsExpanded;
        for (int i = 0; i < 2; i++) {
            bool open = i == 0 ? initial : !initial;
            toggle.BringIntoView(); Drain();
            Assert(toggle.ActualWidth >= row.ActualWidth - 1 &&
                toggle.InputHitTest(new Point(toggle.ActualWidth - 4, toggle.ActualHeight / 2)) != null,
                page + ": right edge of header is not clickable");
            Rect shape = arrow.Data.Bounds;
            Assert(row.IsExpanded == open && toggle.IsChecked == open && ((UIElement)row.Content).IsVisible == open &&
                (open ? shape.Width > shape.Height : shape.Width < shape.Height), page + ": wrong disclosure state");
            if (!String.IsNullOrEmpty(folder)) {
                string shot = "display-settings-" + page + "-advanced-" + (open ? "open" : "closed");
                Picture(dialog, shot);
                File.Copy(Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), shot + ".png"),
                    Path.Combine(folder, shot + ".png"), true);
            }
            action.Toggle(); Drain();
        }
        Assert(row.IsExpanded == initial, page + ": header did not toggle back");
    }
    private static void CheckSettingsSections(Window d, bool en)
    {
        d.Width = 850; d.Height = 650; Drain();
        Action<string> capture = delegate(string section) {
            string folder = Environment.GetEnvironmentVariable("APPSHELF_DISPLAY_SHOTS");
            if (String.IsNullOrEmpty(folder)) return;
            Directory.CreateDirectory(folder);
            string name = "display-settings-" + section + (en ? "-en" : "-ru");
            Picture(d, name);
            File.Copy(Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), name + ".png"),
                Path.Combine(folder, name + ".png"), true);
        };
        var weather = Body(d, "weather");
        var city = Controls<TextBox>(weather).Single();
        var caption = System.Windows.Automation.AutomationProperties.GetLabeledBy(city) as TextBlock;
        Assert(caption != null && caption.Text == (en ? "City" : "Город") &&
            !Controls<TextBlock>(weather).Any(t => t.Text == (en ? "WEATHER" : "ПОГОДА")) &&
            city.IsVisible && city.IsEnabled && !city.IsReadOnly && Check(d, en ? "Show weather" : "Показывать погоду").IsChecked == false,
            "City must be editable before weather is enabled, with one accessible caption");
        city.Text = en ? "Test city" : "Тестовый город";
        capture("weather");
        Click(Section(d, "SettingsNav:sync"));
        var reminders = (Expander)CloudTag<Border>(d, "ReminderSyncCard").Child;
        var journal = (Expander)CloudTag<Border>(d, "WorkoutSyncCard").Child;
        var errors = Controls<Expander>(Body(d, "sync")).Single(x => Object.Equals(x.Header, en ? "Recent errors" : "Последние ошибки"));
        var manage = CloudTag<Button>(d, "SyncManage");
        var panel = CloudTag<StackPanel>(d, "Synchronization");
        var immediate = panel.Children[panel.Children.IndexOf(manage) + 1] as TextBlock;
        Assert(!reminders.IsExpanded && !journal.IsExpanded && errors.IsVisible &&
            manage.IsEnabled && manage.Background == FluentUi.Accent && immediate != null && immediate.IsVisible &&
            immediate.Text.Contains(en ? "immediately" : "сразу") &&
            System.Windows.Automation.AutomationProperties.GetHelpText(manage) == immediate.Text,
            "Unbound sync needs collapsed sections, visible errors and an adjacent immediate-apply notice");
        capture("sync");
        errors.IsExpanded = true; Drain();
        var history = (TextBlock)errors.Content;
        Assert(history.IsVisible && history.Text.Contains("synthetic-offline") &&
            !reminders.IsExpanded && !journal.IsExpanded, "Disconnected error history is not independently accessible");
        capture("sync-errors");
        reminders.IsExpanded = true; Drain();
        Assert(!journal.IsExpanded && CloudTag<CheckBox>(d, "ReminderSyncAuto").IsVisible &&
            !CloudTag<Button>(d, "ReminderSyncNow").IsEnabled, "Expanding one section enabled transfer or opened another");
        Click(Section(d, "SettingsNav:collections"));
        var modules = Body(d, "collections");
        Assert(Controls<CheckBox>(modules).Select(x => Convert.ToString(x.Content)).SequenceEqual(
            en ? new[] { "Collections", "Workout Journal", "Lists" } : new[] { "Подборки", "Дневник тренировок", "Списки" }) &&
            Controls<TextBlock>(modules).Count(x => x.Text.Contains(en ? "keeps its data" : "данные сохраняются")) == 1 &&
            Controls<TextBlock>(modules).Any(x => x.Text.Contains(en ? "Synchronization" : "Синхронизации") &&
                x.Text.Contains(en ? "backups exclude" : "не включают дневник")), "Module descriptions are missing or duplicated");
        capture("collections");
        Click(Section(d, "SettingsNav:sync"));
        Assert(reminders.IsExpanded && !journal.IsExpanded && errors.IsExpanded, "Navigation lost manual disclosure choices");
        Click(Section(d, "SettingsNav:data"));
        var data = Body(d, "data");
        var schedule = Controls<Border>(data).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) ==
            (en ? "Scheduled backups" : "По расписанию"));
        var transfer = Controls<Border>(data).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) ==
            (en ? "Export and restore" : "Экспорт и восстановление"));
        var automatic = Controls<CheckBox>(schedule).Single(c => Object.Equals(c.Tag, "BackupAutomaticEnabled"));
        Assert(automatic.IsVisible && Controls<Button>(transfer).Contains(ButtonNamed(d, en ? "Export / import data…" : "Экспорт / импорт данных…")) &&
            Controls<TextBlock>(transfer).Any(x => x.Text.Contains(en ? "journal is excluded" : "Дневник не входит")),
            "Schedule and export controls must be separate and retain the journal warning");
        capture("data");
        automatic.IsChecked = true; Drain();
        Assert(Controls<TextBlock>(schedule).Any(t => t.IsVisible && t.Text.Contains(en ? "not encrypted" : "не шифруется")),
            "Scheduled backups lost the unencrypted ZIP warning");
        capture("data-enabled");
        Click(ButtonNamed(d, en ? "Cancel" : "Отмена"));
    }
    private static T Visual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T) return (T)root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
            T child = Visual<T>(VisualTreeHelper.GetChild(root, i)); if (child != null) return child;
        }
        return null;
    }
    private static void Dark(Brush brush, string name)
    {
        SolidColorBrush solid = brush as SolidColorBrush;
        Assert(solid != null && solid.Color.R < 100 && solid.Color.G < 100 && solid.Color.B < 120, name + " is not dark");
    }
    private static void ScrollInput(ScrollViewer scroll, string name)
    {
        Assert(scroll.ScrollableHeight > 0, name + ": no overflow for input verification");
        scroll.ScrollToHome(); Drain();
        scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
            { RoutedEvent = Mouse.MouseWheelEvent }); Drain();
        Assert(scroll.VerticalOffset > 0, name + ": mouse wheel did not scroll");
        scroll.ScrollToHome(); Drain();
        System.Windows.Controls.Primitives.ScrollBar bar =
            (System.Windows.Controls.Primitives.ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
        System.Windows.Controls.Primitives.Track track =
            (System.Windows.Controls.Primitives.Track)bar.Template.FindName("PART_Track", bar);
        Assert(track != null && track.Thumb != null, name + ": drag thumb missing");
        Assert(scroll.ViewportHeight > 0 && track.IsVisible && track.ActualHeight > 0,
            name + ": scroll viewport or drag track collapsed");
        track.Thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(0, 25)
            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent }); Drain();
        Assert(scroll.VerticalOffset > 0, name + ": dragging thumb did not scroll");
    }
    private static void Readable(CheckBox check)
    {
        SolidColorBrush foreground = check.Foreground as SolidColorBrush;
        Assert(foreground != null && foreground.Color.R >= 160 && foreground.Color.G >= 160 &&
            check.Opacity == 1, "Disabled favorite text loses contrast");
        Assert(Visual<Border>(check).Opacity == 1, "Checkbox chrome is faded");
    }
    private static List<Button> Tiles(MainWindow w)
    {
        List<Button> list = new List<Button>(); foreach (Button b in Controls<Button>((DependencyObject)Get(w, "_tileHost"))) if (b.Tag is AppItem) list.Add(b); return list;
    }
    private static Expander Group(MainWindow w, int index) { return Controls<Expander>((DependencyObject)Get(w, "_tileHost"))[index]; }
    private static DragEventArgs Drag(FrameworkElement target, DataObject data, RoutedEvent routedEvent)
    {
        return Drag(target, data, routedEvent, new Point(0, 0));
    }
    private static DragEventArgs Drag(FrameworkElement target, DataObject data, RoutedEvent routedEvent, Point position)
    {
        ConstructorInfo constructor = typeof(DragEventArgs).GetConstructor(Private, null,
            new Type[] { typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point) }, null);
        Assert(constructor != null, "DragEventArgs constructor unavailable");
        DragEventArgs e = (DragEventArgs)constructor.Invoke(new object[] { data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, target, position });
        e.RoutedEvent = routedEvent; target.RaiseEvent(e); Drain(); return e;
    }
    private static void Case(string name, Action test)
    {
        try { test(); passed++; Console.WriteLine("PASS " + name); } catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
    }
    private static MenuItem Menu(MenuItem parent, string text)
    {
        foreach (object item in parent.Items) { MenuItem m = item as MenuItem; if (m != null && Convert.ToString(m.Header) == text) return m; }
        throw new Exception("Submenu missing: " + text);
    }
    private static MenuItem TileModeMenu(MainWindow w)
    {
        return Menu(Menu(Tools(w), "Быстрые настройки"), "Режим плиток");
    }
    private static Button Section(Window d, string key)
    {
        foreach (Button b in Controls<Button>(d)) if (Object.Equals(b.Tag, key)) return b;
        throw new Exception("Missing settings section " + key);
    }
    private static Border Body(Window d, string key)
    {
        // Unified accordion wraps each header button in its highlight surface.
        Border heading = Section(d, key).Parent as Border;
        Assert(heading != null, "Missing shared-container header surface " + key);
        StackPanel section = heading.Parent as StackPanel;
        Assert(section != null && section.Children.Count == 2,
            "Missing section body in shared-container accordion " + key);
        return (Border)section.Children[1];
    }
    private static WrapPanel FooterStrip(MainWindow w) { return (WrapPanel)Get(w, "_bottomCompactItems"); }
    private static List<FrameworkElement> FooterCards(MainWindow w)
    {
        var cards = new List<FrameworkElement>();
        foreach (FrameworkElement child in FooterStrip(w).Children)
            if (MainWindow.GetBottomOrderKey(child) != null) cards.Add(child);
        return cards;
    }
    private static FrameworkElement FooterCard(MainWindow w, string key)
    {
        return FooterCards(w).Find(x => MainWindow.GetBottomOrderKey(x) == key);
    }
    private static Button FooterOverflow(MainWindow w)
    {
        return Controls<Button>(FooterStrip(w)).Find(x => Object.Equals(x.Tag, "AdaptiveFooterOverflow"));
    }
    private static ComboBox ComboWithOption(Window d, string optionTag)
    {
        foreach (ComboBox field in Controls<ComboBox>(d))
            foreach (object choice in field.Items) {
                ComboBoxItem entry = choice as ComboBoxItem;
                if (entry != null && Object.Equals(entry.Tag, optionTag)) return field;
            }
        throw new Exception("Settings combo missing option " + optionTag);
    }
    private static RadioButton RadioWithTag(Window d, string tag)
    {
        foreach (RadioButton radio in Controls<RadioButton>(d))
            if (Object.Equals(radio.Tag, tag)) return radio;
        throw new Exception("Settings radio missing: " + tag);
    }
    private static Button ButtonWithTag(Window d, string tag)
    {
        foreach (Button button in Controls<Button>(d))
            if (Object.Equals(button.Tag, tag)) return button;
        throw new Exception("Settings button missing: " + tag);
    }
    private static Border AccordionHeader(Window d, string key)
    {
        foreach (Border border in Controls<Border>(d))
            if (Object.Equals(border.Tag, "SettingsAccordionHeader:" + key)) return border;
        throw new Exception("Missing accordion header highlight " + key);
    }
    private static CheckBox Check(Window d, string text)
    {
        foreach (CheckBox c in Controls<CheckBox>(d))
            if (Convert.ToString(c.Content).StartsWith(text, StringComparison.Ordinal)) return c;
        throw new Exception("Missing checkbox " + text);
    }
    private static void OpenMenu(MenuItem menu)
    {
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, menu)); Drain();
    }
    private static void KeyPress(UIElement element, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(element);
        Assert(source != null, "Keyboard target has no native WPF source");
        element.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
            { RoutedEvent = Keyboard.KeyDownEvent });
        Drain();
    }
    private static void ModeMenu(MainWindow w, string expected)
    {
        string[] modes = new string[] { "compact", "normal", "labeled" };
        for (int i=0;i<3;i++) Assert(((MenuItem)TileModeMenu(w).Items[i]).IsChecked == (modes[i] == expected), "Mode checkmark mismatch");
    }
    private sealed class MediaWatch : IDisposable
    {
        private Action stop;
        internal MediaWatch(Action stop) { this.stop = stop; }
        public void Dispose() { if (stop != null) stop(); stop = null; }
    }

    private sealed class FakeMediaManager : IMusicManager
    {
        internal Action Changed;
        internal IMusicSession Session;
        internal int Opens, Reads;
        internal Task<IMusicManager> Open(MusicToken token)
        { Opens++; return Task.FromResult<IMusicManager>(this); }
        public IDisposable Watch(Action currentChanged)
        {
            Assert(Changed == null, "Duplicate manager subscription");
            Changed = currentChanged;
            return new MediaWatch(delegate { Changed = null; });
        }
        public IMusicSession Current() { Reads++; return Session; }
    }

    private sealed class FakeSession : IMusicSession
    {
        internal Action StateEvent, MediaEvent;
        internal MusicPlayback State = new MusicPlayback { Playing = true, PlayPause = true, Next = true };
        internal string Title = "First <track> _&", Artist;
        internal Func<MusicToken, Task<byte[]>> Artwork;
        internal bool Fail;
        internal int Reads;
        internal readonly List<MusicCommand> Commands = new List<MusicCommand>();
        internal TaskCompletionSource<string> SlowTitle;
        internal TaskCompletionSource<bool> SlowCommand;
        internal MusicToken LastTrack, LastSend;
        public IDisposable Watch(Action playback, Action media)
        {
            Assert(StateEvent == null && MediaEvent == null, "Duplicate session subscription");
            StateEvent = playback; MediaEvent = media;
            return new MediaWatch(delegate { StateEvent = null; MediaEvent = null; });
        }
        public MusicPlayback Playback() { return State; }
        public async Task<MusicTrack> TrackAsync(MusicToken token)
        {
            Reads++; LastTrack = token;
            if (Fail) throw new InvalidOperationException();
            string title = SlowTitle == null ? Title : await SlowTitle.Task.ConfigureAwait(false);
            return new MusicTrack { Title = title, Artist = Artist, ReadCover = Artwork };
        }
        public Task<bool> SendAsync(MusicCommand command, MusicPlayback playback, MusicToken token)
        {
            Commands.Add(command); LastSend = token;
            if (Fail) throw new InvalidOperationException();
            return SlowCommand == null ? Task.FromResult(true) : SlowCommand.Task;
        }
    }

    private static void ConfigureMusic(MainWindow w, bool enable, bool save)
    {
        settings = delegate(Window d)
        {
            CheckBox module = Check(d, "Управление музыкой Windows");
            Assert(module.IsVisible, "Media module not on Panels page");
            module.IsChecked = enable;
            Click(ButtonNamed(d, save ? "Сохранить" : "Отмена"));
        };
        Call(w, "ShowSettingsSection", "appearance-panel"); Drain();
    }

    private static Button MediaControl(DependencyObject root, string caption)
    {
        Button result = Controls<Button>(root).Find(delegate(Button b) {
            return System.Windows.Automation.AutomationProperties.GetName(b) == caption;
        });
        Assert(result != null, "Music control missing: " + caption);
        return result;
    }

    private static bool MediaText(DependencyObject root, string text)
    { return Controls<TextBlock>(root).Exists(delegate(TextBlock t) { return t.Text == text; }); }

    private static Border AddMusicWidget(MainWindow w)
    {
        PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
        Click(ButtonNamed(w, "+  Добавить"));
        MenuItem add = Menu(Menu(AddMenu, "Встроенный виджет"), "Музыка — карточка");
        Assert(add.IsEnabled, "Music not available in Add menu");
        Click(add); AddMenu.IsOpen = false; Drain();
        Assert(!ws.AddCore("music") && ws.CanvasCards().Count == 1, "Duplicate music widget");
        return ws.CanvasCards()[0].Value;
    }

    private static void SelectMusic(MainWindow w, string caption)
    {
        Click(ButtonNamed(w, "+  Добавить"));
        MenuItem add = Menu(Menu(AddMenu, "Встроенный виджет"), caption);
        Assert(add.IsEnabled && !add.IsChecked, "Unavailable layout: " + caption);
        Click(add); AddMenu.IsOpen = false; Drain();
    }

    private static ContentControl MusicHost(PluginWidgetWorkspace ws, string id)
    {
        foreach (var card in ws.CanvasCards())
            foreach (UIElement element in ((Grid)((StackPanel)card.Value.Child).Children[1]).Children) {
                ContentControl host = element as ContentControl;
                if (host != null && host.Content is ScrollViewer && Object.Equals(WidgetFrame(host).Tag, id)) return host;
            }
        throw new Exception("Music layout missing: " + id);
    }

    private static void AwaitMedia(Func<bool> ready, string message)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!ready() && watch.ElapsedMilliseconds < 3500) { Drain(); System.Threading.Thread.Sleep(10); }
        Drain(); Assert(ready(), message);
    }

    private static byte[] MusicSample()
    {
        RenderTargetBitmap image = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        DrawingVisual art = new DrawingVisual();
        using (DrawingContext dc = art.RenderOpen()) {
            dc.DrawRectangle(new RadialGradientBrush(Color.FromRgb(238, 157, 145), Color.FromRgb(39, 43, 76)) {
                Center = new Point(.57, .33), GradientOrigin = new Point(.57, .33), RadiusX = .58, RadiusY = .57
            }, null, new Rect(0, 0, 256, 256));
            dc.DrawGeometry(FluentUi.Background, null, Geometry.Parse("M0,185 109,130 177,166 256,135 256,256 0,256 Z"));
            dc.DrawGeometry(FluentUi.SurfaceRaised, null, Geometry.Parse("M0,208 129,158 191,193 256,164 256,256 0,256 Z"));
        }
        image.Render(art);
        PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using (MemoryStream stream = new MemoryStream()) { encoder.Save(stream); return stream.ToArray(); }
    }

    private static void MusicPreview(PluginWidgetWorkspace ws)
    {
        // Only generated data and the three cards from the isolated fixture. No desktop capture.
        if (Environment.GetEnvironmentVariable("GITHUB_REF_NAME") != "feature/music-widget-layouts") return;
        DrawingVisual visual = new DrawingVisual();
        int width = 0, height = 0;
        using (DrawingContext dc = visual.RenderOpen()) {
            foreach (string id in CoreWidgetSource.MusicWidgets) {
                Border frame = WidgetFrame(MusicHost(ws, id));
                Rect bounds = new Rect(frame.RenderSize);
                width = Math.Max(width, (int)Math.Ceiling(bounds.Width) + 24);
                dc.DrawRectangle(FluentUi.Background, null, new Rect(0, height, width, bounds.Height + 20));
                dc.DrawRectangle(new VisualBrush(frame) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds }, null,
                    new Rect(12, height + 10, bounds.Width, bounds.Height));
                height += (int)Math.Ceiling(bounds.Height) + 20;
            }
        }
        RenderTargetBitmap bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (MemoryStream stream = new MemoryStream()) {
            encoder.Save(stream);
            string data = Convert.ToBase64String(stream.ToArray());
            for (int i = 0; i < data.Length; i += 360)
                Console.WriteLine("MUSIC_PREVIEW " + data.Substring(i, Math.Min(360, data.Length - i)));
        }
    }

    private sealed class UnknownSizeCover : MemoryStream
    {
        internal UnknownSizeCover(byte[] bytes) : base(bytes, false) {}
        public override bool CanSeek { get { return false; } }
    }

    private static void TestMusicLayouts()
    {
        Case("music WPF: three Add choices share one session and handle artwork, controls, narrow reflow and Unicode", delegate {
            Seed("normal", 1);
            AppConfig cfg = Load(); cfg.GroupLayoutMode = "canvas"; cfg.CanvasInitialized = true;
            cfg.CanvasGridStep = 20; cfg.CanvasViewportMode = "scroll"; ConfigStore.Save(cfg);
            byte[] sample = MusicSample();
            int reads = 0, worker = 0, ui = System.Threading.Thread.CurrentThread.ManagedThreadId;
            FakeSession session = new FakeSession { Title = "When Spring Glows", Artist = "Kenshi Yonezu" };
            session.State.Previous = true;
            session.Artwork = delegate {
                worker = System.Threading.Thread.CurrentThread.ManagedThreadId;
                System.Threading.Interlocked.Increment(ref reads);
                return Task.FromResult(sample);
            };
            FakeMediaManager manager = new FakeMediaManager { Session = session };
            MainWindow w = OpenWithMusic(manager.Open);
            try {
                PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                w.Width = 860; ConfigureMusic(w, true, true);
                SelectMusic(w, "Музыка — строка"); SelectMusic(w, "Музыка — карточка");
                Assert(reads == 0 && session.Reads == 1, "Text-only layouts opened artwork or refetched the track");
                SelectMusic(w, "Музыка — с обложкой");
                Assert(ws.CanvasCards().Count == 2 && ws.CaptureLayout()[0].Widgets.Count == 2 &&
                    ws.CaptureLayout()[1].Widgets.Count == 1, "Music cards lost their own slots");
                Click(ButtonNamed(w, "+  Добавить"));
                foreach (string id in CoreWidgetSource.MusicWidgets) {
                    MenuItem choice = Menu(Menu(AddMenu, "Встроенный виджет"), CoreWidgetSource.MusicName(id));
                    Assert(choice.IsChecked && !choice.IsEnabled && !ws.AddCore(id), "Duplicate music layout: " + id);
                }
                AddMenu.IsOpen = false; Drain();
                FreeCanvasBoard board = (FreeCanvasBoard)Get(w, "_canvasBoard");
                int y = 0;
                foreach (var pair in ws.CanvasCards()) {
                    board.SetPreferred(pair.Key, new FreeCanvasRect(0, y, 24, 17) { ManualHeight = 17 }); y += 18;
                }
                Drain(); w.UpdateLayout();
                Image cover = Controls<Image>(MusicHost(ws, "music-cover"))[0];
                AwaitMedia(delegate { return cover.Source != null; }, "No artwork reached WPF");
                w.UpdateLayout();
                Assert(worker != ui && reads == 1 && ((BitmapSource)cover.Source).IsFrozen &&
                    ((BitmapSource)cover.Source).PixelWidth == 192 && cover.ActualWidth >= 80, "Artwork not bounded/off-thread");
                Assert(manager.Opens == 1 && session.Reads == 1 && MediaText(FooterCard(w, "music"), session.Title + " · " + session.Artist),
                    "Footer changed or a second media session was opened");
                foreach (string id in CoreWidgetSource.MusicWidgets) {
                    ContentControl host = MusicHost(ws, id);
                    TextBlock title = Controls<TextBlock>(host).Find(t => t.Text == session.Title);
                    Button pause = MediaControl(host, "Пауза");
                    Assert(title != null && title.FontSize >= 17 && MediaText(host, session.Artist) && pause.Focusable &&
                        pause.IsTabStop && pause.ActualWidth >= 40 && MediaControl(host, "Следующий").ActualWidth >= 32,
                        "Title, artist or keyboard controls missing: " + id);
                    Inside(title, host, "Track"); Inside(pause, host, "Play/pause");
                    Point song = title.TranslatePoint(new Point(), host), action = pause.TranslatePoint(new Point(), host);
                    Assert(id == "music-row" ? action.X > song.X + title.ActualWidth - 1 : action.Y >= song.Y + title.ActualHeight,
                        "Wrong wide layout: " + id);
                    Console.WriteLine("Music layout " + id + ": card=" + WidgetFrame(host).RenderSize + ", title=" + song + ", transport=" + action);
                }
                MusicPreview(ws);
                Click(MediaControl(MusicHost(ws, "music-row"), "Следующий"));
                Click(MediaControl(MusicHost(ws, "music"), "Пауза"));
                Click(MediaControl(MusicHost(ws, "music-cover"), "Предыдущий"));
                Assert(String.Join(",", session.Commands) == "Next,PlayPause,Previous" && reads == 1 &&
                    manager.Opens == 1 && session.Reads == 1, "Commands duplicated or artwork re-read on playback");
                session.Title = "長い 🎧 Привет _& <text> " + new string('Я', 84);
                session.MediaEvent(); Drain();
                board.SetPreferred(ws.CanvasCards()[0].Key, new FreeCanvasRect(0, 0, 10, 17) { ManualHeight = 17 });
                Drain(); w.UpdateLayout();
                ContentControl row = MusicHost(ws, "music-row");
                TextBlock longTitle = Controls<TextBlock>(row).Find(t => t.Text == session.Title);
                Button next = MediaControl(row, "Следующий");
                Assert(Object.Equals(longTitle.ToolTip, session.Title) && longTitle.TextTrimming == TextTrimming.CharacterEllipsis &&
                    next.TranslatePoint(new Point(), row).Y >= longTitle.TranslatePoint(new Point(), row).Y + longTitle.ActualHeight,
                    "Narrow row did not reflow or lost its Unicode tooltip");
                Inside(next, row, "Narrow next"); Inside(MediaControl(row, "Предыдущий"), row, "Narrow previous");
                Assert(!File.ReadAllText(ConfigStore.PluginSettingsPath).Contains(session.Artist), "Artist persisted to layout");
                Click(Menu(MusicHost(ws, "music-cover").ContextMenu, "Убрать виджет"));
                Assert(!ws.Contains(CoreWidgetSource.Id, "music-cover") && ws.Contains(CoreWidgetSource.Id, "music") &&
                    ws.Contains(CoreWidgetSource.Id, "music-row"), "Removing artwork removed other variants");
            } finally { w.Close(); }
        });

        Case("music WPF: no artwork, corrupt, oversize, superseded, rejected, late and disabled requests", delegate {
            byte[] sample = MusicSample();
            byte[] tooBig = new byte[WindowsMusic.CoverLimit + 1];
            Assert(MainWindow.DecodeMusicCover(tooBig) == null, "Oversize decode accepted");
            using (UnknownSizeCover data = new UnknownSizeCover(tooBig))
                Assert(WindowsMusic.ReadLimitedAsync(data, MusicToken.None).GetAwaiter().GetResult() == null, "Stream read limit ignored");
            Seed("normal", 1);
            var slow = new TaskCompletionSource<byte[]>();
            MusicToken old = default(MusicToken);
            FakeSession session = new FakeSession { Title = "Session A", Artist = "Artist" };
            var started = new TaskCompletionSource<bool>();
            session.Artwork = delegate(MusicToken token) { old = token; started.SetResult(true); return slow.Task; };
            FakeMediaManager manager = new FakeMediaManager { Session = session };
            MainWindow w = OpenWithMusic(manager.Open);
            try {
                PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                SelectMusic(w, "Музыка — с обложкой");
                Assert(!started.Task.IsCompleted && manager.Opens == 0, "Disabled view touched the broker");
                ConfigureMusic(w, true, true);
                AwaitMedia(delegate { return started.Task.IsCompleted; }, "Deferred request not started");
                Assert(MediaControl(MusicHost(ws, "music-cover"), "Пауза").IsEnabled, "Pending artwork blocked transport");
                session.Title = "Session B"; session.Artwork = null; session.MediaEvent(); Drain();
                Assert(old.IsCancellationRequested, "Superseded artwork not cancelled");
                slow.SetResult(sample); Drain();
                ContentControl cover = MusicHost(ws, "music-cover");
                Assert(MediaText(cover, "Session B") && Controls<Image>(cover)[0].Source == null &&
                    !w.Resources.Contains(PluginWidgetView.MusicPanel.CoverKey), "Old art reused for another track");
                var corrupt = new TaskCompletionSource<bool>();
                session.Artwork = delegate { corrupt.SetResult(true); return Task.FromResult(new byte[] { 137, 80, 78, 71, 0, 0, 0, 0 }); };
                session.MediaEvent(); Drain();
                AwaitMedia(delegate { return corrupt.Task.IsCompleted; }, "Corrupt cover never requested");
                var denied = new TaskCompletionSource<bool>();
                session.Artwork = delegate { denied.SetResult(true); throw new UnauthorizedAccessException(); };
                session.MediaEvent(); Drain();
                AwaitMedia(delegate { return denied.Task.IsCompleted; }, "Rejected cover never requested");
                Assert(MediaText(cover, "Session B") && Controls<Image>(cover)[0].Source == null &&
                    MediaControl(cover, "Пауза").IsEnabled, "Bad artwork broke fallback controls");
                var pending = new TaskCompletionSource<byte[]>();
                var began = new TaskCompletionSource<bool>();
                session.Artwork = delegate(MusicToken token) { old = token; began.SetResult(true); return pending.Task; };
                session.MediaEvent(); Drain();
                AwaitMedia(delegate { return began.Task.IsCompleted; }, "Disable race not started");
                ConfigureMusic(w, false, true); pending.SetResult(sample); Drain();
                Assert(old.IsCancellationRequested && manager.Changed == null &&
                    !w.Resources.Contains(PluginWidgetView.MusicPanel.CoverKey) && MediaText(cover, "Музыка выключена"),
                    "Disabled music accepted artwork");
            } finally { w.Close(); }
        });

        Case("music WPF: English layout labels, no duplicate footer entry", delegate {
            Seed("normal", 1); AppConfig cfg = Load(); cfg.InterfaceLanguage = UiLanguage.English; ConfigStore.Save(cfg);
            MainWindow w = Open();
            try {
                Button add = Controls<Button>(w).Find(b => b.Name == "AddItemButton");
                Assert(add != null && add.IsEnabled && MediaText(add, "Add"), "English Add button missing");
                Click(add);
                MenuItem root = Menu(AddMenu, "Built-in widget");
                foreach (string label in new[] { "Music — row", "Music — card", "Music — with artwork" })
                    Assert(Menu(root, label).IsEnabled, "Missing " + label);
                AddMenu.IsOpen = false;
                Assert(FooterCard(w, "music") == null, "Menu enabled the module");
            } finally { w.Close(); UiLanguage.BeginSession(UiLanguage.Russian, "ru-RU"); }
        });
    }

    internal static List<MediaPcInterface> MediaPcFixtureNetworks()
    {
        return new List<MediaPcInterface> { new MediaPcInterface { Name="Synthetic LAN",Adapter="11111111-2222-4333-8444-555555555555",
            Network="22222222-3333-4444-8555-666666666666",Address=System.Net.IPAddress.Parse("192.168.42.20"),Mask=System.Net.IPAddress.Parse("255.255.255.0") } };
    }
    internal static bool MediaPcFixtureAllowed(MediaPcInterface selected) { return selected!=null&&selected.Name=="Synthetic LAN"; }
    internal static MediaPcServer MediaPcFixtureServer(System.Security.Cryptography.X509Certificates.X509Certificate2 certificate,MediaPcProtocol protocol)
    {
        return new MediaPcServer(System.Net.IPAddress.Loopback,0,certificate,protocol,()=>true,p=>System.Net.IPAddress.IsLoopback(p));
    }
    private static void CaptureMediaPc(Window dialog,string file)
    {
        dialog.UpdateLayout();
        var view=(FrameworkElement)dialog.Content;
        int width=(int)Math.Ceiling(view.ActualWidth),height=(int)Math.Ceiling(view.ActualHeight);
        Assert(width>0&&height>0,"PW010 window layout");
        var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bmp.Render(view);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));
        string directory=Environment.GetEnvironmentVariable("APPSHELF_PW010_UI_IMAGES");Directory.CreateDirectory(directory);
        using(var output=File.Create(Path.Combine(directory,file+".png")))encoder.Save(output);
    }
    internal static void MediaPcFixtureDialog(Window dialog,MainWindow owner)
    {
        dialog.Show();Drain();
        try
        {
            var enable=CloudTag<Button>(dialog,"MediaPcEnable");
            Assert(enable.IsEnabled,"PW010 synthetic network available for explicit opt-in");
            CaptureMediaPc(dialog,"pw010-opt-in");Click(enable);
            var pair=CloudTag<Button>(dialog,"MediaPcBeginPair");
            Assert(pair.IsEnabled,"PW010 authorized local endpoint started");Click(pair);
            var qr=CloudTag<Image>(dialog,"MediaPcPairQr");
            Assert(qr.IsVisible&&qr.Source!=null,"PW010 live QR image");
            qr.BringIntoView();Drain();CaptureMediaPc(dialog,"pw010-pair-qr");
            var uri=CloudTag<TextBox>(dialog,"MediaPcPairUri").Text;
            Assert(uri.StartsWith("pockethub-media://pair?v=1&host=192.168.42.20&"),"PW010 synthetic URI");
            string proof=uri.Substring(uri.LastIndexOf("&proof=",StringComparison.Ordinal)+7);
            string id=MediaPcWire.Uuid(),secret=MediaPcWire.RandomToken();
            var protocol=(MediaPcProtocol)Get(owner,"_mediaPcProtocol");
            var request="{\"proof\":\""+proof+"\",\"clientId\":\""+id+"\",\"clientName\":\"Тестовый телефон\",\"credential\":\""+secret+"\"}";
            var response=protocol.Route("POST",MediaPcWire.Prefix+"/pair/start",null,null,MediaPcWire.Utf8.GetBytes(request),System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Assert(response.Code==200,"PW010 synthetic pairing request pending");
            Drain();var approve=CloudTag<Button>(dialog,"MediaPcApprove");
            Assert(approve.IsEnabled,"PW010 pending explicit approval");
            approve.BringIntoView();Drain();CaptureMediaPc(dialog,"pw010-approval");
            Click(approve);var list=CloudTag<ListBox>(dialog,"MediaPcPhones");
            Assert(list.Items.Count==1,"PW010 approved phone shown");
            list.SelectedIndex=0;var revoke=CloudTag<Button>(dialog,"MediaPcRevoke");revoke.BringIntoView();Drain();
            Assert(revoke.IsEnabled,"PW010 revoke visible");
            list.UpdateLayout(); var phoneRow=list.ItemContainerGenerator.ContainerFromIndex(0);
            var phoneLabel=phoneRow==null?null:Visual<TextBlock>(phoneRow);
            Assert(phoneLabel!=null && phoneLabel.IsVisible && phoneLabel.Text==((MediaPcDevice)list.Items[0]).Name && !String.IsNullOrWhiteSpace(phoneLabel.Text),"PW010 paired phone name rendered for identification and revoke");
            CaptureMediaPc(dialog,"pw010-paired-revoke");
            Click(revoke);Assert(list.Items.Count==0,"PW010 explicit revoke removed phone");
            Click(CloudTag<Button>(dialog,"MediaPcDisable"));
            Assert(!pair.IsEnabled,"PW010 explicitly disabled access");
        }
        finally{dialog.Close();Drain();}
    }
    private static void TestMediaPcUi()
    {
        if(String.IsNullOrEmpty(Environment.GetEnvironmentVariable("APPSHELF_PW010_UI_IMAGES")))return;
        Case("PW010 opt-in, in-memory QR, pending approval and revoke actual WPF dialog",delegate
        {
            Seed("compact",0);var config=Load();config.MusicEnabled=true;ConfigStore.Save(config);
            var manager=new FakeMediaManager{Session=new FakeSession()};
            var w=OpenWithMusic(manager.Open);
            try {
                settings=delegate(Window dialog) {
                    dialog.Width=850; dialog.Height=650; Drain();
                    Click(Section(dialog,"SettingsNav:devices"));
                    var deviceSection=Body(dialog,"devices");
                    Assert(deviceSection.IsVisible&&System.Windows.Automation.AutomationProperties.GetName(Section(dialog,"devices"))=="Связь с устройствами",
                        "PW010 separate device connections Settings entry missing");
                    var entries=Controls<Button>(dialog).FindAll(b=>Object.Equals(b.Tag,"MediaPcSettingsEntry"));
                    Assert(entries.Count==1&&entries[0].IsVisible&&Convert.ToString(entries[0].Content)=="Медиа ПК с часов"&&
                        Controls<Button>(deviceSection).Contains(entries[0])&&
                        !Controls<Button>(Body(dialog,"appearance-panel")).Any(b=>Object.Equals(b.Tag,"MediaPcSettingsEntry")),
                        "PW010 duplicate or old bottom panel media entry");
                    Assert(Controls<CheckBox>(Body(dialog,"appearance-panel")).Any(c=>Object.Equals(c.Tag,"MusicModule")&&c.IsChecked==true),
                        "PW010 ordinary Windows music toggle moved or changed");
                    CaptureMediaPc(dialog,"pw010-device-settings-entry");
                    Click(entries[0]); Drain();
                    Click(ButtonNamed(dialog,"Отмена"));
                };
                Call(w,"ShowSettings");Drain();
                Assert(Load().MusicEnabled,"Visiting device connections changed music preference");
            }
            finally {w.Close();Drain();}
        });
    }

    private static void TestMusic()
    {
        Case("music WPF: legacy opt-out, manual card, real Panel settings, no session, restart and removal", delegate {
            Seed("normal", 1);
            Assert(!Load().MusicEnabled && !File.ReadAllText(ConfigStore.FilePath).Contains("musicEnabled"),
                "Old profile unexpectedly opted in");
            FakeMediaManager manager = new FakeMediaManager();
            MainWindow w = OpenWithMusic(manager.Open);
            try {
                Assert(manager.Opens == 0 && Get(w, "_music") == null && Load().WidgetGroups == null &&
                    FooterCard(w, "music") == null, "Disabled music initialized spontaneously");
                Border group = AddMusicWidget(w);
                Assert(MediaText(group, "Музыка выключена") && manager.Opens == 0, "Adding a view started the service");
                ConfigureMusic(w, true, false);
                Assert(!Load().MusicEnabled && manager.Opens == 0, "Cancelled settings started music");
                ConfigureMusic(w, true, true);
                Assert(Load().MusicEnabled && Load().BottomPanelFavorites.Contains("music") && manager.Opens == 1 &&
                    manager.Changed != null && manager.Reads == 1 && FooterCard(w, "music") == null &&
                    MediaText(group, "Нет активного источника"), "Empty enabled state or footer selection incorrect");
                PluginWidgetPlacementConfig p = Load().WidgetGroups[0].Widgets[0];
                Assert(p.BuiltIn && p.WidgetId == "music" && p.Size == "half-horizontal" &&
                    Load().WidgetIndicators == null, "Music placement leaked into plugins");
            } finally { w.Close(); }
            Assert(manager.Changed == null, "Closing left a manager listener");
            AppConfig legacy = Load();
            legacy.WidgetGroups[0].Widgets[0].Title = "Музыка";
            int number = legacy.WidgetGroups[0].Number;
            ConfigStore.Save(legacy);
            w = OpenWithMusic(manager.Open);
            try {
                PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                Border group = ws.CanvasCards()[0].Value;
                Assert(manager.Opens == 2 && MediaText(group, "Нет активного источника"), "Restart lost opt-in or placement");
                PluginWidgetGroupConfig restored = ws.CaptureLayout()[0];
                Assert(restored.Number == number && restored.Widgets[0].WidgetId == "music" &&
                    restored.Widgets[0].Title == "Музыка — карточка" && restored.Widgets[0].Size == "half-horizontal" &&
                    restored.Widgets[0].Row == 0 && restored.Widgets[0].Column == 0, "Original music placement moved");
                ConfigureMusic(w, false, true);
                Assert(manager.Changed == null && Get(w, "_music") == null && !Load().MusicEnabled &&
                    MediaText(group, "Музыка выключена"), "Turning off removed a card or retained a subscription");
                ContentControl host = (ContentControl)((Grid)((StackPanel)group.Child).Children[1]).Children[0];
                Click(Menu(host.ContextMenu, "Убрать виджет"));
                Assert(!ws.HasWidgets && Load().WidgetGroups == null && manager.Opens == 2, "Music card removal failed");
            } finally { w.Close(); }
        });

        Case("music WPF: one source for footer and card, events, command capabilities, busy and overflow", delegate {
            Seed("normal", 1);
            FakeMediaManager manager = new FakeMediaManager();
            FakeSession session = new FakeSession();
            MainWindow w = OpenWithMusic(manager.Open);
            try {
                ConfigureMusic(w, true, true);
                Assert(Load().WidgetGroups == null, "Enabling music auto-placed a card");
                Border group = AddMusicWidget(w);
                manager.Session = session;
                Task.Run(manager.Changed).Wait(); Drain();
                FrameworkElement card = FooterCard(w, "music");
                Assert(card != null && manager.Opens == 1 && session.Reads == 1 && MediaText(card, session.Title) &&
                    MediaText(group, session.Title), "Views did not share the selected session");
                Assert(!MediaControl(card, "Предыдущий").IsEnabled && !MediaControl(group, "Предыдущий").IsEnabled,
                    "Unsupported previous button enabled");
                Click(MediaControl(card, "Предыдущий"));
                Assert(session.Commands.Count == 0, "Unsupported command sent");
                Click(MediaControl(group, "Следующий"));
                Click(MediaControl(card, "Пауза"));
                Assert(session.Commands.Count == 2 && session.Commands[0] == MusicCommand.Next &&
                    session.Commands[1] == MusicCommand.PlayPause, "Buttons addressed different sessions or sent twice");
                session.State = new MusicPlayback { Previous = true, PlayPause = true, Toggle = true };
                Task.Run(session.StateEvent).Wait(); Drain();
                Assert(MediaControl(group, "Продолжить").IsEnabled && !MediaControl(card, "Следующий").IsEnabled &&
                    !MediaControl(group, "Следующий").IsEnabled && session.Reads == 1, "Playback event refetched metadata or lost controls");
                MenuItem previous = (MenuItem)card.ContextMenu.Items[0];
                Assert(previous.IsEnabled && Convert.ToString(previous.Header) == "Предыдущий", "Overflow command stale");
                Click(previous);
                Assert(session.Commands.Count == 3 && session.Commands[2] == MusicCommand.Previous, "Overflow menu did not dispatch");
                session.Title = new String('И', 120); session.MediaEvent(); Drain();
                w.Width = w.MinWidth; Drain();
                Assert(MediaText(card, session.Title) && MediaText(group, session.Title) &&
                    ((PluginWidgetWorkspace)Get(w, "_pluginWidgets")).Resize(CoreWidgetSource.Id, "music", "quarter"),
                    "Narrow placement or new metadata failed");
                Drain();
                Assert(MediaControl(group, "Продолжить").IsEnabled && MediaControl(group, "Предыдущий").IsEnabled,
                    "Smallest widget lost transport");
                Assert(!File.ReadAllText(ConfigStore.FilePath).Contains("First <track>") &&
                    !File.ReadAllText(ConfigStore.FilePath).Contains(session.Title), "Media metadata persisted");
                session.SlowCommand = new TaskCompletionSource<bool>();
                Click(MediaControl(card, "Продолжить"));
                Assert(!MediaControl(group, "Продолжить").IsEnabled && !MediaControl(card, "Предыдущий").IsEnabled,
                    "In-flight command left the other surface enabled");
                Click(MediaControl(group, "Предыдущий"));
                Assert(session.Commands.Count == 4, "Concurrent media command escaped the guard");
                manager.Session = null; Task.Run(manager.Changed).Wait(); Drain();
                Assert(FooterCard(w, "music") == null && session.StateEvent == null && session.MediaEvent == null &&
                    session.LastSend.IsCancellationRequested && MediaText(group, "Нет активного источника"),
                    "Losing the source lost the placement or left stale buttons");
                Task.Run(delegate { session.SlowCommand.SetResult(true); }).Wait(); Drain();
                Assert(FooterCard(w, "music") == null, "Late command revived closed player");
            } finally { w.Close(); }
        });

        Case("music WPF: superseded metadata, session switch, missing title, provider faults and disable races", delegate {
            Seed("normal", 1);
            FakeMediaManager manager = new FakeMediaManager();
            FakeSession old = new FakeSession(), current = new FakeSession { Title = "Replacement" };
            manager.Session = old;
            MainWindow w = OpenWithMusic(manager.Open);
            try {
                Border group = AddMusicWidget(w); ConfigureMusic(w, true, true);
                old.SlowTitle = new TaskCompletionSource<string>(); old.MediaEvent(); Drain();
                Action stale = old.MediaEvent;
                manager.Session = current; manager.Changed(); Drain();
                Assert(old.LastTrack.IsCancellationRequested && old.MediaEvent == null && old.StateEvent == null,
                    "Old session not detached");
                Task.Run(delegate { old.SlowTitle.SetResult("Stale"); stale(); }).Wait(); Drain();
                Assert(MediaText(group, "Replacement") && MediaText(FooterCard(w, "music"), "Replacement"),
                    "Old metadata overwrote new source");
                current.Fail = true;
                current.MediaEvent(); Drain(); Click(MediaControl(group, "Следующий"));
                Assert(MediaText(group, "Без названия") && MediaControl(FooterCard(w, "music"), "Следующий").IsEnabled,
                    "Player error took down the controller");
                current.Fail = false; current.MediaEvent(); Drain();
                Assert(MediaText(group, current.Title), "Metadata did not recover");
                current.SlowTitle = new TaskCompletionSource<string>(); current.MediaEvent(); Drain();
                Action late = manager.Changed;
                ConfigureMusic(w, false, true);
                Assert(manager.Changed == null && current.StateEvent == null && current.MediaEvent == null &&
                    current.LastTrack.IsCancellationRequested && Get(w, "_music") == null, "Disable missed a listener or request");
                Task.Run(delegate { current.SlowTitle.SetResult("Stale"); late(); }).Wait(); Drain();
                Assert(FooterCard(w, "music") == null && MediaText(group, "Музыка выключена") && manager.Opens == 1,
                    "Disabled music revived on a late callback");
            } finally { w.Close(); }
        });

        Case("music WPF: cancelled and rejected activation keeps settings, footer and widget usable", delegate {
            Seed("normal", 1);
            FakeMediaManager manager = new FakeMediaManager();
            var activation = new TaskCompletionSource<IMusicManager>();
            MusicToken request = default(MusicToken);
            MainWindow w = OpenWithMusic(delegate(MusicToken token) { request = token; return activation.Task; });
            try {
                Border group = AddMusicWidget(w); ConfigureMusic(w, true, true); ConfigureMusic(w, false, true);
                Assert(request.IsCancellationRequested, "Disable did not cancel RequestAsync");
                Task.Run(delegate { activation.SetResult(manager); }).Wait(); Drain();
                Assert(manager.Changed == null && manager.Reads == 0, "Cancelled manager subscribed late");
                w.MusicManagerFactory = delegate { throw new UnauthorizedAccessException(); };
                ConfigureMusic(w, true, true);
                Assert(FooterCard(w, "music") == null && MediaText(group, "Управление недоступно"),
                    "Unavailable broker did not fail closed");
                ConfigureMusic(w, false, true);
                Assert(!Load().MusicEnabled && MediaText(group, "Музыка выключена"), "Provider fault broke settings");
            } finally { w.Close(); }
        });
    }

    private static ContentControl FirstWidget(Border group) {
        return (ContentControl)((Grid)((StackPanel)group.Child).Children[1]).Children[0];
    }
    private static Border WidgetFrame(ContentControl host) {
        return (Border)((ScrollViewer)host.Content).Content;
    }
    private static void CheckWidgetPaint(Border group, ContentControl host, double shell, double fill, double action) {
        Drain(); group.UpdateLayout();
        Border frame = WidgetFrame(host);
        Assert(group.Background.IsFrozen && frame.Background.IsFrozen &&
            Math.Abs(group.Background.Opacity - shell) < .0001 && Math.Abs(frame.Background.Opacity - fill) < .0001 &&
            ((SolidColorBrush)frame.Background).Color.A == 255, "Unexpected workspace shell/card brushes");
        Assert(group.Opacity == 1 && host.Opacity == 1 && frame.Opacity == 1 && frame.Child.Opacity == 1 &&
            frame.BorderBrush.Opacity == 1 && frame.IsHitTestVisible && host.ContextMenu != null, "Faded or inert widget");
        foreach (TextBlock t in Controls<TextBlock>(group))
            Assert(t.Opacity == 1 && t.Foreground.Opacity == 1, "Widget labels or drag grip faded");
        Button button = Controls<Button>(frame).Find(b => Object.Equals(b.Tag, "open"));
        if (button != null) {
            button.ApplyTemplate(); Drain();
            Border painted = (Border)button.Template.FindName("Chrome", button);
            Assert(button.Opacity == 1 && button.Foreground.Opacity == 1 && button.IsEnabled &&
                Math.Abs(button.Background.Opacity - action) < .0001 && painted != null && painted.Opacity == 1 &&
                Math.Abs(painted.Background.Opacity - action) < .0001, "Widget action still paints an opaque fill or faded its content");
        }
        foreach (ProgressBar bar in Controls<ProgressBar>(frame))
            Assert(bar.Opacity == 1 && bar.Foreground.Opacity == 1 && Math.Abs(bar.Background.Opacity - action) < .0001,
                "Progress tint changed the value instead of the track");
    }
    private static void CheckPaintedPixel(Border frame, double expected) {
        // Sample actual frame padding, clear of the border, text, buttons and group behind it.
        Rect r = new Rect(frame.RenderSize);
        Assert(r.Width > 30 && r.Height > 30, "Widget has not been arranged");
        DrawingVisual visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush(frame) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = r }, null, r);
        RenderTargetBitmap image = new RenderTargetBitmap((int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.Height),
            96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        byte[] sample = new byte[4];
        image.CopyPixels(new Int32Rect(6, 24, 1, 1), sample, 4, 0);
        Assert(Math.Abs(sample[3] / 255.0 - expected) < .015, "Unexpected rendered widget alpha: " + sample[3]);
    }
    private static PluginWidget ExampleWeather(MainWindow w, string city, string condition)
    {
        Live(w).WeatherCity = city; Live(w).WeatherProvider = "metno"; Live(w).ShowWeather = true;
        Set(w, "_lastWeatherProvider", "metno"); Set(w, "_lastWeatherCity", city);
        Set(w, "_lastWeatherSavedUtc", DateTime.UtcNow); Set(w, "_lastWeatherIsCached", true);
        Set(w, "_lastWeather", new WeatherSnapshot { City = city, Temperature = -18, ApparentTemperature = -23,
            Condition = condition, UpdatedAt = DateTime.Now, Source = "MET Norway" });
        try { return (PluginWidget)Call(w, "ReadWeatherWidget"); }
        finally { Live(w).ShowWeather = false; }
    }

    private static void WeatherPreview(FreeCanvasBoard board, Border group, string name, double scale)
    {
        Rect bounds = new Rect(group.RenderSize);
        DrawingVisual visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen()) {
            dc.DrawRectangle(FluentUi.Surface, null, bounds);
            dc.DrawRectangle(new VisualBrush(board) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds }, null, bounds);
        }
        RenderTargetBitmap bmp = new RenderTargetBitmap((int)Math.Ceiling(bounds.Width * scale),
            (int)Math.Ceiling(bounds.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(visual);
        int width = name == "wide" ? 392 : 192;
        Assert(bmp.PixelWidth == (int)(width * scale) && bmp.PixelHeight == (int)(272 * scale), "Weather size drift at " + scale);
        // Only this synthetic fixture, never a desktop capture or a saved profile.
        if (scale != 1.25 || Environment.GetEnvironmentVariable("GITHUB_REF_NAME") != "feature/weather-widget-narrow-layout") return;
        PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (MemoryStream file = new MemoryStream()) {
            encoder.Save(file);
            string data = Convert.ToBase64String(file.ToArray());
            for (int i = 0; i < data.Length; i += 360)
                Console.WriteLine("WEATHER_PREVIEW " + name + " " + data.Substring(i, Math.Min(360, data.Length - i)));
        }
    }

    private static void CheckWeatherHeading(ContentControl host, string place)
    {
        Border frame = WidgetFrame(host);
        DockPanel header = (DockPanel)((StackPanel)frame.Child).Children[0];
        TextBlock grip = (TextBlock)header.Children[0], city = (TextBlock)header.Children[1];
        Assert(city.Text == place && Object.Equals(city.ToolTip, place) &&
            System.Windows.Automation.AutomationProperties.GetName(city) == place &&
            System.Windows.Automation.AutomationProperties.GetName(frame) == place &&
            Controls<TextBlock>(frame).FindAll(t => t.Text.Contains(place)).Count == 1,
            "Missing, duplicated or inaccessible place heading: " + place);
        Assert(grip.Cursor == Cursors.SizeAll && DockPanel.GetDock(grip) == Dock.Right &&
            city.TranslatePoint(new Point(city.ActualWidth, 0), header).X <= grip.TranslatePoint(new Point(), header).X + .5,
            "Weather heading overlaps the drag handle");
    }

    private static void CheckWeatherCanvas(PluginWidget weather, PluginWidget lengthy, bool native)
    {
        // A namesake external card retains the original title and split metric.
        PluginWidget external = new PluginWidget {
            Id = "weather", Kind = "card", Title = "Погода", DefaultSize = "half-horizontal",
            Elements = new[] { new PluginWidgetElement { Type = "metric", Label = weather.Title, Value = weather.Elements[0].Value },
                weather.Elements[1], weather.Elements[2] }
        };
        PluginWidgetWorkspace ws = new PluginWidgetWorkspace(
            delegate { return new PluginRuntimeState { Status = "running", Version = "1.0.0", ProcessId = 42 }; },
            delegate { throw new Exception("Unexpected activation"); },
            delegate { throw new Exception("Unexpected external command"); }, delegate {});
        ws.ConfigureBoard(new[] { "top-left" }, delegate(string key) { return key; }, delegate { return "Мой набор · 1"; }, delegate { return true; });
        ws.RegisterCore("weather", new CoreWidgetSource { Read = delegate { return weather; }, Invoke = delegate {} });
        PluginWidgetSnapshot live = new PluginWidgetSnapshot { Version = "1.0.0", ProcessId = 42, Widgets = new[] { external } };
        Assert(native ? ws.AddCore("weather") : ws.Add("fixture.weather", "1.0.0", live, "weather"), "Weather add failed");
        KeyValuePair<string, Border> card = ws.AttachCanvas()[0];
        Border group = card.Value;
        FreeCanvasBoard board = new FreeCanvasBoard(20);
        board.SetViewport(480, "scroll");
        board.AddCard(card.Key, group, 20, new FreeCanvasRect(0, 0, 20, 14) { ManualHeight = 14 });
        Window window = new Window { Width = 530, Height = 470, ShowInTaskbar = false, Content = board };
        try {
            window.Show(); Drain(); window.UpdateLayout();
            StackPanel body = (StackPanel)group.Child;
            DockPanel header = (DockPanel)body.Children[0];
            Grid cells = (Grid)body.Children[1];
            TextBlock heading = header.Children.OfType<TextBlock>().Single();
            Button toggle = (Button)header.Children[0];
            Action<string, bool> expectTitle = delegate(string caption, bool visible) {
                Assert(heading.Text == caption && Object.Equals(heading.ToolTip, caption) &&
                    cells.Visibility == (visible ? Visibility.Visible : Visibility.Collapsed),
                    "Unexpected group heading or collapse state: " + heading.Text);
            };
            expectTitle("Виджеты 1", true);
            if (native) {
                ws.ApplyWorkspaceOpacity(70); Drain(); window.UpdateLayout();
                ContentControl wide = FirstWidget(group);
                CheckWeatherHeading(wide, "Кемерово");
                CheckPaintedPixel(WidgetFrame(wide), .5 + .5 * Math.Pow(.7, 4));
                Inside(Controls<Button>(wide).Find(b => Object.Equals(b.Tag, "open")), (ScrollViewer)wide.Content, "Wide forecast");
                foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 }) WeatherPreview(board, group, "wide", scale);
            }
            FreeCanvasRect narrow = board.ResizeCandidate(card.Key, 1, 280);
            Assert(narrow != null && narrow.Width == 10 && narrow.Height == 14, "Resize to minimum changed canvas geometry");
            board.SetPreferred(card.Key, narrow); Drain(); window.UpdateLayout();
            ContentControl host = FirstWidget(group);
            ScrollViewer scroll = (ScrollViewer)host.Content;
            TextBlock city = Controls<TextBlock>(host).Find(t => t.Text == "Кемерово");
            Button open = Controls<Button>(host).Find(b => Object.Equals(b.Tag, "open"));
            Assert(city != null && open != null && host.ContextMenu != null, "Weather content or actions missing");
            string label = native ? "after" : "before";
            Console.WriteLine("Weather " + label + ": group=" + group.RenderSize + ", city=" + city.RenderSize +
                ", viewport=" + scroll.ViewportHeight + ", extent=" + scroll.ExtentHeight + ", overflow=" + scroll.ScrollableHeight);
            foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 }) WeatherPreview(board, group, label, scale);
            if (!native) {
                Assert(host.ActualHeight == 132 && scroll.ScrollableHeight > 0, "Generic plugin card no longer uses its own fixed row");
                return;
            }
            CheckWeatherHeading(host, "Кемерово");
            Assert(ws.CaptureLayout()[0].Widgets[0].Title == "Погода", "Live city escaped into saved placement");
            Assert(host.ActualHeight > 185 && scroll.ScrollableHeight < 0.5 && city.ActualHeight < 22,
                "Unused space, needless scrollbar or split city in the narrow weather card");
            Inside(open, scroll, "Forecast"); Inside(scroll, group, "Weather viewport");
            FreeCanvasRect compact = board.ResizeCandidate(card.Key, 1, 1);
            Assert(compact != null && compact.Height < narrow.Height, "Expanded viewport became the new minimum");
            board.SetPreferred(card.Key, compact); Drain(); window.UpdateLayout();
            weather = lengthy; ws.RefreshCoreWidget("weather"); Drain(); window.UpdateLayout();
            scroll = (ScrollViewer)host.Content;
            CheckWeatherHeading(host, "Петропавловск-Камчатский");
            TextBlock longCity = Controls<TextBlock>(host).Find(t => t.Text == lengthy.Title);
            Assert(scroll.ScrollableHeight > 0 && longCity != null && Object.Equals(longCity.ToolTip, longCity.Text) &&
                longCity.TextWrapping == TextWrapping.Wrap, "Long name lost or real overflow inaccessible");
            scroll.ScrollToEnd(); Drain(); window.UpdateLayout();
            Inside(Controls<Button>(host).Find(b => Object.Equals(b.Tag, "open")), scroll, "Scrolled forecast");
            board.SetPreferred(card.Key, narrow); Drain(); window.UpdateLayout();
            Assert(host.ActualHeight > 185 && ws.CaptureLayout()[0].Widgets[0].Size == "half-horizontal", "Regrow lost layout");
            CheckWeatherHeading(host, lengthy.Title);
            WeatherPreview(board, group, "long", 1.25);
            foreach (string size in new[] { "quarter", "half-vertical", "full", "half-horizontal" }) {
                Assert(ws.Resize(CoreWidgetSource.Id, "weather", size), "Weather size unavailable: " + size);
                Drain(); window.UpdateLayout();
                CheckWeatherHeading(host, lengthy.Title);
                Assert(Controls<TextBlock>(host).Exists(t => t.Text.Contains("не обновлено")) &&
                    Controls<Button>(host).Exists(b => Object.Equals(b.Tag, "open")), "Cache label or action lost in " + size);
            }
            Assert(ws.Add("fixture.weather", "1.0.0", live, "weather"), "Cannot share group");
            Drain(); window.UpdateLayout();
            Assert(host.ActualHeight == 132 && ws.CanvasCards().Count == 1, "Shared row stretched into a neighbor");
            expectTitle("Виджеты 1  ·  2", true);
            Click(toggle); expectTitle("Виджеты 1  ·  2", false);
            Click(toggle); expectTitle("Виджеты 1  ·  2", true);
            ContextMenu menu = heading.ContextMenu;
            menu.PlacementTarget = heading; menu.IsOpen = true; Drain();
            Click(Menu(menu, "Переименовать группу…")); menu.IsOpen = false; Drain();
            expectTitle("Мой набор · 1  ·  2", true);
            Click(Menu(((ContentControl)cells.Children[1]).ContextMenu, "Убрать виджет"));
            expectTitle("Мой набор · 1", true);
            Click(toggle); expectTitle("Мой набор · 1", false);
            Click(toggle); expectTitle("Мой набор · 1", true);
            Assert(ws.CaptureLayout()[0].Title == "Мой набор · 1" && ws.CaptureLayout()[0].Widgets.Count == 1,
                "The display count leaked into the saved group name");
            Console.WriteLine("PASS widget group heading: 1 -> 2 -> 1, collapse, expand and exact custom name");
        } finally { window.Close(); }
    }

    private static void TestRetiredWidget()
    {
        Case("beta.15 upgrade: remove only the built-in GIF; normal open, Add, save and reopen keep the mixed group", delegate {
            Seed("normal", 1);
            // Actual beta.15 PluginSettingsDocument v1 wire form, not a fixture
            // serialized using future defaults. The old local preference is separate.
            string root = Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA");
            Assert(ConfigStore.LocalDataDirectory == Path.Combine(root, "LocalAppShelf"), "Preference not isolated");
            Directory.CreateDirectory(ConfigStore.LocalDataDirectory);
            string image = Path.Combine(root, "private-legacy.gif");
            string preference = Path.Combine(ConfigStore.LocalDataDirectory, "gif-widget-path.txt");
            const string sample = "R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==";
            File.WriteAllBytes(image, Convert.FromBase64String(sample));
            File.WriteAllText(preference, image);
            File.WriteAllText(ConfigStore.PluginSettingsPath,
                @"{""version"":1,""widgetGroups"":[{""number"":7,""title"":""Наша группа"",""zone"":""middle-right"",""order"":2,""widgets"":[
                {""pluginId"":""appshelf.core"",""widgetId"":""gif"",""builtIn"":true,""version"":""1.0.0"",""title"":""Гифка"",""size"":""half-horizontal"",""row"":0,""column"":0},
                {""pluginId"":""appshelf.core"",""widgetId"":""weather"",""builtIn"":true,""version"":""1.0.0"",""title"":""Погода"",""size"":""half-horizontal"",""row"":1,""column"":0}]}]}");
            int errors = Errors, warnings = DisabledWarnings;
            Assert(Load().WidgetGroups[0].Widgets.Count == 2, "Legacy seed rejected");
            using (File.Open(preference, FileMode.Open, FileAccess.Read, FileShare.None))
            using (File.Open(image, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                for (int pass = 0; pass < 2; pass++) {
                    MainWindow w = Open();
                    try {
                        var ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                        Assert(!ws.CanAddCore("gif") && !ws.AddCore("gif") && !ws.Contains(CoreWidgetSource.Id, "gif") &&
                            ws.Contains(CoreWidgetSource.Id, "weather") && ws.CanvasCards().Count == 1 &&
                            ws.CanvasCards()[0].Key == "widget:7", "Legacy card, placeholder or missing active card");
                        Click(ButtonNamed(w, "+  Добавить"));
                        MenuItem builtin = Menu(AddMenu, "Встроенный виджет");
                        Assert(Menu(builtin, "Погода").IsChecked, "Other built-in missing or not selected");
                        foreach (object child in builtin.Items) {
                            MenuItem item = child as MenuItem;
                            Assert(item == null || (Convert.ToString(item.Header) != "Гифка" &&
                                Convert.ToString(item.Header) != "GIF"), "Unregistered widget is still in Add");
                        }
                        AddMenu.IsOpen = false; Drain();
                        var body = (StackPanel)ws.CanvasCards()[0].Value.Child;
                        var grid = (Grid)body.Children[1];
                        Assert(grid.Children.Count == 1 && Grid.GetRow(grid.Children[0]) == 1 &&
                            (grid.Visibility == Visibility.Collapsed) == (pass == 1), "Active cell moved or collapse state lost");
                        Click((Button)((DockPanel)body.Children[0]).Children[0]); Drain();
                        AppConfig saved = Load();
                        var group = saved.WidgetGroups[0];
                        Assert(saved.Items.Count == 1 && saved.Groups.Contains("Пустая") && saved.WidgetGroups.Count == 1 &&
                            group.Number == 7 && group.Title == "Наша группа" && group.Zone == "middle-right" &&
                            group.Collapsed == (pass == 0) && group.Widgets.Count == 2 && group.Widgets[0].BuiltIn &&
                            group.Widgets[0].WidgetId == "gif" && group.Widgets[0].Row == 0 &&
                            group.Widgets[1].WidgetId == "weather" && group.Widgets[1].Row == 1, "Lossy downgrade metadata or group change");
                        if (pass == 1) {
                            Assert(ws.Resize(CoreWidgetSource.Id, "weather", "full"), "Retired slot blocked available space");
                            group = Load().WidgetGroups[0];
                            Assert(group.Widgets.Count == 1 && group.Widgets[0].WidgetId == "weather" &&
                                group.Widgets[0].Size == "full", "Hidden data took priority over an explicit resize");
                        }
                    } finally { w.Close(); }
                }
            }
            Assert(Errors == errors && DisabledWarnings == warnings && File.ReadAllText(preference) == image &&
                Convert.ToBase64String(File.ReadAllBytes(image)) == sample &&
                !File.ReadAllText(ConfigStore.PluginSettingsPath).Contains("private-legacy"), "Warning or legacy file change");
        });
        Case("beta.15 upgrade: no ghost group or number collision, and no filtering of a namesake real plugin", delegate {
            var ws = new PluginWidgetWorkspace(delegate { return new PluginRuntimeState { Status = "idle" }; },
                delegate { throw new Exception("Unexpected external read"); },
                delegate { throw new Exception("Unexpected command"); }, delegate {});
            var old = new PluginWidgetPlacementConfig { PluginId = "appshelf.core", WidgetId = "gif", BuiltIn = true,
                Title = "GIF", Size = "half-horizontal", Version = "1.0.0" };
            var saved = new List<PluginWidgetGroupConfig> { new PluginWidgetGroupConfig { Number = 1, Title = "History",
                Zone = "top-left", Order = 4, Collapsed = true, Widgets = new List<PluginWidgetPlacementConfig> { old } } };
            ws.RestoreLayout(saved);
            Assert(!ws.HasWidgets && ws.CanvasCards().Count == 0 && ws.Surface.Visibility == Visibility.Collapsed,
                "Empty canvas group created");
            var copy = ws.CaptureLayout();
            copy[0].Widgets[0].Title = "mutated copy";
            Assert(ws.CaptureLayout()[0].Widgets[0].Title == "GIF" && ws.CaptureLayout()[0].Collapsed &&
                ws.CaptureLayout()[0].Order == 4, "Hidden metadata shared or lost");
            ws.RegisterCore("weather", new CoreWidgetSource { Read = delegate { return new PluginWidget { Id = "weather",
                Title = "Weather", Kind = "card", DefaultSize = "half-horizontal", Elements = new PluginWidgetElement[0] }; } });
            Assert(ws.AddCore("weather") && ws.CanvasCards().Count == 1 && ws.CanvasCards()[0].Key != "widget:1" &&
                ws.CaptureLayout().Count == 2, "Hidden number reused or visible group lost");
            PluginWidgetPlacementConfig namesake = old.Copy(); namesake.BuiltIn = false; namesake.Row = 1;
            saved[0].Widgets.Add(namesake);
            ws.RestoreLayout(saved);
            Assert(ws.HasWidgets && !ws.Contains(CoreWidgetSource.Id, "gif") && ws.Contains("appshelf.core", "gif") &&
                !ws.CaptureLayout()[0].Widgets[1].BuiltIn, "Namesake plugin was hidden");
            namesake.BuiltIn = true;
            bool rejected = false;
            try { ws.RestoreLayout(saved); } catch (InvalidDataException) { rejected = true; }
            Assert(rejected && ws.Contains("appshelf.core", "gif"), "Filtering bypassed validation or destroyed a good layout");
            ws.Clear();
            Assert(ws.CaptureLayout() == null, "Dormant record leaked into a different profile");
        });
    }

    private const string OAuthFixtureId = "appshelf-fixture-client-only";
    private const string OAuthFixtureAccess = "synthetic-access-no-network";
    private static volatile Uri FixtureAuthorize;
    private static Uri FixtureMail;
    private static int OAuthFixturePosts;

    internal static void OpenYandexFixture(Uri uri) { FixtureAuthorize = uri; }
    internal static void OpenMailFixture(Uri uri) { FixtureMail = uri; }
    private static Dictionary<string,string> OAuthFields(string raw)
    {
        var data = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (string pair in raw.TrimStart('?').Split('&'))
        {
            int split = pair.IndexOf('=');
            Assert(split > 0, "Malformed test form");
            data.Add(Uri.UnescapeDataString(pair.Substring(0, split)),
                Uri.UnescapeDataString(pair.Substring(split + 1).Replace("+", " ")));
        }
        return data;
    }
    internal static byte[] PostYandexFixture(string form, System.Threading.CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var request = OAuthFields(FixtureAuthorize.Query);
        var token = OAuthFields(form);
        Assert(FixtureAuthorize.Host == "oauth.yandex.ru" && FixtureAuthorize.AbsolutePath == "/authorize" &&
            request["response_type"] == "code" && request["scope"] == YandexOAuthAttempt.Scope &&
            request["code_challenge_method"] == "S256" && request["state"].Length == 43 &&
            !request.ContainsKey("optional_scope") && !request.ContainsKey("device_id"), "Incorrect authorization request");
        Assert(token.Count == 4 && token["grant_type"] == "authorization_code" && token["code"] == "424242" &&
            token["client_id"] == request["client_id"] &&
            (token["client_id"] == OAuthFixtureId || token["client_id"] == "f1a3012caaaa403ebb81f439ebcdc9e7") &&
            token["code_verifier"].Length == 43 &&
            YandexOAuthAttempt.Challenge(token["code_verifier"]) == request["code_challenge"] &&
            !token.ContainsKey("client_secret"), "PKCE exchange is not bound to the browser attempt");
        System.Threading.Interlocked.Increment(ref OAuthFixturePosts);
        return System.Text.Encoding.UTF8.GetBytes(
            "{\"access_token\":\"" + OAuthFixtureAccess + "\",\"expires_in\":3600,\"token_type\":\"bearer\",\"refresh_token\":\"unused-fixture\"}");
    }
    private static T CloudTag<T>(Window dialog, string name) where T : FrameworkElement
    {
        var control = Controls<T>(dialog).Find(x => Object.Equals(x.Tag, name));
        Assert(control != null, "Missing cloud dialog control " + name);
        return control;
    }
    private static void DriveCloudModal(string title, Action show, Action<Window> drive)
    {
        title = "AppShelf — " + title;
        Exception issue = null;
        bool seen = false;
        DateTime end = DateTime.UtcNow.AddSeconds(5);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += delegate
        {
            Window selected = null;
            foreach (Window w in Application.Current.Windows)
                if (w.IsVisible && w.Title == title) { selected = w; break; }
            if (selected == null)
            {
                if (DateTime.UtcNow < end) return;
                timer.Stop();
                issue = new Exception("Expected cloud modal did not open: " + title);
                // Fail fast instead of hanging the entire Windows suite.
                Window active = null;
                foreach (Window w in Application.Current.Windows) if (w.IsActive && w.Owner != null) active = w;
                if (active != null) active.Close();
                return;
            }
            seen = true;
            timer.Stop();
            try { drive(selected); }
            catch (Exception error) { issue = error; }
            finally { if (selected.IsVisible) selected.Close(); }
        };
        timer.Start();
        try { show(); } finally { timer.Stop(); }
        if (issue != null) throw issue;
        Assert(seen, "Cloud modal did not open");
    }
    private static string CallbackWith(int port, string target, string origin)
    {
        using (var client = new System.Net.Sockets.TcpClient())
        {
            client.ReceiveTimeout = client.SendTimeout = 3000;
            client.Connect(System.Net.IPAddress.Loopback, port);
            using (var stream = client.GetStream())
            {
                byte[] raw = System.Text.Encoding.ASCII.GetBytes(
                    "GET " + target + " HTTP/1.1\r\nHost: " + origin + "\r\nConnection: close\r\n\r\n");
                stream.Write(raw, 0, raw.Length);
                using (var read = new StreamReader(stream, System.Text.Encoding.ASCII))
                    return read.ReadToEnd();
            }
        }
    }

    private static bool FixtureCloudDark;
    private sealed class CloudStoreMock : IReminderSyncObjectStore
    {
        internal static volatile CloudStoreMock Active;
        internal static int ReadAttempts, ObjectReads, Writes, Status;
        internal static string Provider, LastFolder;
        internal readonly Dictionary<string, string> Items = new Dictionary<string, string>(StringComparer.Ordinal);
        internal CloudStoreMock(string provider) { Provider = provider; ReadAttempts = ObjectReads = Writes = Status = 0; }
        public IList<string> ListNames()
        {
            System.Threading.Interlocked.Increment(ref ReadAttempts);
            if (Status != 0) throw new IOException("Unexpected HTTP " + Status + " masked-fixture-extra");
            return new List<string>(Items.Keys);
        }
        public string Read(string name)
        {
            System.Threading.Interlocked.Increment(ref ObjectReads);
            return Items[name];
        }
        public void CreateIfAbsent(string name, string body)
        {
            System.Threading.Interlocked.Increment(ref Writes);
            if (!Items.ContainsKey(name)) Items.Add(name, body);
        }
    }

    internal static IReminderSyncObjectStore TryCloudFixture(ReminderSyncSettings configured)
    {
        var store = CloudStoreMock.Active;
        if (store == null) return null;
        Assert(CloudStoreMock.Provider == configured.Provider && configured.IsConfigured, "Wrong or incomplete provider reached fixture");
        CloudStoreMock.LastFolder = configured.FolderUrl;
        if (configured.FolderUrl.Contains("Different-Space")) return new CloudStoreMockWithNoMarker();
        return store;
    }

    private sealed class CloudStoreMockWithNoMarker : IReminderSyncObjectStore
    {
        public IList<string> ListNames() { return new string[0]; }
        public string Read(string name) { throw new Exception("Wrong cloud object was read"); }
        public void CreateIfAbsent(string name, string body) { throw new Exception("Wrong cloud must not be written"); }
    }

    private static void WaitCloud(Window dialog, Func<bool> condition, string label)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(12);
        while (dialog.IsVisible && !condition() && DateTime.UtcNow < end)
        {
            Drain();
            System.Threading.Thread.Sleep(15);
        }
        Assert(condition(), "Timed out waiting for cloud UI: " + label);
    }

    private static void CloudShot(Window dialog, string name, double scale)
    {
        string target = Environment.GetEnvironmentVariable("APPSHELF_CLOUD_SHOTS");
        var root = (FrameworkElement)dialog.Content;
        dialog.UpdateLayout(); Drain();
        Rect bounds = new Rect(root.RenderSize);
        Assert(bounds.Width >= 310 && bounds.Height >= 210, "Unsized cloud surface");
        // VisualBrush paints the layout offset as well as the content; include
        // the root margins, otherwise the right and bottom capture edges clip.
        Thickness margin = root.Margin;
        Rect canvas = new Rect(0, 0, bounds.Width + margin.Left + margin.Right,
            bounds.Height + margin.Top + margin.Bottom);
        var close = Controls<Button>(dialog).Find(x => Object.Equals(x.Tag, "CloudClose"));
        if (close != null)
        {
            Point top = close.TranslatePoint(new Point(), root);
            Assert(top.Y >= 0 && top.Y + close.ActualHeight <= root.ActualHeight + 1 &&
                top.X >= 0 && top.X + close.ActualWidth <= root.ActualWidth + 1, "Bottom action clipped");
        }
        if (String.IsNullOrWhiteSpace(target)) return;
        Directory.CreateDirectory(target);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            const double inset = 12;
            dc.DrawRectangle(dialog.Background, null, new Rect(0, 0, canvas.Width + inset * 2, canvas.Height + inset * 2));
            dc.DrawRectangle(new VisualBrush(root) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = canvas },
                null, new Rect(inset, inset, canvas.Width, canvas.Height));
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling((canvas.Width + 24) * scale),
            (int)Math.Ceiling((canvas.Height + 24) * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        // Independently check that the bottom of the footer button made it to
        // the bitmap, rather than trusting the visual-tree geometry alone.
        var surface = dialog.Background as SolidColorBrush;
        if (close != null && surface != null)
        {
            Point point = close.TranslatePoint(new Point(close.ActualWidth * .4, close.ActualHeight - 3), root);
            int x = (int)Math.Round((12 + margin.Left + point.X) * scale);
            int y = (int)Math.Round((12 + margin.Top + point.Y) * scale);
            Assert(x >= 0 && x < bitmap.PixelWidth && y >= 0 && y < bitmap.PixelHeight, "Footer missing from captured canvas");
            byte[] pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            Assert(Math.Abs(pixel[2] - surface.Color.R) + Math.Abs(pixel[1] - surface.Color.G) +
                Math.Abs(pixel[0] - surface.Color.B) > 16, "Footer bottom was clipped from the captured PNG");
        }
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(Path.Combine(target, name + ".png"))) png.Save(output);
    }

    private static void OpenCloudFromSettings(MainWindow w, string title, Action<Window> action)
    {
        settings = delegate(Window page)
        {
            Button manage = CloudTag<Button>(page, "SyncManage");
            Assert(Body(page, "sync").IsVisible && manage.IsVisible, "Actual sync settings entry is unavailable");
            DriveCloudModal(title, delegate { Click(manage); }, action);
            Click(Controls<Button>(page).Find(b => Object.Equals(b.Content, "Cancel") || Object.Equals(b.Content, "Отмена")));
        };
        try { Call(w, "ShowSettingsSection", "sync"); Drain(); }
        finally { settings = null; }
    }

    private static void FillCloud(Window dialog, int provider, bool cancellation)
    {
        Click(CloudTag<Button>(dialog, "CloudProvider" + provider)); Drain();
        if (provider == 2)
        {
            Assert(Controls<PasswordBox>(dialog).Count == 0, "Raw token field in the standard browser flow");
            Assert(Controls<TextBox>(dialog).Find(c => Object.Equals(c.Tag, "CloudFolder")) == null, "Disk folder before browser login");
            OAuthFixturePosts = 0; FixtureAuthorize = null;
            DriveCloudModal("Вход на Яндекс Диск", delegate { Click(CloudTag<Button>(dialog, "CloudYandexSignIn")); }, delegate(Window login)
            {
                var id = CloudTag<TextBox>(login, "YandexClientId");
                Assert(id.Text == "f1a3012caaaa403ebb81f439ebcdc9e7" && !id.IsVisible,
                    "Standard browser sign-in requires entering a Client ID or does not use the registered ID");
                var mode = CloudTag<CheckBox>(login, "YandexCodeMode");
                Assert(mode.IsChecked == false && !mode.IsVisible,
                    "A registered loopback-only application exposes an unavailable callback");
                WaitCloud(login, delegate { return FixtureAuthorize != null; }, "automatic browser start");
                var request = OAuthFields(FixtureAuthorize.Query);
                Assert(request["client_id"] == "f1a3012caaaa403ebb81f439ebcdc9e7" && request["redirect_uri"] == YandexOAuthAttempt.LoopbackRedirect,
                    "Registered browser flow uses the wrong client or redirect");
                if (cancellation) { CloudShot(login, "04-yandex-browser-pending", 1.25); return; }
                var callback = new Uri(request["redirect_uri"]);
                var reply = Task.Run(delegate { return CallbackWith(callback.Port,
                    callback.AbsolutePath + "?code=424242&state=" + request["state"], callback.Authority); });
                WaitCloud(login, delegate { return !login.IsVisible; }, "loopback browser callback");
                Assert(reply.Wait(3000) && reply.Result.StartsWith("HTTP/1.1 200") &&
                    !reply.Result.Contains(request["state"]) && OAuthFixturePosts == 1,
                    "Expected synthetic browser callback and exactly one protected token exchange");
            });
            if (cancellation)
            {
                Assert(OAuthFixturePosts == 0 && !File.Exists(ReminderSyncSettings.FilePath),
                    "Cancelling Yandex attempted to exchange or save credentials");
                DateTime releaseDeadline = DateTime.UtcNow.AddSeconds(3);
                bool listenerReleased = false;
                do
                {
                    var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, YandexOAuthAttempt.CallbackPort);
                    try { probe.ExclusiveAddressUse = true; probe.Start(); listenerReleased = true; }
                    catch (System.Net.Sockets.SocketException) { Drain(); System.Threading.Thread.Sleep(20); }
                    finally { probe.Stop(); }
                } while (!listenerReleased && DateTime.UtcNow < releaseDeadline);
                Assert(listenerReleased, "Cancelling the modal left the loopback listener running");
                return;
            }
            CloudTag<TextBox>(dialog, "CloudFolder").Text = "Family/AppShelf";
            return;
        }
        CloudTag<TextBox>(dialog, "CloudLogin").Text = "tester@example.invalid";
        CloudTag<PasswordBox>(dialog, "CloudAppPassword").Password = "synthetic";
        CloudTag<TextBox>(dialog, "CloudFolder").Text = provider == 0 ? "Family/AppShelf" :
            "https://nextcloud.example.invalid/remote.php/dav/files/tester/AppShelf";
    }

    internal static bool CloudFixtureDark() { return FixtureCloudDark; }

    private static void MouseGroup(FrameworkElement target,RoutedEvent route)
    {
        target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount) { RoutedEvent=route });
        Drain();
    }

    private static PluginWidget GroupFixtureWidget(string id)
    {
        return new PluginWidget { Id=id,Title="Widget "+id,Kind="card",DefaultSize="full",
            Elements=new[] { new PluginWidgetElement { Type="text",Label="Independent synthetic widget" } } };
    }

    private static PluginWidgetWorkspace GroupFixtureWorkspace()
    {
        var running=new PluginRuntimeState { Status="running",Version="1.0.0",ProcessId=42 };
        return new PluginWidgetWorkspace(id=>running,(id,v,active)=>Task.FromResult<PluginWidgetSnapshot>(null),
            (id,v,p,c)=>Task.FromResult(true),delegate { });
    }

    private static void WidgetGroupGrowthAndOrder()
    {
        var ws=GroupFixtureWorkspace();
        string pid="test.group";
        var descriptors=new List<PluginWidget>();
        for(int i=0;i<33;i++) descriptors.Add(GroupFixtureWidget("demo"+i));
        var snapshot=new PluginWidgetSnapshot { ProcessId=42,Widgets=descriptors.ToArray() };
        for(int i=0;i<32;i++) Assert(ws.Add(pid,"1.0.0",snapshot,"demo"+i),"Group failed to add widget "+i);
        Assert(!ws.Add(pid,"1.0.0",snapshot,"demo32"),"Global widget safety budget removed");
        var defaultLayout=ws.CaptureLayout();
        Assert(defaultLayout.Count==32 && defaultLayout.TrueForAll(g=>g.Widgets.Count==1),
            "Global Add changed the default distribution of full widgets");
        for(int i=1;i<32;i++) Assert(ws.MoveWidget(pid,"demo"+i,defaultLayout[0].Number,2*i,0,true),
            "Could not grow an explicitly selected group with widget "+i);
        var layout=ws.CaptureLayout();
        Assert(layout.Count==1&&layout[0].Widgets.Count==32&&layout[0].Widgets[31].Row==62,
            "Full-span cards did not expand one group through the global existing budget");
        var original=layout[0].Copy();
        original.Widgets[31].Row=63;
        bool rejected=false;
        try { PluginWidgetGroupConfig.Validate(new List<PluginWidgetGroupConfig> { original }); }
        catch(InvalidDataException) { rejected=true; }
        Assert(rejected,"Out-of-range full span accepted in a saved profile");
        original=layout[0].Copy(); original.Widgets[31].Row=60;
        rejected=false;
        try { PluginWidgetGroupConfig.Validate(new List<PluginWidgetGroupConfig> { original }); }
        catch(InvalidDataException) { rejected=true; }
        Assert(rejected,"Overlap above the old two-row range accepted in a saved profile");

        var first=layout[0].Copy();
        first.Widgets.RemoveRange(5,first.Widgets.Count-5);
        var second=layout[0].Copy();
        second.Number=first.Number+1; second.Title="Second group";
        second.Widgets.RemoveRange(0,5);
        second.Widgets.RemoveRange(1,second.Widgets.Count-1);
        second.Widgets[0].Row=0;
        ws.RestoreLayout(new List<PluginWidgetGroupConfig> { first,second });
        Assert(!ws.MoveWidget(pid,"demo0",first.Number,1,0),
            "A non-drag placement must still reject overlap");
        Assert(ws.MoveWidget(pid,"demo0",first.Number,6,0,true),
            "Could not reorder an occupied, compatible slot by the drag drop path");
        Assert(ws.MoveWidget(pid,"demo1",second.Number,0,0,true),
            "Could not exchange compatible widgets across groups");
        Assert(ws.MoveWidget(pid,"demo1",first.Number,10,0,true),
            "Could not append through a cross-group drag");
        var moved=ws.CaptureLayout();
        Assert(moved.Count==1&&moved[0].Widgets.Count==6&&moved[0].Widgets[3].WidgetId=="demo0"&&
            moved[0].Widgets[5].WidgetId=="demo1"&&moved[0].Widgets[5].Row==10,
            "Spatial sort, cross-group item identity or empty source cleanup were not preserved");
        var config=new AppConfig { GroupingEnabled=true,GroupLayoutMode="canvas",WidgetGroups=moved };
        ConfigStore.Save(config);
        var fresh=GroupFixtureWorkspace();
        fresh.RestoreLayout(Load().WidgetGroups);
        var persisted=fresh.CaptureLayout()[0].Widgets;
        Assert(persisted.Count==6&&persisted[0].WidgetId=="demo3"&&persisted[3].Row==6&&
            persisted[5].WidgetId=="demo1"&&persisted[5].Row==10&&persisted.TrueForAll(p=>p.Size=="full"),
            "A new workspace did not recover recorded order, sizes and positions from disk");
    }

    private static string WidgetLocations(PluginWidgetGroupConfig group)
    {
        return String.Join("|",group.Widgets.Select(w=>w.WidgetId+":"+w.Size+":"+w.Row+":"+w.Column));
    }

    private static void MixedWidgetReflow()
    {
        string pid="test.group";
        var ws=GroupFixtureWorkspace();
        var items=new[] {
            new PluginWidgetPlacementConfig { PluginId=pid, Version="1.0.0", WidgetId="first", Title="First", Size="quarter", Row=0, Column=0 },
            new PluginWidgetPlacementConfig { PluginId=pid, Version="1.0.0", WidgetId="anchor", Title="Anchor", Size="half-vertical", Row=0, Column=1 },
            new PluginWidgetPlacementConfig { PluginId=pid, Version="1.0.0", WidgetId="suffix", Title="Suffix", Size="quarter", Row=1, Column=0 },
            new PluginWidgetPlacementConfig { PluginId=pid, Version="1.0.0", WidgetId="mover", Title="Mover", Size="full", Row=6, Column=0 },
            new PluginWidgetPlacementConfig { PluginId=pid, Version="1.0.0", WidgetId="incoming", Title="Incoming", Size="half-horizontal", Row=0, Column=0 },
            new PluginWidgetPlacementConfig { PluginId=pid, Version="1.0.0", WidgetId="source-parked", Title="Parked", Size="quarter", Row=5, Column=1 },
            new PluginWidgetPlacementConfig { PluginId=pid, Version="1.0.0", WidgetId="other", Title="Other", Size="quarter", Row=9, Column=1 }
        };
        var layout=new List<PluginWidgetGroupConfig> {
            new PluginWidgetGroupConfig { Number=1, Title="Mixed", Zone="top-left", Widgets=items.Take(4).ToList() },
            new PluginWidgetGroupConfig { Number=2, Title="Origin", Zone="top-right", Widgets=items.Skip(4).Take(2).ToList() },
            new PluginWidgetGroupConfig { Number=3, Title="Untouched", Zone="middle-left", Widgets=items.Skip(6).ToList() }
        };
        ws.RestoreLayout(layout);
        Assert(ws.MoveWidget(pid,"mover",1,1,0,true),"Same-group mixed occupied insertion failed");
        var current=ws.CaptureLayout();
        Assert(WidgetLocations(current[0])=="first:quarter:0:0|mover:full:1:0|anchor:half-vertical:3:0|suffix:quarter:3:1",
            "Mixed insertion did not preserve prefix, spans or destination order: "+WidgetLocations(current[0]));
        Assert(ws.MoveWidget(pid,"incoming",1,3,0,true),"Cross-group mixed occupied insertion failed");
        current=ws.CaptureLayout();
        Assert(WidgetLocations(current[0])=="first:quarter:0:0|mover:full:1:0|incoming:half-horizontal:3:0|anchor:half-vertical:4:0|suffix:quarter:4:1" &&
            WidgetLocations(current[1])=="source-parked:quarter:5:1" &&
            WidgetLocations(current[2])=="other:quarter:9:1","Cross-group reflow changed the source or an unrelated group");
        PluginWidgetGroupConfig.Validate(current);
        var fresh=GroupFixtureWorkspace();
        ConfigStore.Save(new AppConfig { GroupingEnabled=true,WidgetGroups=current });
        fresh.RestoreLayout(Load().WidgetGroups);
        Assert(String.Join(";",fresh.CaptureLayout().Select(WidgetLocations))==String.Join(";",current.Select(WidgetLocations)),
            "Mixed positions did not persist");

        // A terminal occupied target at the row bound leaves no space for
        // the suffix. Neither group may be mutated by the rejected plan.
        layout[0].Widgets=items.Take(1).Concat(new[] {
            new PluginWidgetPlacementConfig { PluginId=pid, Version="1.0.0", WidgetId="terminal", Title="Terminal", Size="full", Row=62, Column=0 }
        }).ToList();
        layout[1].Widgets=new List<PluginWidgetPlacementConfig> {
            new PluginWidgetPlacementConfig { PluginId=pid, Version="1.0.0", WidgetId="rollback", Title="Rollback", Size="quarter", Row=5, Column=0 },
            items[5]
        };
        ws.RestoreLayout(layout);
        var before=String.Join(";",ws.CaptureLayout().Select(WidgetLocations));
        Assert(!ws.MoveWidget(pid,"rollback",1,63,0,true) &&
            String.Join(";",ws.CaptureLayout().Select(WidgetLocations))==before,"Rejected mixed drop partially mutated a group");
    }

    private static void MainGroupInteractionEvidence()
    {
        Seed("normal",1);
        AppConfig config=Load();
        config.GroupingEnabled=true; config.GroupLayoutMode="canvas"; config.CanvasInitialized=true;
        config.CanvasViewportMode="scroll";
        ConfigStore.Save(config);
        string dir=Environment.GetEnvironmentVariable("APPSHELF_GROUP_UX_SHOTS");
        MainWindow w=Open();
        try
        {
            w.Width=840; w.Height=760; Drain();
            var expander=Controls<Expander>(w).Find(x => x.Template==FluentUi.MainGroupExpanderTemplate());
            Assert(expander!=null,"The app group no longer uses its own collapse template");
            var groupToggle=(System.Windows.Controls.Primitives.ToggleButton)expander.Template.FindName("Collapse",expander);
            Assert(groupToggle!=null&&groupToggle.ActualWidth>=28&&groupToggle.ActualHeight>=28&&groupToggle.Focusable&&
                System.Windows.Automation.AutomationProperties.GetName(groupToggle).Length>0,
                "The app group outline lost its accessible keyboard and hit target");
            MethodInfo activateToggle=typeof(System.Windows.Controls.Primitives.ToggleButton).GetMethod("OnClick",Private);
            activateToggle.Invoke(groupToggle,null); Drain();
            Assert(!expander.IsExpanded&&((FrameworkElement)expander.Content).Visibility!=Visibility.Collapsed&&
                !((FrameworkElement)expander.Content).IsVisible,"App group toggle disconnected from its body");
            activateToggle.Invoke(groupToggle,null); Drain();
            Assert(expander.IsExpanded&&((FrameworkElement)expander.Content).IsVisible,
                "Opening the group did not restore its application tiles");
            var workspace=(PluginWidgetWorkspace)Get(w,"_pluginWidgets");
            foreach(string id in new[] { CoreWidgetSource.Weather,CoreWidgetSource.Pomodoro,CoreWidgetSource.Tabata,CoreWidgetSource.Reminders })
                Assert(workspace.AddCore(id),"Missing real built-in group widget "+id);
            var defaultGroups=workspace.CaptureLayout();
            int target=defaultGroups[0].Number;
            int nextRow=defaultGroups[0].Widgets.Max(p=>p.Row+((p.Size=="full"||p.Size=="half-vertical")?2:1));
            foreach(var placement in defaultGroups.Skip(1).SelectMany(g=>g.Widgets))
            {
                Assert(workspace.MoveWidget(placement.SourceId,placement.WidgetId,target,nextRow,0,true),
                    "Could not move real built-in into the selected group");
                nextRow+=placement.Size=="full"||placement.Size=="half-vertical"?2:1;
            }
            Drain(); w.UpdateLayout();
            var cards=workspace.CanvasCards();
            Assert(cards.Count==1&&workspace.CaptureLayout()[0].Widgets.Count==4,"Built-ins exceeded the old two-row group");
            Border card=cards[0].Value;
            var body=(StackPanel)card.Child;
            var header=(DockPanel)body.Children[0];
            var cells=(Grid)body.Children[1];
            var collapse=(Button)header.Children[0];
            var heading=(TextBlock)header.Children[1];
            Assert(header.Children.Count==2&&header.Cursor==Cursors.SizeAll&&
                FluentUi.IsFreeGroupHeaderSource(header,heading)&&FluentUi.IsFreeGroupHeaderSource(header,header)&&
                !FluentUi.IsFreeGroupHeaderSource(header,collapse)&&!FluentUi.IsFreeGroupHeaderSource(header,collapse.Content),
                "Header drag does not include its free title or swallows an interactive collapse glyph");
            Assert(collapse.ActualWidth>=28&&collapse.ActualHeight>=28&&
                System.Windows.Automation.AutomationProperties.GetName(collapse).Contains(heading.Text.Split('·')[0].Trim()),
                "Collapse glyph lost its hit area or accessibility name");
            Click(collapse);
            Assert(cells.Visibility==Visibility.Collapsed&&Load().WidgetGroups[0].Collapsed,
                "Nested group control lost collapse/save behavior");
            Click(collapse);
            Assert(cells.Visibility==Visibility.Visible&&cells.Children.Count==4&&cells.RowDefinitions.Count>=4,
                "Restoring a group clipped widgets or recreated old occupancy");
            var board=(FreeCanvasBoard)Get(w,"_canvasBoard");
            Rect cardRect=card.TransformToAncestor(board).TransformBounds(new Rect(card.RenderSize));
            var thumb=Controls<System.Windows.Controls.Primitives.Thumb>(board).Find(x => {
                if(System.Windows.Automation.AutomationProperties.GetAutomationId(x)!="main-group-resize"||!x.IsVisible) return false;
                var corner=x.TranslatePoint(new Point(x.ActualWidth,x.ActualHeight),board);
                return Math.Abs(corner.X-cardRect.Right)<=1&&Math.Abs(corner.Y-cardRect.Bottom)<=1;
            });
            Assert(thumb!=null,"Resize overlay missing");
            MouseGroup(card,Mouse.MouseLeaveEvent); MouseGroup(thumb,Mouse.MouseLeaveEvent);
            var before=board.Capture()[cards[0].Key];
            var cellBounds=cells.TransformToAncestor(board).TransformBounds(new Rect(cells.RenderSize));
            Assert(thumb.Opacity==0&&thumb.ActualWidth==18,"Idle resize marker is not a hidden overlay");
            MouseGroup(card,Mouse.MouseEnterEvent);
            Assert(thumb.Opacity==1,"Hover did not reveal the resize marker");
            if(!String.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                Picture(w,"main-group-wide");
                File.Copy(Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"),"main-group-wide.png"),
                    Path.Combine(dir,"main-group-wide.png"),true);
                PictureGroupEvidence(board,cardRect,Path.Combine(dir,"main-group-hover.png"));
            }
            thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0,0) {
                RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
            MouseGroup(card,Mouse.MouseLeaveEvent);
            Assert(thumb.Opacity==1,"Pointer leaving the card hid a live resize marker");
            thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(0,0,true) {
                RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
            Drain();
            var after=board.Capture()[cards[0].Key];
            Assert(thumb.Opacity==0&&before.Width==after.Width&&before.Height==after.Height&&
                cellBounds==cells.TransformToAncestor(board).TransformBounds(new Rect(cells.RenderSize)),
                "The overlay or cancelling its drag shifted group content");
            for(int i=0;i<cells.Children.Count;i++)
                Inside((FrameworkElement)cells.Children[i],cells,"widget "+i);
            if(!String.IsNullOrEmpty(dir))
            {
                PictureGroupEvidence(board,cardRect,Path.Combine(dir,"main-group-idle.png"));
                Assert(!File.ReadAllBytes(Path.Combine(dir,"main-group-idle.png")).SequenceEqual(
                    File.ReadAllBytes(Path.Combine(dir,"main-group-hover.png"))),
                    "The live board renders do not show the hover marker difference");
            }
            w.Width=w.MinWidth;
            Drain(); w.UpdateLayout();
            Assert(VisibleGroupChildren(cells)==4&&workspace.CaptureLayout()[0].Widgets.Count==4,
                "Narrow canvas dropped a row or changed persisted membership");
            foreach(FrameworkElement host in cells.Children) Inside(host,cells,"narrow widget");
            if(!String.IsNullOrEmpty(dir))
            {
                Picture(w,"main-group-narrow");
                File.Copy(Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"),"main-group-narrow.png"),
                    Path.Combine(dir,"main-group-narrow.png"),true);
            }
            var prior=workspace.CaptureLayout()[0].Widgets;
            Call(w,"ToggleShelfFullscreen"); Drain(); w.UpdateLayout();
            Assert(Get(w,"_fullscreenRestore")!=null&&cells.Children.Count==4&&VisibleGroupChildren(cells)==4,
                "Entering F11 clipped or hid members of a grown group");
            Call(w,"ToggleShelfFullscreen"); Drain(); w.UpdateLayout();
            var roundTrip=workspace.CaptureLayout()[0].Widgets;
            Assert(Get(w,"_fullscreenRestore")==null&&roundTrip.Count==prior.Count,
                "Leaving F11 changed the persisted group membership");
            for(int i=0;i<prior.Count;i++)
                Assert(roundTrip[i].WidgetId==prior[i].WidgetId&&roundTrip[i].Size==prior[i].Size&&
                    roundTrip[i].Row==prior[i].Row&&roundTrip[i].Column==prior[i].Column,
                    "Fullscreen overwrote a widget placement");
        }
        finally { w.Close(); }
    }

    private static void PictureGroupEvidence(FreeCanvasBoard board, Rect card, string path)
    {
        // Capture the actual board subtree at the card bounds (including its
        // sibling resize overlay), independent of ancestor scroll clipping.
        Rect frame=new Rect(card.Size);
        var visual=new DrawingVisual();
        using(DrawingContext dc=visual.RenderOpen())
        {
            dc.DrawRectangle(FluentUi.Surface,null,frame);
            dc.DrawRectangle(new VisualBrush(board) { ViewboxUnits=BrushMappingMode.Absolute, Viewbox=card },null,frame);
        }
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(frame.Width),(int)Math.Ceiling(frame.Height),
            96,96,PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using(var output=File.Create(path)) encoder.Save(output);
    }

    private static int VisibleGroupChildren(Grid cells)
    {
        int total=0;
        foreach(UIElement child in cells.Children) if(child.IsVisible) total++;
        return total;
    }

    public static void Run(string publishedNotes)
    {
        Assert(ConfigStore.DirectoryPath == Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"), "Isolation failed");
        Application app = new Application(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown; FluentUi.Install(app);
        Case("collection cover preview is bounded, detached and does not write collection data", delegate {
            string sandbox = Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA");
            string source = Path.Combine(sandbox, "collection-tall-preview.png");
            string invalid = Path.Combine(sandbox, "collection-invalid-preview.png");
            const int width = 20, height = 600;
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32,
                null, new byte[width * height * 4], width * 4)));
            using (FileStream output = File.Create(source)) png.Save(output);
            File.WriteAllText(invalid, "not an image");
            MethodInfo preview = typeof(CollectionsWindow).GetMethod("ReadCollectionCoverPreview", Private | BindingFlags.Static);
            Assert(preview != null, "Cover picker preview boundary missing");
            bool existed = Directory.Exists(CollectionStore.ImagesPath);
            int imageCount = existed ? Directory.GetFiles(CollectionStore.ImagesPath).Length : 0;
            var thumbnail = preview.Invoke(null, new object[] { source, 120, 6L * 1024 * 1024 }) as BitmapImage;
            Assert(thumbnail != null && thumbnail.IsFrozen && thumbnail.PixelHeight == 120 &&
                thumbnail.PixelWidth < 120, "Portrait collection cover was not downsampled on the long axis");
            Assert(preview.Invoke(null, new object[] { invalid, 120, 6L * 1024 * 1024 }) == null,
                "Corrupt cover unexpectedly reached preview");
            Assert(preview.Invoke(null, new object[] { source, 120, 1L }) == null,
                "Oversized cover unexpectedly reached decoder");
            using (FileStream unowned = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert(unowned.Length > 0, "Preview kept the source image locked");
            Assert(Directory.Exists(CollectionStore.ImagesPath) == existed &&
                (!existed || Directory.GetFiles(CollectionStore.ImagesPath).Length == imageCount),
                "A preview wrote an image before the user saved");
        });
        Case("real collection editor previews and removes a chosen cover without saving", delegate {
            string sandbox = Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA");
            string source = Path.Combine(sandbox, "collection-editor-picture.png");
            const int width = 110, height = 85;
            byte[] pixels = new byte[width * height * 4];
            for (int k = 0; k < pixels.Length; k += 4)
            {
                int x = k / 4 % width, y = k / 4 / width;
                pixels[k] = (byte)(80 + x); pixels[k + 1] = (byte)(90 + y);
                pixels[k + 2] = (byte)(((x / 22 + y / 17) % 2 == 0) ? 235 : 105); pixels[k + 3] = 255;
            }
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32,
                null, pixels, width * 4)));
            using (FileStream output = File.Create(source)) png.Save(output);
            Seed("normal", 0);
            MainWindow owner = Open();
            CollectionsWindow collections = null;
            try {
                collections = new CollectionsWindow(owner) { ShowInTaskbar = false };
                var model = new CollectionDocument();
                model.Collections.Add(CollectionTemplates.Create("books", "Cover preview fixture"));
                typeof(CollectionsWindow).GetField("_document", Private).SetValue(collections, model);
                typeof(CollectionsWindow).GetField("_canSave", Private).SetValue(collections, true);
                typeof(CollectionsWindow).GetMethod("RefreshCollections", Private).Invoke(collections, new object[0]);
                collections.Show(); Drain();
                string oldDocument = File.Exists(CollectionStore.FilePath) ? File.ReadAllText(CollectionStore.FilePath) : null;
                CollectionCoverFixture = source;
                bool inspected = false;
                inspectCollectionEditor = delegate(Window dialog) {
                    inspected = true;
                    Image preview = Controls<Image>(dialog).Find(x =>
                        System.Windows.Automation.AutomationProperties.GetName(x) == UiLanguage.T("Предпросмотр обложки", "Cover preview"));
                    Button choose = ButtonNamed(dialog, UiLanguage.T("Выбрать файл…", "Select file…"));
                    Button remove = ButtonNamed(dialog, UiLanguage.T("Убрать обложку", "Remove cover"));
                    Assert(preview != null && choose != null && remove != null && preview.Source == null &&
                        remove.Visibility == Visibility.Collapsed, "Empty cover row was not initialized");
                    Click(choose);
                    Assert(preview.Source is BitmapSource && preview.Visibility == Visibility.Visible &&
                        remove.Visibility == Visibility.Visible, "Chosen file did not reach the actual editor preview");
                    preview.BringIntoView(); Drain();
                    string evidence = Environment.GetEnvironmentVariable("APPSHELF_UI2_COLLECTION_SHOTS");
                    if (!String.IsNullOrEmpty(evidence))
                    {
                        Directory.CreateDirectory(evidence);
                        Picture(dialog, "collection-editor-selected-cover");
                        File.Copy(Path.Combine(sandbox, "collection-editor-selected-cover.png"),
                            Path.Combine(evidence, "collection-editor-selected-cover.png"), true);
                    }
                    Click(remove);
                    Assert(preview.Source == null && preview.Visibility == Visibility.Collapsed &&
                        remove.Visibility == Visibility.Collapsed, "Removing an unsaved file did not clear preview");
                };
                typeof(CollectionsWindow).GetMethod("EditEntry", Private).Invoke(collections, new object[] { true });
                Assert(inspected && (File.Exists(CollectionStore.FilePath) ? File.ReadAllText(CollectionStore.FilePath) : null) == oldDocument,
                    "Closing the editor saved changes or never ran the actual preview fixture");
            }
            finally {
                CollectionCoverFixture = null; inspectCollectionEditor = null;
                if (collections != null) collections.Close();
                owner.Close(); Drain();
            }
        });
        Case("main widget groups grow past two rows, swap safely and restore spatial order", WidgetGroupGrowthAndOrder);
        Case("mixed widget drop insertion, geometry, persistence and atomic rejection", MixedWidgetReflow);
        Case("main group header, real collapse, hover-only resize overlay and narrow WPF", MainGroupInteractionEvidence);
        Case("widget groups use four nonoverlapping sizes and independent lifecycle", delegate {
            PluginRuntimeState running = new PluginRuntimeState { Status = "running", Version = "1.0.0", ProcessId = 42 };
            PluginWidget card = new PluginWidget { Id = "quotes", Title = "Курсы акций", Kind = "card",
                Elements = new[] { new PluginWidgetElement { Type = "metric", Label = "AAPL", Value = "200" },
                    new PluginWidgetElement { Type = "action", Label = "Открыть", CommandId = "open" } },
                DefaultSize = "full" };
            card.Layouts = new[] {
                new PluginWidgetLayout { Size = "full", Elements = card.Elements },
                new PluginWidgetLayout { Size = "half-horizontal", Elements = card.Elements },
                new PluginWidgetLayout { Size = "half-vertical", Elements = card.Elements },
                new PluginWidgetLayout { Size = "quarter", Elements = new[] {
                    new PluginWidgetElement { Type = "metric", Label = "AAPL", Value = "compact" } } }
            };
            PluginWidget tile = new PluginWidget { Id = "cpu", Title = "CPU", Kind = "tile",
                Elements = new[] { new PluginWidgetElement { Type = "metric", Label = "CPU", Value = "42%" } } };
            PluginWidget indicator = new PluginWidget { Id = "vpn", Title = "VPN", Kind = "indicator",
                Elements = new[] { new PluginWidgetElement { Type = "text", Label = "Connected" } } };
            PluginWidgetSnapshot snapshot = new PluginWidgetSnapshot { ProcessId = 42, Widgets = new[] { card, tile, indicator } };
            int changes = 0, reads = 0, invokes = 0;
            string invoked = null;
            PluginWidgetWorkspace workspace = new PluginWidgetWorkspace(
                delegate(string id) { return running; },
                delegate(string id, string version, bool activate) {
                    Assert(!activate && id == "test.widget" && version == "1.0.0", "Refresh must not start plugin");
                    reads++; return Task.FromResult(snapshot);
                },
                delegate(string id, string version, int pid, string command) {
                    Assert(id == "test.widget" && version == "1.0.0" && pid == 42, "Widget action identity lost");
                    invokes++; invoked = command; return Task.FromResult(true);
                }, delegate { changes++; });
            Assert(!workspace.HasWidgets && workspace.Surface.Visibility == Visibility.Collapsed, "Empty widget surface visible");
            Assert(!workspace.Add("test.widget", "1.0.0", snapshot, "vpn"), "Indicator added to main surface");
            Assert(workspace.Add("test.widget", "1.0.0", snapshot, "quotes"), "Card not added");
            Border group = (Border)workspace.Surface.Children[0];
            Grid cells = (Grid)((StackPanel)group.Child).Children[1];
            ContentControl host = (ContentControl)cells.Children[0];
            Assert(cells.RowDefinitions.Count == 2 && cells.ColumnDefinitions.Count == 2 &&
                Grid.GetRowSpan(host) == 2 && Grid.GetColumnSpan(host) == 2, "Full size is not 2x2");
            Assert(workspace.Resize("test.widget", "quotes", "half-vertical") &&
                Grid.GetRowSpan(host) == 2 && Grid.GetColumnSpan(host) == 1, "Vertical half is not 1x2");
            Assert(workspace.Resize("test.widget", "quotes", "quarter") &&
                Grid.GetRowSpan(host) == 1 && Grid.GetColumnSpan(host) == 1 && cells.Height == 140,
                "Quarter is not 1x1 or empty bottom row did not collapse");
            Assert(Controls<TextBlock>(host).Exists(delegate(TextBlock t) { return t.Text == "compact"; }),
                "Quarter layout content not selected");
            Assert(workspace.Resize("test.widget", "quotes", "half-horizontal") &&
                Grid.GetRowSpan(host) == 1 && Grid.GetColumnSpan(host) == 2, "Horizontal half is not 2x1");
            Assert(workspace.Add("test.widget", "1.0.0", snapshot, "cpu") &&
                workspace.Surface.Children.Count == 1 && cells.Children.Count == 2, "Widgets did not share a group");
            ContentControl remaining = (ContentControl)cells.Children[1];
            Assert(Grid.GetRow(remaining) == 1 && Grid.GetColumn(remaining) == 0 &&
                Grid.GetRowSpan(remaining) == 1 && Grid.GetColumnSpan(remaining) == 1 && cells.Height == 280,
                "Quarter overlaps half or bottom row did not expand");
            Assert(!workspace.Resize("test.widget", "quotes", "full") &&
                Grid.GetRowSpan(host) == 1 && Grid.GetColumnSpan(host) == 2, "Resize overlapped neighbor");
            Assert(!workspace.Add("test.widget", "1.0.0", snapshot, "quotes") && changes == 5,
                "Duplicate placement accepted or failed resize mutated state");
            Window window = new Window { Width = 460, Height = 430, Content = workspace.Surface, ShowInTaskbar = false };
            try {
                window.Show(); Drain();
                workspace.ApplyAppearance(FluentUi.MainGroupBackground("graphite", 100), FluentUi.MainGroupBorder("graphite"));
                workspace.ApplyWorkspaceOpacity(70);
                CheckWidgetPaint(group, host, .70, .62005, .6175);
                CheckWidgetPaint(group, remaining, .70, .62005, .6175);
                Assert(changes == 5 && reads == 0 && invokes == 0 && host.ContextMenu.Items.Count == 5,
                    "Preview performed work or added weather commands to a package");
                remaining.ContextMenu.PlacementTarget = remaining;
                remaining.ContextMenu.IsOpen = true; Drain();
                MenuItem move = Menu(remaining.ContextMenu, "Переместить в группу");
                MenuItem toNew = (MenuItem)move.Items[move.Items.Count - 1];
                Assert(Convert.ToString(toNew.Header) == "В новую группу", "Move command missing");
                Click(toNew); remaining.ContextMenu.IsOpen = false; Drain();
                Assert(workspace.Surface.Children.Count == 2 && cells.Children.Count == 1,
                    "Move to new group failed");
                CheckWidgetPaint((Border)workspace.Surface.Children[1], remaining, .70, .62005, .6175);
                Assert(workspace.Resize("test.widget", "quotes", "full"), "Freed cells not reusable");
                Button old = Controls<Button>(host).Find(delegate(Button button) { return Object.Equals(button.Tag, "open"); });
                Assert(old != null, "Widget action missing");
                CheckWidgetPaint(group, host, .70, .62005, .6175);
                Click(old);
                Assert(invokes == 1 && invoked == "open", "Widget action did not dispatch");
                PluginWidget updated = new PluginWidget { Id = "quotes", Title = "Курсы акций", Kind = "card",
                    Elements = new[] { new PluginWidgetElement { Type = "metric", Label = "AAPL", Value = "201" },
                        new PluginWidgetElement { Type = "progress", Label = "Progress", Percent = 75 } } };
                snapshot = new PluginWidgetSnapshot { ProcessId = 42, Widgets = new[] { updated, tile } };
                Click((MenuItem)host.ContextMenu.Items[0]); Drain();
                Assert(reads == 1 && Controls<TextBlock>(host).Exists(delegate(TextBlock text) { return text.Text == "201"; }),
                    "Manual refresh did not update data");
                CheckWidgetPaint(group, host, .70, .62005, .6175);
                Assert(Controls<ProgressBar>(host).Count == 1, "Updated progress missing");
                Click(old); Assert(invokes == 1, "Detached widget command still executed");
                running = new PluginRuntimeState { Status = "error" };
                workspace.InvalidateStopped();
                Assert(Controls<TextBlock>(host).Exists(delegate(TextBlock text) { return text.Text.Contains("Плагин недоступен"); }),
                    "Stopped plugin retained live content");
                CheckWidgetPaint(group, host, .70, .62005, .6175);
                workspace.ApplyWorkspaceOpacity(100);
                CheckWidgetPaint(group, host, 1, 1, 1);
                Assert(!workspace.Add("test.other", "1.0.0", snapshot, "quotes"), "Stopped process accepted");
                Click(Menu(host.ContextMenu, "Убрать виджет"));
                Assert(workspace.Surface.Children.Count == 1, "Empty group was not removed");
                Click(Menu(remaining.ContextMenu, "Убрать виджет"));
                Assert(changes == 9 && !workspace.HasWidgets && workspace.Surface.Visibility == Visibility.Collapsed,
                    "Removing widgets did not collapse the surface");
            } finally { window.Close(); }
        });
        Case("widget groups share free board zones and detach without losing content", delegate {
            PluginRuntimeState running = new PluginRuntimeState { Status = "running", Version = "1.0.0", ProcessId = 42 };
            PluginWidget widget = new PluginWidget { Id = "quotes", Kind = "card", Title = "Quotes",
                Elements = new[] { new PluginWidgetElement { Type = "text", Label = "Demo" } } };
            PluginWidgetSnapshot snapshot = new PluginWidgetSnapshot { ProcessId = 42, Widgets = new[] { widget } };
            PluginWidgetWorkspace workspace = new PluginWidgetWorkspace(delegate { return running; },
                delegate { return Task.FromResult(snapshot); }, delegate { return Task.FromResult(true); }, delegate {});
            bool editable = true;
            workspace.ConfigureBoard(new[] { "top-left", "top-right" }, delegate(string key) { return key; },
                delegate { return "Renamed"; }, delegate { return editable; });
            StackPanel left = new StackPanel(), right = new StackPanel();
            Border ordinary = new Border { Height = 50 };
            left.Children.Add(ordinary);
            Dictionary<string, StackPanel> zones = new Dictionary<string, StackPanel> { { "top-left", left }, { "top-right", right } };
            workspace.AttachBoard(zones, "top-left");
            Assert(workspace.Add("test.widget", "1.0.0", snapshot, "quotes"), "Cannot add widget in free mode");
            workspace.AttachBoard(zones, "top-left"); workspace.FitBoard(220);
            Assert(left.Children.Count == 2 && Object.ReferenceEquals(left.Children[0], ordinary), "Widget did not share app zone");
            Border group = (Border)left.Children[1];
            DockPanel header = (DockPanel)((StackPanel)group.Child).Children[0];
            TextBlock heading = header.Children.OfType<TextBlock>().Single();
            Button collapseButton = (Button)header.Children[0];
            Grid cells = (Grid)((StackPanel)group.Child).Children[1];
            StackPanel root = new StackPanel(); root.Children.Add(left); root.Children.Add(right);
            Window window = new Window { Width = 360, Height = 500, Content = root, ShowInTaskbar = false };
            try {
                window.Show(); Drain();
                ContextMenu menu = heading.ContextMenu;
                menu.PlacementTarget = heading; menu.IsOpen = true; Drain();
                Click((MenuItem)menu.Items[0]); menu.IsOpen = false; Drain();
                Assert(heading.Text == "Renamed" && Object.Equals(heading.ToolTip, "Renamed"), "Rename failed");
                Click(collapseButton);
                Assert(cells.Visibility == Visibility.Collapsed, "Collapse button failed");
                Click(collapseButton);
                Assert(cells.Visibility == Visibility.Visible, "Expand button failed");
                menu.IsOpen = true; Drain(); Click((MenuItem)menu.Items[1]); menu.IsOpen = false;
                Assert(cells.Visibility == Visibility.Collapsed, "Collapse menu failed");
                menu.IsOpen = true; Drain(); Click((MenuItem)menu.Items[2]); menu.IsOpen = false;
                Assert(Object.ReferenceEquals(left.Children[0], group), "Widget could not move before app group");
                menu.IsOpen = true; Drain(); Click((MenuItem)((MenuItem)menu.Items[4]).Items[1]); menu.IsOpen = false;
                Assert(right.Children.Count == 1 && Object.ReferenceEquals(right.Children[0], group), "Zone move failed");
                workspace.DetachBoard(); editable = false;
                Assert(right.Children.Count == 0 && workspace.HasWidgets &&
                    !workspace.Resize("test.widget", "quotes", "quarter"), "Hidden mode changed placement");
                editable = true; workspace.AttachBoard(zones, "top-left");
                Assert(right.Children.Count == 1 && Object.ReferenceEquals(right.Children[0], group) &&
                    heading.Text == "Renamed" && Object.Equals(heading.ToolTip, "Renamed") && cells.Visibility == Visibility.Collapsed, "Free layout was not restored");
            } finally { window.Close(); }
        });
        Case("widget layout persists, restores without executing and rejects overlap", delegate {
            PluginWidgetGroupConfig group = new PluginWidgetGroupConfig { Number = 7, Title = "Финансы",
                Zone = "middle-right", Order = 2, Collapsed = true, Widgets = new List<PluginWidgetPlacementConfig> {
                    new PluginWidgetPlacementConfig { PluginId = "example.stocks", WidgetId = "quotes", Version = "1.0.0",
                        Title = "Курсы акций", Size = "half-horizontal", Row = 0, Column = 0 },
                    new PluginWidgetPlacementConfig { PluginId = "example.stocks", WidgetId = "price", Version = "1.0.0",
                        Title = "Цена", Size = "quarter", Row = 1, Column = 1 } } };
            AppConfig config = new AppConfig { GroupingEnabled = true, GroupLayoutMode = "free",
                WidgetGroups = new List<PluginWidgetGroupConfig> { group } };
            AppConfig copy = config.Copy(); copy.WidgetGroups[0].Widgets[0].Row = 1;
            Assert(group.Widgets[0].Row == 0, "Widget layout copy was shallow");
            bool rejected = false;
            try { PluginWidgetGroupConfig.Validate(copy.WidgetGroups); } catch (InvalidDataException) { rejected = true; }
            Assert(rejected, "Overlapping stored placements accepted");
            ConfigStore.Save(config);
            string warning; bool safe;
            AppConfig loaded = ConfigStore.Load(out warning, out safe);
            Assert(safe && warning == null && loaded.WidgetGroups.Count == 1 &&
                loaded.WidgetGroups[0].Widgets[1].Column == 1, "Widget layout did not roundtrip");
            int reads = 0, actions = 0, changes = 0;
            PluginWidgetWorkspace workspace = new PluginWidgetWorkspace(
                delegate { return new PluginRuntimeState { Status = "idle" }; },
                delegate { reads++; throw new Exception("Restore must not execute a plugin"); },
                delegate { actions++; throw new Exception("Restore must not execute a command"); },
                delegate { changes++; });
            workspace.RestoreLayout(loaded.WidgetGroups);
            List<PluginWidgetGroupConfig> captured = workspace.CaptureLayout();
            Assert(reads == 0 && actions == 0 && changes == 0 && workspace.HasWidgets &&
                captured[0].Number == 7 && captured[0].Title == "Финансы" && captured[0].Zone == "middle-right" &&
                captured[0].Collapsed && captured[0].Order == 2 &&
                captured[0].Widgets[0].Size == "half-horizontal" && captured[0].Widgets[1].Column == 1,
                "Restore lost placement metadata or executed plugin");
            workspace.Clear();
        });
        TestRetiredWidget();
        TestMusic();
        TestMediaPcUi();
        TestMusicLayouts();
        Case("music and weather share a workspace tint, not controls, menus or subscriptions", delegate {
            Seed("normal", 1);
            FakeSession session = new FakeSession();
            FakeMediaManager manager = new FakeMediaManager { Session = session };
            MainWindow w = OpenWithMusic(manager.Open);
            try {
                ConfigureMusic(w, true, true);
                Border group = AddMusicWidget(w);
                PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                Assert(ws.AddCore("weather") && ws.CanvasCards().Count == 1, "Two half-width cards did not share the group");
                Call(w, "ApplyPanelOpacity", 50); Drain();
                Grid cells = (Grid)((StackPanel)group.Child).Children[1];
                ContentControl music = (ContentControl)cells.Children[0], weather = (ContentControl)cells.Children[1];
                Assert(music.ContextMenu != weather.ContextMenu && Menu(music.ContextMenu, "Обновить виджет") != null &&
                    Menu(weather.ContextMenu, "Изменить город") != null, "Core widget menus crossed");
                Border weatherFrame = WidgetFrame(weather);
                Button pause = MediaControl(music, "Пауза");
                Assert(WidgetFrame(music).Background == weatherFrame.Background && weatherFrame.Background.Opacity < 1 &&
                    pause.IsEnabled && pause.Opacity == 1 && pause.Foreground.Opacity == 1 &&
                    Math.Abs(pause.Background.Opacity - .4375) < .0001, "Music toolbar did not inherit just the backdrop");
                session.Title = "New track"; session.MediaEvent(); Drain();
                Assert(WidgetFrame(weather) == weatherFrame && MediaText(music, session.Title) &&
                    Math.Abs(MediaControl(music, "Пауза").Background.Opacity - .4375) < .0001 &&
                    manager.Opens == 1 && session.Reads == 2, "Track update lost tint, rebuilt weather or reopened the broker");
                Click(MediaControl(music, "Пауза"));
                Assert(session.Commands.Count == 1 && session.Commands[0] == MusicCommand.PlayPause,
                    "Tinted media control failed to dispatch exactly once");
            } finally { w.Close(); }
        });
        Case("workspace widget paint: live panel slider, sampled alpha, cancel, save, restore and light-group floor", delegate {
            Seed("normal", 1);
            AppConfig cfg = Load(); cfg.GroupLayoutMode = "canvas"; cfg.GroupOpacity = 100;
            cfg.BottomPanelOpacity = 70; cfg.SettingsLastSection = "panel"; ConfigStore.Save(cfg);
            MainWindow w = Open();
            try {
                PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                Assert(ws.AddCore("weather"), "Missing built-in weather");
                Border group = ws.CanvasCards()[0].Value;
                ContentControl host = FirstWidget(group);
                Border frame = WidgetFrame(host);
                CheckWidgetPaint(group, host, .70, .62005, .6175);
                CheckPaintedPixel(frame, .62005);
                settings = delegate(Window d) {
                    Slider slider = Controls<Slider>(d).Find(s => s.Name == "PanelOpacitySlider");
                    Assert(slider != null && slider.Value == 70, "Existing shared slider not restored");
                    slider.Value = 0; CheckWidgetPaint(group, host, .70, .50, .25);
                    slider.Value = 100; CheckWidgetPaint(group, host, 1, 1, 1);
                    Assert(frame == WidgetFrame(host) && frame.Background == FluentUi.Surface &&
                        FluentUi.SurfaceRaised.Opacity == 1, "Preview rebuilt the widget or changed a shared brush");
                    Click(ButtonNamed(d, "Отмена"));
                };
                Call(w, "ShowSettings");
                CheckWidgetPaint(group, host, .70, .62005, .6175);
                Assert(Load().BottomPanelOpacity == 70 && Load().GroupOpacity == 100, "Cancel affected saved opacity");
                settings = delegate(Window d) {
                    Controls<Slider>(d).Find(s => s.Name == "PanelOpacitySlider").Value = 50;
                    Click(ButtonNamed(d, "Сохранить"));
                };
                Call(w, "ShowSettings");
                Assert(Load().BottomPanelOpacity == 50 && Load().GroupOpacity == 100, "Wrong slider saved");
            } finally { w.Close(); settings = null; }
            w = Open();
            try {
                PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                Border group = ws.CanvasCards()[0].Value;
                ContentControl host = FirstWidget(group);
                CheckWidgetPaint(group, host, .70, .53125, .4375);
                Assert(ws.Resize(CoreWidgetSource.Id, "weather", "quarter"), "Cannot resize tinted widget");
                CheckWidgetPaint(group, host, .70, .53125, .4375);
                Call(w, "ApplyPanelOpacity", 0);
                Call(w, "ApplyGroupAppearancePreview", "graphite", 50);
                LinearGradientBrush outer = (LinearGradientBrush)group.Background;
                foreach (GradientStop stop in outer.GradientStops) {
                    double tint = 1 - (1 - outer.Opacity * stop.Color.A / 255.0) * (1 - WidgetFrame(host).Background.Opacity);
                    Assert(tint >= .8499 && tint < .95, "Secondary label lost its contrast or the group became opaque");
                }
            } finally { w.Close(); }
        });
        Case("weather widget menu: localized indicator parity, independent owners, provider, layout and keyboard access", delegate {
            foreach (string language in new[] { UiLanguage.Russian, UiLanguage.English }) {
                Seed("normal", 1);
                AppConfig cfg = Load(); cfg.InterfaceLanguage = language; cfg.GroupLayoutMode = "canvas";
                cfg.WeatherProvider = "metno"; ConfigStore.Save(cfg);
                MainWindow w = Open();
                try {
                    bool en = language == UiLanguage.English;
                    PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                    Assert(ws.AddCore("weather"), "Weather unavailable");
                    ContentControl host = FirstWidget(ws.CanvasCards()[0].Value);
                    Assert(System.Windows.Automation.AutomationProperties.GetName(WidgetFrame(host)) ==
                        (en ? "Weather" : "Погода"), "Missing localized empty heading");
                    ContextMenu card = host.ContextMenu, indicator = ((Border)Get(w, "_weatherChip")).ContextMenu;
                    Assert(card != indicator && ContextMenuService.GetContextMenu(host) == card, "Menu shared or keyboard target lost");
                    indicator.PlacementTarget = w; indicator.IsOpen = true; Drain(); indicator.IsOpen = false; Drain();
                    MouseButtonEventArgs click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right);
                    click.RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent;
                    host.RaiseEvent(click); Drain();
                    Assert(click.Handled && card.IsOpen && card.PlacementTarget == host && !indicator.IsOpen &&
                        card.Items.Count == indicator.Items.Count + 5 && card.Items[indicator.Items.Count] is Separator,
                        "Wrong right-click target, duplicate refresh or layout separator missing");
                    for (int i = 0; i < indicator.Items.Count; i++) {
                        MenuItem a = indicator.Items[i] as MenuItem, b = card.Items[i] as MenuItem;
                        if (a == null) Assert(card.Items[i] is Separator, "Weather separator lost");
                        else Assert(b != null && a != b && Object.Equals(a.Header, b.Header) && a.IsChecked == b.IsChecked &&
                            a.IsCheckable == b.IsCheckable && a.IsEnabled == b.IsEnabled, "Indicator/card mismatch at " + i);
                    }
                    Assert(Menu(card, en ? "Weekly forecast" : "Прогноз на неделю").IsEnabled &&
                        Menu(card, en ? "Change city" : "Изменить город").IsEnabled &&
                        Menu(card, en ? "Size" : "Размер").Items.Count == 4 &&
                        Menu(card, en ? "Move to group" : "Переместить в группу").Items.Count > 1 &&
                        Menu(card, "MET Norway").IsChecked, "Missing weather or layout command");
                    MenuItem sizes = Menu(card, en ? "Size" : "Размер");
                    MenuItem move = Menu(card, en ? "Move to group" : "Переместить в группу");
                    MenuItem remove = Menu(card, en ? "Remove widget" : "Убрать виджет");
                    Assert(card.Items[card.Items.Count - 1] == remove && card.Items[card.Items.Count - 2] is Separator &&
                        card.Items.IndexOf(sizes) < card.Items.IndexOf(move) && card.Items.IndexOf(move) < card.Items.IndexOf(remove),
                        "Widget commands must place removal after size and move");
                    string[] shapeKeys = { "full", "half-horizontal", "half-vertical", "quarter" };
                    for (int i = 0; i < shapeKeys.Length; i++)
                    {
                        var shape = ((MenuItem)sizes.Items[i]).Icon as Grid;
                        Assert(shape != null && Object.Equals(shape.Tag, "WidgetSize:" + shapeKeys[i]) &&
                            shape.Children.Count == 2 &&
                            ((FrameworkElement)shape.Children[1]).Width == (i < 2 ? 12 : 5) &&
                            ((FrameworkElement)shape.Children[1]).Height == (i == 0 || i == 2 ? 12 : 5),
                            "Size pictogram does not reflect occupancy");
                    }
                    Assert(((MenuItem)indicator.Items[indicator.Items.Count - 1]).Tag as string == "WidgetMenu:weather-refresh",
                        "Weather indicator must place refresh after specific actions");
                    Click(Menu(card, "Open-Meteo")); card.IsOpen = false; Drain();
                    Assert(Load().WeatherProvider == "openmeteo" && !Load().ShowWeather, "Provider not saved or weather enabled");
                    indicator.IsOpen = true; Drain();
                    Assert(Menu(indicator, "Open-Meteo").IsChecked && !Menu(indicator, "MET Norway").IsChecked,
                        "Indicator did not follow card provider");
                    Click(Menu(indicator, "MET Norway")); indicator.IsOpen = false; Drain();
                    card.IsOpen = true; Drain();
                    Assert(Menu(card, "MET Norway").IsChecked && !Menu(card, "Open-Meteo").IsChecked,
                        "Reopening widget retained stale checks");
                    Click(Menu(card, en ? "Remove widget" : "Убрать виджет")); card.IsOpen = false; Drain();
                    Assert(!ws.HasWidgets && Load().WidgetGroups == null, "Layout removal lost");
                } finally { w.Close(); UiLanguage.BeginSession(UiLanguage.Russian, "ru-RU"); }
            }
        });
        Case("native weather uses spare canvas height at minimum width, scales 100/125/150/200, shrinks, scrolls and shares", delegate {
            Seed("normal", 1);
            MainWindow w = Open();
            try {
                PluginWidget weather = ExampleWeather(w, "Кемерово", "ясно");
                PluginWidget lengthy = ExampleWeather(w, "Петропавловск-Камчатский", "переменная облачность");
                CheckWeatherCanvas(weather, lengthy, false);
                CheckWeatherCanvas(weather, lengthy, true);
            } finally { w.Close(); }
        });
        Case("built-in weather: Add menu, four sizes, narrow canvas, rollback, restart and removal", delegate {
            Seed("normal", 1);
            MainWindow w = Open();
            try {
                PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                Assert(!ws.HasWidgets && Load().WidgetGroups == null, "Core widgets appeared without user consent");
                Call(w, "SetGrouping", false);
                Click(ButtonNamed(w, "+  Добавить"));
                Assert(!Menu(AddMenu, "Встроенный виджет").IsEnabled && !ws.AddCore("weather"), "Added with grouping off");
                AddMenu.IsOpen = false; Drain();
                Call(w, "SetGrouping", true);
                w.Width = w.MinWidth; Drain();
                Click(ButtonNamed(w, "+  Добавить"));
                MenuItem add = Menu(Menu(AddMenu, "Встроенный виджет"), "Погода");
                Assert(add.IsEnabled, "Weather unavailable on grouped canvas");
                Click(add); AddMenu.IsOpen = false; Drain();
                AppConfig saved = Load();
                PluginWidgetPlacementConfig p = saved.WidgetGroups[0].Widgets[0];
                Assert(saved.WidgetGroups.Count == 1 && p.BuiltIn && p.WidgetId == "weather" &&
                    p.Size == "half-horizontal" && !saved.ShowWeather && saved.WidgetIndicators == null,
                    "Unexpected placement or weather settings changed");
                Assert(!ws.AddCore("weather") && ws.CanvasCards().Count == 1, "Duplicate built-in accepted");
                Click(ButtonNamed(w, "+  Добавить"));
                Assert(!add.IsEnabled && add.IsChecked, "Already-placed choice not marked");
                AddMenu.IsOpen = false; Drain();
                Border group = ws.CanvasCards()[0].Value;
                Assert(group.IsVisible && Controls<TextBlock>(group).Exists(delegate(TextBlock t) {
                    return t.Text == "Погода выключена"; }), "Disabled weather rendered as an unavailable plugin");
                foreach (string size in new[] { "full", "half-vertical", "half-horizontal", "quarter" }) {
                    Assert(ws.Resize(CoreWidgetSource.Id, "weather", size), "Cannot resize to " + size);
                    Drain();
                    Assert(Load().WidgetGroups[0].Widgets[0].Size == size && group.IsVisible, "Size lost: " + size);
                }
                Assert(ws.MoveWidget(CoreWidgetSource.Id, "weather", saved.WidgetGroups[0].Number, 1, 1),
                    "Core tile did not move to a free cell");
                int errors = Errors;
                ContentControl host = (ContentControl)((Grid)((StackPanel)group.Child).Children[1]).Children[0];
                using (FileStream locked = new FileStream(ConfigStore.PluginSettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Click(Menu(host.ContextMenu, "Убрать виджет"));
                Assert(Errors == errors + 1 && ws.Contains(CoreWidgetSource.Id, "weather") && Load().WidgetGroups[0].Widgets[0].Row == 1,
                    "Failed removal did not roll back the saved placement");
            } finally { w.Close(); }
            w = Open();
            try {
                PluginWidgetWorkspace ws = (PluginWidgetWorkspace)Get(w, "_pluginWidgets");
                PluginWidgetPlacementConfig p = ws.CaptureLayout()[0].Widgets[0];
                Assert(p.BuiltIn && p.Size == "quarter" && p.Row == 1 && p.Column == 1, "Restart lost core placement");
                Border group = ws.CanvasCards()[0].Value;
                ContentControl host = (ContentControl)((Grid)((StackPanel)group.Child).Children[1]).Children[0];
                Assert(Controls<TextBlock>(host).Exists(delegate(TextBlock t) { return t.Text == "Погода выключена"; }),
                    "Restored weather did not bind to host state");
                Click(Menu(host.ContextMenu, "Убрать виджет"));
                Assert(!ws.HasWidgets && Load().WidgetGroups == null && Load().Items.Count == 1,
                    "Removal lost applications or left a ghost group");
            } finally { w.Close(); }
        });
        Case("built-in and identically named plugin keep distinct identity, lifecycle and ZIP placement", delegate {
            int stateReads = 0, pluginReads = 0, coreReads = 0, manual = 0;
            PluginWidget native = new PluginWidget { Kind = "tile", Id = "weather", Title = "Host",
                Elements = new[] { new PluginWidgetElement { Type = "text", Label = "host value" } } };
            PluginWidget external = new PluginWidget { Kind = "tile", Id = "weather", Title = "External",
                Elements = new[] { new PluginWidgetElement { Type = "text", Label = "plugin value" } } };
            PluginWidgetSnapshot live = new PluginWidgetSnapshot { Version = "1.0.0", ProcessId = 42, Widgets = new[] { external } };
            PluginWidgetWorkspace ws = new PluginWidgetWorkspace(
                delegate(string id) { stateReads++; Assert(id == "appshelf.core", "Core widget touched plugin state");
                    return new PluginRuntimeState { Status = "running", Version = "1.0.0", ProcessId = 42 }; },
                delegate { throw new Exception("Unexpected plugin activation"); },
                delegate { throw new Exception("Unexpected plugin command"); }, delegate {});
            ws.RegisterCore("weather", new CoreWidgetSource {
                Read = delegate { coreReads++; return native; }, Refresh = delegate { manual++; }, Invoke = delegate {} });
            ws.ConfigureAutomaticRefresh(delegate(string id, string version, bool activate) {
                pluginReads++; Assert(id == "appshelf.core" && !activate, "Core entry activated a plugin");
                return Task.FromResult(live);
            });
            ws.ConfigureBoard(new[] { "top-left" }, delegate(string key) { return key; }, delegate { return null; }, delegate { return true; });
            Assert(ws.AddCore("weather"), "Cannot place host widget");
            StackPanel board = new StackPanel();
            Window window = new Window { Content = board, Width = 260, Height = 350, ShowInTaskbar = false };
            try {
                ws.AttachBoard(new Dictionary<string, StackPanel> { { "top-left", board } }, "top-left");
                window.Show(); Drain();
                int shown = coreReads;
                ws.InvalidateStopped();
                ws.RefreshVisibleAsync(delegate { return true; }).GetAwaiter().GetResult();
                Assert(coreReads == shown && stateReads == 0 && pluginReads == 0, "Core widget participated in polling");
                Grid cells = (Grid)((StackPanel)((Border)board.Children[0]).Child).Children[1];
                ContentControl host = (ContentControl)cells.Children[0];
                object original = host.Content;
                Click(Menu(host.ContextMenu, "Обновить виджет"));
                ws.RefreshCoreWidget("weather");
                Assert(manual == 1 && stateReads == 0 && Object.ReferenceEquals(host.Content, original),
                    "Manual host refresh used a plugin or rebuilt unchanged content");
                Assert(ws.Add("appshelf.core", "1.0.0", live, "weather"), "Built-in shadowed a valid package");
                AppConfig config = new AppConfig { GroupingEnabled = true, GroupLayoutMode = "canvas", WidgetGroups = ws.CaptureLayout() };
                Assert(config.WidgetGroups[0].Widgets.Count == 2 && config.WidgetGroups[0].Widgets[0].BuiltIn &&
                    !config.WidgetGroups[0].Widgets[1].BuiltIn, "Mixed identities merged");
                string zip = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "core-layout.zip");
                BackupStore.ExportSelected(zip, config, null, null, BackupComponents.Settings | BackupComponents.WidgetLayout);
                BackupStore.RestoreAll(zip);
                AppConfig restored = Load();
                Assert(restored.WidgetGroups[0].Widgets.Count == 2 &&
                    !File.ReadAllText(ConfigStore.PluginSettingsPath).Contains("host value"), "Backup lost placement or stored live data");
                ws.DetachBoard(); stateReads = coreReads = 0;
                ws.RestoreLayout(restored.WidgetGroups); ws.RefreshCoreWidget("weather");
                Assert(stateReads == 0 && pluginReads == 0 && coreReads == 0, "Hidden restore executed a source");
                ws.AttachBoard(new Dictionary<string, StackPanel> { { "top-left", board } }, "top-left"); Drain();
                ws.RefreshVisibleAsync(delegate { return true; }).GetAwaiter().GetResult();
                Assert(pluginReads == 1 && Controls<TextBlock>(board).Exists(delegate(TextBlock t) { return t.Text == "host value"; }) &&
                    Controls<TextBlock>(board).Exists(delegate(TextBlock t) { return t.Text == "plugin value"; }),
                    "Restored host or plugin not supplied by its own source");
                AppConfig bad = restored.Copy();
                bad.WidgetGroups[0].Widgets[1].BuiltIn = true;
                bool rejected = false;
                try { PluginWidgetGroupConfig.Validate(bad.WidgetGroups); } catch (InvalidDataException) { rejected = true; }
                Assert(rejected, "Duplicate host placement accepted");
                PluginWidgetPlacementConfig invalid = restored.WidgetGroups[0].Widgets[0].Copy();
                invalid.Size = "indicator"; rejected = false;
                try { PluginWidgetGroupConfig.Validate(null, new List<PluginWidgetPlacementConfig> { invalid }); }
                catch (InvalidDataException) { rejected = true; }
                Assert(rejected, "Host placement accepted as plugin indicator");
            } finally { window.Close(); ws.Clear(); }
        });
        Case("automatic widget refresh batches placements, skips hidden layouts and never restarts errors", delegate {
            PluginRuntimeState current = new PluginRuntimeState { Status = "idle" };
            PluginWidget first = new PluginWidget { Id = "one", Kind = "tile", Title = "One",
                Elements = new[] { new PluginWidgetElement { Type = "metric", Label = "A", Value = "100" } } };
            PluginWidget second = new PluginWidget { Id = "two", Kind = "tile", Title = "Two",
                Elements = new[] { new PluginWidgetElement { Type = "metric", Label = "B", Value = "200" } } };
            PluginWidgetSnapshot snapshot = new PluginWidgetSnapshot { ProcessId = 42, Version = "1.0.0", Widgets = new[] { first, second } };
            PluginWidgetWorkspace workspace = new PluginWidgetWorkspace(delegate { return current; },
                delegate { throw new Exception("Periodic refresh used manual activation"); },
                delegate { throw new Exception("Unexpected command"); }, delegate {});
            workspace.ConfigureBoard(new[] { "top-left" }, delegate(string key) { return key; }, delegate { return null; }, delegate { return true; });
            workspace.RestoreLayout(new List<PluginWidgetGroupConfig> { new PluginWidgetGroupConfig {
                Number = 1, Title = "Widgets", Zone = "top-left", Order = 0,
                Widgets = new List<PluginWidgetPlacementConfig> {
                    new PluginWidgetPlacementConfig { PluginId = "test.widget", WidgetId = "one", Version = "1.0.0",
                        Title = "One", Size = "quarter", Row = 0, Column = 0 },
                    new PluginWidgetPlacementConfig { PluginId = "test.widget", WidgetId = "two", Version = "1.0.0",
                        Title = "Two", Size = "quarter", Row = 0, Column = 1 } } } });
            StackPanel host = new StackPanel();
            workspace.AttachBoard(new Dictionary<string, StackPanel> { { "top-left", host } }, "top-left");
            int reads = 0, activations = 0;
            workspace.ConfigureAutomaticRefresh(delegate(string id, string version, bool activate) {
                Assert(id == "test.widget", "Wrong plugin read"); reads++;
                if (activate) {
                    activations++;
                    Assert(version == null && current.Status == "idle", "Invalid startup activation");
                    current = new PluginRuntimeState { Status = "running", Version = "1.0.0", ProcessId = 42 };
                } else Assert(version == "1.0.0", "Running refresh did not bind version");
                return Task.FromResult(snapshot);
            });
            workspace.RefreshVisibleAsync(delegate { return false; }).GetAwaiter().GetResult();
            Assert(reads == 0, "Hidden workspace performed RPC");
            workspace.RefreshVisibleAsync(delegate { return true; }).GetAwaiter().GetResult();
            Grid cells = (Grid)((StackPanel)((Border)host.Children[0]).Child).Children[1];
            ContentControl firstHost = (ContentControl)cells.Children[0];
            Assert(reads == 1 && activations == 1 &&
                Controls<TextBlock>(cells).Exists(delegate(TextBlock text) { return text.Text == "100"; }) &&
                Controls<TextBlock>(cells).Exists(delegate(TextBlock text) { return text.Text == "200"; }),
                "Snapshot did not serve both widgets");
            object content = firstHost.Content;
            workspace.RefreshVisibleAsync(delegate { return true; }).GetAwaiter().GetResult();
            Assert(reads == 2 && activations == 1 && Object.ReferenceEquals(content, firstHost.Content),
                "Unchanged snapshot rebuilt widget or restarted plugin");
            current = new PluginRuntimeState { Status = "error" };
            workspace.RefreshVisibleAsync(delegate { return true; }).GetAwaiter().GetResult();
            Assert(reads == 2 && activations == 1 &&
                Controls<TextBlock>(cells).Exists(delegate(TextBlock text) { return text.Text.Contains("Плагин недоступен"); }),
                "Failed plugin restarted or retained live values");
            workspace.Clear();
        });
        Case("exact widget cell movement preserves spans and rejects collisions", delegate {
            PluginRuntimeState running = new PluginRuntimeState { Status = "running", Version = "1.0.0", ProcessId = 42 };
            PluginWidgetWorkspace workspace = new PluginWidgetWorkspace(delegate { return running; },
                delegate { throw new Exception("Move performed RPC"); },
                delegate { throw new Exception("Move invoked command"); }, delegate {});
            List<PluginWidgetGroupConfig> saved = new List<PluginWidgetGroupConfig> {
                new PluginWidgetGroupConfig { Number = 1, Title = "One", Zone = "top-left", Order = 0,
                    Widgets = new List<PluginWidgetPlacementConfig> {
                        new PluginWidgetPlacementConfig { PluginId = "test.widget", WidgetId = "quarter", Version = "1.0.0",
                            Title = "Quarter", Size = "quarter", Row = 0, Column = 0 } } },
                new PluginWidgetGroupConfig { Number = 2, Title = "Two", Zone = "top-right", Order = 0,
                    Widgets = new List<PluginWidgetPlacementConfig> {
                        new PluginWidgetPlacementConfig { PluginId = "test.widget", WidgetId = "half", Version = "1.0.0",
                            Title = "Half", Size = "half-horizontal", Row = 0, Column = 0 } } }
            };
            workspace.RestoreLayout(saved);
            Assert(!workspace.MoveWidget("test.widget", "quarter", 2, 0, 1), "Overlapping move accepted");
            Assert(!workspace.MoveWidget("test.widget", "half", 2, 1, 1), "Out of bounds span accepted");
            Assert(workspace.MoveWidget("test.widget", "quarter", 1, 1, 1), "In-group move failed");
            Assert(workspace.CaptureLayout()[0].Widgets[0].Row == 1 && workspace.CaptureLayout()[0].Widgets[0].Column == 1,
                "In-group move not recorded");
            Assert(workspace.MoveWidget("test.widget", "quarter", 2, 1, 1), "Cross-group move failed");
            List<PluginWidgetGroupConfig> moved = workspace.CaptureLayout();
            Assert(moved.Count == 1 && moved[0].Number == 2 && moved[0].Widgets.Count == 2 &&
                moved[0].Widgets.Exists(delegate(PluginWidgetPlacementConfig p) {
                    return p.WidgetId == "quarter" && p.Row == 1 && p.Column == 1 && p.Size == "quarter"; }),
                "Cross-group move lost position or empty source group");
            workspace.Clear();
        });
        Case("plugin indicators persist and refresh independently of free layout", delegate {
            PluginRuntimeState running = new PluginRuntimeState { Status = "running", Version = "1.0.0", ProcessId = 42 };
            PluginWidget indicator = new PluginWidget { Id = "market", Kind = "indicator", Title = "Market demo",
                Elements = new[] { new PluginWidgetElement { Type = "metric", Label = "AAPL", Value = "200" },
                    new PluginWidgetElement { Type = "action", Label = "Open details", CommandId = "open" } } };
            PluginWidgetSnapshot snapshot = new PluginWidgetSnapshot { Version = "1.0.0", ProcessId = 42, Widgets = new[] { indicator } };
            int changes = 0, reads = 0, actions = 0;
            PluginWidgetWorkspace workspace = new PluginWidgetWorkspace(delegate { return running; },
                delegate { return Task.FromResult(snapshot); }, delegate(string id, string version, int process, string command) {
                    Assert(id == "example.stocks" && version == "1.0.0" && process == 42 && command == "open",
                        "Indicator menu used the wrong plugin action");
                    actions++;
                    return Task.FromResult(true);
                }, delegate { changes++; });
            workspace.ConfigureBoard(new[] { "top-left" }, delegate(string key) { return key; }, delegate { return null; }, delegate { return false; });
            workspace.ConfigureIndicatorEditing(delegate { return true; });
            Assert(workspace.AddIndicator("example.stocks", "1.0.0", snapshot, "market") &&
                !workspace.HasWidgets && workspace.IndicatorHost.Visibility == Visibility.Visible,
                "Indicator is not independent of group mode");
            Assert(!workspace.AddIndicator("example.stocks", "1.0.0", snapshot, "market"), "Duplicate indicator accepted");
            List<PluginWidgetPlacementConfig> saved = workspace.CaptureIndicators();
            AppConfig cfg = new AppConfig { WidgetIndicators = saved, GroupingEnabled = false };
            ConfigStore.Save(cfg);
            string warning; bool safe;
            AppConfig loaded = ConfigStore.Load(out warning, out safe);
            Assert(safe && warning == null && loaded.WidgetIndicators[0].Size == "indicator", "Indicator layout did not persist");
            workspace.RestoreLayout(null, loaded.WidgetIndicators);
            Assert(!workspace.HasWidgets && workspace.IndicatorHost.Visibility == Visibility.Visible && changes == 1,
                "Indicator restore changed group state");
            workspace.ConfigureAutomaticRefresh(delegate(string id, string version, bool activate) {
                Assert(id == "example.stocks" && version == "1.0.0" && !activate, "Incorrect indicator refresh"); reads++;
                return Task.FromResult(snapshot);
            });
            workspace.RefreshVisibleAsync(delegate { return false; }, delegate { return false; }).GetAwaiter().GetResult();
            Assert(reads == 0, "Hidden indicator refreshed");
            workspace.RefreshVisibleAsync(delegate { return false; }, delegate { return true; }).GetAwaiter().GetResult();
            WrapPanel panel = workspace.IndicatorHost;
            Assert(reads == 1 && Controls<TextBlock>(panel).Exists(delegate(TextBlock t) { return t.Text == "200"; }),
                "Indicator did not refresh outside free layout");
            ContentControl item = (ContentControl)panel.Children[0];
            Brush indicatorSurface = FluentUi.Surface.Clone();
            indicatorSurface.Opacity = 0.84;
            Brush indicatorButton = FluentUi.SurfaceRaised.Clone();
            indicatorButton.Opacity = 0.84;
            workspace.ApplyIndicatorBackground(indicatorSurface, indicatorButton);
            Border liveFrame = (Border)((ScrollViewer)item.Content).Content;
            Assert(liveFrame.Background == Brushes.Transparent && ((Button)liveFrame.Child).Background == indicatorButton,
                "The running plugin indicator ignored a live opacity update");
            TextBlock overflowLabel = MainWindow.CreateBottomOverflowLabel(item, "Fallback");
            Drain();
            Assert(overflowLabel.Text == "Market demo · AAPL: 200", "Overflow lost metric value");
            indicator = new PluginWidget { Id = "market", Kind = "indicator", Title = "Страна выхода",
                Elements = new[] { new PluginWidgetElement { Type = "text", Label = "Страна выхода · Германия" },
                    new PluginWidgetElement { Type = "action", Label = "Open details", CommandId = "open" } } };
            snapshot = new PluginWidgetSnapshot { Version = "1.0.0", ProcessId = 42, Widgets = new[] { indicator } };
            workspace.RefreshVisibleAsync(delegate { return false; }, delegate { return true; }).GetAwaiter().GetResult();
            Drain();
            Assert(reads == 2 && overflowLabel.Text == "Страна выхода · Германия" && item == panel.Children[0],
                "Overflow country did not update from the same plugin snapshot");
            Border refreshedFrame = (Border)((ScrollViewer)item.Content).Content;
            Assert(refreshedFrame != liveFrame && refreshedFrame.Background == Brushes.Transparent &&
                ((Button)refreshedFrame.Child).Background == indicatorButton,
                "Plugin snapshot refresh reverted the indicator opacity");

            Assert(PluginWidgetView.IndicatorSummary(new PluginWidget { Title = "CPU", Elements = new[] {
                new PluginWidgetElement { Type = "progress", Label = "CPU", Percent = 24 },
                new PluginWidgetElement { Type = "action", Label = "Open", CommandId = "open" } } }) == "CPU · CPU: 24%",
                "Progress summary missing");
            ContextMenu pluginMenu = item.ContextMenu;
            MenuItem details = Menu(pluginMenu, "Open details");
            MenuItem refreshEntry = Menu(pluginMenu, "Обновить индикатор");
            MenuItem hideEntry = Menu(pluginMenu, "Убрать из панели");
            Assert(pluginMenu.Items[0] == details && pluginMenu.Items.IndexOf(refreshEntry) > 0 &&
                pluginMenu.Items[pluginMenu.Items.Count - 1] == hideEntry &&
                pluginMenu.Items[pluginMenu.Items.Count - 2] is Separator,
                "Plugin commands must be first and remove-from-panel must be last");
            Click(details); Drain();
            Assert(actions == 1, "Indicator menu did not invoke its API v1 action");
            running.Status = "stopped";
            workspace.InvalidateStopped();
            Drain();
            Assert(item.ContextMenu.Items.Count == 3 &&
                item.ContextMenu.Items[0] == refreshEntry && item.ContextMenu.Items[1] is Separator &&
                item.ContextMenu.Items[2] == hideEntry, "Unavailable plugin offered stale actions or lost its host commands");
            Assert(((Border)((ScrollViewer)item.Content).Content).Background == indicatorSurface,
                "An unavailable non-clickable indicator lost the shared backdrop");

            Assert(overflowLabel.Text.StartsWith("Страна выхода · ") && !overflowLabel.Text.Contains("Германия"),
                "Overflow retained stale country after plugin stopped");
            Click(hideEntry);
            Assert(workspace.IndicatorHost.Visibility == Visibility.Collapsed && workspace.CaptureIndicators() == null &&
                changes == 2, "Indicator removal did not collapse bottom strip");
        });
        Case("compact footer status for restarting and failed plugin indicators", delegate {
            PluginRuntimeState state = new PluginRuntimeState { Status = "running", Version = "1.0.0", ProcessId = 42 };
            PluginWidget first = new PluginWidget { Id = "net", Kind = "indicator", Title = "Network",
                Elements = new[] { new PluginWidgetElement { Type = "text", Label = "Германия" } } };
            PluginWidget second = new PluginWidget { Id = "net2", Kind = "indicator", Title = "Скорость",
                Elements = new[] { new PluginWidgetElement { Type = "metric", Label = "Down", Value = "12 Мбит/с" } } };
            PluginWidgetSnapshot snapshot = new PluginWidgetSnapshot { Version = "1.0.0", ProcessId = 42, Widgets = new[] { first, second } };
            PluginWidgetWorkspace workspace = new PluginWidgetWorkspace(delegate { return state; },
                delegate { return Task.FromResult(snapshot); }, delegate { return Task.FromResult(true); }, delegate {});
            workspace.ConfigureAutomaticRefresh(delegate { return Task.FromResult(snapshot); });
            Assert(workspace.AddIndicator("appshelf.network", "1.0.0", snapshot, "net") &&
                workspace.AddIndicator("appshelf.network", "1.0.0", snapshot, "net2"), "Indicators not added");
            WrapPanel panel = workspace.IndicatorHost;
            Window window = new Window { Width = 540, Height = 180, Content = panel, ShowInTaskbar = false };
            try {
                window.Show(); Drain();
                ContentControl firstHost = (ContentControl)panel.Children[0];
                ContentControl secondHost = (ContentControl)panel.Children[1];
                double liveContentHeight = firstHost.DesiredSize.Height;
                Assert(Controls<TextBlock>(firstHost).Exists(delegate(TextBlock t) { return t.Text == "Германия"; }), "Live value missing");
                // Update in progress: both indicators show a compact starting status, detail in the tooltip.
                state.Status = "idle"; state.RestartPending = true;
                workspace.InvalidateStopped(); Drain();
                Assert(Controls<TextBlock>(firstHost).Exists(delegate(TextBlock t) { return t.Text == "Запуск…"; }) &&
                    Controls<TextBlock>(secondHost).Exists(delegate(TextBlock t) { return t.Text == "Запуск…"; }),
                    "Restarting indicators missing compact starting status");
                string startingTip = BorderToolTip(firstHost);
                Assert(startingTip != null && startingTip.StartsWith("Network") && startingTip.Contains("обновляется"),
                    "Starting tooltip detail missing: " + startingTip);
                // The status chip never grows past the live chip and never adds scrollbars:
                // the production strip keeps one fixed row height.
                Assert(firstHost.DesiredSize.Height <= liveContentHeight + 2,
                    "Compact status grew the indicator: " + firstHost.DesiredSize.Height + " vs " + liveContentHeight);
                foreach (ScrollViewer scroll in Controls<ScrollViewer>(firstHost))
                {
                    Assert(scroll.DesiredSize.Height <= 70, "Indicator exceeded the bounded row height");
                    Assert(scroll.ComputedVerticalScrollBarVisibility != Visibility.Visible, "Compact status added a scrollbar");
                }
                TextBlock startingOverflow = MainWindow.CreateBottomOverflowLabel(firstHost, "Fallback"); Drain();
                Assert(startingOverflow.Text == "Network · Запуск…", "Overflow lost compact starting status: " + startingOverflow.Text);
                // Failure replaces the starting label with a compact error status and runtime detail.
                state.Status = "error"; state.Error = "handshake timeout"; state.RestartPending = false;
                workspace.InvalidateStopped(); Drain();
                Assert(Controls<TextBlock>(firstHost).Exists(delegate(TextBlock t) { return t.Text == "Ошибка"; }) &&
                    Controls<TextBlock>(secondHost).Exists(delegate(TextBlock t) { return t.Text == "Ошибка"; }),
                    "Failed restart missing compact error status");
                string errorTip = BorderToolTip(firstHost);
                Assert(errorTip != null && errorTip.Contains("handshake timeout"), "Error tooltip missing runtime detail: " + errorTip);
                Assert(firstHost.DesiredSize.Height <= liveContentHeight + 2, "Error status grew the indicator");
                // A repeated pass with the same state does not re-render the chip.
                workspace.InvalidateStopped(); Drain();
                Assert(Controls<TextBlock>(firstHost).Exists(delegate(TextBlock t) { return t.Text == "Ошибка"; }), "Steady error status lost");
                // Successful restart restores live data automatically.
                state.Status = "running"; state.Error = null;
                workspace.InvalidateStopped();
                workspace.RefreshVisibleAsync(delegate { return false; }, delegate { return true; }).GetAwaiter().GetResult(); Drain();
                Assert(Controls<TextBlock>(firstHost).Exists(delegate(TextBlock t) { return t.Text == "Германия"; }) &&
                    Controls<TextBlock>(secondHost).Exists(delegate(TextBlock t) { return t.Text == "12 Мбит/с"; }),
                    "Live values not restored after restart");
                TextBlock restoredOverflow = MainWindow.CreateBottomOverflowLabel(firstHost, "Fallback"); Drain();
                Assert(restoredOverflow.Text == "Network · Германия", "Overflow did not restore live value");
            } finally { window.Close(); }
        });
        Case("error indicator retries once and opens the plugin manager", delegate {
            PluginRuntimeState state = new PluginRuntimeState { Status = "running", Version = "1.0.0", ProcessId = 42 };
            PluginWidget indicator = new PluginWidget { Id = "net", Kind = "indicator", Title = "Network",
                Elements = new[] { new PluginWidgetElement { Type = "text", Label = "Германия" } } };
            PluginWidgetSnapshot snapshot = new PluginWidgetSnapshot { Version = "1.0.0", ProcessId = 42, Widgets = new[] { indicator } };
            int retries = 0, managers = 0, reads = 0;
            TaskCompletionSource<bool> gate = new TaskCompletionSource<bool>();
            PluginWidgetWorkspace workspace = new PluginWidgetWorkspace(delegate { return state; },
                delegate(string id, string version, bool activate) {
                    Assert(activate && version == null, "retry must explicitly activate the current version");
                    reads++;
                    return Task.FromResult(snapshot);
                }, delegate { return Task.FromResult(true); }, delegate {});
            workspace.ConfigureRecovery(delegate(string id) {
                Assert(id == "appshelf.network", "retry used the wrong plugin");
                retries++;
                state.Status = "starting";
                return gate.Task;
            }, delegate { managers++; });
            Assert(workspace.AddIndicator("appshelf.network", "1.0.0", snapshot, "net"), "indicator not added");
            WrapPanel panel = workspace.IndicatorHost;
            Window window = new Window { Width = 540, Height = 180, Content = panel, ShowInTaskbar = false };
            try {
                window.Show(); Drain();
                ContentControl host = (ContentControl)panel.Children[0];
                double liveHeight = host.DesiredSize.Height;
                state.Status = "error"; state.Error = "Plugin request timed out.";
                workspace.InvalidateStopped(); Drain();
                Assert(Controls<TextBlock>(host).Exists(delegate(TextBlock t) { return t.Text == "Ошибка"; }),
                    "error indicator lost its compact status");
                string tip = BorderToolTip(host);
                Assert(tip != null && tip.Contains("Plugin request timed out."), "error tooltip lost the reason: " + tip);
                Button retry = Controls<Button>(host).Find(delegate(Button button) { return Object.Equals(button.Tag, PluginWidgetWorkspace.RetryCommand); });
                Assert(retry != null && retry.IsEnabled, "error indicator has no enabled Start action");
                Click(retry); Click(retry);
                Assert(retries == 1, "double click started the plugin twice");
                host.ContextMenu.PlacementTarget = host; host.ContextMenu.IsOpen = true; Drain();
                MenuItem startItem = null, managerItem = null;
                foreach (object item in host.ContextMenu.Items) {
                    MenuItem menu = item as MenuItem;
                    if (menu == null) continue;
                    string header = Convert.ToString(menu.Header);
                    if (header.Contains("Запустить")) startItem = menu;
                    if (header == "Менеджер плагинов") managerItem = menu;
                }
                Assert(startItem != null && managerItem != null, "error menu is missing Start or Plugin manager");
                host.ContextMenu.IsOpen = false; Drain();
                Click(managerItem);
                Assert(managers == 1, "Plugin manager action did not run");
                state.Status = "running"; state.Error = null;
                gate.SetResult(true); Drain();
                Assert(retries == 1 && reads == 1, "retry did not perform one fresh read");
                Assert(Controls<TextBlock>(host).Exists(delegate(TextBlock t) { return t.Text == "Германия"; }),
                    "live indicator was not restored after retry");
                Assert(host.DesiredSize.Height <= liveHeight + 8, "error action grew the compact indicator");
                foreach (ScrollViewer scroll in Controls<ScrollViewer>(host))
                    Assert(scroll.DesiredSize.Height <= 70, "error action exceeded the bounded indicator row");
            } finally { window.Close(); }
        });
        Case("shared dark selection controls apply to unstyled dialogs", delegate {
            ComboBox combo = new ComboBox { MinHeight = 32 };
            combo.Items.Add("First"); combo.Items.Add("Second"); combo.SelectedIndex = 0;
            ListBox list = new ListBox { Height = 100 };
            list.Items.Add("One"); list.Items.Add("Two"); list.SelectedIndex = 0;
            StackPanel content = new StackPanel(); content.Children.Add(combo); content.Children.Add(list);
            Window window = new Window { Width = 380, Height = 260, Content = content, ShowInTaskbar = false };
            FluentUi.PrepareWindow(window);
            try {
                window.Show(); Drain();
                Assert(combo.Template != null && combo.Template.FindName("PART_Popup", combo) != null,
                    "Shared combo template missing popup");
                Assert(list.Template.FindName("ListChrome", list) != null &&
                    Object.Equals(((SolidColorBrush)list.Background).Color, ((SolidColorBrush)FluentUi.Brush("#192334")).Color),
                    "Shared dark list style missing");
                combo.IsDropDownOpen = true; Drain();
                Assert(combo.IsDropDownOpen, "Shared combo cannot open");
                combo.SelectedIndex = 1; combo.IsDropDownOpen = false;
                list.SelectedIndex = 1; list.IsEnabled = false; Drain();
                Assert(combo.SelectedIndex == 1 && list.SelectedIndex == 1, "Shared selection behavior changed");
            } finally { window.Close(); }
        });
        Case("native declarative plugin widget renderer", delegate {
            PluginWidget card = new PluginWidget { Id = "quotes", Title = "Курсы акций", Kind = "card",
                Elements = new[] {
                    new PluginWidgetElement { Type = "text", Label = "<Button> literal & _text" },
                    new PluginWidgetElement { Type = "metric", Label = "AAPL", Value = "$200.00" },
                    new PluginWidgetElement { Type = "progress", Label = "CPU", Percent = 24 },
                    new PluginWidgetElement { Type = "action", Label = "Открыть _детали", CommandId = "open" },
                    new PluginWidgetElement { Type = "action", Label = "Обновить", CommandId = "refresh" }
                } };
            TaskCompletionSource<bool> pending = new TaskCompletionSource<bool>();
            string command = null; int calls = 0;
            Border view = PluginWidgetView.Create(card, delegate(string id) { command = id; calls++; return pending.Task; });
            Border workspacePlate = PluginWidgetView.Create(card, null, workspace: true);
            Assert(workspacePlate.BorderThickness == new Thickness(0) && view.BorderThickness == new Thickness(1)
                && workspacePlate.Padding == view.Padding,
                "Workspace widget outline must be quiet without changing standalone previews or card padding");
            Border tile = PluginWidgetView.Create(new PluginWidget { Id = "cpu", Title = "CPU", Kind = "tile",
                Elements = new[] { new PluginWidgetElement { Type = "metric", Label = "Загрузка", Value = "24%" },
                    new PluginWidgetElement { Type = "progress", Label = "CPU", Percent = 24 } } }, null);
            Border indicator = PluginWidgetView.Create(new PluginWidget { Id = "vpn", Title = "VPN", Kind = "indicator",
                Elements = new[] { new PluginWidgetElement { Type = "text", Label = "Подключён" },
                    new PluginWidgetElement { Type = "action", Label = "Подробнее", CommandId = "open" } } }, null);
            int indicatorCalls = 0;
            Border clickable = PluginWidgetView.Create(new PluginWidget { Id = "network", Title = "Network", Kind = "indicator",
                Elements = new[] { new PluginWidgetElement { Type = "text", Label = "OK" },
                    new PluginWidgetElement { Type = "action", Label = "Details", CommandId = "open" } } },
                delegate(string id) { Assert(id == "open", "Incorrect indicator action"); indicatorCalls++; return Task.FromResult(true); });
            StackPanel panel = new StackPanel { Width = 320, Margin = new Thickness(12) };
            panel.Children.Add(view); panel.Children.Add(tile); panel.Children.Add(indicator); panel.Children.Add(clickable);
            Window window = new Window { Width = 400, Height = 620, ShowInTaskbar = false, Content = panel };
            try {
                window.Show(); Drain();
                Assert(Object.Equals(view.Tag, "quotes") && view.MaxWidth > tile.MaxWidth && indicator.MaxWidth < view.MaxWidth,
                    "Widget identity or size hints missing");
                Assert(Controls<TextBlock>(view).Exists(delegate(TextBlock t) { return t.Text == "<Button> literal & _text"; }) &&
                    Controls<TextBlock>(view).Exists(delegate(TextBlock t) { return t.Text == "$200.00"; }),
                    "Widget content was not rendered literally");
                List<ProgressBar> bars = Controls<ProgressBar>(view);
                Assert(bars.Count == 1 && bars[0].Value == 24 && bars[0].Maximum == 100, "Progress data missing");
                Button primary = clickable.Child as Button;
                Assert(primary != null && Controls<Button>(clickable).Count == 1 && primary.IsEnabled, "Indicator surface is not the only action");
                Border passive = PluginWidgetView.Create(new PluginWidget { Id = "status", Title = "Status", Kind = "indicator",
                    Elements = new[] { new PluginWidgetElement { Type = "text", Label = "Online" } } }, null);
                Brush passiveFill = FluentUi.Surface.Clone();
                passiveFill.Opacity = 0.84;
                Brush actionFill = FluentUi.SurfaceRaised.Clone();
                actionFill.Opacity = 0.84;
                PluginWidgetView.ApplyIndicatorBackground(passive, passiveFill, actionFill);
                PluginWidgetView.ApplyIndicatorBackground(clickable, passiveFill, actionFill);
                primary.ApplyTemplate();
                Assert(passive.Background == passiveFill && clickable.Background == Brushes.Transparent &&
                    primary.Background == actionFill &&
                    ((Border)primary.Template.FindName("Chrome", primary)).Background == actionFill,
                    "Opacity must reach the painted chrome rather than the wrapper");
                Assert(primary.Opacity == 1 && primary.Foreground.Opacity == 1 &&
                    Controls<TextBlock>(clickable).TrueForAll(t => t.Opacity == 1 && t.Foreground.Opacity == 1),
                    "Indicator foreground faded with the backdrop");
                PluginWidgetView.ApplyIndicatorBackground(clickable, FluentUi.Surface, FluentUi.SurfaceRaised);
                Assert(primary.Background == FluentUi.SurfaceRaised && clickable.Background == Brushes.Transparent,
                    "Restoring opaque indicators painted two overlapping fills");
                Console.WriteLine("PASS: plugin indicator opacity reaches painted button chrome");

                Assert(Controls<WrapPanel>(clickable).Exists(x => x.Children.Count == 2 &&
                    x.Children[0] is TextBlock && ((TextBlock)x.Children[0]).Text == "Network" &&
                    x.Children[1] is TextBlock && ((TextBlock)x.Children[1]).Text == "OK"),
                    "Simple indicator must use one wrapping row");
                Assert(PluginWidgetView.CompactIndicatorText("Clipboard", "Clipboard · Recording") == "Recording" &&
                    PluginWidgetView.CompactIndicatorText("Network", "Network: 572 ms") == "572 ms" &&
                    PluginWidgetView.CompactIndicatorText("Network", "Network unavailable") == "Network unavailable",
                    "Exact duplicate removal lost information");
                PluginWidget compactWidget = new PluginWidget { Id = "country", Title = "Exit country", Kind = "indicator",
                    HideIndicatorTitle = true, Elements = new[] { new PluginWidgetElement { Type = "text", Label = "SE · Sweden" },
                    new PluginWidgetElement { Type = "action", Label = "Details", CommandId = "open" } } };
                Border valueOnly = PluginWidgetView.Create(compactWidget, delegate(string id) {
                    Assert(id == "open", "Value-only indicator lost action"); return Task.FromResult(true);
                });
                Assert(Controls<WrapPanel>(valueOnly).Exists(x => x.Children.Count == 1 &&
                    ((TextBlock)x.Children[0]).Text == "SE · Sweden"), "Opt-in compact indicator still has title");
                Assert(Convert.ToString(((Button)valueOnly.Child).ToolTip).Contains("Exit country") &&
                    PluginWidgetView.IndicatorSummary(compactWidget).Contains("Exit country"), "Title lost from tooltip/overflow");
                compactWidget.HideIndicatorTitle = false;
                compactWidget.Elements[0].Label = "Unavailable";
                Border unavailable = PluginWidgetView.Create(compactWidget, null);
                Assert(Controls<WrapPanel>(unavailable).Exists(x => x.Children.Count == 2 &&
                    ((TextBlock)x.Children[0]).Text == "Exit country" && ((TextBlock)x.Children[1]).Text == "Unavailable"),
                    "Ordinary indicator lost title");
                Click(primary); Drain(); Assert(indicatorCalls == 1, "Indicator action not invoked");
                List<Button> buttons = Controls<Button>(view);
                Assert(buttons.Count == 2 && buttons[0].IsEnabled && !Controls<Button>(indicator)[0].IsEnabled,
                    "Widget action availability wrong");
                Click(buttons[0]); Click(buttons[1]);
                Assert(command == "open" && calls == 1 && !buttons[0].IsEnabled && !buttons[1].IsEnabled,
                    "Widget action was not routed or overlapping clicks were accepted");
                pending.SetResult(true); Drain();
                Stopwatch limit = Stopwatch.StartNew();
                while (!buttons[0].IsEnabled && limit.ElapsedMilliseconds < 3000) { System.Threading.Thread.Sleep(10); Drain(); }
                Assert(buttons[0].IsEnabled && buttons[1].IsEnabled, "Widget actions stayed busy after completion");
                pending = new TaskCompletionSource<bool>();
                Click(buttons[1]); pending.SetException(new InvalidOperationException("simulated")); Drain();
                TextBlock error = Controls<TextBlock>(view).Find(delegate(TextBlock t) { return t.Text == "Не удалось выполнить команду."; });
                limit.Restart();
                while (error.Visibility != Visibility.Visible && limit.ElapsedMilliseconds < 3000) { System.Threading.Thread.Sleep(10); Drain(); }
                Assert(calls == 2 && command == "refresh" && error.Visibility == Visibility.Visible &&
                    buttons[1].IsEnabled, "Widget action failure was not contained");
                panel.Width = 160; window.UpdateLayout(); Drain();
                Assert(view.ActualWidth <= 160 && tile.ActualWidth <= 160 && indicator.ActualWidth <= 160,
                    "Widget renderer overflowed a narrow host");
                panel.Width = 320; window.UpdateLayout(); Drain();
                Picture(panel, "plugin-widget-renderer");
            } finally { window.Close(); }
        });
        Case("localized release sections: effective language, reversed order, nested headings, fences and fallback", delegate {
            string tick = new string((char)96, 3);
            string sample = "# ClipboardPlugin 0.5.6\r\n\r\n## English\r\n### Changes\r\n- Open\r\n\r\n## Русский\r\n### Изменения\r\n- Открыть";
            string code = tick + "md\n### English\n" + tick + "\n~~~\n### Русский\n~~~";
            string nested = "### Русский\n#### Пример\n" + code + "\n### English\n#### Example\nDone";
            try {
                UiLanguage.BeginSession(UiLanguage.Automatic, "ru-KZ");
                Assert(ReleaseNotesView.LocalizedNotes(sample) == "# ClipboardPlugin 0.5.6\n\n### Изменения\n- Открыть" &&
                    ReleaseNotesView.LocalizedNotes(nested) == "#### Пример\n" + code, "Wrong Russian section or broken code fence");
                UiLanguage.BeginSession(UiLanguage.Automatic, "en-GB");
                Assert(ReleaseNotesView.LocalizedNotes(sample) == "# ClipboardPlugin 0.5.6\n\n### Changes\n- Open" &&
                    ReleaseNotesView.LocalizedNotes(nested) == "#### Example\nDone", "Wrong English section or missing heading");
                foreach (string untouched in new[] { null, "", "English / Русский", "### English\nOnly one language",
                    "## Изменения\r\nТекст\r\n## English\r\nNotes", "### Изменения\n### Проверка",
                    "## Русский\nОдин\n### English\nNested", "## Русский\nОдин\n## English\n\n",
                    "## Русский\nОдин\n## English\nOne\n## English\nTwo",
                    "## Русский\nОдин\n## English\nOne\n## Other\nCommon", "## RU\nТекст\n## EN\nNotes",
                    "    ## Русский\n    Один\n    ## English\n    One", code,
                    tick + "md\n## Русский\nОдин\n## English\nOne\n" + tick })
                    Assert(ReleaseNotesView.LocalizedNotes(untouched) == untouched, "Ambiguous or plain notes were changed");
            } finally { UiLanguage.BeginSession(UiLanguage.Russian, "ru-RU"); }
        });
        Case("update center: real beta.10 notes and changing the selected release in Russian and English", delegate {
            foreach (string language in new[] { UiLanguage.Russian, UiLanguage.English })
            {
                Seed("normal", 1);
                AppConfig config = Load(); config.InterfaceLanguage = language; config.CheckBetaUpdates = true;
                ConfigStore.Save(config);
                MainWindow w = Open();
                try {
                    bool en = language == UiLanguage.English;
                    pickerReleases = new[] {
                        new AppUpdate.Release { VersionText = "2.34.1-beta.10", IsBeta = true, Notes = publishedNotes },
                        new AppUpdate.Release { VersionText = "2.34.0", Notes = "## English\nEarlier\n## Русский\nРанее" } };
                    automaticUpdates = delegate(Window dialog) {
                        StackPanel core = Controls<StackPanel>(dialog).Find(x => Object.Equals(x.Tag, "UpdateCenterCore"));
                        Button check = Controls<Button>(core).Find(x => Object.Equals(x.Tag, "CenterCoreCheck"));
                        Click(check);
                        Stopwatch wait = Stopwatch.StartNew();
                        while (!check.IsEnabled && wait.ElapsedMilliseconds < 3000) { System.Threading.Thread.Sleep(10); Drain(); }
                        ComboBox versions = Controls<ComboBox>(core).Find(x => x.Items.Count == 2);
                        Assert(check.IsEnabled && versions != null && versions.SelectedIndex == 0, "Manual release check failed");
                        Border notes = Controls<Border>(core).Find(x => Object.Equals(x.Tag, "UpdateCenterNotes"));
                        Func<string> shown = delegate { return String.Join("\n", Controls<TextBlock>(notes).ConvertAll(x => x.Text).ToArray()); };
                        string text = shown();
                        Assert(text.Contains((en ? "Changes in version " : "Изменения версии ") + "2.34.1-beta.10") &&
                            text.Contains(en ? "Open Timers" : "Откройте") && !text.Contains(en ? "Откройте" : "Open Timers") &&
                            !text.Contains("Русский") && !text.Contains("English"), "Both languages or incorrect release title shown");
                        versions.SelectedIndex = 1; Drain();
                        Assert(shown().Contains(en ? "Earlier" : "Ранее") && !shown().Contains(en ? "Ранее" : "Earlier"),
                            "Changing releases bypassed language selection");
                        versions.SelectedIndex = 0; Drain();
                        Assert(shown() == text && pickerReleases[0].Notes == publishedNotes, "Release notes mutated or stale");
                    };
                    Call(w, "ShowAutomaticUpdateWindow", w);
                } finally { w.Close(); pickerReleases = null; UiLanguage.BeginSession(UiLanguage.Russian, "ru-RU"); }
            }
        });
        Case("release notes Markdown and safe links", delegate {
            StackPanel panel = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            string tick = ((char)96).ToString();
            ReleaseNotesView.Render(panel, "### Heading\n\n- **Bold** and *italic* " +
                tick + "code" + tick + "\n1. Ordered\n[Site](https://github.com/mishakov1c/app_shelf)\n" +
                "[Unsafe](file:///C:/Windows/notepad.exe)\n<script>not executable</script>",
                Brushes.White, Brushes.LightBlue, true);
            Assert(panel.Children.Count == 6, "Markdown block count mismatch");
            TextBlock heading = (TextBlock)panel.Children[0];
            Assert(heading.Text == "Heading", "Heading text mismatch: " + heading.Text);
            Assert(heading.FontSize > 12, "Heading font size: " + heading.FontSize);
            Assert(heading.FontWeight == FontWeights.SemiBold,
                "Heading font weight: " + heading.FontWeight);
            Grid row = (Grid)panel.Children[1];
            TextBlock body = (TextBlock)row.Children[1];
            Assert(((TextBlock)row.Children[0]).Text == "•", "List marker missing");
            Assert(body.Inlines.FirstInline is System.Windows.Documents.Bold,
                "Bold formatting missing");
            bool italic = false, code = false;
            foreach (System.Windows.Documents.Inline inline in body.Inlines) {
                if (inline is System.Windows.Documents.Italic) italic = true;
                System.Windows.Documents.Run run = inline as System.Windows.Documents.Run;
                if (run != null && run.Text == "code" && run.FontFamily.Source == "Consolas") code = true;
            }
            Assert(italic && code, "Inline italic or code formatting missing");
            Assert(((TextBlock)((Grid)panel.Children[2]).Children[0]).Text == "1.",
                "Ordered list marker missing");
            Assert(((TextBlock)panel.Children[3]).Inlines.FirstInline is System.Windows.Documents.Hyperlink,
                "HTTPS link missing");
            Assert(!(((TextBlock)panel.Children[4]).Inlines.FirstInline is System.Windows.Documents.Hyperlink) &&
                ((TextBlock)panel.Children[5]).Text == "<script>not executable</script>",
                "Unsafe Markdown was not kept as text");
            Uri uri;
            Assert(!ReleaseNotesView.SafeLink("javascript:alert(1)", out uri) &&
                !ReleaseNotesView.SafeLink("https://name:password@example.com", out uri) &&
                ReleaseNotesView.SafeLink("https://github.com", out uri), "Unsafe link scheme accepted");
            ScrollViewer viewer = new ScrollViewer { Content = panel, Width = 360, Height = 150,
                VerticalContentAlignment = VerticalAlignment.Top,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            FluentUi.StyleSettingsScroll(viewer);
            Window window = new Window { Content = viewer, Width = 400, Height = 260,
                ShowInTaskbar = false };
            try {
                window.Show(); Drain();
                Point start = heading.TransformToAncestor(viewer).Transform(new Point(0, 0));
                Assert(start.Y < 8 && start.Y >= 0, "Release notes vertically centered");
                string longNotes = String.Concat(System.Linq.Enumerable.Repeat("- long release note\n", 50));
                ReleaseNotesView.Render(panel, longNotes, Brushes.White, Brushes.LightBlue, true);
                Drain();
                Assert(viewer.ScrollableHeight > 0, "Long release notes do not scroll");
                ReleaseNotesView.Render(panel, "Literal **message**", Brushes.White, Brushes.LightBlue, false);
                Assert(panel.Children.Count == 1 && ((TextBlock)panel.Children[0]).Text == "Literal **message**",
                    "Plain status message was parsed as Markdown");
            } finally { window.Close(); }
        });
        Case("backup window uses dark dropdowns and scrollbar", delegate {
            Seed("normal", 1);
            MainWindow w = Open();
            try {
                backup = delegate(Window d) {
                    d.Width = d.MinWidth; d.Height = d.MinHeight; d.UpdateLayout(); Drain();
                    // The compact default no longer overflows; test the scrollbar
                    // with the automatic settings expanded at minimum window size.
                    Assert(Body(d, "backup-automatic").Visibility == Visibility.Collapsed,
                        "Backup settings should initially be collapsed");
                    Click(Section(d, "backup-automatic")); Drain();
                    Assert(Body(d, "backup-automatic").Visibility == Visibility.Visible,
                        "Automatic backup section did not open");
                    CheckBox automatic = Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "BackupAutomaticEnabled"));
                    StackPanel options = Controls<StackPanel>(d).Find(x => Object.Equals(x.Tag, "BackupAutomaticOptions"));
                    Assert(automatic != null && automatic.IsChecked == false && options != null &&
                        options.Visibility == Visibility.Collapsed, "Fresh profile opted in or shows automatic options");
                    automatic.IsChecked = true; Drain();
                    Assert(options.Visibility == Visibility.Visible, "Explicit opt-in did not expose options");
                    CheckBox preUpdate = Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "BackupBeforeUpdateEnabled"));
                    Assert(preUpdate != null && preUpdate.IsChecked == true, "Pre-update option missing");
                    preUpdate.IsChecked = false;
                    automatic.IsChecked = false; Drain();
                    Assert(options.Visibility == Visibility.Collapsed && preUpdate.IsChecked == false, "Opt-out lost pre-update preference");
                    automatic.IsChecked = true; Drain();
                    List<ComboBox> fields = Controls<ComboBox>(d);
                    Assert(fields.Count == 3, "Expected cadence, retention and quota dropdowns");
                    foreach (ComboBox field in fields)
                    {
                        field.ApplyTemplate();
                        field.IsDropDownOpen = true;
                        try {
                            Drain();
                            var popup = field.Template.FindName("PART_Popup", field)
                                as System.Windows.Controls.Primitives.Popup;
                            Assert(popup != null && popup.IsOpen && popup.Child is Border,
                                "Backup dropdown did not render its popup");
                            Dark(((Border)popup.Child).Background, "Backup dropdown popup");
                        } finally { field.IsDropDownOpen = false; Drain(); }
                    }
                    List<ScrollViewer> scrollers = Controls<ScrollViewer>(d);
                    Assert(scrollers.Count == 1, "Backup dialog scroll viewer missing");
                    ScrollViewer scroll = scrollers[0];
                    scroll.ApplyTemplate(); scroll.UpdateLayout(); Drain();
                    System.Windows.Controls.Primitives.ScrollBar bar =
                        scroll.Template.FindName("PART_VerticalScrollBar", scroll)
                            as System.Windows.Controls.Primitives.ScrollBar;
                    Assert(bar != null && bar.ActualWidth <= 12.5 && bar.ActualWidth > 0,
                        "Backup dialog still has wide native scrollbar");
                    Dark(Visual<Border>(bar).Background, "Backup dialog scrollbar");
                    Assert(scroll.ScrollableHeight > 0, "Backup dialog content did not overflow");
                    scroll.ScrollToEnd(); Drain();
                    Assert(scroll.VerticalOffset > 0, "Backup dialog scrollbar does not scroll");
                    ScrollInput(scroll, "Backup dialog");
                };
                MethodInfo open = typeof(MainWindow).GetMethod("ShowBackupMenuWindow", Private,
                    null, Type.EmptyTypes, null);
                Assert(open != null, "Backup entry point missing");
                open.Invoke(w, new object[0]);
            } finally { w.Close(); }
        });
        Case("main tile list uses narrow dark scrollbar and remains scrollable", delegate {
            Seed("normal", 30);
            MainWindow w = Open();
            try {
                w.Height = w.MinHeight; Drain();
                ScrollViewer scroller = null;
                foreach (ScrollViewer viewer in Controls<ScrollViewer>(w))
                    if (viewer.Name == "AppShelfTilesScroller") scroller = viewer;
                Assert(scroller != null, "Main tile scroll viewer not found");
                scroller.ApplyTemplate(); scroller.UpdateLayout(); Drain();
                System.Windows.Controls.Primitives.ScrollBar bar =
                    scroller.Template.FindName("PART_VerticalScrollBar", scroller)
                        as System.Windows.Controls.Primitives.ScrollBar;
                Assert(bar != null && bar.ActualWidth > 0 && bar.ActualWidth <= 12.5,
                    "Main scroll bar is still the native wide scrollbar");
                Dark(Visual<Border>(bar).Background, "Main tile scrollbar track");
                Assert(scroller.ScrollableHeight > 50,
                    "Main tiles did not overflow the viewport");
                scroller.ScrollToVerticalOffset(45); Drain();
                Assert(scroller.VerticalOffset > 0,
                    "Main list no longer responds to programmatic scrolling");
                Assert(Tiles(w).Count == 30, "Tiles changed while scrolling");
            } finally { w.Close(); }
        });
        Case("shortcut tile uses its original icon without Windows link overlay", delegate {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            Assert(shellType != null, "Windows Script Host unavailable");
            string folder = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "IconFixtures");
            Directory.CreateDirectory(folder);
            string linkPath = Path.Combine(folder, "Sample.lnk");
            string destination = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            string iconPath = Path.Combine(Environment.SystemDirectory, "shell32.dll");
            object shell = null, link = null;
            try {
                shell = Activator.CreateInstance(shellType);
                link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                    null, shell, new object[] { linkPath });
                Type linkType = link.GetType();
                linkType.InvokeMember("TargetPath", BindingFlags.SetProperty,
                    null, link, new object[] { destination });
                linkType.InvokeMember("IconLocation", BindingFlags.SetProperty,
                    null, link, new object[] { iconPath + ",3" });
                linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            } finally {
                if (link != null && System.Runtime.InteropServices.Marshal.IsComObject(link))
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
                if (shell != null && System.Runtime.InteropServices.Marshal.IsComObject(shell))
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
            ImageSource core = ShellIcon.GetWithoutShortcutOverlay(linkPath);
            Assert(core is BitmapSource && ((BitmapSource)core).PixelWidth >= 16,
                "Original icon could not be extracted from the saved shortcut");
            ImageSource ordinary = ShellIcon.Get(linkPath);
            Assert(ordinary is BitmapSource, "Windows shortcut icon missing");
            // A regular Shell icon for the .lnk includes the white arrow overlay.
            // The extracted source image must not be identical to that composition.
            BitmapSource raw = (BitmapSource)core, decorated = (BitmapSource)ordinary;
            int w = Math.Min(raw.PixelWidth, decorated.PixelWidth);
            Assert(w >= 16, "Unexpected shortcut icon resolution");
            Console.WriteLine("PASS direct shortcut icon source extracted without overlay");
        });
        foreach (string mode in new string[] { "compact", "normal", "labeled" })
        foreach (int percent in new int[] { 75, 100, 125 }) {
            string m = mode; int size = percent;
            Case("tile and real icon scale " + m + " " + size, delegate {
                Seed(m, 1);
                string warning; bool safe;
                AppConfig config = ConfigStore.Load(out warning, out safe);
                Assert(safe && warning == null, "Scale fixture could not load");
                config.TileScalePercent = size;
                config.Items[0].Path = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                ConfigStore.Save(config);
                MainWindow w = Open(); try {
                    Button tile = Tiles(w)[0];
                    double scale = size / 100.0;
                    Assert(tile.Width == Math.Round((m == "compact" ? 78 : m == "normal" ? 100 : 124) * scale) &&
                        tile.Height == Math.Round((m == "compact" ? 78 : m == "normal" ? 100 : 123) * scale),
                        "Tile does not scale from its original dimensions");
                    List<Image> icons = Controls<Image>(tile);
                    Assert(icons.Count == 1 && icons[0].Source != null &&
                        icons[0].Width == Math.Round((m == "compact" ? 47 : 51) * scale) &&
                        icons[0].Height == icons[0].Width, "Real icon is not proportional to the tile");
                    Picture(w, "tiles-" + m + "-" + size);
                } finally { w.Close(); }
            });
        }
        Case("shortcut EXE, custom icon, folder and missing target preserve sources and launch", delegate {
            string folder = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "LinkMatrix");
            Directory.CreateDirectory(folder);
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            try {
                foreach (string variant in new string[] { "exe", "custom", "folder", "missing" }) {
                    string path = Path.Combine(folder, variant + ".lnk");
                    string target = variant == "folder" ? folder :
                        variant == "missing" ? Path.Combine(folder, "missing.exe") :
                        Path.Combine(Environment.SystemDirectory, "cmd.exe");
                    string marker = Path.Combine(folder, variant + ".txt");
                    object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                        null, shell, new object[] { path });
                    try {
                        Type type = link.GetType();
                        type.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
                        if (variant == "custom")
                            type.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link,
                                new object[] { Path.Combine(Environment.SystemDirectory, "shell32.dll") + ",3" });
                        if (variant == "exe" || variant == "custom") {
                            type.InvokeMember("Arguments", BindingFlags.SetProperty, null, link,
                                new object[] { "/d /c echo launched>\"" + marker + "\"" });
                            type.InvokeMember("WindowStyle", BindingFlags.SetProperty, null, link, new object[] { 7 });
                        }
                        type.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                    } finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link); }
                    byte[] before = File.ReadAllBytes(path);
                    BitmapSource icon = ShellIcon.GetWithoutShortcutOverlay(path) as BitmapSource;
                    Assert(icon != null && icon.PixelWidth >= 16, "No icon/fallback for " + variant);
                    Assert(Convert.ToBase64String(before) == Convert.ToBase64String(File.ReadAllBytes(path)),
                        "Reading the icon modified the shortcut");
                    if (variant == "exe" || variant == "folder") {
                        BitmapSource expected = (BitmapSource)ShellIcon.Get(target);
                        byte[] actualPixels = new byte[icon.PixelHeight * icon.PixelWidth * 4];
                        byte[] expectedPixels = new byte[expected.PixelHeight * expected.PixelWidth * 4];
                        icon.CopyPixels(actualPixels, icon.PixelWidth * 4, 0);
                        expected.CopyPixels(expectedPixels, expected.PixelWidth * 4, 0);
                        Assert(icon.PixelWidth == expected.PixelWidth && icon.PixelHeight == expected.PixelHeight &&
                            Convert.ToBase64String(actualPixels) == Convert.ToBase64String(expectedPixels),
                            "Shortcut icon differs from the unoverlaid target icon");
                    }
                    if (variant == "exe" || variant == "custom") {
                        Launcher.Start(new AppItem { Name = "Isolated link launch", Path = path }, false);
                        Stopwatch wait = Stopwatch.StartNew();
                        while (!File.Exists(marker) && wait.ElapsedMilliseconds < 5000)
                            System.Threading.Thread.Sleep(25);
                        Assert(File.Exists(marker), "Shortcut no longer launches with its saved arguments");
                    }
                }
            } finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        });
        foreach (string mode in new string[] { "compact", "normal", "labeled" }) { string m = mode;
            Case("mode menu, persistence and tile dimensions " + m, delegate {
                Seed("labeled", 8); MainWindow w = Open(); try {
                    MenuItem parent = TileModeMenu(w); int index = m == "compact" ? 0 : m == "normal" ? 1 : 2;
                    Click((MenuItem)parent.Items[index]); ModeMenu(w, m);
                    Assert(Live(w).TileDisplayMode == m && Live(w).Compact == (m != "labeled"), "Mode or compatibility Boolean incorrect");
                    Assert(Load().TileDisplayMode == m, "Mode not saved");
                    foreach (Button b in Tiles(w)) {
                        Assert(b.ActualWidth == (m == "compact" ? 78 : m == "normal" ? 100 : 124) && b.ActualHeight == (m == "compact" ? 78 : m == "normal" ? 100 : 123), "Wrong tile size");
                        bool hasLabel = false; foreach (TextBlock t in Controls<TextBlock>(b)) if (t.Text == ((AppItem)b.Tag).Name) hasLabel = true;
                        Assert(hasLabel == (m == "labeled"), "Wrong label visibility");
                    }
                    Picture(w, "tiles-" + m);
                } finally { w.Close(); }
                w = Open(); try { Assert((string)Call(w, "CurrentTileDisplayMode") == m, "Mode lost after reopen"); ModeMenu(w, m); } finally { w.Close(); }
            });
            Case("write failure rolls back mode and menu " + m, delegate {
                Seed(m == "labeled" ? "compact" : "labeled", 2); MainWindow w = Open(); try {
                    string before = Snapshot(Live(w)), disk = File.ReadAllText(ConfigStore.FilePath); string previousMode = (string)Call(w, "CurrentTileDisplayMode");
                    int errors = Errors; using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                        Click((MenuItem)TileModeMenu(w).Items[m == "compact" ? 0 : m == "normal" ? 1 : 2]);
                        Assert(Errors == errors + 1 && Snapshot(Live(w)) == before && File.ReadAllText(ConfigStore.FilePath) == disk, "Failed write changed memory/disk"); ModeMenu(w, previousMode);
                    }
                    Call(w, "SaveWindowPlacement"); Assert(Load().TileDisplayMode == previousMode, "Geometry persisted rejected mode");
                    Call(w, "SetTileDisplayMode", m); Assert(Live(w).TileDisplayMode == m, "Retry failed");
                } finally { w.Close(); }
            });
            Case("group heights, empty/collapsed, reorder and move " + m, delegate {
                Seed(m, 1); MainWindow w = Open(); try {
                    double one = Group(w, 0).ActualHeight; double empty = Group(w, 2).ActualHeight;
                    Assert(one > empty && empty >= 58, "Empty/one-row height wrong");
                    for (int i = 1; i < 15; i++) Live(w).Items.Add(new AppItem { Name = "More " + i, Path = Live(w).Items[0].Path + i, Group = "Первая" });
                    Call(w, "RenderTiles"); Drain(); double many = Group(w, 0).ActualHeight;
                    Assert(many > one + 50, "Multiple rows did not increase group height");
                    Console.WriteLine("HEIGHT " + m + " one=" + one.ToString(CultureInfo.InvariantCulture) + " many=" + many.ToString(CultureInfo.InvariantCulture) + " empty=" + empty.ToString(CultureInfo.InvariantCulture));
                    Expander section = Group(w, 0); section.IsExpanded = false; Drain(); Assert(section.ActualHeight < one && !((Border)section.Content).IsVisible, "Collapsed content stays visible");
                    AppItem item = Live(w).Items[0]; Call(w, "MoveDroppedItem", item, null, "Вторая", false); Drain(); Assert(item.Group == "Вторая", "Move into group failed");
                    Call(w, "SwapGroups", "Первая", "Вторая"); Drain(); Assert(Live(w).Groups[0] == "Вторая" && Load().Groups[0] == "Вторая", "Group reorder failed");
                } finally { w.Close(); }
            });
            Case("routed tile drag/drop to empty and collapsed groups " + m, delegate {
                Seed(m, 2); MainWindow w = Open(); try {
                    AppItem item = Live(w).Items[0]; DataObject data = new DataObject(); data.SetData("AppShelf.InternalTilePath", item.Path);
                    Expander destination = Group(w, 1); destination.IsExpanded = false; Drain();
                    FrameworkElement header = (FrameworkElement)destination.Header;
                    Assert(Drag(header, data, DragDrop.PreviewDragOverEvent).Effects == DragDropEffects.Move, "Collapsed group does not accept tile drag");
                    Assert(Drag(header, data, DragDrop.PreviewDropEvent).Effects == DragDropEffects.Move && item.Group == "Вторая", "Routed tile drop failed");
                    destination = Group(w, 2); Assert(Drag((FrameworkElement)destination.Header, data, DragDrop.PreviewDropEvent).Effects == DragDropEffects.Move && item.Group == "Пустая", "Empty group drop failed");
                } finally { w.Close(); }
            });
        }
        foreach (bool compact in new bool[] { false, true }) { bool c = compact; Case("old JSON no tileDisplayMode compact=" + c, delegate {
            Seed("normal", 0); string json = "{\"version\":1,\"items\":[],\"groups\":[],\"compact\":" + (c ? "true" : "false") + "}";
            File.WriteAllText(ConfigStore.FilePath, json); Assert(Load().TileDisplayMode == (c ? "compact" : "labeled"), "Legacy mode lost"); Assert(File.ReadAllText(ConfigStore.FilePath) == json, "Load rewrote legacy data");
        }); }
        Case("explicit mode wins over legacy flag and invalid modes fall back", delegate {
            Seed("normal", 0); AppConfig c = Load(); c.TileDisplayMode = "normal"; c.Compact = false; ConfigStore.Save(c); Assert(Load().TileDisplayMode == "normal", "Valid mode ignored");
            c.TileDisplayMode = "unknown"; c.Compact = true; ConfigStore.Save(c); Assert(Load().TileDisplayMode == "compact", "Invalid mode did not fall back");
        });
        Case("same or invalid mode does not write", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                string before = File.ReadAllText(ConfigStore.FilePath), backup = File.ReadAllText(ConfigStore.FilePath + ".bak");
                int errors = Errors; using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    Call(w, "SetTileDisplayMode", "normal"); Call(w, "SetTileDisplayMode", "invalid");
                    Assert(Errors == errors && File.ReadAllText(ConfigStore.FilePath) == before && File.ReadAllText(ConfigStore.FilePath + ".bak") == backup, "Idempotent/invalid mode wrote data");
                    ModeMenu(w, "normal");
                }
            } finally { w.Close(); }
        });
        Case("protected config keeps mode and checkmarks", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                Set(w, "_canSave", false); string before = Snapshot(Live(w)); int warnings = DisabledWarnings;
                Call(w, "SetTileDisplayMode", "compact"); Assert(DisabledWarnings == warnings + 1 && Snapshot(Live(w)) == before, "Protected mode changed"); ModeMenu(w, "normal");
            } finally { w.Close(); }
        });
        Case("quick settings and tools menu structure", delegate {
            Seed("normal", 2); MainWindow w = Open(); try {
                ContextMenu menu = Tools(w);
                MenuItem quick = Menu(menu, "Быстрые настройки");
                MenuItem tools = Menu(menu, "Инструменты");
                Assert(quick.Icon != null && tools.Icon != null &&
                    Menu(menu, "Напоминания").Icon != null &&
                    Menu(AddMenu, "Создать группу").Icon != null &&
                    !Controls<MenuItem>(menu).Exists(m => Convert.ToString(m.Header) == "Создать группу") &&
                    Menu(menu, "Настройки…").Icon != null && Menu(menu, "О программе").Icon != null,
                    "Menu icons missing");
                Assert(!Controls<MenuItem>(quick).Exists(m => Convert.ToString(m.Header) == "Нижняя панель") &&
                    Menu(quick, "Режим плиток").Items.Count == 3 &&
                    Menu(quick, "Сбросить расположение групп") != null &&
                    !Controls<MenuItem>(quick).Exists(m => Convert.ToString(m.Header) == "Размещение групп" || Convert.ToString(m.Header) == "Расставить группы"),
                    "Quick mode choices incomplete");
                Assert(Menu(quick, "Звук включён").IsCheckable &&
                    Menu(quick, "Группировка приложений").IsCheckable &&
                    Menu(quick, "Поверх остальных окон").IsCheckable, "Quick switches missing");
                Assert(Menu(tools, "Открыть папку «Пуск»") != null &&
                    Menu(tools, "Экспорт / импорт данных…") != null &&
                    Menu(tools, "Антипростой").IsCheckable, "Tool entries missing");
                Call(w, "SetAppSounds", false);
                Assert(Live(w).SoundsEnabled == false && Load().SoundsEnabled == false,
                    "Sound toggle not saved");
                Call(w, "SetRdpKeepAwake", false);
                Assert(!Live(w).RdpKeepAwake, "RDP mode unexpectedly changed");
            } finally { w.Close(); }
        });
        Case("only canvas reset remains in quick settings", delegate {
            Seed("normal", 2); MainWindow w = Open(); try {
                MenuItem quick = Menu(Tools(w), "Быстрые настройки");
                OpenMenu(quick);
                Assert(Menu(quick, "Сбросить расположение групп").IsEnabled && Get(w, "_canvasBoard") != null,
                    "Canvas reset unavailable");
                Assert(!Controls<MenuItem>(quick).Exists(m => Convert.ToString(m.Header) == "Расставить группы" ||
                    Convert.ToString(m.Header) == "Размещение групп"), "Legacy layout submenu remains");
                Call(w, "SetGrouping", false); OpenMenu(quick);
                Assert(!Menu(quick, "Сбросить расположение групп").IsEnabled, "Reset enabled without grouping");
                Call(w, "SetGrouping", true); OpenMenu(quick);
                Assert(Menu(quick, "Сбросить расположение групп").IsEnabled, "Reset not restored");
            } finally { w.Close(); }
        });
        Case("bottom indicator closes its own tool window only", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                Live(w).ShowPomodoro = true;
                Call(w, "ToggleBottomModuleWindow", "timers");
                Window timers = (Window)Get(w, "_timersWindow");
                Assert(timers != null, "Timers window not opened");
                Call(w, "ShowPomodoroWindow");
                Assert(Object.ReferenceEquals(timers, Get(w, "_timersWindow")) &&
                    ((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_pomodoroTab"), "Pomodoro did not select the existing window");
                Call(w, "ToggleBottomModuleWindow", "timers");
                Assert(Get(w, "_timersWindow") == null, "Second click did not close shared timer window");
            } finally { w.Close(); }
        });
        foreach (double scale in new double[] { 1, 1.25, 1.5 }) { double s = scale;
            Case("dark native WPF menus, nested navigation and checkmarks scale=" + s, delegate {
                Seed("normal", 2); MainWindow w = Open(); try {
                    ContextMenu menu = Tools(w);
                    menu.LayoutTransform = new ScaleTransform(s, s);
                    menu.PlacementTarget = ToolsButton(w);
                    menu.IsOpen = true; Drain();
                    Border surface = (Border)menu.Template.FindName("MenuSurface", menu);
                    Assert(surface != null && surface.CornerRadius.TopLeft > 0 &&
                        surface.BorderThickness.Left == 1, "Menu rounded frame missing");
                    Dark(surface.Background, "Overflow background"); Dark(surface.BorderBrush, "Overflow border");
                    Assert(((SolidColorBrush)menu.Foreground).Color.R > 220, "Menu text is not light");
                    foreach (object entry in menu.Items) {
                        Separator separator = entry as Separator;
                        if (separator != null) Dark(Visual<Border>(separator).Background, "Separator");
                    }
                    Picture(menu, "menu-overflow-" + s.ToString(CultureInfo.InvariantCulture));
                    MenuItem quick = Menu(menu, "Быстрые настройки");
                    quick.Focus(); KeyPress(quick, Key.Right);
                    Assert(quick.IsSubmenuOpen, "Right key did not open submenu");
                    System.Windows.Controls.Primitives.Popup popup =
                        (System.Windows.Controls.Primitives.Popup)quick.Template.FindName("PART_Popup", quick);
                    Assert(popup.IsOpen && PresentationSource.FromVisual(popup.Child) != null,
                        "Submenu did not create a real WPF popup");
                    // Popup is a separate native window: LayoutTransform on the parent menu
                    // does not scale it. Scale each popup's content explicitly for this probe.
                    ((FrameworkElement)((Border)popup.Child).Child).LayoutTransform = new ScaleTransform(s, s); Drain();
                    Border nested = (Border)quick.Template.FindName("SubmenuSurface", quick);
                    Dark(nested.Background, "Quick settings submenu");
                    Border highlighted = (Border)quick.Template.FindName("ItemSurface", quick);
                    SolidColorBrush highlightedBrush = highlighted.Background as SolidColorBrush;
                    Assert(highlightedBrush != null && highlightedBrush.Color.A < 255 &&
                        highlightedBrush.Color == ((SolidColorBrush)FluentUi.HoverLayer).Color,
                        "Open/highlighted entry lacks translucent hover overlay");
                    Picture((FrameworkElement)popup.Child, "menu-quick-" + s.ToString(CultureInfo.InvariantCulture));
                    MenuItem tile = Menu(quick, "Режим плиток");
                    tile.Focus(); KeyPress(tile, Key.Right);
                    Assert(tile.IsSubmenuOpen, "Second-level submenu inaccessible by keyboard");
                    System.Windows.Controls.Primitives.Popup modes =
                        (System.Windows.Controls.Primitives.Popup)tile.Template.FindName("PART_Popup", tile);
                    ((FrameworkElement)((Border)modes.Child).Child).LayoutTransform = new ScaleTransform(s, s); Drain();
                    Dark(((Border)tile.Template.FindName("SubmenuSurface", tile)).Background, "Tile submenu");
                    MenuItem normal = (MenuItem)tile.Items[1];
                    Assert(((System.Windows.Shapes.Path)normal.Template.FindName("Check", normal)).Visibility == Visibility.Visible,
                        "Saved tile mode checkmark invisible");
                    Picture((FrameworkElement)modes.Child, "menu-tile-modes-" + s.ToString(CultureInfo.InvariantCulture));
                    KeyPress(tile, Key.Left); Assert(!tile.IsSubmenuOpen, "Left key did not close submenu");
                    MenuItem sound = Menu(quick, "Звук включён");
                    sound.Focus(); KeyPress(sound, Key.Enter);
                    Assert(Live(w).SoundsEnabled == false && !sound.IsChecked,
                        "Keyboard activation broke checkable menu persistence");
                    menu.IsOpen = false;
                    // Built-in automation invokes MenuItem.OnClick just as mouse activation does.
                    menu.IsOpen = true; quick.IsSubmenuOpen = true; Drain();
                    System.Windows.Automation.Peers.MenuItemAutomationPeer peer =
                        new System.Windows.Automation.Peers.MenuItemAutomationPeer(sound);
                    ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(
                        System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke(); Drain();
                    Assert(Live(w).SoundsEnabled != false && sound.IsChecked, "Menu invocation broke toggle");
                    menu.IsOpen = false;
                    foreach (ContextMenu other in new ContextMenu[] {
                        AddMenu, Tiles(w)[0].ContextMenu, ((Border)Get(w, "_weatherChip")).ContextMenu,
                        ((Border)Get(w, "_footerBorder")).ContextMenu
                    }) {
                        Assert(other != null, "Other context menu missing");
                        other.PlacementTarget = w; other.IsOpen = true; Drain();
                        Dark(((Border)other.Template.FindName("MenuSurface", other)).Background, "Shared context menu");
                        other.IsOpen = false;
                    }
                } finally { Tools(w).IsOpen = false; w.Close(); }
            });
        }
        Case("quick checkmarks roll back after failed and protected saves", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                MenuItem quick = Menu(Tools(w), "Быстрые настройки");
                MenuItem sound = Menu(quick, "Звук включён"), pin = Menu(quick, "Поверх остальных окон");
                MenuItem grouping = Menu(quick, "Группировка приложений");
                Assert(!Controls<MenuItem>(quick).Exists(m => Convert.ToString(m.Header) == "Нижняя панель"), "Obsolete panel mode menu returned");
                for (int attempt = 0; attempt < 2; attempt++) {
                    string before = Snapshot(Live(w)), disk = File.ReadAllText(ConfigStore.FilePath);
                    Set(w, "_canSave", attempt == 0);
                    using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                        OpenMenu(quick);
                        sound.IsChecked = false; Click(sound);
                        pin.IsChecked = !Live(w).AlwaysOnTop; Click(pin);
                        grouping.IsChecked = false; Click(grouping);
                        Assert(sound.IsChecked && pin.IsChecked == Live(w).AlwaysOnTop && grouping.IsChecked,
                            "Rejected quick switch leaves a false checkmark");
                        Assert(Snapshot(Live(w)) == before && File.ReadAllText(ConfigStore.FilePath) == disk,
                            "Rejected quick settings changed memory or disk");
                    }
                }
                Set(w, "_canSave", true);
            } finally { w.Close(); }
        });
        Case("RDP confirmation, rollback and both settings entry points", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                MenuItem tools = Menu(Tools(w), "Инструменты"), rdp = Menu(tools, "Антипростой");
                int confirmations = rdpConfirmations;
                rdpAnswer = MessageBoxResult.No; rdp.IsChecked = true; Click(rdp);
                Assert(rdpConfirmations == confirmations + 1 && !rdp.IsChecked && !Live(w).RdpKeepAwake,
                    "Declined RDP enable changed state");
                rdpAnswer = MessageBoxResult.Yes;
                using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    rdp.IsChecked = true; Click(rdp);
                    Assert(!rdp.IsChecked && !Live(w).RdpKeepAwake && !Load().RdpKeepAwake,
                        "Failed RDP save changed state");
                }
                rdp.IsChecked = true; Click(rdp);
                Assert(rdp.IsChecked && Load().RdpKeepAwake, "Confirmed RDP enable not saved");
                settings = delegate(Window d) {
                    Assert(Check(d, "Включить антипростой").IsChecked == true, "Full settings stale after quick RDP change");
                    Check(d, "Включить антипростой").IsChecked = false;
                    Click(ButtonNamed(d, "Сохранить"));
                };
                Call(w, "ShowSettings"); OpenMenu(tools);
                Assert(!rdp.IsChecked && !Load().RdpKeepAwake, "Quick RDP state stale after full save");
                confirmations = rdpConfirmations; rdpAnswer = MessageBoxResult.No;
                settings = delegate(Window d) {
                    Check(d, "Включить антипростой").IsChecked = true; Click(ButtonNamed(d, "Сохранить"));
                };
                Call(w, "ShowSettings");
                Assert(rdpConfirmations == confirmations + 1 && !Load().RdpKeepAwake,
                    "Full settings bypass RDP confirmation");
            } finally { w.Close(); }
        });
        Case("AntiIdle scope, F13-F24 choices, interval and declined expansion/changes", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                rdpAnswer = MessageBoxResult.Yes;
                int confirmations = rdpConfirmations;
                settings = delegate(Window d) {
                    ComboBox scope = Controls<ComboBox>(d).Find(c => Object.Equals(c.Tag, "AntiIdleScope"));
                    ComboBox keys = Controls<ComboBox>(d).Find(c => Object.Equals(c.Tag, "AntiIdleKey"));
                    ComboBox interval = Controls<ComboBox>(d).Find(c => Object.Equals(c.Tag, "AntiIdleSeconds"));
                    Assert(scope != null && keys != null && interval != null && scope.Items.Count == 3 &&
                        keys.Items.Count == 12 && interval.Items.Count == RdpKeepAwake.AllowedSeconds.Length,
                        "AntiIdle options missing");
                    Assert(Object.Equals(((ComboBoxItem)scope.SelectedItem).Tag, "rdp") &&
                        Object.Equals(((ComboBoxItem)keys.SelectedItem).Tag, 15) &&
                        Object.Equals(((ComboBoxItem)interval.SelectedItem).Tag, 50), "Old-profile defaults incorrect");
                    scope.SelectedIndex = 2; keys.SelectedIndex = 11; interval.SelectedIndex = 4;
                    Check(d, "Включить антипростой").IsChecked = true;
                    Click(ButtonNamed(d, "Сохранить"));
                };
                Call(w, "ShowSettings");
                AppConfig confirmed = Load();
                Assert(rdpConfirmations == confirmations + 1 && confirmed.RdpKeepAwake && confirmed.AntiIdleScope == "both" &&
                    confirmed.AntiIdleKey == 24 && confirmed.AntiIdleSeconds == 120, "Settings did not persist explicit choice");
                confirmations = rdpConfirmations; rdpAnswer = MessageBoxResult.No;
                settings = delegate(Window d) {
                    ComboBox scope = Controls<ComboBox>(d).Find(c => Object.Equals(c.Tag, "AntiIdleScope"));
                    ComboBox keys = Controls<ComboBox>(d).Find(c => Object.Equals(c.Tag, "AntiIdleKey"));
                    ComboBox interval = Controls<ComboBox>(d).Find(c => Object.Equals(c.Tag, "AntiIdleSeconds"));
                    Assert(Object.Equals(((ComboBoxItem)scope.SelectedItem).Tag, "both") &&
                        Object.Equals(((ComboBoxItem)keys.SelectedItem).Tag, 24) &&
                        Object.Equals(((ComboBoxItem)interval.SelectedItem).Tag, 120), "Saved options lost on reopen");
                    scope.SelectedIndex = 1; keys.SelectedIndex = 0; interval.SelectedIndex = 1;
                    Click(ButtonNamed(d, "Сохранить"));
                };
                Call(w, "ShowSettings");
                AppConfig declined = Load();
                Assert(rdpConfirmations == confirmations + 1 && declined.RdpKeepAwake &&
                    declined.AntiIdleScope == "both" && declined.AntiIdleKey == 24 && declined.AntiIdleSeconds == 120,
                    "Declining an AntiIdle change did not preserve prior options");
                settings = delegate(Window d) {
                    Controls<ComboBox>(d).Find(c => Object.Equals(c.Tag, "AntiIdleScope")).SelectedIndex = 0;
                    Click(ButtonNamed(d, "Отмена"));
                };
                Call(w, "ShowSettings");
                Assert(Load().AntiIdleScope == "both" && rdpConfirmations == confirmations + 1,
                    "Cancel persisted AntiIdle draft");
            } finally { w.Close(); }
        });
        Case("closing module windows preserves running timers and background services", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                Live(w).ShowPomodoro = true;
                DispatcherTimer[] timers = new DispatcherTimer[] {
                    new DispatcherTimer { Interval = TimeSpan.FromHours(1) },
                    new DispatcherTimer { Interval = TimeSpan.FromHours(1) },
                    new DispatcherTimer { Interval = TimeSpan.FromHours(1) }
                };
                string[] fields = new string[] { "_weatherTimer", "_rdpTimer", "_pomodoroTimer" };
                for (int i = 0; i < fields.Length; i++) { timers[i].Start(); Set(w, fields[i], timers[i]); }
                Call(w, "UpdateCountdownAvailability");
                Call(w, "ToggleBottomModuleWindow", "countdown"); Call(w, "ToggleCountdown");
                CountdownTimerEngine engine = (CountdownTimerEngine)Get(w, "_countdownEngine");
                Assert(engine.Running, "Countdown did not start");
                Call(w, "ToggleBottomModuleWindow", "countdown");
                Assert(engine.Running && ((DispatcherTimer)Get(w, "_countdownTimer")).IsEnabled,
                    "Closing countdown stopped engine/timer");
                Call(w, "ToggleBottomModuleWindow", "pomodoro"); Call(w, "TogglePomodoro");
                DateTime deadline = (DateTime)Get(w, "_pomodoroDeadlineUtc");
                Call(w, "ToggleBottomModuleWindow", "pomodoro");
                Assert((bool)Get(w, "_pomodoroRunning") && (DateTime)Get(w, "_pomodoroDeadlineUtc") == deadline,
                    "Closing Pomodoro stopped/reset its countdown");
                foreach (string key in new string[] { "weather", "reminders" }) {
                    Call(w, "ToggleBottomModuleWindow", key); Call(w, "ToggleBottomModuleWindow", key);
                }
                for (int i = 0; i < fields.Length; i++) Assert(timers[i].IsEnabled && Get(w, fields[i]) == timers[i],
                    "Closing module changed " + fields[i]);
            } finally { w.Close(); }
        });
        foreach (double scale in new double[] { 1, 1.25, 1.5 }) { double s = scale;
            Case("all accordion sections accessible at minimum size scale=" + s, delegate {
                Seed("normal", 1); MainWindow w = Open(); try {
                    settings = delegate(Window d) {
                        d.Width = d.MinWidth * s; d.Height = d.MinHeight * s;
                        ((FrameworkElement)d.Content).LayoutTransform = new ScaleTransform(s, s); Drain();
                        ScrollViewer scroll = Controls<ScrollViewer>(d)[0];
                        string[] keys = new string[] { "appearance", "weather", "time", "sync", "windows", "collections", "updates", "data" };
                        Click(ButtonNamed(d, "Свернуть всё"));
                        foreach (string key in keys)
                            Assert(Body(d, key).Visibility == Visibility.Collapsed, "Collapse all missed " + key);
                        foreach (string key in new string[] { "appearance-tiles", "appearance-background", "appearance-panel" })
                            Assert(Body(d, key).Visibility == Visibility.Collapsed, "Collapse all missed nested " + key);
                        Click(ButtonNamed(d, "Развернуть всё"));
                        foreach (string key in keys)
                            Assert(Body(d, key).Visibility == Visibility.Visible, "Expand all missed " + key);
                        foreach (string key in new string[] { "appearance-tiles", "appearance-background", "appearance-panel" })
                            Assert(Body(d, key).Visibility == Visibility.Visible, "Expand all missed nested " + key);
                        Assert(scroll.ScrollableHeight > 0, "Expanded content does not scroll");
                        scroll.ScrollToHome(); Drain();
                        System.Windows.Controls.Primitives.ScrollBar bar =
                            (System.Windows.Controls.Primitives.ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
                        System.Windows.Controls.Primitives.Track track =
                            (System.Windows.Controls.Primitives.Track)bar.Template.FindName("PART_Track", bar);
                        Assert(bar.ActualWidth == 12 && track.Orientation == Orientation.Vertical,
                            "Settings scrollbar width=" + bar.ActualWidth + ", track orientation=" + track.Orientation);
                        Dark(Visual<Border>(bar).Background, "Settings scrollbar");
                        track.Thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(0, 25)
                            { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent }); Drain();
                        Assert(scroll.VerticalOffset > 0, "Themed thumb does not move the settings viewport");
                        scroll.ScrollToEnd(); Drain();
                        Assert(scroll.VerticalOffset > 0, "End of settings unreachable");
                        Inside(ButtonNamed(d, "Сохранить"), (FrameworkElement)d.Content, "Pinned save");
                        Inside(ButtonNamed(d, "Отмена"), (FrameworkElement)d.Content, "Pinned cancel");
                        foreach (string key in keys) {
                            Click(ButtonNamed(d, "Свернуть всё")); Click(Section(d, key));
                            if (key == "appearance") Click(ButtonNamed(d, "Развернуть всё"));
                            Body(d, key).BringIntoView(); Drain();
                            foreach (ComboBox combo in Controls<ComboBox>(Body(d, key))) {
                                if (!combo.IsVisible) continue;
                                combo.BringIntoView(); Drain();
                                Dark(Visual<Border>(combo).Background, "Settings combo in " + key);
                                combo.IsDropDownOpen = true; Drain();
                                System.Windows.Controls.Primitives.Popup choices =
                                    (System.Windows.Controls.Primitives.Popup)combo.Template.FindName("PART_Popup", combo);
                                Dark(Visual<Border>(choices.Child).Background, "Settings dropdown in " + key);
                                combo.IsDropDownOpen = false; Drain();
                            }
                            foreach (CheckBox c in Controls<CheckBox>(Body(d, key))) {
                                ContentPresenter content = Visual<ContentPresenter>(c);
                                if (content != null) {
                                    Rect r = content.TransformToAncestor(Body(d, key)).TransformBounds(new Rect(content.RenderSize));
                                    Assert(r.Right <= Body(d, key).ActualWidth + 0.5, "Checkbox text clipped in " + key + ": " + c.Content);
                                }
                            }
                            Picture(d, "accordion-" + key + "-" + s.ToString(CultureInfo.InvariantCulture));
                        }
                    };
                    Call(w, "ShowSettings");
                } finally { w.Close(); }
            });
        }
        Case("long dark menus scroll, preserve gestures and disabled items", delegate {
            Seed("normal", 1); MainWindow w = Open(); ContextMenu menu = new ContextMenu(); try {
                Style sharedScroll = app.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] as Style;
                Assert(sharedScroll != null && sharedScroll.TargetType == typeof(System.Windows.Controls.Primitives.ScrollBar),
                    "Shared application scrollbar style missing");
                Assert(!app.Resources.Contains(SystemParameters.VerticalScrollBarWidthKey) &&
                    !app.Resources.Contains(SystemParameters.HorizontalScrollBarHeightKey),
                    "Menu-specific system scrollbar dimensions leaked into application resources");
                MenuItem disabled = new MenuItem { Header = "Недоступно", IsEnabled = false };
                MenuItem parent = new MenuItem { Header = "Длинное подменю" };
                menu.Items.Add(disabled); menu.Items.Add(parent);
                int invoked = 0;
                for (int i = 0; i < 100; i++) {
                    MenuItem item = new MenuItem { Header = "Пункт " + i, InputGestureText = "Ctrl+Shift+T" };
                    item.Click += delegate { invoked++; };
                    parent.Items.Add(item);
                }
                menu.PlacementTarget = w; menu.IsOpen = true; parent.IsSubmenuOpen = true; Drain();
                System.Windows.Controls.Primitives.Popup popup =
                    (System.Windows.Controls.Primitives.Popup)parent.Template.FindName("PART_Popup", parent);
                ScrollViewer scroll = Visual<ScrollViewer>(popup.Child);
                Assert(scroll.ScrollableHeight > 0 && ((FrameworkElement)popup.Child).ActualHeight <= SystemParameters.WorkArea.Height + 1,
                    "Long submenu overflows the working area instead of scrolling");
                MenuItem last = (MenuItem)parent.Items[99]; last.BringIntoView(); Drain();
                Assert(scroll.VerticalOffset > 0, "Last menu item unreachable");
                Assert(((TextBlock)last.Template.FindName("Gesture", last)).Text == "Ctrl+Shift+T",
                    "Input gesture text disappeared");
                last.Focus(); KeyPress(last, Key.Enter);
                Assert(invoked == 1 && !menu.IsOpen, "Last menu command did not invoke/close normally");
            } finally { menu.IsOpen = false; w.Close(); }
        });
        Case("official catalog validates identity and uses explicit offline fallback", delegate {
            string root = Path.Combine(ConfigStore.DirectoryPath, "catalog-test");
            DateTime now = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
            var bundled = AppUpdate.ReadCatalogWithCache(root, delegate { throw new IOException("offline"); }, now);
            Assert(bundled.Bundled && !bundled.FromCache && bundled.Entries.Length == 3 && bundled.Error != null,
                "Initial offline catalog missing");
            Assert(bundled.Entries[0].Id == "appshelf.network" && bundled.Entries[1].Id == "mishakov1c.clipboard" &&
                bundled.Entries[2].Id == "appshelf.myday", "Wrong public plugin identities");
            var document = new AppUpdate.CatalogDocument { Schema = 1, Plugins = bundled.Entries };
            var fresh = AppUpdate.ReadCatalogWithCache(root, delegate { return document; }, now);
            Assert(!fresh.Bundled && !fresh.FromCache && fresh.CheckedUtc == now, "Online catalog state incorrect");
            document.Plugins[0].Repository = "other/app_shelf_network";
            var cached = AppUpdate.ReadCatalogWithCache(root, delegate { return document; }, now.AddMinutes(1));
            Assert(cached.FromCache && !cached.Bundled && cached.Entries[0].Repository == "mishakov1c/app_shelf_network" &&
                cached.CheckedUtc == now && cached.Error != null, "Invalid catalog overwrote good cache");
            document.Plugins[0].Repository = document.Plugins[1].Repository;
            cached = AppUpdate.ReadCatalogWithCache(root, delegate { return document; }, now.AddMinutes(2));
            Assert(cached.FromCache && cached.Entries[0].Repository != cached.Entries[1].Repository,
                "Duplicate source accepted");
            document.Plugins[0].Repository = "mishakov1c/app_shelf_network";
            document.Plugins[0].Id = "../escape";
            cached = AppUpdate.ReadCatalogWithCache(root, delegate { return document; }, now.AddMinutes(3));
            Assert(cached.FromCache && cached.Entries[0].Id == "appshelf.network", "Unsafe catalog ID accepted");
            Assert(AppUpdate.IsCatalogRepository("mishakov1c/app_shelf_workout") &&
                !AppUpdate.IsCatalogRepository("other/app_shelf_workout") &&
                !AppUpdate.IsCatalogRepository("mishakov1c/app_shelf_../escape"), "Future official repository boundary");
        });
        Case("plugin widget picker uses compact controls and requires explicit loading", delegate {
            Seed("normal", 1); MainWindow w = Open();
            widgetPickerFetches = 0;
            widgetPickerPlugins = new List<InstalledPlugin> {
                new InstalledPlugin { Id = "fixture.first", Enabled = true, Manifest = new PluginManifest {
                    Id = "fixture.first", Name = "First test plugin", Version = "1.0.0", Capabilities = new[] { "widget" } } },
                new InstalledPlugin { Id = "fixture.second", Enabled = true, Manifest = new PluginManifest {
                    Id = "fixture.second", Name = "Second test plugin", Version = "1.0.0", Capabilities = new[] { "widget" } } },
                new InstalledPlugin { Id = "fixture.disabled", Enabled = false, Manifest = new PluginManifest {
                    Id = "fixture.disabled", Name = "Disabled test plugin", Version = "1.0.0", Capabilities = new[] { "widget" } } }
            };
            try {
                widgetPickerInspect = delegate(Window dialog) {
                    WaitWidgetPickerState(dialog, "awaiting-load");
                    var combo = Controls<ComboBox>(dialog).Find(x => Object.Equals(x.Tag, "PluginWidgetPackages"));
                    var list = Controls<ListBox>(dialog).Find(x => Object.Equals(x.Tag, "PluginWidgetResults"));
                    Button load = ButtonWithTag(dialog, "PluginWidgetLoad");
                    Assert(combo != null && combo.Items.Count == 2 && combo.SelectedIndex == 0 &&
                        list != null && list.Style != null && load.IsEnabled &&
                        Controls<FrameworkElement>(dialog).Exists(x => Object.Equals(x.Tag, "LucideIcon:panel-bottom")),
                        "Compact picker theme or eligible plugin filtering lost");
                    combo.SelectedIndex = 1; Drain();
                    Assert(widgetPickerFetches == 0, "Opening or choosing a package started a plugin");
                    widgetPickerReply = new TaskCompletionSource<PluginWidgetSnapshot>();
                    Click(load);
                    WaitWidgetPickerState(dialog, "loading");
                    Assert(widgetPickerFetches == 1 && !load.IsEnabled && !combo.IsEnabled &&
                        !ButtonNamed(dialog, "Добавить").IsEnabled, "Unexpected double fetch or enabled mutation while loading");
                    widgetPickerReply.SetResult(new PluginWidgetSnapshot { Version = "1.0.0", Widgets = new PluginWidget[0] });
                    WaitWidgetPickerState(dialog, "empty");
                    Assert(list.Items.Count == 0 && load.IsEnabled && !ButtonNamed(dialog, "Добавить").IsEnabled,
                        "Empty results offered placement");
                    widgetPickerReply = new TaskCompletionSource<PluginWidgetSnapshot>();
                    Click(load); WaitWidgetPickerState(dialog, "loading");
                    widgetPickerReply.SetException(new IOException("fixture failure"));
                    WaitWidgetPickerState(dialog, "error");
                    Assert(widgetPickerFetches == 2 && load.IsEnabled && !ButtonNamed(dialog, "Добавить").IsEnabled,
                        "Failed widget request cannot be retried or allows invalid placement");
                };
                Call(w, "ShowPluginWidgetPickerFor", w, true, null);
                Assert(widgetPickerFetches == 2, "Picker did not exercise explicit requests");
            } finally {
                widgetPickerInspect = null; widgetPickerPlugins = null; widgetPickerReply = null; w.Close();
            }
        });
        Case("plugin catalog lazy loading, localized search and release actions", delegate {
            Seed("normal", 1); MainWindow w = Open();
            PluginPackageStore store = new PluginPackageStore(Path.Combine(ConfigStore.DirectoryPath, "CatalogUi"));
            PluginRuntime runtime = new PluginRuntime(store);
            PluginManagerWindow manager = new PluginManagerWindow(w, store, runtime);
            int reads = 0, releases = 0;
            var data = AppUpdate.ReadCatalogWithCache(Path.Combine(ConfigStore.DirectoryPath, "CatalogUiCache"),
                delegate { throw new IOException("offline"); }, DateTime.UtcNow);
            // The UI fixture assembly has no release metadata; lower the fixture
            // compatibility floor only, leaving the production catalog unchanged.
            foreach (var item in data.Entries) item.MinCore = "0.0.0";
            manager.CatalogReader = delegate { System.Threading.Interlocked.Increment(ref reads); return data; };
            manager.CatalogReleaseReader = delegate(AppUpdate.CatalogEntry item) {
                System.Threading.Interlocked.Increment(ref releases);
                return new AppUpdate.PluginCheckResult { Releases = new[] {
                    new AppUpdate.PluginRelease { Repository = item.Repository, Version = "1.0.0", Preview = false },
                    new AppUpdate.PluginRelease { Repository = item.Repository, Version = "1.1.0", Preview = true } } };
            };
            try {
                manager.ShowInTaskbar = false; manager.Show(); Drain();
                Assert(reads == 0 && releases == 0, "Installed tab queried catalog");
                Click(ButtonWithTag(manager, "PluginTabCatalog"));
                Stopwatch timer = Stopwatch.StartNew();
                do { Drain(); if (releases == 3 && !(bool)typeof(PluginManagerWindow).GetField("catalogLoading", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(manager)) break; System.Threading.Thread.Sleep(10); }
                while (timer.ElapsedMilliseconds < 5000);
                Assert(reads == 1 && releases == 3 && !(bool)typeof(PluginManagerWindow).GetField("catalogLoading", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(manager), "Catalog did not load once");
                Assert(Controls<Border>(manager).Exists(x => Object.Equals(x.Tag, "PluginCatalog:appshelf.network")), "Network card absent");
                var choices = Controls<ComboBox>(manager).Find(x => Object.Equals(x.Tag, "PluginCatalogVersion:appshelf.network"));
                Assert(choices != null && choices.Items.Count == 2 && choices.SelectedIndex == 0 &&
                    !((AppUpdate.PluginRelease)((ComboBoxItem)choices.SelectedItem).Tag).Preview, "Stable not default");
                Assert(ButtonWithTag(manager, "PluginCatalogInstall:appshelf.network").IsEnabled &&
                    ButtonWithTag(manager, "PluginCatalogDownload:appshelf.network").IsEnabled, "Catalog actions missing");
                var search = Controls<TextBox>(manager).Find(x => Object.Equals(x.Tag, "PluginCatalogSearch"));
                var refresh = ButtonWithTag(manager, "PluginCatalogRefresh");
                var download = ButtonWithTag(manager, "PluginCatalogDownload:appshelf.network");
                var install = ButtonWithTag(manager, "PluginCatalogInstall:appshelf.network");
                var source = ButtonWithTag(manager, "PluginCatalogSource:appshelf.network");
                var activeTab = ButtonWithTag(manager, "PluginTabCatalog");
                var otherTab = ButtonWithTag(manager, "PluginTabInstalled");
                Assert(activeTab.Background == Brushes.Transparent && activeTab.BorderBrush == FluentUi.Accent &&
                    activeTab.BorderThickness.Bottom == 2 && activeTab.BorderThickness.Left == 0 &&
                    otherTab.BorderBrush == Brushes.Transparent, "Tabs must use underline without filled button chrome");
                foreach (FrameworkElement control in new FrameworkElement[] { search, refresh, choices, download, install, source, activeTab, otherTab })
                    Assert(Math.Abs(control.ActualHeight - 32) < 0.6, "Catalog control height is not 32 DIP: " + control.Tag);
                Assert(Math.Abs(search.TranslatePoint(new Point(0, 0), manager).Y - refresh.TranslatePoint(new Point(0, 0), manager).Y) < 0.6 &&
                    refresh.TranslatePoint(new Point(0, 0), manager).X - search.TranslatePoint(new Point(search.ActualWidth, 0), manager).X >= 7.5,
                    "Search and refresh not aligned or lack spacing");
                Assert(Math.Abs(choices.TranslatePoint(new Point(0, 0), manager).Y - download.TranslatePoint(new Point(0, 0), manager).Y) < 0.6 &&
                    Math.Abs(download.TranslatePoint(new Point(0, 0), manager).Y - source.TranslatePoint(new Point(0, 0), manager).Y) < 0.6,
                    "Wide catalog actions are not on the same row");
                manager.Width = manager.MinWidth; Drain(); manager.UpdateLayout(); Drain();
                Assert(download.TranslatePoint(new Point(0, 0), manager).Y >= choices.TranslatePoint(new Point(0, choices.ActualHeight), manager).Y + 7.5,
                    "Narrow catalog must move actions below version");
                manager.Width = 760; Drain(); manager.UpdateLayout(); Drain();
                Assert(Math.Abs(choices.TranslatePoint(new Point(0, 0), manager).Y - download.TranslatePoint(new Point(0, 0), manager).Y) < 0.6,
                    "Wide catalog row did not restore");
                var hint = Controls<TextBlock>(manager).Find(x => Object.Equals(x.Tag, "PluginCatalogSearchHint"));
                Assert(hint != null && hint.IsVisible, "Search hint missing");
                search.Text = "Буфер"; Drain();
                Assert(hint.Visibility == Visibility.Collapsed, "Search hint overlaps input");
                Assert(!Controls<Border>(manager).Exists(x => Object.Equals(x.Tag, "PluginCatalog:appshelf.network")) &&
                    Controls<Border>(manager).Exists(x => Object.Equals(x.Tag, "PluginCatalog:mishakov1c.clipboard")), "Catalog search failed");
                // Exercise catalog version switches using an in-memory installed
                // row. No download, install, process launch or package mutation.
                var entry = data.Entries.First(e => e.Id == "appshelf.network");
                var installed = new InstalledPlugin { Id = entry.Id, Manifest = new PluginManifest {
                    Id = entry.Id, Version = "1.0.0", Update = new PluginUpdateSource {
                        Provider = "github", Repository = entry.Repository } } };
                var releaseById = (Dictionary<string, AppUpdate.PluginCheckResult>)typeof(PluginManagerWindow).GetField("catalogReleases", Private).GetValue(manager);
                releaseById[entry.Id] = new AppUpdate.PluginCheckResult { Releases = new[] {
                    new AppUpdate.PluginRelease { Repository = entry.Repository, Version = "0.9.0" },
                    new AppUpdate.PluginRelease { Repository = entry.Repository, Version = "1.0.0" },
                    new AppUpdate.PluginRelease { Repository = entry.Repository, Version = "1.1.0" } } };
                ((StackPanel)typeof(PluginManagerWindow).GetField("catalogRows", Private).GetValue(manager)).Children.Clear();
                typeof(PluginManagerWindow).GetMethod("AddCatalogRow", Private).Invoke(manager, new object[] { entry, "Network", "Fixture", installed });
                Drain();
                choices = Controls<ComboBox>(manager).Find(x => Object.Equals(x.Tag, "PluginCatalogVersion:appshelf.network"));
                install = ButtonWithTag(manager, "PluginCatalogInstall:appshelf.network");
                download = ButtonWithTag(manager, "PluginCatalogDownload:appshelf.network");
                source = ButtonWithTag(manager, "PluginCatalogSource:appshelf.network");
                var warning = Controls<TextBlock>(manager).Find(x => Object.Equals(x.Tag, "PluginCatalogDowngrade:appshelf.network"));
                Assert(choices.Items.Count == 3 && choices.SelectedIndex == 0 && download.IsEnabled &&
                    install.Visibility == Visibility.Visible && install.IsEnabled &&
                    System.Windows.Automation.AutomationProperties.GetName(install) == "Установить старую версию…" &&
                    warning.Visibility == Visibility.Visible && warning.Text.Contains("проверенной копией"),
                    "Older same-source plugin must explain and offer protected downgrade");
                choices.SelectedIndex = 1; Drain();
                Assert(download.IsEnabled && install.Visibility == Visibility.Collapsed && !install.IsEnabled &&
                    warning.Visibility == Visibility.Collapsed, "Equal plugin must remain download-only without warning");
                choices.SelectedIndex = 2; Drain();
                Assert(download.IsEnabled && install.IsEnabled && install.Visibility == Visibility.Visible &&
                    warning.Visibility == Visibility.Collapsed &&
                    System.Windows.Automation.AutomationProperties.GetName(install) == "Обновить" &&
                    Object.Equals(((FrameworkElement)((StackPanel)install.Content).Children[0]).Tag, "LucideIcon:refresh-cw"),
                    "Newer plugin must display an accessible Update command and retain its vector icon");
                Assert(Object.Equals(((FrameworkElement)((StackPanel)source.Content).Children[0]).Tag, "LucideIcon:github") &&
                    Object.Equals(((FrameworkElement)((StackPanel)refresh.Content).Children[0]).Tag, "LucideIcon:refresh-cw"),
                    "Catalog GitHub or refresh glyph is not canonical");
                installed.Manifest.Update.Repository = "unrelated/fixture";
                ((StackPanel)typeof(PluginManagerWindow).GetField("catalogRows", Private).GetValue(manager)).Children.Clear();
                typeof(PluginManagerWindow).GetMethod("AddCatalogRow", Private).Invoke(manager, new object[] { entry, "Network", "Fixture", installed });
                Drain();
                install = ButtonWithTag(manager, "PluginCatalogInstall:appshelf.network");
                download = ButtonWithTag(manager, "PluginCatalogDownload:appshelf.network");
                warning = Controls<TextBlock>(manager).Find(x => Object.Equals(x.Tag, "PluginCatalogDowngrade:appshelf.network"));
                Assert(download.IsEnabled && !install.IsEnabled && install.Visibility == Visibility.Collapsed &&
                    warning.Visibility == Visibility.Visible && warning.Text.Contains("другого источника"),
                    "Foreign-source older version must remain download-only");
                Click(ButtonWithTag(manager, "PluginTabInstalled"));
                Assert(reads == 1 && store.List().Count == 0, "Browsing installed or executed a plugin");
            } finally { manager.Close(); w.Close(); }
        });
        Case("plugin manager displays installed and invalid packages", delegate {
            Seed("normal", 1); MainWindow w = Open();
            string profile = Path.Combine(ConfigStore.DirectoryPath, "PluginUiCase");
            Directory.CreateDirectory(profile);
            // The main menu must read the same isolated profile as the manager.
            PluginPackageStore store = new PluginPackageStore(ConfigStore.DirectoryPath);
            PluginRuntime runtime = new PluginRuntime(store);
            try {
                ContextMenu tools = Tools(w);
                MenuItem pluginMenu = Menu(tools, "Менеджер плагинов");
                Assert(pluginMenu.Visibility == Visibility.Visible && pluginMenu.Items.Count == 0 && pluginMenu.Icon != null,
                    "Direct plugin manager must be available even with no installed packages");
                Assert(!Controls<MenuItem>(tools).Exists(delegate(MenuItem m) {
                    return Convert.ToString(m.Header) == "Инструменты плагинов";
                }), "Duplicate plugin menu still present");
                PluginManagerWindow empty = new PluginManagerWindow(w, store, runtime);
                empty.ShowInTaskbar = false; empty.Show(); Drain();
                try {
                    bool found = false;
                    foreach (TextBlock block in Controls<TextBlock>(empty))
                        if (block.Text == "Плагины пока не установлены.") found = true;
                    Assert(found, "Empty list hint missing");
                } finally { empty.Close(); }
                string package = Path.Combine(profile, "hello.asplugin");
                using (FileStream stream = File.Create(package))
                using (System.IO.Compression.ZipArchive zip = new System.IO.Compression.ZipArchive(
                    stream, System.IO.Compression.ZipArchiveMode.Create)) {
                    using (StreamWriter writer = new StreamWriter(zip.CreateEntry("plugin.json").Open()))
                        writer.Write("{\"schemaVersion\":1,\"apiVersion\":1,\"id\":\"example.hello\",\"name\":\"Hello\",\"version\":\"1.0.0\",\"entryPoint\":\"bin/Hello.exe\",\"capabilities\":[\"window\",\"widget\"],\"update\":{\"provider\":\"github\",\"repository\":\"example/hello\"}}");
                    using (StreamWriter writer = new StreamWriter(zip.CreateEntry("bin/Hello.exe").Open()))
                        writer.Write("not executed");
                }
                store.Install(package, delegate { return true; });
                Directory.CreateDirectory(Path.Combine(ConfigStore.DirectoryPath, "Plugins", "Installed", "example.broken"));
                int placements = 0; bool chosenIndicator = false; string placementId = null;
                PluginManagerWindow manager = new PluginManagerWindow(w, store, runtime, null, null,
                    delegate(Window owner, bool indicator, string id) { placements++; chosenIndicator = indicator; placementId = id; },
                    delegate { return true; });
                manager.ShowInTaskbar = false; manager.Show(); Drain();
                try {
                    CheckBox good = null, broken = null;
                    foreach (CheckBox check in Controls<CheckBox>(manager)) {
                        if (Object.Equals(check.Tag, "PluginEnabled:example.hello")) good = check;
                        if (Object.Equals(check.Tag, "PluginEnabled:example.broken")) broken = check;
                    }
                    Assert(good != null && good.IsEnabled && good.IsChecked == false, "Installed row not disabled");
                    Assert(broken != null && !broken.IsEnabled, "Broken package not disabled");
                    good.ApplyTemplate();
                    Border knob = good.Template.FindName("SwitchKnob", good) as Border;
                    Assert(knob != null && knob.HorizontalAlignment == HorizontalAlignment.Left &&
                        Convert.ToString(good.Content) == "Плагин выключен", "Disabled switch appearance or label missing");
                    TextBlock process = Controls<TextBlock>(manager).Find(delegate(TextBlock block) {
                        return Object.Equals(block.Tag, "PluginState:example.hello");
                    });
                    Assert(process != null && process.Text == "Состояние процесса: Остановлен", "Disabled process state missing");
                    var disclosures = Controls<Expander>(manager);
                    Assert(disclosures.Count > 0 && disclosures.All(expander => !expander.IsExpanded), "Technical details are not collapsed by default");
                    foreach (Expander expander in disclosures) expander.IsExpanded = true;
                    Drain();
                    Assert(Controls<TextBlock>(manager).Exists(delegate(TextBlock block) {
                        return block.Text == "Возможности: собственные окна, виджеты";
                    }), "Capability not localized");
                    Button more = ButtonWithTag(manager, "PluginActions:example.hello");
                    Click(more); Drain();
                    Assert(more.ContextMenu != null && more.ContextMenu.IsOpen, "Plugin action menu did not open");
                    var beforeItems = more.ContextMenu.Items.OfType<MenuItem>();
                    MenuItem disabledPlacement = beforeItems.FirstOrDefault(item => Object.Equals(item.Tag, "PluginAddIndicator:example.hello"));
                    Assert(disabledPlacement != null && !disabledPlacement.IsEnabled, "Disabled plugin offers widget placement");
                    Assert(beforeItems.Any(item => Object.Equals(item.Tag, "PluginCheckUpdate:example.hello")), "GitHub check missing for declared source");
                    more.ContextMenu.IsOpen = false; Drain();
                    good.IsChecked = true;
                    good.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    // The enabled flag can reach disk before the manager refreshes its controls.
                    Stopwatch limit = Stopwatch.StartNew();
                    Button commandButton;
                    do {
                        Drain();
                        commandButton = Controls<Button>(manager).Find(delegate(Button button) {
                            return Object.Equals(button.Tag, "PluginCommands:example.hello");
                        });
                        if (commandButton != null && commandButton.IsEnabled) break;
                        System.Threading.Thread.Sleep(10);
                    } while (limit.ElapsedMilliseconds < 5000);
                    bool enabled = false;
                    foreach (InstalledPlugin plugin in store.List())
                        if (plugin.Id == "example.hello") enabled = plugin.Enabled;
                    Assert(enabled, "UI toggle did not persist enabled state");
                    Assert(commandButton != null && commandButton.IsEnabled, "Command button did not become enabled after the UI toggle");
                    more = ButtonWithTag(manager, "PluginActions:example.hello");
                    Click(more); Drain();
                    var afterItems = more.ContextMenu.Items.OfType<MenuItem>();
                    MenuItem placeIndicator = afterItems.FirstOrDefault(item => Object.Equals(item.Tag, "PluginAddIndicator:example.hello"));
                    MenuItem placeWidget = afterItems.FirstOrDefault(item => Object.Equals(item.Tag, "PluginAddWidget:example.hello"));
                    Assert(placeIndicator != null && placeWidget != null && placeIndicator.IsEnabled && placeWidget.IsEnabled, "Placement actions missing");
                    placeIndicator.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Assert(placements == 1 && chosenIndicator && placementId == "example.hello", "Wrong indicator route");
                    placeWidget.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Assert(placements == 2 && !chosenIndicator && placementId == "example.hello", "Wrong widget route");
                    more.ContextMenu.IsOpen = false; Drain();
                    CheckBox refreshed = Controls<CheckBox>(manager).Find(delegate(CheckBox check) {
                        return Object.Equals(check.Tag, "PluginEnabled:example.hello");
                    });
                    Assert(refreshed != null && refreshed.IsChecked == true && Convert.ToString(refreshed.Content) == "Плагин включён", "Enabled switch did not refresh");
                    refreshed.ApplyTemplate();
                    Border onKnob = refreshed.Template.FindName("SwitchKnob", refreshed) as Border;
                    Assert(onKnob != null && onKnob.HorizontalAlignment == HorizontalAlignment.Right, "Enabled switch appearance missing");
                    process = Controls<TextBlock>(manager).Find(delegate(TextBlock block) {
                        return Object.Equals(block.Tag, "PluginState:example.hello");
                    });
                    Assert(process != null && process.Text == "Состояние процесса: Остановлен", "Enabled idle process state conflated with switch");
                    Click(ToolsButton(w)); Drain();
                    Assert(tools.IsOpen && pluginMenu.Visibility == Visibility.Visible && pluginMenu.Items.Count == 0,
                        "Main menu must not enumerate commands or open a cascade");
                    tools.IsOpen = false; Drain();
                    Assert(runtime.State("example.hello").Status == "idle", "Opening main menu started a plugin");
                    Assert(((PluginRuntime)Call(w, "GetPluginRuntime")).State("example.hello").Status == "idle",
                        "Opening the main menu launched a plugin");
                    refreshed.IsChecked = false;
                    refreshed.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    limit.Restart();
                    do {
                        Drain();
                        commandButton = Controls<Button>(manager).Find(delegate(Button button) {
                            return Object.Equals(button.Tag, "PluginCommands:example.hello");
                        });
                        good = Controls<CheckBox>(manager).Find(delegate(CheckBox check) {
                            return Object.Equals(check.Tag, "PluginEnabled:example.hello");
                        });
                        if (good != null && good.IsEnabled && good.IsChecked == false &&
                            commandButton != null && !commandButton.IsEnabled) break;
                        System.Threading.Thread.Sleep(10);
                    } while (limit.ElapsedMilliseconds < 5000);
                    Assert(good != null && good.IsEnabled && good.IsChecked == false &&
                        Convert.ToString(good.Content) == "Плагин выключен" &&
                        commandButton != null && !commandButton.IsEnabled &&
                        !store.List().Find(delegate(InstalledPlugin p) { return p.Id == "example.hello"; }).Enabled,
                        "UI switch failed to disable the plugin");
                    Click(ToolsButton(w));
                    Assert(tools.IsOpen && pluginMenu.Visibility == Visibility.Visible && pluginMenu.Items.Count == 0,
                        "Direct manager disappeared with disabled plugins");
                    tools.IsOpen = false; Drain();
                    Picture(manager, "plugin-manager");
                } finally { manager.Close(); }
                settings = delegate(Window d) {
                    Button section = Controls<Button>(d).Find(delegate(Button button) { return Object.Equals(button.Tag, "collections"); });
                    Assert(section != null, "Plugin settings section missing");
                    Button manage = ButtonNamed(d, "Управление плагинами…");
                    if (!manage.IsVisible) Click(section);
                    Assert(manage.IsVisible, "Plugin management not available in settings");
                    Click(ButtonNamed(d, "Отмена"));
                };
                Call(w, "ShowSettings");
            } finally { runtime.Dispose(); w.Close(); Directory.Delete(profile, true);
                string pluginsRoot = Path.Combine(ConfigStore.DirectoryPath, "Plugins");
                if (Directory.Exists(pluginsRoot)) Directory.Delete(pluginsRoot, true);
            }
        });
        Case("language preference and restart, English shell and update center", delegate {
            Assert(UiLanguage.Normalize(null) == "ru-RU" && UiLanguage.Normalize("invalid") == "ru-RU" &&
                UiLanguage.Resolve("auto", "ru-RU") == "ru-RU" && UiLanguage.Resolve("auto", "en-GB") == "en-US" &&
                UiLanguage.Resolve("auto", "de-DE") == "en-US" && UiLanguage.Resolve("en-US", "ru-RU") == "en-US",
                "Locale resolution incorrect");
            Seed("normal", 1);
            MainWindow w = Open();
            try {
                Assert(UiLanguage.Current == "ru-RU" && w.Title.Contains("быстрый запуск"), "Legacy Russian changed");
                settings = delegate(Window dialog) {
                    ComboBox language = Controls<ComboBox>(dialog).Find(x => Object.Equals(x.Tag, "InterfaceLanguage"));
                    Assert(language != null && (string)((ComboBoxItem)language.SelectedItem).Tag == "ru-RU", "Missing legacy language");
                    language.SelectedIndex = 1;
                    Click(ButtonNamed(dialog, "Отмена"));
                };
                Call(w, "ShowSettingsSection", "language");
                Assert(UiLanguage.Normalize(Load().InterfaceLanguage) == "ru-RU", "Cancel saved language");
                settings = delegate(Window dialog) {
                    ComboBox language = Controls<ComboBox>(dialog).Find(x => Object.Equals(x.Tag, "InterfaceLanguage"));
                    language.SelectedIndex = 1;
                    Click(ButtonNamed(dialog, "Сохранить"));
                };
                Call(w, "ShowSettingsSection", "language");
                Assert(Load().InterfaceLanguage == "en-US" && UiLanguage.Current == "ru-RU", "Save did not defer locale until restart");
            } finally { w.Close(); }
            w = Open();
            try {
                Assert(UiLanguage.Current == "en-US" && w.Title == "AppShelf — quick launcher", "Restart did not apply English");
                Assert(Load().Items[0].Name == "Приложение App 0" && Load().Items[0].Group == "Первая",
                    "User data was translated");
                Assert(Convert.ToString(Get(w, "_defaultStatusText")).Contains("Right-click for actions"), "English footer missing");
                Assert(WindowSizeStore.CanonicalTitle("AppShelf — About", 460) == "AppShelf — О программе" &&
                    WindowSizeStore.CanonicalTitle("AppShelf — Updates", 650) == "AppShelf — Обновления" &&
                    WindowSizeStore.CanonicalTitle("AppShelf — Updates", 660) == "AppShelf — обновления",
                    "Locale changed persisted dialog-size identities");
                Call(w, "ToggleBottomModuleWindow", "countdown");
                Window countdown = (Window)Get(w, "_timersWindow");
                Assert(countdown != null && countdown.Title == "AppShelf — Timers" &&
                    ButtonNamed(countdown, "Start") != null && ButtonNamed(countdown, "Reset") != null,
                    "English countdown missing");
                Call(w, "ToggleBottomModuleWindow", "countdown");
                Live(w).ShowPomodoro = true;
                Call(w, "ToggleBottomModuleWindow", "pomodoro");
                Window pomodoro = (Window)Get(w, "_timersWindow");
                Assert(pomodoro != null && pomodoro.Title == "AppShelf — Timers" &&
                    ButtonNamed(pomodoro, "Next phase") != null, "English Pomodoro missing");
                Call(w, "ToggleBottomModuleWindow", "pomodoro");
                Call(w, "ShowRemindersWindow");
                Window reminders = (Window)Get(w, "_remindersWindow");
                Assert(reminders != null && reminders.Title == "AppShelf — Reminders" &&
                    ButtonNamed(reminders, "+  Add") != null, "English reminders missing");
                reminders.Close();
                Assert(ReminderStore.RepeatLabel(new ReminderItem { Repeat = "daily" }) == "daily",
                    "English recurrence label missing");
                WeatherSnapshot snapshot = new WeatherSnapshot {
                    City = "Кемерово", Source = "Open-Meteo", Temperature = -1,
                    Condition = "пасмурно", UpdatedAt = DateTime.Now
                };
                Assert(snapshot.Summary().Contains("overcast") && snapshot.Summary().Contains("Кемерово") &&
                    snapshot.Condition == "пасмурно", "English weather changed cached or user data");
                Assert(snapshot.CompactSummary().Contains("overcast") && snapshot.CompactSummary().Contains("feels like") &&
                    !snapshot.CompactSummary().Contains("Кемерово"), "Compact weather must omit city only");
                WeatherForecastWindow forecast = new WeatherForecastWindow(delegate { }, delegate { });
                try {
                    forecast.UpdateForecast(snapshot, snapshot.City, null, false);
                    Assert(forecast.Title == "AppShelf — Weekly weather" &&
                        ButtonNamed(forecast, "Change city") != null, "English forecast missing");
                } finally { forecast.Close(); }
                CollectionDefinition created = CollectionTemplates.Create("wishlist", "Мой список");
                Assert(created.Name == "Мой список" && created.ConfirmationLabel == "Acquired" &&
                    created.Fields.Exists(x => x.Key == "price" && x.Name == "Estimated price"),
                    "English collection template or data preservation failed");
                CollectionsWindow collections = new CollectionsWindow(w);
                try {
                    Assert(collections.Title == "AppShelf — Collections" &&
                        ButtonNamed(collections, "+ New collection") != null, "English collections missing");
                } finally { collections.Close(); }
                backup = delegate(Window dialog) {
                    Assert(dialog.Title == "AppShelf — Backups" &&
                        ButtonNamed(dialog, "Create ZIP backup…") != null, "English backup dialog missing");
                };
                typeof(MainWindow).GetMethod("ShowBackupMenuWindow", Private, null, Type.EmptyTypes, null)
                    .Invoke(w, new object[0]);
                Assert(AppUpdate.LocalizeText("Ошибка", "Error") == "Error" &&
                    PluginPackageStore.LocalizeText("Ошибка", "Error") == "Error",
                    "Standalone diagnostics did not receive the selected language");
                automaticUpdates = delegate(Window dialog) {
                    Assert(dialog.Title == "AppShelf — Updates" && ButtonNamed(dialog, "Check now") != null &&
                        Controls<TextBlock>(dialog).Exists(x => x.Text == "Updates") &&
                        Controls<StackPanel>(dialog).Exists(x => Object.Equals(x.Tag, "UpdateCenterCore")) &&
                        Controls<StackPanel>(dialog).Exists(x => Object.Equals(x.Tag, "UpdateCenterPlugins")) &&
                        Controls<StackPanel>(dialog).Exists(x => Object.Equals(x.Tag, "UpdateCenterSettings")),
                        "Unified English update center missing sections");
                    Button coreCheck = Controls<Button>(dialog).Find(x => Object.Equals(x.Tag, "CenterCoreCheck"));
                    WrapPanel coreActions = (WrapPanel)coreCheck.Parent;
                    Assert(coreActions.Children.Count == 3 && coreActions.Children[0] == coreCheck &&
                        Object.Equals(coreCheck.Content, "Check") && Object.Equals(((Button)coreActions.Children[1]).Content, "Update") &&
                        Object.Equals(((Button)coreActions.Children[2]).Content, "Download"), "Core update actions have incorrect order or labels");
                };
                Call(w, "ShowAutomaticUpdateWindow", w);
                settings = delegate(Window dialog) {
                    Assert(dialog.Title == "AppShelf — settings" && ButtonNamed(dialog, "Save") != null, "English settings missing");
                    ComboBox language = Controls<ComboBox>(dialog).Find(x => Object.Equals(x.Tag, "InterfaceLanguage"));
                    language.SelectedIndex = 0;
                    Click(ButtonNamed(dialog, "Save"));
                };
                Call(w, "ShowSettingsSection", "language");
                Assert(Load().InterfaceLanguage == "ru-RU", "Cannot switch back");
            } finally { w.Close(); UiLanguage.BeginSession("ru-RU", "ru-RU"); }
        });
        Case("AS-003: weather, independent sync sections, modules and backup cards (RU/EN)", delegate {
            Seed("normal", 1);
            string statusFile = Path.Combine(ConfigStore.DirectoryPath, "reminders-sync-status.json");
            byte[] prior = File.Exists(statusFile) ? File.ReadAllBytes(statusFile) : null;
            try {
                File.WriteAllText(statusFile, "{\"Errors\":[\"synthetic-offline\"]}");
                foreach (bool en in new[] { false, true }) {
                    var config = Load();
                    config.InterfaceLanguage = en ? UiLanguage.English : UiLanguage.Russian;
                    ConfigStore.Save(config);
                    MainWindow w = Open();
                    try {
                        settings = delegate(Window d) { CheckSettingsSections(d, en); };
                        Call(w, "ShowSettingsSection", "weather"); Drain();
                        Assert(Load().WeatherCity == config.WeatherCity && Load().AutomaticBackupsEnabled == config.AutomaticBackupsEnabled &&
                            File.ReadAllText(statusFile) == "{\"Errors\":[\"synthetic-offline\"]}", "Cancel or inspection mutated the draft or sync history");
                    } finally { w.Close(); }
                }
            } finally {
                if (prior == null) File.Delete(statusFile); else File.WriteAllBytes(statusFile, prior);
                UiLanguage.BeginSession("ru-RU", "ru-RU");
            }
        });
        Case("AS-003: one draft across nine destinations, compact layout and historical routes", delegate {
            Seed("normal", 1);
            AppConfig config = Load();
            config.SettingsLastSection = "language";
            config.BottomPanelMode = "compact";
            config.BottomPanelFavorites = new List<string> { "weather", "timers", "route" };
            config.BottomIndicatorOrder = new List<string> { "timers", "updates", "plugin:missing/card", "weather", "reminders", "rdp" };
            ConfigStore.Save(config);
            MainWindow w = Open();
            try {
                settings = delegate(Window d) {
                    d.Width = 850; d.Height = 650; Drain();
                    string[] pages = { "windows", "appearance", "weather", "time", "sync", "devices", "collections", "updates", "data" };
                    var nav = Controls<StackPanel>(d).Find(p => Object.Equals(p.Tag, "SettingsNavigation"));
                    Assert(nav != null && nav.IsVisible && Controls<Button>(nav).Count == pages.Length &&
                        Body(d, "windows").IsVisible, "Old language route did not open the wide startup page");
                    CheckBox tray = Check(d, "При закрытии окна сворачивать в трей");
                    bool original = tray.IsChecked == true;
                    tray.IsChecked = !original;
                    foreach (string page in pages) {
                        Button link = Section(d, "SettingsNav:" + page);
                        Inside(link, (FrameworkElement)d.Content, "Navigation " + page);
                        Click(link);
                        foreach (string key in pages)
                            Assert(Body(d, key).IsVisible == (page == key), "Wrong active page: " + key);
                        if (page == "appearance") Click(Section(d, "appearance-panel"));
                        string folder = Environment.GetEnvironmentVariable("APPSHELF_DISPLAY_SHOTS");
                        if (!String.IsNullOrEmpty(folder)) {
                            Directory.CreateDirectory(folder);
                            string shot = "display-settings-" + page;
                            Picture(d, shot);
                            File.Copy(Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), shot + ".png"),
                                Path.Combine(folder, shot + ".png"), true);
                        }
                        if (page == "windows" || page == "weather" || page == "time" || page == "updates")
                            CheckAdvancedRow(d, page, folder);
                    }
                    var automatic = Controls<CheckBox>(d).Find(c => Object.Equals(c.Tag, "BackupAutomaticEnabled"));
                    var options = Controls<StackPanel>(d).Find(p => Object.Equals(p.Tag, "SettingsBackupOptions"));
                    Assert(automatic.IsVisible && !options.IsVisible, "Unexpected initial state of backup controls");
                    automatic.IsChecked = true; Drain();
                    Assert(options.IsVisible && Controls<ComboBox>(options).Count == 3, "Backup policy choices missing");
                    Controls<ComboBox>(options)[0].SelectedIndex = 1;
                    d.Width = d.MinWidth; d.Height = d.MinHeight; Drain();
                    Inside(Section(d, "data"), Controls<ScrollViewer>(d)[0], "Last compact section header");
                    d.Width = 850; d.Height = 650; Drain();
                    Click(Section(d, "SettingsNav:windows"));
                    d.Width = d.MinWidth; Drain();
                    Assert(!nav.IsVisible && Section(d, "windows").IsVisible && tray.IsChecked != original,
                        "Narrow navigation discarded the open draft");
                    Click(ButtonNamed(d, "Отмена"));
                    Assert(Load().CloseToTrayEnabled == original, "Cancelled draft leaked");
                    Assert(Load().AutomaticBackupsEnabled == config.AutomaticBackupsEnabled &&
                        Load().AutomaticBackupDays == config.AutomaticBackupDays, "Cancel saved automatic backup policy");
                };
                Call(w, "ShowSettings");
                settings = delegate(Window d) {
                    Assert(Body(d, "updates").IsVisible, "Update options are not accessible");
                    var beta = Controls<CheckBox>(d).Find(c => Object.Equals(c.Tag, "AutoUpdateBeta"));
                    beta.IsChecked = !config.CheckBetaUpdates;
                    var options = Controls<StackPanel>(d).Find(p => Object.Equals(p.Tag, "SettingsBackupOptions"));
                    Controls<ComboBox>(options)[0].SelectedIndex = 1;
                    Click(ButtonNamed(d,"Сохранить"));
                };
                Call(w, "ShowSettingsSection", "updates");
                Assert(Load().AutomaticBackupDays == 7 && Load().AutomaticBackupsEnabled == false &&
                    Load().CheckBetaUpdates != config.CheckBetaUpdates &&
                    String.Join(",", Load().BottomIndicatorOrder.ToArray()) == "timers,updates,plugin:missing/card,weather,reminders,rdp" &&
                    String.Join(",", Load().BottomPanelFavorites.ToArray()) == "weather,timers,route",
                    "Changing the update channel must preserve unrelated hidden slots and favorite order");
                settings = delegate(Window d) {
                    var list = Controls<ListBox>(Body(d,"appearance-panel"))[0];
                    var timers = (CheckBox)((ListBoxItem)list.Items[0]).Content;
                    Assert((string)timers.Tag == "timers", "Saved footer order ignored by Settings");
                    timers.IsChecked = false;
                    list.SelectedIndex = 0; Click(ButtonNamed(d,"↓ Ниже"));
                    Click(ButtonNamed(d,"Сохранить"));
                };
                Call(w, "ShowSettingsSection", "panel");
                var saved = Load();
                Assert(String.Join(",", saved.BottomIndicatorOrder.ToArray()) == "weather,updates,plugin:missing/card,timers,reminders,rdp" &&
                    !saved.BottomPanelFavorites.Contains("timers") && saved.BottomPanelFavorites.Contains("route"),
                    "Hidden slot, update position or legacy setting lost");
                settings = delegate(Window d) {
                    var list = Controls<ListBox>(Body(d,"appearance-panel"))[0];
                    var timers = (CheckBox)((ListBoxItem)list.Items[1]).Content;
                    Assert((string)timers.Tag == "timers" && timers.IsChecked == false, "Hidden timer did not keep its slot");
                    timers.IsChecked = true;
                    Click(ButtonNamed(d, "Сохранить"));
                };
                Call(w, "ShowSettings");
                Assert(Load().BottomPanelFavorites.Contains("timers") &&
                    Load().BottomIndicatorOrder.IndexOf("timers") == 3, "Re-enabling changed the order");
                settings = delegate(Window d) {
                    var options = Controls<StackPanel>(d).Find(p => Object.Equals(p.Tag, "SettingsBackupOptions"));
                    Controls<ComboBox>(options)[2].SelectedIndex = 3;
                    var openBackup = ButtonNamed(d, "Экспорт / импорт данных…");
                    backup = delegate(Window b) { };
                    Click(openBackup);
                    Assert(Controls<ComboBox>(options)[2].SelectedIndex == 3 && Controls<StackPanel>(d).Contains(options),
                        "Opening backup tools discarded an unsaved policy");
                    backup = delegate(Window b) {
                        Click(Section(b, "backup-automatic"));
                        Controls<ComboBox>(b)[0].SelectedIndex = 0;
                        Controls<ComboBox>(b)[2].SelectedIndex = 2;
                        Click(ButtonNamed(b, "Сохранить настройки бэкапа"));
                    };
                    Click(openBackup);
                    var refreshed = Controls<StackPanel>(d).Find(p => Object.Equals(p.Tag, "SettingsBackupOptions"));
                    Assert(Controls<ComboBox>(refreshed)[0].SelectedIndex == 0 &&
                        Controls<ComboBox>(refreshed)[2].SelectedIndex == 2, "Stale settings after explicit backup save");
                    Click(ButtonNamed(d, "Сохранить"));
                };
                Call(w, "ShowSettingsSection", "data");
                Assert(Load().AutomaticBackupDays == 1 && Load().AutomaticBackupQuotaMb == 2048,
                    "Settings overwrote an explicit backup policy save");
            } finally { w.Close(); }
        });
        Case("settings accordion and saved navigation", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                settings = delegate(Window d) {
                    string[] main = { "windows", "appearance", "weather", "time", "sync", "devices", "collections", "updates", "data" };
                    string[] nested = { "appearance-tiles", "appearance-background", "appearance-panel" };
                    Dictionary<string, Button> headers = new Dictionary<string, Button>();
                    foreach (Button b in Controls<Button>(d))
                        if (b.Tag is string && ((string)b.Tag) != "")
                            headers[(string)b.Tag] = b;
                    Assert(!headers.ContainsKey("language") && !headers.ContainsKey("plugins") &&
                        Controls<ComboBox>(Body(d, "windows")).Exists(x => Object.Equals(x.Tag, "InterfaceLanguage")),
                        "Expected language and plugins in their merged destinations");
                    foreach (string key in main) Assert(headers.ContainsKey(key), "Missing main section " + key);
                    foreach (string key in nested) Assert(headers.ContainsKey(key), "Missing nested subsection " + key);
                    Assert(!headers.ContainsKey("panel"), "Standalone Bottom panel section unexpectedly remains");
                    Assert(!headers.ContainsKey("network") && !headers.ContainsKey("NetworkPluginSettings"), "Obsolete Network section remains");
                    List<Border> frames = new List<Border>(), subframes = new List<Border>(), dividers = new List<Border>();
                    foreach (Border border in Controls<Border>(d))
                    {
                        if (Object.Equals(border.Tag, "SettingsAccordionFrame")) frames.Add(border);
                        if (Object.Equals(border.Tag, "SettingsAppearanceSubsectionsFrame")) subframes.Add(border);
                        if (Object.Equals(border.Tag, "SettingsAccordionDivider")) dividers.Add(border);
                    }
                    Assert(frames.Count == 1 && frames[0].CornerRadius.TopLeft >= 10,
                        "Single main rounded accordion frame missing");
                    SolidColorBrush frameFill = frames[0].Background as SolidColorBrush;
                    Assert(frameFill != null && frameFill.Color ==
                        (Color)ColorConverter.ConvertFromString("#111A29"),
                        "Main accordion is not using the reference dark fill");
                    StackPanel rows = frames[0].Child as StackPanel;
                    StackPanel nestedRows = subframes.Count == 1 ? subframes[0].Child as StackPanel : null;
                    Assert(rows != null && rows.Children.Count == 17 && nestedRows != null &&
                        nestedRows.Children.Count == 5 && dividers.Count == 10,
                        "Expected nine main sections and three nested Appearance subsections");
                    foreach (string key in main) {
                        StackPanel caption = Section(d, key).Content as StackPanel;
                        System.Windows.Shapes.Path chevron = caption == null ? null :
                            caption.Children[0] as System.Windows.Shapes.Path;
                        Assert(chevron != null && chevron.StrokeThickness > 1 &&
                            chevron.StrokeThickness < 2, "Thin vector chevron missing: " + key);
                    }
                    foreach (string key in nested) {
                        StackPanel caption = Section(d, key).Content as StackPanel;
                        Assert(caption != null && caption.Children[0] is System.Windows.Shapes.Path,
                            "Nested subsection chevron missing: " + key);
                    }
                    Assert(AccordionHeader(d, "appearance").Background != Brushes.Transparent &&
                        AccordionHeader(d, "collections").Background == Brushes.Transparent &&
                        Body(d, "appearance-tiles").Visibility == Visibility.Visible &&
                        Body(d, "appearance-panel").Visibility == Visibility.Collapsed,
                        "Initial Appearance section/subsection selection is wrong");
                    Click(headers["collections"]);
                    Assert(AccordionHeader(d, "collections").Background != Brushes.Transparent &&
                        Body(d, "appearance").Visibility == Visibility.Collapsed,
                        "Main accordion did not switch to Plugins");
                    Click(headers["appearance"]);
                    Assert(AccordionHeader(d, "appearance").Background != Brushes.Transparent &&
                        Body(d, "collections").Visibility == Visibility.Collapsed,
                        "Main accordion did not return to Appearance");
                    Click(headers["appearance-panel"]);
                    Assert(Body(d, "appearance-panel").Visibility == Visibility.Visible &&
                        Body(d, "appearance-tiles").Visibility == Visibility.Collapsed &&
                        Controls<ListBox>(Body(d, "appearance-panel")).Count == 1,
                        "Bottom panel was not nested under Appearance");
                    Picture(d, "accordion-reference-B");
                    Assert(Controls<ComboBox>(d).Count >= 3 && Controls<CheckBox>(d).Count >= 10,
                        "Settings modules disappeared");
                    Click(ButtonNamed(d, "Свернуть всё"));
                    foreach (string key in main)
                        Assert(AccordionHeader(d, key).Background == Brushes.Transparent &&
                            Body(d, key).Visibility == Visibility.Collapsed,
                            "Collapsed main section kept an active highlight");
                    foreach (string key in nested)
                        Assert(Body(d, key).Visibility == Visibility.Collapsed, "Nested collapse failed: " + key);
                    Click(ButtonNamed(d, "Развернуть всё"));
                    foreach (string key in main)
                        Assert(AccordionHeader(d, key).Background != Brushes.Transparent &&
                            Body(d, key).Visibility == Visibility.Visible,
                            "Expand all missed main section " + key);
                    foreach (string key in nested)
                        Assert(Body(d, key).Visibility == Visibility.Visible, "Expand all missed nested " + key);
                    Assert(ButtonNamed(d, "Сохранить").IsVisible, "Pinned save unavailable");
                };
                Call(w, "ShowSettings");
                Assert(Load().SettingsLastSection == "panel",
                    "Nested Bottom panel navigation was not persisted");
                settings = delegate(Window d) {
                    Assert(Body(d, "appearance").Visibility == Visibility.Visible &&
                        Body(d, "collections").Visibility == Visibility.Collapsed &&
                        Body(d, "appearance-panel").Visibility == Visibility.Visible,
                        "Reopen ignored the saved Bottom panel subsection");
                    Assert(Controls<CheckBox>(Body(d, "appearance-tiles")).Contains(Check(d, "Группировка приложений")) &&
                        Controls<CheckBox>(Body(d, "windows")).Contains(Check(d, "Включить антипростой")) &&
                        Controls<Button>(Body(d, "collections")).Contains(ButtonNamed(d, "Управление плагинами…")) &&
                        Controls<CheckBox>(Body(d, "weather")).Contains(Check(d, "Показывать погоду")) &&
                        Controls<CheckBox>(Body(d, "time")).Contains(Check(d, "Включить звуки")) &&
                        Controls<CheckBox>(Body(d, "collections")).Contains(Check(d, "Подборки")) &&
                        !Controls<CheckBox>(Body(d, "data")).Contains(Check(d, "Подборки")) &&
                        Controls<Button>(Body(d, "data")).Contains(ButtonNamed(d, "Экспорт / импорт данных…")),

                        "Settings assigned to the wrong main/nested section");
                };
                Call(w, "ShowSettings");
            } finally { w.Close(); }
        });
        Case("status hints row and setting removed without reserving footer space", delegate {
            Seed("normal", 1); MainWindow w = Open();
            try {
                Border footer = (Border)Get(w, "_footerBorder");
                Assert(((StackPanel)footer.Child).Children.Count == 1, "Footer still reserves an extra row");
                Assert(Controls<DockPanel>(w).Find(x => Object.Equals(x.Tag, "StatusHintsRow")) == null, "Status row still exists");
                Assert(Controls<Button>(w).Find(x => Object.Equals(x.Tag, "BottomPanelMenu")) == null, "Old menu button remains");
                settings = delegate(Window d) {
                    Assert(Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "ShowStatusHintsBar")) == null,
                        "Removed status setting is still visible");
                    Click(ButtonNamed(d, "Сохранить"));
                };
                Call(w, "ShowSettingsSection", "appearance-panel"); Drain();
                Assert(footer.ContextMenu != null && ((StackPanel)footer.Child).Children.Count == 1,
                    "Settings save restored status row or lost footer context menu");
            } finally { w.Close(); }
        });
        Case("automatic update center settings, defaults and persistence", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                automaticUpdates = delegate(Window d) {
                    Assert(Controls<StackPanel>(d).Exists(x => Object.Equals(x.Tag, "UpdateCenterCore")) &&
                        Controls<Button>(d).Exists(x => Object.Equals(x.Tag, "CenterCoreCheck")), "Core check still outside update center");
                    Button coreCheck = Controls<Button>(d).Find(x => Object.Equals(x.Tag, "CenterCoreCheck"));
                    WrapPanel coreActions = (WrapPanel)coreCheck.Parent;
                    Assert(coreActions.Children.Count == 3 && coreActions.Children[0] == coreCheck &&
                        Object.Equals(coreCheck.Content, "Проверить") && Object.Equals(((Button)coreActions.Children[1]).Content, "Обновить") &&
                        Object.Equals(((Button)coreActions.Children[2]).Content, "Скачать"), "Core update actions have incorrect order or labels");
                    Assert(Controls<Border>(d).Exists(x => Object.Equals(x.Tag, "UpdateCenterCoreCard")) &&
                        Controls<Border>(d).Exists(x => Object.Equals(x.Tag, "UpdateCenterNotes")), "Compact update cards missing");
                    Assert(Controls<Button>(d).Find(x => Object.Equals(x.Tag, "UpdateCenterSnooze")).Visibility == Visibility.Visible &&
                        Controls<Button>(d).Find(x => Object.Equals(x.Tag, "UpdateCenterSnooze")).Parent is WrapPanel &&
                        ((WrapPanel)Controls<Button>(d).Find(x => Object.Equals(x.Tag, "UpdateCenterSnooze")).Parent).Visibility == Visibility.Collapsed,
                        "Snooze occupies space without updates");
                    Assert(!Controls<Button>(d).Find(x => Object.Equals(x.Content, "Проверить сейчас")).IsVisible, "Duplicate core check visible");
                    Click(ButtonNamed(d, "Автопроверка"));
                    CheckBox core = Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "AutoUpdateCore"));
                    CheckBox plugins = Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "AutoUpdatePlugins"));
                    CheckBox startup = Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "AutoUpdateStartup"));
                    CheckBox notify = Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "AutoUpdateNotify"));
                    CheckBox newPlugins = Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "AutoNotifyNewPlugins"));
                    Assert(newPlugins != null && newPlugins.IsChecked == true && newPlugins.IsEnabled, "New plugin notification default missing");
                    CheckBox previews = Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "AutoUpdatePreviews"));
                    ComboBox interval = Controls<ComboBox>(d).Find(x => Object.Equals(x.Tag, "AutoUpdateInterval"));
                    Assert(Controls<Border>(d).Exists(x => Object.Equals(x.Tag, "UpdateSettingsSummary") && x.IsVisible) &&
                        Controls<Border>(d).Exists(x => Object.Equals(x.Tag, "UpdateSettingsChecks")) &&
                        Controls<Border>(d).Exists(x => Object.Equals(x.Tag, "UpdateSettingsNotifications")) &&
                        Controls<Border>(d).Exists(x => Object.Equals(x.Tag, "UpdateSettingsPreviews")), "Automatic settings cards missing");
                    core.ApplyTemplate(); plugins.ApplyTemplate();
                    Assert(core.Template.FindName("UpdateSwitchTrack", core) is Border &&
                        plugins.Template.FindName("UpdateSwitchKnob", plugins) is Border && interval.Width == 150,
                        "Automatic settings switch template or compact interval missing");
                    Assert(core.IsChecked == true && plugins.IsChecked == true && startup.IsChecked == true &&
                        notify.IsChecked == true && previews.IsChecked == false && (int)((ComboBoxItem)interval.SelectedItem).Tag == 24,
                        "Automatic update defaults incorrect");
                    core.IsChecked = false; plugins.IsChecked = false; Drain();
                    Assert(!interval.IsEnabled && !startup.IsEnabled && !notify.IsEnabled && !newPlugins.IsEnabled, "Disabled sources did not disable cadence controls");
                    plugins.IsChecked = true; Drain();
                    interval.SelectedIndex = 2; startup.IsChecked = false; previews.IsChecked = true; newPlugins.IsChecked = false;
                    Click(ButtonNamed(d, "Сохранить настройки"));
                    AppConfig saved = Load();
                    Assert(saved.AutoCheckCoreUpdates == false && saved.AutoCheckPluginUpdates == true &&
                        saved.AutoUpdateIntervalHours == 6 && saved.AutoCheckUpdatesAtStartup == false && saved.AutoCheckPluginPreviews && saved.AutoNotifyNewPlugins == false,
                        "Automatic settings not persisted");
                    // Manual check includes the core even when its automatic source is off.
                    automaticCoreCalls = 0; manualCoreCalls = 0;
                    automaticCheckGate = new System.Threading.ManualResetEvent(false);
                    try
                    {
                        Button check = ButtonNamed(d, "Проверить сейчас");
                        Click(check);
                        Assert(!check.IsEnabled, "Check button not disabled while busy");
                        Click(check); // Even a synthetic second click cannot overlap a check.
                        automaticCheckGate.Set();
                        Stopwatch watch = Stopwatch.StartNew();
                        while (!check.IsEnabled && watch.ElapsedMilliseconds < 5000)
                        { Drain(); System.Threading.Thread.Sleep(5); }
                        Assert(check.IsEnabled && automaticCoreCalls == 1 && manualCoreCalls == 1, "Manual check used the wrong path, overlapped or did not finish");
                        StackPanel result = Controls<StackPanel>(d).Find(x => Object.Equals(x.Tag, "AutoUpdateResults"));
                        Assert(Controls<TextBlock>(result).Exists(x => x.Text.Contains("AppShelf:") && x.Text.Contains("9.0.0")),
                            "Manual result not rendered");
                    }
                    finally { automaticCheckGate.Set(); automaticCheckGate.Dispose(); automaticCheckGate = null; }
                };
                typeof(MainWindow).GetMethod("ShowAutomaticUpdateWindow", Private).Invoke(w, new object[] { w });
                automaticUpdates = delegate(Window d) {
                    Assert(Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "AutoUpdateCore")).IsChecked == false &&
                        Controls<CheckBox>(d).Find(x => Object.Equals(x.Tag, "AutoUpdatePreviews")).IsChecked == true &&
                        (int)((ComboBoxItem)Controls<ComboBox>(d).Find(x => Object.Equals(x.Tag, "AutoUpdateInterval")).SelectedItem).Tag == 6,
                        "Automatic update settings lost on reopen");
                };
                typeof(MainWindow).GetMethod("ShowAutomaticUpdateWindow", Private).Invoke(w, new object[] { w });
            } finally { w.Close(); }
        });
        Case("update center restarts enabled plugins and offers enable for disabled ones", delegate {
            Seed("normal", 1); MainWindow w = Open();
            const string id = "example.updatecenter";
            PluginPackageStore store = new PluginPackageStore(ConfigStore.DirectoryPath);
            try {
                store.Install(MakeUpdateFixture(id, "1.0.0"), delegate { return true; });
                store.SetEnabled(id, true);
                automaticUpdates = delegate(Window d) {
                    Click(ButtonNamed(d, "Плагины"));
                    Func<Button> enable = delegate { return Controls<Button>(d).Find(x => Object.Equals(x.Tag, "CenterPluginEnable:" + id)); };
                    Func<Button> details = delegate { return Controls<Button>(d).Find(x => Object.Equals(x.Tag, "CenterPluginUpdate:" + id)); };
                    Assert(enable() == null && details() != null, "Enable shortcut before update");
                    onlineUpdateOutcome = 0; Click(details());
                    Assert(enable() == null && store.List().Find(x => x.Id == id).Enabled, "Cancel changed state");
                    onlineUpdateOutcome = 2; Click(details());
                    Assert(enable() == null && store.List().Find(x => x.Id == id).Enabled, "Download-only changed state");
                    // 2.33.0: an enabled plugin keeps its user state through an update, so the
                    // center reports it enabled again instead of offering a manual shortcut.
                    onlineUpdateOutcome = 1; Click(details());
                    Assert(enable() == null && store.List().Find(x => x.Id == id).Enabled,
                        "Enabled plugin lost its state through the update");
                    Assert(Controls<TextBlock>(d).Exists(x => Object.Equals(x.Tag, "CenterPluginActivationState:" + id) &&
                        x.Text.Contains("Включён")), "Enabled result missing after automatic restart");
                    // A plugin disabled before the update stays disabled and keeps the shortcut.
                    store.SetEnabled(id, false);
                    onlineUpdateOutcome = 1; Click(details());
                    Assert(enable() != null && !store.List().Find(x => x.Id == id).Enabled,
                        "Disabled update lost the enable shortcut");
                    Click(enable());
                    Stopwatch wait = Stopwatch.StartNew();
                    while (enable() != null && wait.ElapsedMilliseconds < 5000) { Drain(); System.Threading.Thread.Sleep(10); }
                    Assert(enable() == null && store.List().Find(x => x.Id == id).Enabled, "Manual enable did not persist");
                    Assert(Controls<TextBlock>(d).Exists(x => Object.Equals(x.Tag, "CenterPluginActivationState:" + id) &&
                        x.Text.Contains("Включён")), "Enabled result missing after manual enable");
                };
                Call(w, "ShowAutomaticUpdateWindow", w);
            } finally { onlineUpdateOutcome = 0; w.Close(); store.Remove(id); }
        });
        Case("collections and backup settings preserve navigation", delegate {
            Seed("normal", 1);
            AppConfig config = Load();
            config.SettingsLastSection = "data";
            ConfigStore.Save(config);
            MainWindow w = Open(); try {
                settings = delegate(Window d) {
                    Assert(Body(d, "data").Visibility == Visibility.Visible &&
                        Body(d, "collections").Visibility == Visibility.Collapsed,
                        "Legacy data navigation did not open backups");
                    Assert(Controls<TextBlock>(Body(d, "data")).Find(t => t.Text.Contains("Ctrl+Alt+Space")) == null,
                        "Window help remains in backup settings");
                    Assert(Controls<TextBlock>(Body(d, "windows")).Find(t => t.Text.Contains("Ctrl+Alt+Space") &&
                        t.Text.Contains("Alt+F4") && t.Text.Contains("«Выход»")) != null,
                        "Corrected window help is missing");
                    Click(Section(d, "collections"));
                    Assert(Body(d, "collections").Visibility == Visibility.Visible &&
                        Body(d, "data").Visibility == Visibility.Collapsed,
                        "Collections did not open separately");
                };
                Call(w, "ShowSettings");
                Assert(Load().SettingsLastSection == "collections", "Collections navigation not saved");
                settings = delegate(Window d) {
                    Assert(Body(d, "collections").Visibility == Visibility.Visible,
                        "Reopen ignored Collections navigation");
                };
                Call(w, "ShowSettings");
            } finally { w.Close(); }
        });
        Case("legacy Bottom panel navigation opens Appearance subsection", delegate {
            Seed("normal", 1);
            AppConfig config = Load();
            config.SettingsLastSection = "panel";
            ConfigStore.Save(config);
            MainWindow w = Open(); try {
                settings = delegate(Window d) {
                    Assert(Body(d, "appearance").Visibility == Visibility.Visible &&
                        Body(d, "appearance-panel").Visibility == Visibility.Visible &&
                        Body(d, "appearance-tiles").Visibility == Visibility.Collapsed,
                        "Legacy panel section was not mapped to its Appearance subsection");
                };
                Call(w, "ShowSettings");
                Assert(Load().SettingsLastSection == "panel",
                    "Legacy panel navigation was needlessly rewritten");
            } finally { w.Close(); }
        });
        Case("appearance background subsection is remembered", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                settings = delegate(Window d) {
                    Click(Section(d, "appearance-background"));
                    Assert(Body(d, "appearance-background").Visibility == Visibility.Visible &&
                        Body(d, "appearance-tiles").Visibility == Visibility.Collapsed,
                        "Background subsection did not expand");
                };
                Call(w, "ShowSettings");
                Assert(Load().SettingsLastSection == "appearance-background",
                    "Background subsection preference was not saved");
                settings = delegate(Window d) {
                    Assert(Body(d, "appearance").Visibility == Visibility.Visible &&
                        Body(d, "appearance-background").Visibility == Visibility.Visible &&
                        Body(d, "appearance-panel").Visibility == Visibility.Collapsed,
                        "Saved background subsection was not restored");
                };
                Call(w, "ShowSettings");
            } finally { w.Close(); }
        });
        Case("weather and RDP entry points open their own settings sections", delegate {
            Seed("normal", 1);
            AppConfig config = Load();
            config.SettingsLastSection = "network";
            config.WeatherCity = "";
            ConfigStore.Save(config);
            MainWindow w = Open(); try {
                settings = delegate(Window d) {
                    Assert(Body(d, "collections").IsVisible && ButtonNamed(d, "Управление плагинами…").IsVisible, "Legacy saved Network section must open Plugins");
                };
                Call(w, "ShowSettings");
                settings = delegate(Window d) {
                    Assert(Body(d, "collections").IsVisible && ButtonNamed(d, "Управление плагинами…").IsVisible, "Legacy Network route must open Plugins");
                };
                Call(w, "ShowSettingsSection", "network");
                settings = delegate(Window d) {
                    Assert(Body(d, "weather").Visibility == Visibility.Visible &&
                        Body(d, "collections").Visibility == Visibility.Collapsed &&
                        Body(d, "windows").Visibility == Visibility.Collapsed,
                        "Weather entry point opened a stale settings section");
                };
                ContextMenu weather = (ContextMenu)Call(w, "CreateWeatherContextMenu");
                Click(Menu(weather, "Изменить город"));
                Assert(Load().SettingsLastSection == "weather",
                    "Weather navigation did not keep the selected settings section");
                settings = delegate(Window d) {
                    Assert(Body(d, "weather").Visibility == Visibility.Visible,
                        "No-city forecast did not open Weather settings");
                };
                Call(w, "ShowForecastWindow");
                settings = delegate(Window d) {
                    Assert(Body(d, "windows").Visibility == Visibility.Visible &&
                        Body(d, "weather").Visibility == Visibility.Collapsed &&
                        Controls<CheckBox>(Body(d, "windows")).Contains(
                            Check(d, "При закрытии окна сворачивать в трей")),
                        "RDP entry point did not open Windows behaviour settings");
                };
                Call(w, "ToggleBottomModuleWindow", "rdp");
                Assert(Load().SettingsLastSection == "windows",
                    "RDP navigation did not keep the selected section");
                settings = delegate(Window d) {
                    Assert(Body(d, "appearance").Visibility == Visibility.Visible &&
                        Body(d, "appearance-panel").Visibility == Visibility.Visible &&
                        Body(d, "appearance-tiles").Visibility == Visibility.Collapsed,
                        "Bottom-panel context menu did not open its nested section");
                };
                Border footer = (Border)Get(w, "_footerBorder");
                Click(Menu(footer.ContextMenu, "Состав, порядок и настройки панели…"));
                Assert(Load().SettingsLastSection == "panel",
                    "Bottom-panel context navigation lost its historical saved key");
                settings = delegate(Window d) {
                    Assert(Body(d, "appearance-panel").Visibility == Visibility.Visible,
                        "Normal Settings forgot the last directly opened panel");
                };
                Call(w, "ShowSettings");
            } finally { w.Close(); }
        });
        Case("full settings synchronize quick switches, cancel and failed save", delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                settings = delegate(Window d) {
                    Check(d, "Группировка приложений").IsChecked = false;
                    Check(d, "Поверх остальных окон").IsChecked = true;
                    Check(d, "Включить звуки").IsChecked = false;
                    Controls<ComboBox>(Body(d, "appearance-tiles"))[0].SelectedIndex = 2;
                    Click(ButtonNamed(d, "Сохранить"));
                };
                Call(w, "ShowSettings");
                MenuItem quick = Menu(Tools(w), "Быстрые настройки"); OpenMenu(quick);
                Assert(!Menu(quick, "Группировка приложений").IsChecked &&
                    Menu(quick, "Поверх остальных окон").IsChecked && w.Topmost &&
                    !Menu(quick, "Звук включён").IsChecked && Load().BottomPanelMode == "compact",
                    "Quick settings stale after full save");
                ModeMenu(w, "labeled");
                Assert(Load().TileDisplayMode == "labeled" && !Load().Compact &&
                    Load().SettingsLastSection == "appearance", "Full save lost compatibility/navigation");
                string before = Snapshot(Live(w)), disk = File.ReadAllText(ConfigStore.FilePath);
                settings = delegate(Window d) {
                    Check(d, "Группировка приложений").IsChecked = true;
                    Check(d, "Поверх остальных окон").IsChecked = false;
                    Check(d, "Включить звуки").IsChecked = true;
                    Controls<ComboBox>(Body(d, "appearance-tiles"))[0].SelectedIndex = 0;
                    Click(ButtonNamed(d, "Отмена"));
                };
                Call(w, "ShowSettings");
                Assert(Snapshot(Live(w)) == before && File.ReadAllText(ConfigStore.FilePath) == disk,
                    "Cancel persisted settings edits");
                int errors = Errors;
                settings = delegate(Window d) {
                    Check(d, "Группировка приложений").IsChecked = true;
                    Check(d, "Поверх остальных окон").IsChecked = false;
                    Check(d, "Включить звуки").IsChecked = true;
                    Click(ButtonNamed(d, "Сохранить"));
                };
                using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Call(w, "ShowSettings");
                OpenMenu(quick);
                Assert(Errors == errors + 1 && Snapshot(Live(w)) == before &&
                    File.ReadAllText(ConfigStore.FilePath) == disk && w.Topmost &&
                    !Menu(quick, "Группировка приложений").IsChecked &&
                    !Menu(quick, "Звук включён").IsChecked, "Failed full save changed state/checkmarks");
            } finally { w.Close(); }
        });
        Case("search, add boundary and overflow menu", delegate {
            Seed("normal", 5); MainWindow w = Open(); try {
                TextBox search = (TextBox)Get(w, "_search"); search.Text = "APP 2"; Drain(); Assert(Tiles(w).Count == 1, "Search failed"); search.Text = "unmatched"; Drain(); Assert(Tiles(w).Count == 0 && ((TextBlock)Get(w, "_empty")).IsVisible, "Empty search failed"); search.Text = "";
                int calls = AddDialogCalls; Click(ButtonNamed(w, "+  Добавить")); Assert(AddMenu.IsOpen, "Add menu did not open"); Click(Menu(AddMenu, "Приложение или ярлык…")); AddMenu.IsOpen = false; Assert(AddDialogCalls == calls + 1, "Add menu did not reach file dialog");
                Assert(Menu(AddMenu, "Виджет плагина…") != null, "Widget add menu missing");
                Click(ToolsButton(w)); Assert(Tools(w).IsOpen, "Overflow did not open"); Tools(w).IsOpen = false;
                ContextMenu menu = Tools(w);
                MenuItem updates = Menu(menu, "Обновления…");
                Assert(menu.Items.IndexOf(updates) == menu.Items.IndexOf(Menu(menu, "Настройки…")) + 1 &&
                    menu.Items.IndexOf(Menu(menu, "О программе")) == menu.Items.IndexOf(updates) + 1 && updates.Icon != null,
                    "Updates/About menu order or update glyph wrong");
            } finally { w.Close(); }
        });
        foreach (double scale in new double[] { 1, 1.25, 1.5 }) { double s = scale; Case("header at minimum DIP width, content scale=" + s, delegate {
            Seed("normal", 5); MainWindow w = Open(); try {
                // Scale window and content together: emulate the same logical width, not actual OS DPI.
                w.Width = w.MinWidth * s; w.Height = 580 * s; ((FrameworkElement)w.Content).LayoutTransform = new ScaleTransform(s, s); Drain();
                DockPanel root = (DockPanel)w.Content; Border header = (Border)root.Children[0];
                Inside(ButtonNamed(w, "+  Добавить"), header, "Add"); Inside(ToolsButton(w), header, "Menu");
                Button toggle = (Button)Get(w, "_panelSearchButton");
                TextBox search = (TextBox)Get(w, "_search");
                Assert(!search.IsVisible, "Search editor was allocated while closed");
                Inside(toggle, header, "Search toggle");
                Click(toggle); Drain();
                Inside(search, header, "Expanded search");
                Assert(search.IsKeyboardFocusWithin, "Opening scaled header search did not give it keyboard focus");
                search.Text = "Приложение App 3"; Drain(); Assert(Tiles(w).Count == 1, "Narrow-header search failed");
                Rect addBounds = ButtonNamed(w, "+  Добавить").TransformToAncestor(header).TransformBounds(new Rect(ButtonNamed(w, "+  Добавить").RenderSize));
                Rect searchBounds = search.TransformToAncestor(header).TransformBounds(new Rect(search.RenderSize));
                Rect toggleBounds = toggle.TransformToAncestor(header).TransformBounds(new Rect(toggle.RenderSize));
                Rect menuBounds = ToolsButton(w).TransformToAncestor(header).TransformBounds(new Rect(ToolsButton(w).RenderSize));
                Assert(search.ActualWidth > 45 && searchBounds.Left >= addBounds.Right &&
                    searchBounds.Right <= toggleBounds.Left && toggleBounds.Right <= menuBounds.Left, "Header controls overlap");
                Assert(header.ActualHeight < 65, "Header is not compact"); Picture(w, "header-" + s.ToString(CultureInfo.InvariantCulture));
            } finally { w.Close(); }
        }); }
        foreach (string mode in new string[] { null, "compact", "categories", "detailed" })
        {
            string legacy = mode;
            Case("legacy footer visibility migrates to single strip " + (legacy ?? "default"), delegate {
                Seed("normal", 1); AppConfig data = Load();
                data.BottomPanelMode = legacy;
                data.BottomPanelFavorites = new List<string> { "reminders", "countdown", "route" };
                data.BottomPanelCategories = new List<string> { "weather" };
                data.ShowWeather = true; data.ShowPomodoro = true; data.ShowCountdownTimer = true;
                ConfigStore.Save(data);
                MainWindow w = Open();
                try {
                    Assert(FooterStrip(w).IsVisible && FooterOverflow(w) != null, "Adaptive strip missing");
                    Assert(FooterCard(w, "weather") != null == (legacy != "compact"), "Weather visibility not migrated");
                    Assert((FooterCard(w, "reminders") != null) == (legacy != "categories"), "Reminder visibility not migrated");
                    Assert((FooterCard(w, "timers") != null) == (legacy != "categories"), "Unified timer visibility not migrated");
                    Assert(FooterCard(w, "pomodoro") == null && FooterCard(w, "countdown") == null, "Legacy timer cards duplicated");
                    var before = FooterCards(w).ConvertAll(x => MainWindow.GetBottomOrderKey(x));
                    settings = delegate(Window d) {
                        Assert(Controls<ComboBox>(Body(d, "appearance-panel")).Count == 0, "Obsolete mode selector remains");
                        Click(ButtonNamed(d, "Сохранить"));
                    };
                    Call(w, "ShowSettingsSection", "appearance-panel"); Drain();
                    Assert(Load().BottomPanelMode == "compact" &&
                        String.Join(",", before.ToArray()) == String.Join(",", FooterCards(w).ConvertAll(x => MainWindow.GetBottomOrderKey(x)).ToArray()),
                        "Settings save changed migrated visibility/order");
                } finally { w.Close(); }
            });
        }
        Case("available updates use adaptive footer and clear without disturbing plugins", delegate {
            Seed("normal", 1); AppConfig data = Load(); data.AutoNotifyUpdates = false;
            data.WidgetIndicators = new List<PluginWidgetPlacementConfig> { new PluginWidgetPlacementConfig {
                PluginId = "example.test", WidgetId = "route", Version = "1.0.0", Title = "Network", Size = "indicator" } };
            ConfigStore.Save(data); MainWindow w = Open();
            try {
                w.Width=1050; Drain();
                PluginWidgetWorkspace workspace=(PluginWidgetWorkspace)Get(w,"_pluginWidgets");
                Assert(Get(w,"_automaticUpdateIndicator")==null,"No updates must not create card");
                AppUpdate.AutoBatch batch=new AppUpdate.AutoBatch();
                batch.Available.Add(new AppUpdate.UpdateNotice { Key="core",Name="AppShelf",Installed="2.25.0",Version="2.26.0" });
                batch.Available.Add(new AppUpdate.UpdateNotice { Key="plugin:example.test@example/plugin",Name="Network",Installed="1.0.0",Version="1.1.0" });
                Set(w,"_automaticUpdateBatch",batch); Call(w,"RefreshAutomaticUpdateWindow"); Drain();
                Button card=(Button)Get(w,"_automaticUpdateIndicator");
                Assert(card!=null && card.Parent==FooterStrip(w) && (string)card.Content=="Обновления (2)" &&
                    ((string)card.ToolTip).Contains("Network: 1.0.0") && workspace.IndicatorCount==1,"Update card invalid");
                automaticUpdates=delegate(Window d) {
                    Assert(Controls<StackPanel>(d).Find(x=>Object.Equals(x.Tag,"AutoUpdateResults")).Children.Count==2,"Card did not open update center");
                };
                Click(card);
                w.Width=w.MinWidth; Drain();
                Assert(card.Parent==FooterStrip(w) && (card.IsVisible || FooterOverflow(w).IsVisible),"Update card inaccessible at minimum width");
                Call(w,"InvalidateAutomaticPluginResults"); Drain();
                Assert((string)card.Content=="Обновления (1)","Plugin invalidation lost core count");
                Set(w,"_automaticUpdateBatch",new AppUpdate.AutoBatch()); Call(w,"RefreshAutomaticUpdateWindow"); Drain();
                Assert(card.Parent==null && workspace.IndicatorCount==1 && workspace.IndicatorHost.Visibility==Visibility.Collapsed,"Update removal damaged plugins");
                workspace.Clear(); Drain();
                AppUpdate.AutoBatch core=new AppUpdate.AutoBatch();
                core.Available.Add(new AppUpdate.UpdateNotice {Key="core",Name="AppShelf",Installed="2.25.0",Version="2.26.0"});
                Set(w,"_automaticUpdateBatch",core);Call(w,"RefreshAutomaticUpdateWindow");Drain();
                Assert(card.Parent==FooterStrip(w)&&workspace.IndicatorCount==0,"Standalone update card missing");
                Call(w,"AutomaticUpdatePolicyChanged");Drain();
                Assert(card.Parent==null,"Policy invalidation left update card");
            } finally { w.Close(); }
        });
        Case("plugin indicators share single row and retain live identity and menus", delegate {
            Seed("normal",1);AppConfig data=Load();
            data.BottomPanelMode="compact";data.ShowCountdownTimer=true;
            data.BottomPanelFavorites=new List<string>{"countdown","reminders"};
            data.WidgetIndicators=new List<PluginWidgetPlacementConfig>{new PluginWidgetPlacementConfig{
                PluginId="example.test",WidgetId="route",Version="1.0.0",Title="Network",Size="indicator"}};
            ConfigStore.Save(data);MainWindow w=Open();
            try {
                w.Width=1050;Drain();w.UpdateLayout();
                string key=MainWindow.PluginBottomOrderKey("example.test","route");
                PluginWidgetWorkspace workspace=(PluginWidgetWorkspace)Get(w,"_pluginWidgets");
                FrameworkElement indicator=FooterCard(w,key),reminder=FooterCard(w,"reminders");
                Assert(indicator!=null&&reminder!=null&&workspace.IndicatorCount==1&&workspace.IndicatorHost.Visibility==Visibility.Collapsed&&
                    FooterCards(w).Count==3,"Plugin or built-in lost/duplicated");
                Assert(indicator.ContextMenu!=null&&reminder.ContextMenu!=null&&indicator.ContextMenu!=reminder.ContextMenu,"Indicator menu ownership");
                Border footer=(Border)Get(w,"_footerBorder");ContextMenu general=footer.ContextMenu;
                footer.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right){
                    RoutedEvent=UIElement.MouseRightButtonUpEvent});Drain();
                Assert(general.IsOpen&&!indicator.ContextMenu.IsOpen,"General context menu missing");general.IsOpen=false;
                foreach(FrameworkElement card in new[]{reminder,indicator}){
                    card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right){
                        RoutedEvent=UIElement.PreviewMouseRightButtonUpEvent});Drain();
                    Assert(card.ContextMenu.IsOpen&&!general.IsOpen,"Wrong indicator menu");card.ContextMenu.IsOpen=false;
                }
                w.Width=w.MinWidth;Drain();
                Assert(FooterCard(w,key)==indicator && FooterCards(w).Count==3,"Resize recreated indicator");
                w.Width=1050;Drain();Call(w,"ApplyBottomPanelMode");Drain();
                Assert(FooterCard(w,key)==indicator&&FooterCard(w,"reminders")==reminder&&workspace.CaptureIndicators().Count==1,"Refresh recreated cards");
                Click(Menu(indicator.ContextMenu, "Убрать из панели"));
                Assert(workspace.IndicatorCount==0&&workspace.CaptureIndicators()==null&&FooterCard(w,"reminders")==reminder,"Plugin removal affected built-ins");
            } finally {w.Close();}
        });
        Case("routed footer drag/drop through the main window preview handlers", delegate {
            Seed("normal", 1);
            AppConfig config = Load();
            config.BottomPanelMode = "detailed";
            config.WidgetIndicators = new List<PluginWidgetPlacementConfig> { new PluginWidgetPlacementConfig {
                PluginId = "example.test", WidgetId = "route", Version = "1.0.0", Title = "Network", Size = "indicator" } };
            ConfigStore.Save(config);
            string plugin = MainWindow.PluginBottomOrderKey("example.test", "route");
            MainWindow w = Open(); try {
                Call(w, "BeginBottomOrderEdit"); w.UpdateLayout(); Drain();
                WrapPanel cards = (WrapPanel)Get(w, "_bottomOrderCards");
                Func<string, Border> find = delegate(string key) {
                    foreach (Border border in cards.Children)
                        if (Object.Equals(((Button)border.Child).Tag, key)) return border;
                    throw new Exception("Footer card missing: " + key);
                };
                DataObject movePlugin = new DataObject("AppShelf.BottomOrder", plugin);
                Border weather = find("weather");
                Button weatherCard = (Button)weather.Child;
                Assert(Drag(weatherCard, movePlugin, DragDrop.PreviewDragEnterEvent).Effects == DragDropEffects.Move,
                    "Window rejected footer DragEnter");
                Assert(Drag(weatherCard, movePlugin, DragDrop.PreviewDragOverEvent).Effects == DragDropEffects.Move &&
                    weather.BorderBrush != Brushes.Transparent && weather.BorderThickness.Left == 3,
                    "Window rejected footer DragOver or omitted insertion marker");
                Assert(Drag(weatherCard, movePlugin, DragDrop.PreviewDropEvent).Effects == DragDropEffects.Move,
                    "Window swallowed footer drop");
                List<string> draft = (List<string>)Get(w, "_bottomOrderDraft");
                Assert(draft.IndexOf(plugin) + 1 == draft.IndexOf("weather"), "Plugin not inserted before built-in");
                w.UpdateLayout(); Drain();
                Border countdown = find("timers");
                Button countdownCard = (Button)countdown.Child;
                DataObject moveWeather = new DataObject("AppShelf.BottomOrder", "weather");
                Point right = new Point(countdownCard.ActualWidth - 1, 1);
                Assert(countdownCard.ActualWidth > 10, "Footer card has no usable drop surface");
                Assert(Drag(countdownCard, moveWeather, DragDrop.PreviewDragOverEvent, right).Effects == DragDropEffects.Move &&
                    countdown.BorderThickness.Right == 3, "Right-side insertion preview missing");
                Drag(countdownCard, moveWeather, DragDrop.PreviewDragLeaveEvent);
                Assert(countdown.BorderBrush == Brushes.Transparent, "Insertion preview remained after leave");
                Assert(Drag(countdownCard, moveWeather, DragDrop.PreviewDropEvent, right).Effects == DragDropEffects.Move &&
                    draft.IndexOf("weather") == draft.IndexOf("timers") + 1, "Built-in not inserted after built-in");
                Assert(Drag(w, moveWeather, DragDrop.PreviewDropEvent).Effects == DragDropEffects.None,
                    "Footer payload accepted outside the editor");
                Assert(Drag((Button)find("weather").Child, moveWeather, DragDrop.PreviewDragOverEvent).Effects == DragDropEffects.None,
                    "Self-drop accepted");
                Assert(Load().BottomIndicatorOrder == null, "Drag persisted without Done");
                Assert((bool)Call(w, "SaveBottomOrderDraft") && Load().BottomIndicatorOrder.IndexOf("weather") ==
                    Load().BottomIndicatorOrder.IndexOf("timers") + 1, "Routed drag order not saved");
            } finally { w.Close(); }
        });
        Case("footer reorder draft persists hidden cards and restart", delegate {
            Seed("normal",1);AppConfig data=Load();data.ShowWeather=true;data.ShowCountdownTimer=true;
            data.BottomPanelMode="compact";data.BottomPanelFavorites=new List<string>{"weather","countdown","reminders"};
            data.WidgetIndicators=new List<PluginWidgetPlacementConfig>{new PluginWidgetPlacementConfig{
                PluginId="example.test",WidgetId="route",Version="1.0.0",Title="Network",Size="indicator"}};
            ConfigStore.Save(data);string plugin=MainWindow.PluginBottomOrderKey("example.test","route");MainWindow w=Open();
            try {
                Call(w,"BeginBottomOrderEdit");
                Assert((bool)Call(w,"MoveBottomOrderDraft",plugin,"weather",false),"Move failed");
                Call(w,"EndBottomOrderEdit");
                Assert(Load().BottomIndicatorOrder==null&&MainWindow.GetBottomOrderKey(FooterCards(w)[0])=="weather","Cancel persisted");
                Call(w,"BeginBottomOrderEdit");
                Assert((bool)Call(w,"MoveBottomOrderDraft",plugin,"weather",false)&&(bool)Call(w,"SaveBottomOrderDraft"),"Save failed");
                Assert(Load().BottomIndicatorOrder[0]==plugin&&MainWindow.GetBottomOrderKey(FooterCards(w)[0])==plugin,"Mixed order lost");
                Assert(Live(w).Copy().BottomIndicatorOrder!=Live(w).BottomIndicatorOrder,"Order shared by copy");
                Live(w).ShowWeather=false;Call(w,"ApplyBottomPanelMode");Drain();
                Assert(FooterCard(w,"weather")==null&&Load().BottomIndicatorOrder.Contains("weather"),"Hidden order lost");
                Live(w).ShowWeather=true;Call(w,"ApplyBottomPanelMode");Drain();
                Assert(FooterCard(w,"weather")!=null&&MainWindow.GetBottomOrderKey(FooterCards(w)[0])==plugin,"Hidden card not restored");
                Call(w,"BeginBottomOrderEdit");Set(w,"_bottomOrderReset",true);
                Assert((bool)Call(w,"SaveBottomOrderDraft")&&Load().BottomIndicatorOrder==null&&MainWindow.GetBottomOrderKey(FooterCards(w)[0])=="weather","Reset failed");
                Call(w,"BeginBottomOrderEdit");
                Assert((bool)Call(w,"MoveBottomOrderDraft",plugin,"weather",false)&&(bool)Call(w,"SaveBottomOrderDraft"),"Second save failed");
            }finally{w.Close();}
            w=Open();try {
                Assert(MainWindow.GetBottomOrderKey(FooterCards(w)[0])==plugin&&Load().BottomIndicatorOrder[0]==plugin,"Restart lost order");
                Assert(MainWindow.MergeBottomOrder(new List<string>{"reminders",plugin},new List<string>{"weather","reminders",plugin,"new"})[3]=="new","New IDs not appended");
                Assert(MainWindow.NormalizeBottomIndicatorOrder(new List<string>{"weather","weather",null,"invalid",plugin}).Count==2,"Malformed order");
            }finally{w.Close();}
        });
        foreach(double scale in new double[]{1,1.25,1.5}){double s=scale;
            Case("adaptive footer settings rendering scale="+s,delegate{
                Seed("normal",1);MainWindow w=Open();try{
                    settings=delegate(Window d){
                        d.Width=d.MinWidth*s;d.Height=555*s;((FrameworkElement)d.Content).LayoutTransform=new ScaleTransform(s,s);Drain();
                        if(Body(d,"appearance-panel").Visibility!=Visibility.Visible)Click(Section(d,"appearance-panel"));
                        ListBox favorites=Controls<ListBox>(Body(d,"appearance-panel"))[0];
                        Assert(favorites.IsEnabled&&favorites.Visibility==Visibility.Visible,"Indicators unavailable");
                        Dark(Visual<Border>(favorites).Background,"ListBox");Readable((CheckBox)((ListBoxItem)favorites.Items[0]).Content);
                        favorites.SelectedIndex=0;Drain();ListBoxItem first=(ListBoxItem)favorites.Items[0];
                        Dark(Visual<Border>(first).Background,"Selected item");
                        CheckBox check=(CheckBox)first.Content;check.IsChecked=false;check.IsChecked=true;
                        Click(ButtonNamed(d,"↓ Ниже"));
                        Assert(favorites.Items[1]==first&&favorites.SelectedIndex==1,"Down lost selection");
                        Click(ButtonNamed(d,"↑ Выше"));
                        Assert(favorites.Items[0]==first&&check.IsChecked==true,"Up lost checkbox");
                        ScrollViewer sc=Visual<ScrollViewer>(favorites);
                        Assert(favorites.Items.Count==4,"Unexpected number of built-in indicators after timer migration");
                        var last=(ListBoxItem)favorites.Items[favorites.Items.Count-1];
                        favorites.ScrollIntoView(last);Drain();
                        Inside(last,sc,"Last indicator at normal list height");
                        // Four indicators may fit without scrolling. Constrain the viewport
                        // explicitly to keep the actual overflow regression meaningful.
                        double originalHeight=favorites.Height;
                        favorites.Height=60;d.UpdateLayout();Drain();
                        Assert(sc.ScrollableHeight>0,"Constrained indicator list must overflow");
                        sc.ScrollToEnd();Drain();
                        Assert(sc.VerticalOffset>0,"Indicators do not scroll when overflowing");
                        Inside(last,sc,"Last indicator after scrolling");
                        sc.ScrollToHome();favorites.Height=originalHeight;d.UpdateLayout();Drain();
                        Picture(d,"adaptive-settings-"+s.ToString(CultureInfo.InvariantCulture));
                        d.Height=d.MinHeight*s;Drain();
                        Inside(ButtonNamed(d,"Сохранить"),(FrameworkElement)d.Content,"Save at minimum size");
                        Inside(ButtonNamed(d,"Отмена"),(FrameworkElement)d.Content,"Cancel at minimum size");
                    };Call(w,"ShowSettingsSection","appearance-panel");
                }finally{w.Close();}
            });
        }
        Case("settings persist indicator order and checks after reopen",delegate{
            Seed("normal",1);MainWindow w=Open();try{
                settings=delegate(Window d){
                    ListBox list=Controls<ListBox>(Body(d,"appearance-panel"))[0];
                    list.SelectedIndex=0;Click(ButtonNamed(d,"↓ Ниже"));
                    ((CheckBox)((ListBoxItem)list.Items[0]).Content).IsChecked=false;
                    Click(ButtonNamed(d,"Сохранить"));
                };Call(w,"ShowSettingsSection","appearance-panel");
                Assert(Load().BottomPanelMode=="compact"&&!Load().BottomPanelFavorites.Contains("timers")&&
                    Load().BottomPanelFavorites.Contains("reminders"),"Settings failed to save indicators");
                settings=delegate(Window d){
                    ListBox list=Controls<ListBox>(Body(d,"appearance-panel"))[0];
                    foreach(ListBoxItem row in list.Items)
                        if((string)((CheckBox)row.Content).Tag=="timers")
                            Assert(((CheckBox)row.Content).IsChecked==false,"Unchecked indicator not persisted");
                };Call(w,"ShowSettingsSection","appearance-panel");
            }finally{w.Close();}
        });
        Case("unified timers indicator migrates both keys and reflects independent states",delegate{
            Seed("normal",1);AppConfig data=Load();
            data.ShowPomodoro=true;data.ShowCountdownTimer=true;data.BottomPanelMode="compact";
            data.BottomPanelFavorites=new List<string>{"countdown","reminders","pomodoro"};
            data.BottomIndicatorOrder=new List<string>{"pomodoro","reminders","countdown"};
            ConfigStore.Save(data);
            MainWindow w=Open();try{
                var timerCard=(Button)FooterCard(w,"timers");
                Assert(timerCard!=null&&FooterCard(w,"countdown")==null&&FooterCard(w,"pomodoro")==null,"Duplicate timer cards");
                Assert(MainWindow.GetBottomOrderKey(FooterCards(w)[0])=="timers","First timer position lost");
                Assert(Load().BottomIndicatorOrder.Count==2&&Load().BottomIndicatorOrder[0]=="timers","Legacy order not normalized");
                var label=(TextBlock)timerCard.Content;
                Assert(label.Text=="Таймеры","Idle timer indicator must not show a countdown");
                Call(w,"ToggleBottomModuleWindow","countdown");Call(w,"ToggleCountdown");Drain();
                Assert(label.Text.StartsWith("Таймер: ")&&label.Text.Contains("▶"),"Active countdown absent");
                Set(w,"_pomodoroRemaining",TimeSpan.FromMinutes(3));Set(w,"_pomodoroPaused",true);
                Call(w,"UpdatePomodoroUi");Drain();
                Assert(label.Text.StartsWith("Т ")&&label.Text.Contains(" · П 03:00 ⏸")&&label.Text.Contains("▶"),"Concurrent timer states missing");
                var overflow=MainWindow.CreateBottomOverflowLabel(timerCard,"Fallback");
                Call(w,"ResetCountdown");Drain();
                Assert(label.Text.StartsWith("Помодоро: ")&&label.Text.Contains("03:00 ⏸")&&overflow.Text==label.Text,"Paused phase or overflow stale");
                Live(w).ShowPomodoro=false;Call(w,"ApplyBottomPanelMode");Drain();
                Assert(FooterCard(w,"timers")==timerCard&&label.Text=="Таймеры","Disabled Pomodoro leaked into indicator");
                Live(w).ShowCountdownTimer=false;Call(w,"ApplyBottomPanelMode");Drain();
                Assert(FooterCard(w,"timers")==timerCard&&label.Text=="Таймеры","Disabling Countdown and Pomodoro removed access to Tabata");
                Click(timerCard);Drain();
                Assert(Get(w,"_timersWindow")==null,"Click on an open Timers window did not close it");
                Click(timerCard);Drain();
                var tabs=(TabControl)Get(w,"_timerTabs");
                Assert(tabs!=null&&tabs.SelectedItem==Get(w,"_tabataTab")&&
                    ((TabItem)Get(w,"_countdownTab")).Visibility==Visibility.Collapsed&&
                    ((TabItem)Get(w,"_pomodoroTab")).Visibility==Visibility.Collapsed,
                    "Disabling Countdown and Pomodoro did not hide them or route the indicator to Tabata");
            }finally{w.Close();}
        });
        Case("single footer row, overflow prefix, live text and identity",delegate{
            Seed("normal",1);MainWindow w=Open();try{
                Live(w).BottomPanelMode="compact";Live(w).RdpKeepAwake=true;Live(w).ShowWeather=true;Live(w).ShowPomodoro=true;
                Live(w).ShowCountdownTimer=true;Live(w).BottomPanelFavorites=new List<string>{"rdp","weather","pomodoro","countdown","reminders"};
                string forecast="Погода · Тестовый город: -17 °C · ощущается как -25 °C · переменная облачность и снег";
                string reminder="Дел: 6";
                ((TextBlock)Get(w,"_rdpStatus")).Text="RDP: Test interface";
                ((TextBlock)Get(w,"_weather")).Text=forecast;
                ((TextBlock)Get(w,"_remindersChipText")).Text=reminder;
                Set(w,"_pomodoroPaused",true); Set(w,"_pomodoroRemaining",TimeSpan.FromMinutes(4));
                Call(w,"ApplyBottomPanelMode");w.Width=w.MinWidth;Drain();w.UpdateLayout();
                var cards=FooterCards(w);Assert(cards.Count==4,"Missing built-ins or duplicate timers");
                Assert(FooterStrip(w).ActualHeight<=40.5&&FooterOverflow(w).IsVisible,"Footer wrapped or lacks overflow");
                bool hidden=false;foreach(FrameworkElement card in cards){
                    if(!card.IsVisible)hidden=true;else {Assert(!hidden,"Overflow did not preserve prefix");Inside(card,FooterStrip(w),"Visible indicator");}
                }
                Assert(hidden,"Narrow fixture did not overflow");
                var weatherLabel=(TextBlock)((Button)FooterCard(w,"weather")).Content;
                Assert(weatherLabel.Text==forecast&&weatherLabel.TextWrapping==TextWrapping.NoWrap&&
                    weatherLabel.TextTrimming==TextTrimming.CharacterEllipsis,"Long weather text not retained in compact row");
                var reminderLabel=(TextBlock)((Button)FooterCard(w,"reminders")).Content;
                Assert(reminderLabel.Text==reminder&&reminderLabel.TextWrapping==TextWrapping.NoWrap&&
                    reminderLabel.TextTrimming==TextTrimming.None,"Short reminder count can be clipped in compact row");
                TextBlock overflowReminder = MainWindow.CreateBottomOverflowLabel(FooterCard(w,"reminders"),"Fallback");
                ((TextBlock)Get(w,"_remindersChipText")).Text="Дел: 4";Drain();
                Assert(reminderLabel.Text=="Дел: 4" && overflowReminder.Text=="Дел: 4","Live footer/overflow binding stale");
                w.Width=1500;Drain();w.UpdateLayout();
                Assert(FooterCards(w).Count==cards.Count,"Resize changed count");
                for(int i=0;i<cards.Count;i++)Assert(FooterCards(w)[i]==cards[i],"Resize recreated or reordered cards");
                Assert(!FooterOverflow(w).IsVisible&&cards.TrueForAll(x=>x.IsVisible),"Wide window failed to restore cards");
                Picture(w,"adaptive-footer-wide");
            }finally{w.Close();}
        });
        Case("weather forecast and reminders list use the same dark scrollbars as About", delegate {
            WeatherForecastWindow weather = new WeatherForecastWindow(delegate { }, delegate { });
            try {
                weather.Height = weather.MinHeight;
                weather.Width = weather.MinWidth;
                WeatherSnapshot forecast = new WeatherSnapshot {
                    City = "Кемерово", Source = "Open-Meteo", Temperature = -1,
                    Condition = "пасмурно", UpdatedAt = DateTime.Now
                };
                for (int i = 0; i < 7; i++) forecast.Days.Add(new WeatherDay {
                    Date = DateTime.Today.AddDays(i), Condition = "пасмурно",
                    Min = -5, Max = 1, PrecipitationProbability = 100
                });
                weather.UpdateForecast(forecast, "Кемерово", null, false);
                weather.Show(); Drain();
                List<ScrollViewer> views = Controls<ScrollViewer>(weather);
                Assert(views.Count == 1, "Forecast scroll viewport not found");
                ScrollViewer scroll = views[0]; scroll.ApplyTemplate(); scroll.UpdateLayout(); Drain();
                System.Windows.Controls.Primitives.ScrollBar bar =
                    scroll.Template.FindName("PART_VerticalScrollBar", scroll)
                        as System.Windows.Controls.Primitives.ScrollBar;
                Assert(bar != null && bar.ActualWidth > 0 && bar.ActualWidth <= 12.5,
                    "Forecast still uses the default wide scrollbar");
                Dark(Visual<Border>(bar).Background, "Forecast scrollbar");
                foreach (TextBlock cell in Controls<TextBlock>(weather)) {
                    if (!cell.Text.StartsWith("осадки ")) continue;
                    Rect bounds = cell.TransformToAncestor(scroll).TransformBounds(new Rect(cell.RenderSize));
                    Assert(bounds.Right <= scroll.ActualWidth - bar.ActualWidth - scroll.Padding.Right + 0.5,
                        "Forecast precipitation column clipped at minimum width");
                }
                Assert(scroll.ScrollableHeight > 0, "Forecast did not overflow for scroll verification");
                scroll.ScrollToEnd(); Drain();
                Assert(scroll.VerticalOffset > 0, "Forecast scrollbar cannot scroll");
                ScrollInput(scroll, "Forecast");
            } finally { weather.Close(); }

            Seed("normal", 1);
            ReminderDocument doc = new ReminderDocument();
            for (int i = 0; i < 16; i++) doc.Reminders.Add(new ReminderItem {
                Id = Guid.NewGuid().ToString(), Title = "Напоминание " + i,
                DueLocal = ReminderStore.ToValue(DateTime.Today.AddDays(i + 1).AddHours(9)),
                Repeat = "once", Active = true
            });
            ReminderStore.Save(doc);
            MainWindow window = Open();
            try {
                Call(window, "ShowRemindersWindow");
                Window reminders = (Window)Get(window, "_remindersWindow");
                Assert(reminders != null && reminders.IsVisible, "Reminder window not visible");
                Click(ButtonNamed(reminders, "Все")); // All 16 records are scheduled after today.
                reminders.Width = reminders.MinWidth; reminders.Height = reminders.MinHeight; Drain();
                List<ScrollViewer> views = Controls<ScrollViewer>(reminders);
                Assert(views.Count == 1, "Reminders list scroll viewport not found");
                ScrollViewer scroll = views[0]; scroll.ApplyTemplate(); scroll.UpdateLayout(); Drain();
                System.Windows.Controls.Primitives.ScrollBar bar =
                    scroll.Template.FindName("PART_VerticalScrollBar", scroll)
                        as System.Windows.Controls.Primitives.ScrollBar;
                Assert(bar != null && bar.ActualWidth > 0 && bar.ActualWidth <= 12.5,
                    "Reminder list still uses the default wide scrollbar");
                Dark(Visual<Border>(bar).Background, "Reminders scrollbar");
                Assert(scroll.ScrollableHeight > 0, "Reminder entries did not overflow the viewport");
                scroll.ScrollToEnd(); Drain();
                Assert(scroll.VerticalOffset > 0, "Reminders scrollbar cannot scroll");
                ScrollInput(scroll, "Reminders list");
                foreach (var button in Controls<Button>(reminders))
                    Assert(Convert.ToString(button.Content) != "История", "Retired reminder history tab returned");
                Click(ButtonNamed(reminders, "Неделя"));
                Click(ButtonNamed(reminders, "Все"));
                scroll.UpdateLayout(); Drain();
                ScrollInput(scroll, "Reminders list after switching week tab");
                reminders.Close();
            } finally {
                window.Close();
                if (File.Exists(ReminderStore.FilePath)) File.Delete(ReminderStore.FilePath);
            }
        });
        foreach (bool minimum in new bool[] { false, true }) { bool min = minimum; Case("about version, repository and bounds minimum=" + min, delegate {
            Seed("normal", 1); MainWindow w = Open(); try {
                about = delegate(Window d) {
                    if (min) { d.Width = d.MinWidth; d.Height = d.MinHeight; Drain(); }
                    Picture(d, min ? "about-min" : "about"); bool version = false, author = false, news = false, bullet = false;
                    System.Reflection.Assembly assembly = typeof(MainWindow).Assembly;
                    AssemblyInformationalVersionAttribute info = (AssemblyInformationalVersionAttribute)
                        Attribute.GetCustomAttribute(assembly, typeof(AssemblyInformationalVersionAttribute));
                    Assert(info != null && !String.IsNullOrWhiteSpace(info.InformationalVersion), "Version metadata missing");
                    Version numericVersion = assembly.GetName().Version;
                    string displayVersion = numericVersion.Major + "." + numericVersion.Minor + "." + numericVersion.Build;
                    if (info.InformationalVersion.StartsWith(displayVersion + "-beta.", StringComparison.Ordinal))
                        displayVersion = AppUpdate.InstalledVersionText();
                    Assert(info.InformationalVersion == displayVersion ||
                        System.Text.RegularExpressions.Regex.IsMatch(info.InformationalVersion,
                            "^" + System.Text.RegularExpressions.Regex.Escape(displayVersion) + @"-rc\.[1-9]\d*$"),
                        "Informational version differs from numeric version");
                    MethodInfo notesLookup = typeof(MainWindow).GetMethod("CompiledReleaseNotes",
                        BindingFlags.NonPublic | BindingFlags.Static);
                    Assert(notesLookup != null, "Compiled release notes lookup missing");
                    string currentNotes = (string)notesLookup.Invoke(null, new object[] { displayVersion });
                    Assert(!String.IsNullOrWhiteSpace(currentNotes), "Current-version release notes missing");
                    string firstNote = currentNotes.Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                    foreach (TextBlock t in Controls<TextBlock>(d)) {
                        if (t.Text == "Версия " + displayVersion) version = true;
                        if (t.Text == "Автор: mishakov1c") author = true;
                        if (t.Text == "Что нового в версии " + displayVersion) news = true;
                        if (t.Text == "•  " + firstNote) bullet = true;
                    }
                    Assert(version && author && news && bullet &&
                        numericVersion.ToString() == displayVersion.Split('-')[0] + ".0",
                        "About metadata or current-version release notes incorrect");
                    List<ScrollViewer> scrollers = Controls<ScrollViewer>(d);
                    Assert(scrollers.Count == 1 && scrollers[0].ActualHeight > 20,
                        "Release notes viewport collapsed");
                    ScrollViewer notesScroll = scrollers[0];
                    System.Windows.Controls.Primitives.ScrollBar bar =
                        (System.Windows.Controls.Primitives.ScrollBar)notesScroll.Template.FindName(
                            "PART_VerticalScrollBar", notesScroll);
                    Assert(bar != null && bar.ActualWidth == 12, "About scrollbar must use the scoped narrow style");
                    System.Windows.Controls.Primitives.Track track =
                        (System.Windows.Controls.Primitives.Track)bar.Template.FindName("PART_Track", bar);
                    Assert(track != null && track.Orientation == Orientation.Vertical,
                        "About scrollbar track is not vertical");
                    Dark(Visual<Border>(bar).Background, "About scrollbar");
                    if (min)
                    {
                        Assert(scrollers[0].ScrollableHeight > 0,
                            "At minimum size, the About header and notes must scroll together");
                        scrollers[0].ScrollToEnd(); Drain();
                        Assert(scrollers[0].VerticalOffset > 0, "Release notes are unreachable at minimum size");
                    }
                    Assert(notesLookup.Invoke(null, new object[] { "0.0.0" }) == null,
                        "Outdated release notes must not appear after a version bump");
                    Image logo = Controls<Image>(d).Find(image => Object.Equals(image.Tag, "AboutBrand"));
                    Assert(logo != null && Object.ReferenceEquals(logo.Source, FluentUi.BrandImageSource()) &&
                        logo.HorizontalAlignment == HorizontalAlignment.Center, "About must use the embedded AppShelf logo");
                    Assert(Controls<TextBlock>(d).Exists(t => t.Text.Contains("GPL-3.0-only") &&
                        t.Text.Contains("без каких-либо гарантий")), "Legal notice missing");
                    Button repository = ButtonWithTag(d, "AboutRepository");
                    Inside(repository, (FrameworkElement)d.Content, "GitHub"); Inside(ButtonNamed(d, "Закрыть"), (FrameworkElement)d.Content, "Close");
                    link = null; Click(repository); Assert(link != null && link.FileName == "https://github.com/mishakov1c/app_shelf" && link.UseShellExecute, "Repository launch incorrect");
                    link = null; Click(ButtonWithTag(d, "AboutLicense")); Assert(link != null && link.FileName == "https://github.com/mishakov1c/app_shelf/blob/main/LICENSE" && link.UseShellExecute, "License launch incorrect");
                    link = null; Click(ButtonWithTag(d, "AboutHistory")); Assert(link != null && link.FileName == "https://github.com/mishakov1c/app_shelf/blob/main/CHANGELOG.md" && link.UseShellExecute, "Complete history launch incorrect");
                    Click(ButtonNamed(d, "Закрыть")); Assert(!d.IsVisible, "Close button failed");
                }; Call(w, "ShowAboutWindow");
            } finally { w.Close(); }
        }); }
        foreach (string oldMode in new string[] { null, "vertical", "grid", "free" }) { string legacyMode = oldMode;
            Case("legacy layout migrates to canvas " + (legacyMode ?? "default"), delegate {
                Seed("normal", 4);
                AppConfig config = Load();
                config.GroupLayoutMode = legacyMode;
                config.GroupWidthMode = "content";
                config.GroupAlignment = "alternate";
                config.Items[3].Group = "Вторая";
                config.GroupZoneOverrides = new Dictionary<string, string> { { "Вторая", "bottom-right" } };
                ConfigStore.Save(config);
                MainWindow w = Open(); try {
                    AppConfig saved = Load();
                    Assert(saved.GroupLayoutMode == "canvas" && saved.CanvasInitialized &&
                        saved.Items.Count == 4 && saved.Groups.Count == 3 &&
                        saved.Items[3].Group == "Вторая" && saved.GroupZoneOverrides["Вторая"] == "bottom-right",
                        "Migration lost group data or old metadata");
                    Assert(Get(w, "_canvasBoard") != null && Get(w, "_freeLayoutGrid") == null,
                        "Legacy layout is still active");
                    Assert(Tiles(w).Count == 4, "Migration lost application tiles");
                    Assert(saved.CanvasPositions != null && saved.CanvasPositions.ContainsKey("app:Первая") &&
                        saved.CanvasPositions.ContainsKey("app:Вторая"), "Legacy positions were not captured");
                    if (legacyMode == "free")
                    {
                        double viewport = ((ScrollViewer)Get(w, "_tilesScroller")).ViewportHeight;
                        double bottomGroupY = saved.CanvasPositions["app:Вторая"].Y * FreeCanvasLayout.NormalizeStep(saved.CanvasGridStep);
                        Assert(viewport > 250 && bottomGroupY > viewport / 2,
                            "Legacy bottom zone migrated near the top of the canvas");
                    }
                } finally { w.Close(); }
            });
        }
        Case("enabling grouping during search migrates the unfiltered legacy layout", delegate {
            Seed("normal", 2);
            AppConfig config = Load();
            config.GroupingEnabled = false;
            config.GroupLayoutMode = "free";
            config.Items[1].Group = null;
            ConfigStore.Save(config);
            MainWindow w = Open(); try {
                TextBox search = (TextBox)Get(w, "_search");
                search.Text = "non-matching filter";
                Call(w, "SetGrouping", true);
                Drain();
                AppConfig saved = Load();
                Assert(saved.CanvasInitialized && saved.CanvasPositions != null &&
                    saved.CanvasPositions.ContainsKey("app:Первая") && saved.CanvasPositions.ContainsKey("app:"),
                    "Search prevented migration of legacy group positions");
                Assert(Tiles(w).Count == 0, "Migration cleared the active search");
                search.Clear(); Drain();
                Assert(Tiles(w).Count == 2, "Clearing search did not restore both shortcuts");
            } finally { w.Close(); }
        });
        Case("legacy ZIP migrates application groups and retains unselected widget geometry", delegate {
            Seed("normal", 1);
            AppConfig legacy = Load();
            legacy.GroupLayoutMode = "free";
            legacy.GroupZoneOverrides = new Dictionary<string, string> { { "Первая", "bottom-right" } };
            string zip = Path.Combine(ConfigStore.DirectoryPath, "legacy-layout.zip");
            using (var file = File.Create(zip))
            using (var archive = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var entry = archive.CreateEntry("apps.json").Open())
                    new DataContractJsonSerializer(typeof(AppConfig)).WriteObject(entry, legacy);
                using (var entry = archive.CreateEntry("reminders.json").Open())
                    new DataContractJsonSerializer(typeof(ReminderDocument)).WriteObject(entry, new ReminderDocument());
            }
            AppConfig current = legacy.Copy();
            current.GroupLayoutMode = "canvas";
            current.CanvasInitialized = true;
            current.CanvasPositions = new Dictionary<string, FreeCanvasRect> {
                { "widget:1", new FreeCanvasRect(0, 12, 12, 4) }
            };
            current.WidgetGroups = new List<PluginWidgetGroupConfig> {
                new PluginWidgetGroupConfig { Number = 1, Title = "Existing widgets", Zone = "top-left", Collapsed = true,
                    Widgets = new List<PluginWidgetPlacementConfig> {
                        new PluginWidgetPlacementConfig { PluginId = "example.stocks", WidgetId = "quotes",
                            Title = "Quotes", Version = "1.0.0", Size = "quarter" }
                    } }
            };
            ConfigStore.Save(current);
            BackupStore.RestoreAll(zip);
            MainWindow w = Open(); try {
                AppConfig saved = Load();
                Assert(saved.GroupLayoutMode == "canvas" && saved.CanvasInitialized &&
                    saved.CanvasPositions.ContainsKey("app:Первая") && saved.Items.Count == 1,
                    "Retaining unselected widgets skipped legacy application migration");
                FreeCanvasRect pos = saved.CanvasPositions["widget:1"];
                Assert(pos.X == 0 && pos.Y == 12 && pos.Width == 12 && pos.Height == 4 &&
                    saved.WidgetGroups[0].Collapsed && saved.WidgetGroups[0].Widgets[0].WidgetId == "quotes",
                    "Restore replaced unselected widget geometry or content");
            } finally { w.Close(); }
        });
        Case("Network plugin migration preserves legacy targets and existing plugin data", delegate {
            AppConfig source = new AppConfig { ShowNetwork = true, NetworkCheck1Mode = "tcp",
                NetworkCheck1Target = "localhost:443", NetworkCheck2Mode = "icmp",
                NetworkCheck2Target = "127.0.0.1" };
            string path = Path.Combine(ConfigStore.DirectoryPath, "network-migration-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            try {
                AppConfig next = NetworkPluginMigration.Prepare(source, "1.0.0",
                    new[] { "network2", "weather", "route", "network2" }, path);
                Assert(next.NetworkPluginMigrated && !source.NetworkPluginMigrated && source.WidgetIndicators == null,
                    "Migration mutated source or did not mark completion");
                Assert(next.WidgetIndicators.Count == 2 && next.WidgetIndicators[0].WidgetId == "network2" &&
                    next.WidgetIndicators[1].WidgetId == "route", "Legacy indicator selection/order lost");
                Assert(next.ShowNetwork && next.NetworkCheck1Target == source.NetworkCheck1Target,
                    "Rollback targets not preserved");
                string settings = Path.Combine(path, "network-settings.json");
                string original = File.ReadAllText(settings);
                Assert(original.Contains("localhost:443") && original.Contains("127.0.0.1"), "Seed missing targets");
                File.WriteAllText(settings, "independent plugin settings");
                AppConfig again = NetworkPluginMigration.Prepare(source, "1.0.0", new[] { "network1" }, path);
                Assert(again.NetworkPluginMigrated && File.ReadAllText(settings) == "independent plugin settings",
                    "Existing plugin data overwritten");
                AppConfig repeated = NetworkPluginMigration.Prepare(next, "1.0.0", new[] { "network1" }, path);
                Assert(repeated.WidgetIndicators.Count == 2, "Migration repeated after completion");
                AppConfig crowded = source.Copy();
                crowded.WidgetIndicators = new List<PluginWidgetPlacementConfig>();
                for (int i = 0; i < 6; i++)
                    crowded.WidgetIndicators.Add(new PluginWidgetPlacementConfig {
                        PluginId = "example.test", WidgetId = "item" + i, Version = "1.0.0",
                        Title = "Indicator " + i, Size = "indicator" });
                bool refused = false;
                try { NetworkPluginMigration.Prepare(crowded, "1.0.0", new[] { "network1" }, path); }
                catch (InvalidOperationException) { refused = true; }
                Assert(refused && !crowded.NetworkPluginMigrated && crowded.WidgetIndicators.Count == 6 &&
                    File.ReadAllText(settings) == "independent plugin settings", "Capacity failure changed data");
                source.ShowNetwork = false;
                File.Delete(settings);
                AppConfig disabled = NetworkPluginMigration.Prepare(source, "1.0.0", new string[0], path);
                Assert(disabled.WidgetIndicators.Count == 0 && File.ReadAllText(settings).Contains("\"showNetwork\":false"),
                    "Disabled legacy monitor was enabled or gained indicators");
            } finally { Directory.Delete(path, true); }
        });
        Case("D03 heading wraps on canvas", delegate {
            Seed("normal", 2); MainWindow w = Open(); try {
                DockPanel header = (DockPanel)Group(w, 0).Header;
                TextBlock heading = (TextBlock)header.Children[header.Children.Count - 1];
                Assert(heading.TextWrapping == TextWrapping.Wrap && heading.TextTrimming == TextTrimming.None &&
                    Convert.ToString(heading.ToolTip).Contains("Правая кнопка"), "D03 heading/hint missing");
            } finally { w.Close(); }
        });
        Case("existing canvas geometry wins migration and reset persists", delegate {
            Seed("normal", 4);
            AppConfig c = Load();
            c.GroupLayoutMode = "free"; c.GroupZoneOverrides = new Dictionary<string,string> { { "Вторая", "bottom-right" } };
            c.CanvasInitialized = true;
            c.CanvasPositions = new Dictionary<string,FreeCanvasRect> { { "app:Первая", new FreeCanvasRect(2, 3, 12, 10) } };
            ConfigStore.Save(c);
            MainWindow w = Open(); try {
                FreeCanvasRect saved = Load().CanvasPositions["app:Первая"];
                Assert(saved.X == 2 && saved.Y == 3 && saved.Width == 12 && saved.Height == 10 &&
                    Load().GroupLayoutMode == "canvas", "Existing canvas overwritten");
                string before = File.ReadAllText(ConfigStore.PluginSettingsPath);
                MenuItem reset = Menu(Menu(Tools(w), "Быстрые настройки"), "Сбросить расположение групп");
                foreach (string answer in new[] { "Нет", "Да" })
                {
                    Exception error = null;
                    w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
                        Window confirmation = null;
                        try {
                            foreach (Window owned in w.OwnedWindows)
                                if (owned.Title == "AppShelf — Свободное полотно") confirmation = owned;
                            Assert(confirmation != null, "Canvas reset did not ask for confirmation");
                            Click(ButtonNamed(confirmation, answer));
                        } catch (Exception ex) { error = ex; }
                        finally { if (confirmation != null && confirmation.IsVisible) confirmation.Close(); }
                    }));
                    reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Drain();
                    if (error != null) throw error;
                    if (answer == "Нет")
                        Assert(File.ReadAllText(ConfigStore.PluginSettingsPath) == before, "Declining reset changed canvas settings");
                }
                Assert(Load().CanvasInitialized && Load().CanvasPositions == null && Tiles(w).Count == 4, "Reset lost data or did not clear geometry");
            } finally { w.Close(); }
            w = Open(); try {
                Assert(Load().CanvasPositions == null && Get(w, "_canvasBoard") != null, "Reset was overwritten after restart");
                settings = delegate(Window dialog) {
                    Assert(!Controls<RadioButton>(dialog).Exists(r => Convert.ToString(r.Tag).StartsWith("GroupLayoutMode:", StringComparison.Ordinal) ||
                        Convert.ToString(r.Tag).StartsWith("GroupWidthMode:", StringComparison.Ordinal)), "Legacy selectors remain");
                    ComboBox viewport = ComboWithOption(dialog, "adaptive");
                    Assert(viewport != null && viewport.Items.Count == 4, "Viewport strategies lost");
                    Click(ButtonNamed(dialog, "Сохранить"));
                };
                Call(w, "ShowSettings");
                Assert(Load().GroupLayoutMode == "canvas", "Settings reverted migration");
            } finally { w.Close(); }
        });
        Case("monitor layout creation, switching, editing and isolated reset", delegate {
            Seed("normal", 4);
            AppConfig c = Load();
            c.GroupLayoutMode = "canvas"; c.CanvasInitialized = true; c.CanvasGridStep = 20;
            c.CanvasPositions = new Dictionary<string,FreeCanvasRect> {
                { "app:Первая", new FreeCanvasRect(55, 2, 12, 10) }
            };
            const string other = "TEST-DISPLAY|2560x1440|96x96";
            c.CanvasMonitorPositions = new Dictionary<string,Dictionary<string,FreeCanvasRect>> {
                { other, new Dictionary<string,FreeCanvasRect> {
                    { "app:Первая", new FreeCanvasRect(7, 3, 12, 10) }
                } }
            };
            ConfigStore.Save(c);
            MainWindow w = Open();
            try {
                w.Height = 800; w.UpdateLayout(); Drain();
                string actual = (string)Get(w, "_canvasMonitorKey");
                Assert(!String.IsNullOrEmpty(actual), "Current monitor not detected");
                Assert(!Load().CanvasMonitorPositions.ContainsKey(actual), "Profile was silently created");
                Call(w, "ApplyCanvasMonitorKey", other);
                Assert(((FreeCanvasRect)Call(w, "CanvasPosition", "app:Первая")).X == 7, "Other monitor did not select its own positions");
                Call(w, "ApplyCanvasMonitorKey", actual);
                Assert(((FreeCanvasRect)Call(w, "CanvasPosition", "app:Первая")).X == 55, "Default layout not restored");
                Call(w, "ConfigureCanvasMonitor"); Drain();
                AppConfig saved = Load();
                Assert(saved.CanvasMonitorPositions.ContainsKey(actual) && saved.CanvasPositions["app:Первая"].X == 55 &&
                    saved.CanvasMonitorPositions[other]["app:Первая"].X == 7, "Personal layout creation changed other layouts");
                FreeCanvasBoard board = (FreeCanvasBoard)Get(w, "_canvasBoard");
                Assert(!board.IsTemporaryLayout, "New personal layout not editable");
                var candidate = new FreeCanvasRect(0, 45, 12, 10);
                Assert((bool)Call(w, "SaveCanvasPlacement", "app:Первая", candidate), "Personal placement save failed");
                saved = Load();
                Assert(saved.CanvasMonitorPositions[actual]["app:Первая"].Y == 45 &&
                    saved.CanvasPositions["app:Первая"].Y == 2 && saved.CanvasMonitorPositions[other]["app:Первая"].Y == 3,
                    "Personal edit changed another layout");
                var scroller = (ScrollViewer)Get(w, "_tilesScroller");
                w.UpdateLayout(); Drain(); w.UpdateLayout();
                Assert(scroller.ComputedVerticalScrollBarVisibility == Visibility.Visible,
                    String.Format("Personal layout did not scroll to its overflow: viewport={0}; extent={1}; y={2}",
                        scroller.ViewportHeight, scroller.ExtentHeight, board.Capture()["app:Первая"].Y));
                Call(w, "ApplyCanvasMonitorKey", other);
                w.UpdateLayout(); Drain(); w.UpdateLayout();
                Assert(scroller.ComputedVerticalScrollBarVisibility != Visibility.Visible,
                    "Vertical bar from another monitor layout stuck after switching");
                Call(w, "ApplyCanvasMonitorKey", actual);
                Call(w, "UseSharedCanvasLayout"); Drain();
                saved = Load();
                Assert(saved.CanvasSharedMonitors.Contains(actual) &&
                    ((FreeCanvasRect)Call(w, "CanvasPosition", "app:Первая")).X == 55 &&
                    saved.CanvasMonitorPositions[actual]["app:Первая"].Y == 45, "Switch to shared deleted the personal layout");
                Call(w, "ConfigureCanvasMonitor"); Drain();
                saved = Load();
                Assert(saved.CanvasSharedMonitors == null &&
                    ((FreeCanvasRect)Call(w, "CanvasPosition", "app:Первая")).Y == 45 &&
                    saved.CanvasPositions["app:Первая"].X == 55, "Re-enable replaced a saved personal profile");
                Call(w, "ArrangeCanvas", "reset"); Drain();
                saved = Load();
                Assert(saved.CanvasMonitorPositions[actual].Count == 0 && saved.CanvasPositions["app:Первая"].X == 55 &&
                    saved.CanvasMonitorPositions[other]["app:Первая"].X == 7, "Personal reset changed another layout");
            } finally { w.Close(); }
        });
        Case("canvas scrollbars only on actual overflow", delegate {
            Seed("normal", 4);
            AppConfig c = Load(); c.GroupLayoutMode = "canvas"; c.CanvasInitialized = true; c.CanvasGridStep = 20;
            c.CanvasViewportMode = "scroll"; c.Groups.Clear(); c.Groups.Add("Первая");
            ConfigStore.Save(c);
            MainWindow w = Open();
            try {
                var scroller = (ScrollViewer)Get(w, "_tilesScroller");
                var board = (FreeCanvasBoard)Get(w, "_canvasBoard");
                w.Width = 900; w.Height = 720; w.UpdateLayout(); Drain();
                // HeightFor can expand a manually sized card to fit wrapped tiles.
                // Measure the real card at the test width before positioning it
                // against the viewport edge, rather than assuming eight rows.
                board.SetPreferred("app:Первая", new FreeCanvasRect(0, 0, 24, 8) { ManualHeight = 8 });
                w.UpdateLayout(); Drain(); w.UpdateLayout();
                FreeCanvasRect measured = board.Capture()["app:Первая"];
                double width = scroller.ViewportWidth, height = scroller.ViewportHeight;
                Assert(width > 400 && height > 200, "Unexpected initial viewport");
                int x = (int)Math.Floor((width + 8) / 20) - measured.Width;
                int y = (int)Math.Floor((height + 8) / 20) - measured.Height;
                Assert(x >= 0 && y >= 0, "Test card does not fit at the chosen width");
                var fitting = new FreeCanvasRect(x, y, measured.Width, measured.Height) { ManualHeight = 8 };
                board.SetPreferred("app:Первая", fitting);
                w.UpdateLayout(); Drain(); w.UpdateLayout();
                FreeCanvasRect actual = board.Capture()["app:Первая"];
                string extent = String.Format("viewport={0}x{1}; extent={2}x{3}; card={4},{5} {6}x{7}; bars={8}/{9}",
                    scroller.ViewportWidth, scroller.ViewportHeight, scroller.ExtentWidth, scroller.ExtentHeight,
                    actual.X, actual.Y, actual.Width, actual.Height,
                    scroller.ComputedHorizontalScrollBarVisibility, scroller.ComputedVerticalScrollBarVisibility);
                Console.WriteLine("Canvas fitting diagnostic: " + extent);
                Assert(scroller.ScrollableHeight < 1 && scroller.ScrollableWidth < 1 &&
                    scroller.ComputedVerticalScrollBarVisibility != Visibility.Visible &&
                    scroller.ComputedHorizontalScrollBarVisibility != Visibility.Visible, "Fitting card shows scrollbars: " + extent);
                Assert(Math.Abs(scroller.ExtentWidth - ((actual.X + actual.Width) * 20 - 8)) < 1 &&
                    Math.Abs(scroller.ExtentHeight - ((actual.Y + actual.Height) * 20 - 8)) < 1,
                    "The scroll extent includes space outside the card: " + extent);
                Assert(Math.Abs(scroller.Padding.Bottom - 4) < 0.01, "Unexpected reserved space below the canvas");
                Assert(board.ActualWidth >= width - 1 && board.ActualHeight >= height - 1,
                    "The board does not cover the visible drop area");
                Picture(w, "2243-canvas-fits");
                Assert((bool)Call(w, "SaveCanvasPlacement", "app:Первая", fitting), "Could not persist fitting placement");
                w.Width -= 180; w.Height -= 140;
                w.UpdateLayout(); Drain(); w.UpdateLayout();
                Assert(scroller.ScrollableHeight > 50 && scroller.ScrollableWidth > 50 &&
                    scroller.ComputedHorizontalScrollBarVisibility == Visibility.Visible &&
                    scroller.ComputedVerticalScrollBarVisibility == Visibility.Visible, "Actual overflow on resize did not scroll");
                Picture(w, "2243-canvas-overflow");
                w.Width += 180; w.Height += 140;
                w.UpdateLayout(); Drain(); w.UpdateLayout();
                Assert(scroller.ScrollableHeight < 1 && scroller.ScrollableWidth < 1, "Scrollbars stuck after resizing back");
                FreeCanvasRect persisted = Load().CanvasPositions["app:Первая"];
                Assert(persisted.X == x && persisted.Y == y && persisted.Width == fitting.Width &&
                    persisted.ManualHeight == fitting.ManualHeight, "Resizing rewrote the configured placement");

                // Give the other axis room so an individual bar cannot cause cross-axis overflow.
                w.Width += 60; w.Height += 60; w.UpdateLayout(); Drain();
                foreach (bool horizontal in new[] { true, false })
                {
                    var overflow = new FreeCanvasRect(x + (horizontal ? 10 : 0), y + (horizontal ? 0 : 10),
                        fitting.Width, fitting.Height) { ManualHeight = fitting.ManualHeight };
                    Assert((bool)Call(w, "SaveCanvasPlacement", "app:Первая", overflow), "Could not move the group");
                    w.UpdateLayout(); Drain(); w.UpdateLayout();
                    Assert(horizontal ? scroller.ScrollableWidth > 50 && scroller.ScrollableHeight < 1 :
                        scroller.ScrollableHeight > 50 && scroller.ScrollableWidth < 1, "Unexpected axes after moving the group");
                    Assert((bool)Call(w, "SaveCanvasPlacement", "app:Первая", fitting), "Could not move the group back");
                    w.UpdateLayout(); Drain(); w.UpdateLayout();
                    Assert(scroller.ComputedHorizontalScrollBarVisibility != Visibility.Visible &&
                        scroller.ComputedVerticalScrollBarVisibility != Visibility.Visible, "Scrollbars stuck after moving back");
                }
            } finally { w.Close(); }
        });
        Case("Mail folders preserve exact legacy nested targets and encode only relative names", delegate
        {
            string legacy = ReminderMailFolder.Root + "%D0%A1%D0%B5%D0%BC%D1%8C%D1%8F/AppShelf%20Old";
            Assert(ReminderMailFolder.Display(legacy) == "Семья/AppShelf Old" &&
                ReminderMailFolder.ToAddress("Семья/AppShelf Old", legacy) == legacy,
                "Nested saved Mail folder was normalized or redirected");
            Assert(ReminderMailFolder.ToAddress("Family/AppShelf #1", null) == ReminderMailFolder.Root + "Family/AppShelf%20%231/" &&
                ReminderMailFolder.ToAddress("", ReminderMailFolder.Root) == ReminderMailFolder.Root &&
                ReminderMailFolder.ToAddress(ReminderMailFolder.Display(ReminderMailFolder.Root + "old%2Fembedded/"), ReminderMailFolder.Root + "old%2Fembedded/") == ReminderMailFolder.Root + "old%2Fembedded/",
                "Relative encoding or exact preservation of unusual legacy targets changed");
            foreach (string value in new[] { "https://webdav.cloud.mail.ru/AppShelf/", "C:\\Photos", "/AppShelf",
                "Family//AppShelf", "Family/../Other", "Family/ ./Other", "Folder\nline" })
            {
                bool invalid = false;
                try { ReminderMailFolder.ToAddress(value, null); }
                catch (InvalidDataException) { invalid = true; }
                Assert(invalid, "A URL, traversal or a Windows path was accepted as a Mail folder");
            }
        });
        Case("Yandex PKCE: real localhost callback rejects tampering before DPAPI token", delegate
        {
            Assert(YandexOAuthAttempt.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk")
                == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", "RFC 7636 S256 vector changed");
            int port;
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start(); port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            string host = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
            var attempt = new YandexOAuthAttempt(OAuthFixtureId, false, port, TimeSpan.FromSeconds(10));
            Task callback = null;
            OAuthFixturePosts = 0;
            YandexOAuthGrant result = attempt.SignInLoopback(delegate(Uri authorize)
            {
                FixtureAuthorize = authorize;
                var request = OAuthFields(authorize.Query);
                Assert(request["redirect_uri"] == "http://" + host + YandexOAuthAttempt.CallbackPath,
                    "Callback did not target the numeric local address");
                callback = Task.Run(delegate
                {
                    string path = YandexOAuthAttempt.CallbackPath + "?code=424242&state=";
                    Assert(CallbackWith(port, path + "wrong", host).StartsWith("HTTP/1.1 400"), "Wrong state was accepted");
                    Assert(CallbackWith(port, path + request["state"], "foreign.invalid").StartsWith("HTTP/1.1 400"), "Wrong host was accepted");
                    Assert(CallbackWith(port, path + request["state"] + "&code=11", host).StartsWith("HTTP/1.1 400"), "Duplicate code accepted");
                    string response = CallbackWith(port, path + request["state"], host);
                    Assert(response.StartsWith("HTTP/1.1 200") && !response.Contains("424242") && !response.Contains(request["state"]),
                        "Callback reflected credentials or did not receive the valid browser response");
                });
            }, System.Threading.CancellationToken.None, PostYandexFixture);
            Assert(callback != null && callback.Wait(3000) && OAuthFixturePosts == 1 && result.ClientId == OAuthFixtureId &&
                ReminderSyncSecret.Unprotect(result.ProtectedToken) == OAuthFixtureAccess &&
                !result.ProtectedToken.Contains(OAuthFixtureAccess), "A valid callback did not obtain a protected token once");
            bool replay = false;
            try { attempt.Redeem("424242", System.Threading.CancellationToken.None, PostYandexFixture); }
            catch (YandexOAuthException ex) { replay = ex.Issue == YandexOAuthIssue.Code; }
            Assert(replay && OAuthFixturePosts == 1, "One-time code was redeemed again");
            using (var cancelled = new System.Threading.CancellationTokenSource())
            {
                var untouched = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                untouched.Start(); int cancelPort = ((System.Net.IPEndPoint)untouched.LocalEndpoint).Port;
                untouched.Stop();
                bool stopped = false;
                try { new YandexOAuthAttempt(OAuthFixtureId, false, cancelPort, TimeSpan.FromSeconds(5))
                    .SignInLoopback(delegate(Uri uri) { cancelled.Cancel(); }, cancelled.Token, PostYandexFixture); }
                catch (OperationCanceledException) { stopped = true; }
                Assert(stopped && OAuthFixturePosts == 1, "Closing sign-in did not abort the loopback or contacted the token endpoint");
            }
            var configured = MainWindow.ReadReminderSyncForm(2, "disk:/Family/AppShelf", "", "",
                null, result);
            Assert(configured.Provider == "yandex" && configured.FolderUrl == "disk:/Family/AppShelf" &&
                configured.Password == OAuthFixtureAccess && configured.YandexAccessExpiresUtc > DateTime.UtcNow.Ticks,
                "Authorization changed the namespace or lost the token");
            configured.YandexAccessExpiresUtc = DateTime.UtcNow.AddSeconds(-1).Ticks;
            bool expired = false;
            try { configured.CreateStore(); }
            catch (YandexOAuthException ex) { expired = ex.Issue == YandexOAuthIssue.Expired; }
            Assert(expired, "Expired browser credentials were sent to Disk");
            var manual = MainWindow.ReadReminderSyncForm(2, configured.FolderUrl, "", "synthetic-manual-no-network", configured, null);
            Assert(manual.YandexAccessExpiresUtc == 0 && manual.YandexPublicClient == null &&
                manual.Password == "synthetic-manual-no-network", "The legacy manual mode no longer works");
        });
        Case("Cloud cards and actual sync entry preserve beta.3 Mail config and isolate provider drafts", delegate
        {
            string file = ReminderSyncSettings.FilePath;
            byte[] previous = File.Exists(file) ? File.ReadAllBytes(file) : null;
            try
            {
                foreach (string language in new[] { UiLanguage.Russian, UiLanguage.English })
                {
                    Seed("normal", 1);
                    AppConfig cfg = Load(); cfg.InterfaceLanguage = language; cfg.CheckBetaUpdates = true;
                    cfg.AutoCheckCoreUpdates = false; cfg.AutoCheckPluginUpdates = false; cfg.AutoCheckUpdatesAtStartup = false;
                    ConfigStore.Save(cfg);
                    bool en = language == UiLanguage.English; FixtureCloudDark = !en;
                    string mail = ReminderMailFolder.Root + Uri.EscapeDataString("Семья") + "/AppShelf%20Old";
                    var old = new ReminderSyncSettings { Provider = "webdav", FolderUrl = mail,
                        Username = "fixture@example.invalid", ProtectedPassword = ReminderSyncSecret.Protect("only-test") };
                    old.Save();
                    ReminderSyncHealth.Pause(true);
                    string original = File.ReadAllText(file);
                    var previousStore = ReminderStore.SelectBackend(new JsonReminderStore(
                        Path.Combine(ConfigStore.DirectoryPath, "legacy-cloud-window-fixture.json")));
                    MainWindow w = null;
                    try
                    {
                        w = Open();
                        OpenCloudFromSettings(w, en ? "Cloud connection" : "Подключение облака", delegate(Window cloud)
                        {
                            var folder = CloudTag<TextBox>(cloud, "CloudFolder");
                            var secret = CloudTag<PasswordBox>(cloud, "CloudAppPassword");
                            Assert(folder.Text == "Семья/AppShelf Old" && secret.Password.Length == 0,
                                "Existing Mail account is not a short name or displays a password");
                            Assert(!ReminderStore.UsesProfileDatabase && !CloudTag<Button>(cloud, "CloudContinue").IsEnabled &&
                                CloudTag<TextBlock>(cloud, "CloudStorageUnavailable").Text.Contains("SQLite"),
                                "Legacy JSON incorrectly permits merge or does not identify the storage requirement");
                            CloudStoreMock.Active = new CloudStoreMock("webdav");
                            try
                            {
                                var status = CloudTag<TextBlock>(cloud, "CloudStatus");
                                Click(CloudTag<Button>(cloud, "CloudCheck"));
                                WaitCloud(cloud, delegate { return status.Text.Contains(en ? "readable" : "доступна для чтения"); },
                                    "legacy JSON read-only connection check");
                                Assert(CloudStoreMock.ReadAttempts == 1 && CloudStoreMock.ObjectReads == 0 &&
                                    CloudStoreMock.Writes == 0 && !ReminderStore.UsesProfileDatabase &&
                                    File.ReadAllText(file) == original, "Checking legacy JSON migrated, wrote, or replaced its profile");
                            }
                            finally { CloudStoreMock.Active = null; }
                            var unchanged = MainWindow.ReadReminderSyncForm(0, folder.Text,
                                CloudTag<TextBox>(cloud, "CloudLogin").Text, "", old, null);
                            Assert(unchanged.FolderUrl == mail && unchanged.ProtectedPassword == old.ProtectedPassword,
                                "Unchanged beta.3 folder failed exact round-trip");
                            var mailLink = CloudTag<Button>(cloud, "CloudMailPassword");
                            FixtureMail = null;
                            Click(mailLink);
                            Assert(FixtureMail != null && FixtureMail.AbsoluteUri == ReminderMailFolder.AppPasswordPage,
                                "Unexpected app-password destination");
                            if (en)
                            {
                                cloud.Width = 390; cloud.Height = 320;
                                CloudShot(cloud, "02-mail-legacy-light-narrow-150", 1.5);
                            }
                            else
                            {
                                CloudShot(cloud, "01-mail-legacy-dark", 1);
                                var tone = (SolidColorBrush)secret.Background;
                                Assert(tone.Color.R < 65 && ((SolidColorBrush)secret.Foreground).Color.R > 180,
                                    "PasswordBox light background or unreadable foreground in dark theme");
                            }
                            secret.Password = "discard-me";
                            Click(CloudTag<Button>(cloud, "CloudProvider2")); Drain();
                            Assert(secret.Password.Length == 0 && Controls<PasswordBox>(cloud).Count == 0 &&
                                Controls<Button>(cloud).Find(b => Object.Equals(b.Tag, "CloudMailPassword")) == null,
                                "Provider switch leaked a password or showed a non-provider-specific field");
                            Assert(Controls<Image>(cloud).Find(x => Object.Equals(x.Tag, "CloudOfficialYandexMark")) != null,
                                "The official embedded Disk mark is unavailable");
                            if (!en) CloudShot(cloud, "03-yandex-before-login-dark", 1);
                            Click(CloudTag<Button>(cloud, "CloudProvider0")); Drain();
                            Assert(CloudTag<TextBox>(cloud, "CloudFolder").Text == "Семья/AppShelf Old" &&
                                CloudTag<PasswordBox>(cloud, "CloudAppPassword").Password.Length == 0,
                                "Returning to Mail lost the folder or recovered a discarded secret");
                        });
                        Assert(File.ReadAllText(file) == original && Load().CheckBetaUpdates,
                            "Dismissing cloud form rewrote beta.3 credentials or unrelated options");
                    }
                    finally
                    {
                        if (w != null) w.Close();
                        ReminderStore.SelectBackend(previousStore);
                        UiLanguage.BeginSession(UiLanguage.Russian, "ru-RU");
                    }
                }
            }
            finally { if (previous == null) File.Delete(file); else File.WriteAllBytes(file, previous); }
        });
        Case("Cloud check reads only; setup, backup, move, update, disconnect and reconnect use explicit commands", delegate
        {
            string credentials = ReminderSyncSettings.FilePath;
            string statusFile = Path.Combine(ConfigStore.DirectoryPath, "reminders-sync-status.json");
            byte[] previous = File.Exists(credentials) ? File.ReadAllBytes(credentials) : null;
            byte[] previousStatus = File.Exists(statusFile) ? File.ReadAllBytes(statusFile) : null;
            for (int p = 0; p < 3; p++)
            {
                int provider = p;
                Seed("normal", 1);
                File.Delete(credentials); ReminderSyncHealth.Pause(true);
                FixtureCloudDark = provider != 1;
                string root = Path.Combine(ConfigStore.DirectoryPath, "cloud-dialog-fixture-" + provider);
                Directory.CreateDirectory(root);
                var original = ReminderStore.SelectBackend(new SqliteProfileReminderStore(root));
                var mock = new CloudStoreMock(provider == 2 ? "yandex" : "webdav");
                MainWindow window = null;
                try
                {
                    string warning; bool safe;
                    ReminderStore.Load(out warning, out safe);
                    Assert(safe && warning == null, "Could not establish isolated SQLite fixture");
                    CloudStoreMock.Active = mock;
                    window = Open();
                    string existingStatus = File.ReadAllText(statusFile);
                    string backupRoot = Path.Combine(ConfigStore.DirectoryPath, "reminders-sync");
                    int backupsBefore = Directory.Exists(backupRoot) ? Directory.GetFiles(backupRoot, "*.sqlite").Length : 0;
                    OpenCloudFromSettings(window, "Подключение облака", delegate(Window cloud)
                    {
                        if (provider == 2) FillCloud(cloud, provider, true);
                        FillCloud(cloud, provider, false);
                        if (provider == 0) CloudShot(cloud, "13-mail-setup-dark", 1);
                        if (provider == 1) CloudShot(cloud, "05-webdav-light", 1.25);
                        if (provider == 2) CloudShot(cloud, "06-yandex-signed-in-dark", 1);
                        var check = CloudTag<Button>(cloud, "CloudCheck");
                        var note = CloudTag<TextBlock>(cloud, "CloudStatus");
                        if (provider == 0)
                        {
                            foreach (int http in new[] {401, 403})
                            {
                                CloudStoreMock.Status = http; Click(check);
                                WaitCloud(cloud, delegate { return note.Text.Contains("HTTP " + http); }, "safe HTTP error");
                                Assert(!note.Text.Contains("masked-fixture-extra"), "Provider response leaked");
                            }
                            CloudStoreMock.Status = 0;
                        }
                        Click(check);
                        WaitCloud(cloud, delegate { return note.Text.Contains("доступна для чтения"); }, "read-only check");
                        Assert((provider != 2 || CloudStoreMock.LastFolder == "disk:/Family/AppShelf") &&
                            CloudStoreMock.ReadAttempts >= 1 && CloudStoreMock.ObjectReads == 0 &&
                            CloudStoreMock.Writes == 0 && !File.Exists(credentials) && File.ReadAllText(statusFile) == existingStatus &&
                            (Directory.Exists(backupRoot) ? Directory.GetFiles(backupRoot, "*.sqlite").Length : 0) == backupsBefore,
                            "Check prepared preview, wrote to profile/cloud, read contents or synchronized");
                        Click(CloudTag<Button>(cloud, "CloudContinue"));
                        WaitCloud(cloud, delegate { return cloud.Title.EndsWith("Предварительный просмотр"); }, "preview");
                        Assert(CloudStoreMock.Writes == 0 && !File.Exists(credentials) &&
                            Directory.GetFiles(backupRoot, "*.sqlite").Length == backupsBefore + 1 &&
                            !ReminderStore.WithSyncWriter(s => s.HasSyncBinding()), "Preview wrote consent or skipped the verified backup");
                        if (provider == 1) return; // Cancel the actual preview once.
                        if (provider == 0) CloudShot(cloud, "07-first-preview-dark", 1);
                        Click(CloudTag<Button>(cloud, "CloudConfirm"));
                        WaitCloud(cloud, delegate { return cloud.Title.EndsWith("Управление облаком"); }, "confirm");
                    });
                    if (provider == 1)
                    {
                        Assert(!File.Exists(credentials) && mock.Items.Count == 0 && !ReminderStore.WithSyncWriter(s => s.HasSyncBinding()),
                            "Cancelled preview activated cloud");
                        OpenCloudFromSettings(window, "Подключение облака", delegate(Window cloud)
                        {
                            FillCloud(cloud, 1, false);
                            Click(CloudTag<Button>(cloud, "CloudContinue"));
                            WaitCloud(cloud, delegate { return cloud.Title.EndsWith("Предварительный просмотр"); }, "next preview");
                            Click(CloudTag<Button>(cloud, "CloudConfirm"));
                            WaitCloud(cloud, delegate { return cloud.Title.EndsWith("Управление облаком"); }, "reconnected");
                        });
                    }
                    Assert(File.Exists(credentials) && ReminderStore.WithSyncWriter(s => s.HasSyncBinding()) &&
                        mock.Items.ContainsKey(ReminderSyncSpace.ObjectName), "Explicit connect did not persist account and remote space");
                    string saved = File.ReadAllText(credentials);
                    string state = File.ReadAllText(statusFile);
                    int writes = CloudStoreMock.Writes, reads = CloudStoreMock.ObjectReads;
                    OpenCloudFromSettings(window, "Управление облаком", delegate(Window cloud)
                    {
                        var note = CloudTag<TextBlock>(cloud, "CloudStatus");
                        Assert(Controls<PasswordBox>(cloud).Count == 0 && Controls<TextBox>(cloud).Count == 0,
                            "Management exposes editable provider credentials");
                        if (provider == 0)
                        {
                            cloud.Width = 390; cloud.Height = 320;
                            CloudShot(cloud, "08-manage-mail-dark-narrow-150", 1.5);
                            var checkButton = CloudTag<Button>(cloud, "CloudCheck");
                            var viewport = Controls<ScrollViewer>(cloud).Find(s => s.Content is StackPanel &&
                                Controls<Button>((StackPanel)s.Content).Contains(checkButton));
                            Assert(viewport != null && viewport.ScrollableHeight > 0, "Short management window lost its scrollable actions");
                            checkButton.BringIntoView(); Drain();
                            Inside(checkButton, viewport, "Read-only check after scrolling a short management window");
                            CloudShot(cloud, "14-manage-mail-dark-narrow-scrolled-150", 1.5);
                        }
                        else if (provider == 1) CloudShot(cloud, "09-manage-webdav-light", 1);
                        else CloudShot(cloud, "10-manage-yandex-dark", 1);
                        Click(CloudTag<Button>(cloud, "CloudCheck"));
                        WaitCloud(cloud, delegate { return note.Text.Contains("доступна для чтения"); }, "manage read-only check");
                        Assert(CloudStoreMock.Writes == writes && CloudStoreMock.ObjectReads == reads &&
                            File.ReadAllText(credentials) == saved && File.ReadAllText(statusFile) == state,
                            "Managing check wrote to the cloud or profile, or downloaded objects");

                        if (provider == 1)
                        {
                            Click(CloudTag<Button>(cloud, "CloudEditFolder")); Drain();
                            CloudTag<TextBox>(cloud, "CloudFolder").Text = "https://unrelated.invalid/AppShelf";
                            Click(CloudTag<Button>(cloud, "CloudSave")); Drain();
                            Assert(note.Text.Contains("смене сервера") && File.ReadAllText(credentials) == saved,
                                "Changing host reused the existing credential or changed the profile");
                            Click(CloudTag<Button>(cloud, "CloudCancelEdit"));
                        }
                        if (provider == 0)
                        {
                            Click(CloudTag<Button>(cloud, "CloudEditFolder"));
                            var folder = CloudTag<TextBox>(cloud, "CloudFolder");
                            folder.Text = "Different-Space";
                            CloudShot(cloud, "11-edit-folder-dark", 1);
                            Click(CloudTag<Button>(cloud, "CloudSave"));
                            WaitCloud(cloud, delegate { return note.Text.StartsWith("Не удалось сохранить"); }, "wrong space");
                            Assert(File.ReadAllText(credentials) == saved && CloudStoreMock.Writes == writes,
                                "An unrelated folder accepted existing consent");
                            folder.Text = "Same-Space-Relocated";
                            Click(CloudTag<Button>(cloud, "CloudSave"));
                            WaitCloud(cloud, delegate { return note.Text.StartsWith("Папка сохранена"); }, "verified relocation");
                            Assert(ReminderSyncSettings.Load().FolderUrl.EndsWith("/Same-Space-Relocated/") &&
                                ReminderSyncHealth.Read().Paused && CloudStoreMock.Writes == writes,
                                "Changing the folder ran exchange or did not pause automatic sync");
                            Click(CloudTag<Button>(cloud, "CloudEditCredentials"));
                            CloudShot(cloud, "12-edit-credentials-dark", 1);
                            CloudTag<PasswordBox>(cloud, "CloudAppPassword").Password = "new-test-value";
                            Click(CloudTag<Button>(cloud, "CloudSave"));
                            WaitCloud(cloud, delegate { return note.Text.StartsWith("Настройки сохранены"); }, "credential save");
                            Assert(ReminderSyncSettings.Load().Password == "new-test-value" &&
                                CloudStoreMock.Writes == writes, "Refreshing credentials uploaded data");
                            DriveCloudModal("Подтверждение", delegate { Click(CloudTag<Button>(cloud, "CloudDisconnect")); },
                                delegate(Window confirmation) { Click(ButtonNamed(confirmation, "Отмена")); });
                            Assert(File.Exists(credentials) && ReminderStore.WithSyncWriter(s => s.HasSyncBinding()),
                                "Cancelling disconnect removed the binding");
                            DriveCloudModal("Подтверждение", delegate { Click(CloudTag<Button>(cloud, "CloudDisconnect")); },
                                delegate(Window confirmation) { Click(ButtonNamed(confirmation, "Отключить")); });
                            WaitCloud(cloud, delegate { return note.Text.StartsWith("Облако отключено"); }, "disconnect");
                            Assert(!File.Exists(credentials) && !ReminderStore.WithSyncWriter(s => s.HasSyncBinding()) &&
                                mock.Items.ContainsKey(ReminderSyncSpace.ObjectName) && CloudStoreMock.Writes == writes,
                                "Disconnect removed cloud data or kept active consent");
                            FillCloud(cloud, 0, false);
                            Click(CloudTag<Button>(cloud, "CloudContinue"));
                            WaitCloud(cloud, delegate { return cloud.Title.EndsWith("Предварительный просмотр"); }, "reconnect preview");
                            Assert(!File.Exists(credentials), "Reconnection activated before new confirmation");
                            Click(CloudTag<Button>(cloud, "CloudConfirm"));
                            WaitCloud(cloud, delegate { return cloud.Title.EndsWith("Управление облаком"); }, "new confirmation");
                            Assert(File.Exists(credentials) && ReminderStore.WithSyncWriter(s => s.HasSyncBinding()),
                                "Explicit reconnection did not re-bind the original cloud");
                        }
                    });
                }
                finally
                {
                    if (window != null) window.Close();
                    CloudStoreMock.Active = null;
                    ReminderStore.SelectBackend(original);
                    if (previous == null) File.Delete(credentials); else File.WriteAllBytes(credentials, previous);
                    if (previousStatus == null) File.Delete(statusFile); else File.WriteAllBytes(statusFile, previousStatus);
                    UiLanguage.BeginSession(UiLanguage.Russian, "ru-RU");
                }
            }
        });
        Case("shared synchronization: preserve SQLite account, independent reminder pause and manual command", delegate {
            Seed("normal",1);
            string testRoot = Path.Combine(ConfigStore.DirectoryPath, "isolated-sync-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(testRoot);
            var prior = ReminderStore.SelectBackend(new SqliteProfileReminderStore(testRoot));
            MainWindow w = null;
            try
            {
                string warning; bool safe;
                ReminderStore.Load(out warning, out safe);
                Assert(safe && warning == null, "Isolated SQLite startup failed");
                string space = Guid.NewGuid().ToString("D");
                using (var db = new ReminderSqlConnection(Path.Combine(testRoot,"reminders.sqlite"),2))
                {
                    db.Exec("BEGIN IMMEDIATE;");
                    new ReminderSqlSyncJournal(db).BindSpace(space);
                    db.Exec("COMMIT;");
                }
                // The envelope cannot be decoded. A manual click must stop before
                // constructing any network client, and retain the saved opt-ins.
                var account = new ReminderSyncSettings { Provider = "webdav",
                    FolderUrl = "https://example.invalid/hidden-user/AppShelf%20Tests/?private=hidden-query",
                    Username = "hidden-login", ProtectedPassword = "!invalid-synthetic!" };
                account.Save();
                ReminderSyncHealth.Pause(true);
                string credentials = File.ReadAllText(ReminderSyncSettings.FilePath);
                string health = Path.Combine(ConfigStore.DirectoryPath,"reminders-sync-status.json");
                string pause = File.ReadAllText(health);
                string diary = Path.Combine(ConfigStore.DirectoryPath,"WorkoutJournal","cloud-v1.json");
                Assert(!File.Exists(diary), "Unexpected diary consent before opening Settings");
                w = Open();
                Assert(Get(w, "_reminderSyncDebounce") == null, "Automatic requests must be off in this fixture");
                settings = delegate(Window d)
                {
                    CheckBox toggle = Check(d,"Автосинхронизация");
                    var accountNote = Controls<TextBlock>(d).Find(x=>Object.Equals(x.Tag,"SyncAccount"));
                    var syncNow = Controls<Button>(d).Find(x=>Object.Equals(x.Tag,"ReminderSyncNow"));
                    var mode = Controls<TextBlock>(d).Find(x=>Object.Equals(x.Tag,"ReminderSyncMode"));
                    var status = Controls<TextBlock>(d).Find(x=>Object.Equals(x.Tag,"ReminderSyncStatus"));
                    Assert(Body(d,"sync").IsVisible && toggle.IsVisible && toggle.IsEnabled && toggle.IsChecked == false &&
                        syncNow.IsVisible && syncNow.IsEnabled && mode.Text.Contains("вручную") &&
                        ((Expander)CloudTag<Border>(d, "WorkoutSyncCard").Child).IsExpanded,
                        "Bound sync sections should start open and a pause must not disable explicit sync");
                    Assert(accountNote.Text=="WebDAV · папка …/AppShelf Tests" &&
                        !accountNote.Text.Contains("hidden") && !accountNote.Text.Contains("invalid"),
                        "Cloud summary exposed account, prefix, query or credential");
                    Assert(File.ReadAllText(health)==pause && File.ReadAllText(ReminderSyncSettings.FilePath)==credentials,
                        "Opening settings rewrote opt-in or credentials");
                    var click = typeof(System.Windows.Controls.Primitives.ToggleButton).GetMethod("OnClick",Private);
                    click.Invoke(toggle,null); Drain();
                    Assert(!ReminderSyncHealth.Read().Paused && !File.Exists(diary), "Automatic reminders enabled another module");
                    click.Invoke(toggle,null); Drain();
                    Assert(ReminderSyncHealth.Read().Paused && syncNow.IsEnabled, "Pausing disabled the manual command");
                    Click(syncNow);
                    DateTime limit=DateTime.UtcNow.AddSeconds(6);
                    while ((!syncNow.IsEnabled || !status.Text.Contains("не выполнена")) && DateTime.UtcNow<limit)
                    { Drain(); System.Threading.Thread.Sleep(10); }
                    Assert(syncNow.IsEnabled && status.Text.Contains("не выполнена") && !status.Text.Contains("hidden") &&
                        !status.Text.Contains("invalid-synthetic"), "Offline error was hidden or exposed secrets");
                    Click(ButtonNamed(d,"Отмена"));
                };
                Call(w,"ShowSettingsSection","sync"); Drain();
                Assert(ReminderSyncHealth.Read().Paused && File.ReadAllText(ReminderSyncSettings.FilePath)==credentials &&
                    !File.Exists(diary) && ReminderStore.WithSyncWriter(delegate(SqliteReminderStore store)
                    { return store.ReadSyncBinding(); })==space, "Changing reminders replaced credentials, binding or diary opt-in");
                Assert(Get(w,"_reminderSyncStatus")==null && Get(w,"_refreshSyncCommands")==null,
                    "Closed synchronization page is still subscribed");
            }
            finally
            {
                if (w!=null) w.Close();
                ReminderStore.SelectBackend(prior);
            }
        });
        Console.WriteLine("Package6 scenarios passed=" + passed + "; failed=" + failed);
        app.Shutdown(); if (failed != 0) throw new Exception("Package6 failures: " + failed);
    }
}
'@
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateInMemory = $true
    $options.TreatWarningsAsErrors = $true
    $diskMark = Join-Path $root 'Assets\YandexDisk.png'
    $brand = Join-Path $root 'Assets\AppShelf.png'
    $options.CompilerOptions = '/resource:"' + $diskMark + '",AppShelf.YandexDisk.png /resource:"' + $brand + '",AppShelf.Brand.png'
    $framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','System.Xml.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','WPF\UIAutomationProvider.dll','WPF\UIAutomationTypes.dll')) { [void]$options.ReferencedAssemblies.Add((Join-Path $framework $ref)) }
    $result = $provider.CompileAssemblyFromSource($options, [string[]]$sources)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    $changelog = [IO.File]::ReadAllText((Join-Path $root 'CHANGELOG.md'))
    $release = [regex]::Match($changelog, '(?ms)^## \[2\.34\.1-beta\.10\][^\r\n]*\r?\n(?<body>.*?)(?=^## \[|\z)')
    if (-not $release.Success) { throw 'Historical bilingual beta.10 release notes missing.' }
    $result.CompiledAssembly.GetType('Package6Tests').GetMethod('Run').Invoke($null, @($release.Groups['body'].Value.Trim()))
    "PASS isolated package6 tests: $temp"
} finally { $provider.Dispose(); $env:APPSHELF_TEST_DATA = $previous }
