param([Parameter(Mandatory=$true)][string]$Repo,[switch]$Simulation)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$out=Join-Path $env:RUNNER_TEMP 'InboxGoldenProbe'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$line=Get-Content (Join-Path $Repo 'Build-AppShelf.cmd') | Where-Object { $_ -like '"%CSC%"*' }
$inputs=foreach($m in [regex]::Matches($line,'/reference:"([^"]+)"|"([^"]+\.cs)"')) {
 if($m.Groups[1].Success){ '/reference:'+$m.Groups[1].Value.Replace('%DOTNETDIR%',$fx) } else { Join-Path $Repo $m.Groups[2].Value }
}
$bin=Join-Path $out 'InboxGoldenProbe.exe'
& "$fx\csc.exe" /nologo /target:exe /main:InboxGoldenProbe "/out:$bin" /reference:System.Web.Extensions.dll @inputs (Join-Path $root 'InboxGoldenProbe.cs')
if($LASTEXITCODE -ne 0){throw 'compile failed'}
$probeArgs=@((Join-Path $root 'fixtures'),$out)
if($Simulation){$probeArgs+='--simulation'}
& $bin @probeArgs
if($LASTEXITCODE -ne 0){throw 'probe failed'}
