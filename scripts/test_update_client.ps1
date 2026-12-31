#Requires -Version 7.2
# With a signed release, exercise that exact artifact. Otherwise build a local chain with an ephemeral key.
param(
    [ValidateSet('player','developer')][string]$Channel = 'player',
    [ValidateSet('win-x64','win-x86')][string]$Runtime = 'win-x64',
    [string]$Baseline, [string]$Release,
    [switch]$AllowLegacyCatalog,
    [switch]$ExerciseInterruption # Kept for old invocations. Recovery is always tested.
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/check_distribution.ps1"
if (Get-Process -Name gamemd,gamemd-spawn,Syringe -ErrorAction SilentlyContinue) { throw 'Exit existing games first' }
$repo = Split-Path -Parent $PSScriptRoot
$root = (New-Item -ItemType Directory -Path "$repo/.scratch/trial-$([IO.Path]::GetRandomFileName())").FullName
$pin = Get-DistributionPin $Channel $Runtime
$developer = $Channel -eq 'developer'
$asset = if ($developer) { 'Developer-win-x64' } else { "Player-$Runtime" }
if ($Release) {
    if (!$Baseline) { throw 'Specify the baseline build directory' }
    $Baseline = (Resolve-Path -LiteralPath $Baseline).Path
    $targets = @((Resolve-Path -LiteralPath $Release).Path)
} else {
    if ($Baseline) { throw 'Specify the signed release directory' }
    $rsa = [Security.Cryptography.RSA]::Create(2048)
    try {
        $url = [IO.File]::ReadAllLines($pin)[0]
        $pin = "$root/channel.txt"
        [IO.File]::WriteAllText($pin, "$url`n$([Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()))`n")
        $versions = if ($developer) { '0.5.0-dev.1','0.5.0-dev.2','0.5.0' } else { '0.5.0','0.5.1' }
        $Baseline = "$root/$($versions[0])"
        $targets = @()
        $tags = @()
        foreach ($version in $versions) {
            $folder = "$root/$version"
            & "$PSScriptRoot/build_update_client.ps1" -Channel $Channel -Runtime $Runtime -Version $version -ChannelFile $pin -Destination $folder
            if ($tags.Count) {
                & "$PSScriptRoot/sign_developer.ps1" -Channel $Channel -Runtime $Runtime -Tag "v$version" -Directory $folder `
                    -TrialKey $rsa -TrialPin $pin -TrialTags $tags
                $targets += $folder
            }
            $tags += "v$version"
        }
    } finally { $rsa.Dispose() }
}
$source = "$Baseline/Client"
Assert-DistributionAssemblies $source $Channel $Runtime -ChannelFile $pin
# The probe must share the target bitness to use the actual ForDistribution and PE validation paths.
dotnet publish "$PSScriptRoot/UpdateRehearsal" -c Release -r $Runtime --self-contained true `
    "-p:IntermediateOutputPath=$root/obj/" "-p:OutputPath=$root/bin/" "-p:ClientPath=$source" -o "$root/probe"
if ($LASTEXITCODE) { throw 'Cannot build rehearsal controller' }
if ((Get-FileHash "$source/Cylearun.Core.dll").Hash -ne (Get-FileHash "$root/probe/Cylearun.Core.dll").Hash) {
    throw 'Controller did not load the baseline Core'
}
foreach ($mode in 'install','interrupt','fallback') {
    $client = "$root/$mode/Client"
    [IO.Directory]::CreateDirectory("$root/$mode") | Out-Null
    Copy-Item -LiteralPath $source -Destination $client -Recurse
    foreach ($target in $targets) {
        $payload = if ($developer -or !$Release) { "$target/Client" } else { "$target/Cylearun-Portable-Win7-11-$($Runtime.Substring(4))" }
        # A release gate must fail if the signer drops the entire index. Only historical fixtures may opt out.
        $transport = 'indexed'
        if (!(Select-String -LiteralPath "$target/$asset.signed" -Pattern '^# CYFILE1 ' -Quiet)) {
            if (!$Release -or !$AllowLegacyCatalog) { throw "Missing signed file index for $asset" }
            $transport = 'legacy'
        }
        if ($mode -eq 'fallback' -and $transport -eq 'legacy') { continue }
        & "$root/probe/UpdateRehearsal.exe" $mode $client "$target/$asset" $payload $transport
        if ($LASTEXITCODE) { throw "Rehearsal failed: $asset $mode ($root)" }
    }
}
Remove-Item -LiteralPath $root -Recurse -Force
