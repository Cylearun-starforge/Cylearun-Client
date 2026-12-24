#Requires -Version 7.2
# Run from a fresh x64 pwsh. Reads the pinned channel from the published updater itself.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Baseline,[Parameter(Mandatory)][string]$Release)
$ErrorActionPreference='Stop'
$base=(Resolve-Path (Join-Path $Baseline 'Client')).Path
$next=(Resolve-Path $Release).Path
$repo=Split-Path $PSScriptRoot -Parent
$trial=(New-Item -ItemType Directory -Path "$repo/.scratch/developer-install-$([Guid]::NewGuid().ToString('N').Substring(0,10))").FullName
foreach($name in '.updates','Game','userdata','Updater') {
    [IO.Directory]::CreateDirectory((Join-Path $trial $name))|Out-Null
}
foreach($name in 'Game/version','userdata/settings.toml','Updater/keep.txt') {
    [IO.File]::WriteAllText((Join-Path $trial $name),'Keep me')
}
# Only the launcher version and its diagnostics DLL need to exist before a full update.
foreach($file in 'Cylearun.Launcher.dll','Cylearun.Diagnostics.dll') {
    Copy-Item -LiteralPath "$base/$file" -Destination $trial
}
$null=[Reflection.Assembly]::LoadFrom("$base/Updater/Tomlyn.dll")
$null=[Reflection.Assembly]::LoadFrom("$base/Updater/Cylearun.Core.dll")
$http=[Net.Http.HttpClient]::new()
try {
    $service=[Cylearun.Core.Services.ComponentUpdateService]::ForDistribution($trial,$http)
    if (!$service.IsDeveloperChannel) { throw 'Unpinned Developer channel' }
    $catalog="$trial/.updates/catalog.signed"
    $bytes=[IO.File]::ReadAllBytes("$next/Developer-win-x64.signed")
    [IO.File]::WriteAllBytes($catalog,($bytes+[byte]32))
    $rejected=$false
    try { $null=$service.ReadCached() } catch [IO.InvalidDataException] { $rejected=$true }
    if (!$rejected) { throw 'Modified catalog was accepted' }
    [IO.File]::WriteAllBytes($catalog,$bytes)
    $signed=$service.ReadCached()
    $old=$service.ReadInstalled().Launcher
    $offers=$signed.ForVersions($old,'')
    if ($offers.Count -ne 1 -or $offers[0].Component -ne 'Launcher') { throw 'Unexpected offers' }
    $offer=$offers[0]
    $path=$service.PackagePath($offer.Component)
    Copy-Item -LiteralPath "$next/Developer-win-x64.zip" -Destination $path
    $service.InstallCached($offer.Component,$signed.Revision)
    if ($service.ReadInstalled().Launcher -cne $offer.Version) { throw 'Wrong installed version' }
    foreach ($file in 'Cylearun.Diagnostics.dll','Cylearun.Core.dll','Cylearun.Launcher.exe') {
        if ((Get-FileHash -LiteralPath "$trial/$file").Hash -ne (Get-FileHash -LiteralPath "$next/Client/$file").Hash) { throw "Missing or wrong $file" }
    }
    foreach($name in 'Game/version','userdata/settings.toml','Updater/keep.txt') {
        if ([IO.File]::ReadAllText("$trial/$name") -cne 'Keep me') { throw "Modified protected file $name" }
    }
    Write-Output "$old -> $($offer.Version) verified. Diagnostics replaced. Game, userdata and Updater preserved."
} finally { $http.Dispose() }
