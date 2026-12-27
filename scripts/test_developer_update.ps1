#Requires -Version 7.2
param([string]$Baseline, [string]$Release)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot/test_update_client.ps1" -Channel developer -Runtime win-x64 -Baseline $Baseline -Release $Release
