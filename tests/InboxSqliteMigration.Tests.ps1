$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$folder=Join-Path ([IO.Path]::GetTempPath()) ("InboxMigrationTest-"+[Guid]::NewGuid().ToString("N"))
[IO.Directory]::CreateDirectory($folder) | Out-Null
$bin=Join-Path $folder "InboxMigrationTest.exe"
$fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$line=Get-Content (Join-Path $repo 'Build-AppShelf.cmd') | Where-Object { $_ -like '"%CSC%"*' }
$inputs=foreach($match in [regex]::Matches($line,'/reference:"([^"]+)"|"([^"]+\.cs)"')) {
    if($match.Groups[1].Success){ '/reference:'+$match.Groups[1].Value.Replace('%DOTNETDIR%',$fx) }
    else { Join-Path $repo $match.Groups[2].Value }
}
& "$fx\csc.exe" /nologo /target:exe /main:InboxSqliteMigrationProbe "/out:$bin" @inputs "$PSScriptRoot\InboxSqliteMigrationProbe.cs"
if($LASTEXITCODE -ne 0){ throw "Compilation failed" }
& $bin
if($LASTEXITCODE -ne 0){ throw "Inbox migration probe failed" }
