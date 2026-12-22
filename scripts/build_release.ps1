<#
.SYNOPSIS
    Builds self-contained Windows 7 SP1 ~ Windows 11 release packages for Cylearun YR Launcher.
.OUTPUTS
    dist\Cylearun-Portable-Win7-11-x64\     (64-bit self-contained folder)
    dist\Cylearun-Portable-Win7-11-x64.zip   (64-bit self-contained portable archive)
    dist\Cylearun-Portable-Win7-11-x86.zip   (32/64-bit universal Win7-11 portable archive)
    dist\CylearunSetup-Win7-11.exe           (Single-file one-click setup installer, win-x86 self-contained)
    dist\SHA256SUMS.txt                      (SHA-256 checksums for release archives and installer)
#>
param(
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"

$versionProps = @()
if (![string]::IsNullOrWhiteSpace($Version)) {
    $cleanVer = $Version.Trim() -replace '^[vV]', ''
    if ($cleanVer -notmatch '^(\d+\.\d+\.\d+)(-[0-9A-Za-z.-]+)?$') {
        throw "Invalid semantic version '$Version' (expected e.g. v0.1.0 or 1.0.0-beta.1)"
    }
    $numericVer = "$($Matches[1]).0"
    $versionProps = @("-p:Version=$cleanVer", "-p:AssemblyVersion=$numericVer", "-p:FileVersion=$numericVer")
    Write-Host "=== Using release version: $cleanVer (Assembly/File: $numericVer) ===" -ForegroundColor Cyan
}

$repo = Split-Path -Parent $PSScriptRoot
$launcherProj = Join-Path $repo "src\Cylearun.Launcher\Cylearun.Launcher.csproj"
$installerProj = Join-Path $repo "src\Cylearun.Installer\Cylearun.Installer.csproj"
$payloadZip = Join-Path $repo "src\Cylearun.Installer\payload.zip"
$distDir = Join-Path $repo "dist"
$pubX64 = Join-Path $distDir "Cylearun-Portable-Win7-11-x64"
$portableX64Zip = Join-Path $distDir "Cylearun-Portable-Win7-11-x64.zip"
$pubX86Stage = Join-Path $distDir "_stage_x86"
$portableX86Zip = Join-Path $distDir "Cylearun-Portable-Win7-11-x86.zip"
$installerOut = Join-Path $distDir "_installer_stage"

Write-Host "=== Cleaning dist directory ===" -ForegroundColor Cyan
if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

Write-Host "=== 1/4 Publishing Win7-11 x64 self-contained portable folder ===" -ForegroundColor Cyan
dotnet publish $launcherProj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=false @versionProps -o $pubX64
if ($LASTEXITCODE -ne 0) { throw "win-x64 publish failed" }
Compress-Archive -Path "$pubX64\*" -DestinationPath $portableX64Zip -CompressionLevel Optimal

Write-Host "=== 2/4 Publishing Win7-11 x86 universal self-contained build ===" -ForegroundColor Cyan
dotnet publish $launcherProj -c Release -r win-x86 --self-contained true -p:PublishReadyToRun=false @versionProps -o $pubX86Stage
if ($LASTEXITCODE -ne 0) { throw "win-x86 publish failed" }

Write-Host "=== 3/4 Compressing universal x86 payload zip ===" -ForegroundColor Cyan
if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Compress-Archive -Path "$pubX86Stage\*" -DestinationPath $portableX86Zip -CompressionLevel Optimal
Copy-Item $portableX86Zip $payloadZip -Force

Write-Host "=== 4/4 Building single-file one-click installer CylearunSetup-Win7-11.exe ===" -ForegroundColor Cyan
dotnet publish $installerProj -c Release -r win-x86 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true @versionProps -o $installerOut
if ($LASTEXITCODE -ne 0) { throw "Installer publish failed" }

Copy-Item (Join-Path $installerOut "CylearunSetup.exe") (Join-Path $distDir "CylearunSetup-Win7-11.exe") -Force

# Clean temporary staging folders & embedded payload copy
Remove-Item $pubX86Stage -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $installerOut -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $payloadZip -Force -ErrorAction SilentlyContinue

# Generate SHA-256 checksums for distributable files
$checksumTargets = @(
    "CylearunSetup-Win7-11.exe",
    "Cylearun-Portable-Win7-11-x64.zip",
    "Cylearun-Portable-Win7-11-x86.zip"
)
$checksumLines = foreach ($name in $checksumTargets) {
    $filePath = Join-Path $distDir $name
    $hash = (Get-FileHash -Path $filePath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $name"
}
$shaFile = Join-Path $distDir "SHA256SUMS.txt"
[System.IO.File]::WriteAllLines($shaFile, $checksumLines, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "=== Release Build Complete ===" -ForegroundColor Green
Get-ChildItem $distDir | Select-Object Name, Length
