#Requires -Version 7.2
# Read PE metadata without loading any application code. Standalone tools have no channel.
function Get-DistributionPin([string]$Channel, [string]$Runtime, [string]$ChannelFile) {
    $root = 'https://github.com/Cylearun-starforge/Cylearun-Client/releases'
    if ($Channel -ceq 'developer' -and $Runtime -ceq 'win-x64') {
        $url = "$root/download/v0.0.0-developer-channel/Developer-win-x64.signed"
        $file = 'developer-channel.txt'
    } elseif ($Channel -ceq 'player' -and $Runtime -cin 'win-x64','win-x86') {
        $url = "$root/latest/download/Player-$Runtime.signed"
        $file = "player-channel-$Runtime.txt"
    } else { throw "Unsupported channel or platform: $Channel $Runtime" }
    if (!$ChannelFile) { $ChannelFile = Join-Path $PSScriptRoot $file }
    $path = (Resolve-Path -LiteralPath $ChannelFile).Path
    $lines = [IO.File]::ReadAllLines($path)
    if ($lines.Count -ne 2 -or $lines[0] -cne $url -or
        [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($path)) -cne ($lines -join "`n")+"`n") {
        throw "Expected UTF-8 without BOM, two LF-terminated lines and $url"
    }
    $rsa = [Security.Cryptography.RSA]::Create()
    try {
        $der = [Convert]::FromBase64String($lines[1])
        $consumed = 0
        $rsa.ImportSubjectPublicKeyInfo($der, [ref]$consumed)
        if ($consumed -ne $der.Length -or $rsa.KeySize -lt 2048) { throw 'Invalid release public key' }
    } finally { $rsa.Dispose() }
    $path
}

function Assert-DistributionAssemblies([string]$Folder, [string]$Channel, [string]$Runtime, [string]$Version, [string]$ChannelFile) {
    $Folder = (Resolve-Path -LiteralPath $Folder).Path
    $developer = $Channel -ceq 'developer'
    $found = $false
    # Inspect raw byte strings so UTF-16 paths are detected at either byte alignment.
    $localPaths = foreach ($path in (Split-Path -Parent $PSScriptRoot), $env:USERPROFILE) {
        if (!$path) { continue }
        foreach ($prefix in $path, $path.Replace('\','/')) {
            foreach ($encoding in [Text.Encoding]::UTF8,[Text.Encoding]::Unicode) {
                [Text.Encoding]::Latin1.GetString($encoding.GetBytes($prefix))
            }
        }
    }
    if ($Channel) {
        $pin = Get-DistributionPin $Channel $Runtime $ChannelFile
        $required = @('Cylearun.Core.dll','coreclr.dll','PresentationFramework.dll')
        if ($developer) { $required += 'Cylearun.Diagnostics.dll' }
        foreach ($program in 'Launcher','Updater','Support') {
            foreach ($suffix in 'dll','exe','deps.json','runtimeconfig.json') { $required += "Cylearun.$program.$suffix" }
        }
        foreach ($name in $required) {
            if (![IO.File]::Exists("$Folder/$name")) { throw "Missing $name" }
        }
        # Only app hosts, their manifests and actual runtime dependencies belong at the root.
        $allowed = [Collections.Generic.HashSet[string]]::new([string[]]$required,[StringComparer]::OrdinalIgnoreCase)
        foreach ($manifest in Get-ChildItem -LiteralPath $Folder -File -Filter 'Cylearun.*.deps.json') {
            $deps = Get-Content -LiteralPath $manifest.FullName -Raw | ConvertFrom-Json -AsHashtable
            foreach ($lib in $deps.targets[$deps.runtimeTarget.name].Values) {
                foreach ($kind in 'runtime','native') {
                    foreach ($path in $lib[$kind].Keys) { $null = $allowed.Add([IO.Path]::GetFileName($path)) }
                }
            }
        }
    }
    foreach ($item in Get-ChildItem -LiteralPath $Folder -Recurse -Force) {
        $rel = [IO.Path]::GetRelativePath($Folder, $item.FullName).Replace('\','/')
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $rel -match '\.(pdb|log|suo|dpapi|pfx|pem|key|sav)$' -or
            (!$developer -and $item.Name -like 'Cylearun.Diagnostics*') -or
            ($Channel -and (
                (!$item.PSIsContainer -and !$rel.Contains('/') -and !$allowed.Contains($rel)) -or
                ($rel -like 'Assets/*' -and !$item.PSIsContainer -and $item.Extension -notin '.map','.ico','.png','.ttf','.otf') -or
                $rel -match '^(?!(Assets|runtimes|en|zh-Hans)(/|$))[^/]+/' -or
                ($item.PSIsContainer -and $rel -notmatch '^(Assets|runtimes|en|zh-Hans)(/|$)') -or
                $rel -match '(^|/)(userdata|Updater|\.git)(/|$)|/(coreclr|PresentationFramework)\.dll$' -or
                ($rel -match '\.map$' -and $rel -notmatch '^Assets/DefaultMaps/[^/]+\.map$')))) {
            throw "Unexpected payload: $rel"
        }
        # The self-contained Windows Desktop pack ships its own framework assemblies.
        # Enforce the application dependency boundary on all Cylearun binaries.
        if ($item.PSIsContainer -or $item.Name -notmatch '^Cylearun\..+\.(dll|exe)$') { continue }
        $binary = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($item.FullName))
        foreach ($prefix in $localPaths) {
            if ($binary.Contains($prefix,[StringComparison]::OrdinalIgnoreCase)) { throw "Local build path: $rel" }
        }
        if ($Version -and $item.VersionInfo.ProductVersion.Split('+')[0] -cne $Version) { throw "Wrong version: $rel" }
        $reader = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($item.FullName))
        try {
            if ($item.Extension -eq '.exe') {
                $machine = if ($Runtime -eq 'win-x86') { 'I386' } else { 'Amd64' }
                if ($Channel -and $reader.PEHeaders.CoffHeader.Machine -ne $machine) { throw "Wrong architecture: $rel" }
                continue
            }
            foreach ($entry in $reader.ReadDebugDirectory()) {
                if ($entry.Type -in 'CodeView','EmbeddedPortablePdb') { throw "Debug information: $rel" }
            }
            $data = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
            foreach ($handle in $data.ManifestResources) {
                $resource = $data.GetManifestResource($handle)
                if ($data.GetString($resource.Name) -cne 'Cylearun.UpdateChannel') { continue }
                if (!$Channel -or $found -or $rel -cne 'Cylearun.Core.dll' -or !$resource.Implementation.IsNil) { throw "Unexpected pin: $rel" }
                $rva = $reader.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress + [int]$resource.Offset
                $block = $reader.GetSectionData($rva)
                $length = [BitConverter]::ToInt32([byte[]]$block.GetContent(0,4),0)
                $actual = [Convert]::ToBase64String([byte[]]$block.GetContent(4,$length))
                if ($actual -cne [Convert]::ToBase64String([IO.File]::ReadAllBytes($pin))) { throw "Wrong update pin: $rel" }
                $found = $true
            }
            foreach ($handle in $data.AssemblyReferences) {
                $name = $data.GetString($data.GetAssemblyReference($handle).Name)
                if ($name -eq 'System.Windows.Forms' -or (!$developer -and $name -eq 'Cylearun.Diagnostics')) {
                    throw "Unexpected $name dependency: $rel"
                }
            }
        } finally { $reader.Dispose() }
    }
    if ($Channel -and !$found) { throw 'Missing Cylearun.UpdateChannel' }
}
