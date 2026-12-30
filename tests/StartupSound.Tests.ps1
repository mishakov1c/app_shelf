# Windows PowerShell 5.1 -STA. Real WPF/isolated HKCU key; no sounds or production Run writes.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$id = [Guid]::NewGuid().ToString('N')
$temp = Join-Path $env:LOCALAPPDATA ('Temp\opencode\AppShelf-StartupSound-' + $id)
$data = Join-Path $temp 'TestData'
[void][IO.Directory]::CreateDirectory($data)
$testKey = 'Software\AppShelf.Tests\Package8-' + $id
$previous = $env:APPSHELF_TEST_DATA
$env:APPSHELF_TEST_DATA = $data
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $sources = @()
    foreach ($file in @('AppShelf.cs','AppShelfExtras.cs','FluentUi.cs','Reminders.cs','SqliteReminderStore.cs','WeatherProviders.cs','BackupManager.cs','VersionInfo.cs','SiteLinks.cs','WindowsIntegration.cs','MediaPcRemote.cs','MediaPcRemoteUi.cs','ThirdParty/MediaQr/BitArrayExtensions.cs','ThirdParty/MediaQr/DataTooLongException.cs','ThirdParty/MediaQr/Objects.cs','ThirdParty/MediaQr/QrCode.cs','ThirdParty/MediaQr/QrSegment.cs','ThirdParty/MediaQr/ReedSolomonGenerator.cs','Collections.cs','CollectionsWindow.cs','AppUpdate.cs','AppUpdateWindow.cs','PluginPackages.cs','PluginManagerWindow.cs','PluginProtocol.cs','PluginRuntime.cs','PluginWidgetView.cs')) {
        $text = [IO.File]::ReadAllText((Join-Path $root $file))
        if ($file -eq 'AppShelf.cs') {
            $anchor = 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf"'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Storage isolation anchor missing.' }
            $text = $text.Replace($anchor, 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"')
            $errorDialog = 'MessageBox.Show\(this, title \+ "\\n\\n" \+ error.Message \+\s*UiLanguage\.T\("[^"\r\n]*", "[^"\r\n]*"\) \+ ConfigStore.LogPath, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error\);'
            if ([regex]::Matches($text, $errorDialog).Count -ne 1) { throw 'Error boundary missing.' }
            $text = [regex]::Replace($text, $errorDialog, 'StartupSoundTests.Errors++;')
            $anchor = 'bool? savedSettings = dialog.ShowDialog();'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Settings boundary missing.' }
            $text = $text.Replace($anchor, 'bool? savedSettings = StartupSoundTests.Settings(dialog);')
            $text = $text.Replace('new Forms.NotifyIcon()', 'StartupSoundTests.NewTray()')
            $text = $text.Replace('_trayIcon = StartupSoundTests.NewTray();', '_trayIcon = StartupSoundTests.NewTray(); StartupSoundTests.AfterTrayCreated();')
            $text = $text.Replace('Drawing.Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule.FileName)', 'StartupSoundTests.TrayImage()')
            # Replace the invocation only: retain the real WPF handler and its guard in the assembly.
            $anchor = '                RunApplication();'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Entry-point boundary missing.' }
            $text = $text.Replace($anchor, '                StartupSoundTests.ChildRun();')
            $index = $text.IndexOf('    public static class Program')
            $text = $text.Substring(0, $index) + $text.Substring($index).Replace('MessageBox.Show(', 'StartupSoundTests.Notice(')
            $text = $text.Replace('AppShelf.Profile.', ('AppShelf.Package8.' + $id + '.'))
        }
        if ($file -eq 'WindowsIntegration.cs') {
            $anchor = 'Software\Microsoft\Windows\CurrentVersion\Run'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Registry isolation anchor missing.' }
            $text = $text.Replace($anchor, $testKey)
            $text = $text.Replace('Process.GetCurrentProcess().MainModule.FileName', 'StartupSoundTests.Executable')
            $text = $text.Replace('            string value = null;', '            StartupSoundTests.BeforeRead(); string value = null;')
            $text = $text.Replace('public static void WriteRaw(string command)' + "`r`n" + '        {', 'public static void WriteRaw(string command)' + "`r`n" + '        { StartupSoundTests.BeforeWrite();')
            # Also supports LF sources.
            $text = $text.Replace('public static void WriteRaw(string command)' + "`n" + '        {', 'public static void WriteRaw(string command)' + "`n" + '        { StartupSoundTests.BeforeWrite();')
            if (-not $text.Contains('{ StartupSoundTests.BeforeWrite();')) { throw 'Registry fault boundary missing.' }
            $text = $text.Replace('key.SetValue(AppValueName, command, RegistryValueKind.String);', 'key.SetValue(AppValueName, command, RegistryValueKind.String); StartupSoundTests.AfterWrite();')
            $text = $text.Replace('System.Media.SystemSounds.Asterisk.Play();', 'StartupSoundTests.PomodoroSounds++;')
            $text = $text.Replace('System.Media.SystemSounds.Exclamation.Play();', 'StartupSoundTests.ReminderSounds++;')
            $anchor = 'if (generation != customSoundGeneration || (preview && previewToken != previewGeneration)) return;'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Custom sound cancellation boundary missing.' }
            $workerBoundary = '(using \(System\.Media\.SoundPlayer player = new System\.Media\.SoundPlayer\(wave\)\)\s*\{)(\s*lock \(CustomSoundGate\)\s*if \(generation != customSoundGeneration \|\| \(preview && previewToken != previewGeneration\)\) return;)'
            if ([regex]::Matches($text, $workerBoundary).Count -ne 1) { throw 'Custom sound worker boundary missing or ambiguous.' }
            $text = [regex]::Replace($text, $workerBoundary, '$1 StartupSoundTests.BeforeCustomPlayback();$2')
            $anchor = 'player.PlaySync();'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Custom sound playback boundary missing.' }
            $text = $text.Replace($anchor, 'StartupSoundTests.PlayCustom(wave);')
        }
        $text = [regex]::Replace($text, '_trayIcon.ShowBalloonTip\([^;]+\);', 'StartupSoundTests.Balloons++;')
        $sources += $text.Replace('SiteLinks.FetchFavicon(site)', 'false')
    }
    $sources += @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppShelf;
using Forms = System.Windows.Forms;

public static class StartupSoundTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    public static string Executable = @"C:\Test Applications\App Shelf.exe";
    public static string TestExecutable;
    public static int Errors, Writes, PomodoroSounds, ReminderSounds, Balloons, CustomPlays;
    private static readonly ManualResetEvent CustomEntered = new ManualResetEvent(false);
    private static readonly ManualResetEvent CustomRelease = new ManualResetEvent(true);
    public static void BeforeCustomPlayback()
    {
        CustomEntered.Set();
        if (!CustomRelease.WaitOne(5000)) throw new TimeoutException("Custom sound test gate timeout");
    }
    public static void PlayCustom(Stream wave)
    {
        if (wave.Length <= 44) throw new InvalidDataException("Missing custom PCM");
        Interlocked.Increment(ref CustomPlays);
    }
    private static void WaitCustomIdle()
    {
        FieldInfo gate = typeof(NotificationAudio).GetField("CustomSoundGate", BindingFlags.Static | BindingFlags.NonPublic);
        FieldInfo busy = typeof(NotificationAudio).GetField("customSoundBusy", BindingFlags.Static | BindingFlags.NonPublic);
        Stopwatch watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 5000)
        {
            lock (gate.GetValue(null)) if (!(bool)busy.GetValue(null)) return;
            Thread.Sleep(5);
        }
        throw new Exception("Custom sound worker did not become idle");
    }
    public static bool FailWrite, FailAfterWrite, FailRead, FailTray, NullIcon, FailTrayAfterCreate;
    private static int passed, failed;
    private static Action<Window> settings;
    private static bool saveSettings;
    public static void BeforeRead() { if (FailRead) throw new UnauthorizedAccessException("Injected registry read failure"); }
    public static void BeforeWrite() { Writes++; if (FailWrite) { FailWrite = false; throw new UnauthorizedAccessException("Injected registry write failure"); } }
    public static void AfterWrite() { if (FailAfterWrite) { FailAfterWrite = false; throw new IOException("Injected partial registry write"); } }
    public static Forms.NotifyIcon NewTray() { if (FailTray) throw new InvalidOperationException("Injected unavailable tray"); return new Forms.NotifyIcon(); }
    public static void AfterTrayCreated() { if (FailTrayAfterCreate) throw new InvalidOperationException("Injected partial tray initialization failure"); }
    public static System.Drawing.Icon TrayImage() { return NullIcon ? null : (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone(); }
    public static MessageBoxResult Notice(string text, string title, MessageBoxButton buttons, MessageBoxImage image)
    {
        File.AppendAllText(Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "notice.txt"), text); return MessageBoxResult.OK;
    }
    public static void ChildRun()
    {
        string folder = Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA");
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--render-failure") >= 0)
        {
            RenderFailureProbe(folder);
            return;
        }
        // Publish the readiness marker only after the writer has closed it.
        string marker = Path.Combine(folder, "started.txt");
        string temporary = marker + ".tmp";
        File.WriteAllText(temporary, WindowsStartup.IsTrayLaunch().ToString());
        File.Move(temporary, marker);
        if (Environment.GetEnvironmentVariable("APPSHELF_HOLD_TEST") == "1")
            using (EventWaitHandle stop = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\AppShelf.Package8." + new DirectoryInfo(folder).Name)) stop.WaitOne(20000);
    }
    private static void RenderFailureProbe(string folder)
    {
        // Invoke the compiled production callback in a disposable process, not the user's app.
        Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int exits = 0, exitCode = 0;
        DispatcherFrame shutdownFrame = new DispatcherFrame();
        app.Exit += delegate(object sender, ExitEventArgs e)
        {
            exits++; exitCode = e.ApplicationExitCode; shutdownFrame.Continue = false;
        };
        MethodInfo callback = null;
        foreach (Type type in typeof(Program).Assembly.GetTypes())
        {
            if (!type.FullName.StartsWith("AppShelf.Program", StringComparison.Ordinal)) continue;
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length == 2 && parameters[1].ParameterType == typeof(DispatcherUnhandledExceptionEventArgs))
                    callback = method;
            }
        }
        Assert(callback != null, "Production render-failure callback missing");
        object target = callback.IsStatic ? null : Activator.CreateInstance(callback.DeclaringType, true);
        if (target != null)
            foreach (FieldInfo field in target.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (field.FieldType == typeof(Application)) field.SetValue(target, app);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            Exception error = new System.Runtime.InteropServices.COMException("UCEERR_RENDERTHREADFAILURE-test",
                unchecked((int)0x88980406));
            object args = Activator.CreateInstance(typeof(DispatcherUnhandledExceptionEventArgs),
                BindingFlags.Instance | BindingFlags.NonPublic, null,
                new object[] { Dispatcher.CurrentDispatcher }, null);
            FieldInfo exceptionField = typeof(DispatcherUnhandledExceptionEventArgs).GetField("_exception",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert(exceptionField != null, "Runtime dispatcher exception boundary missing");
            exceptionField.SetValue(args, error);
            callback.Invoke(target, new object[] { app, args });
            Assert(((DispatcherUnhandledExceptionEventArgs)args).Handled, "Render failure was not handled");
        }
        // Shutdown is dispatched asynchronously; let the real queued shutdown callback run.
        DispatcherTimer deadline = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        deadline.Tick += delegate { shutdownFrame.Continue = false; };
        deadline.Start();
        if (exits == 0) Dispatcher.PushFrame(shutdownFrame);
        deadline.Stop();
        Assert(exits == 1 && exitCode == -1, "Render failure did not shut down once with failure exit code");
        string log = File.ReadAllText(ConfigStore.LogPath);
        Assert(log.Split(new string[] { "UCEERR_RENDERTHREADFAILURE-test" }, StringSplitOptions.None).Length == 2,
            "Repeated render failure was logged more than once");
        string notice = File.ReadAllText(Path.Combine(folder, "notice.txt"));
        Assert(notice.Split(new string[] { "WPF" }, StringSplitOptions.None).Length == 2,
            "Repeated render failure showed more than one notice");
        File.WriteAllText(Path.Combine(folder, "wpf-pass.txt"), "PASS");
    }
    public static bool Settings(Window d)
    {
        Exception error = null;
        d.ShowInTaskbar = false;
        d.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
            try { settings(d); if (d.IsVisible) Click(ButtonNamed(d, saveSettings ? "Сохранить" : "Отмена")); }
            catch (Exception ex) { error = ex; d.Close(); }
        }));
        bool result = d.ShowDialog() == true; Drain(); if (error != null) throw error; return result;
    }
    private static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static object Get(MainWindow w, string name) { return typeof(MainWindow).GetField(name, Private).GetValue(w); }
    private static void Set(MainWindow w, string name, object value) { typeof(MainWindow).GetField(name, Private).SetValue(w, value); }
    private static object Call(MainWindow w, string name, params object[] args)
    {
        try { return typeof(MainWindow).GetMethod(name, Private).Invoke(w, args); } catch (TargetInvocationException ex) { throw ex.InnerException; }
    }
    private static AppConfig Live(MainWindow w) { return (AppConfig)Get(w, "_config"); }
    private static AppConfig Load() { string warning; bool safe; AppConfig c = ConfigStore.Load(out warning, out safe); Assert(safe && warning == null, "Config load failed"); return c; }
    private static void Drain() { Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {})); }
    private static List<T> Controls<T>(DependencyObject root) where T : DependencyObject
    {
        List<T> result = new List<T>(); if (root is T) result.Add((T)root);
        foreach (object child in LogicalTreeHelper.GetChildren(root)) if (child is DependencyObject) result.AddRange(Controls<T>((DependencyObject)child)); return result;
    }
    private static Button ButtonNamed(Window d, string text) { foreach (Button b in Controls<Button>(d)) if (Convert.ToString(b.Content) == text) return b; throw new Exception("Button missing: " + text); }
    private static CheckBox Check(Window d, string text) { foreach (CheckBox c in Controls<CheckBox>(d)) if (Convert.ToString(c.Content) == text) return c; throw new Exception("Checkbox missing: " + text); }
    private static void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Drain(); }
    private static void Seed(bool maximized)
    {
        FailWrite = FailAfterWrite = FailRead = FailTray = NullIcon = FailTrayAfterCreate = false;
        ConfigStore.Save(new AppConfig { ShowNetwork = false, ShowWeather = false, RdpKeepAwake = false,
            WindowPlacementSaved = true, WindowLeft = 80, WindowTop = 90, WindowWidth = 720, WindowHeight = 510, WindowMaximized = maximized, MinimizeToTray = true, CloseToTray = false });
        ReminderStore.Save(new ReminderDocument()); WindowsStartup.WriteRaw(null); Writes = 0;
    }
    private static MainWindow Open(bool tray, bool maximized)
    {
        MainWindow w = new MainWindow(tray);
        w.SourceInitialized -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), w, typeof(MainWindow).GetMethod("OnWindowSourceInitialized", Private));
        w.Show(); Drain(); return w;
    }
    private static void Edit(MainWindow w, bool save, Action<Window> action) { saveSettings = save; settings = action; Call(w, "ShowSettings"); }
    private static void ForceExit(MainWindow w) { Set(w, "_explicitExitRequested", true); w.Close(); }
    private static void Startup(Window d, bool enabled, bool tray)
    {
        Check(d, "Запускать AppShelf при входе в Windows").IsChecked = enabled;
        Check(d, "При автозапуске сразу скрывать в трей").IsChecked = tray;
    }
    private static void Picture(FrameworkElement view, string name)
    {
        view.UpdateLayout(); RenderTargetBitmap image = new RenderTargetBitmap((int)Math.Ceiling(view.RenderSize.Width), (int)Math.Ceiling(view.RenderSize.Height), 96, 96, PixelFormats.Pbgra32);
        DrawingVisual visual = new DrawingVisual(); using (DrawingContext dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(view) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(view.RenderSize) }, null, new Rect(view.RenderSize));
        image.Render(visual); PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using (FileStream s = File.Create(Path.Combine(new DirectoryInfo(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA")).Parent.FullName, name + ".png"))) encoder.Save(s);
    }
    private static void Case(string name, Action test)
    {
        try { test(); passed++; Console.WriteLine("PASS " + name); } catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
    }
    private static Process Child(string folder, string args, bool hold)
    {
        Directory.CreateDirectory(folder); ProcessStartInfo info = new ProcessStartInfo(TestExecutable, args) { UseShellExecute = false, CreateNoWindow = true };
        info.EnvironmentVariables["APPSHELF_TEST_DATA"] = folder; info.EnvironmentVariables["APPSHELF_HOLD_TEST"] = hold ? "1" : "0"; return Process.Start(info);
    }
    private static void WaitStarted(Process p, string path)
    {
        Stopwatch watch = Stopwatch.StartNew(); while (!File.Exists(path) && !p.HasExited && watch.ElapsedMilliseconds < 5000) Thread.Sleep(20); Assert(File.Exists(path), "Child entry point did not start");
    }
    public static void Run()
    {
        Assert(ConfigStore.DirectoryPath == Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"), "Data isolation failed");
        Application app = new Application(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown; FluentUi.Install(app);
        Case("enable/disable quoted startup command and tray argument", delegate {
            Seed(false); WindowsStartup.Apply(true, false); WindowsStartup.State state = WindowsStartup.Read(); Assert(state.RawValue == "\"" + Executable + "\"" && state.PointsToCurrentExe && !state.InTray, "Normal command incorrect");
            WindowsStartup.Apply(true, true); state = WindowsStartup.Read(); Assert(state.RawValue == "\"" + Executable + "\" --tray" && state.InTray && state.PointsToCurrentExe, "Tray command incorrect"); WindowsStartup.Apply(false, true); Assert(!WindowsStartup.Read().Enabled, "Disable failed");
        });
        foreach (bool hidden in new bool[] { false, true }) { bool h = hidden; Case("settings save startup hidden=" + h, delegate {
            Seed(false); MainWindow w = Open(false, false); try { Edit(w, true, delegate(Window d) { Startup(d, true, h); }); Assert(WindowsStartup.Read().Enabled && WindowsStartup.Read().InTray == h && Writes == 1, "Settings startup not applied once"); Edit(w, true, delegate(Window d) { Startup(d, false, h); }); Assert(!WindowsStartup.Read().Enabled, "Settings disable failed"); } finally { w.Close(); }
        }); }
        Case("unrelated settings do not rewrite registry, moved EXE updates it", delegate {
            Seed(false); WindowsStartup.Apply(true, true); Writes = 0; MainWindow w = Open(false, false); string original = Executable;
            try { Edit(w, true, delegate(Window d) { Check(d, "Включить звуки AppShelf").IsChecked = false; }); Assert(Writes == 0, "Unrelated save rewrote Run value"); Executable = @"C:\Moved Application\AppShelf.exe"; Edit(w, true, delegate(Window d) {}); Assert(Writes == 1 && WindowsStartup.Read().PointsToCurrentExe, "Moved EXE path not updated"); } finally { Executable = original; w.Close(); }
        });
        Case("cancel does not apply registry or audio config", delegate {
            Seed(false); MainWindow w = Open(false, false); try { Edit(w, false, delegate(Window d) { Startup(d, true, true); Check(d, "Включить звуки AppShelf").IsChecked = false; }); Assert(Writes == 0 && !WindowsStartup.Read().Enabled && Live(w).SoundsEnabled == true && Load().SoundsEnabled == true, "Cancel applied changes"); } finally { w.Close(); }
        });
        foreach (string failure in new string[] { "registry", "partial", "config" }) { string f = failure; Case("atomic settings failure " + f, delegate {
            Seed(false); string old = "\"C:\\Old App\\AppShelf.exe\" --tray"; WindowsStartup.WriteRaw(old); MainWindow w = Open(false, false);
            try { string before = File.ReadAllText(ConfigStore.FilePath); int errors = Errors;
                Action change = delegate { Edit(w, true, delegate(Window d) { Startup(d, true, false); Check(d, "Включить звуки AppShelf").IsChecked = false; }); };
                if (f == "config") using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read)) change();
                else { FailWrite = f == "registry"; FailAfterWrite = f == "partial"; change(); }
                Assert(Errors > errors && WindowsStartup.Read().RawValue == old && Live(w).SoundsEnabled == true && File.ReadAllText(ConfigStore.FilePath) == before, "Failure changed old Run/config");
            } finally { w.Close(); }
        }); }
        foreach (bool maximized in new bool[] { false, true }) { bool max = maximized; Case("hidden launch, tray/hotkey reopen and geometry maximized=" + max, delegate {
            Seed(max); MainWindow w = new MainWindow(true); bool flashed = false; w.IsVisibleChanged += delegate { if (w.IsVisible && w.WindowState != WindowState.Minimized) flashed = true; };
            w.SourceInitialized -= (EventHandler)Delegate.CreateDelegate(typeof(EventHandler), w, typeof(MainWindow).GetMethod("OnWindowSourceInitialized", Private));
            try { w.Show(); Drain(); Assert(!w.IsVisible && !w.ShowInTaskbar && !flashed, "Hidden startup exposed a window/taskbar button");
                Assert(((DispatcherTimer)Get(w, "_pomodoroTimer")).IsEnabled && ((DispatcherTimer)Get(w, "_remindersTimer")).IsEnabled, "Hidden timers did not start");
                Call(w, "SaveWindowPlacement"); Assert(Load().WindowMaximized == max && Math.Abs(Load().WindowWidth - 720) < 3 && Math.Abs(Load().WindowHeight - 510) < 3, "Hidden save lost normal/maximized geometry");
                Forms.NotifyIcon tray = (Forms.NotifyIcon)Get(w, "_trayIcon"); ((Forms.ToolStripMenuItem)tray.ContextMenuStrip.Items["AppShelfTrayOpen"]).PerformClick(); Drain(); Assert(w.IsVisible && w.ShowInTaskbar && w.WindowState == (max ? WindowState.Maximized : WindowState.Normal), "Tray reopen lost state");
                Call(w, "SaveWindowPlacement"); Assert(Load().WindowMaximized == max && Math.Abs(Load().WindowWidth - 720) < 3 && Math.Abs(Load().WindowHeight - 510) < 3, "Geometry lost after hidden startup");
                w.Hide(); object[] args = new object[] { IntPtr.Zero, 0x0312, new IntPtr(0x4711), IntPtr.Zero, false }; Call(w, "GlobalHotKeyMessage", args); Drain(); Assert(w.IsVisible && (bool)args[4], "Hotkey message did not reopen window");
            } finally { w.Close(); }
        }); }
        Case("legacy close-to-tray fallback and new preference roundtrip", delegate {
            Seed(false);
            AppConfig c = Load(); c.CloseToTray = null; c.MinimizeToTray = true; ConfigStore.Save(c);
            Assert(Load().CloseToTrayEnabled && !Load().CloseToTray.HasValue,
                "Legacy enabled tray preference was not honored");
            c.MinimizeToTray = false; ConfigStore.Save(c);
            Assert(!Load().CloseToTrayEnabled, "Legacy disabled preference was not honored");
            c.CloseToTray = true; ConfigStore.Save(c);
            Assert(Load().CloseToTrayEnabled && Load().CloseToTray == true,
                "Explicit new preference did not override legacy false");
            c.CloseToTray = false; c.MinimizeToTray = true; ConfigStore.Save(c);
            Assert(!Load().CloseToTrayEnabled && Load().CloseToTray == false,
                "Explicit new false preference did not survive serialization");
        });
        Case("minimize always stays in taskbar even when close-to-tray enabled", delegate {
            Seed(false); AppConfig c = Load(); c.CloseToTray = true; ConfigStore.Save(c);
            MainWindow w = Open(false, false); try {
                w.WindowState = WindowState.Minimized; Drain();
                Assert(w.IsVisible && w.ShowInTaskbar &&
                    w.WindowState == WindowState.Minimized,
                    "Minimize incorrectly hid the window in the tray");
                Call(w, "ShowPanel"); Drain();
                Assert(w.IsVisible && w.WindowState == WindowState.Normal,
                    "Restoring from the taskbar lost the normal window");
            } finally { ForceExit(w); }
        });
        Case("close button hides into tray and tray Exit always terminates", delegate {
            Seed(false); AppConfig c = Load(); c.CloseToTray = true; ConfigStore.Save(c);
            MainWindow w = Open(false, false); int closed = 0;
            w.Closed += delegate { closed++; };
            try {
                Forms.NotifyIcon tray = (Forms.NotifyIcon)Get(w, "_trayIcon");
                Assert(tray != null && tray.Visible && tray.Icon != null,
                    "Tray was not available for the close interception test");
                w.Close(); Drain();
                Assert(!w.IsVisible && closed == 0 && tray.Visible,
                    "Close did not leave the application alive in tray");
                ((Forms.ToolStripMenuItem)tray.ContextMenuStrip.Items["AppShelfTrayOpen"]).PerformClick(); Drain();
                Assert(w.IsVisible, "Tray Open did not restore a hidden window");
                w.Close(); Drain();
                Assert(!w.IsVisible && closed == 0, "Second close unexpectedly exited");
                Assert(tray.ContextMenuStrip.Items["AppShelfTrayUpdates"] is Forms.ToolStripMenuItem &&
                    tray.ContextMenuStrip.Items["AppShelfTrayExit"] is Forms.ToolStripMenuItem,
                    "Tray updates and Exit must be distinct commands");
                ((Forms.ToolStripMenuItem)tray.ContextMenuStrip.Items["AppShelfTrayExit"]).PerformClick(); Drain();
                Assert(closed == 1, "Tray Exit was intercepted instead of closing the application");
            } finally { if (closed == 0) ForceExit(w); }
        });
        Case("close preference off exits, and shutdown bypasses close-to-tray", delegate {
            Seed(false); AppConfig c = Load(); c.CloseToTray = false; ConfigStore.Save(c);
            MainWindow w = Open(false, false); int closed = 0;
            w.Closed += delegate { closed++; };
            try { w.Close(); Drain(); Assert(closed == 1, "Disabled preference did not close the application"); }
            finally { if (closed == 0) ForceExit(w); }
            c.CloseToTray = true; ConfigStore.Save(c);
            MainWindow shutdown = Open(false, false); int ended = 0;
            shutdown.Closed += delegate { ended++; };
            try {
                Set(shutdown, "_sessionEnding", true);
                shutdown.Close(); Drain();
                Assert(ended == 1, "Windows session ending was intercepted by tray hiding");
            } finally { if (ended == 0) ForceExit(shutdown); }
        });
        Case("close preference cannot hide the app when the tray is unavailable", delegate {
            Seed(false); AppConfig c = Load(); c.CloseToTray = true; ConfigStore.Save(c);
            FailTray = true; MainWindow w = Open(false, false); int closed = 0;
            w.Closed += delegate { closed++; };
            try {
                w.Close(); Drain();
                Assert(closed == 1, "Close left an inaccessible background application");
            } finally { FailTray = false; if (closed == 0) ForceExit(w); }
        });
        Case("settings save changes close-to-tray without changing the legacy field", delegate {
            Seed(false); AppConfig c = Load(); c.MinimizeToTray = false;
            c.CloseToTray = null; ConfigStore.Save(c);
            MainWindow w = Open(false, false); try {
                Edit(w, true, delegate(Window d) {
                    CheckBox close = Check(d, "При закрытии окна сворачивать в трей");
                    Assert(close.IsChecked == false, "Previous disabled preference was not shown");
                    close.IsChecked = true;
                });
                c = Load();
                Assert(c.CloseToTray == true && c.MinimizeToTray == false,
                    "New preference did not persist independently from legacy minimize flag");
                Edit(w, false, delegate(Window d) {
                    Check(d, "При закрытии окна сворачивать в трей").IsChecked = false;
                });
                Assert(Load().CloseToTray == true,
                    "Cancelled tray preference change was written to disk");
            } finally { ForceExit(w); }
        });
        Case("ordinary launch is visible without tray argument", delegate { Seed(false); MainWindow w = Open(false, false); try { Assert(w.IsVisible && w.ShowInTaskbar && w.WindowState == WindowState.Normal, "Normal launch hidden"); } finally { w.Close(); } });
        foreach (bool nullIcon in new bool[] { false, true }) { bool n = nullIcon; Case("tray unavailable fallback null icon=" + n, delegate {
            Seed(false); FailTray = !n; NullIcon = n; MainWindow w = Open(true, false); try {
                Forms.NotifyIcon tray = (Forms.NotifyIcon)Get(w, "_trayIcon");
                Assert((w.IsVisible && w.ShowInTaskbar && w.WindowState != WindowState.Minimized) ||
                    (n && tray != null && tray.Visible && tray.Icon != null), "Unavailable tray stranded application");
            } finally { w.Close(); FailTray = NullIcon = false; }
        }); }
        Case("custom worker serializes playback and cancels only pending requested sounds", delegate {
            WaitCustomIdle();
            AppConfig c = new AppConfig { SoundsEnabled = true, PomodoroSoundEnabled = true, PomodoroSoundProfile = "melody", NotificationSoundVolume = 70 };
            int before = CustomPlays;
            try {
                CustomEntered.Reset(); CustomRelease.Reset();
                NotificationAudio.PlayPomodoro(c);
                Assert(CustomEntered.WaitOne(5000), "Custom worker did not start");
                NotificationAudio.PlayPomodoro(c);
                NotificationAudio.PreviewProfile(NotificationKind.Pomodoro, "soft", 70);
                CustomRelease.Set(); WaitCustomIdle();
                Assert(CustomPlays == before + 1, "Concurrent sound was replayed or overlapped");

                CustomEntered.Reset(); CustomRelease.Reset();
                NotificationAudio.PreviewProfile(NotificationKind.Pomodoro, "soft", 70);
                Assert(CustomEntered.WaitOne(5000), "Preview worker did not start");
                NotificationAudio.CancelPendingPreview(); CustomRelease.Set(); WaitCustomIdle();
                Assert(CustomPlays == before + 1, "Cancelled preview still played");

                CustomEntered.Reset(); CustomRelease.Reset();
                NotificationAudio.PlayPomodoro(c);
                Assert(CustomEntered.WaitOne(5000), "Notification worker did not start");
                NotificationAudio.CancelPendingPreview(); CustomRelease.Set(); WaitCustomIdle();
                Assert(CustomPlays == before + 2, "Cancelling preview suppressed real notification");

                CustomEntered.Reset(); CustomRelease.Reset();
                NotificationAudio.PlayPomodoro(c);
                Assert(CustomEntered.WaitOne(5000), "Mute probe worker did not start");
                NotificationAudio.CancelPendingCustomSound(); CustomRelease.Set(); WaitCustomIdle();
                Assert(CustomPlays == before + 2, "Muted pending sound played");
                NotificationAudio.PlayPomodoro(c); WaitCustomIdle();
                Assert(CustomPlays == before + 3, "Cancellation blocked future sound");
            } finally { CustomRelease.Set(); WaitCustomIdle(); }
        });
        Case("original custom WAV profiles, volume and silence", delegate {
            Assert(NotificationAudio.NormalizeProfile(null) == "system" &&
                NotificationAudio.NormalizeProfile("invalid") == "system" &&
                NotificationAudio.NormalizeVolume(null) == 70 && NotificationAudio.NormalizeVolume(101) == 70,
                "Legacy or invalid profile defaults");
            foreach (string profile in new[] { "soft", "melody", "timer", "reminder" })
            {
                byte[] wave = NotificationAudio.CreateProfileWave(profile, 100);
                byte[] quiet = NotificationAudio.CreateProfileWave(profile, 25);
                byte[] silent = NotificationAudio.CreateProfileWave(profile, 0);
                Assert(Encoding.ASCII.GetString(wave, 0, 4) == "RIFF" && Encoding.ASCII.GetString(wave, 8, 4) == "WAVE" &&
                    BitConverter.ToInt32(wave, 4) == wave.Length - 8 && BitConverter.ToInt32(wave, 40) == wave.Length - 44 &&
                    BitConverter.ToInt32(wave, 24) == 22050 && wave.Length < 22050 * 2 * 3 + 44 &&
                    wave.Length == quiet.Length && wave.Length == silent.Length, "Invalid bounded PCM wave");
                int max = 0, quietMax = 0;
                for (int i = 44; i < wave.Length; i += 2)
                {
                    max = Math.Max(max, Math.Abs((int)BitConverter.ToInt16(wave, i)));
                    quietMax = Math.Max(quietMax, Math.Abs((int)BitConverter.ToInt16(quiet, i)));
                    if (BitConverter.ToInt16(silent, i) != 0) throw new Exception("Zero volume produced audible samples");
                }
                Assert(max > 0 && max <= 12000 && quietMax > 0 && Math.Abs(quietMax * 4 - max) <= 4, "PCM volume not scaled");
            }
            AppConfig c = new AppConfig { SoundsEnabled = true, PomodoroSoundEnabled = true, RemindersSoundEnabled = true,
                CountdownSoundEnabled = true, PomodoroSoundProfile = "none", ReminderSoundProfile = "none",
                CountdownSoundProfile = "timer", NotificationSoundVolume = 0 };
            int p = PomodoroSounds, r = ReminderSounds;
            NotificationAudio.PlayPomodoro(c); NotificationAudio.PlayReminder(c); NotificationAudio.PlayCountdown(c);
            Assert(PomodoroSounds == p && ReminderSounds == r, "Silent/custom zero-volume profile played a system sound");
        });
        Case("old JSON audio defaults and roundtrip/ZIP", delegate {
            Seed(false); File.WriteAllText(ConfigStore.FilePath, "{\"version\":5,\"items\":[],\"groups\":[]}"); AppConfig c = Load(); Assert(c.SoundsEnabled == true && c.PomodoroSoundEnabled == true && c.RemindersSoundEnabled == false && !NotificationAudio.ShouldPlayReminder(c), "Legacy defaults changed");
            c.SoundsEnabled = false; c.PomodoroSoundEnabled = false; c.RemindersSoundEnabled = true;
            c.PomodoroSoundProfile = "melody"; c.ReminderSoundProfile = "reminder"; c.CountdownSoundProfile = "timer"; c.NotificationSoundVolume = 35;
            ConfigStore.Save(c); c = Load(); Assert(c.SoundsEnabled == false && c.PomodoroSoundEnabled == false && c.RemindersSoundEnabled == true, "Audio fields lost on load");
            Assert(c.PomodoroSoundProfile == "melody" && c.ReminderSoundProfile == "reminder" &&
                c.CountdownSoundProfile == "timer" && c.NotificationSoundVolume == 35, "Custom profiles lost on load");
            string zip = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "audio.zip"); BackupStore.ExportAll(zip, c, new ReminderDocument()); ConfigStore.Save(new AppConfig()); BackupStore.RestoreAll(zip); c = Load(); Assert(c.SoundsEnabled == false && c.PomodoroSoundEnabled == false && c.RemindersSoundEnabled == true, "ZIP lost audio fields");
            Assert(c.PomodoroSoundProfile == "melody" && c.ReminderSoundProfile == "reminder" &&
                c.CountdownSoundProfile == "timer" && c.NotificationSoundVolume == 35, "ZIP lost custom profiles");
        });
        Case("partial tray failure keeps taskbar access after minimizing", delegate {
            Seed(false); FailTrayAfterCreate = true; MainWindow w = Open(true, false); try {
                Assert(w.IsVisible && w.ShowInTaskbar, "Partial tray failure did not expose window");
                w.WindowState = WindowState.Minimized; Drain(); Assert(w.IsVisible && w.ShowInTaskbar, "Partial tray failure hid the only access point on minimize");
            } finally { FailTrayAfterCreate = false; w.Close(); }
        });
        foreach (bool master in new bool[] { false, true }) foreach (bool pomo in new bool[] { false, true }) foreach (bool reminder in new bool[] { false, true }) { bool m = master, p = pomo, r = reminder; Case("audio conditions master=" + m + " pomo=" + p + " reminders=" + r, delegate {
            AppConfig c = new AppConfig { SoundsEnabled = m, PomodoroSoundEnabled = p, RemindersSoundEnabled = r }; int pc = PomodoroSounds, rc = ReminderSounds;
            NotificationAudio.PlayPomodoro(c); NotificationAudio.PlayReminder(c); Assert(PomodoroSounds - pc == (m && p ? 1 : 0) && ReminderSounds - rc == (m && r ? 1 : 0), "Audio gating incorrect");
            Seed(false); MainWindow w = Open(false, false); try {
                Edit(w, true, delegate(Window d) { Check(d, "Включить звуки AppShelf").IsChecked = m; Check(d, "Звук окончания этапа Помодоро").IsChecked = p; Check(d, "Звук напоминаний").IsChecked = r; });
                c = Load(); Assert(c.SoundsEnabled == m && c.PomodoroSoundEnabled == p && c.RemindersSoundEnabled == r && Live(w).SoundsEnabled == m && Live(w).PomodoroSoundEnabled == p && Live(w).RemindersSoundEnabled == r, "Settings lost independent audio switches");
            } finally { w.Close(); }
        }); }
        Case("sound profile controls preview draft, save and cancel", delegate {
            Seed(false); MainWindow w = Open(false, false); try {
                Edit(w, false, delegate(Window d) {
                    ComboBox profile = Controls<ComboBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroSoundProfile"));
                    Slider volume = Controls<Slider>(d).Find(x => Object.Equals(x.Tag, "NotificationSoundVolume"));
                    Button preview = Controls<Button>(d).Find(x => Object.Equals(x.Tag, "PomodoroSoundProfilePreview"));
                    Assert(profile != null && volume != null && preview != null && profile.Items.Count == 6 &&
                        (string)((ComboBoxItem)profile.SelectedItem).Tag == "system" && volume.Value == 70,
                        "Missing profile controls or incorrect defaults");
                    int p = PomodoroSounds; Click(preview);
                    Assert(PomodoroSounds == p + 1, "System preview did not use normal audio path");
                    Call(w, "SetNotificationsMuted", true); Click(preview);
                    Assert(PomodoroSounds == p + 1, "Preview bypassed mute");
                    Call(w, "SetNotificationsMuted", false);
                    profile.SelectedIndex = 5; Drain(); Assert(!preview.IsEnabled, "Silent profile can preview");
                    profile.SelectedIndex = 2; volume.Value = 0; Drain(); Assert(!preview.IsEnabled, "Zero-volume custom preview enabled");
                    volume.Value = 35; Drain(); Assert(preview.IsEnabled, "Custom preview unavailable");
                    Assert(Live(w).PomodoroSoundProfile == null && Load().PomodoroSoundProfile == null, "Draft selection mutated settings");
                });
                Assert(Load().PomodoroSoundProfile == null && Load().NotificationSoundVolume == null, "Cancel saved profile draft");
                Edit(w, true, delegate(Window d) {
                    Controls<ComboBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroSoundProfile")).SelectedIndex = 2;
                    Controls<Slider>(d).Find(x => Object.Equals(x.Tag, "NotificationSoundVolume")).Value = 35;
                });
                Assert(Load().PomodoroSoundProfile == "melody" && Live(w).PomodoroSoundProfile == "melody" &&
                    Load().NotificationSoundVolume == 35, "Profile selection not saved");
                Edit(w, false, delegate(Window d) {
                    Assert((string)((ComboBoxItem)Controls<ComboBox>(d).Find(x => Object.Equals(x.Tag, "PomodoroSoundProfile")).SelectedItem).Tag == "melody" &&
                        Controls<Slider>(d).Find(x => Object.Equals(x.Tag, "NotificationSoundVolume")).Value == 35, "Profile UI did not restore saved choices");
                });
            } finally { w.Close(); }
        });
        Case("sound-only failed save leaves all switches and Run unchanged", delegate {
            Seed(false); MainWindow w = Open(false, false); try {
                using (FileStream locked = new FileStream(ConfigStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    Edit(w, true, delegate(Window d) { Check(d, "Включить звуки AppShelf").IsChecked = false; Check(d, "Звук окончания этапа Помодоро").IsChecked = false; Check(d, "Звук напоминаний").IsChecked = true; });
                }
                Assert(Writes == 0 && Live(w).SoundsEnabled == true && Live(w).PomodoroSoundEnabled == true && Live(w).RemindersSoundEnabled == false && Load().SoundsEnabled == true && Load().RemindersSoundEnabled == false, "Failed audio save changed settings");
            } finally { w.Close(); }
        });
        Case("notification service preserves typed payload, missing transport and failure", delegate {
            string[] ids = { "reminder-1", "reminder-2" };
            NotificationRequest request = new NotificationRequest(NotificationKind.Reminder, 8000, "Title", "Message", ids);
            ids[0] = "changed";
            string[] copy = request.TargetIds; copy[1] = "changed";
            Assert(request.Kind == NotificationKind.Reminder && request.TimeoutMilliseconds == 8000 &&
                request.Title == "Title" && request.Message == "Message" && request.TargetIds[0] == "reminder-1" &&
                request.TargetIds[1] == "reminder-2" && request.CreatedUtc.Kind == DateTimeKind.Utc, "Typed request lost metadata");
            int delivered = 0;
            Assert(!NotificationService.TryDeliver(request, delegate { return false; },
                delegate(NotificationRequest n) { delivered++; }), "Unavailable transport reported delivery");
            Assert(delivered == 0, "Unavailable transport invoked");
            Assert(NotificationService.TryDeliver(request, delegate { return true; },
                delegate(NotificationRequest n) { Assert(Object.ReferenceEquals(request, n), "Request changed in transport"); delivered++; }),
                "Available transport failed");
            Assert(delivered == 1, "Unexpected delivery count");
            bool transportFailed = false;
            try { NotificationService.TryDeliver(request, delegate { return true; },
                delegate(NotificationRequest n) { throw new IOException("Injected transport failure"); }); }
            catch (IOException) { transportFailed = true; }
            Assert(transportFailed, "Transport exception was hidden");
        });
        Case("null audio config and nullable legacy values do not add reminder sound", delegate {
            Assert(!NotificationAudio.ShouldPlayPomodoro(null) && !NotificationAudio.ShouldPlayReminder(null), "Null config played audio");
            AppConfig c = new AppConfig { SoundsEnabled = null, PomodoroSoundEnabled = null, RemindersSoundEnabled = null };
            Assert(NotificationAudio.ShouldPlayPomodoro(c) && !NotificationAudio.ShouldPlayReminder(c), "Nullable defaults changed");
        });
        Case("native activation tickets preserve identity, expire, and reject duplicates", delegate {
            DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            NotificationRequest a = new NotificationRequest(NotificationKind.Countdown, 6000, "A", "Message", "timer-id");
            NotificationRequest b = new NotificationRequest(NotificationKind.Reminder, 8000, "B", "Message", "reminder-id");
            using (NotificationActivationTickets tickets = new NotificationActivationTickets(2, TimeSpan.FromMinutes(1), delegate { return now; }))
            {
                NotificationRequest result;
                string first = tickets.Issue(a), second = tickets.Issue(b);
                Assert(first != second && first.Length == 35 && !first.Contains("timer-id"), "Ticket leaked identity or collided");
                Assert(!tickets.TryConsume(null, out result) && result == null, "Null ticket accepted");
                Assert(!tickets.TryConsume("as:" + Guid.NewGuid().ToString("N"), out result), "Foreign ticket accepted");
                Assert(tickets.TryConsume(second, out result) && Object.ReferenceEquals(result, b), "B routed incorrectly");
                Assert(tickets.TryConsume(first, out result) && Object.ReferenceEquals(result, a), "A routed incorrectly");
                Assert(!tickets.TryConsume(second, out result) && result == null, "Duplicate B accepted");
                string discarded = tickets.Issue(a);
                tickets.Discard(discarded);
                Assert(!tickets.TryConsume(discarded, out result), "Failed delivery ticket survived");
                string expired = tickets.Issue(a);
                now = now.AddMinutes(1);
                Assert(!tickets.TryConsume(expired, out result), "Expired ticket accepted");
                string evicted = tickets.Issue(a), retained = tickets.Issue(b), newest = tickets.Issue(a);
                Assert(!tickets.TryConsume(evicted, out result), "Capacity exceeded");
                Assert(tickets.TryConsume(retained, out result) && Object.ReferenceEquals(result, b), "Retained ticket lost");
                Assert(tickets.TryConsume(newest, out result) && Object.ReferenceEquals(result, a), "Newest ticket lost");
                string stale = tickets.Issue(a);
                using (NotificationActivationTickets next = new NotificationActivationTickets())
                    Assert(!next.TryConsume(stale, out result), "Prior session ticket accepted");
                tickets.Dispose();
                Assert(!tickets.TryConsume(stale, out result), "Closed session accepted callback");
                bool rejected = false;
                try { tickets.Issue(a); } catch (ObjectDisposedException) { rejected = true; }
                Assert(rejected, "Closed session issued a ticket");
            }
            using (NotificationActivationTickets tickets = new NotificationActivationTickets())
            {
                string token = tickets.Issue(b);
                int consumed = 0;
                using (ManualResetEvent start = new ManualResetEvent(false))
                {
                    ThreadStart worker = delegate {
                        start.WaitOne();
                        NotificationRequest result;
                        if (tickets.TryConsume(token, out result) && Object.ReferenceEquals(result, b))
                            Interlocked.Increment(ref consumed);
                    };
                    Thread one = new Thread(worker), two = new Thread(worker);
                    one.IsBackground = two.IsBackground = true;
                    one.Start(); two.Start(); start.Set();
                    Assert(one.Join(5000) && two.Join(5000), "Concurrent callbacks stalled");
                    Assert(consumed == 1, "Concurrent callbacks consumed ticket more than once or lost it");
                }
            }
        });
        Case("native session distinguishes safe fallback, suppression, submission and failed delivery", delegate {
            NotificationRequest a = new NotificationRequest(NotificationKind.Countdown, 6000, "A", "Message");
            NotificationRequest b = new NotificationRequest(NotificationKind.PluginUpdate, 6000, "B", "Message");
            List<string> tokens = new List<string>();
            List<NotificationRequest> posted = new List<NotificationRequest>();
            NativeNotificationDelivery outcome = NativeNotificationDelivery.Submitted;
            bool failSend = false;
            using (NativeNotificationSession session = new NativeNotificationSession(new NotificationActivationTickets(),
                delegate(string token, NotificationRequest request) {
                    tokens.Add(token);
                    if (failSend) throw new IOException("Injected ambiguous submit failure");
                    return outcome;
                }, delegate(NotificationRequest request) { posted.Add(request); }))
            {
                Assert(session.TryDeliver(a) && session.TryDeliver(b), "Native submission not handled");
                Assert(session.TryActivate(tokens[1]) && session.TryActivate(tokens[0]), "Reverse activation lost");
                Assert(posted.Count == 2 && Object.ReferenceEquals(posted[0], b) &&
                    Object.ReferenceEquals(posted[1], a), "Incorrect request posted");
                Assert(!session.TryActivate(tokens[1]) && posted.Count == 2, "Duplicate posted");
                outcome = NativeNotificationDelivery.Unavailable;
                Assert(!session.TryDeliver(a) && !session.TryActivate(tokens[2]), "Unavailable did not permit fallback or retained ticket");
                outcome = NativeNotificationDelivery.Suppressed;
                Assert(session.TryDeliver(b) && !session.TryActivate(tokens[3]), "Suppression permitted fallback or retained ticket");
                failSend = true;
                bool threw = false;
                try { session.TryDeliver(a); } catch (IOException) { threw = true; }
                Assert(threw && !session.TryActivate(tokens[4]), "Ambiguous send hidden or retained ticket");
                failSend = false;
                outcome = (NativeNotificationDelivery)999;
                threw = false;
                try { session.TryDeliver(a); } catch (InvalidOperationException) { threw = true; }
                Assert(threw && !session.TryActivate(tokens[5]), "Unknown result accepted");
                outcome = NativeNotificationDelivery.Submitted;
                Assert(session.TryDeliver(b), "Session did not recover");
                session.Dispose();
                Assert(!session.TryActivate(tokens[6]) && posted.Count == 2, "Shutdown posted activation");
            }
        });
        Case("native toast XML preserves text, safe payload, sound policy and WinRT projection", delegate {
            string token = "as:" + Guid.NewGuid().ToString("N");
            NotificationRequest request = new NotificationRequest(NotificationKind.Countdown, 6000,
                "A<&\"' \u0000 \uD83D\uDE00", "B</text><audio silent=\"false\"/>", "private-target");
            string xml = WinRtNotificationSender.BuildXml(token, request);
            System.Xml.XmlDocument parsed = new System.Xml.XmlDocument();
            parsed.XmlResolver = null;
            parsed.LoadXml(xml);
            Assert(parsed.DocumentElement.GetAttribute("launch") == token &&
                parsed.SelectSingleNode("/toast/visual/binding/text[1]").InnerText == "A<&\"' \uFFFD \uD83D\uDE00" &&
                parsed.SelectSingleNode("/toast/visual/binding/text[2]").InnerText == request.Message &&
                parsed.SelectNodes("/toast/audio").Count == 1 &&
                parsed.SelectSingleNode("/toast/audio").Attributes["silent"].Value == "true" &&
                !xml.Contains("private-target"), "Unsafe text or wrong native sound policy");
            Type xmlType = WinRtNotificationSender.Resolve("Windows.Data.Xml.Dom.XmlDocument", "Windows.Data");
            Type toastType = WinRtNotificationSender.Resolve("Windows.UI.Notifications.ToastNotification", "Windows.UI");
            object toast = WinRtNotificationSender.CreateToast(xmlType, toastType, xml);
            object content = toastType.GetProperty("Content").GetValue(toast, null);
            parsed.LoadXml((string)xmlType.GetMethod("GetXml", Type.EmptyTypes).Invoke(content, null));
            Assert(parsed.DocumentElement.GetAttribute("launch") == token, "WinRT lost activation payload");
            string update = WinRtNotificationSender.BuildXml(token,
                new NotificationRequest(NotificationKind.CoreUpdate, 6000, "Update", new string('x', 5000)));
            parsed.LoadXml(update);
            Assert(parsed.SelectSingleNode("/toast/audio") == null &&
                parsed.SelectSingleNode("/toast/visual/binding/text[2]").InnerText.Length == 4096,
                "Update sound or text bound incorrect");
            bool rejected = false;
            try { WinRtNotificationSender.BuildXml("as:" + new string('"', 32), request); }
            catch (ArgumentException) { rejected = true; }
            Assert(rejected, "Malformed ticket accepted in toast");
        });
        Case("native WPF delivery keeps mute, safe fallback, exact dispatcher navigation and shutdown", delegate {
            Seed(false); MainWindow w = Open(false, false);
            NativeNotificationSession session = null;
            try {
                Live(w).ShowPomodoro = true; Live(w).ShowCountdownTimer = true;
                List<string> tokens = new List<string>();
                NativeNotificationDelivery outcome = NativeNotificationDelivery.Submitted;
                session = w.AttachNativeNotifications(delegate(string token, NotificationRequest request) {
                    tokens.Add(token); return outcome;
                });
                NotificationRequest a = new NotificationRequest(NotificationKind.Countdown, 6000, "A", "Message");
                NotificationRequest b = new NotificationRequest(NotificationKind.Pomodoro, 6000, "B", "Message");
                int balloons = Balloons;
                Assert((bool)Call(w, "DeliverNotification", a, false) &&
                    (bool)Call(w, "DeliverNotification", b, false) && tokens.Count == 2 &&
                    Balloons == balloons, "Native transport not selected");
                Call(w, "SetNotificationsMuted", true);
                Assert((bool)Call(w, "DeliverNotification", a, false) && tokens.Count == 2, "Mute reached native sender");
                w.Hide();
                Assert(session.TryActivate(tokens[1]), "Native click rejected while muted");
                Drain();
                Window pomodoro = (Window)Get(w, "_timersWindow");
                Assert(w.IsVisible && pomodoro != null && pomodoro.IsVisible &&
                    ((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_pomodoroTab"), "B did not route to Pomodoro");
                Assert(session.TryActivate(tokens[0]), "A click rejected");
                Drain();
                Window countdown = (Window)Get(w, "_timersWindow");
                Assert(Object.ReferenceEquals(countdown, pomodoro) && countdown.IsVisible &&
                    ((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_countdownTab") &&
                    !session.TryActivate(tokens[0]), "A route or duplicate handling failed");
                countdown.Close();
                Call(w, "SetNotificationsMuted", false);
                outcome = NativeNotificationDelivery.Unavailable;
                Assert((bool)Call(w, "DeliverNotification", a, false) && Balloons == balloons + 1 &&
                    !session.TryActivate(tokens[2]), "Unavailable sender lost fallback");
                outcome = NativeNotificationDelivery.Suppressed;
                Assert((bool)Call(w, "DeliverNotification", b, false) && Balloons == balloons + 1 &&
                    !session.TryActivate(tokens[3]), "Suppressed native toast leaked fallback");
                outcome = NativeNotificationDelivery.Submitted;
                Assert((bool)Call(w, "DeliverNotification", a, false), "Final submission failed");
                Assert(session.TryActivate(tokens[4]), "Queued click missing");
                w.Close(); Drain();
                Assert(!w.IsVisible && Get(w, "_timersWindow") == null &&
                    !session.TryActivate(tokens[4]), "Queued click reopened closed application");
            } finally { if (w.IsVisible) w.Close(); if (session != null) session.Dispose(); }
        });
        Case("production native COM callback and class factory enforce identity and lifetime", delegate {
            string identity = "AppShelf.Test." + Guid.NewGuid().ToString("N");
            NotificationRequest a = new NotificationRequest(NotificationKind.Countdown, 6000, "A", "Message");
            NotificationRequest b = new NotificationRequest(NotificationKind.Reminder, 6000, "B", "Message");
            List<NotificationRequest> posted = new List<NotificationRequest>();
            List<string> tokens = new List<string>();
            using (NativeNotificationSession session = new NativeNotificationSession(new NotificationActivationTickets(),
                delegate(string token, NotificationRequest request) {
                    tokens.Add(token); return NativeNotificationDelivery.Submitted;
                }, delegate(NotificationRequest request) { posted.Add(request); }))
            {
                Assert(session.TryDeliver(a) && session.TryDeliver(b), "Failed to prepare native tickets");
                NativeToastActivationCallback callback = new NativeToastActivationCallback(identity, session.TryActivate);
                NativeToastClassFactory factory = new NativeToastClassFactory(callback);
                Guid iid = typeof(INativeToastActivationCallback).GUID;
                Guid invalid = Guid.NewGuid();
                IntPtr pointer;
                Assert(factory.CreateInstance(new IntPtr(1), ref iid, out pointer) == unchecked((int)0x80040110) &&
                    pointer == IntPtr.Zero, "COM aggregation accepted");
                Assert(factory.CreateInstance(IntPtr.Zero, ref invalid, out pointer) == unchecked((int)0x80004002) &&
                    pointer == IntPtr.Zero, "Unsupported COM interface accepted");
                Marshal.ThrowExceptionForHR(factory.CreateInstance(IntPtr.Zero, ref iid, out pointer));
                try {
                    Assert(pointer != IntPtr.Zero, "No callback pointer");
                    INativeToastActivationCallback received = (INativeToastActivationCallback)Marshal.GetObjectForIUnknown(pointer);
                    Assert(received.Activate("foreign", tokens[1], IntPtr.Zero, 0) == unchecked((int)0x80070057) &&
                        received.Activate(identity, tokens[1], new IntPtr(1), 1) == unchecked((int)0x80070057) &&
                        received.Activate(identity, null, IntPtr.Zero, 0) == unchecked((int)0x80070057), "Invalid callback accepted");
                    Assert(received.Activate(identity, "as:" + Guid.NewGuid().ToString("N"), IntPtr.Zero, 0) == 1, "Unknown ticket accepted");
                    Assert(received.Activate(identity, tokens[1], IntPtr.Zero, 0) == 0 &&
                        received.Activate(identity, tokens[0], IntPtr.Zero, 0) == 0 &&
                        received.Activate(identity, tokens[1], IntPtr.Zero, 0) == 1, "Incorrect COM activation result");
                    Assert(posted.Count == 2 && Object.ReferenceEquals(posted[0], b) &&
                        Object.ReferenceEquals(posted[1], a), "COM callback routed incorrectly");
                    Assert(session.TryDeliver(a), "Final delivery failed");
                    using (NativeToastClassRegistration registration = new NativeToastClassRegistration(Guid.NewGuid(), callback))
                    {
                        Assert(registration.Registered, "Running COM class did not register");
                        registration.Dispose();
                        Assert(!registration.Registered, "Running COM class did not revoke");
                        registration.Dispose();
                    }
                    Assert(received.Activate(identity, tokens[2], IntPtr.Zero, 0) == 1 &&
                        posted.Count == 2, "Revoked callback delivered");
                } finally { Marshal.Release(pointer); GC.KeepAlive(factory); }
            }
        });
        Case("native trial startup arguments and local server command are restricted", delegate {
            string path = Path.Combine(ConfigStore.DirectoryPath, "folder with spaces", "AppShelf.exe");
            Assert(NativeToastTrialHost.LocalServerCommand(path) == "\"" + Path.GetFullPath(path) + "\" --native-toast-inactive", "Unsafe server command");
            Assert(NativeToastTrialHost.IsTrial(new[] { path, "--native-toast-trial" }) &&
                NativeToastTrialHost.IsInactiveActivation(new[] { path, "--native-toast-inactive", "-Embedding" }) &&
                !NativeToastTrialHost.IsTrial(new[] { path, "--tray" }) &&
                !NativeToastTrialHost.IsTrial(new[] { path, "--native-toast-trial", "--apply-update" }) &&
                !NativeToastTrialHost.IsTrial(null), "Trial enabled by unrelated arguments");
            bool rejected = false;
            try { NativeToastTrialHost.LocalServerCommand("relative.exe"); } catch (ArgumentException) { rejected = true; }
            Assert(rejected, "Relative server path accepted");
            rejected = false;
            try { NativeToastTrialHost.LocalServerCommand(path + "\""); } catch (ArgumentException) { rejected = true; }
            Assert(rejected, "Unquoted server path accepted");
        });
        Case("durable notification identity preserves settings and rolls back owned changes", delegate {
            string path = @"Software\AppShelf.Tests\NativeIdentity-" + Guid.NewGuid().ToString("N");
            string first = Path.Combine(ConfigStore.DirectoryPath, "Old location", "AppShelf.exe");
            string moved = Path.Combine(ConfigStore.DirectoryPath, "New location", "AppShelf.exe");
            try
            {
                using (Microsoft.Win32.RegistryKey root = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path))
                {
                    int initialized = 0;
                    bool rejected = false;
                    try { NativeToastIdentity.Ensure(root, first, delegate { throw new IOException("Injected startup failure"); }); }
                    catch (IOException) { rejected = true; }
                    using (Microsoft.Win32.RegistryKey key = root.OpenSubKey(NativeToastIdentity.AppKey))
                        Assert(rejected && key == null, "Failed install left app registration");
                    using (Microsoft.Win32.RegistryKey key = root.OpenSubKey(NativeToastIdentity.ClassKey))
                        Assert(key == null, "Failed install left COM registration");
                    NativeToastIdentity.Ensure(root, first, delegate { initialized++; });
                    using (Microsoft.Win32.RegistryKey key = root.OpenSubKey(NativeToastIdentity.AppKey, true))
                    {
                        Assert((string)key.GetValue(NativeToastIdentity.OwnerName) == NativeToastIdentity.OwnerValue &&
                            (string)key.GetValue("CustomActivator") == NativeToastIdentity.ClassId.ToString("B"), "Incorrect durable identity");
                        key.SetValue("UnrelatedValue", "keep");
                    }
                    rejected = false;
                    try { NativeToastIdentity.Ensure(root, moved, delegate { throw new IOException("Injected moved EXE failure"); }); }
                    catch (IOException) { rejected = true; }
                    using (Microsoft.Win32.RegistryKey key = root.OpenSubKey(NativeToastIdentity.ClassKey + @"\LocalServer32"))
                        Assert(rejected && (string)key.GetValue("") == NativeToastTrialHost.LocalServerCommand(first), "Failed move did not roll back");
                    NativeToastIdentity.Ensure(root, moved, delegate { initialized++; });
                    NativeToastIdentity.Ensure(root, moved, delegate { initialized++; });
                    using (Microsoft.Win32.RegistryKey key = root.OpenSubKey(NativeToastIdentity.ClassKey + @"\LocalServer32"))
                        Assert((string)key.GetValue("") == NativeToastTrialHost.LocalServerCommand(moved), "Moved executable not registered");
                    using (Microsoft.Win32.RegistryKey key = root.OpenSubKey(NativeToastIdentity.AppKey))
                        Assert((string)key.GetValue("UnrelatedValue") == "keep", "Unrelated data overwritten");
                    Assert(initialized == 3, "Unexpected initialization count");
                    using (Microsoft.Win32.RegistryKey key = root.OpenSubKey(NativeToastIdentity.ClassKey, true))
                        key.SetValue(NativeToastIdentity.OwnerName, "foreign");
                    rejected = false;
                    try { NativeToastIdentity.Ensure(root, first, delegate { initialized++; }); }
                    catch (InvalidOperationException) { rejected = true; }
                    using (Microsoft.Win32.RegistryKey key = root.OpenSubKey(NativeToastIdentity.ClassKey + @"\LocalServer32"))
                        Assert(rejected && initialized == 3 && (string)key.GetValue("") == NativeToastTrialHost.LocalServerCommand(moved), "Foreign registration changed");
                }
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(path, false); }
            Assert(NativeToastTrialHost.UseNative(new[] { first }) &&
                NativeToastTrialHost.UseNative(new[] { first, "--tray" }) &&
                !NativeToastTrialHost.UseNative(new[] { first, "--tray", "--legacy-notifications" }),
                "Default/escape hatch transport policy incorrect");
        });
        Case("notification navigation requires identified request", delegate {
            NotificationKind[] kinds = { NotificationKind.CoreUpdate, NotificationKind.PluginUpdate, NotificationKind.MixedUpdates,
                NotificationKind.NewPlugin, NotificationKind.Reminder, NotificationKind.Countdown, NotificationKind.Pomodoro, NotificationKind.Plugin };
            NotificationDestination[] targets = { NotificationDestination.CoreUpdates, NotificationDestination.PluginUpdates,
                NotificationDestination.UpdateCenter, NotificationDestination.Catalog, NotificationDestination.Reminders,
                NotificationDestination.Countdown, NotificationDestination.Pomodoro, NotificationDestination.Plugin };
            Assert(NotificationNavigation.Resolve(null) == NotificationDestination.Main, "Unknown callback guessed a destination");
            for (int i = 0; i < kinds.Length; i++)
                Assert(NotificationNavigation.Resolve(new NotificationRequest(kinds[i], 6000, "Probe", "Message", "id")) == targets[i], "Incorrect typed destination");
            Assert(NotificationNavigation.Resolve(new NotificationRequest((NotificationKind)999, 6000, "Probe", "Message")) ==
                NotificationDestination.Main, "Unknown kind guessed a destination");
        });
        Case("identified notification routes to timer and reminder windows without taking actions", delegate {
            Seed(false); MainWindow w = Open(false, false); try {
                Live(w).ShowPomodoro = true; Live(w).ShowCountdownTimer = true;
                w.Hide(); Drain();
                Call(w, "NavigateNotification", new NotificationRequest(NotificationKind.Countdown, 6000, "Timer", "Done")); Drain();
                Window countdown = (Window)Get(w, "_timersWindow");
                Assert(w.IsVisible && countdown != null && countdown.IsVisible &&
                    ((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_countdownTab"),
                    "Identified countdown did not open the correct window");
                countdown.WindowState = WindowState.Minimized;
                Call(w, "NavigateNotification", new NotificationRequest(NotificationKind.Countdown, 6000, "Timer", "Done")); Drain();
                Assert(Object.ReferenceEquals(countdown, Get(w, "_timersWindow")) && countdown.WindowState != WindowState.Minimized,
                    "Countdown click did not activate the existing window");
                Call(w, "NavigateNotification", new NotificationRequest(NotificationKind.Pomodoro, 6000, "Pomodoro", "Done")); Drain();
                Window pomodoro = (Window)Get(w, "_timersWindow");
                Assert(Object.ReferenceEquals(pomodoro, countdown) && pomodoro.IsVisible &&
                    ((TabControl)Get(w, "_timerTabs")).SelectedItem == Get(w, "_pomodoroTab") &&
                    !(bool)Get(w, "_pomodoroRunning"), "Pomodoro click started a timer or lost window");
                pomodoro.Close();
                Call(w, "NavigateNotification", new NotificationRequest(NotificationKind.Reminder, 8000, "Reminder", "Old", "missing")); Drain();
                Window reminders = (Window)Get(w, "_remindersWindow");
                Assert(reminders != null && reminders.IsVisible && Get(w, "_reminderAlertWindow") == null, "Stale reminder did not fall back to list");
                reminders.Close();
                Live(w).ShowCountdownTimer = false;
                Call(w, "NavigateNotification", new NotificationRequest(NotificationKind.Countdown, 6000, "Timer", "Old")); Drain();
                Assert(Get(w, "_timersWindow") == null, "Disabled timer reopened");
            } finally { w.Close(); }
        });
        Case("unidentified balloon click restores shell without opening or acting on a guessed target", delegate {
            Seed(false); MainWindow w = Open(false, false); try {
                Forms.NotifyIcon tray = (Forms.NotifyIcon)Get(w, "_trayIcon");
                Call(w, "DeliverNotification", new NotificationRequest(NotificationKind.Countdown, 6000, "Timer", "Done"), false);
                Call(w, "DeliverNotification", new NotificationRequest(NotificationKind.Plugin, 6000, "Plugin", "Message", "p"), false);
                w.Hide(); Drain();
                Call(w, "OnNotificationBalloonClicked", new object(), EventArgs.Empty); Drain();
                Assert(!w.IsVisible, "Foreign callback reopened application");
                Call(w, "SetNotificationsMuted", true);
                Call(w, "OnNotificationBalloonClicked", tray, EventArgs.Empty); Drain();
                Assert(w.IsVisible && w.ShowInTaskbar && (bool)Get(w, "_notificationsMuted"), "Real tray handler failed to restore shell");
                Assert(Get(w, "_timersWindow") == null &&
                    Get(w, "_remindersWindow") == null && Get(w, "_automaticUpdateWindow") == null &&
                    !(bool)Get(w, "_automaticPluginManagerOpen"), "Legacy click guessed a target");
                w.WindowState = WindowState.Minimized; Drain();
                Call(w, "OnNotificationBalloonClicked", tray, EventArgs.Empty); Drain();
                Assert(w.WindowState != WindowState.Minimized, "Click did not restore minimized shell");
            } finally { w.Close(); }
        });
        Case("footer mute command mirrors tray state and survives panel rebuild", delegate {
            Seed(false); MainWindow w = Open(false, false); try {
                Button button = (Button)Get(w, "_footerMuteButton");
                Forms.NotifyIcon tray = (Forms.NotifyIcon)Get(w, "_trayIcon");
                Forms.ToolStripMenuItem mute = (Forms.ToolStripMenuItem)tray.ContextMenuStrip.Items["AppShelfTrayMute"];
                Assert(button != null && button.IsVisible && button.IsEnabled && mute != null, "Mute command inaccessible");
                string off = Convert.ToString(button.ToolTip);
                string bell = ((System.Windows.Shapes.Path)button.Content).Data.ToString();
                Click(button);
                Assert(mute.Checked && (bool)Get(w, "_notificationsMuted") && Convert.ToString(button.ToolTip) != off &&
                    ((System.Windows.Shapes.Path)button.Content).Data.ToString() != bell, "Footer click did not update both controls");
                Call(w, "ApplyBottomPanelMode"); Drain();
                Assert(Object.ReferenceEquals(button, Get(w, "_footerMuteButton")) && button.IsVisible && mute.Checked, "Panel refresh lost mute command");
                mute.PerformClick(); Drain();
                Assert(!(bool)Get(w, "_notificationsMuted") && !mute.Checked && Convert.ToString(button.ToolTip) == off &&
                    ((System.Windows.Shapes.Path)button.Content).Data.ToString() == bell, "Tray did not refresh footer");
                Assert(System.Windows.Automation.AutomationProperties.GetName(button) == off, "Accessible state missing");
            } finally { w.Close(); }
        });
        Case("persistent mute and taskbar overlay across restart without suppressed backlog replay", delegate {
            Seed(false);
            Assert(!Load().NotificationsMuted.HasValue && !File.ReadAllText(ConfigStore.FilePath).Contains("notificationsMuted"),
                "Legacy profile unexpectedly specifies a notification mute state");
            MainWindow first = Open(false, false);
            try
            {
                Assert(!(bool)Get(first, "_notificationsMuted") && (first.TaskbarItemInfo == null || first.TaskbarItemInfo.Overlay == null),
                    "Old profile should default to enabled notifications and a plain icon");
                ImageSource originalIcon = first.Icon;
                Click((Button)Get(first, "_footerMuteButton"));
                Assert(Load().NotificationsMuted == true && (first.TaskbarItemInfo == null || first.TaskbarItemInfo.Overlay == null)
                    && Object.ReferenceEquals(originalIcon, first.Icon),
                    "Footer click did not persist mute or incorrectly marked an empty reminder plan");
            }
            finally { ForceExit(first); Drain(); }

            // Seed one overdue synthetic reminder before startup. The loaded
            // mute state must be established before the first recovery/tick.
            ReminderDocument doc = new ReminderDocument();
            doc.Reminders.Add(new ReminderItem { Id = "persisted-muted-probe", Title = "Muted startup",
                DueLocal = ReminderStore.ToValue(DateTime.Now.AddSeconds(-5)), Repeat = "once", Active = true });
            ReminderStore.Save(doc);
            int p = PomodoroSounds, r = ReminderSounds, b = Balloons;
            MainWindow second = Open(true, false);
            try
            {
                Forms.NotifyIcon tray = (Forms.NotifyIcon)Get(second, "_trayIcon");
                Forms.ToolStripMenuItem mute = (Forms.ToolStripMenuItem)tray.ContextMenuStrip.Items["AppShelfTrayMute"];
                Assert((bool)Get(second, "_notificationsMuted") && mute.Checked &&
                    second.TaskbarItemInfo != null && second.TaskbarItemInfo.Overlay != null,
                    "Restart did not restore all mute surfaces");
                Assert(!second.IsVisible && !second.ShowInTaskbar, "Mute overlay forced hidden startup to show");
                Call(second, "ProcessReminderTick"); Drain();
                ReminderDocument current = (ReminderDocument)Get(second, "_reminderDocument");
                ReminderItem fired = current.Reminders.Find(delegate(ReminderItem row) { return row.Id == "persisted-muted-probe"; });
                Assert(fired != null && !fired.Active && fired.PendingAlert && !ReminderStore.IsTaskClosed(fired),
                    "Muted startup changed or discarded the due reminder");
                Assert(Get(second, "_reminderAlertWindow") == null && p == PomodoroSounds && r == ReminderSounds && b == Balloons,
                    "Muted startup leaked delivery");
                Call(second, "ShowMainDisplayWindow"); Drain();
                Assert(second.ShowInTaskbar && second.TaskbarItemInfo.Overlay != null, "Restored taskbar button lost overdue overlay");
                var badge = second.TaskbarItemInfo.Overlay;
                ImageSource originalIcon = second.Icon;
                Assert(badge.IsFrozen && badge.Width == 16 && badge.Height == 16,
                    "Taskbar overlay must be a frozen 16 DIP badge");
                Call(second, "EnterShelfFullscreen"); Drain();
                Assert(Object.ReferenceEquals(badge, second.TaskbarItemInfo.Overlay), "Fullscreen lost taskbar overlay");
                Call(second, "ExitShelfFullscreen"); Drain();
                Call(second, "ShowMiniShelf"); Drain();
                Assert(Object.ReferenceEquals(badge, second.TaskbarItemInfo.Overlay), "Floating display lost overdue indicator");
                Call(second, "SelectMainDisplay"); Drain();
                Assert(Object.ReferenceEquals(badge, second.TaskbarItemInfo.Overlay) && Object.ReferenceEquals(originalIcon, second.Icon),
                    "Restore main display lost overlay or original icon changed");
                Call(second, "HideMainDisplay"); Drain();
                mute.PerformClick(); Drain();
                Assert(!second.IsVisible && !(bool)Get(second, "_notificationsMuted") && !mute.Checked &&
                    Object.ReferenceEquals(badge, second.TaskbarItemInfo.Overlay) && Load().NotificationsMuted.HasValue && Load().NotificationsMuted == false,
                    "Unmute was not persisted, changed the overdue overlay, or forced the main window open");
                Call(second, "RecoverUnacknowledgedReminders"); Drain();
                Assert(Get(second, "_reminderAlertWindow") == null && p == PomodoroSounds && r == ReminderSounds && b == Balloons,
                    "Unmute replayed suppressed startup notifications");
            }
            finally { ForceExit(second); Drain(); }
            // Clear only the synthetic fixture before reopening the unmuted
            // profile; ordinary unacknowledged reminders retain existing recovery.
            ReminderStore.Save(new ReminderDocument());
            MainWindow third = Open(false, false);
            try
            {
                Assert(Load().NotificationsMuted == false && !(bool)Get(third, "_notificationsMuted") &&
                    (third.TaskbarItemInfo == null || third.TaskbarItemInfo.Overlay == null),
                    "Explicitly enabled notification state did not survive restart");
                Forms.NotifyIcon tray = (Forms.NotifyIcon)Get(third, "_trayIcon");
                Assert(!((Forms.ToolStripMenuItem)tray.ContextMenuStrip.Items["AppShelfTrayMute"]).Checked,
                    "Unmuted restart tray state is incorrect");
                Assert((bool)Call(third, "DeliverNotification", new NotificationRequest(NotificationKind.Plugin, 6000, "Probe", "Enabled"), false)
                    && Balloons == b + 1, "Unmuted restart did not enable notification delivery");
            }
            finally { ForceExit(third); Drain(); }
        });
        Case("session mute suppresses every balloon, sound and pending reminder without completing it", delegate {
            Seed(false); MainWindow w = Open(true, false); try {
                AppConfig c = Live(w); c.SoundsEnabled = true; c.PomodoroSoundEnabled = true; c.RemindersSoundEnabled = true; c.CountdownSoundEnabled = true;
                Forms.NotifyIcon tray = (Forms.NotifyIcon)Get(w, "_trayIcon");
                Forms.ToolStripMenuItem mute = (Forms.ToolStripMenuItem)tray.ContextMenuStrip.Items["AppShelfTrayMute"];
                Assert(mute != null && !mute.Checked, "Mute tray command missing or unexpectedly enabled");
                int p = PomodoroSounds, r = ReminderSounds, b = Balloons;
                mute.PerformClick(); Assert(mute.Checked && (bool)Get(w, "_notificationsMuted"), "Tray did not enable mute");
                foreach (NotificationKind kind in Enum.GetValues(typeof(NotificationKind)))
                    Assert((bool)Call(w, "DeliverNotification", new NotificationRequest(kind, 6000, "Probe", "Message"), false), "Mute leaked fallback");
                Call(w, "PlayNotificationSound", NotificationKind.Countdown);
                Set(w, "_pomodoroRunning", true); Set(w, "_pomodoroDeadlineUtc", DateTime.UtcNow.AddSeconds(-1)); Call(w, "TickPomodoro");
                Assert(!(bool)Get(w, "_pomodoroRunning"), "Mute prevented timer state change");
                ReminderDocument doc = (ReminderDocument)Get(w, "_reminderDocument");
                doc.Reminders.Add(new ReminderItem { Id = "muted-reminder", Title = "Muted reminder", DueLocal = ReminderStore.ToValue(DateTime.Now.AddSeconds(-10)), Repeat = "once", Active = true });
                ReminderStore.Save(doc); Call(w, "CheckDueReminders"); Drain();
                Assert(Get(w, "_reminderAlertWindow") == null && p == PomodoroSounds && r == ReminderSounds && b == Balloons, "Mute leaked audio or popup");
                ReminderItem item = doc.Reminders.Find(delegate(ReminderItem row) { return row.Id == "muted-reminder"; });
                Assert(item != null && !item.Active && item.PendingAlert && !ReminderStore.IsTaskClosed(item), "Mute lost or completed reminder");
                mute.PerformClick(); Assert(!mute.Checked && !(bool)Get(w, "_notificationsMuted"), "Tray did not disable mute");
                Call(w, "RecoverUnacknowledgedReminders"); Drain();
                Assert(Get(w, "_reminderAlertWindow") == null && b == Balloons && r == ReminderSounds, "Unmute replayed suppressed reminder");
                Assert(c.SoundsEnabled == true && c.PomodoroSoundEnabled == true && c.RemindersSoundEnabled == true && c.CountdownSoundEnabled == true, "Mute changed individual settings");
                Call(w, "PlayNotificationSound", NotificationKind.Countdown);
                Assert(PomodoroSounds == p + 1, "Unmute did not restore sound");
                Assert((bool)Call(w, "DeliverNotification", new NotificationRequest(NotificationKind.Plugin, 6000, "New", "Message"), false) && Balloons == b + 1, "Unmute did not restore delivery");
            } finally { w.Close(); }
        });
        Case("silent Pomodoro/reminder keep visual notifications while hidden", delegate {
            Seed(false); MainWindow w = Open(true, false); try { Live(w).SoundsEnabled = false; int p = PomodoroSounds, r = ReminderSounds, b = Balloons;
                Set(w, "_pomodoroRunning", true); Set(w, "_pomodoroDeadlineUtc", DateTime.UtcNow.AddSeconds(-1)); Call(w, "TickPomodoro"); Assert(PomodoroSounds == p && Balloons == b + 1 && ((TextBlock)Get(w, "_status")).Text.Contains("Следующий этап"), "Silent Pomodoro lost notification");
                ReminderDocument doc = (ReminderDocument)Get(w, "_reminderDocument"); doc.Reminders.Add(new ReminderItem { Id = "test", Title = "Silent reminder", DueLocal = ReminderStore.ToValue(DateTime.Now.AddSeconds(-10)), Repeat = "once", Active = true }); ReminderStore.Save(doc);
                Call(w, "CheckDueReminders"); Drain(); Window alert = (Window)Get(w, "_reminderAlertWindow"); Assert(ReminderSounds == r && alert != null && alert.IsVisible && !doc.Reminders[0].Active, "Silent reminder lost visual/delivery"); alert.Close();
            } finally { w.Close(); }
        });
        Case("enabled sounds are requested once by real notification handlers", delegate {
            Seed(false); MainWindow w = Open(true, false); try {
                Live(w).SoundsEnabled = true; Live(w).PomodoroSoundEnabled = true; Live(w).RemindersSoundEnabled = true;
                int p = PomodoroSounds, r = ReminderSounds;
                Set(w, "_pomodoroRunning", true); Set(w, "_pomodoroDeadlineUtc", DateTime.UtcNow.AddSeconds(-1)); Call(w, "TickPomodoro"); Call(w, "TickPomodoro"); Assert(PomodoroSounds == p + 1, "Pomodoro handler omitted/duplicated audio");
                ReminderDocument doc = (ReminderDocument)Get(w, "_reminderDocument"); doc.Reminders.Add(new ReminderItem { Id = "audible", Title = "Enabled audio probe", DueLocal = ReminderStore.ToValue(DateTime.Now.AddSeconds(-10)), Repeat = "once", Active = true }); ReminderStore.Save(doc);
                Call(w, "CheckDueReminders"); Call(w, "CheckDueReminders"); Drain(); Assert(ReminderSounds == r + 1 && ((Window)Get(w, "_reminderAlertWindow")).IsVisible, "Reminder handler omitted/duplicated audio or visual alert");
                ((Window)Get(w, "_reminderAlertWindow")).Close();
            } finally { w.Close(); }
        });
        Case("registry read failure does not apply config", delegate {
            Seed(false); MainWindow w = Open(false, false); try {
                string before = File.ReadAllText(ConfigStore.FilePath); int errors = Errors; FailRead = true; Call(w, "ShowSettings"); FailRead = false;
                Assert(Errors == errors + 1 && Writes == 0 && File.ReadAllText(ConfigStore.FilePath) == before, "Registry read failure changed settings");
            } finally { FailRead = false; w.Close(); }
        });
        foreach (double scale in new double[] { 1, 1.25, 1.5 }) { double s = scale; Case("settings controls, scrolling, cancel scale=" + s, delegate {
            Seed(false); MainWindow w = Open(false, false); try { Edit(w, false, delegate(Window d) {
                d.Width *= s; d.Height *= s; ((FrameworkElement)d.Content).LayoutTransform = new ScaleTransform(s, s); Drain();
                CheckBox startup = Check(d, "Запускать AppShelf при входе в Windows"), hidden = Check(d, "При автозапуске сразу скрывать в трей"); Assert(!hidden.IsEnabled, "Hidden option enabled without startup"); startup.IsChecked = true; Assert(hidden.IsEnabled, "Hidden option did not enable");
                CheckBox master = Check(d, "Включить звуки AppShelf"), pomo = Check(d, "Звук окончания этапа Помодоро"), reminder = Check(d, "Звук напоминаний"); Assert(!reminder.IsChecked.Value, "Reminder sound enabled by default"); master.IsChecked = false; Assert(!pomo.IsEnabled && !reminder.IsEnabled, "Master does not disable child options"); master.IsChecked = true; Assert(pomo.IsEnabled && reminder.IsEnabled, "Child options did not reenable");
                ScrollViewer scroll = Controls<ScrollViewer>(d)[0]; scroll.ScrollToBottom(); Drain(); Assert(scroll.ScrollableHeight > 0 && scroll.VerticalOffset > 0, "No settings scroll");
                Picture(d, "settings-" + s.ToString(System.Globalization.CultureInfo.InvariantCulture)); Button save = ButtonNamed(d, "Сохранить"), cancel = ButtonNamed(d, "Отмена"); FrameworkElement content = (FrameworkElement)d.Content;
                foreach (Button button in new Button[] { save, cancel }) { Rect rect = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize)); Assert(button.IsVisible && rect.Bottom <= content.RenderSize.Height + 0.5, "Settings buttons clipped"); }
            }); Assert(Writes == 0 && !WindowsStartup.Read().Enabled, "Cancel wrote registry"); } finally { w.Close(); }
        }); }
        Case("entry-point tray argument and duplicate process protection", delegate {
            string folder = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "Child-" + Guid.NewGuid().ToString("N"));
            using (Process owner = Child(folder, "--tray", true)) try {
                WaitStarted(owner, Path.Combine(folder, "started.txt")); Assert(File.ReadAllText(Path.Combine(folder, "started.txt")) == "True", "Tray argument not parsed");
                using (Process second = Child(folder, "--tray", false)) { Assert(second.WaitForExit(5000) && !File.Exists(Path.Combine(folder, "notice.txt")), "Duplicate tray launch showed dialog/hung"); }
                using (Process second = Child(folder, "", false)) { Assert(second.WaitForExit(10000) && File.Exists(Path.Combine(folder, "notice.txt")), "Duplicate normal launch was not reported"); }
            } finally { using (EventWaitHandle stop = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\AppShelf.Package8." + new DirectoryInfo(folder).Name)) stop.Set(); Assert(owner.WaitForExit(5000), "Test owner did not exit"); }
            folder = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "Child-" + Guid.NewGuid().ToString("N")); using (Process normal = Child(folder, "", false)) { Assert(normal.WaitForExit(5000), "Normal child hung"); Assert(File.ReadAllText(Path.Combine(folder, "started.txt")) == "False", "Ordinary argument parsed as tray"); }
        });
        Case("stale native activation process exits without touching profile or showing duplicate notice", delegate {
            string folder = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "Inactive-" + Guid.NewGuid().ToString("N"));
            using (Process child = Child(folder, "--native-toast-inactive -Embedding", false))
            {
                Assert(child.WaitForExit(5000) && child.ExitCode == 0, "Inactive COM launch did not exit cleanly");
                Assert(Directory.GetFileSystemEntries(folder).Length == 0, "Inactive launch touched isolated profile");
            }
            string active = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "Child-" + Guid.NewGuid().ToString("N"));
            using (Process owner = Child(active, "--tray", true)) try {
                WaitStarted(owner, Path.Combine(active, "started.txt"));
                using (Process child = Child(active, "--native-toast-inactive -Embedding", false))
                {
                    Assert(child.WaitForExit(5000) && child.ExitCode == 0, "Inactive COM launch hung with another owner");
                    Assert(!File.Exists(Path.Combine(active, "notice.txt")), "Inactive COM launch showed duplicate-instance notice");
                    Assert(!owner.HasExited, "Inactive COM launch stopped the owner");
                }
            } finally {
                using (EventWaitHandle stop = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\AppShelf.Package8." + new DirectoryInfo(active).Name)) stop.Set();
                Assert(owner.WaitForExit(5000), "Test owner did not exit");
            }
        });
        Case("production WPF render-failure handler logs once and shuts down without dialog flood", delegate {
            string folder = Path.Combine(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "Render-" + Guid.NewGuid().ToString("N"));
            using (Process child = Child(folder, "--render-failure", false))
            {
                Assert(child.WaitForExit(10000), "Render-failure probe did not exit");
                string notice = Path.Combine(folder, "notice.txt");
                Assert(File.Exists(Path.Combine(folder, "wpf-pass.txt")), "Production WPF handler regression: " +
                    (File.Exists(notice) ? File.ReadAllText(notice) : "no child notice"));
            }
        });
        Console.WriteLine("Startup/sound scenarios passed=" + passed + "; failed=" + failed); app.Shutdown(); if (failed != 0) throw new Exception("Startup/sound failures: " + failed);
    }
}
'@
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateExecutable = $true
    $options.GenerateInMemory = $true
    $options.MainClass = 'AppShelf.Program'
    $options.OutputAssembly = Join-Path $data 'Startup Sound Tests.exe'
    $options.TreatWarningsAsErrors = $true
    $framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','System.Xml.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')) { [void]$options.ReferencedAssemblies.Add((Join-Path $framework $ref)) }
    $result = $provider.CompileAssemblyFromSource($options, [string[]]$sources)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    $result.CompiledAssembly.GetType('StartupSoundTests').GetField('TestExecutable').SetValue($null, $options.OutputAssembly)
    $result.CompiledAssembly.GetType('StartupSoundTests').GetMethod('Run').Invoke($null, @())
    "PASS isolated startup/sound tests; renders: $temp"
} finally {
    $provider.Dispose()
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($testKey, $false)
    $env:APPSHELF_TEST_DATA = $previous
    # This unique directory was created above; keep only the non-personal UI renders outside it.
    if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse -Force }
}
