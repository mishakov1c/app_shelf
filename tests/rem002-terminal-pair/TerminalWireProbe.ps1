param([Parameter(Mandatory=$true)][string]$Repo,[Parameter(Mandatory=$true)][ValidateSet('export','verify','baseline')][string]$Mode,[Parameter(Mandatory=$true)][string]$Folder)
$ErrorActionPreference='Stop'
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$line=Get-Content (Join-Path $Repo 'Build-AppShelf.cmd')|Where-Object { $_ -like '"%CSC%"*' }
$inputs=foreach($m in [regex]::Matches($line,'/reference:"([^"]+)"|"([^"]+\.cs)"')) {
    if($m.Groups[1].Success){ '/reference:'+$m.Groups[1].Value.Replace('%DOTNETDIR%',$fx) }
    else { Join-Path $Repo $m.Groups[2].Value }
}
$bin=Join-Path $env:RUNNER_TEMP 'TerminalWirePairProbe.exe'
$defines=@();if($Mode -eq 'baseline'){$defines+='/define:BASELINE'}
& "$fx\csc.exe" /nologo /target:exe /main:TerminalWirePairProbe "/out:$bin" @defines @inputs (Join-Path $PSScriptRoot 'TerminalWirePairProbe.cs')
if($LASTEXITCODE -ne 0){throw 'terminal pair compile failed'}
& $bin $Mode $Folder
if($LASTEXITCODE -ne 0){throw 'terminal pair native probe failed'}
