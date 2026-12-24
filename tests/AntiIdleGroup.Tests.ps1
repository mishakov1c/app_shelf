# Pure gate/config regression against the built candidate. Never sends native input.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or $PSVersionTable.PSVersion.Major -ne 5) { throw 'Use Windows PowerShell 5.1.' }
$root = Split-Path $PSScriptRoot -Parent
$app = Join-Path $root 'AppShelf.exe'
if (!(Test-Path -LiteralPath $app -PathType Leaf)) { throw 'Build AppShelf first.' }
$temp = Join-Path $env:LOCALAPPDATA ('Temp\opencode\AppShelf-AntiIdleGroup-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateExecutable = $true
    $options.OutputAssembly = Join-Path $temp 'AntiIdleGroupProbe.exe'
    $options.CompilerOptions = '/main:AntiIdleGroupProbe'
    $options.TreatWarningsAsErrors = $true
    $framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($reference in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll')) {
        [void]$options.ReferencedAssemblies.Add((Join-Path $framework $reference))
    }
    $result = $provider.CompileAssemblyFromSource($options, [string[]]@([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'AntiIdleGroupProbe.cs'))))
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    & $options.OutputAssembly $app
    if ($LASTEXITCODE -ne 0) { throw 'Pure antiidle and configuration checks failed.' }
} finally { $provider.Dispose() }
