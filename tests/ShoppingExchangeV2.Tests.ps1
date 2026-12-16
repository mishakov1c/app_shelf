$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$net = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('AppShelf-ShoppingWire-' + [Guid]::NewGuid())
try {
    [void][IO.Directory]::CreateDirectory($tmp)
    $exe = Join-Path $tmp 'WireProbe.exe'
    & (Join-Path $net 'csc.exe') /nologo /target:exe /warnaserror+ /codepage:65001 "/out:$exe" /r:System.Runtime.Serialization.dll /r:System.Core.dll /r:System.Xml.dll /r:System.Web.Extensions.dll "$root\Shopping\PersonalLists.cs" "$root\Shopping\DurableJournal.cs" "$root\Shopping\EventGraph.cs" "$root\Shopping\EventWire.cs" "$root\Shopping\CreateOnlyExchange.cs" "$PSScriptRoot\ShoppingExchangeV2Probe.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Shopping wire probe compilation failed.' }
    $android = "$PSScriptRoot\fixtures\shopping-v2-android-outbox.jsonl"
    & $exe "$PSScriptRoot\fixtures\shopping-v2-golden.json" (Join-Path $tmp 'profile') $android (Join-Path $tmp 'android-profile')
    if ($LASTEXITCODE -ne 0) { throw 'Shopping wire probe failed.' }
} finally { if (Test-Path $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force } }
