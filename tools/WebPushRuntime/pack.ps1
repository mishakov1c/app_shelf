param(
    [Parameter(Mandatory=$true)][string]$WebPush,
    [Parameter(Mandatory=$true)][string]$EncryptedContent,
    [Parameter(Mandatory=$true)][string]$Output
)
$ErrorActionPreference = 'Stop'
[void](New-Item -ItemType Directory -Force -Path $Output)
$runtime = Join-Path $PSScriptRoot 'WebPushRuntime.csproj'
$upstreamProject = @(python (Join-Path $PSScriptRoot 'prepare.py') $WebPush $EncryptedContent)
if ($LASTEXITCODE -ne 0 -or $upstreamProject.Count -ne 1) { throw 'Pinned source preparation failed' }
$msbuild = "-p:WebPushProject=$($upstreamProject[0])"
dotnet restore $runtime --locked-mode --source https://api.nuget.org/v3/index.json $msbuild
if ($LASTEXITCODE -ne 0) { throw 'Web Push locked restore/audit failed' }
dotnet build $runtime -c Release --no-restore $msbuild
if ($LASTEXITCODE -ne 0) { throw 'Web Push adapter build/audit failed' }
# Read the concrete restored graph and retain the lock as CI evidence.
$assets = Get-Content (Join-Path $PSScriptRoot 'obj/project.assets.json') -Raw | ConvertFrom-Json
$graph = @($assets.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' } | ForEach-Object Name)
$graph | Sort-Object | Set-Content (Join-Path $Output 'resolved-packages.txt') -Encoding UTF8
if (@($graph -match '^Portable\.BouncyCastle/').Count -gt 0 -or $graph -notcontains 'BouncyCastle.Cryptography/2.7.0') {
    throw 'Unexpected cryptographic dependency graph'
}
Copy-Item (Join-Path $PSScriptRoot 'packages.lock.json') -Destination (Join-Path $Output 'packages.lock.json')
$bin = Join-Path $PSScriptRoot 'bin/Release/net48'
$expected = @('AppShelf.WebPushRuntime','Lib.Net.Http.WebPush','Lib.Net.Http.EncryptedContentEncoding',
    'BouncyCastle.Cryptography','System.Buffers')
$actual = @(Get-ChildItem $bin -Filter '*.dll' | ForEach-Object BaseName)
if (@(Compare-Object ($expected | Sort-Object) ($actual | Sort-Object)).Count -ne 0) { throw 'Unexpected staged DLL inventory' }
$options = foreach ($name in $expected) {
    $dll = (Get-Item (Join-Path $bin "$name.dll")).FullName
    $hash = (Get-FileHash -Algorithm SHA256 $dll).Hash.ToLowerInvariant()
    if ($name -eq 'BouncyCastle.Cryptography' -and $hash -ne '4f96977e9c67334742c683410b3a361258219f0d3084a5e0bc10fba96cf23a0d') {
        throw 'Bouncy Castle DLL does not match the verified modern probe'
    }
    Add-Content (Join-Path $Output 'embedded-sha256.txt') "$hash  $name.dll"
    "/resource:`"$dll`",AppShelf.ReminderWake.$name.dll"
}
# The release source keeps the upstream revision and license provenance
# alongside the binary; no secrets, config or endpoint enters the artifact.
$licenses = Join-Path $Output 'webpush-licenses.txt'
@(
    'Lib.Net.Http.WebPush 3.3.1: MIT, https://github.com/tpeczek/Lib.Net.Http.WebPush'
    'Lib.Net.Http.EncryptedContentEncoding 2.1.1: MIT, https://github.com/tpeczek/Lib.Net.Http.EncryptedContentEncoding'
    'BouncyCastle.Cryptography 2.7.0: https://www.bouncycastle.org/licence.html'
    'System.Buffers 4.4.0: MIT, https://www.nuget.org/packages/System.Buffers/4.4.0'
) | Set-Content $licenses -Encoding UTF8
Get-Content (Join-Path $PSScriptRoot 'THIRD-PARTY.txt') | Add-Content $licenses -Encoding UTF8
foreach ($origin in @($WebPush, $EncryptedContent)) {
    $txt = @(Get-ChildItem -LiteralPath $origin -File | Where-Object Name -Match '^LICEN[CS]E(\..+)?$')
    if ($txt.Count -ne 1) { throw 'MIT source license missing or ambiguous' }
    Get-Content $txt[0].FullName | Add-Content $licenses -Encoding UTF8
}
$options += "/resource:`"$licenses`",AppShelf.ReminderWake.Licenses.txt"
$options | Set-Content (Join-Path $Output 'wake.csc.rsp') -Encoding UTF8
