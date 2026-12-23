$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    Write-Output 'SKIP: reminder editor upgrade requires GitHub-hosted Windows.'
    return
}
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use Windows PowerShell 5.1 STA.'
}
$root = Split-Path $PSScriptRoot -Parent
$candidate = Join-Path $root 'AppShelf.exe'
if ((Get-Item -LiteralPath $candidate).VersionInfo.ProductVersion -ne '2.38.0-beta.1') {
    Write-Output 'SKIP: exact stable-to-beta editor transition applies to 2.38.0-beta.1.'
    return
}
$tmp = Join-Path $env:RUNNER_TEMP ('ReminderEditorUpgrade-' + [Guid]::NewGuid().ToString('N'))
$stableDir = Join-Path $tmp 'stable'
$nextDir = Join-Path $tmp 'beta'
$profile = Join-Path $tmp 'profile'
$capture = Join-Path $tmp 'stable-state.json'
foreach ($dir in @($stableDir, $nextDir, $profile)) { [void][IO.Directory]::CreateDirectory($dir) }
$fw = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
function Get-PinnedSha([string]$path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($path)
        try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
        finally { $stream.Dispose() }
    } finally { $sha.Dispose() }
}
function Invoke-Probe([string]$dir, [string]$phase) {
    $product = Join-Path $dir 'AppShelf.exe'
    $probe = Join-Path $dir 'ReminderEditorUpgradeProbe.exe'
    & (Join-Path $fw 'csc.exe') /nologo /target:exe /warnaserror+ /codepage:65001 "/out:$probe" "/r:$product" /r:System.Runtime.Serialization.dll /r:System.Xml.dll /r:System.Xaml.dll "/r:${fw}WPF\WindowsBase.dll" "/r:${fw}WPF\PresentationCore.dll" "/r:${fw}WPF\PresentationFramework.dll" "$PSScriptRoot\ReminderEditorUpgradeProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Upgrade fixture probe failed to compile.' }
    & $probe $phase $profile $capture
    if ($LASTEXITCODE -ne 0) { throw "Reminder editor upgrade failed: $phase" }
}
function Confirm-Startup([string]$exe) {
    # Actual executable with an isolated --data-dir; no user profile, no live credentials.
    $process = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe -Parent) -ArgumentList ('--data-dir "' + $profile + '"') -PassThru
    try {
        $limit = [DateTime]::UtcNow.AddSeconds(28)
        do {
            Start-Sleep -Milliseconds 250
            $process.Refresh()
            if ($process.HasExited) { throw 'AppShelf exited before showing the isolated window.' }
        } until (($process.MainWindowHandle -ne [IntPtr]::Zero -and $process.MainWindowTitle -like 'AppShelf*') -or [DateTime]::UtcNow -ge $limit)
        if ($process.MainWindowHandle -eq [IntPtr]::Zero -or $process.MainWindowTitle -notlike 'AppShelf*' -or
            -not $process.CloseMainWindow() -or -not $process.WaitForExit(15000) -or $process.ExitCode -ne 0) {
            throw 'Exact AppShelf executable did not open and close normally.'
        }
        Write-Output "PASS actual startup $((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion)"
    } finally {
        if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
        $process.Dispose()
    }
}
try {
    $old = Join-Path $stableDir 'AppShelf.exe'
    Invoke-WebRequest -UseBasicParsing -TimeoutSec 40 -Uri 'https://github.com/mishakov1c/app_shelf/releases/download/2.37.0/AppShelf.exe' -OutFile $old
    if ((Get-Item -LiteralPath $old).VersionInfo.ProductVersion -ne '2.37.0' -or
        (Get-PinnedSha $old) -ine '80c513de68478d6ec1c2b0249bc264a0fe27897b606507b10a2e90e0b57c1703') {
        throw 'Exact stable 2.37.0 pin mismatch.'
    }
    Copy-Item -LiteralPath $candidate -Destination $nextDir
    $next = Join-Path $nextDir 'AppShelf.exe'
    if ((Get-PinnedSha $candidate) -ne (Get-PinnedSha $next)) {
        throw 'Upgrade candidate copy digest mismatch.'
    }
    Invoke-Probe $stableDir 'seed'
    Confirm-Startup $old
    Invoke-Probe $stableDir 'capture'
    Confirm-Startup $next
    Invoke-Probe $nextDir 'verify'
} finally {
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
}
