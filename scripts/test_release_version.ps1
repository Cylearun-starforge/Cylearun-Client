#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/release_version.ps1"
$tags = 'v0.4.0','v0.5.0-dev.1','v0.5.0-dev.9','v0.5.0-dev.10','v0.0.0-developer-channel','v0.3.0-preview.1'
$main = 'refs/heads/main'
$branch = 'refs/heads/playtest'
foreach ($target in '0.5.0','0.6.0') {
    $history = if ($target -eq '0.5.0') { @('v0.4.0') } else { $tags + 'v0.5.0' }
    if ((Get-ReleaseRoute "v$target-dev.1" $branch $history) -ne 'developer') { throw 'Rejected first dev.1' }
    try { $null = Get-ReleaseRoute "v$target-dev.7" $branch $history } catch { continue }
    throw "Skipped initial dev.1 for $target"
}
if ((Get-ReleaseRoute v0.5.0-dev.11 $branch $tags) -cne 'developer' -or
    (Get-ReleaseRoute v0.5.0 $main $tags) -cne 'stable' -or
    (Get-ReleaseRoute v0.6.0-dev.1 $branch ($tags + 'v0.5.0')) -cne 'developer') { throw 'Wrong release route' }
if ((Get-ReleaseRoute v0.5.0-dev.10000000000 $branch @('v0.5.0-dev.9999999999')) -cne 'developer') {
    throw 'SemVer sequence was truncated to a machine integer'
}
foreach ($invalid in 'v0.5.0-dev.10','v0.5.0-dev.8','v0.5.0-dev.0','v0.5.0-dev.01','v0.5.0-dev.3+foo','v0.05.0','v0.5.0','V0.6.0-dev.1') {
    try { $null = Get-ReleaseRoute $invalid $branch $tags } catch { continue }
    throw "Accepted invalid dispatch: $invalid"
}
$from = Get-SourceVersions 0.5.0-dev.10 developer $tags
if (($from -join ',') -cne '0.3.0-dev.1,0.4.0,0.5.0-dev.1,0.5.0-dev.9') { throw "Wrong prerelease sources: $from" }
$from = Get-SourceVersions 0.5.0 developer $tags
if (($from -join ',') -cne '0.3.0-dev.1,0.4.0,0.5.0-dev.1,0.5.0-dev.9,0.5.0-dev.10') { throw "Wrong stable sources: $from" }
$from = Get-SourceVersions 0.5.0 player $tags
if (($from -join ',') -cne '0.4.0') { throw "Wrong player sources: $from" }
'Version, route and channel history checks passed.'
