# Compile and exercise the exercise identity model, not a Windows user profile.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dir = Join-Path ([IO.Path]::GetTempPath()) ('AppShelf-ExerciseIdentity-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
$framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$exe = Join-Path $dir 'ExerciseIdentity.exe'
try {
    $inputs = @("$root\Workouts\Journal.cs", "$root\Workouts\Progress.cs", "$root\Workouts\StandardExercise.cs", "$root\Workouts\Storage.cs", "$root\Workouts\SyncWire.cs", "$root\Workouts\ExerciseIdentity.cs", "$root\Workouts\ExerciseAliasStore.cs", "$root\Workouts\ExerciseAliasTransfer.cs", "$root\Workouts\SyncTransport.cs", "$root\Workouts\SyncGraph.cs", "$root\Workouts\SyncVault.cs", "$PSScriptRoot\WorkoutIdentityModel.cs")
    & (Join-Path $framework 'csc.exe') /nologo /target:exe /warnaserror+ "/out:$exe" /reference:System.dll /reference:System.Core.dll /reference:System.Runtime.Serialization.dll /reference:System.Xml.dll @inputs
    if ($LASTEXITCODE -ne 0) { throw 'Exercise identity model did not compile.' }
    & $exe "$PSScriptRoot\fixtures\workout-exercise-alias-v1.jsonl" $dir
    if ($LASTEXITCODE -ne 0) { throw 'Exercise identity fixtures failed.' }
} finally {
    Remove-Item -LiteralPath $dir -Recurse -Force
}
