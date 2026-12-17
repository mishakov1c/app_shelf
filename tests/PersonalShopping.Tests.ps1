$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Run in STA.' }
$root = Split-Path $PSScriptRoot -Parent
$net = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('AppShelf-Shopping-' + [Guid]::NewGuid())
try {
    [void][IO.Directory]::CreateDirectory($tmp)
    $exe = Join-Path $tmp 'Probe.exe'
    & (Join-Path $net 'csc.exe') /nologo /target:exe /warnaserror+ /codepage:65001 "/out:$exe" /r:System.Runtime.Serialization.dll /r:System.Core.dll /r:System.Xaml.dll /r:System.Xml.dll "/r:$net\WPF\WindowsBase.dll" "/r:$net\WPF\PresentationCore.dll" "/r:$net\WPF\PresentationFramework.dll" "$root\Shopping\PersonalLists.cs" "$root\Shopping\EventGraph.cs" "$root\Shopping\EventWire.cs" "$root\Shopping\CreateOnlyExchange.cs" "$root\Shopping\DurableJournal.cs" "$root\Shopping\PersonalWindow.cs" "$root\Shopping\SyncCoordinator.cs" "$PSScriptRoot\PersonalShoppingProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Shopping probe compilation failed.' }
    & $exe $tmp
    if ($LASTEXITCODE -ne 0) { throw 'Shopping probe failed.' }
} finally { if (Test-Path $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force } }
