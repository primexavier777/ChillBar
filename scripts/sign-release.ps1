<#
.SYNOPSIS
    Signs ChillBar binaries using official Windows signtool.exe with either:
      1) Standard PFX Code Signing Certificate, OR
      2) Microsoft Trusted Signing (Azure Artifact Signing)

.EXAMPLE
    # With a PFX certificate:
    .\scripts\sign-release.ps1 -PfxPath ".\my-cert.pfx" -PfxPassword "SECRET"

.EXAMPLE
    # With Microsoft Trusted Signing (requires Azure.CodeSigning.Dlib):
    .\scripts\sign-release.ps1 -TrustedSigningMetadata ".\metadata.json" -DlibPath "C:\path\Azure.CodeSigning.Dlib.dll"
#>
param(
    [string]$TargetDir = (Join-Path (Split-Path -Parent $PSScriptRoot) "release\ChillBar-v1.0.0-win-x64"),
    [string]$PfxPath = "",
    [string]$PfxPassword = "",
    [string]$TrustedSigningMetadata = "",
    [string]$DlibPath = "",
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"

$signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $signtool) {
    $sdkTool = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin" -Recurse -Filter "signtool.exe" -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match "\\x64\\" } |
        Sort-Object FullName -Descending |
        Select-Object -First 1 -ExpandProperty FullName
    $signtool = $sdkTool
}

if (-not $signtool) {
    Write-Error "signtool.exe bulunamadi. Windows 10/11 SDK kurulu olmalidir."
    exit 1
}

$files = @(
    (Join-Path $TargetDir "ChillBar.exe"),
    (Join-Path $TargetDir "ChillBar.dll")
) | Where-Object { Test-Path $_ }

if ($files.Count -eq 0) {
    Write-Error "Imzalanacak ChillBar dosyalari bulunamadi: $TargetDir"
    exit 1
}

foreach ($f in $files) {
    Write-Host "Signing: $f" -ForegroundColor Cyan
    if (-not [string]::IsNullOrWhiteSpace($TrustedSigningMetadata)) {
        & $signtool sign /v /debug /fd SHA256 /tr $TimestampUrl /td SHA256 `
            /dlib $DlibPath /dmdf $TrustedSigningMetadata $f
    }
    elseif (-not [string]::IsNullOrWhiteSpace($PfxPath)) {
        & $signtool sign /v /fd SHA256 /tr $TimestampUrl /td SHA256 `
            /f $PfxPath /p $PfxPassword $f
    }
    else {
        Write-Error "Lutfen -PfxPath veya -TrustedSigningMetadata parametresi verin."
        exit 1
    }

    if ($LASTEXITCODE -ne 0) { throw "signtool failed on $f" }
    & $signtool verify /pa /v $f
}

Write-Host "Tum dosyalar basariyla imzalandi ve dogrulandi!" -ForegroundColor Green
