#Requires -Version 7.2
# Shared signer for developer and both player catalogs. Only the rehearsal supplies an in-memory test key.
[CmdletBinding(DefaultParameterSetName='Environment')]
param(
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$Directory,
    [ValidateSet('developer','player')][string]$Channel = 'developer',
    [ValidateSet('win-x64','win-x86')][string]$Runtime = 'win-x64',
    [Parameter(ParameterSetName='Local',Mandatory)][switch]$LocalKey,
    [Parameter(ParameterSetName='Trial',Mandatory)][Security.Cryptography.RSA]$TrialKey,
    [Parameter(ParameterSetName='Trial',Mandatory)][string]$TrialPin,
    [Parameter(ParameterSetName='Trial',Mandatory)][string[]]$TrialTags,
    [long]$Revision = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/check_distribution.ps1"
. "$PSScriptRoot/release_version.ps1"
if (!$Tag.StartsWith('v',[StringComparison]::Ordinal) -or $Revision -le 0) { throw 'Invalid tag or revision' }
$version = $Tag.Substring(1)
$parsed = ConvertTo-ReleaseVersion $version
$Directory = (Resolve-Path -LiteralPath $Directory).Path
$pin = Get-DistributionPin $Channel $Runtime $TrialPin
$public = [IO.File]::ReadAllLines($pin)[1]
if ($Channel -ceq 'developer') {
    $asset = "Developer-$Runtime"
    $client = "$Directory/Client"
} else {
    if ($parsed.PreReleaseLabel) { throw 'Only stable player catalogs can be signed' }
    $asset = "Player-$Runtime"
    $client = "$Directory/Cylearun-Portable-Win7-11-$($Runtime.Substring(4))"
    if ($TrialKey) { $client = "$Directory/Client" }
}
$package = "$Directory/$asset.zip"
$catalog = "$Directory/$asset.signed"
if (Test-Path -LiteralPath $catalog) { throw 'Catalog already exists' }
Assert-DistributionAssemblies $client $Channel $Runtime $version $pin

# Sign only the exact tree which passed the distribution gate.
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($file in Get-ChildItem -LiteralPath $client -File -Recurse -Force) {
        $name = [IO.Path]::GetRelativePath($client,$file.FullName).Replace('\','/')
        $expected.Add($name,$file.FullName)
    }
    foreach ($entry in $zip.Entries) {
        $name = $entry.FullName
        if (!$expected.ContainsKey($name)) { throw "Unlisted ZIP file $name" }
        $stream = $entry.Open()
        try { $digest = (Get-FileHash -InputStream $stream).Hash }
        finally { $stream.Dispose() }
        if ($digest -ne (Get-FileHash -LiteralPath $expected[$name]).Hash) { throw "Changed file $name" }
        $null = $expected.Remove($name)
    }
    if ($expected.Count) { throw 'Not all published files are archived' }
} finally { $zip.Dispose() }

$tags = if ($TrialKey) { $TrialTags } else { Get-ReleaseTags }
$from = @(Get-SourceVersions $version $Channel $tags)
if (!$from.Count) { throw 'No eligible source versions found. Fetch the release tags.' }
$values = ($from | ForEach-Object { '"'+$_+'"' }) -join ', '
$bytes = (Get-Item -LiteralPath $package).Length
$hash = (Get-FileHash -LiteralPath $package).Hash.ToLowerInvariant()
$toml = @"
Channel = "$Channel"
Revision = $Revision
Platform = "$Runtime"

[Launcher]
Version = "$version"
From = [$values]
Required = false
Url = "https://github.com/Cylearun-starforge/Cylearun-Client/releases/download/$Tag/$asset.zip"
Bytes = $bytes
Sha256 = "$hash"
"@
$data = [Text.Encoding]::UTF8.GetBytes($toml.Replace("`r`n","`n")+"`n")
$rsa = $TrialKey
$raw = $null
try {
    if (!$TrialKey) {
        $rsa = [Security.Cryptography.RSA]::Create()
        if ($LocalKey) {
            $path = Join-Path $env:LOCALAPPDATA 'Cylearun/DeveloperRelease/launcher-key.dpapi'
            $raw = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($path),$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
        } else {
            if (!$env:DEVELOPER_RELEASE_PKCS8) { throw 'Missing release environment signing key' }
            $raw = [Convert]::FromBase64String($env:DEVELOPER_RELEASE_PKCS8)
        }
        $n = 0
        $rsa.ImportPkcs8PrivateKey($raw,[ref]$n)
        if ($n -ne $raw.Length) { throw 'Invalid release key' }
    }
    if ([Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()) -cne $public) { throw 'Signing key does not match the channel' }
    $sig = $rsa.SignData($data,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $signed = [Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String($sig)+"`n")+$data
    if ($signed.Length -gt 131072) { throw 'Catalog too large' }
    [IO.File]::WriteAllBytes($catalog,$signed)
} finally {
    if ($raw) { [Array]::Clear($raw,0,$raw.Length) }
    if (!$TrialKey) { $rsa.Dispose() }
}
Write-Output "$asset $version, $bytes bytes, SHA256 $hash"
