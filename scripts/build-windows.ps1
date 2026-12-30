param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$toolsDotnet = "$env:LOCALAPPDATA\DooScreenTools\dotnet\dotnet.exe"
$dotnet = if (Test-Path $toolsDotnet) { $toolsDotnet } else { "dotnet" }

$sln = Join-Path $repoRoot "windows-host\DooScreen.sln"
$hostProj = Join-Path $repoRoot "windows-host\DooScreen.Host\DooScreen.Host.csproj"
$outDir = Join-Path $repoRoot "artifacts\windows-host"

Write-Host "=== Building DooScreen Windows Host ($Configuration) ==="
& $dotnet restore $sln
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $dotnet build $sln -c $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "=== Running DooScreen Unit & Loopback Integration Tests ==="
& $dotnet test (Join-Path $repoRoot "windows-host\DooScreen.Tests\DooScreen.Tests.csproj") -c $Configuration --no-build --verbosity normal
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "=== Publishing Portable Host Package ==="
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
& $dotnet publish $hostProj -c $Configuration -r win-x64 --self-contained false -o $outDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Published to: $outDir"
