param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dotnet = "C:\Program Files\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

$releaseDir = Join-Path $root "release"
$publishDir = Join-Path $releaseDir "ChillBar-v$Version-win-x64"
$zipPath = Join-Path $releaseDir "ChillBar-v$Version-win-x64.zip"
$sumsPath = Join-Path $releaseDir "SHA256SUMS.txt"

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
New-Item -ItemType Directory -Force -Path $publishDir | Out-Null

Write-Host "Publishing ChillBar v$Version (Release, ReadyToRun, win-x64)..." -ForegroundColor Cyan
& $dotnet publish (Join-Path $root "WinIslandNative.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained false `
    -p:Version=$Version `
    -o $publishDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Remove debug symbols from end-user distribution zip
Get-ChildItem $publishDir -Filter "*.pdb" | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Host "Creating ZIP archive: $zipPath" -ForegroundColor Cyan
Compress-Archive -Path "$publishDir\*" -DestinationPath $zipPath -Force

# Compute SHA-256 checksums
$lines = @()
foreach ($file in @($zipPath, (Join-Path $publishDir "ChillBar.exe"), (Join-Path $publishDir "ChillBar.dll"))) {
    if (Test-Path $file) {
        $hash = (Get-FileHash -Path $file -Algorithm SHA256).Hash.ToLowerInvariant()
        $name = Split-Path -Leaf $file
        $lines += "$hash  $name"
    }
}
$lines | Set-Content -Path $sumsPath -Encoding UTF8

Write-Host "`nRelease ready:" -ForegroundColor Green
Write-Host "  ZIP:  $zipPath"
Write-Host "  SHA256SUMS: $sumsPath"
Get-Content $sumsPath
