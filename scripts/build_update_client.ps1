#Requires -Version 7.2
# Publish one complete flat client. ChannelFile is only needed for offline rehearsals.
param(
    [Parameter(Mandatory)][ValidateSet('win-x86','win-x64')][string]$Runtime,
    [Parameter(Mandatory)][string]$Version,
    [ValidateSet('player','developer')][string]$Channel = 'player',
    [string]$ChannelFile,
    [string]$Destination
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/check_distribution.ps1"
. "$PSScriptRoot/release_version.ps1"
$repo = Split-Path -Parent $PSScriptRoot
$parsed = ConvertTo-ReleaseVersion $Version
$pin = Get-DistributionPin $Channel $Runtime $ChannelFile
if ($Channel -eq 'player') {
    if ($parsed.PreReleaseLabel) { throw 'Player builds require a stable version' }
    $configuration = 'Distribution'
    $asset = "Player-$Runtime"
} else {
    $configuration = 'Developer'
    $asset = "Developer-$Runtime"
}
if (!$Destination) { $Destination = "$repo/dist/$asset-$Version-$([IO.Path]::GetRandomFileName())" }
$batch = (New-Item -ItemType Directory -Path $Destination).FullName
$client = Join-Path $batch 'Client'
# A new resource input prevents incremental builds from reusing another pin for this version.
$resource = Join-Path $batch 'channel.txt'
[IO.File]::WriteAllBytes($resource, [IO.File]::ReadAllBytes($pin))
foreach ($program in 'Launcher','Updater','Support') {
    $project = "$repo/src/Cylearun.$program/Cylearun.$program.csproj"
    dotnet publish $project -c $configuration -r $Runtime --self-contained true `
        "-p:IntermediateOutputPath=obj/Channel-$Runtime/$configuration/" "-p:BaseOutputPath=bin/Channel-$Runtime/" `
        "-p:CylearunUpdateChannel=$resource" "-p:Version=$Version" -p:PublishReadyToRun=false `
        -p:DebugSymbols=false -p:DebugType=None -p:Optimize=true -o $client
    if ($LASTEXITCODE) { throw "Failed to publish $program" }
}
Remove-Item -LiteralPath $resource
Assert-DistributionAssemblies $client $Channel $Runtime $Version $pin
[IO.Compression.ZipFile]::CreateFromDirectory($client, "$batch/$asset.zip", [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
Write-Output $batch
