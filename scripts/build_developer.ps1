#Requires -Version 7.2
<#
.SYNOPSIS
    Build an optimized MOD author launcher, its first-install updater and a launcher-only update.
    Never reads a game installation or signing key.
#>
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string]$Version='0.3.0-dev.1',
    [string]$Destination
)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
if (!$Destination) { $Destination=Join-Path $repo "dist/Developer-$Version-$([guid]::NewGuid().ToString('N').Substring(0,8))" }
$batch=(New-Item -ItemType Directory -Path $Destination).FullName
$pin=Join-Path $PSScriptRoot 'developer-channel.txt'
$lines=[IO.File]::ReadAllLines($pin)
if ($lines.Length -ne 2 -or $lines[0] -cne 'https://github.com/Cylearun-starforge/Cylearun-Client/releases/latest/download/Developer-win-x64.signed') { throw 'Unexpected Developer channel' }
if ([Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($pin)) -cne ($lines -join "`n")+"`n") {
    throw 'The pinned channel must be UTF-8 without BOM, two LF-terminated lines'
}
$key=[Security.Cryptography.RSA]::Create()
try {
    $der=[Convert]::FromBase64String($lines[1])
    $consumed=0
    $key.ImportSubjectPublicKeyInfo($der,[ref]$consumed)
    if ($consumed -ne $der.Length -or $key.KeySize -lt 2048) { throw 'Invalid Developer public key' }
} finally { $key.Dispose() }

function Publish-DeveloperComponent([string]$Name,[string]$Folder) {
    $project=Join-Path $repo "src/$Name/$Name.csproj"
    dotnet publish $project -c Developer -r win-x64 --self-contained true "-p:Version=$Version" `
        "-p:CylearunUpdateChannel=$pin" -p:PublishReadyToRun=false -p:DebugSymbols=false -p:DebugType=None -p:Optimize=true -o $Folder
    if ($LASTEXITCODE) { throw "Failed to publish $Name" }
    foreach ($file in @("$Name.exe","$Name.dll",'Cylearun.Core.dll','coreclr.dll','PresentationFramework.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $Folder $file) -PathType Leaf)) { throw "Missing $file" }
    }
    foreach ($file in Get-ChildItem -LiteralPath $Folder -Recurse -Force) {
        $rel=[IO.Path]::GetRelativePath($Folder,$file.FullName)
        if ($rel -match '^(?!(Assets|runtimes|en|zh-Hans)[\\/])[^\\/]+[\\/]|\.(pdb|log|suo|dpapi|pfx|pem|key|sav)$|(^|[\\/])\.git([\\/]|$)') { throw "Unexpected payload $rel" }
    }
    $core=Join-Path $Folder 'Cylearun.Core.dll'
    # Verify the pin from the actual published image, not the MSBuild property.
    $pe=[Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($core))
    try {
        $metadata=[Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $found=$false
        foreach($handle in $metadata.ManifestResources) {
            $resource=$metadata.GetManifestResource($handle)
            if ($metadata.GetString($resource.Name) -cne 'Cylearun.UpdateChannel') { continue }
            $rva=$pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress+[int]$resource.Offset
            $block=$pe.GetSectionData($rva)
            $length=[BitConverter]::ToInt32([byte[]]$block.GetContent(0,4),0)
            $actual=[Text.Encoding]::UTF8.GetString([byte[]]$block.GetContent(4,$length))
            $found=$actual -ceq [IO.File]::ReadAllText($pin)
        }
        if (!$found) { throw "Wrong or missing update pin for $Name" }
    } finally { $pe.Dispose() }
}
$client=Join-Path $batch 'Client'
Publish-DeveloperComponent 'Cylearun.Launcher' $client
if (!(Test-Path -LiteralPath (Join-Path $client 'Cylearun.Diagnostics.dll'))) { throw 'Missing MOD author diagnostics' }
$package=Join-Path $batch 'Developer-win-x64.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($client,$package,[IO.Compression.CompressionLevel]::Optimal,$false,[Text.Encoding]::UTF8)
Publish-DeveloperComponent 'Cylearun.Updater' (Join-Path $client 'Updater')
Write-Output $batch
