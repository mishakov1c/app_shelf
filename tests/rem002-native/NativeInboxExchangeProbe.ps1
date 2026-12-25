param([Parameter(Mandatory=$true)][string]$Repo,[string]$Peer)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$out=Join-Path $root 'native-output'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$line=Get-Content (Join-Path $Repo 'Build-AppShelf.cmd') | Where-Object { $_ -like '"%CSC%"*' }
$inputs=foreach($m in [regex]::Matches($line,'/reference:"([^"]+)"|"([^"]+\.cs)"')) {
 if($m.Groups[1].Success){ '/reference:'+$m.Groups[1].Value.Replace('%DOTNETDIR%',$fx) } else { Join-Path $Repo $m.Groups[2].Value }
}
$bin=Join-Path $out 'NativeInboxExchangeProbe.exe'
& "$fx\csc.exe" /nologo /target:exe /main:NativeInboxExchangeProbe "/out:$bin" /reference:System.Web.Extensions.dll @inputs (Join-Path $root 'NativeInboxExchangeProbe.cs')
if($LASTEXITCODE -ne 0){throw 'compile failed'}
$argsList=@((Join-Path $Repo 'tests/rem002-golden/fixtures'),$out)
if($Peer){$argsList+=$Peer}
& $bin @argsList
if($LASTEXITCODE -ne 0){throw 'probe failed'}
