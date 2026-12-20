$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csc = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('AppShelf-SharedLists-' + [Guid]::NewGuid())
$baseFlags = @('/nologo', '/target:exe', '/warnaserror+', '/codepage:65001', '/r:System.Core.dll', '/r:System.Runtime.Serialization.dll', '/r:System.Xml.dll', '/r:System.Web.Extensions.dll')
function Invoke-Probe([string]$name, [string[]]$sources, [string[]]$probeArgs = @()) {
    $exe = Join-Path $tmp ($name + '.exe')
    & $csc @baseFlags "/out:$exe" @sources
    if ($LASTEXITCODE -ne 0) { throw "Cannot compile $name" }
    & $exe @probeArgs
    if ($LASTEXITCODE -ne 0) { throw "Failed $name" }
}
try {
    [void][IO.Directory]::CreateDirectory($tmp)
    $binding = "$root\Shopping\SharedListBinding.cs"
    Invoke-Probe -name 'PairCheck' -sources @("$root\Shopping\PairCheck.cs", "$PSScriptRoot\PairCheckProbe.cs")
    Invoke-Probe -name 'Binding' -sources @($binding, "$PSScriptRoot\SharedListBindingProbe.cs") -probeArgs @("$PSScriptRoot\fixtures\shared-list-manifest-v1.txt")
    Invoke-Probe -name 'Replay' -sources @($binding, "$root\Shopping\SharedListReplay.cs", "$root\Shopping\PersonalLists.cs", "$root\Shopping\DurableJournal.cs", "$root\Shopping\EventWire.cs", "$root\Shopping\EventGraph.cs", "$root\Shopping\CreateOnlyExchange.cs", "$PSScriptRoot\SharedListReplayProbe.cs")
    Invoke-Probe -name 'Journal' -sources @($binding, "$root\Shopping\SharedListReplay.cs", "$root\Shopping\PersonalLists.cs", "$root\Shopping\DurableJournal.cs", "$root\Shopping\EventWire.cs", "$root\Shopping\EventGraph.cs", "$root\Shopping\CreateOnlyExchange.cs", "$root\Shopping\SharedListJournal.cs", "$PSScriptRoot\SharedListJournalProbe.cs") -probeArgs @($tmp)
    Invoke-Probe -name 'Notices' -sources @("$root\Shopping\SharedNoticeCore.cs", "$PSScriptRoot\SharedNoticeGoldenProbe.cs") -probeArgs @("$PSScriptRoot\fixtures\shared-notice-golden-v1.json")
} finally {
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
}
