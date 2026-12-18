param([Parameter(Mandatory=$true)][string]$LabDer,[Parameter(Mandatory=$true)][string]$LabDigest)
$ErrorActionPreference='Stop'
if (!$env:GITHUB_ACTIONS -or !$env:RUNNER_TEMP -or $PSVersionTable.PSEdition -eq 'Core' -or
    [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use the isolated Windows CI job only.' }
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$cert=[IO.Path]::GetFullPath($LabDer)
$runner=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')+'\'
if (!$cert.StartsWith($runner,[StringComparison]::OrdinalIgnoreCase) -or $LabDigest -notmatch '\A[0-9a-fA-F]{64}\z') {
    throw 'Certificate must be generated for this isolated CI run.'
}
$testHome=Join-Path $runner ('reminder-https-client-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testHome)
$previous=$env:APPSHELF_TEST_DATA
$env:APPSHELF_TEST_DATA=$testHome
$provider=New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $sources=foreach($f in @('AppShelf.cs','AppShelfExtras.cs','FluentUi.cs','Reminders.cs','SqliteReminderStore.cs','WeatherProviders.cs','BackupManager.cs','VersionInfo.cs','SiteLinks.cs','WindowsIntegration.cs','Collections.cs','CollectionsWindow.cs','AppUpdate.cs','AppUpdateWindow.cs','PluginPackages.cs','PluginManagerWindow.cs','PluginProtocol.cs','PluginRuntime.cs','PluginWidgetView.cs')) {
        $source=[IO.File]::ReadAllText((Join-Path $root $f))
        if ($f -eq 'AppShelf.cs') {
            $anchor='Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf"'
            if ($source.Split(@($anchor),[StringSplitOptions]::None).Length -ne 2) { throw 'Isolation anchor missing.' }
            $source=$source.Replace($anchor,'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"')
        }
        $source
    }
    $sources+= [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ReminderHttpsDavLab.cs'))
    $options=New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateInMemory=$true
    $options.TreatWarningsAsErrors=$true
    $framework=[Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($ref in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','System.Xml.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')) {
        [void]$options.ReferencedAssemblies.Add((Join-Path $framework $ref))
    }
    $result=$provider.CompileAssemblyFromSource($options,[string[]]$sources)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    $inputPath=Join-Path $root 'tests/fixtures/reminder-pair/android-to-windows.json'
    $run=[Delegate]::CreateDelegate([Action[string,string,string,string]],$result.CompiledAssembly.GetType('ReminderHttpsDavLab').GetMethod('Run'))
    $run.Invoke([string]$testHome,[string]$inputPath,[string]$cert,[string]$LabDigest)
} finally {
    $provider.Dispose()
    $env:APPSHELF_TEST_DATA=$previous
}
