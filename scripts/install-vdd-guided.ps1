# Interactive, explicit-consent guided helper for installing VirtualDrivers/Virtual-Display-Driver (MIT).
# DooScreen NEVER runs this script automatically or modifies Secure Boot / test-signing mode.

$ErrorActionPreference = "Stop"

Write-Host "=== DooScreen Guided Virtual Display Driver Setup ==="
Write-Host ""
Write-Host "This optional script helps you install VirtualDrivers/Virtual-Display-Driver (MIT license)"
Write-Host "via winget so Windows 11 recognizes a genuine extended secondary display."
Write-Host ""
Write-Host "Important disclosures:"
Write-Host "  - DooScreen does NOT bundle this driver."
Write-Host "  - This will NOT disable Secure Boot or enable Windows test-signing mode."
Write-Host "  - Open-source driver packages may use SignPath Foundation signatures rather than Microsoft WHCP."
Write-Host "  - Always review https://github.com/VirtualDrivers/Virtual-Display-Driver before proceeding."
Write-Host ""

$confirm = Read-Host "Type YES to install VirtualDrivers.Virtual-Display-Driver via winget (anything else cancels)"
if ($confirm -ne "YES") {
    Write-Host "Cancelled. No changes were made."
    exit 0
}

winget install --id VirtualDrivers.Virtual-Display-Driver --exact

$presetSrc = Join-Path $PSScriptRoot "..\driver\integration\vdd_settings.dooscreen.xml"
$cfgDir = "C:\VirtualDisplayDriver"
if ((Test-Path $presetSrc) -and (Test-Path $cfgDir)) {
    $copyCfg = Read-Host "Copy DooScreen iQOO Z10x resolution preset to $cfgDir\vdd_settings.xml? (YES to copy)"
    if ($copyCfg -eq "YES") {
        if (Test-Path "$cfgDir\vdd_settings.xml") {
            Copy-Item "$cfgDir\vdd_settings.xml" "$cfgDir\vdd_settings.xml.bak" -Force
        }
        Copy-Item $presetSrc "$cfgDir\vdd_settings.xml" -Force
        Write-Host "Preset copied. Reload the driver or open Settings -> System -> Display and choose Extend (Win + P)."
    }
}

Write-Host ""
Write-Host "Done. Return to DooScreen Host and click Refresh to inspect actual driver and monitor status."
