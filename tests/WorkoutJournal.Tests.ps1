# Windows PowerShell 5.1 STA. Tests actual shipped AppShelf.exe using a separate data profile.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use Windows PowerShell 5.1 -STA.'
}
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'AppShelf.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'First run Build-AppShelf.cmd --no-start --no-pause.' }
$framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$csc = Join-Path $framework 'csc.exe'
$isolated = Join-Path ([IO.Path]::GetTempPath()) ('AppShelf-Workout-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($isolated)
try {
    $base = @('/nologo', '/target:exe', '/platform:anycpu', '/warnaserror+', '/codepage:65001',
        '/r:System.dll', '/r:System.Core.dll', '/r:System.Xml.dll', '/r:System.Runtime.Serialization.dll')
    $model = Join-Path $isolated 'WorkoutModel.exe'
    & $csc @base "/out:$model" "$root\Workouts\Journal.cs" "$root\Workouts\Storage.cs" "$root\Workouts\Progress.cs" "$PSScriptRoot\WorkoutJournalModel.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Workout model compilation failed.' }
    & $model "$PSScriptRoot\fixtures\workout-statistics-v1.json"
    if ($LASTEXITCODE -ne 0) { throw 'Workout model or serialization regression.' }

    # No production cloud credentials or HTTP providers are linked into this probe.
    $cloud = Join-Path $isolated 'WorkoutCloud.exe'
    & $csc @base "/out:$cloud" "$root\Workouts\Journal.cs" "$root\Workouts\Storage.cs" `
        "$root\Workouts\SyncWire.cs" "$root\Workouts\SyncGraph.cs" "$root\Workouts\SyncVault.cs" `
        "$root\Workouts\SyncTransport.cs" "$PSScriptRoot\WorkoutCloudModel.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Workout cloud model compilation failed.' }
    & $cloud "$PSScriptRoot\fixtures\workout-v1.json"
    if ($LASTEXITCODE -ne 0) { throw 'Workout cloud model regression.' }

    # Keep binaries and the temporary AppShelf profile in sibling directories.
    $bin = Join-Path $isolated 'bin'
    [void][IO.Directory]::CreateDirectory($bin)
    Copy-Item -LiteralPath $exe -Destination (Join-Path $bin 'AppShelf.exe')
    $wpf = @('/r:System.Xaml.dll', '/r:System.IO.Compression.dll', '/r:System.Windows.Forms.dll',
        '/r:System.Drawing.dll', "/r:$framework\WPF\WindowsBase.dll", "/r:$framework\WPF\PresentationFramework.dll",
        "/r:$framework\WPF\PresentationCore.dll")
    $probe = Join-Path $bin 'WorkoutUi.exe'
    & $csc @base @wpf "/r:$bin\AppShelf.exe" "/out:$probe" "$PSScriptRoot\WorkoutJournalProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Workout UI probe compilation failed.' }
    & $probe
    if ($LASTEXITCODE -ne 0) { throw 'Workout application route failed.' }
    & $probe '--beta15'
    if ($LASTEXITCODE -ne 0) { throw 'Nonempty beta.15 profile upgrade failed.' }
    $fixture = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'fixtures\workout-statistics-v1.json')) | ConvertFrom-Json
    $env:APPSHELF_WORKOUT_STATS_JOURNAL = Join-Path $isolated 'stats-fixture.json'
    [IO.File]::WriteAllText($env:APPSHELF_WORKOUT_STATS_JOURNAL, ($fixture.journal | ConvertTo-Json -Depth 20 -Compress), (New-Object Text.UTF8Encoding($false)))
    $env:APPSHELF_WORKOUT_STATS_UPGRADE = $null
    if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted') {
        $legacy = Join-Path $isolated 'legacy'
        [void][IO.Directory]::CreateDirectory($legacy)
        $prior = Join-Path $legacy 'AppShelf.exe'
        $url = 'https://github.com/mishakov1c/app_shelf/releases/download/2.36.0-beta.4/AppShelf.exe'
        try { Invoke-WebRequest -UseBasicParsing -TimeoutSec 18 -Uri $url -OutFile $prior }
        catch [Net.WebException] { Invoke-WebRequest -UseBasicParsing -TimeoutSec 18 -Uri $url -OutFile $prior }
        $checksum = [Security.Cryptography.SHA256]::Create()
        try {
            $sha = [BitConverter]::ToString($checksum.ComputeHash([IO.File]::ReadAllBytes($prior))).Replace('-', '').ToLowerInvariant()
        } finally { $checksum.Dispose() }
        if ($sha -ne '229c6a3b276f6ffdecf7a75734ec97a27a994cebafa72743b062ea04fcb0dc32') { throw 'Published .4 executable SHA-256 mismatch.' }
        $legacyProbe = Join-Path $legacy 'WorkoutUi.exe'
        & $csc @base @wpf "/r:$prior" "/out:$legacyProbe" "$PSScriptRoot\WorkoutJournalProbe.cs"
        if ($LASTEXITCODE -ne 0) { throw 'Could not compile statistics seeder against .4.' }
        $env:APPSHELF_WORKOUT_STATS_UPGRADE = Join-Path $isolated 'beta4-to-candidate'
        & $legacyProbe '--stats-seed'
        if ($LASTEXITCODE -ne 0) { throw 'Published .4 could not save the fixture profile.' }
    }
    & $probe '--stats'
    if ($LASTEXITCODE -ne 0) { throw 'Statistics WPF or published .4 profile upgrade failed.' }

} finally {
    $env:APPSHELF_WORKOUT_STATS_JOURNAL = $null
    $env:APPSHELF_WORKOUT_STATS_UPGRADE = $null
    if (Test-Path -LiteralPath $isolated) { Remove-Item -LiteralPath $isolated -Recurse -Force }
}
