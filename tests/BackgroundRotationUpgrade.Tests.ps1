# Pinned previous beta to this branch's actual EXE, in its own disposable profile.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    Write-Output 'SKIP: published executable upgrade requires a GitHub-hosted Windows runner.'
    return
}
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use Windows PowerShell 5.1 in STA.'
}
function Assert($condition, [string]$message) { if (-not $condition) { throw $message } }
function Get-Sha256([string]$path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($path)
        try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
        finally { $stream.Dispose() }
    } finally { $sha.Dispose() }
}
$temp = Join-Path $env:RUNNER_TEMP ('AppShelf-Background-Upgrade-' + [Guid]::NewGuid().ToString('N'))
# Match the tested hosted Windows .4 launch path. Never use an existing profile.
$profile = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)) 'AppShelf'
$local = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'AppShelf'
Assert (-not (Test-Path -LiteralPath $profile) -and -not (Test-Path -LiteralPath $local)) 'Refusing a nonempty runner profile.'
Assert (-not (Get-Process -Name AppShelf -ErrorAction SilentlyContinue)) 'A runner AppShelf instance already exists.'
$previous = Join-Path $temp 'previous'
$candidate = Join-Path $temp 'candidate'
$oldExe = Join-Path $previous 'AppShelf.exe'
$newExe = Join-Path $candidate 'AppShelf.exe'
$cs = Join-Path $temp 'BackgroundUpgradeProbe.cs'
[void][IO.Directory]::CreateDirectory($previous)
[void][IO.Directory]::CreateDirectory($candidate)
$baseline = '2.36.0-beta.4'
$pinnedLength = 2012672
$pinnedSha = '229c6a3b276f6ffdecf7a75734ec97a27a994cebafa72743b062ea04fcb0dc32'
if ((Get-Item -LiteralPath (Join-Path (Split-Path $PSScriptRoot -Parent) 'AppShelf.exe')).VersionInfo.ProductVersion -eq '2.36.0-beta.6') {
    $baseline = '2.36.0-beta.5'
    $pinnedLength = 7027200
    $pinnedSha = '8be1f7a64fcac7c22f0a6cdf96150a9b5e2ccdc74104a1c226564eab5ec86b91'
}
if ($env:APPSHELF_VERIFY_MAIN_ACRYLIC_UPGRADE -eq '1') {
    $baseline = '2.36.0-beta.6'
    $pinnedLength = 7080448
    $pinnedSha = '04e802457dc5c1496bdc514c8c4b0933a93b0e0e03c2cb8f9e7ad5ba53a9b1ca'
}
if ($env:APPSHELF_VERIFY_MAIN_ACRYLIC_UPGRADE -eq '2') {
    $baseline = '2.36.0-beta.7'
    $pinnedLength = 7110144
    $pinnedSha = '0f9386686df2165862375ba38f90994850b7e378840856634762b9b0c8b74c2c'
}
$source = @'
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AppShelf;

