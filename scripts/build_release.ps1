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
. (Join-Path $PSScriptRoot 'check_distribution.ps1')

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
$distDir = Join-Path $repo "dist"
$artifacts = @('Cylearun-Portable-Win7-11-x64', 'Cylearun-Portable-Win7-11-x64.zip',
    'Cylearun-Portable-Win7-11-x86.zip', 'CylearunSetup-Win7-11.exe', 'SHA256SUMS.txt')
# A clean CI checkout still writes the paths used by release.yml. Never wipe other local builds.
if ($artifacts | Where-Object { Test-Path -LiteralPath (Join-Path $distDir $_) }) {
    $distDir = Join-Path $distDir ("release-" + (Get-Date -Format yyyyMMdd-HHmmss) + "-" + [Guid]::NewGuid().ToString('N').Substring(0,8))
}
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
$stage = New-Item -ItemType Directory -Path (Join-Path $distDir (".stage-" + [Guid]::NewGuid().ToString("N")))
$pubX64 = Join-Path $distDir "Cylearun-Portable-Win7-11-x64"
$portableX64Zip = Join-Path $distDir "Cylearun-Portable-Win7-11-x64.zip"
$pubX86Stage = Join-Path $stage.FullName "_stage_x86"
$portableX86Zip = Join-Path $distDir "Cylearun-Portable-Win7-11-x86.zip"
$installerOut = Join-Path $stage.FullName "_installer_stage"

# The portable PDBs and the PE debug directory can contain the RD's local profile path.
# Keep regular Debug/Release builds unchanged and omit symbols only from distribution builds.
$distributionProps = @('-c', 'Distribution', '-p:DebugSymbols=false', '-p:DebugType=None',
                       '-p:Optimize=true', '-p:CylearunUpdateChannel=')
function Assert-PortablePayload([string]$Folder) {
    foreach ($name in 'Cylearun.Launcher.exe','Cylearun.Launcher.dll','Cylearun.Core.dll','coreclr.dll','PresentationFramework.dll') {
        if (-not [IO.File]::Exists((Join-Path $Folder $name))) { throw "Missing launcher file: $name" }
    }
    foreach ($item in Get-ChildItem -LiteralPath $Folder -Recurse -Force) {
        $relative = $item.FullName.Substring($Folder.Length + 1)
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $relative -match '^(Game|userdata|Updater)(\\|$)|^Cylearun\.(Diagnostics|Support|Updater)\.|\.(pdb|log)$' -or
            ($relative -match '\.map$' -and $relative -notmatch '^Assets\\DefaultMaps\\[^\\]+\.map$')) {
            throw "Unexpected launcher file: $relative"
        }
    }
    Assert-DistributionAssemblies $Folder
}

Write-Host "=== 1/4 Publishing Win7-11 x64 self-contained portable folder ===" -ForegroundColor Cyan
dotnet publish $launcherProj -r win-x64 --self-contained true -p:PublishReadyToRun=false @versionProps @distributionProps -o $pubX64
if ($LASTEXITCODE -ne 0) { throw "win-x64 publish failed" }
Assert-PortablePayload $pubX64
Compress-Archive -Path "$pubX64\*" -DestinationPath $portableX64Zip -CompressionLevel Optimal

Write-Host "=== 2/4 Publishing Win7-11 x86 universal self-contained build ===" -ForegroundColor Cyan
dotnet publish $launcherProj -r win-x86 --self-contained true -p:PublishReadyToRun=false @versionProps @distributionProps -o $pubX86Stage
if ($LASTEXITCODE -ne 0) { throw "win-x86 publish failed" }
Assert-PortablePayload $pubX86Stage

Write-Host "=== 3/4 Compressing universal x86 payload zip ===" -ForegroundColor Cyan
Compress-Archive -Path "$pubX86Stage\*" -DestinationPath $portableX86Zip -CompressionLevel Optimal

Write-Host "=== 4/4 Building single-file one-click installer CylearunSetup-Win7-11.exe ===" -ForegroundColor Cyan
dotnet publish $installerProj -r win-x86 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true "-p:InstallerPayload=$portableX86Zip" @versionProps @distributionProps -o $installerOut
if ($LASTEXITCODE -ne 0) { throw "Installer publish failed" }

Copy-Item (Join-Path $installerOut "CylearunSetup.exe") (Join-Path $distDir "CylearunSetup-Win7-11.exe") -Force

if ($stage.Parent.FullName -eq [IO.Path]::GetFullPath($distDir) -and $stage.Name -match '^\.stage-[a-f0-9]{32}$') {
    Remove-Item -LiteralPath $stage.FullName -Recurse -Force
}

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

Write-Host "=== Release Build Complete: $distDir ===" -ForegroundColor Green
Get-ChildItem $distDir | Select-Object Name, Length
