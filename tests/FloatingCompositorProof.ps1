# Compare raw composed pixels of actual, pinned AppShelf binaries on a disposable runner.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:APPSHELF_COMPOSITOR_PROOF) {
    throw 'The native diagnostic is reserved for a dedicated GitHub-hosted runner with a synthetic output folder.'
}
$root = Split-Path $PSScriptRoot -Parent
$framework = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
$csc = Join-Path $framework 'csc.exe'
$work = Join-Path $env:RUNNER_TEMP ('AppShelf-visual-proof-' + [Guid]::NewGuid().ToString('N'))
$out = $env:APPSHELF_COMPOSITOR_PROOF
try {
    [void][IO.Directory]::CreateDirectory($out)
    $failures = New-Object 'System.Collections.Generic.List[string]'
    $builds = @(
        @{ Name = 'donor-4549350'; Exe = $env:APPSHELF_PROOF_DONOR; Bytes = 2098688;
           Hash = '4d945a3767faa8817f96535c2ce8306b376bdfcba95fa4fa1561498734defb24' },
        @{ Name = 'adoption-3e478c4'; Exe = $env:APPSHELF_PROOF_INTEGRATED; Bytes = 2142208;
           Hash = 'b27b2c43ca9989b9a2979f936615b4201f1d4a3ef640b902dc2bbf3414a02115' }
    )
    foreach ($build in $builds) {
        $version = $build.Name
        $dir = Join-Path $work $version
        [void][IO.Directory]::CreateDirectory($dir)
        $binary = Join-Path $dir 'AppShelf.exe'
        Copy-Item -LiteralPath $build.Exe -Destination $binary
        $file = Get-Item -LiteralPath $binary
        $digest = (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash
        if ($file.Length -ne $build.Bytes -or $digest -ine $build.Hash) {
            throw "AppShelf build $version does not match its original action artifact"
        }
        Write-Host "Verified $version $($file.VersionInfo.ProductVersion) SHA-256 $digest"
        $probe = Join-Path $dir 'VisualProof.exe'
        $refs = @('/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Xaml.dll',
            '/r:System.Windows.Forms.dll', "/r:$framework\WPF\WindowsBase.dll", "/r:$framework\WPF\PresentationFramework.dll",
            "/r:$framework\WPF\PresentationCore.dll")
        & $csc @refs /nologo /target:exe /platform:anycpu /warnaserror+ /codepage:65001 "/out:$probe" "/r:$binary" "$PSScriptRoot\FloatingCompositorProof.cs"
        if ($LASTEXITCODE -ne 0) { throw "Could not compile the capture harness against $version." }
        foreach ($part in @('desktop','mini')) {
            foreach ($mode in @('dark-solid','dark-acrylic','light-acrylic','dark-resized')) {
                $profile = Join-Path $dir "synthetic-profile-$part-$mode"
                Write-Host "START real AppShelf.exe visual probe $version/$part/$mode"
                $process = New-Object System.Diagnostics.Process
                $process.StartInfo.FileName = $probe
                $process.StartInfo.Arguments = $version + ' ' + $part + ' "' + $profile + '" "' + $out + '" ' + $mode + ' "' + $binary + '"'
                $process.StartInfo.UseShellExecute = $false
                $process.StartInfo.CreateNoWindow = $true
                $process.StartInfo.RedirectStandardOutput = $true
                $process.StartInfo.RedirectStandardError = $true
                try {
                    [void]$process.Start()
                    $stdout = $process.StandardOutput.ReadToEndAsync()
                    $stderr = $process.StandardError.ReadToEndAsync()
                    if (!$process.WaitForExit(20000)) {
                        & taskkill.exe /PID $process.Id /T /F | Out-Null
                        if (!$process.WaitForExit(2000)) { throw "Synthetic process tree did not exit" }
                        $failures.Add("Visual probe $version/$part/$mode timed out.")
                    } elseif ($process.ExitCode -ne 0) {
                        $failures.Add("Visual probe $version/$part/$mode failed (exit $($process.ExitCode)).")
                    }
                    Write-Host $stdout.Result
                    Write-Host $stderr.Result
                } finally { $process.Dispose() }
            }
        }
    }
    if ($failures.Count -ne 0) { throw ($failures -join [Environment]::NewLine) }
    $proofs = @(Get-ChildItem -LiteralPath $out -File -Filter '*.png' | Where-Object Name -NotLike '*-mask-*')
    if ($proofs.Count -ne 32 -or ($proofs | Where-Object Length -lt 300)) {
        throw 'Expected all 32 individually checked screenshots of the two binaries, two windows, four states and two capture methods.'
    }
    Write-Host 'PASS: exact donor and integrated scans captured; this is evidence, not a visual acceptance gate.'
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
