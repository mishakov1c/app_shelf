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
$candidateVersion = (Get-Item -LiteralPath $candidate).VersionInfo.ProductVersion
if ($candidateVersion -notin @('2.38.0-beta.1','2.38.0','2.39.0-beta.1','2.39.0-beta.2','2.39.0','2.40.0-beta.1','2.40.0','2.40.1-beta.1','2.41.0-beta.1','2.41.0-beta.2','2.42.0-beta.1','2.42.0-beta.2','2.42.0-beta.3','2.42.0','2.43.0-beta.1','2.43.0-beta.2','2.43.0-beta.3','2.43.0','2.44.0-beta.1','2.44.0-beta.2','2.44.0-beta.3','2.44.0-beta.4','2.44.0','2.45.0-beta.1','2.45.0-beta.2','2.45.0-beta.3','2.45.0')) {
    Write-Output 'SKIP: no pinned reminder editor upgrade for this candidate.'
    return
}
$tmp = Join-Path $env:RUNNER_TEMP ('ReminderEditorUpgrade-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($tmp)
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
    & $probe $phase $profile $capture $baseline.Version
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
$baselines = @(
    @{Version='2.37.0'; Hash='80c513de68478d6ec1c2b0249bc264a0fe27897b606507b10a2e90e0b57c1703'}
)
if ($candidateVersion -eq '2.38.0') {
    $baselines += @{Version='2.38.0-beta.1'; Hash='9f8cf6dec4e45c66a04023682ae78215f083aa6815fe984dc3273321c19dfa2c'}
}
if ($candidateVersion -eq '2.39.0-beta.1') {
    $baselines = @(@{Version='2.38.0'; Hash='8ced6a3167c3436018b6c8530b6f49a547cece167e369e5e60e2ac9e5b8963e4'})
}
if ($candidateVersion -eq '2.39.0-beta.2') {
    $baselines = @(
        @{Version='2.38.0'; Hash='8ced6a3167c3436018b6c8530b6f49a547cece167e369e5e60e2ac9e5b8963e4'}
        @{Version='2.39.0-beta.1'; Hash='e3d5a796202de88d77f574311321967063972f435accb12ab947143484ed1a80'}
    )
}
if ($candidateVersion -eq '2.39.0') {
    $baselines = @(
        @{Version='2.38.0'; Hash='8ced6a3167c3436018b6c8530b6f49a547cece167e369e5e60e2ac9e5b8963e4'}
        @{Version='2.39.0-beta.2'; Hash='b647a650e8f7f8bd355e3868d08ba34ac28f2155587ab4d07f270d835a224ffd'}
    )
}
if ($candidateVersion -eq '2.40.0-beta.1') {
    $baselines = @(@{Version='2.39.0'; Hash='102eca59a4773a675359c18164babe0c422e0947f99e1c61383ed4ab5aa3ca22'})
}
if ($candidateVersion -eq '2.41.0-beta.1') {
    $baselines = @(
        @{Version='2.40.0'; Hash='61339593ae203426527742112cb6c454318b7592f588935e372e4d4595a98a1c'},
        @{Version='2.40.1-beta.1'; Hash='f9e8b671b4c3878f2c18188108b0908c77ed5e7bf3432824f30ff7f5a3f8089d'}
    )
}
if ($candidateVersion -eq '2.41.0-beta.2') {
    $baselines = @(
        @{Version='2.40.0'; Hash='61339593ae203426527742112cb6c454318b7592f588935e372e4d4595a98a1c'},
        @{Version='2.41.0-beta.1'; Hash='0be123d4afd95a0ab2590a2d1267622d0e14bfa1011c8469bfea0fb21727d05e'}
    )
}
if ($candidateVersion -eq '2.42.0-beta.1') {
    $baselines = @(
        @{Version='2.40.0'; Hash='61339593ae203426527742112cb6c454318b7592f588935e372e4d4595a98a1c'},
        @{Version='2.41.0-beta.2'; Hash='dd35ef5eb4cf71325a2ae76fc5f5f3dadf457b18649633da0be05dbe80dd64ea'}
    )
}
if ($candidateVersion -eq '2.42.0-beta.2') {
    $baselines = @(
        @{Version='2.40.0'; Hash='61339593ae203426527742112cb6c454318b7592f588935e372e4d4595a98a1c'},
        @{Version='2.41.0-beta.2'; Hash='dd35ef5eb4cf71325a2ae76fc5f5f3dadf457b18649633da0be05dbe80dd64ea'},
        @{Version='2.42.0-beta.1'; Hash='0953b42152802fc1a441bec97c33709a30dd3f71eb78e43e3f7d0bf3d2d53e08'}
    )
}
if ($candidateVersion -eq '2.42.0-beta.3') {
    $baselines = @(
        @{Version='2.40.0'; Hash='61339593ae203426527742112cb6c454318b7592f588935e372e4d4595a98a1c'},
        @{Version='2.41.0-beta.2'; Hash='dd35ef5eb4cf71325a2ae76fc5f5f3dadf457b18649633da0be05dbe80dd64ea'},
        @{Version='2.42.0-beta.1'; Hash='0953b42152802fc1a441bec97c33709a30dd3f71eb78e43e3f7d0bf3d2d53e08'},
        @{Version='2.42.0-beta.2'; Hash='0a16aff4e828685f114b0c998c555d9b07b6d72cef0588b60d45981ec1e1d407'}
    )
}
if ($candidateVersion -eq '2.42.0') {
    $baselines = @(
        @{Version='2.40.0'; Hash='61339593ae203426527742112cb6c454318b7592f588935e372e4d4595a98a1c'},
        @{Version='2.41.0-beta.2'; Hash='dd35ef5eb4cf71325a2ae76fc5f5f3dadf457b18649633da0be05dbe80dd64ea'},
        @{Version='2.42.0-beta.1'; Hash='0953b42152802fc1a441bec97c33709a30dd3f71eb78e43e3f7d0bf3d2d53e08'},
        @{Version='2.42.0-beta.2'; Hash='0a16aff4e828685f114b0c998c555d9b07b6d72cef0588b60d45981ec1e1d407'},
        @{Version='2.42.0-beta.3'; Hash='4faa50244098f256ee590e2e49295fbd1b6377eb78fe10a9426cfa97869e267a'}
    )
}
if ($candidateVersion -in @('2.43.0-beta.1','2.43.0-beta.2','2.43.0-beta.3','2.43.0')) {
    $baselines = @(@{Version='2.42.0'; Hash='282ce8c48c3458a53dbd694c12e639077c2198f630aa59180f67bd1b17824609'})
}
if ($candidateVersion -in @('2.43.0-beta.3','2.43.0')) {
    $baselines += @{Version='2.43.0-beta.2'; Hash='aa67cc849146cd995137ca6f502c8420cccdfc6db0915034655257e7479e938e'}
}
if ($candidateVersion -eq '2.43.0') {
    $baselines += @{Version='2.43.0-beta.3'; Hash='c5c9c9eee066d07288d4ca0a4bcfa05501423d5575f9010950db09404b8b68c2'}
}
if ($candidateVersion -in @('2.44.0-beta.1','2.44.0-beta.2','2.44.0-beta.3','2.44.0-beta.4','2.44.0','2.45.0-beta.1','2.45.0-beta.2','2.45.0-beta.3','2.45.0')) {
    $baselines = @(@{Version='2.43.0'; Hash='8ed331d6a09528add9c8e9f85cfe427f510c0f4e78cb3a4311ebbbb878348075'})
}
if ($candidateVersion -eq '2.44.0') {
    $baselines += @{Version='2.44.0-beta.5'; Hash='e89f9c584801a76956f445502c25be76352783dc82634b0291a29bcb1c6e4b3f'}
}
if ($candidateVersion -eq '2.44.0-beta.4') {
    $baselines += @{Version='2.44.0-beta.3'; Hash='fc222202dc61ee47050c42daeca76d45bfd04bcf00178fe489dc89cb422a6aea'}
}
if ($candidateVersion -eq '2.44.0-beta.3') {
    $baselines += @{Version='2.44.0-beta.2'; Hash='8bc38d74b499840836bf506e059b8764a0729f95b7e2c57eec0000b70841c570'}
}
if ($candidateVersion -eq '2.44.0-beta.2') {
    $baselines += @{Version='2.44.0-beta.1'; Hash='e7587fcf489617ae8918754f64dcfbb3453c929e9dd69819d870c2d0fe3f02a7'}
}
if ($candidateVersion -eq '2.45.0-beta.1') {
    # Previous official stable and beta, pinned by published verifier and CI.
    $baselines = @(
        @{Version='2.44.0'; Hash='dafcd99abb52c0a2a0cea827c8c5e4295d5c1715e80ccd860e0112c650e1b913'},
        @{Version='2.44.0-beta.5'; Hash='e89f9c584801a76956f445502c25be76352783dc82634b0291a29bcb1c6e4b3f'}
    )
}
if ($candidateVersion -eq '2.45.0-beta.2') {
    $baselines = @(
        @{Version='2.44.0'; Hash='dafcd99abb52c0a2a0cea827c8c5e4295d5c1715e80ccd860e0112c650e1b913'},
        @{Version='2.45.0-beta.1'; Hash='3c6edc4b2f4b744ad4a598d9bf4d49b40faa337d7a556ab45e7dc9848c9a35ca'}
    )
}
if ($candidateVersion -eq '2.45.0') {
    $baselines = @(
        @{Version='2.44.0'; Hash='dafcd99abb52c0a2a0cea827c8c5e4295d5c1715e80ccd860e0112c650e1b913'},
        @{Version='2.45.0-beta.3'; Hash='3ecd583df519c066802e8effbce1702f4a947cde482044eea65c934facccee57'}
    )
}
if ($candidateVersion -eq '2.45.0-beta.3') {
    $baselines = @(
        @{Version='2.44.0'; Hash='dafcd99abb52c0a2a0cea827c8c5e4295d5c1715e80ccd860e0112c650e1b913'},
        @{Version='2.45.0-beta.2'; Hash='532fe421e597fec2fa59692ecd1f8db8c633c805eba8b32b358b1d52ef947c1d'}
    )
}
if ($candidateVersion -eq '2.40.1-beta.1') {
    $baselines = @(@{Version='2.40.0'; Hash='61339593ae203426527742112cb6c454318b7592f588935e372e4d4595a98a1c'})
}
if ($candidateVersion -eq '2.40.0') {
    $baselines = @(
        @{Version='2.39.0'; Hash='102eca59a4773a675359c18164babe0c422e0947f99e1c61383ed4ab5aa3ca22'},
        @{Version='2.40.0-beta.1'; Hash='9649bf934a12935d6d5cc58da4481484375680390b50a36a3756ba5cda532e1f'}
    )
}
Write-Output "Upgrade verification commit $env:GITHUB_SHA; compiled candidate SHA256 $(Get-PinnedSha $candidate)"
try {
    foreach ($baseline in $baselines) {
        $caseDir = Join-Path $tmp $baseline.Version
        $stableDir = Join-Path $caseDir 'previous'
        $nextDir = Join-Path $caseDir 'candidate'
        $profile = Join-Path $caseDir 'profile'
        $capture = Join-Path $caseDir 'previous-state.json'
        foreach ($dir in @($stableDir, $nextDir, $profile)) { [void][IO.Directory]::CreateDirectory($dir) }
        $old = Join-Path $stableDir 'AppShelf.exe'
        Invoke-WebRequest -UseBasicParsing -TimeoutSec 40 -Uri ('https://github.com/mishakov1c/app_shelf/releases/download/' + $baseline.Version + '/AppShelf.exe') -OutFile $old
        if ((Get-Item -LiteralPath $old).VersionInfo.ProductVersion -ne $baseline.Version -or
            (Get-PinnedSha $old) -ine $baseline.Hash) {
            throw "Exact prior $($baseline.Version) pin mismatch."
        }
        Copy-Item -LiteralPath $candidate -Destination $nextDir
        $next = Join-Path $nextDir 'AppShelf.exe'
        if ((Get-PinnedSha $candidate) -ne (Get-PinnedSha $next)) {
            throw 'Upgrade candidate copy digest mismatch.'
        }
        if ((Get-PinnedSha $old) -eq (Get-PinnedSha $next)) { throw 'Candidate executable must not equal previous stable artifact.' }
        Write-Output "Pinned previous SHA256 $(Get-PinnedSha $old); copied candidate SHA256 $(Get-PinnedSha $next)"
        Invoke-Probe $stableDir 'seed'
        Confirm-Startup $old
        Invoke-Probe $stableDir 'capture'
        Confirm-Startup $next
        Invoke-Probe $nextDir 'verify'
        if ($candidateVersion -in @('2.42.0-beta.1','2.42.0-beta.2','2.42.0-beta.3','2.42.0','2.43.0-beta.1','2.43.0-beta.2','2.43.0-beta.3','2.43.0','2.44.0-beta.1','2.44.0-beta.2','2.44.0-beta.3','2.44.0-beta.4','2.44.0','2.45.0-beta.1','2.45.0-beta.2','2.45.0-beta.3','2.45.0')) {
            Invoke-Probe $nextDir 'portable-export-v2'
            if ($baseline.Version -in @('2.42.0-beta.1','2.42.0-beta.2','2.42.0-beta.3','2.42.0','2.43.0-beta.2','2.43.0-beta.3','2.43.0','2.44.0-beta.1','2.44.0-beta.2','2.44.0-beta.3','2.44.0-beta.4','2.44.0-beta.5','2.44.0','2.45.0-beta.1','2.45.0-beta.2','2.45.0-beta.3')) {
                Invoke-Probe $stableDir 'portable-accept-v2'
            } else {
                Invoke-Probe $stableDir 'portable-reject-v2'
            }
        }
        Write-Output "PASS exact reminder editor upgrade $($baseline.Version) -> $candidateVersion"
        if ($candidateVersion -in @('2.39.0-beta.1','2.39.0-beta.2','2.39.0','2.40.0-beta.1','2.40.0','2.40.1-beta.1','2.41.0-beta.1','2.41.0-beta.2','2.42.0-beta.1','2.42.0-beta.2','2.42.0-beta.3','2.42.0','2.43.0-beta.1','2.43.0-beta.2','2.43.0-beta.3','2.43.0','2.44.0-beta.1','2.44.0-beta.2','2.44.0-beta.3','2.44.0-beta.4','2.44.0','2.45.0-beta.1','2.45.0-beta.2','2.45.0-beta.3','2.45.0')) {
            Write-Output "PASS exact Today upgrade published $($baseline.Version) -> candidate $candidateVersion; settings, shortcuts, reminder states, queue and cloud association unchanged"
        }
    }
} finally {
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
}
