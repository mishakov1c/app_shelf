param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Standalone Tabata evidence is restricted to a GitHub-hosted runner.'
}
$null = New-Item -ItemType Directory -Path $OutputDirectory -Force
$report = Join-Path $OutputDirectory 'status.txt'
Set-Content -LiteralPath $report -Encoding UTF8 -Value 'BLOCKED: capture did not finish. WPF evidence remains separate.'
if (-not [Environment]::UserInteractive) { return }
$key = $null
$name = 'AppsUseLightTheme'
$oldPresent = $false
$haveSnapshot = $false
$old = $null
$kind = $null
$results = @()
try {
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\Microsoft\Windows\CurrentVersion\Themes\Personalize')
    $oldPresent = $key.GetValueNames() -contains $name
    if ($oldPresent) {
        $kind = $key.GetValueKind($name)
        $old = $key.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    }
    $haveSnapshot = $true
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase,System.Drawing
    $refs = @([System.Windows.Automation.AutomationElement].Assembly.Location,
        [System.Windows.Automation.ControlType].Assembly.Location,[System.Windows.Rect].Assembly.Location,
        [System.Drawing.Bitmap].Assembly.Location)
    Add-Type -Path (Join-Path $PSScriptRoot 'TabataStandaloneCapture.cs') -ReferencedAssemblies $refs
    $exe = (Resolve-Path (Join-Path $PSScriptRoot '..\AppShelf.exe')).Path
    foreach ($theme in @('dark','light')) {
        $profile = Join-Path $env:RUNNER_TEMP ('appshelf-tabata-synthetic-' + [Guid]::NewGuid().ToString('N'))
        $null = New-Item -ItemType Directory -Path $profile
        try {
            $key.SetValue($name, [int]($theme -eq 'light'), [Microsoft.Win32.RegistryValueKind]::DWord)
            @'
{"version":5,"interfaceLanguage":"en-US","items":[],"groups":[],"soundsEnabled":false,"showNetwork":false,"showWeather":false,"showPomodoro":false,"showCountdownTimer":false,"automaticBackupsEnabled":false,"autoCheckCoreUpdates":false,"autoCheckPluginUpdates":false,"autoCheckUpdatesAtStartup":false,"autoNotifyUpdates":false,"autoNotifyNewPlugins":false,"tabataIntervals":{"work":42,"rest":18,"rounds":8,"cycles":1,"prepare":0,"cycleRest":60,"roundNames":["Synthetic squat"]}}
'@ | Set-Content -LiteralPath (Join-Path $profile 'apps.json') -Encoding Ascii
            $png = Join-Path $OutputDirectory ("tabata-exe-$theme-work.png")
            [TabataStandaloneCapture]::Run($exe,$profile,$png,($theme -eq 'light'))
            $results += "CAPTURED ${theme}: $([IO.Path]::GetFileName($png)); visual review required."
        }
        catch {
            $results += "BLOCKED ${theme}: $($_.Exception.GetBaseException().Message)"
        }
        finally {
            $actual = (Resolve-Path -LiteralPath $profile -ErrorAction Stop).Path
            $tempRoot = (Resolve-Path -LiteralPath $env:RUNNER_TEMP -ErrorAction Stop).Path.TrimEnd('\')
            if ((Split-Path -Parent $actual) -ine $tempRoot -or
                (Split-Path -Leaf $actual) -notmatch '^appshelf-tabata-synthetic-[0-9a-f]{32}$' -or
                ((Get-Item -LiteralPath $actual).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'Synthetic CI profile path was not safe to clean.'
            }
            Remove-Item -LiteralPath $actual -Recurse -Force
        }
    }
}
catch {
    $results += "BLOCKED: $($_.Exception.GetBaseException().Message)"
}
finally {
    if ($null -ne $key) {
        try {
            if ($haveSnapshot) {
                if ($oldPresent) { $key.SetValue($name, $old, $kind) }
                else { $key.DeleteValue($name,$false) }
            }
        }
        finally { $key.Dispose() }
    }
    $results | Set-Content -LiteralPath $report -Encoding UTF8
    $results | ForEach-Object { Write-Host $_ }
}
