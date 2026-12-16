# Windows PowerShell 5.1 STA; exercise the built app and test only disposable profiles.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Use Windows PowerShell 5.1 -STA.'
}
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'AppShelf.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'The production AppShelf.exe must already be built.' }
$dir = Join-Path ([IO.Path]::GetTempPath()) ('AppShelf-display-ci-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
$old = ''
if ($env:APPSHELF_DISPLAY_UPGRADE -eq '1') {
    $oldDir = Join-Path $dir 'public-beta6'
    [void][IO.Directory]::CreateDirectory($oldDir)
    $old = Join-Path $oldDir 'AppShelf.exe'
    & curl.exe --fail --location --silent --show-error --max-time 45 --output $old 'https://github.com/mishakov1c/app_shelf/releases/download/2.36.0-beta.6/AppShelf.exe'
    if ($LASTEXITCODE -ne 0) { throw 'Could not download the pinned beta.6 executable.' }
    $stream = [IO.File]::OpenRead($old)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $digest = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '')
        if ($stream.Length -ne 7080448 -or $digest -ne '04E802457DC5C1496BDC514C8C4B0933A93B0E0E03C2CB8F9E7AD5BA53A9B1CA') {
            throw 'Published beta.6 executable differs from its pinned release digest.'
        }
    } finally { $stream.Dispose(); $sha.Dispose() }
}
$previousAcrylic = ''
if ($env:APPSHELF_ACRYLIC_RETIREMENT_UPGRADE -eq '1' -and
    $env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted') {
    $oldDir = Join-Path $dir 'public-beta10'
    [void][IO.Directory]::CreateDirectory($oldDir)
    $previousAcrylic = Join-Path $oldDir 'AppShelf.exe'
    & curl.exe --fail --location --silent --show-error --max-time 45 --output $previousAcrylic 'https://github.com/mishakov1c/app_shelf/releases/download/2.36.0-beta.10/AppShelf.exe'
    if ($LASTEXITCODE -ne 0) { throw 'Could not download the pinned beta.10 executable.' }
    $oldAsset = Get-Item -LiteralPath $previousAcrylic
    $stream = [IO.File]::OpenRead($previousAcrylic)
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try {
        $digest = [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '')
        if ($oldAsset.Length -ne 2140672 -or $oldAsset.VersionInfo.ProductVersion -ne '2.36.0-beta.10' -or
            $digest -ine 'e457ee8285a8754e31493bf50f5c30d7d2b5e01de1d5b2bbe4de43ae0608def9') {
            throw 'Published beta.10 does not match the pinned executable.'
        }
    } finally { $stream.Dispose(); $algorithm.Dispose() }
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
    $source = Join-Path $PSScriptRoot 'DisplayModesProbe.cs'
    $result = $provider.CompileAssemblyFromFile($options, [string[]]@($source))
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    $method = $result.CompiledAssembly.GetType('DisplayModesProbe').GetMethod('Run')
    # Reflection needs CLR strings, not the pipeline's extended PSObject wrappers.
    [object[]]$paths = @($dir.PSObject.BaseObject, $old.PSObject.BaseObject, $previousAcrylic.PSObject.BaseObject)
    if ($method.Invoke($null, $paths) -ne 0) { throw "Failed display-mode checks: $dir" }
} finally { $provider.Dispose() }
