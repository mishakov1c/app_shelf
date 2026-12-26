# Windows PowerShell 5.1 -STA. Real WPF and child-process restarts; isolated storage.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or $PSVersionTable.PSVersion.Major -ne 5 -or
    [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$temp = Join-Path $env:LOCALAPPDATA ('Temp\opencode\AppShelf-Ui218-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($temp)
$previous = $env:APPSHELF_TEST_DATA
$env:APPSHELF_TEST_DATA = $temp
$provider = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $sources = foreach ($file in @('AppShelf.cs','AppShelfExtras.cs','FluentUi.cs','Reminders.cs','SqliteReminderStore.cs','WeatherProviders.cs','BackupManager.cs','VersionInfo.cs','SiteLinks.cs','WindowsIntegration.cs','MediaPcRemote.cs','MediaPcRemoteUi.cs','ThirdParty/MediaQr/BitArrayExtensions.cs','ThirdParty/MediaQr/DataTooLongException.cs','ThirdParty/MediaQr/Objects.cs','ThirdParty/MediaQr/QrCode.cs','ThirdParty/MediaQr/QrSegment.cs','ThirdParty/MediaQr/ReedSolomonGenerator.cs','Collections.cs','CollectionsWindow.cs','AppUpdate.cs','AppUpdateWindow.cs','PluginPackages.cs','PluginManagerWindow.cs','PluginProtocol.cs','PluginRuntime.cs','PluginWidgetView.cs')) {
        $text = [IO.File]::ReadAllText((Join-Path $root $file))
        if ($file -eq 'AppShelf.cs') {
            $anchor = 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf"'
            if ($text.Split(@($anchor), [StringSplitOptions]::None).Length -ne 2) { throw 'Isolation anchor missing.' }
            $text = $text.Replace($anchor, 'Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA"), "AppShelf"')
            $text = $text.Replace('if (_weatherTimer == null) StartMonitors();', '')
            $text = $text.Replace('startupState = WindowsStartup.Read();', 'startupState = new WindowsStartup.State();')
            $text = $text.Replace('            ContextMenu tools = new ContextMenu();',
                '            ContextMenu tools = new ContextMenu(); Ui218Probe.Tools = tools;')
            $confirm = '!ConfirmGalleryBackgroundDeletion(dialog, selectedPreset)'
            if ($text.Split(@($confirm), [StringSplitOptions]::None).Length -ne 2) { throw 'Gallery confirmation boundary missing.' }
            $text = $text.Replace($confirm, '!Ui218Probe.ConfirmBackgroundDeletion(dialog, selectedPreset)')
            $decode = 'private static Brush BackgroundGalleryThumbnail(string preset)'
            if ($text.Split(@($decode), [StringSplitOptions]::None).Length -ne 2) { throw 'Gallery decoder boundary missing.' }
            $text = $text.Replace($decode + [Environment]::NewLine + '        {', $decode + [Environment]::NewLine + '        { if (CustomBackgroundStore.IsCustomPreset(preset)) Ui218Probe.BeforeGalleryDecode();')
            if (-not $text.Contains('Ui218Probe.BeforeGalleryDecode();')) {
                $text = $text.Replace($decode + "`n        {", $decode + "`n        { if (CustomBackgroundStore.IsCustomPreset(preset)) Ui218Probe.BeforeGalleryDecode();")
            }
            if (-not $text.Contains('Ui218Probe.BeforeGalleryDecode();')) { throw 'Gallery decoder hook missing.' }
            $errorDialog = 'MessageBox.Show\(this, title \+ "\\n\\n" \+ error.Message \+\s*UiLanguage\.T\("[^"\r\n]*", "[^"\r\n]*"\) \+ ConfigStore.LogPath, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error\);'
            if ([regex]::Matches($text, $errorDialog).Count -ne 1) { throw 'Error boundary missing.' }
            $text = [regex]::Replace($text, $errorDialog, 'Ui218Probe.SaveErrors++;')
        }
        $text = $text.Replace('dialog.ShowDialog()', 'Ui218Probe.Modal(dialog)')
        $text = $text.Replace('WindowsStartup.Apply(enable, hidden);', '').Replace('WindowsStartup.WriteRaw(previousRunValue);', '')
        $text = $text.Replace('SiteLinks.FetchFavicon(site)', 'false')
        $text.Replace('System.Media.SystemSounds.Asterisk.Play();', '').Replace('System.Media.SystemSounds.Exclamation.Play();', '')
    }
    $sources += [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Ui218Probe.cs'))
    $options = New-Object CodeDom.Compiler.CompilerParameters
    $options.GenerateExecutable = $true
    $options.OutputAssembly = Join-Path $temp 'Ui218Probe.exe'
    $options.CompilerOptions = '/main:Ui218Probe'
    $options.TreatWarningsAsErrors = $true
    $framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    foreach ($reference in @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','System.IO.Compression.dll','System.Xml.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll')) {
        [void]$options.ReferencedAssemblies.Add((Join-Path $framework $reference))
    }
    $result = $provider.CompileAssemblyFromSource($options, [string[]]$sources)
    if ($result.Errors.Count) { throw ($result.Errors | Out-String) }
    & $options.OutputAssembly
    if ($LASTEXITCODE -ne 0) { throw "UI 2.18 checks failed. Isolated data: $temp" }
    Write-Output "PASS UI 2.18 tests. Isolated data: $temp"
} finally { $provider.Dispose(); $env:APPSHELF_TEST_DATA = $previous }
