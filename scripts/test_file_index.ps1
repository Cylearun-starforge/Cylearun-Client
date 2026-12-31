#Requires -Version 7.2
# Exercise the release ZIP -> signed TOML comment boundary without any signing secrets.
param([string]$ReferenceZip)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/zip_file_index.ps1"
function Assert-Rejected([byte[]]$Archive, [string]$Client, [string]$Pattern) {
    $inputZip = [IO.MemoryStream]::new($Archive)
    try { $null = Get-ZipFileIndex $inputZip $Client }
    catch {
        if ($_.Exception.Message -notmatch $Pattern) { throw }
        return
    } finally { $inputZip.Dispose() }
    throw "Expected ZIP rejection: $Pattern"
}

# Reproduce a range-only download, independent of ZipArchive's own entry reader.
function Assert-ReadableRanges([string]$Path, [string]$Client) {
    $package = [IO.File]::OpenRead($Path)
    $reader = [IO.BinaryReader]::new($package)
    try {
        $lines = @(Get-ZipFileIndex $package $Client)
        if ($lines.Count -ne @(Get-ChildItem -LiteralPath $Client -Recurse -File -Force).Count) {
            throw 'Missing file index entries'
        }
        foreach ($line in $lines) {
            $fields = $line.Split(' ')
            $package.Position = [long]$fields[2]
            $range = [IO.MemoryStream]::new($reader.ReadBytes([int]$fields[3]))
            $inputStream = if ($fields[4] -eq '8') {
                [IO.Compression.DeflateStream]::new($range,[IO.Compression.CompressionMode]::Decompress)
            } else { $range }
            try { $hash = (Get-FileHash -InputStream $inputStream).Hash }
            finally { $inputStream.Dispose() }
            $name = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($fields[7]))
            $file = Get-Item -LiteralPath "$Client/$name"
            if ($hash -ne $fields[6] -or $hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash -or
                $file.Length -ne $fields[5]) { throw "Invalid indexed data for $name" }
        }
        "Verified $($lines.Count) ranges, $(($lines -join "`n").Length) index bytes."
    } finally { $reader.Dispose() }
}

$scratch = [IO.Path]::GetFullPath("$PSScriptRoot/../.scratch")
$root = (New-Item -ItemType Directory -Path "$scratch/index-$([IO.Path]::GetRandomFileName())").FullName
try {
    $client = "$root/Client"
    $null = [IO.Directory]::CreateDirectory("$client/Assets")
    [IO.File]::WriteAllText("$client/Assets/中.png", 'abc')
    $path = "$root/Client.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($client, $path, [IO.Compression.CompressionLevel]::Optimal, $false, [Text.Encoding]::UTF8)
    $package = [IO.File]::OpenRead($path)
    try { $lines = @(Get-ZipFileIndex $package $client) }
    finally { $package.Dispose() }

    # 30-byte local header and 14 bytes of UTF-8 path precede the compressed payload.
    $sha = 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'
    if ($lines.Count -ne 1 -or $lines[0] -cne "# CYFILE1 44 5 8 3 $sha QXNzZXRzL+S4rS5wbmc=") {
        throw "Unexpected file index: $lines"
    }

    # The local method is independent of the central directory's method.
    $broken = [IO.File]::ReadAllBytes($path)
    $broken[8] = 0
    Assert-Rejected $broken $client 'local header'

    # A plausible local header cannot redirect one file to a different path.
    $broken = [IO.File]::ReadAllBytes($path)
    $broken[30] = 66
    Assert-Rejected $broken $client 'local header'

    # The inflater may ignore a trailing byte from the central directory.
    $broken = [IO.File]::ReadAllBytes($path)
    $broken[18] = $broken[49 + 20] = 6
    Assert-Rejected $broken $client 'ZIP range'

    $broken = [IO.File]::ReadAllBytes($path)
    $broken[22] = $broken[49 + 24] = 4
    Assert-Rejected $broken $client 'Changed file'

    [IO.File]::WriteAllText("$client/Assets/中.png", 'xyz')
    Assert-Rejected ([IO.File]::ReadAllBytes($path)) $client 'Changed file'

    [IO.File]::WriteAllText("$client/empty.dll", '')
    $stored = "$root/stored.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($client, $stored, [IO.Compression.CompressionLevel]::NoCompression, $false, [Text.Encoding]::UTF8)
    Assert-ReadableRanges $stored $client
    if ($ReferenceZip) {
        $reference = (Resolve-Path -LiteralPath $ReferenceZip).Path
        [IO.Compression.ZipFile]::ExtractToDirectory($reference,"$root/Reference")
        Assert-ReadableRanges $reference "$root/Reference"
    }
} finally {
    if ([IO.Path]::GetDirectoryName($root) -ne $scratch) { throw 'Unexpected test directory' }
    Remove-Item -LiteralPath $root -Recurse -Force
}
'Release file index checks passed.'
