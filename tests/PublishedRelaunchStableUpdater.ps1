param([Parameter(Mandatory=$true)][string]$Binary,
      [Parameter(Mandatory=$true)][string]$ExpectedInstalled,
      [Parameter(Mandatory=$true)][string]$ExpectedBinaryHash,
      [Parameter(Mandatory=$true)][string]$Profile,
      [Parameter(Mandatory=$true)][string]$ExpectedStableHash,
      [Parameter(Mandatory=$true)][string]$ExpectedStableVersion,
      [Parameter(Mandatory=$true)][string]$ExpectedBetaHash,
      [Parameter(Mandatory=$true)][string]$ExpectedBetaVersion)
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
$preserved = Join-Path $Profile 'existing-synthetic-user-data.bin'
[IO.File]::WriteAllBytes($preserved, [byte[]](0..255))
$before = Hash $preserved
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
$found=$null
for ($attempt=1; $attempt -le 6; $attempt++) {
    $stable=Call 'CheckManually' @($false)
    $preview=Call 'CheckManually' @($true)
    foreach ($result in @($stable,$preview)) {
        if ((Field $result 'RetryUtc') -or (Field $result 'Error') -or (Field $result 'FromCache') -or
            $null -eq (Field $result 'Releases')) { throw "Fresh built-in updater check failed: error=$(Field $result 'Error')" }
    }
    $stableReleases=@((Field $stable 'Releases'))
    $betaReleases=@((Field $preview 'Releases'))
    $stableVersions=@($stableReleases | ForEach-Object { Field $_ 'VersionText' })
    $betaVersions=@($betaReleases | ForEach-Object { Field $_ 'VersionText' })
    Write-Output "Exact $ExpectedInstalled updater attempt $attempt stable=$($stableVersions -join ',') beta=$($betaVersions -join ',')"
    $stableFound=@($stableReleases | Where-Object {(Field $_ 'VersionText') -eq $ExpectedStableVersion})
    $found=@($betaReleases | Where-Object {(Field $_ 'VersionText') -eq $ExpectedBetaVersion})
    $unexpectedBeta=@($stableReleases | Where-Object { (Field $_ 'IsBeta') -and (Field $_ 'VersionText') -ne $ExpectedInstalled })
    if ($unexpectedBeta.Count -ne 0 -or $stableFound.Count -gt 1 -or $found.Count -gt 1) { throw 'Unapproved beta in stable channel or duplicate release.' }
    if ($stableFound.Count -eq 1 -and $found.Count -eq 1) {
        if ($stableVersions[0] -ne $ExpectedStableVersion -or $betaVersions[0] -ne $ExpectedBetaVersion -or (Field $stableFound[0] 'IsBeta') -or (Field $stableFound[0] 'Sha256').ToLowerInvariant() -ne $ExpectedStableHash) { throw 'Channels resolve incorrect release.' }
        break
    }
    if ($attempt -lt 6) { Start-Sleep -Seconds 30 }
}
if ($found.Count -ne 1 -or $stableFound.Count -ne 1) { throw 'Expected releases not found after bounded refresh.' }
$release=$found[0]
if ((Field $release 'IsBeta') -or (Field $release 'Sha256').ToLowerInvariant() -ne $ExpectedBetaHash) { throw 'Stable identity differs from release gate.' }
$prepared=Call 'Download' @($release,$null)
try {
    $dest=Join-Path $Profile 'downloaded-AppShelf.exe'
    Call 'SavePreparedUpdate' @($prepared,$dest)
    if ((Hash $dest) -ne $ExpectedBetaHash -or [Diagnostics.FileVersionInfo]::GetVersionInfo($dest).ProductVersion -ne $ExpectedBetaVersion -or [IO.FileInfo]::new($dest).Length -ne 2807808 -or [IO.FileInfo]::new($dest).Length -ne (Field $release 'Size')) { throw 'Actual updater download digest, version or length mismatch.' }
    Write-Output "PASS actual $ExpectedInstalled updater stable=$ExpectedStableVersion beta=$ExpectedBetaVersion, verified exact stable download."
} finally { Call 'Discard' @($prepared) }
if ((Hash $preserved) -ne $before) { throw 'Existing synthetic profile data changed during actual updater download' }
Write-Output 'PASS existing synthetic profile data preserved during updater discovery/download.'
