# Windows PowerShell STA. Inspect the built EXE without starting a user session.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'AppShelf.exe'
$png = Join-Path $root 'Assets\AppShelf.png'
$ico = Join-Path $root 'Assets\AppShelf.ico'

# Exercise the exact loader used by MainWindow.Icon and the 32 DIP title image.
$assembly = [Reflection.Assembly]::LoadFile($exe)
$brand = $assembly.GetType('AppShelf.FluentUi', $true).GetMethod('BrandImageSource')
$image = $brand.Invoke($null, $null)
if (!$image.IsFrozen -or $image.PixelWidth -ne 256 -or $image.PixelHeight -ne 256) {
    throw 'Window branding is absent, incorrectly sized or not reusable.'
}
$stream = $assembly.GetManifestResourceStream('AppShelf.Brand.png')
try {
    if ((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash -LiteralPath $png).Hash) {
        throw 'EXE contains a stale AppShelf.Brand.png.'
    }
} finally { $stream.Dispose() }
Write-Host 'PASS Brand: production WPF window/header loader, embedded 256 px PNG matches the repository'

# WIC must decode every size, not just the first directory entry.
$decoder = [Windows.Media.Imaging.IconBitmapDecoder]::new(
    [Uri]$ico, [Windows.Media.Imaging.BitmapCreateOptions]::None, [Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
$sizes = foreach ($frame in $decoder.Frames) {
    if ($frame.PixelWidth -ne $frame.PixelHeight) { throw 'Non-square icon frame.' }
    $frame.PixelWidth
}
if ((($sizes | Sort-Object) -join ',') -ne '16,20,24,32,40,48,64,96,128,256') {
    throw "Invalid AppShelf.ico sizes: $sizes"
}
# Same call as MainWindow.CreateTray, explicitly targeting AppShelf rather than PowerShell.
$tray = [Drawing.Icon]::ExtractAssociatedIcon($exe)
if (!$tray) { throw 'AppShelf.exe does not expose a tray icon.' }
try {
    if ($tray.Width -lt 16 -or $tray.Width -ne $tray.Height) { throw 'Invalid tray icon.' }
    Write-Host "PASS Brand: 10 ICO frames decoded, tray icon extracted from AppShelf.exe ($($tray.Width) px)"
} finally { $tray.Dispose() }
