#Requires -Version 7.2
param([string]$Version = '0.5.0-dev.1', [string]$Destination)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/build_update_client.ps1" -Channel developer -Runtime win-x64 -Version $Version -Destination $Destination
