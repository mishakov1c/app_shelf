param([Parameter(Mandatory=$true)][string]$Binary,
      [Parameter(Mandatory=$true)][string]$ExpectedInstalled,
      [Parameter(Mandatory=$true)][string]$ExpectedBinaryHash,
      [Parameter(Mandatory=$true)][string]$Profile,
      [Parameter(Mandatory=$true)][string]$ExpectedStableHash,
      [Parameter(Mandatory=$true)][long]$ExpectedStableSize)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This verification is CI-only.'
}
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use Windows PowerShell 5.1 STA.'
}
function Hash([string]$path) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try {
        $s=[IO.File]::OpenRead($path)
        try { return [BitConverter]::ToString($sha.ComputeHash($s)).Replace('-', '').ToLowerInvariant() }
        finally { $s.Dispose() }
    } finally { $sha.Dispose() }
}
if ((Hash $Binary) -ne $ExpectedBinaryHash -or
    [Diagnostics.FileVersionInfo]::GetVersionInfo($Binary).ProductVersion -ne $ExpectedInstalled) {
    throw 'Published updater binary does not equal the pinned release.'
}
if ([IO.Directory]::Exists($Profile)) { throw 'Verification cache must be new.' }
[void][IO.Directory]::CreateDirectory($Profile)
$assembly=[Reflection.Assembly]::LoadFrom($Binary)
$flags=[Reflection.BindingFlags]'Public,NonPublic,Static'
$instanceFlags=[Reflection.BindingFlags]'Public,NonPublic,Instance'
$config=$assembly.GetType('AppShelf.ConfigStore',$true)
$update=$assembly.GetType('AppShelf.AppUpdate',$true)
$config.GetMethod('UseDataDirectory',$flags).Invoke($null,[object[]]@($Profile))
function Call([string]$name,[object[]]$argList) {
    $methods=@($update.GetMethods($flags) | Where-Object {$_.Name -eq $name -and $_.GetParameters().Length -eq $argList.Count})
    if ($methods.Count -ne 1) { throw "Unexpected method: $name ($($methods.Count))" }
    # PS 5.1 wraps objects returned by reflection and pipeline filters.
    # Strip those wrappers before the .NET binder sees internal API types.
    for ($i=0; $i -lt $argList.Count; $i++) {
        if ($null -ne $argList[$i]) { $argList[$i] = $argList[$i].PSObject.BaseObject }
    }
    return $methods[0].Invoke($null,$argList)
}
function Field($value,[string]$name) {
    return $value.GetType().GetField($name,$instanceFlags).GetValue($value)
}
if ((Call 'InstalledVersionText' @()) -ne $ExpectedInstalled) { throw 'Updater did not identify its published version.' }
$target='2.42.0'
$found=$null
for ($attempt=1; $attempt -le 6; $attempt++) {
    $stable=Call 'CheckManually' @($false)
    $preview=Call 'CheckManually' @($true)
    foreach ($result in @($stable,$preview)) {
        if ((Field $result 'RetryUtc') -or (Field $result 'Error') -or (Field $result 'FromCache') -or
            $null -eq (Field $result 'Releases')) {
            throw "Fresh built-in updater check failed: error=$(Field $result 'Error'); retry=$(Field $result 'RetryUtc')"
        }
    }
    $stableVersions=@((Field $stable 'Releases') | ForEach-Object { Field $_ 'VersionText' })
    $betaVersions=@((Field $preview 'Releases') | ForEach-Object { Field $_ 'VersionText' })
    Write-Output "Exact $ExpectedInstalled updater attempt $attempt stable=$($stableVersions -join ',') beta=$($betaVersions -join ',')"
    $found=@((Field $stable 'Releases') | Where-Object {(Field $_ 'VersionText') -eq $target})
    $previewFound=@((Field $preview 'Releases') | Where-Object {(Field $_ 'VersionText') -eq $target})
    if ($found.Count -eq 1 -and $previewFound.Count -eq 1) {
        if ($stableVersions[0] -ne $target -or $betaVersions[0] -ne $target -or
            @($stableVersions | Where-Object {$_ -ne $target -and $_ -ne $ExpectedInstalled}).Count -ne 0 -or
            @($betaVersions | Where-Object {$_ -ne $target -and $_ -ne $ExpectedInstalled}).Count -ne 0) {
            throw 'Stable did not supersede the preceding beta in both channels.'
        }
        break
    }
    if ($previewFound.Count -gt 1) { throw 'Duplicate stable offer in beta channel.' }
    if ($found.Count -gt 1) { throw 'Duplicate stable offer' }
    if ($attempt -lt 6) { Start-Sleep -Seconds 30 }
}
if ($found.Count -ne 1 -or $previewFound.Count -ne 1) { throw 'New stable absent from exact updater after bounded fresh manual checks.' }
$release=$found[0]
if ((Field $release 'IsBeta') -or (Field $release 'Sha256').ToLowerInvariant() -ne $ExpectedStableHash -or
    (Field $release 'DownloadUrl') -ne 'https://github.com/mishakov1c/app_shelf/releases/download/2.42.0/AppShelf.exe' -or
    (Field $release 'Size') -ne $ExpectedStableSize -or (Field $previewFound[0] 'IsBeta') -or
    (Field $previewFound[0] 'Sha256').ToLowerInvariant() -ne $ExpectedStableHash) {
    throw 'Published stable identity/digest differs from release gate.'
}
$prepared=Call 'Download' @($release,$null)
try {
    $dest=Join-Path $Profile 'downloaded-AppShelf.exe'
    Call 'SavePreparedUpdate' @($prepared,$dest)
    if ((Hash $dest) -ne $ExpectedStableHash -or
        [Diagnostics.FileVersionInfo]::GetVersionInfo($dest).ProductVersion -ne $target -or
        [IO.FileInfo]::new($dest).Length -ne (Field $release 'Size') -or
        [IO.FileInfo]::new($dest).Length -ne $ExpectedStableSize) {
        throw 'Actual updater download digest, version or length mismatch.'
    }
    Write-Output "PASS actual published $ExpectedInstalled built-in updater found and verified $target."
} finally {
    Call 'Discard' @($prepared)
}
