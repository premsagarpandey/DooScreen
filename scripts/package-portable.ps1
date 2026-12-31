# Builds a clean portable DooScreen distribution folder and ZIP under artifacts\.
param(
    [switch]$SkipZip
)
$ErrorActionPreference = "Stop"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$hostOut = Join-Path $repoRoot "artifacts\windows-host"
$apkPath = Join-Path $repoRoot "artifacts\android\DooScreen-release.apk"
$stageDir = Join-Path $repoRoot "artifacts\DooScreen-Portable"
$zipPath = Join-Path $repoRoot "artifacts\DooScreen-Portable.zip"

if (-not (Test-Path (Join-Path $hostOut "DooScreen.Host.exe"))) {
    throw "Windows Host output missing at $hostOut. Run scripts\build-windows.ps1 first."
}
if (-not (Test-Path $apkPath)) {
    throw "Signed release APK missing at $apkPath. Run scripts\build-android.ps1 -Release first."
}

if (Test-Path $stageDir) {
    Remove-Item -Path $stageDir -Recurse -Force
}

$stageHost = Join-Path $stageDir "windows-host"
$stageAndroid = Join-Path $stageDir "android"
$stageDriver = Join-Path $stageDir "driver"
$stageDocs = Join-Path $stageDir "docs"
New-Item -ItemType Directory -Force -Path $stageHost, $stageAndroid, $stageDriver, $stageDocs | Out-Null

# Stage Windows Host runtime files cleanly (excludes stale removed assemblies).
Copy-Item (Join-Path $hostOut "*") -Destination $stageHost -Recurse -Force
Copy-Item $apkPath -Destination (Join-Path $stageAndroid "DooScreen-release.apk") -Force

# Stage helper scripts, driver config templates, and privacy/license docs.
Copy-Item (Join-Path $repoRoot "scripts\Install-DooScreen.ps1") -Destination $stageDir -Force
Copy-Item (Join-Path $repoRoot "scripts\Uninstall-DooScreen.ps1") -Destination $stageDir -Force
Copy-Item (Join-Path $repoRoot "LICENSE") -Destination $stageDir -Force
Copy-Item (Join-Path $repoRoot "SECURITY.md") -Destination $stageDir -Force
Copy-Item (Join-Path $repoRoot "docs\PRIVACY.md") -Destination $stageDocs -Force
Copy-Item (Join-Path $repoRoot "driver\integration\dooscreen_aoa_winusb.inf") -Destination $stageDriver -Force
Copy-Item (Join-Path $repoRoot "driver\integration\vdd_settings.dooscreen.xml") -Destination $stageDriver -Force
Copy-Item (Join-Path $repoRoot "scripts\reload-vdd-presets.ps1") -Destination $stageDriver -Force

Write-Host "Portable folder staged: $stageDir"

if (-not $SkipZip) {
    if (Test-Path $zipPath) {
        Remove-Item -Path $zipPath -Force
    }
    Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
    $sizeMb = [Math]::Round((Get-Item $zipPath).Length / 1MB, 2)
    Write-Host "Portable ZIP created: $zipPath ($sizeMb MB)"
}
