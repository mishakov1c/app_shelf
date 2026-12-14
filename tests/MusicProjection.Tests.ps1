# Windows CI only. No user media session, application settings, or download
# outside CI. This checks the production entry assembly, not a simulated player.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') {
    Write-Host 'SKIP: real media broker and .NET 8 publish are Windows CI-only.'
    return
}
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'AppShelf.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'Build the Framework EXE before the media smoke test.' }
Add-Type -Path (Join-Path $PSScriptRoot 'MusicProjectionProbe.cs')
[MusicProjectionProbe]::Check([Reflection.Assembly]::LoadFile($exe))

# The SDK-based distribution is an alternative, not a migration or a second
# installer. Compile it exactly as Publish-SelfContained.cmd does, without
# starting it, replacing the Framework binary or publishing an extra artifact.
$out = Join-Path ([IO.Path]::GetTempPath()) ('AppShelf-SdkCheck-' + [Guid]::NewGuid().ToString('N'))
try {
    & dotnet publish (Join-Path $root 'AppShelf.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $out --nologo -v:q
    if ($LASTEXITCODE -ne 0) { throw 'SDK single-file publish failed.' }
    $files = @(Get-ChildItem -LiteralPath $out -File -Recurse)
    if ($files.Count -ne 1 -or $files[0].Name -ne 'AppShelf.exe' -or $files[0].Length -le 0) {
        throw ('Expected one SDK EXE; found ' + ($files.Name -join ', '))
    }
    Write-Host "PASS GSMTC: .NET 8 self-contained publish produced one AppShelf.exe ($($files[0].Length) bytes)."
} finally {
    if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Force -Recurse }
}
