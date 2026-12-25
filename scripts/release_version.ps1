#Requires -Version 7.2
# Only these two SemVer forms are accepted by the pinned client and release workflow.
function ConvertTo-ReleaseVersion([string]$Version, [switch]$IgnoreUnrelated) {
    if ($Version.Length -gt 96 -or $Version -cnotmatch '\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-dev\.([1-9][0-9]*))?\z') {
        if ($IgnoreUnrelated) { return }
        throw "Invalid release version '$Version'"
    }
    # Match the client's 96-character limit without [semver]'s Int32 prerelease overflow.
    # Fixed-width digit fields sort numerically. Stable follows every dev.N of the same core.
    $sequence = [string]$Matches[4]
    $core = $Matches[1].PadLeft(96,'0') + $Matches[2].PadLeft(96,'0') + $Matches[3].PadLeft(96,'0')
    $suffix = if ($sequence) { '0' + $sequence.PadLeft(96,'0') } else { '1' }
    [pscustomobject]@{ Version = $Version; Target = $Version.Split('-')[0]; PreReleaseLabel = $sequence; SortKey = $core + $suffix }
}

function Get-ReleaseTags {
    $tags = git -C (Split-Path -Parent $PSScriptRoot) tag -l 'v*'
    if ($LASTEXITCODE) { throw 'Could not read release tags' }
    $tags
}

function Get-ReleaseHistory([string[]]$Tags) {
    foreach ($tag in $Tags) {
        if (!$tag.StartsWith('v',[StringComparison]::Ordinal)) { continue }
        ConvertTo-ReleaseVersion $tag.Substring(1) -IgnoreUnrelated
    }
}

function Get-ReleaseRoute([string]$Tag, [string]$Ref, [string[]]$Tags) {
    if (!$Tag.StartsWith('v',[StringComparison]::Ordinal)) { throw 'Use a lowercase v tag' }
    $next = ConvertTo-ReleaseVersion $Tag.Substring(1)
    # Both routes advance the same developer pointer, including stable releases.
    $started = $false
    foreach ($prior in Get-ReleaseHistory $Tags) {
        if ($prior.Target -ceq $next.Target -and $prior.PreReleaseLabel) { $started = $true }
        if ([string]::CompareOrdinal($next.SortKey,$prior.SortKey) -le 0) { throw "$Tag must be newer than v$($prior.Version)" }
    }
    if ($next.PreReleaseLabel) {
        if (!$started -and $next.PreReleaseLabel -cne '1') { throw 'A new development target starts at dev.1' }
        return 'developer'
    }
    if ($Ref -cne 'refs/heads/main') { throw 'Stable releases require main' }
    'stable'
}

function Get-SourceVersions([string]$Version, [string]$Channel, [string[]]$Tags) {
    $next = ConvertTo-ReleaseVersion $Version
    # The first internal build predated the public release tags.
    if ($Channel -eq 'developer') { $Tags += 'v0.3.0-dev.1' }
    Get-ReleaseHistory $Tags | Where-Object {
        [string]::CompareOrdinal($_.SortKey,$next.SortKey) -lt 0 -and ($Channel -eq 'developer' -or !$_.PreReleaseLabel)
    } | Sort-Object SortKey -Unique | ForEach-Object { $_.Version }
}
