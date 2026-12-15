# Exercise the public beta.2 EXE and the candidate using one disposable Windows profile.
param([string]$Worker = '', [string]$Binary = '', [string]$ExpectedProfile = '', [string]$FixtureDay = '')
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    if ($Worker) { throw 'Worker only allowed in GitHub-hosted CI.' }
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
$day = if ($FixtureDay) { [DateTime]::ParseExact($FixtureDay, 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture) } else { [DateTime]::Today }
$fixtureDue = $day.AddDays(-1).AddHours(8).ToString("yyyy-MM-dd'T'HH:mm:ss")
$fixtureCompleted = $day.AddDays(-1).AddHours(9).ToString("yyyy-MM-dd'T'HH:mm:ss")
$fixtureId = '5c79dccc-208c-4c7e-9017-5063e64b0311'

if ($Worker) {
    Assert ($profileRoot -eq $ExpectedProfile) 'Worker profile mismatch'
    $hostAssembly = [Reflection.Assembly]::LoadFrom($Binary)
    $static = [Reflection.BindingFlags]'Static,Public,NonPublic'
    $instance = [Reflection.BindingFlags]'Instance,Public,NonPublic'
    function Host-Type([string]$name) { return $hostAssembly.GetType("AppShelf.$name", $true) }
    $config = Host-Type 'ConfigStore'
    $configType = Host-Type 'AppConfig'
    Assert ($config.GetProperty('DirectoryPath', $static).GetValue($null, $null) -eq $profileRoot -and
        $config.GetProperty('LocalDataDirectory', $static).GetValue($null, $null) -eq $localRoot) 'Product assembly uses a different profile'
    $settings = Host-Type 'ReminderSyncSettings'
    $backendType = Host-Type 'SqliteProfileReminderStore'
    $reminders = Host-Type 'ReminderStore'
    $create = $backendType.GetMethod('ForStartup', $static, $null, [type[]]@([string]), $null)
    $backend = $create.Invoke($null, [object[]]@($profileRoot))
    $null = $reminders.GetMethod('SelectBackend', $static).Invoke($null, [object[]]@($backend))
    Assert ($reminders.GetProperty('UsesProfileDatabase', $static).GetValue($null, $null)) 'Native SQLite is not active'
    $status = [object[]]@($null, $false)
    $doc = $reminders.GetMethod('Load').Invoke($null, $status)
    Assert ($status[1] -eq $true -and $null -eq $status[0]) 'Reminder database could not be loaded safely'

    if ($Worker -eq 'seed-beta2') {
        Assert ((Get-Item -LiteralPath $Binary).VersionInfo.ProductVersion -eq '2.36.0-beta.2') 'Unexpected old product version'
        Assert ($doc.Reminders.Count -eq 0) 'Upgrade seed is not empty'
        $c = [Activator]::CreateInstance($configType)
        $c.CloseToTray = $false; $c.ShowNetwork = $false; $c.ShowWeather = $false
        $c.AutomaticBackupsEnabled = $false; $c.RdpKeepAwake = $false
        $c.AutoCheckCoreUpdates = $false; $c.AutoCheckPluginUpdates = $false; $c.AutoCheckUpdatesAtStartup = $false
        $c.CheckBetaUpdates = $true; $c.WeatherCity = 'Mail upgrade fixture'
        $config.GetMethod('Save', [type[]]@($configType)).Invoke($null, [object[]]@($c))
        $account = [Activator]::CreateInstance($settings, $true)
        $settings.GetField('Provider').SetValue($account, 'webdav')
        $settings.GetField('Username').SetValue($account, $fixtureUser)
        $settings.GetField('FolderUrl').SetValue($account, $fixtureFolder)
        $protected = (Host-Type 'ReminderSyncSecret').GetMethod('Protect', $static).Invoke($null, [object[]]@('only-synthetic'))
        $settings.GetField('ProtectedPassword').SetValue($account, $protected)
        $settings.GetMethod('Save', $instance).Invoke($account, $null)
        (Host-Type 'ReminderSyncHealth').GetMethod('Pause', $static).Invoke($null, [object[]]@($true))
        $itemType = Host-Type 'ReminderItem'
        $past = [Activator]::CreateInstance($itemType)
        $past.Id = $fixtureId; $past.Title = 'Previous completed reminder'; $past.Repeat = 'once'
        $past.DueLocal = $fixtureDue; $past.Active = $false; $past.TaskCompleted = $true
        $past.OriginalDueLocal = $fixtureDue; $past.CompletedLocal = $fixtureCompleted
        $doc.Reminders.Add($past)
        $next = [Activator]::CreateInstance($itemType)
        $next.Id = '177fe70c-5395-4546-8f33-a726a6575943'; $next.Title = 'Future reminder'
        $next.DueLocal = $day.AddDays(2).AddHours(8).ToString("yyyy-MM-dd'T'HH:mm:ss")
        $doc.Reminders.Add($next)
        $reminders.GetMethod('Save').Invoke($null, [object[]]@($doc))
    } elseif ($Worker -eq 'verify-candidate') {
        $state = [object[]]@($null, $false)
        $c = $config.GetMethod('Load').Invoke($null, $state)
        Assert ($state[1] -eq $true -and $null -eq $state[0] -and $c.CheckBetaUpdates -and
            $c.WeatherCity -eq 'Mail upgrade fixture' -and -not $c.AutoCheckCoreUpdates) 'Existing app/update preferences changed'
        $old = $settings.GetMethod('Load', $static).Invoke($null, $null)
        Assert ($null -ne $old -and $old.Provider -eq 'webdav' -and $old.Username -eq $fixtureUser -and
            $old.FolderUrl -eq $fixtureFolder -and
            $settings.GetProperty('Password', $instance).GetValue($old, $null) -eq 'only-synthetic') 'Mail target or DPAPI app password changed'
        $healthType = Host-Type 'ReminderSyncHealth'
        $health = $healthType.GetMethod('Read', $static).Invoke($null, $null)
        Assert ($healthType.GetField('Paused', $instance).GetValue($health)) 'Manual sync preference changed'
        $past = @($doc.Reminders | Where-Object Id -eq $fixtureId)
        $next = @($doc.Reminders | Where-Object Title -eq 'Future reminder')
        Assert ($doc.Reminders.Count -eq 2 -and $past.Count -eq 1 -and $past[0].TaskCompleted -eq $true -and
            $past[0].OriginalDueLocal -eq $fixtureDue -and $past[0].CompletedLocal -eq $fixtureCompleted -and
            $next.Count -eq 1 -and $next[0].Active) 'Existing reminder history or schedule changed'
        $mail = Host-Type 'ReminderMailFolder'
        $display = $mail.GetMethod('Display', $static).Invoke($null, [object[]]@($old.FolderUrl))
        $same = $mail.GetMethod('ToAddress', $static).Invoke($null, [object[]]@($display, $old.FolderUrl))
        Assert ($display -eq 'Family/Legacy Archive' -and $same -ceq $fixtureFolder) 'Beta.2 path does not round-trip under short display'
    } else { throw "Unknown worker: $Worker" }
    Write-Output "PASS: $Worker used ProductVersion $((Get-Item -LiteralPath $Binary).VersionInfo.ProductVersion)"
    return
}

