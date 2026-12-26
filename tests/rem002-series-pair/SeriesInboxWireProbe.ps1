param([Parameter(Mandatory=$true)][string]$Repo,[Parameter(Mandatory=$true)][ValidateSet('export','verify')][string]$Mode)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$out=Join-Path $env:RUNNER_TEMP ('SeriesInboxWireProbe-'+$Mode)
New-Item -ItemType Directory -Force -Path $out | Out-Null
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$line=Get-Content (Join-Path $Repo 'Build-AppShelf.cmd') | Where-Object { $_ -like '"%CSC%"*' }
$inputs=foreach($m in [regex]::Matches($line,'/reference:"([^"]+)"|"([^"]+\.cs)"')) {
 if($m.Groups[1].Success){ '/reference:'+$m.Groups[1].Value.Replace('%DOTNETDIR%',$fx) } else { Join-Path $Repo $m.Groups[2].Value }
}
$bin=Join-Path $out 'InboxGoldenProbe.exe'
& "$fx\csc.exe" /nologo /codepage:65001 /target:exe /main:InboxGoldenProbe "/out:$bin" /reference:System.Web.Extensions.dll @inputs (Join-Path $root 'SeriesInboxWireProbe.cs')
if($LASTEXITCODE -ne 0){throw 'compile failed'}
$phase=if($Mode -eq 'export'){'--simulation'}else{'--verify-pair'}
& $bin (Join-Path $Repo 'tests/rem002-golden/fixtures') $out $phase
if($LASTEXITCODE -ne 0){throw 'native series pair probe failed'}
