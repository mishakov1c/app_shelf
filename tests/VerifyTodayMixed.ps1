param([Parameter(Mandatory=$true)][string]$SourceRoot,[Parameter(Mandatory=$true)][string]$Phase,[Parameter(Mandatory=$true)][string]$State,[Parameter(Mandatory=$true)][string]$Fixtures)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Run on GitHub-hosted Windows only.' }
$SourceRoot=(Resolve-Path $SourceRoot).Path
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$probeSource=Get-Content -Raw (Join-Path $SourceRoot 'tests\SnapshotProbe.cs')
$marker='    private static void Edit(SqliteReminderStore db,string title,int n)'
$pos=$probeSource.IndexOf($marker,[StringComparison]::Ordinal)
if($pos -lt 0){ throw 'Snapshot fixture helper marker changed' }
$probe=$probeSource.Substring(0,$pos)+(Get-Content -Raw (Join-Path $PSScriptRoot 'TodayMixedProbe.tail.cs'))
$temp=Join-Path $env:RUNNER_TEMP ('today-mixed-probe-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$source=Join-Path $temp 'MixedProbe.cs'
[IO.File]::WriteAllText($source,$probe,[Text.UTF8Encoding]::new($false))
$bin=Join-Path $temp 'SnapshotTest.exe'
$line=Get-Content (Join-Path $SourceRoot 'Build-AppShelf.cmd') | Where-Object { $_ -like '"%CSC%"*' }
$inputs=foreach($match in [regex]::Matches($line,'/reference:"([^"]+)"|"([^"]+\.cs)"')) {
    if($match.Groups[1].Success){ '/reference:'+$match.Groups[1].Value.Replace('%DOTNETDIR%',$fx) } else { Join-Path $SourceRoot $match.Groups[2].Value }
}
& "$fx\csc.exe" /nologo /target:exe /main:SnapshotProbe "/out:$bin" @inputs $source
if($LASTEXITCODE -ne 0){ throw "Compilation failed ($Phase)" }
& $bin $Phase $State $Fixtures
if($LASTEXITCODE -ne 0){ throw "Mixed compatibility failed ($Phase)" }
