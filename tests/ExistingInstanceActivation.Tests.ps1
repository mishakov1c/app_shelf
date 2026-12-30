# Real built EXE in isolated synthetic profiles on the GitHub-hosted runner.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    Write-Output 'SKIP: isolated real-process activation requires GitHub-hosted Windows.'
    return
}
if ($PSVersionTable.PSEdition -eq 'Core' -or [Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') { throw 'Use Windows PowerShell 5.1 -STA.' }
$exe = Join-Path (Split-Path $PSScriptRoot -Parent) 'AppShelf.exe'
if (!(Test-Path -LiteralPath $exe)) { throw 'Missing candidate EXE' }
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class RelaunchWindowProbe {
    private delegate bool EnumCallback(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback cb, IntPtr p);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr h, string property);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, System.Text.StringBuilder title, int limit);
    private delegate int PropertyCallback(IntPtr hwnd, IntPtr name, IntPtr value, IntPtr data);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int EnumPropsEx(IntPtr hwnd, PropertyCallback cb, IntPtr data);
    public static string Describe(int pid, string property) {
        var result = new System.Text.StringBuilder();
        EnumWindows(delegate(IntPtr h,IntPtr p) {
            uint owner; GetWindowThreadProcessId(h,out owner);
            if (owner != (uint)pid) return true;
            var title = new System.Text.StringBuilder(256);
            GetWindowText(h,title,title.Capacity);
            result.AppendFormat("HWND={0}, title={1}, visible={2}, minimized={3}, expectedProp={4}\n",
                h,title,IsWindowVisible(h),IsIconic(h),GetProp(h,property));
            EnumPropsEx(h,delegate(IntPtr wnd,IntPtr name,IntPtr value,IntPtr data) {
                if (name.ToInt64() > 65535) {
                    string text = Marshal.PtrToStringUni(name);
                    if (text != null && text.StartsWith("AppShelf.")) result.AppendLine("  prop: "+text);
                }
                return 1;
            },IntPtr.Zero);
            return true;
        },IntPtr.Zero);
        return result.ToString();
    }
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
    public static IntPtr Find(int pid, string property) {
        IntPtr result = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h,IntPtr p) {
            uint owner; GetWindowThreadProcessId(h,out owner);
            if (owner != (uint)pid || GetProp(h,property)==IntPtr.Zero) return true;
            result = h; return false;
        },IntPtr.Zero);
        return result;
    }
}
'@
function Assert($ok, [string]$message) { if (!$ok) { throw $message } }
$processes = New-Object 'System.Collections.Generic.List[System.Diagnostics.Process]'
$temp = Join-Path $env:RUNNER_TEMP ('AppShelf-Relaunch-' + [guid]::NewGuid().ToString('N'))
$profileA = Join-Path $temp 'a'
$profileB = Join-Path $temp 'b'
$encoding = New-Object System.Text.UTF8Encoding($false)
function Seed([string]$profile) {
    [void][IO.Directory]::CreateDirectory($profile)
    [IO.File]::WriteAllText((Join-Path $profile 'apps.json'), '{"items":[],"groups":[],"closeToTray":true,"showNetwork":false,"showWeather":false,"autoCheckCoreUpdates":false,"autoCheckPluginUpdates":false,"autoCheckUpdatesAtStartup":false,"automaticBackupsEnabled":false}', $encoding)
}
function Property([string]$profile) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($encoding.GetBytes([IO.Path]::GetFullPath($profile).ToUpperInvariant()))).Replace('-','').ToLowerInvariant().Substring(0,16) }
    finally { $sha.Dispose() }
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    return "AppShelf.Activation.Global\AppShelf.Profile.$sid.Test.$hash"
}
function Launch([string]$profile, [bool]$tray) {
    $arguments = '--data-dir "' + $profile + '"'
    if ($tray) { $arguments += ' --tray' }
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru
    $processes.Add($p)
    return $p
}
function Wait-Window($process, [string]$property, [bool]$visible) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        Assert (!$process.HasExited) 'The existing AppShelf process exited unexpectedly'
        $h = [RelaunchWindowProbe]::Find($process.Id,$property)
        if ($h -ne [IntPtr]::Zero -and ([RelaunchWindowProbe]::IsWindowVisible($h) -eq $visible) -and (!$visible -or ![RelaunchWindowProbe]::IsIconic($h))) { return $h }
        Start-Sleep -Milliseconds 100
    } while ($clock.ElapsedMilliseconds -lt 30000)
    Write-Host ([RelaunchWindowProbe]::Describe($process.Id,$property)); throw "Timed out waiting for existing window visibility: $visible; pid=$($process.Id); property=$property"
}
function Relaunch([string]$profile,[bool]$tray) {
    $p = Launch $profile $tray
    Assert ($p.WaitForExit(10000)) 'Second launch did not exit (unexpected new instance or modal warning)'
    Assert ($p.ExitCode -eq 0) 'Second launch returned an error'
}
try {
    Seed $profileA; Seed $profileB
    $propA = Property $profileA; $propB = Property $profileB
    $first = Launch $profileA $true
    Write-Host "Starting profile A in tray: $($first.Id) $propA"; $h = Wait-Window $first $propA $false
    $other = Launch $profileB $true
    Write-Host "Checking profile B remains hidden: $($other.Id) $propB"; [void](Wait-Window $other $propB $false)
    Write-Host "Duplicate quiet startup"; Relaunch $profileA $true
    [void](Wait-Window $first $propA $false)
    Write-Host "Manual relaunch"; Relaunch $profileA $false
    Assert ((Wait-Window $first $propA $true) -eq $h) 'A different main window was opened'
    Write-Host "Checking profile B remains hidden: $($other.Id) $propB"; [void](Wait-Window $other $propB $false)
    Write-Output 'PASS real EXE relaunch restores tray HWND; other profile and logon launch remain hidden'
    Assert ([RelaunchWindowProbe]::PostMessage($h,0x0112,[IntPtr]0xF020,[IntPtr]::Zero)) 'Cannot minimize candidate window'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ([RelaunchWindowProbe]::IsWindowVisible($h) -and ![RelaunchWindowProbe]::IsIconic($h) -and $clock.ElapsedMilliseconds -lt 5000) { Start-Sleep -Milliseconds 100 }
    Assert ((![RelaunchWindowProbe]::IsWindowVisible($h)) -or [RelaunchWindowProbe]::IsIconic($h)) 'Window was not minimized'
    Write-Host "Manual relaunch"; Relaunch $profileA $false
    Assert ((Wait-Window $first $propA $true) -eq $h) 'Minimized window was not restored'
    Write-Host "Manual relaunch"; Relaunch $profileA $false
    Assert ((Wait-Window $first $propA $true) -eq $h) 'Visible window was replaced'
    Assert ([RelaunchWindowProbe]::PostMessage($h,0x0010,[IntPtr]::Zero,[IntPtr]::Zero)) 'Cannot close to tray'
    [void](Wait-Window $first $propA $false)
    Write-Host "Manual relaunch"; Relaunch $profileA $false
    Assert ((Wait-Window $first $propA $true) -eq $h) 'Close-to-tray window was not restored'
    Write-Output 'PASS minimized, visible and close-to-tray windows restore without a second process'
} catch {
    Get-ChildItem -LiteralPath $temp -Recurse -File -Filter "*.log" | ForEach-Object { Write-Host $_.FullName; Get-Content -LiteralPath $_.FullName -Tail 15 | Write-Host }; throw
} finally {
    foreach ($p in $processes) {
        try { if (!$p.HasExited) { $p.Kill(); $p.WaitForExit() } }
        finally { $p.Dispose() }
    }
}
