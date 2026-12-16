$ErrorActionPreference = 'Stop'
$before = $env:APPSHELF_VERIFY_MAIN_ACRYLIC_UPGRADE
try {
    $env:APPSHELF_VERIFY_MAIN_ACRYLIC_UPGRADE = '2'
    & (Join-Path $PSScriptRoot 'BackgroundRotationUpgrade.Tests.ps1')
} finally {
    $env:APPSHELF_VERIFY_MAIN_ACRYLIC_UPGRADE = $before
}
