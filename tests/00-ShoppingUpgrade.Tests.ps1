$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    Write-Output 'SKIP: shopping upgrade uses a clean GitHub-hosted Windows VM.'
    return
}
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 STA.' }
$root = Split-Path $PSScriptRoot -Parent
$profile = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)) 'AppShelf'
$local = Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'AppShelf'
if ((Test-Path -LiteralPath $profile) -or (Test-Path -LiteralPath $local) -or (Get-Process -Name AppShelf -ErrorAction SilentlyContinue)) {
    throw 'Refusing to touch a nonempty or active AppShelf profile.'
}
$tmp = Join-Path $env:RUNNER_TEMP ('AppShelf-Shopping-Upgrade-' + [Guid]::NewGuid().ToString('N'))
$fw = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
function Get-PinnedSha([string]$path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($path)
        try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
        finally { $stream.Dispose() }
    } finally { $sha.Dispose() }
}
function Invoke-Probe([string]$work, [string]$phase) {
    $product = Join-Path $work 'AppShelf.exe'
    $probe = Join-Path $work 'ShoppingUpgradeProbe.exe'
    & (Join-Path $fw 'csc.exe') /nologo /target:exe /warnaserror+ /codepage:65001 "/out:$probe" "/r:$product" /r:System.Xaml.dll "/r:${fw}WPF\WindowsBase.dll" "/r:${fw}WPF\PresentationCore.dll" "/r:${fw}WPF\PresentationFramework.dll" "$PSScriptRoot\ShoppingUpgradeProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Shopping upgrade probe failed to compile.' }
    $worker = Start-Process -FilePath $probe -ArgumentList @($phase, ('"' + $profile + '"')) -NoNewWindow -PassThru
    try {
        if (-not $worker.WaitForExit(45000)) { throw "Shopping upgrade probe timed out: $phase" }
        if ($worker.ExitCode -ne 0) { throw "Shopping upgrade probe failed: $phase/$($worker.ExitCode)" }
    } finally {
        if (-not $worker.HasExited) { $worker.Kill(); $worker.WaitForExit() }
        $worker.Dispose()
    }
}
function Confirm-PublishedStartup([string]$exe) {
    $process = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe -Parent) -PassThru
    try {
        $limit = [DateTime]::UtcNow.AddSeconds(28)
        do {
            Start-Sleep -Milliseconds 250
            $process.Refresh()
            if ($process.HasExited) { throw 'The pinned beta.4 exited before showing its native window.' }
        } until (($process.MainWindowHandle -ne [IntPtr]::Zero -and $process.MainWindowTitle -like 'AppShelf*') -or [DateTime]::UtcNow -ge $limit)
        if ($process.MainWindowHandle -eq [IntPtr]::Zero -or $process.MainWindowTitle -notlike 'AppShelf*' -or
            -not $process.CloseMainWindow() -or -not $process.WaitForExit(15000) -or $process.ExitCode -ne 0) {
            throw 'The pinned beta.4 did not open and close normally.'
        }
        Write-Output 'PASS exact public beta.4 executable started and closed under the disposable profile.'
    } finally {
        if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}

try {
    $before = Join-Path $tmp 'published'
    $after = Join-Path $tmp 'candidate'
    [void][IO.Directory]::CreateDirectory($before)
    [void][IO.Directory]::CreateDirectory($after)
    $old = Join-Path $before 'AppShelf.exe'
    Invoke-WebRequest -UseBasicParsing -TimeoutSec 25 -Uri 'https://github.com/mishakov1c/app_shelf/releases/download/2.36.0-beta.4/AppShelf.exe' -OutFile $old
    if ((Get-Item -LiteralPath $old).Length -ne 2012672 -or
        (Get-Item -LiteralPath $old).VersionInfo.ProductVersion -ne '2.36.0-beta.4' -or
        (Get-PinnedSha $old) -ine '229c6a3b276f6ffdecf7a75734ec97a27a994cebafa72743b062ea04fcb0dc32') {
        throw 'Published 2.36.0-beta.4 EXE did not match the release pin.'
    }
    Copy-Item -LiteralPath (Join-Path $root 'AppShelf.exe') -Destination $after
    Invoke-Probe $before 'seed'
    Confirm-PublishedStartup $old
    Invoke-Probe $after 'verify'
} finally {
    foreach ($owned in @($profile, $local, $tmp)) {
        if (Test-Path -LiteralPath $owned) { Remove-Item -LiteralPath $owned -Recurse -Force }
    }
}
