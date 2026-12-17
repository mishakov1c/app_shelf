# Exercise the compiled product in an isolated STA process. Never use a personal profile or desktop.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use Windows PowerShell 5.1 -STA.'
}
$exe = Join-Path (Split-Path $PSScriptRoot -Parent) 'AppShelf.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Build the production EXE first.' }
$dir = Join-Path ([IO.Path]::GetTempPath()) ('AppShelf-backdrop-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
$old = ''
$evidence = ''
if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted') {
    # The published version already includes unified icons and per-set weights, but no backdrop.
    $old = Join-Path $dir 'AppShelf.exe'
    & curl.exe --fail --location --silent --show-error --max-time 45 --output $old 'https://github.com/mishakov1c/app_shelf/releases/download/2.36.0-beta.14/AppShelf.exe'
    if ($LASTEXITCODE -ne 0) { throw 'Cannot download the pinned beta.14 executable.' }
    $asset = Get-Item -LiteralPath $old
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($old)
        try { $digest = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
        finally { $stream.Dispose() }
    } finally { $sha.Dispose() }
    if ($asset.Length -ne 2145792 -or $asset.VersionInfo.ProductVersion -ne '2.36.0-beta.14' -or
        $digest -ine '05b7c2da8d42f187bc73e14e4b88be202626ae06dd38ee7da845ef7b11d3cb42') {
        throw 'Published beta.14 differs from the pinned release.'
    }
    if ($env:APPSHELF_BACKDROP_EVIDENCE -eq '1') {
        $evidence = Join-Path $env:RUNNER_TEMP 'appshelf-backdrop-evidence'
        if (Test-Path -LiteralPath $evidence) { throw 'Cannot reuse a backdrop evidence directory.' }
        [void][IO.Directory]::CreateDirectory($evidence)
    }
}
[void][Reflection.Assembly]::LoadFrom($exe)
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateInMemory = $true
    $options.TreatWarningsAsErrors = $true
    $options.CompilerOptions = '/codepage:65001'
    $framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($reference in @('System.dll','System.Core.dll','System.Drawing.dll','System.Xaml.dll','System.Windows.Forms.dll',
            'WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')) {
        [void]$options.ReferencedAssemblies.Add((Join-Path $framework $reference))
    }
    [void]$options.ReferencedAssemblies.Add($exe)
    [string[]]$sources = @('DisplayModesProbe.cs','FloatingBackdropProbe.cs','FloatingBackdropCapture.cs','FloatingBackdropNativeControl.cs') |
        ForEach-Object { Join-Path $PSScriptRoot $_ }
    $result = $provider.CompileAssemblyFromFile($options, $sources)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    [object[]]$paths = @($dir.PSObject.BaseObject,$old.PSObject.BaseObject,$evidence.PSObject.BaseObject)
    $method = $result.CompiledAssembly.GetType('FloatingBackdropProbe').GetMethod('Run')
    try { [void]$method.Invoke($null, $paths) }
    catch { throw $_.Exception.GetBaseException() }
} finally { $provider.Dispose() }
