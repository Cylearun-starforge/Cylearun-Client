# Run in a fresh x64 PowerShell 7.2+ process with the .NET 6 desktop runtime.
# Everything goes into new dist and .scratch batches. No credentials or real game files are needed.
param([switch]$ExerciseInterruption)
$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess) { throw 'Run this test with x64 pwsh.' }
foreach ($processName in 'gamemd','gamemd-spawn','Syringe') {
    if (Get-Process -Name $processName -ErrorAction SilentlyContinue) { throw 'Exit existing games before the update rehearsal.' }
}
function Start-TrialUpdater([string]$Program, [string[]]$Arguments) {
    # Keep trial events out of the player's real local support log.
    $prior = $env:CYLEARUN_DISABLE_LOCAL_LOG
    try {
        $env:CYLEARUN_DISABLE_LOCAL_LOG = '1'
        Start-Process -FilePath $Program -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    } finally { $env:CYLEARUN_DISABLE_LOCAL_LOG = $prior }
}
$repo = Split-Path -Parent $PSScriptRoot
$root = (New-Item -ItemType Directory -Path "$repo/.scratch/trial-$([Guid]::NewGuid().ToString('N').Substring(0,6))").FullName
$rsa = [Security.Cryptography.RSA]::Create(2048)
try {
    $channel = Join-Path $root 'channel.txt'
    @('https://example.invalid/catalog', [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo())) | Set-Content -Encoding utf8NoBOM -LiteralPath $channel
    $log = & "$repo/scripts/build_update_client.ps1" -Runtime win-x64 -Version '0.3.1-trial' -ChannelFile $channel
    $log | Write-Output
    $batch = $log[-1]
    $base = Join-Path $root 'Trial'
    $game = (New-Item -ItemType Directory -Path "$base/Game").FullName
    $cache = (New-Item -ItemType Directory -Path "$base/.updates").FullName
    $stage = (New-Item -ItemType Directory -Path "$root/patch").FullName
    $src = (New-Item -ItemType Directory -Path "$root/stub").FullName
    Copy-Item -LiteralPath "$batch/Client/Updater" -Destination "$base/Updater" -Recurse
    '[DTA]', 'Version=Sample-A' | Set-Content "$game/version"
    'my game preferences' | Set-Content "$game/ra2md.ini"
    '[DTA]', 'Version=Sample-B' | Set-Content "$stage/version"
    'new test content' | Set-Content "$stage/battle.mix"
    $zip = Join-Path $cache 'Game.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($stage,$zip)
    if ($ExerciseInterruption) {
        # Keep the worker busy long enough to observe a partially applied package.
        $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Update)
        try {
            for ($n = 0; $n -lt 2048; $n++) {
                $stream = $archive.CreateEntry("INI/trial-$n.ini").Open()
                try { $stream.WriteByte(65) } finally { $stream.Dispose() }
            }
        } finally { $archive.Dispose() }
    }
    $packageHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    $policy = @"
