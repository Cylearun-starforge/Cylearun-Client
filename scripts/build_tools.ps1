<#
.SYNOPSIS
    Build both MOD author tools or just the standalone player support tool from the local NuGet cache.
.EXAMPLE
    pwsh -NoProfile -File scripts/build_tools.ps1 -Runtime win-x86
.EXAMPLE
    pwsh -NoProfile -File scripts/build_tools.ps1 -Runtime win-x86 -SupportOnly
.OUTPUTS
    A new batch in dist with one folder and ZIP per tool.
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x86', 'win-x64')]
    [string]$Runtime = 'win-x86',
    [switch]$SupportOnly
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'check_distribution.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$repo = Split-Path -Parent $PSScriptRoot
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
$tools = [ordered]@{
    'Cylearun.Pack' = 'docs\cypak.md'
    'Cylearun.MapEditor' = 'docs\map-editor.md'
}
if ($SupportOnly) {
    $tools = [ordered]@{ 'Cylearun.Support' = 'docs\diagnostics.md' }
}

# Do not mix in a previous build, loose game assets or developer files.
function Assert-ToolContents([string]$Folder, [string]$Name) {
    $required = @("$Name.exe", "$Name.dll", "$Name.deps.json", "$Name.runtimeconfig.json",
                  'Cylearun.Core.dll', 'coreclr.dll', 'PresentationFramework.dll')
    foreach ($file in $required) {
        if (-not [IO.File]::Exists((Join-Path $Folder $file))) { throw "Missing $file in $Folder" }
    }
    foreach ($item in Get-ChildItem -LiteralPath $Folder -Force -Recurse) {
        $relative = $item.FullName.Substring($Folder.Length + 1)
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link: $relative" }
        if ($relative -in $required -or $relative -in 'createdump.exe', 'zh-Hans') { continue }
        if ($relative -match '^zh-Hans\\[^\\]+\.resources\.dll$') { continue }
        if ($relative -match '^[^\\]+\.dll$' -and $relative -notmatch '^Cylearun\.|\.Tests?\.|TestPlatform|testhost') { continue }
        throw "Unexpected published file: $relative"
    }
}

$dist = [IO.Directory]::CreateDirectory((Join-Path $repo 'dist')).FullName
$batch = "$(Get-Date -Format yyyyMMdd-HHmmss)-$([guid]::NewGuid().ToString('N').Substring(0,8))"
$group = if ($SupportOnly) { 'Support' } else { 'Tools' }
$output = Join-Path $dist "Cylearun-$group-$Runtime-$batch"
$stage = New-Item -ItemType Directory -Path (Join-Path $dist ".building-$batch")
try {
    foreach ($name in $tools.Keys) {
        $source = if ($SupportOnly) { 'src' } else { 'tools' }
        $project = Join-Path $repo "$source\$name\$name.csproj"
        $folder = Join-Path $stage.FullName "$name-$Runtime"
        # Release intermediates may still contain a local CodeView path from a prior test build.
        dotnet publish $project -c Distribution -f net6.0-windows -r $Runtime --self-contained true `
            --source $packages -p:PublishReadyToRun=false -p:DebugSymbols=false -p:DebugType=None `
            -p:Optimize=true '-p:CylearunUpdateChannel=' `
            -p:SatelliteResourceLanguages=zh-Hans -o $folder
        if ($LASTEXITCODE -ne 0) { throw "Offline publish failed for $name. Check the .NET 6 SDK and cached packages for $Runtime." }
        Assert-ToolContents $folder $name
        Assert-DistributionAssemblies $folder

        # UTF-8 BOM and CRLF keep the Chinese guide readable in Windows 7 Notepad.
        $guide = [IO.File]::ReadAllText((Join-Path $repo $tools[$name]))
        if ($SupportOnly) {
            $guide = ($guide -split '(?m)^## 给程序员', 2)[0].TrimEnd()
            $guide = "请先完整解压文件夹，再双击 $name.exe。请保留同目录的所有文件，无需另装 .NET。`n`n" + $guide
        }
        $guide = $guide -replace '(?m)^```\w*\r?\n', '' -replace '(?m)^#+ ', '' -replace '\*\*|`', ''
        if ($name -eq 'Cylearun.MapEditor') {
            $guide = "请先完整解压文件夹，再双击 $name.exe。请保留同目录的所有文件，无需另装 .NET。`n`n" + $guide
        }
        $guide = $guide -replace '\r?\n', "`r`n"
        [IO.File]::WriteAllText((Join-Path $folder '使用说明.txt'), $guide, [Text.UTF8Encoding]::new($true))
        [IO.Compression.ZipFile]::CreateFromDirectory($folder, "$folder.zip",
            [IO.Compression.CompressionLevel]::Optimal, $true, [Text.Encoding]::UTF8)
    }

    # Rename the new batch only when all selected tools are ready. Never replace an existing batch.
    [IO.Directory]::Move($stage.FullName, $output)
    Write-Output $output
}
catch {
    if ($stage.Parent.FullName -eq $dist -and $stage.Name -eq ".building-$batch") {
        Remove-Item -LiteralPath $stage.FullName -Recurse -Force
    }
    throw
}
