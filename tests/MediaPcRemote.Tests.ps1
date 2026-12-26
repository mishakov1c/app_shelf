# Hosted Windows CI only; no user profile, Windows media player or external network.
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true'){Write-Host 'SKIP: PW010 tests are CI only.';return}
if($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA'){throw 'Use Windows PowerShell 5.1 STA'}
$root=Split-Path $PSScriptRoot -Parent
$temp=Join-Path $env:RUNNER_TEMP ('pw010-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$provider=New-Object Microsoft.CSharp.CSharpCodeProvider
try{
    # Extract only the exact source list from the normal Framework command, not execute it.
    $command=(Get-Content -LiteralPath (Join-Path $root 'Build-AppShelf.cmd') | Where-Object { $_ -like '"%CSC%" /nologo*' })
    $sources=@([regex]::Matches($command,'"([^"]+\.cs)"') | ForEach-Object { [IO.File]::ReadAllText((Join-Path $root $_.Groups[1].Value)) })
    if($sources.Count -lt 40){throw 'Production source list missing'}
    $sources+= [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'MediaPcRemoteProbe.cs'))
    $framework=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
    $options=New-Object System.CodeDom.Compiler.CompilerParameters
    $options.GenerateInMemory=$true
    $options.GenerateExecutable=$false
    foreach($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','System.Xml.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','WPF\UIAutomationProvider.dll','WPF\UIAutomationTypes.dll')){[void]$options.ReferencedAssemblies.Add((Join-Path $framework $ref))}
    $options.CompilerOptions='/optimize+'
    $compiled=$provider.CompileAssemblyFromSource($options,[string[]]$sources)
    if($compiled.Errors.HasErrors){throw ($compiled.Errors | Out-String)}
    $type=$compiled.CompiledAssembly.GetType('AppShelf.MediaPcRemoteProbe',$true)
    $fixture=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'fixtures/pw010-wire.json') -Raw | ConvertFrom-Json
    $mediaPath=[string](Join-Path $temp 'media.identity')
    $uri=[string]$fixture.qr
    $invokeArgs=New-Object 'System.Object[]' 2
    $invokeArgs[0]=$mediaPath.PSObject.BaseObject
    $invokeArgs[1]=$uri.PSObject.BaseObject
    [void]$type.GetMethod('Run').Invoke($null,$invokeArgs)
    # Independent production QR decode, using a pinned test-only official Maven artifact.
    $jar=Join-Path $temp 'zxing-core-3.5.4.jar'
    Invoke-WebRequest -UseBasicParsing -Uri 'https://repo.maven.apache.org/maven2/com/google/zxing/core/3.5.4/core-3.5.4.jar' -MaximumRedirection 0 -OutFile $jar
    $hasher=[Security.Cryptography.SHA256]::Create()
    $input=[IO.File]::OpenRead($jar)
    try{$digest=[BitConverter]::ToString($hasher.ComputeHash($input)).Replace('-','').ToLowerInvariant()}
    finally{$input.Dispose();$hasher.Dispose()}
    if($digest -ne '71de5d89341b5fcf5dd89da7f44e84d825d0e084cdf3ec77c9abe26b0f0ceb13'){throw 'QR decoder hash mismatch'}
    $java=if($env:JAVA_HOME_21_X64){Join-Path $env:JAVA_HOME_21_X64 'bin\java.exe'}else{(Get-Command java.exe -ErrorAction Stop).Source}
    & $java --class-path $jar (Join-Path $PSScriptRoot 'VerifyMediaQr.java') (Join-Path $temp 'synthetic-qr.png') ([string]$fixture.qr)
    if($LASTEXITCODE -ne 0){throw 'Independent synthetic QR decode failed'}
}
finally{
    $provider.Dispose()
    if(Test-Path -LiteralPath $temp){Remove-Item -LiteralPath $temp -Force -Recurse}
}
