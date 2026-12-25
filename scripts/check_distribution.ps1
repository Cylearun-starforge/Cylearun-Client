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
        foreach ($prefix in $path, $path.Replace('\','/'), $path.Replace('\','\\')) {
            foreach ($encoding in [Text.Encoding]::UTF8,[Text.Encoding]::Unicode) {
                [Text.Encoding]::Latin1.GetString($encoding.GetBytes($prefix))
            }
        }
    }
    $framework = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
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
        foreach ($manifest in $required.Where({ $_.EndsWith('.deps.json') })) {
            $deps = Get-Content -LiteralPath "$Folder/$manifest" -Raw | ConvertFrom-Json -AsHashtable
            foreach ($library in $deps.targets[$deps.runtimeTarget.name].GetEnumerator()) {
                $lib = $library.Value
                $isPack = $library.Key -match '^runtimepack\.Microsoft\.(NETCore|WindowsDesktop)\.App\.Runtime\.win-x(64|86)/'
                foreach ($kind in 'runtime','native') {
                    foreach ($path in $lib[$kind].Keys) {
                        $name = [IO.Path]::GetFileName($path)
                        $null = $allowed.Add($name)
                        if ($isPack) { $null = $framework.Add($name) }
                    }
                }
            }
        }
    }
    foreach ($item in Get-ChildItem -LiteralPath $Folder -Recurse -Force) {
        $rel = [IO.Path]::GetRelativePath($Folder, $item.FullName).Replace('\','/')
        $asset = $rel -like 'Assets/*'
        $satellite = $rel -match '^(en|zh-Hans)/([^/]+)\.resources\.dll$'
        $parentDll = if ($satellite) { $Matches[2] + '.dll' } else { $rel }
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $rel -match '\.(pdb|log|suo|dpapi|pfx|pem|key|sav)$' -or
            (!$developer -and $item.Name -like 'Cylearun.Diagnostics*') -or
            ($Channel -and (
                ($item.PSIsContainer -and $rel -notmatch '^(Assets(/.*)?|en|zh-Hans)$') -or
                (!$item.PSIsContainer -and !$asset -and !$allowed.Contains($parentDll)) -or
                ($asset -and !$item.PSIsContainer -and $item.Extension -notin '.map','.ico','.png','.ttf','.otf') -or
                $rel -match '(^|/)(userdata|Updater|\.git)(/|$)' -or
                ($rel -match '\.map$' -and $rel -notmatch '^Assets/DefaultMaps/[^/]+\.map$')))) {
            throw "Unexpected payload: $rel"
        }
        if ($item.PSIsContainer -or $asset) { continue }
        $application = $item.Name -like 'Cylearun.*'
        if (!$Channel -and !$application) { continue }
        $runtimeFile = $framework.Contains($parentDll)
        if (!$runtimeFile) {
            $binary = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($item.FullName))
            foreach ($prefix in $localPaths) {
                if ($binary.Contains($prefix,[StringComparison]::OrdinalIgnoreCase)) { throw "Local build path: $rel" }
            }
        }
        if ($item.Extension -notin '.dll','.exe') { continue }
        if ($application -and $Version -and $item.VersionInfo.ProductVersion.Split('+')[0] -cne $Version) { throw "Wrong version: $rel" }
        $reader = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($item.FullName))
        try {
            if ($application -and $item.Extension -eq '.exe') {
                $machine = if ($Runtime -eq 'win-x86') { 'I386' } else { 'Amd64' }
                if ($Channel -and $reader.PEHeaders.CoffHeader.Machine -ne $machine) { throw "Wrong architecture: $rel" }
                continue
            }
            if (!$reader.HasMetadata) {
                if (!$runtimeFile) { throw "Unexpected native library: $rel" }
                continue
            }
            $data = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
            $identity = $data.GetString($data.GetAssemblyDefinition().Name)
            # Microsoft Windows Desktop ships Forms dependencies. Only the runtime pack's own
            # assemblies, in their named slots, can use those references.
            if (!$runtimeFile -or $identity -cne $item.BaseName) {
                foreach ($handle in $data.AssemblyReferences) {
                    $name = $data.GetString($data.GetAssemblyReference($handle).Name)
                    if ($name -eq 'System.Windows.Forms' -or (!$developer -and $name -eq 'Cylearun.Diagnostics')) {
                        throw "Unexpected $name dependency: $rel"
                    }
                }
            }
            if ($identity -cne $item.BaseName) { throw "Assembly identity mismatch: $rel" }
            if (!$application) { continue }
            foreach ($entry in $reader.ReadDebugDirectory()) {
                if ($entry.Type -in 'CodeView','EmbeddedPortablePdb') { throw "Debug information: $rel" }
            }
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
        } finally { $reader.Dispose() }
    }
    if ($Channel -and !$found) { throw 'Missing Cylearun.UpdateChannel' }
}
