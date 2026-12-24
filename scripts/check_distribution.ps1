# Shared checks for unpinned builds. Read metadata without loading or executing the payload.
function Assert-DistributionAssemblies([string]$Folder) {
    foreach ($file in Get-ChildItem -LiteralPath $Folder -File -Filter 'Cylearun.*.dll') {
        $reader = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($file.FullName))
        try {
            foreach ($entry in $reader.ReadDebugDirectory()) {
                if ($entry.Type -in 'CodeView', 'EmbeddedPortablePdb') {
                    throw "Distribution contains debug information in $($file.Name)"
                }
            }
            $data = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
            foreach ($handle in $data.ManifestResources) {
                if ($data.GetString($data.GetManifestResource($handle).Name) -eq 'Cylearun.UpdateChannel') {
                    throw "Unexpected update channel in $($file.Name)"
                }
            }
            foreach ($handle in $data.AssemblyReferences) {
                if ($data.GetString($data.GetAssemblyReference($handle).Name) -eq 'Cylearun.Diagnostics') {
                    throw "Unexpected debug dependency in $($file.Name)"
                }
            }
        }
        finally { $reader.Dispose() }
    }
}
