#Requires -Version 7.2
param([string]$Version = '0.5.0', [string]$Destination)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$Version = $Version -creplace '^v',''
if (!$Destination) {
    $Destination = "$repo/dist"
    if (Test-Path -LiteralPath $Destination) { $Destination += "/release-$([IO.Path]::GetRandomFileName())" }
}
$batch = (New-Item -ItemType Directory -Path $Destination).FullName
$setup = 'CylearunSetup-Win7-11.exe'
$targets = @($setup)
foreach ($arch in 'x64','x86') {
    $stage = "$batch/stage-$arch"
    & "$PSScriptRoot/build_update_client.ps1" -Runtime "win-$arch" -Version $Version -Destination $stage
    $portable = "Cylearun-Portable-Win7-11-$arch"
    $asset = "Player-win-$arch.zip"
    Move-Item -LiteralPath "$stage/Client" -Destination "$batch/$portable"
    Move-Item -LiteralPath "$stage/$asset" -Destination $batch
    Copy-Item -LiteralPath "$batch/$asset" -Destination "$batch/$portable.zip"
    [IO.Directory]::Delete($stage)
    $targets += $asset,"$portable.zip"
}
# Preserve the x86 launcher installer. No private game files are in the portable payload.
$installer = "$repo/src/Cylearun.Installer/Cylearun.Installer.csproj"
dotnet publish $installer -c Distribution -r win-x86 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    "-p:InstallerPayload=$batch/Player-win-x86.zip" "-p:Version=$Version" -p:Optimize=true `
    -p:DebugSymbols=false -p:DebugType=None -o "$batch/installer"
if ($LASTEXITCODE) { throw 'Installer publish failed' }
Move-Item -LiteralPath "$batch/installer/CylearunSetup.exe" -Destination "$batch/$setup"
Remove-Item -LiteralPath "$batch/installer" -Recurse -Force
$lines = foreach ($name in $targets) {
    $hash = (Get-FileHash -LiteralPath "$batch/$name").Hash.ToLowerInvariant()
    "$hash  $name"
}
[IO.File]::WriteAllLines("$batch/SHA256SUMS.txt", $lines)
Write-Output $batch
