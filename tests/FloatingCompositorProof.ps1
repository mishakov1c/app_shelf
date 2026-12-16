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
    foreach ($version in @('candidate-11','baseline-10')) {
        $dir = Join-Path $work $version
        [void][IO.Directory]::CreateDirectory($dir)
        $binary = Join-Path $dir 'AppShelf.exe'
        if ($version -eq 'baseline-10') {
            & curl.exe --fail --location --silent --show-error --max-time 45 --output $binary 'https://github.com/mishakov1c/app_shelf/releases/download/2.36.0-beta.10/AppShelf.exe'
            if ($LASTEXITCODE -ne 0) { throw 'Unable to fetch the exact published beta.10 baseline.' }
            $file = Get-Item -LiteralPath $binary
            $stream = [IO.File]::OpenRead($binary)
            $sha = [Security.Cryptography.SHA256]::Create()
            try {
                $digest = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '')
                if ($file.Length -ne 2140672 -or $file.VersionInfo.ProductVersion -ne '2.36.0-beta.10' -or
                    $digest -ine 'e457ee8285a8754e31493bf50f5c30d7d2b5e01de1d5b2bbe4de43ae0608def9') {
                    throw 'Published beta.10 did not match the pinned reference.'
                }
            } finally { $stream.Dispose(); $sha.Dispose() }
        } else {
            Copy-Item -LiteralPath (Join-Path $root 'AppShelf.exe') -Destination $binary
            if ((Get-Item -LiteralPath $binary).VersionInfo.ProductVersion -ne '2.36.0-beta.11') {
                throw 'The comparison must use the exact beta.11 candidate version.'
            }
        }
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
    Write-Host 'PASS: all pinned baseline/current synthetic compositor scans captured.'
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
