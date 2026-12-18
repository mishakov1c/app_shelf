param(
    [Parameter(Mandatory=$true)][string]$LabDer,
    [Parameter(Mandatory=$true)][string]$LabDigest,
    [switch]$Paired,
    [string]$LabRoot,
    [switch]$CiReplay,
    [switch]$Lists
)
$ErrorActionPreference='Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or
    [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use a fresh Windows PowerShell 5.1 STA process.' }
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$cert=[IO.Path]::GetFullPath($LabDer)
function Refuse-Reparse([string]$Path) {
    $item=Get-Item -LiteralPath $Path -Force
    for($node=$item;$null -ne $node;$node=if($node.PSIsContainer){$node.Parent}else{$node.Directory}) {
        if($node.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Lab path includes a reparse point.' }
    }
}
if ($Paired) {
    if ($CiReplay -or [string]::IsNullOrWhiteSpace($LabRoot)) { throw 'A paired run needs its explicit lab run directory.' }
    $run=[IO.Path]::GetFullPath($LabRoot).TrimEnd('\')
    if ($run -cnotmatch '\AE:\\AgentWorkspace\\SyncLab\\runs\\run-[0-9a-f]{32}\z' -or
        !($cert -ieq (Join-Path $run 'tls\lab-server.der'))) {
        throw 'Use a fresh run directory under E:\AgentWorkspace\SyncLab\runs and its own TLS certificate.'
    }
    Refuse-Reparse $run
    Refuse-Reparse $cert
    $runner=$run
} else {
    if ($LabRoot -or !$env:GITHUB_ACTIONS -or !$env:RUNNER_TEMP) { throw 'Static fixtures run only in isolated Windows CI.' }
    $runner=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
    if (!$cert.StartsWith($runner+'\',[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Certificate must be generated for this isolated CI run.'
    }
}
if ($LabDigest -notmatch '\A[0-9a-fA-F]{64}\z') { throw 'Pass the exact freshly issued DER SHA-256.' }
$testHome=Join-Path $runner ('reminder-https-client-'+[Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $testHome) { throw 'Refusing to reuse a Windows test profile.' }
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
    foreach($product in @('Shopping/PersonalLists.cs','Shopping/CloudFolder.cs','Shopping/CreateOnlyExchange.cs','Shopping/DurableJournal.cs','Shopping/EventGraph.cs','Shopping/EventWire.cs','Workouts/Storage.cs','Workouts/Journal.cs','Workouts/StandardExercise.cs')) {
        $sources += [IO.File]::ReadAllText((Join-Path $root $product))
    }
    $sources += [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'ShoppingHttpsDavLab.cs'))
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
    $run=[Delegate]::CreateDelegate([Action[string,string,string,string,bool,bool]],$result.CompiledAssembly.GetType('ReminderHttpsDavLab').GetMethod('Run'))
    $run.Invoke([string]$testHome,[string]$inputPath,[string]$cert,[string]$LabDigest,[bool]($Paired -or $CiReplay),[bool]$Lists)
} finally {
    $provider.Dispose()
    $env:APPSHELF_TEST_DATA=$previous
}