Revision=12
[Game]
Version='Sample-B'
From=['Sample-A']
Required=true
Url='https://example.invalid/patch.zip'
Bytes=$((Get-Item -LiteralPath $zip).Length)
Sha256='$packageHash'
"@
    $sig = $rsa.SignData([Text.Encoding]::UTF8.GetBytes($policy), [Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    [IO.File]::WriteAllText("$cache/catalog.signed", [Convert]::ToBase64String($sig) + [char]10 + $policy)
    if ($ExerciseInterruption) {
        $launcher = Get-ChildItem -LiteralPath $batch -Filter '*.zip' | Select-Object -First 1
        $launcherHash = (Get-FileHash -LiteralPath $launcher.FullName -Algorithm SHA256).Hash
        $launcherPolicy = @"
Revision=13
Platform='win-x64'
[Launcher]
Version='0.3.1-trial'
From=['0.3.0']
Required=false
Url='https://example.invalid/launcher.zip'
Bytes=$($launcher.Length)
Sha256='$launcherHash'
"@
        $signature = $rsa.SignData([Text.Encoding]::UTF8.GetBytes($launcherPolicy),
            [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $signedLauncher = [Convert]::ToBase64String($signature) + [char]10 + $launcherPolicy
    }
} finally { $rsa.Dispose() }
'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net6.0</TargetFramework><AssemblyName>Cylearun.Launcher</AssemblyName></PropertyGroup></Project>' | Set-Content "$src/Probe.csproj"
'System.IO.File.WriteAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "relaunched.txt"),"yes");' | Set-Content "$src/Program.cs"
dotnet publish $src -o $base -c Release -r win-x64 --self-contained false -p:Version=0.3.0
if ($LASTEXITCODE) { throw "stub failed" }
$parent = Start-Process -FilePath (Get-Command pwsh).Source -ArgumentList '-NoProfile','-NonInteractive','-Command','Start-Sleep -Milliseconds 1700' -WindowStyle Hidden -PassThru
$worker = Start-TrialUpdater "$base/Updater/Cylearun.Updater.exe" @('--install',$parent.Id,'Game','12')
if ($ExerciseInterruption) {
    $pending = "$cache/install.pending"
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!$worker.HasExited -and $timer.Elapsed.TotalSeconds -lt 20) {
        if ([IO.File]::Exists($pending) -and [IO.File]::Exists("$game/battle.mix")) { break }
        Start-Sleep -Milliseconds 4
    }
    if ($worker.HasExited -or ![IO.File]::Exists($pending) -or ![IO.File]::Exists("$game/battle.mix")) {
        throw "Did not observe the interruption record before a game file was modified: $base"
    }
    # Stop only the disposable updater instance returned by Start-Process above.
    $worker.Kill()
    if (!$worker.WaitForExit(10000) -or (Get-Content "$game/version")[-1] -ne 'Version=Sample-A' -or
        !(Test-Path $pending) -or !(Test-Path $zip)) { throw 'Invalid interruption fixture' }
    "INTERRUPTED: first file applied, old version readable, recovery record and package preserved"
    $worker = Start-TrialUpdater "$base/Updater/Cylearun.Updater.exe" @('--resume',$parent.Id,'Game',$packageHash)
}
if (!$worker.WaitForExit(22000)) { throw "worker stalled $($worker.Id), $base" }
for ($attempt = 0; $attempt -lt 50 -and !(Test-Path -LiteralPath "$base/relaunched.txt"); $attempt++) {
    Start-Sleep -Milliseconds 100
}
if ($worker.ExitCode -or
     (Get-Content "$game/version")[-1] -ne 'Version=Sample-B' -or
    (Get-Content "$game/battle.mix") -ne 'new test content' -or
    (Get-Content "$game/ra2md.ini") -ne 'my game preferences' -or
    (Get-Content "$base/relaunched.txt") -ne 'yes' -or (Test-Path $zip) -or
    (Test-Path "$cache/install.pending")) { throw 'worker validation failed' }
if ($ExerciseInterruption -and (Get-Content "$game/INI/trial-2047.ini") -ne 'A') { throw 'Recovery did not finish all files' }
"WORKER: verified version, installed file, unchanged settings, child restarted, cache cleaned $base"
$package = Get-ChildItem -LiteralPath $batch -Filter '*.zip' | Select-Object -First 1
# Validate the actual CLI-produced launcher ZIP through the updater's own pinned Core.
$assembly = [Reflection.Assembly]::LoadFrom("$base/Updater/Cylearun.Core.dll")
if ($assembly.Location -ne [IO.Path]::GetFullPath("$base/Updater/Cylearun.Core.dll")) {
    throw 'Run the rehearsal in a fresh process.'
}
if ($ExerciseInterruption) {
    # Exercise both sides of the launcher version commit. Do not start a network-enabled client.
    [IO.File]::WriteAllText("$cache/catalog.signed", $signedLauncher)
    $http = [Net.Http.HttpClient]::new()
    try {
        $updates = [Cylearun.Core.Services.ComponentUpdateService]::ForDistribution($base,$http)
        foreach ($previous in '0.3.0','0.3.1-trial') {
            if ($updates.ReadInstalled().Launcher -ne $previous) { throw "Wrong starting version $previous" }
            $stamp = (Get-Item "$base/Cylearun.Launcher.dll").LastWriteTimeUtc
            Copy-Item -LiteralPath $package.FullName -Destination "$cache/Launcher.zip"
            [IO.File]::WriteAllText($pending, ("Launcher","13","0.3.0",$launcherHash -join [char]10))
            $updates.ResumeInterruptedInstall($updates.ReadPendingInstall())
            if ((Test-Path $pending) -or (Test-Path "$cache/Launcher.zip") -or
                $updates.ReadInstalled().Launcher -ne '0.3.1-trial' -or
                ($previous -eq '0.3.1-trial' -and (Get-Item "$base/Cylearun.Launcher.dll").LastWriteTimeUtc -ne $stamp)) {
                throw "Failed to resume launcher from $previous"
            }
        }
        'LAUNCHER RECOVERY: original version repaired, committed version verified without replacement'
    } finally { $http.Dispose() }
} else {
    [Cylearun.Core.Services.ComponentInstaller]::Apply($base,[Cylearun.Core.Services.UpdateComponent]::Launcher, $package.FullName,(Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash,'0.3.1-trial')
}
if (([Cylearun.Core.Services.InstalledVersions]::Read($base)).Launcher -ne '0.3.1-trial' -or (Get-Content "$game/version")[-1] -ne 'Version=Sample-B') { throw 'launcher validation failed' }
'LAUNCHER ZIP: real ZIP installed, game preserved'


# A publisher accidentally mixing an older Core from the same channel must not change the install.
$mix = (New-Item -ItemType Directory -Path "$root/Mixed").FullName
dotnet publish "$repo/src/Cylearun.Core" -c "Mixed$([guid]::NewGuid().ToString('N').Substring(0,8))" `
    -p:Version=0.3.0 "-p:CylearunUpdateChannel=$channel" -o $mix
if ($LASTEXITCODE) { throw 'Could not build fixture' }
foreach ($file in 'Cylearun.Launcher.dll','Cylearun.Launcher.exe') {
    Copy-Item -LiteralPath "$batch/Client/$file" -Destination $mix
}
$zip = "$root/mixed.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($mix, $zip)
$before = (Get-FileHash -LiteralPath "$base/Cylearun.Core.dll").Hash
try {
    [Cylearun.Core.Services.ComponentInstaller]::Apply($base,[Cylearun.Core.Services.UpdateComponent]::Launcher,
        $zip, (Get-FileHash -LiteralPath $zip).Hash, '0.3.1-trial')
    throw 'Accepted mismatched Core'
} catch {
    if ($_.Exception.InnerException -isnot [IO.InvalidDataException]) { throw }
}
if ((Get-FileHash -LiteralPath "$base/Cylearun.Core.dll").Hash -ne $before) { throw 'Modified Core' }
'MIXED ZIP: mismatched Core refused, old installation intact'
