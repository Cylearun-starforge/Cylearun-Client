#Requires -Version 7.2
# Signs a verified Developer launcher for a stable GitHub Release. No network calls.
[CmdletBinding(DefaultParameterSetName='Environment')]
param(
    [Parameter(Mandatory)][ValidatePattern('^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')][string]$Tag,
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(ParameterSetName='Local',Mandatory)][switch]$LocalKey,
    [long]$Revision=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
)
$ErrorActionPreference='Stop'
if (!$Tag.StartsWith('v',[StringComparison]::Ordinal)) { throw 'Release tags must start with lowercase v' }
$version=$Tag.Substring(1)
if ([version]$version -lt [version]'0.3.0' -or $Revision -le 0) { throw 'Invalid release version or revision' }
$package=Join-Path $Directory 'Developer-win-x64.zip'
$catalog=Join-Path $Directory 'Developer-win-x64.signed'
if (Test-Path -LiteralPath $catalog) { throw 'Catalog already exists' }
$public=[IO.File]::ReadAllLines((Join-Path $PSScriptRoot 'developer-channel.txt'))[1]
$client=Join-Path $Directory 'Client'
$actual=[Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $client 'Cylearun.Launcher.dll')).ProductVersion.Split('+')[0]
if ($actual -cne $version) { throw 'Tag does not match the published client' }

# Only sign the exact files from this build, before an initial install receives any user content.
$zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $package).Path)
try {
    $expected=@{}
    foreach($file in Get-ChildItem -LiteralPath $client -File -Recurse -Force) {
        $name=[IO.Path]::GetRelativePath((Resolve-Path -LiteralPath $client).Path,$file.FullName).Replace('\','/')
        if ($name -like 'Updater/*') { continue }
        if ($name -match '^(?!(Assets|runtimes|en|zh-Hans)/)[^/]+/|\.(pdb|log|key|pem|pfx|dpapi|sav)$') { throw "Unexpected file $name" }
        $expected[$name]=$file
    }
    foreach($required in 'Cylearun.Launcher.exe','Cylearun.Diagnostics.dll','Cylearun.Core.dll') {
        if (!$expected.ContainsKey($required)) { throw "Missing $required" }
    }
    foreach($entry in $zip.Entries) {
        if ($entry.Name -eq '' -and $entry.Length -eq 0) { continue }
        $name=$entry.FullName
        if (!$expected.ContainsKey($name)) { throw "Unlisted ZIP file $name" }
        $stream=$entry.Open()
        try { $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        if ($digest -ne (Get-FileHash -LiteralPath $expected[$name].FullName).Hash) { throw "Changed file $name" }
        $expected.Remove($name)
    }
    if ($expected.Count) { throw 'Not all published files are archived' }
} finally { $zip.Dispose() }

$tags=@(git -C (Split-Path -Parent $PSScriptRoot) tag -l 'v*')
if ($LASTEXITCODE) { throw 'Could not enumerate past releases' }
$from=@('0.3.0-dev.1')
foreach($old in $tags) {
    if ($old -cmatch '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -and [version]$old.Substring(1) -lt [version]$version) {
        $from+=$old.Substring(1)
    }
}
$values=($from|Sort-Object -Unique|ForEach-Object { '"'+$_+'"' }) -join ', '
$bytes=(Get-Item -LiteralPath $package).Length
$hash=(Get-FileHash -LiteralPath $package).Hash.ToLowerInvariant()
$toml=@"
Revision = $Revision
Platform = "win-x64"

[Launcher]
Version = "$version"
From = [$values]
Required = false
Url = "https://github.com/Cylearun-starforge/Cylearun-Client/releases/download/$Tag/Developer-win-x64.zip"
Bytes = $bytes
Sha256 = "$hash"
"@
$data=[Text.Encoding]::UTF8.GetBytes($toml.Replace("`r`n","`n")+"`n")
$rsa=[Security.Cryptography.RSA]::Create()
$raw=$null
try {
    if ($LocalKey) {
        $path=Join-Path $env:LOCALAPPDATA 'Cylearun/DeveloperRelease/launcher-key.dpapi'
        $raw=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($path),$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
    } else {
        if (!$env:DEVELOPER_RELEASE_PKCS8) { throw 'Missing release environment signing key' }
        $raw=[Convert]::FromBase64String($env:DEVELOPER_RELEASE_PKCS8)
    }
    $n=0
    $rsa.ImportPkcs8PrivateKey($raw,[ref]$n)
    if ($n -ne $raw.Length -or [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()) -cne $public) {
        throw 'Signing key does not match the pinned Developer channel'
    }
    $sig=$rsa.SignData($data,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $signed=[Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String($sig)+"`n")+$data
    if ($signed.Length -gt 131072) { throw 'Catalog too large' }
    [IO.File]::WriteAllBytes($catalog,$signed)
} finally {
    if ($raw) { [Array]::Clear($raw,0,$raw.Length) }
    $rsa.Dispose()
}
Write-Output "Developer $version, $bytes bytes, SHA256 $hash"
