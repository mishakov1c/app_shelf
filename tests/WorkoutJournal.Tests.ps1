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
    & $csc @base "/out:$model" "$root\Workouts\Journal.cs" "$root\Workouts\StandardExercise.cs" "$root\Workouts\Storage.cs" "$root\Workouts\Progress.cs" "$PSScriptRoot\WorkoutJournalModel.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Workout model compilation failed.' }
    & $model
    if ($LASTEXITCODE -ne 0) { throw 'Workout model or serialization regression.' }

    # No production cloud credentials or HTTP providers are linked into this probe.
    $cloud = Join-Path $isolated 'WorkoutCloud.exe'
    & $csc @base "/out:$cloud" "$root\Workouts\Journal.cs" "$root\Workouts\StandardExercise.cs" "$root\Workouts\Storage.cs" `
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
    & $csc @base @wpf "/r:$bin\AppShelf.exe" "/out:$probe" "$PSScriptRoot\WorkoutJournalProbe.cs" "$PSScriptRoot\WorkoutIdentityRemovalUpgradeProbe.cs" "$PSScriptRoot\WorkoutPerSetUpgradeProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Workout UI probe compilation failed.' }
    & $probe
    if ($LASTEXITCODE -ne 0) { throw 'Workout application route failed.' }
    & $probe '--beta15'
    if ($LASTEXITCODE -ne 0) { throw 'Nonempty beta.15 profile upgrade failed.' }
} finally {
    if (Test-Path -LiteralPath $isolated) { Remove-Item -LiteralPath $isolated -Recurse -Force }
}
