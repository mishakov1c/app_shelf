$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw 'Framework csc missing' }
$tempRoot = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$out = Join-Path $tempRoot ('SQLite-single-exe-' + [Guid]::NewGuid().ToString('N'))
foreach ($arch in @('anycpu','x86','x64')) {
    $dir = Join-Path $out $arch
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $exe = Join-Path $dir 'SqliteProbe.exe'
    & $csc /nologo /target:exe /optimize+ /warnaserror+ "/platform:$arch" "/out:$exe" (Join-Path $PSScriptRoot 'SqliteProbe.cs')
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed: $arch" }
    if (@(Get-ChildItem -LiteralPath $dir -Force).Count -ne 1) { throw 'Unexpected dependency alongside EXE' }
    Write-Host "SINGLE EXE $arch bytes=$((Get-Item -LiteralPath $exe).Length)"
    Push-Location $dir
    try {
        & $exe
        if ($LASTEXITCODE -ne 0) { throw "SQLite probe failed: $arch" }
        if (@(Get-ChildItem -LiteralPath $dir -Force).Count -ne 1) { throw 'Unexpected file extracted next to EXE' }
    } finally { Pop-Location }
}
Write-Host 'PASS: all three build architectures use the inbox Windows SQLite library with no extra shipped binaries'