$versioned = Join-Path (Split-Path $PSScriptRoot -Parent) 'AppShelf.exe'
Assert (Test-Path -LiteralPath $versioned -PathType Leaf) 'Current compiled AppShelf.exe is missing'
$version = (Get-Item -LiteralPath $versioned).VersionInfo.ProductVersion
if ($version -notin @('2.36.0-beta.2', '2.36.0-beta.3')) {
    Write-Output 'SKIP: pinned Mail cloud transition applies to the beta.2 candidate and beta.3.'
    return
}
Assert (-not (Test-Path -LiteralPath $profileRoot) -and -not (Test-Path -LiteralPath $localRoot)) 'Refusing to use a nonempty profile'
Assert (-not (Get-Process -Name AppShelf -ErrorAction SilentlyContinue)) 'Refusing to share a live AppShelf session'
$temp = Join-Path $env:RUNNER_TEMP ('AppShelf-Mail-Transition-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$baseExe = Join-Path $temp 'AppShelf.exe'
$ps = Join-Path $PSHOME 'powershell.exe'
function Run-Worker([string]$phase, [string]$exe) {
    & $ps -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -Worker $phase -Binary $exe -ExpectedProfile $profileRoot -FixtureDay ($day.ToString("yyyy-MM-dd"))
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
    $assetUri = 'https://github.com/mishakov1c/app_shelf/releases/download/2.36.0-beta.2/AppShelf.exe'
    try { Invoke-WebRequest -UseBasicParsing -TimeoutSec 22 -Uri $assetUri -OutFile $baseExe }
    catch [Net.WebException] {
        Start-Sleep -Seconds 2
        Invoke-WebRequest -UseBasicParsing -TimeoutSec 22 -Uri $assetUri -OutFile $baseExe
    }
    $asset = Get-Item -LiteralPath $baseExe
    Assert ($asset.Length -eq 1953792 -and
        (Get-Sha256 $baseExe) -ieq 'b6de7103d9a2db976259abb855e0a2e876d588fad6a78b04b6870f2b64b40975') 'Published beta.2 EXE integrity mismatch'
    Run-Worker 'seed-beta2' $baseExe
    Assert (Test-Path -LiteralPath (Join-Path $profileRoot 'reminders.sqlite')) 'Old product did not persist a SQLite profile'
    $mailFile = Join-Path $profileRoot 'reminders-sync.json'
    $stored = [IO.File]::ReadAllText($mailFile)
    Run-Application $baseExe
    Run-Application $versioned
    Run-Worker 'verify-candidate' $versioned
    Assert (([IO.File]::ReadAllText($mailFile)) -ceq $stored) 'Update rewrote the beta.2 cloud configuration'
    Write-Output 'PASS: published beta.2 to candidate preserves actual SQLite history, preferences and the exact Mail cloud configuration.'
} finally {
    foreach ($owned in @($profileRoot, $localRoot, $temp)) {
        if (Test-Path -LiteralPath $owned) { Remove-Item -LiteralPath $owned -Recurse -Force }
    }
}
