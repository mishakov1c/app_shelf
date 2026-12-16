# Exercise the pinned public beta EXE and the candidate using one disposable Windows profile.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    Write-Output 'SKIP: Mail profile transition requires a fresh GitHub-hosted Windows VM.'
    return
}
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use Windows PowerShell 5.1 in STA.'
}
function Assert($condition, [string]$message) { if (-not $condition) { throw $message } }
function Get-Sha256([string]$path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($path)
        try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
        finally { $stream.Dispose() }
    } finally { $sha.Dispose() }
}
$profileRoot = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)) 'AppShelf'
$localRoot = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'AppShelf'
$fixtureFolder = 'https://webdav.cloud.mail.ru/Family/Legacy%20Archive'
$fixtureUser = 'mail-transition@example.invalid'
$day = [DateTime]::Today.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
$source = @'
using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using AppShelf;

internal static class MailCloudUpgradeProbe
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const string Folder = "https://webdav.cloud.mail.ru/Family/Legacy%20Archive";
    private const string User = "mail-transition@example.invalid";
    private const string Password = "only-synthetic";
    private const string PastId = "5c79dccc-208c-4c7e-9017-5063e64b0311";
    private static readonly Assembly App = typeof(ConfigStore).Assembly;
    private static readonly Type Settings = TypeOf("ReminderSyncSettings");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Type TypeOf(string name) { return App.GetType("AppShelf." + name, true); }

    private static object Call(Type type, string name, object target, BindingFlags flags, params object[] args)
    {
        MethodInfo method = type.GetMethod(name, flags);
        if (method == null) throw new MissingMethodException(type.FullName, name);
        return method.Invoke(target, args);
    }

    private static void ReadPreferences()
    {
        string warning;
        bool save;
        AppConfig config = ConfigStore.Load(out warning, out save);
        Check(save && warning == null && config.CheckBetaUpdates && config.AutoCheckCoreUpdates == false &&
            config.WeatherCity == "Mail upgrade fixture", "Existing app/update preferences changed");
        object old = Call(Settings, "Load", null, Static);
        Check(old != null && (string)Settings.GetField("FolderUrl").GetValue(old) == Folder &&
            (string)Settings.GetField("Username").GetValue(old) == User &&
            (string)Settings.GetField("Provider").GetValue(old) == "webdav" &&
            (string)Settings.GetProperty("Password", Instance).GetValue(old, null) == Password,
            "Mail target or DPAPI app password changed");
        Type health = TypeOf("ReminderSyncHealth");
        Check((bool)health.GetField("Paused", Instance).GetValue(Call(health, "Read", null, Static)),
            "Manual sync preference changed");
        Type mail = TypeOf("ReminderMailFolder");
        string display = (string)Call(mail, "Display", null, Static, Folder);
        Check(display == "Family/Legacy Archive" && (string)Call(mail, "ToAddress", null, Static, display, Folder) == Folder,
            "Beta.2 path does not round-trip under short display");
    }

    [STAThread]
    internal static int Main(string[] args)
    {
        try
        {
            Check(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted", "Probe restricted to hosted CI.");
            Check(args.Length == 5 && ConfigStore.DirectoryPath == args[1] && ConfigStore.LocalDataDirectory == args[2],
                "Product assembly uses a different profile");
            DateTime day = DateTime.ParseExact(args[3], "yyyy-MM-dd", CultureInfo.InvariantCulture);
            string due = ReminderStore.ToValue(day.AddDays(-1).AddHours(8));
            string done = ReminderStore.ToValue(day.AddDays(-1).AddHours(9));
            string version = FileVersionInfo.GetVersionInfo(App.Location).ProductVersion;
            MethodInfo start = TypeOf("SqliteProfileReminderStore").GetMethod("ForStartup", Static, null,
                new[] { typeof(string) }, null);
            object store = start.Invoke(null, new object[] { ConfigStore.DirectoryPath });
            Call(typeof(ReminderStore), "SelectBackend", null, Static, store);
            Check((bool)typeof(ReminderStore).GetProperty("UsesProfileDatabase", Static).GetValue(null, null),
                "Native SQLite is not active");
            string warning;
            bool save;
            ReminderDocument doc = ReminderStore.Load(out warning, out save);
            Check(save && warning == null, "Reminder database could not be loaded safely");

            if (args[0] == "seed-baseline")
            {
                Check(version == args[4] && doc.Reminders.Count == 0, "Unexpected baseline executable or nonempty seed");
                ConfigStore.Save(new AppConfig {
                    CloseToTray = false, ShowNetwork = false, ShowWeather = false, AutomaticBackupsEnabled = false,
                    RdpKeepAwake = false, AutoCheckCoreUpdates = false, AutoCheckPluginUpdates = false,
                    AutoCheckUpdatesAtStartup = false, CheckBetaUpdates = true, WeatherCity = "Mail upgrade fixture"
                });
                object account = Activator.CreateInstance(Settings, true);
                Settings.GetField("Provider").SetValue(account, "webdav");
                Settings.GetField("Username").SetValue(account, User);
                Settings.GetField("FolderUrl").SetValue(account, Folder);
                Settings.GetField("ProtectedPassword").SetValue(account, Call(TypeOf("ReminderSyncSecret"), "Protect", null, Static, Password));
                Call(Settings, "Save", account, Instance);
                Call(TypeOf("ReminderSyncHealth"), "Pause", null, Static, true);
                doc.HistoryStartedLocal = ReminderStore.ToValue(day.AddDays(-3));
                doc.Reminders.Add(new ReminderItem {
                    Id = PastId, Title = "Previous completed reminder", Repeat = "once", Active = false, TaskCompleted = true,
                    DueLocal = due, OriginalDueLocal = due, CompletedLocal = done
                });
                doc.Reminders.Add(new ReminderItem {
                    Id = "177fe70c-5395-4546-8f33-a726a6575943", Title = "Future reminder",
                    DueLocal = ReminderStore.ToValue(day.AddDays(2).AddHours(8))
                });
                ReminderStore.Save(doc);
                if (Environment.GetEnvironmentVariable("APPSHELF_WAKE_PAIRED_FIXTURE") == "yes")
                {
                    const string pairing = "{\"kind\":\"ph-sync-webpush-pair-v1\",\"endpoint\":\"https://ntfy.sh/upSynthetic001?up=1\"," +
                        "\"p256dh\":\"BI5TO2-gv3tGJbswZnwB-2B--fi4qA_vWzAGKHAxh7Kjc-sdveAzGDZtBp-DpvWQAFPHNjPLBBshxV4ahsH0ALQ\"," +
                        "\"auth\":\"AAECAwQFBgcICQoLDA0ODw\",\"wakeKey\":\"000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f\"}";
                    Call(TypeOf("ReminderWakePairStore"), "Enable", null, Static,
                        "11ae8369-ce42-49fc-9bfa-3ea0365f36ba", pairing);
                }
            }
            else if (args[0] == "verify-candidate")
            {
                ReadPreferences();
                if (Environment.GetEnvironmentVariable("APPSHELF_WAKE_RETIREMENT") == "yes")
                {
                    Check(App.GetType("AppShelf.ReminderWakeTransport") == null &&
                        App.GetType("AppShelf.ReminderWakeSession") == null &&
                        App.GetType("AppShelf.MainWindow").GetMethod("ShowReminderWakePair", Instance) == null &&
                        !App.GetManifestResourceNames().Any(x => x.StartsWith("AppShelf.ReminderWake.", StringComparison.Ordinal)),
                        "Retired wake sender, enrollment or transport remains in the executable");
                    Check(App.GetType("AppShelf.MainWindow").GetMethod("RunConnectedReminderSync", Instance) != null &&
                        App.GetType("AppShelf.MainWindow").GetMethod("SyncRemindersNow", Instance) != null,
                        "Normal sync hooks were removed");
                }
                ReminderItem past = doc.Reminders.SingleOrDefault(x => x.Id == PastId);
                ReminderItem next = doc.Reminders.SingleOrDefault(x => x.Id == "177fe70c-5395-4546-8f33-a726a6575943");
                Check(doc.Reminders.Count == 2 && past != null && past.TaskCompleted == true &&
                    past.OriginalDueLocal == due && past.CompletedLocal == done && next != null && next.Active,
                    "Existing reminder history or schedule changed");
            }
            else throw new InvalidOperationException("Unknown probe phase");
            Console.WriteLine("PASS: " + args[0] + " used ProductVersion " + version);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
'@

$versioned = Join-Path (Split-Path $PSScriptRoot -Parent) 'AppShelf.exe'
Assert (Test-Path -LiteralPath $versioned -PathType Leaf) 'Current compiled AppShelf.exe is missing'
$version = (Get-Item -LiteralPath $versioned).VersionInfo.ProductVersion
if ($env:APPSHELF_WAKE_RETIREMENT -ne 'yes' -and $version -notin @('2.36.0-beta.2', '2.36.0-beta.3', '2.36.0-beta.4', '2.36.0-beta.5', '2.36.0-beta.6')) {
    Write-Output 'SKIP: pinned Mail cloud transition applies to beta.2 through beta.6.'
    return
}
$baseline = '2.36.0-beta.2'
$publishedLength = 1953792
$publishedSha = 'b6de7103d9a2db976259abb855e0a2e876d588fad6a78b04b6870f2b64b40975'
if ($version -eq '2.36.0-beta.4') {
    $baseline = '2.36.0-beta.3'
    $publishedLength = 1957376
    $publishedSha = '91f0ebff68e56d5ad814c982262872f2ee1109dd6fad31e1cdde45d669e404a2'
}
if ($version -eq '2.36.0-beta.5' -or ($version -eq '2.36.0-beta.4' -and $env:APPSHELF_WEBPUSH_RESPONSE)) {
    $baseline = '2.36.0-beta.4'
    $publishedLength = 2012672
    $publishedSha = '229c6a3b276f6ffdecf7a75734ec97a27a994cebafa72743b062ea04fcb0dc32'
}
if ($env:APPSHELF_WAKE_RETIREMENT -eq 'yes') {
    $baseline = '2.36.0-beta.8'
    $publishedLength = 7109632
    $publishedSha = 'b6cf82577a35fe7561131def91b7e73048330bddd16667a115be8f241337deb0'
} elseif ($version -eq '2.36.0-beta.6') {
    $baseline = '2.36.0-beta.5'
    $publishedLength = 7027200
    $publishedSha = '8be1f7a64fcac7c22f0a6cdf96150a9b5e2ccdc74104a1c226564eab5ec86b91'
}
Assert (-not (Test-Path -LiteralPath $profileRoot) -and -not (Test-Path -LiteralPath $localRoot)) 'Refusing to use a nonempty profile'
Assert (-not (Get-Process -Name AppShelf -ErrorAction SilentlyContinue)) 'Refusing to share a live AppShelf session'
$temp = Join-Path $env:RUNNER_TEMP ('AppShelf-Mail-Transition-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$baseExe = Join-Path $temp 'AppShelf.exe'
$candidateDirectory = Join-Path $temp 'candidate'
$candidateExe = Join-Path $candidateDirectory 'AppShelf.exe'
$sourcePath = Join-Path $temp 'MailCloudUpgradeProbe.cs'
[IO.File]::WriteAllText($sourcePath, $source)
$framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$csc = Join-Path $framework 'csc.exe'
function Build-Probe([string]$product, [string]$output) {
    & $csc /nologo /target:exe /platform:anycpu /warnaserror+ "/out:$output" "/r:$product" /r:System.dll /r:System.Core.dll "/r:$framework\WPF\WindowsBase.dll" "/r:$framework\WPF\PresentationCore.dll" "/r:$framework\WPF\PresentationFramework.dll" $sourcePath
    Assert ($LASTEXITCODE -eq 0) "Could not compile a probe against ProductVersion $((Get-Item -LiteralPath $product).VersionInfo.ProductVersion)"
}
function Run-Worker([string]$phase, [string]$exe) {
    & $exe $phase $profileRoot $localRoot $day $baseline
    Assert ($LASTEXITCODE -eq 0) "Worker failed: $phase"
}
function Run-Application([string]$exe) {
    $process = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe -Parent) -PassThru
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(28)
        do {
            Start-Sleep -Milliseconds 250
            $process.Refresh()
            Assert (-not $process.HasExited) 'Real application exited before showing the main window'
        } until (($process.MainWindowHandle -ne [IntPtr]::Zero -and $process.MainWindowTitle -like 'AppShelf*') -or [DateTime]::UtcNow -ge $deadline)
        Assert ($process.MainWindowHandle -ne [IntPtr]::Zero -and $process.MainWindowTitle -like 'AppShelf*') 'Main AppShelf window did not appear'
        Start-Sleep -Milliseconds 750
        Assert ($process.CloseMainWindow()) 'Could not close the real app normally'
        Assert ($process.WaitForExit(15000)) 'Real app did not exit normally'
        Assert ($process.ExitCode -eq 0) "Real app exited with $($process.ExitCode)"
        Write-Output "PASS: real AppShelf launched and closed ($((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion))"
    } finally {
        if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}
try {
    $assetUri = "https://github.com/mishakov1c/app_shelf/releases/download/$baseline/AppShelf.exe"
    try { Invoke-WebRequest -UseBasicParsing -TimeoutSec 22 -Uri $assetUri -OutFile $baseExe }
    catch [Net.WebException] {
        Start-Sleep -Seconds 2
        Invoke-WebRequest -UseBasicParsing -TimeoutSec 22 -Uri $assetUri -OutFile $baseExe
    }
    $asset = Get-Item -LiteralPath $baseExe
    Assert ($asset.Length -eq $publishedLength -and $asset.VersionInfo.ProductVersion -ceq $baseline -and
        (Get-Sha256 $baseExe) -ieq $publishedSha) "Pinned $baseline EXE integrity mismatch"
    Assert ((Get-Sha256 $versioned) -ine $publishedSha) 'Candidate must differ from the previous EXE'
    [void][IO.Directory]::CreateDirectory($candidateDirectory)
    Copy-Item -LiteralPath $versioned -Destination $candidateExe
    $oldProbe = Join-Path $temp 'MailCloudUpgradeProbe.exe'
    $newProbe = Join-Path $candidateDirectory 'MailCloudUpgradeProbe.exe'
    Build-Probe $baseExe $oldProbe
    Build-Probe $candidateExe $newProbe
    $scenarios = if ($env:APPSHELF_WAKE_RETIREMENT -eq 'yes') { @('no','yes') } else { @('no') }
    foreach ($paired in $scenarios) {
        $env:APPSHELF_WAKE_PAIRED_FIXTURE = $paired
        Run-Worker 'seed-baseline' $oldProbe
        Assert (Test-Path -LiteralPath (Join-Path $profileRoot 'reminders.sqlite')) 'Old product did not persist a SQLite profile'
        $mailFile = Join-Path $profileRoot 'reminders-sync.json'
        $pairFile = Join-Path $localRoot 'reminder-wake.dat'
        $stored = [IO.File]::ReadAllText($mailFile)
        $pairBefore = if ($paired -eq 'yes') { Get-Sha256 $pairFile }
        Run-Application $baseExe
        Run-Application $candidateExe
        Run-Worker 'verify-candidate' $newProbe
        Assert (([IO.File]::ReadAllText($mailFile)) -ceq $stored) "Update rewrote the $baseline cloud configuration"
        if ($paired -eq 'yes') {
            Assert ((Get-Sha256 $pairFile) -ceq $pairBefore) 'Retirement rewrote or deleted previous opaque pairing'
        } else {
            Assert (-not (Test-Path -LiteralPath $pairFile)) 'Upgrade created a new pairing'
        }
        Write-Output "PASS: pinned $baseline to $version preserves SQLite history, preferences and Mail (legacy pairing=$paired)."
        foreach ($owned in @($profileRoot, $localRoot)) {
            if (Test-Path -LiteralPath $owned) { Remove-Item -LiteralPath $owned -Recurse -Force }
        }
    }
} finally {
    foreach ($owned in @($profileRoot, $localRoot, $temp)) {
        if (Test-Path -LiteralPath $owned) { Remove-Item -LiteralPath $owned -Recurse -Force }
    }
}
