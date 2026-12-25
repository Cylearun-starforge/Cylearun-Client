#Requires -Version 7.2
# Mutate only a disposable copy. Both inputs must be real published clients.
param([Parameter(Mandatory)][string]$Player, [Parameter(Mandatory)][string]$Developer)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/check_distribution.ps1"
Assert-DistributionAssemblies $Player player win-x64
Assert-DistributionAssemblies $Developer developer win-x64
$work = Join-Path (Split-Path -Parent $PSScriptRoot) ".scratch/gate-$([IO.Path]::GetRandomFileName())"
function Assert-Rejected([string]$Pattern) {
    try { Assert-DistributionAssemblies $work player win-x64 }
    catch {
        if ($_.Exception.Message -notmatch $Pattern) { throw }
        return
    }
    throw "Expected distribution failure: $Pattern"
}
try {
    Copy-Item -LiteralPath $Player -Destination $work -Recurse
    foreach ($name in 'test.pdb','test.log','Cylearun.Diagnostics.dll','Updater','gamemd.exe','settings.toml','Syringe.dll') {
        $type = if ($name -eq 'Updater') { 'Directory' } else { 'File' }
        $null = New-Item -ItemType $type -Path "$work/$name"
        Assert-Rejected 'Unexpected payload'
        Remove-Item -LiteralPath "$work/$name"
    }
    Copy-Item -LiteralPath "$Developer/Cylearun.Core.dll" -Destination $work -Force
    Assert-Rejected 'Wrong update pin'
    Copy-Item -LiteralPath "$Player/Cylearun.Core.dll" -Destination $work -Force
    Copy-Item -LiteralPath "$Developer/Cylearun.Launcher.dll" -Destination $work -Force
    Assert-Rejected 'Unexpected Cylearun.Diagnostics dependency'
    Copy-Item -LiteralPath "$Player/Cylearun.Launcher.dll" -Destination $work -Force
    foreach ($encoding in [Text.Encoding]::UTF8,[Text.Encoding]::Unicode) {
        $file = "$work/Cylearun.Support.dll"
        [IO.File]::AppendAllText($file, "$PSScriptRoot/source.cs", $encoding)
        Assert-Rejected 'Local build path'
        Copy-Item -LiteralPath "$Player/Cylearun.Support.dll" -Destination $work -Force
    }
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
'Published client negative checks passed.'
