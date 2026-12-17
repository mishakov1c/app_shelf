# Windows PowerShell 5.1 -STA. The only HTTP peer is an ephemeral TCP loopback fixture.
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Run with Windows PowerShell 5.1 -STA.' }
$root = Split-Path $PSScriptRoot -Parent
$net = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('AppShelf-Weather-Network-' + [Guid]::NewGuid())
$old = $env:APPSHELF_WEATHER_NETWORK_TEST_DATA
try {
    [void][IO.Directory]::CreateDirectory($tmp)
    $env:APPSHELF_WEATHER_NETWORK_TEST_DATA = $tmp
    $build = (Select-String -LiteralPath (Join-Path $root 'Build-AppShelf.cmd') -SimpleMatch '/target:winexe').Line
    $sources = @([regex]::Matches($build, '"([^"]+\.cs)"') | ForEach-Object { Join-Path $root $_.Groups[1].Value })
    if ($sources.Count -lt 20) { throw 'Cannot locate the production compile sources.' }
    $main = Join-Path $root 'AppShelf.cs'
    $text = [IO.File]::ReadAllText($main)
    $anchor = 'Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf"'
    if ([regex]::Matches($text, [regex]::Escape($anchor)).Count -ne 1) { throw 'Profile isolation anchor changed.' }
    $copy = Join-Path $tmp 'AppShelf-Isolated.cs'
    [IO.File]::WriteAllText($copy, $text.Replace($anchor, 'Environment.GetEnvironmentVariable("APPSHELF_WEATHER_NETWORK_TEST_DATA"), "AppShelf"'), (New-Object Text.UTF8Encoding($true)))
    $sources = @($sources | ForEach-Object { if ($_ -eq $main) { $copy } else { $_ } })
    $references = @('System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll',
        'System.IO.Compression.dll','System.IO.Compression.FileSystem.dll','System.Xaml.dll','System.Xml.dll','WPF\WindowsBase.dll',
        'WPF\PresentationCore.dll','WPF\PresentationFramework.dll') | ForEach-Object { '/r:' + (Join-Path $net $_) }
    $resources = @([regex]::Matches($build, '/resource:"([^"]+)",([^ ]+)') | ForEach-Object {
        '/resource:' + (Join-Path $root $_.Groups[1].Value) + ',' + $_.Groups[2].Value
    })
    $exe = Join-Path $tmp 'WeatherNetworkRecoveryProbe.exe'
    & (Join-Path $net 'csc.exe') /nologo /target:exe /main:WeatherNetworkRecoveryProbe /codepage:65001 "/out:$exe" @references @resources @sources "$PSScriptRoot\WeatherNetworkRecoveryProbe.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Weather network regression could not compile.' }
    # Own the native handle: Windows PowerShell's Start-Process can return a
    # detached Process whose ExitCode is null after a short console probe.
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $exe
    $info.WorkingDirectory = $tmp
    $info.UseShellExecute = $false
    $run = [System.Diagnostics.Process]::Start($info)
    try {
        if (!$run.WaitForExit(45000)) { $run.Kill(); $run.WaitForExit(); throw 'Weather regression stalled (possible modal window or stuck request).' }
        if ($run.ExitCode -ne 0) { throw "Weather network regression failed: $($run.ExitCode)." }
    } finally { $run.Dispose() }
} finally {
    $env:APPSHELF_WEATHER_NETWORK_TEST_DATA = $old
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