internal static class BackgroundUpgradeProbe
{
    [STAThread]
    internal static int Main(string[] args)
    {
        try
        {
            if (args.Length != 3) throw new ArgumentException("mode and profile");
            string profile = args[1];
            Assembly product = typeof(ConfigStore).Assembly;
            string version = FileVersionInfo.GetVersionInfo(product.Location).ProductVersion;
            BindingFlags stat = BindingFlags.Static | BindingFlags.NonPublic;
            BindingFlags inst = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(ConfigStore).GetMethod("UseDataDirectory", stat).Invoke(null, new object[] { profile });
            if (ConfigStore.DirectoryPath != profile) throw new Exception("Not an isolated profile.");
            if (args[0] == "seed")
            {
                if (version != args[2] || File.Exists(ConfigStore.FilePath))
                    throw new Exception("Unexpected baseline or nonempty profile.");
                Directory.CreateDirectory(profile);
                string file = Path.Combine(profile, "previous beta synthetic.png");
                RenderTargetBitmap bmp = new RenderTargetBitmap(680, 420, 96, 96, PixelFormats.Pbgra32);
                DrawingVisual art = new DrawingVisual();
                using (DrawingContext canvas = art.RenderOpen())
                    canvas.DrawRectangle(new LinearGradientBrush(Colors.Indigo, Colors.DarkCyan, 30),
                        null, new Rect(0, 0, 680, 420));
                bmp.Render(art);
                PngBitmapEncoder png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using (FileStream stream = File.Create(file)) png.Save(stream);
                var store = product.GetType("AppShelf.CustomBackgroundStore", true);
                string selected = (string)store.GetMethod("Import", stat).Invoke(null, new object[] { file });
                File.WriteAllText(Path.Combine(profile, "fixture-preset.txt"), selected);
                var config = new AppConfig {
                    InterfaceLanguage = "en-US", CloseToTray = false, ShowWeather = false, ShowNetwork = false,
                    AutoCheckCoreUpdates = false, AutoCheckPluginUpdates = false, AutoCheckUpdatesAtStartup = false,
                    AutomaticBackupsEnabled = false, RdpKeepAwake = false, GroupOpacity = 67, BottomPanelOpacity = 79,
                    MainBackgroundPreset = selected, SettingsLastSection = "appearance-background",
                    TileDisplayMode = "normal"
                };
                if (args[2] == "2.36.0-beta.7")
                {
                    typeof(AppConfig).GetField("MainGlass", inst).SetValue(config, true);
                    typeof(AppConfig).GetField("MainGlassAlpha", inst).SetValue(config, 87);
                    typeof(AppConfig).GetField("MainGlassRadius", inst).SetValue(config, 49);
                }
                ConfigStore.Save(config);
            }
            else if (args[0] == "verify")
            {
                string warning; bool safe;
                AppConfig data = ConfigStore.Load(out warning, out safe);
                string preset = File.ReadAllText(Path.Combine(profile, "fixture-preset.txt"));
                if (!safe || warning != null || data.MainBackgroundPreset != preset || data.GroupOpacity != 67 ||
                    data.BottomPanelOpacity != 79 || data.InterfaceLanguage != "en-US" || data.TileDisplayMode != "normal")
                    throw new Exception("Previous beta appearance or compatibility changed.");
                FieldInfo rotation = typeof(AppConfig).GetField("BackgroundRotation", inst);
                if (rotation == null || rotation.GetValue(data) != null || File.Exists(
                    Path.Combine(ConfigStore.LocalDataDirectory, "background-rotation-last.txt")))
                    throw new Exception("Upgrade opted into rotation.");
                if (args[2] == "2.36.0-beta.6")
                {
                    foreach (string name in new[] { "MainGlass", "MainGlassAlpha", "MainGlassRadius" })
                    {
                        FieldInfo field = typeof(AppConfig).GetField(name, inst);
                        if (field == null || field.GetValue(data) != null)
                            throw new Exception("The existing profile silently enabled or preset new Acrylic.");
                    }
                }
                if (args[2] == "2.36.0-beta.7" &&
                    (!Equals(typeof(AppConfig).GetField("MainGlass", inst).GetValue(data), true) ||
                     !Equals(typeof(AppConfig).GetField("MainGlassAlpha", inst).GetValue(data), 87) ||
                     !Equals(typeof(AppConfig).GetField("MainGlassRadius", inst).GetValue(data), 49)))
                    throw new Exception("The user-selected beta.7 wallpaper settings changed.");
                Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                MainWindow w = new MainWindow();
                try {
                    DockPanel host = (DockPanel)typeof(MainWindow).GetField("_mainBackgroundHost", inst).GetValue(w);
                    ImageBrush brush = host.Background as ImageBrush;
                    BitmapSource displayed = brush == null ? null : brush.ImageSource as BitmapSource;
                    if (displayed == null || !displayed.IsFrozen || displayed.PixelWidth != 680 || displayed.PixelHeight != 420)
                        throw new Exception("Candidate did not display the legacy custom wallpaper.");
                } finally { w.Close(); app.Shutdown(); }
            }
            else throw new ArgumentException("unknown probe mode");
            Console.WriteLine("PASS " + args[0] + " under actual product assembly " + version);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
'@
[IO.File]::WriteAllText($cs, $source)
$framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$csc = Join-Path $framework 'csc.exe'
function Build-Probe([string]$exe) {
    $output = Join-Path (Split-Path $exe -Parent) 'Probe.exe'
    & $csc /nologo /target:exe /warnaserror+ "/out:$output" "/r:$exe" /r:System.dll /r:System.Core.dll /r:System.Xaml.dll "/r:$framework\WPF\WindowsBase.dll" "/r:$framework\WPF\PresentationCore.dll" "/r:$framework\WPF\PresentationFramework.dll" $cs
    Assert ($LASTEXITCODE -eq 0) 'Could not compile the executable-bound probe.'
    $output
}
function Start-Isolated([string]$exe) {
    $stage = Split-Path (Split-Path $exe -Parent) -Leaf
    $proc = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe -Parent) -PassThru
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(22)
        do {
            Start-Sleep -Milliseconds 150
            $proc.Refresh()
            Assert (-not $proc.HasExited) 'AppShelf exited before showing the main window.'
        } until (($proc.MainWindowHandle -ne [IntPtr]::Zero -and $proc.MainWindowTitle -eq 'AppShelf — quick launcher') -or
            [DateTime]::UtcNow -ge $deadline)
        Assert ($proc.MainWindowHandle -ne [IntPtr]::Zero -and $proc.MainWindowTitle -eq 'AppShelf — quick launcher') 'AppShelf main window did not open.'
        [void]$proc.WaitForInputIdle(6000)
        Start-Sleep -Milliseconds 750
        Assert ($proc.CloseMainWindow()) "Could not close $stage normally."
        if (-not $proc.WaitForExit(15000)) {
            $proc.Refresh()
            $log = Join-Path $profile 'error.log'
            if (Test-Path -LiteralPath $log -PathType Leaf) { Get-Content -LiteralPath $log -Tail 16 | Write-Output }
            throw "The $stage EXE did not exit normally. MainWindowTitle: $($proc.MainWindowTitle)"
        }
        Assert ($proc.ExitCode -eq 0) "The $stage EXE failed."
        Write-Output "PASS launched and closed the $stage EXE normally."
    } finally {
        if (-not $proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
        $proc.Dispose()
    }
}
try {
    $url = "https://github.com/mishakov1c/app_shelf/releases/download/$baseline/AppShelf.exe"
    try { Invoke-WebRequest -UseBasicParsing -TimeoutSec 20 -Uri $url -OutFile $oldExe }
    catch [Net.WebException] { Invoke-WebRequest -UseBasicParsing -TimeoutSec 20 -Uri $url -OutFile $oldExe }
    $asset = Get-Item -LiteralPath $oldExe
    Assert ($asset.Length -eq $pinnedLength -and $asset.VersionInfo.ProductVersion -eq $baseline -and
        (Get-Sha256 $oldExe) -ieq $pinnedSha) "Pinned $baseline executable failed its digest or product version."
    Copy-Item -LiteralPath (Join-Path (Split-Path $PSScriptRoot -Parent) 'AppShelf.exe') -Destination $newExe
    Assert ((Get-Sha256 $newExe) -ine $pinnedSha) 'Upgrade requires a new build.'
    $seed = Build-Probe $oldExe
    $verify = Build-Probe $newExe
    & $seed 'seed' $profile $baseline
    Assert ($LASTEXITCODE -eq 0) 'Previous beta could not seed its own profile.'
    Start-Isolated $oldExe
    $image = Get-ChildItem -LiteralPath (Join-Path $profile 'Backgrounds') -Filter '*.png' | Select-Object -First 1
    Assert ($null -ne $image) 'Previous beta did not write the custom background.'
    $before = (Get-Sha256 $image.FullName)
    Start-Isolated $newExe
    & $verify 'verify' $profile $baseline
    Assert ($LASTEXITCODE -eq 0) 'Candidate could not reuse the previous appearance settings.'
    Assert ((Get-Sha256 $image.FullName) -ceq $before) 'Upgrade modified the old background file.'
    Write-Output "PASS: $baseline to candidate EXE retained the static wallpaper bytes, selected theme-independent preset and appearance settings and the previous opt-in state."
} finally {
    foreach ($owned in @($profile, $local, $temp)) {
        if (Test-Path -LiteralPath $owned) { Remove-Item -LiteralPath $owned -Recurse -Force }
    }
}
