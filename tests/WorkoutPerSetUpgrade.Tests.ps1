# Pinned old/new desktop editors, sharing only one disposable profile.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { return }
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$csc = Join-Path $framework 'csc.exe'
$temp = Join-Path $env:RUNNER_TEMP ('AppShelf-PerSet-Upgrade-' + [Guid]::NewGuid().ToString('N'))
$old = Join-Path $temp 'old'
$new = Join-Path $temp 'new'
$profile = Join-Path $temp 'isolated-profile'
function Pinned-Sha([string]$path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $data = [IO.File]::OpenRead($path)
        try { return [BitConverter]::ToString($sha.ComputeHash($data)).Replace('-', '') }
        finally { $data.Dispose() }
    } finally { $sha.Dispose() }
}
function Compile-And-Run([string]$folder, [string]$phase) {
    $binary = Join-Path $folder 'AppShelf.exe'
    $probe = Join-Path $folder 'WorkoutUi.exe'
    $refs = @('/r:System.dll','/r:System.Core.dll','/r:System.Xaml.dll','/r:System.IO.Compression.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',"/r:$framework\WPF\WindowsBase.dll","/r:$framework\WPF\PresentationFramework.dll","/r:$framework\WPF\PresentationCore.dll")
    & $csc @refs /nologo /target:exe /platform:anycpu /warnaserror+ /codepage:65001 "/out:$probe" "/r:$binary" "$PSScriptRoot\WorkoutJournalProbe.cs" "$PSScriptRoot\WorkoutIdentityRemovalUpgradeProbe.cs" "$PSScriptRoot\WorkoutPerSetUpgradeProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw "Could not compile $phase against actual AppShelf." }
    & $probe $phase $profile
    if ($LASTEXITCODE -ne 0) { throw "Actual AppShelf per-set upgrade failed: $phase." }
}
try {
    [void][IO.Directory]::CreateDirectory($old)
    [void][IO.Directory]::CreateDirectory($new)
    $oldExe = Join-Path $old 'AppShelf.exe'
    $url = 'https://github.com/mishakov1c/app_shelf/releases/download/2.36.0-beta.10/AppShelf.exe'
    try { Invoke-WebRequest -UseBasicParsing -TimeoutSec 25 -Uri $url -OutFile $oldExe }
    catch [Net.WebException] { Invoke-WebRequest -UseBasicParsing -TimeoutSec 25 -Uri $url -OutFile $oldExe }
    $info = Get-Item -LiteralPath $oldExe
    if ($info.Length -ne 2140672 -or $info.VersionInfo.ProductVersion -ne '2.36.0-beta.10' -or
        (Pinned-Sha $oldExe) -ine 'e457ee8285a8754e31493bf50f5c30d7d2b5e01de1d5b2bbe4de43ae0608def9') {
        throw 'Published beta.10 executable did not match the pinned release.'
    }
    Copy-Item -LiteralPath (Join-Path $root 'AppShelf.exe') -Destination $new
    Compile-And-Run $old '--weights10-seed'
    Compile-And-Run $new '--weights10-verify'
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
