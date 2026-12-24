<#
.SYNOPSIS
    Builds a launcher ZIP and a separate first-install folder with its own updater.
    ChannelFile contains only the HTTPS catalog URL and the base64 SPKI public key.
    Requires PowerShell 7.2 or newer. Does not publish files or sign anything.
#>
param(
    [Parameter(Mandatory)][ValidateSet('win-x86','win-x64')][string]$Runtime,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')][string]$Version,
    [Parameter(Mandatory)][string]$ChannelFile
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$channel = [IO.File]::ReadAllLines((Resolve-Path -LiteralPath $ChannelFile).Path)
if ($channel.Length -ne 2) { throw 'Expected exactly two lines: HTTPS URL, base64 public key.' }
$url = [Uri]::new($channel[0], [UriKind]::Absolute)
if ($url.Scheme -ne 'https' -or $url.UserInfo -or $url.Fragment) { throw 'Invalid catalog URL' }
$rsa = [Security.Cryptography.RSA]::Create()
try {
    $bytes = [Convert]::FromBase64String($channel[1])
    $consumed = 0
    $rsa.ImportSubjectPublicKeyInfo($bytes, [ref]$consumed)
    if ($consumed -ne $bytes.Length -or $rsa.KeySize -lt 2048) { throw 'Invalid RSA public key' }
} finally { $rsa.Dispose() }

$id = [guid]::NewGuid().ToString('N').Substring(0,10)
$batch = (New-Item -ItemType Directory -Path (Join-Path $repo "dist\Updates-$Runtime-$Version-$id")).FullName
$pin = Join-Path $batch 'channel.txt'
[IO.File]::WriteAllLines($pin, $channel, [Text.UTF8Encoding]::new($false))
$client = Join-Path $batch 'Client'
$archive = Join-Path $batch "Launcher-$Runtime-$Version.zip"

# A separate configuration keeps the channel out of normal local and unsigned release builds.
function Publish-UpdateProgram([string]$Name, [string]$Destination) {
    $project = Join-Path $repo "src\$Name\$Name.csproj"
    dotnet publish $project -c "Channel$id" -r $Runtime --self-contained true `
        "-p:CylearunUpdateChannel=$pin" "-p:Version=$Version" -p:PublishReadyToRun=false `
        -p:DebugSymbols=false -p:DebugType=None -p:Optimize=true -o $Destination
    if ($LASTEXITCODE -ne 0) { throw "Failed to build $Name" }
}
Publish-UpdateProgram 'Cylearun.Launcher' $client
[IO.Compression.ZipFile]::CreateFromDirectory($client, $archive, [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
Publish-UpdateProgram 'Cylearun.Updater' (Join-Path $client 'Updater')
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Output "Bytes=$((Get-Item -LiteralPath $archive).Length)"
Write-Output "Sha256='$hash'"
Write-Output $batch
