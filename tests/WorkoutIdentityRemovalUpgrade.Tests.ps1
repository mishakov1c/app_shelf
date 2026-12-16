# Verify pinned public old AppShelf binaries and the combined branch using disposable profiles.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    Write-Output 'SKIP: published AppShelf diary upgrades run only on a GitHub-hosted Windows runner.'
    return
}
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use Windows PowerShell 5.1 -STA.'
}
$root = Split-Path $PSScriptRoot -Parent
$framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$csc = Join-Path $framework 'csc.exe'
function Get-PinnedDigest([string]$file) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $data = [IO.File]::OpenRead($file)
        try { return [BitConverter]::ToString($sha.ComputeHash($data)).Replace('-', '') }
        finally { $data.Dispose() }
    } finally { $sha.Dispose() }
}
function Invoke-ProductProbe([string]$folder, [string]$phase, [string]$profile, [string]$baseline) {
    $binary = Join-Path $folder 'AppShelf.exe'
    $probe = Join-Path $folder 'WorkoutUi.exe'
    $refs = @('/r:System.dll', '/r:System.Core.dll', '/r:System.Xml.dll', '/r:System.Runtime.Serialization.dll',
        '/r:System.Xaml.dll', '/r:System.IO.Compression.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
        "/r:$framework\WPF\WindowsBase.dll", "/r:$framework\WPF\PresentationFramework.dll", "/r:$framework\WPF\PresentationCore.dll")
    & $csc @refs /nologo /target:exe /platform:anycpu /warnaserror+ /codepage:65001 "/out:$probe" "/r:$binary" "$PSScriptRoot\WorkoutJournalProbe.cs" "$PSScriptRoot\WorkoutIdentityRemovalUpgradeProbe.cs" "$PSScriptRoot\WorkoutPerSetUpgradeProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw "Could not compile the $phase probe against actual AppShelf ($baseline)." }
    & $probe $phase $profile $baseline
    if ($LASTEXITCODE -ne 0) { throw "Actual AppShelf diary upgrade from $baseline failed: $phase." }
}

# Pin the newest released .9 first; keep a direct .8 -> candidate compatibility gate.
$pins = @(
    @{ Version = '2.36.0-beta.9'; Length = 2096640; Digest = '94b0235a710709f4c21e1017433e0ba22b35c7629ba86e4483cb8c01b7401654' },
    @{ Version = '2.36.0-beta.8'; Length = 7109632; Digest = 'b6cf82577a35fe7561131def91b7e73048330bddd16667a115be8f241337deb0' }
)
foreach ($pin in $pins) {
    $baseline = $pin.Version
    $temp = Join-Path $env:RUNNER_TEMP ('AppShelf-Diary-Upgrade-' + [Guid]::NewGuid().ToString('N'))
    $previous = Join-Path $temp 'previous'
    $candidate = Join-Path $temp 'candidate'
    $profile = Join-Path $temp 'profile'
    try {
        [void][IO.Directory]::CreateDirectory($previous)
        [void][IO.Directory]::CreateDirectory($candidate)
        $old = Join-Path $previous 'AppShelf.exe'
        $url = "https://github.com/mishakov1c/app_shelf/releases/download/$baseline/AppShelf.exe"
        try { Invoke-WebRequest -UseBasicParsing -TimeoutSec 23 -Uri $url -OutFile $old }
        catch [Net.WebException] { Invoke-WebRequest -UseBasicParsing -TimeoutSec 23 -Uri $url -OutFile $old }
        $info = Get-Item -LiteralPath $old
        if ($info.Length -ne $pin.Length -or $info.VersionInfo.ProductVersion -ne $baseline -or
            (Get-PinnedDigest $old) -ine $pin.Digest) {
            throw "Published $baseline executable did not match its pinned asset."
        }
        Copy-Item -LiteralPath (Join-Path $root 'AppShelf.exe') -Destination $candidate
        Invoke-ProductProbe -folder $previous -phase '--diary-upgrade-seed' -profile $profile -baseline $baseline
        Invoke-ProductProbe -folder $candidate -phase '--diary-upgrade-verify' -profile $profile -baseline $baseline
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
    }
}
