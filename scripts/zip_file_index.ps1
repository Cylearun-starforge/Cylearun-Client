#Requires -Version 7.2
# CreateFromDirectory writes a single, comment-free ZIP32 archive. ZipArchive
# validates and extracts entries, but .NET 6 doesn't expose their payload offsets.
function Get-ZipFileIndex([IO.Stream]$Package, [string]$Client) {
    $expected = [Collections.Generic.Dictionary[string,IO.FileInfo]]::new([StringComparer]::Ordinal)
    foreach ($file in Get-ChildItem -LiteralPath $Client -File -Recurse -Force) {
        $name = [IO.Path]::GetRelativePath($Client,$file.FullName).Replace('\','/')
        $expected.Add($name,$file)
    }

    $utf8 = [Text.UTF8Encoding]::new($false,$true)
    $zip = [IO.Compression.ZipArchive]::new($Package,[IO.Compression.ZipArchiveMode]::Read,$true,$utf8)
    $reader = [IO.BinaryReader]::new($Package,$utf8,$true)
    try {
        $entries = $zip.Entries
        $end = $Package.Length - 22
        $Package.Position = $end
        if ($reader.ReadUInt32() -ne 0x06054b50 -or $reader.ReadUInt32() -ne 0 -or
            $reader.ReadUInt16() -ne $entries.Count -or $reader.ReadUInt16() -ne $entries.Count) {
            throw 'Expected one ZIP32 central directory'
        }
        $directoryLength = $reader.ReadUInt32()
        $directory = $reader.ReadUInt32()
        if ($directory + $directoryLength -ne $end -or $reader.ReadUInt16() -ne 0) {
            throw 'Invalid ZIP central directory length or comment'
        }
        $next = $directory
        $lastEnd = 0
        foreach ($entry in $entries) {
            $name = $entry.FullName
            if (!$expected.ContainsKey($name)) { throw "Unlisted ZIP file $name" }
            if ($entry.Length -ne $expected[$name].Length) { throw "Changed file size: $name" }
            $Package.Position = $next
            if ($reader.ReadUInt32() -ne 0x02014b50) { throw "Invalid ZIP central header for $name" }
            $Package.Position = $next + 8
            $flags = $reader.ReadUInt16()
            $method = $reader.ReadUInt16()
            # Only the UTF-8 flag and the two deflate level bits are used by our writer.
            if ($method -notin 0,8 -or ($flags -band (-bnot 0x0806))) {
                throw "Unsupported ZIP method or flags for $name"
            }
            $Package.Position = $next + 28
            $next += 46 + $reader.ReadUInt16() + $reader.ReadUInt16() + $reader.ReadUInt16()
            $Package.Position += 8
            $local = $reader.ReadUInt32()
            $Package.Position = $local
            if ($reader.ReadUInt32() -ne 0x04034b50 -or $reader.ReadUInt16() -gt 20 -or
                $reader.ReadUInt16() -ne $flags -or $reader.ReadUInt16() -ne $method) {
                throw "Invalid ZIP local header for $name"
            }
            $Package.Position = $local + 18
            if ($reader.ReadUInt32() -ne $entry.CompressedLength -or $reader.ReadUInt32() -ne $entry.Length) {
                throw "Invalid ZIP local header sizes for $name"
            }
            $nameLength = $reader.ReadUInt16()
            $extraLength = $reader.ReadUInt16()
            $localName = $reader.ReadBytes($nameLength)
            if (!$utf8.GetString($localName).Equals($name,[StringComparison]::Ordinal)) {
                throw "Invalid ZIP local header name for $name"
            }
            $offset = $Package.Position + $extraLength
            $lastPayload = $offset + $entry.CompressedLength
            if ($local -lt $lastEnd -or $lastPayload -gt $directory -or
                ($method -eq 0 -and $entry.CompressedLength -ne $entry.Length) -or
                ($method -eq 8 -and !$entry.CompressedLength)) {
                throw "Invalid ZIP range for $name"
            }
            $lastEnd = $lastPayload

            $stream = $entry.Open()
            try { $digest = (Get-FileHash -InputStream $stream).Hash.ToLowerInvariant() }
            finally { $stream.Dispose() }
            if ($digest -ne (Get-FileHash -LiteralPath $expected[$name].FullName).Hash) { throw "Changed file $name" }
            $null = $expected.Remove($name)
            $encoded = [Convert]::ToBase64String($localName)
            "# CYFILE1 $offset $($entry.CompressedLength) $method $($entry.Length) $digest $encoded"
        }
        if ($next -ne $end) { throw 'Invalid ZIP central directory size' }
        if ($expected.Count) { throw 'Not all published files are archived' }
    } finally {
        $reader.Dispose()
        $zip.Dispose()
    }
}
