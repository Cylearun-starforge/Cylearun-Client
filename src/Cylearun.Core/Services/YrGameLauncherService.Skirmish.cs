using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public sealed partial class YrGameLauncherService
{
#if DEBUG || DEVELOPER
    public Func<IReadOnlyList<string>>? DiagnosticOverlays { get; set; }
#endif

    public LaunchCommandInfo ResolveSkirmishCommand(LauncherSettings settings)
    {
        string root = settings.GameDirectory;
#if DEBUG || DEVELOPER
        if (settings.LaunchMethod is GameLaunchMethod.Custom or GameLaunchMethod.DirectGamemd or GameLaunchMethod.SpawnerExe)
            return ResolveLaunchCommand(root, settings);
#endif
        return ResolveModCommand(root);
    }

    private static LaunchCommandInfo ResolveModCommand(string root)
    {
        // Match each client's spawner flags without executing arbitrary INI arguments.
        string arguments = SettingsService.IsLightCone(root)
            ? "\"gamemd.exe\" -SPAWN -LOG -CD -icon Resources/clienticon.ico -b=48 -Speedcontrol"
            : "\"gamemd.exe\" -SPAWN -CD -SPEEDCONTROL -LOG " +
              "-name 命令与征服：红色警戒2虚幻 -icon Resources/Cylearun.ico -LEGALUSE -SPAWN";
        return MakeInfo(Path.Combine(root, "Syringe.exe"), arguments, root, GameLaunchMethod.Syringe);
    }

    public void ValidateMatch(LauncherSettings settings, GameMapInfo selectedMap)
    {
        ValidateSkirmishFiles(ResolveSkirmishCommand(settings), selectedMap);
        ReadVerifiedMap(selectedMap);
    }

    public LaunchResult LaunchSkirmish(IniDocument spawnIni, LauncherSettings settings, GameMapInfo? selectedMap,
        bool dryRunOnly = false)
    {
        var command = ResolveSkirmishCommand(settings);
        string spawnPath = Path.Combine(command.WorkingDirectory, "spawn.ini");
        if (dryRunOnly)
            return new LaunchResult
            {
                IsDryRun = true,
                Command = command,
                SpawnIniContent = spawnIni.Serialize(),
                SpawnIniPath = spawnPath,
                Message = "已生成遭遇战启动预览。"
            };

        ValidateSkirmishFiles(command, selectedMap);
        if (spawnIni.IsNetworkMatch) SpawnIniBuilder.WriteMapIdentity(spawnIni, selectedMap);
        var rules = spawnIni.MatchRules ?? new GameMatchOptions { AllyInGame = spawnIni.GetBool("Settings", "AlliesAllowed") };
#if DEBUG || DEVELOPER
        var overlays = MatchRuleFiles.Load(command.WorkingDirectory, selectedMap, rules, spawnIni.IsNetworkMatch,
            DiagnosticOverlays?.Invoke());
#else
        var overlays = MatchRuleFiles.Load(command.WorkingDirectory, selectedMap, rules, spawnIni.IsNetworkMatch);
#endif
        var source = ReadVerifiedMap(selectedMap);
        var mapSha1 = Convert.ToHexString(SHA1.HashData(source)).ToLowerInvariant();
        var mapBytes = overlays.Apply(source);
        if (settings.SyncVideoSettingsToRa2MdIni)
            UpdateGameSettings(command.WorkingDirectory, settings, isCylearun: true);
        File.WriteAllBytes(Path.Combine(command.WorkingDirectory, "spawnmap.ini"), mapBytes);
        spawnIni.SaveFile(spawnPath);

        var logs = new SkirmishLogs(command.WorkingDirectory, spawnIni);
        var timer = Stopwatch.StartNew();
        Process? process;
        try
        {
            process = Process.Start(new ProcessStartInfo(command.ExecutablePath, command.Arguments)
            {
                WorkingDirectory = command.WorkingDirectory,
                UseShellExecute = false
            });
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("游戏进程无法启动，请检查整合包。", ex);
        }

        if (process == null)
            throw new InvalidOperationException("未能启动游戏进程。");
        return new LaunchResult
        {
            Launched = true,
            ProcessId = process.Id,
            Command = command,
            SpawnIniPath = spawnPath,
            SpawnIniContent = spawnIni.Serialize(),
            Message = "游戏进程已启动。",
            MapSha1 = mapSha1,
            RuleHash = overlays.Hash,
            Completion = ObserveSkirmishAsync(process, logs, timer)
        };
    }

    private static async Task<MatchConclusion> ObserveSkirmishAsync(Process process, SkirmishLogs logs, Stopwatch timer)
    {
        using (process)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            return logs.ReadOutcome(process.ExitCode, timer.Elapsed);
        }
    }

    public static byte[] ReadVerifiedMap(GameMapInfo source)
    {
        var changed = source.IsOfficial ? "所选地图已变更，请重启客户端后重新选图。"
            : "所选地图已变更，请在非官方地图页刷新地图后重新选择。";
        using var reader = new BinaryReader(File.OpenRead(source.FilePath));
        if (source.SourceLength is <= 0 or > int.MaxValue || reader.BaseStream.Length != source.SourceLength)
            throw new InvalidOperationException(changed);
        var map = reader.ReadBytes((int)source.SourceLength);
        if (!SHA256.HashData(map).AsSpan().SequenceEqual(source.SourceSha256))
            throw new InvalidOperationException(changed);
        return map;
    }

    private static void ValidateSkirmishFiles(LaunchCommandInfo command, [NotNull] GameMapInfo? selectedMap)
    {
        string root = command.WorkingDirectory;
        if (!Directory.Exists(root))
            throw new FileNotFoundException("未找到游戏本体，请检查整合包。");
        if (selectedMap == null || !File.Exists(selectedMap.FilePath) || string.Equals(Path.GetFullPath(selectedMap.FilePath),
                Path.GetFullPath(Path.Combine(root, "spawnmap.ini")), StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("未找到所选地图，请重新选择。");
        ValidateCylearunFiles(command);
        if ((selectedMap.IsIndexedBattleMap || !selectedMap.IsOfficial) &&
            selectedMap.IsLightCone != SettingsService.IsLightCone(root))
            throw new InvalidOperationException("游戏本体已切换，请刷新地图后重新选择。");
    }

    private static void ValidateCylearunFiles(LaunchCommandInfo command)
    {
        string root = command.WorkingDirectory;
        if (!command.ExecutableExists)
            throw new FileNotFoundException($"缺少启动程序 {Path.GetFileName(command.ExecutablePath)}。");

        bool lightCone = SettingsService.IsLightCone(root);
        string[] required =
        {
            "gamemd.exe", "BINKW32.dll", "Blowfish.dll", "language.mix", "langmd.mix", "ra2.mix", "ra2md.mix",
            "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll"
        };
        var mod = lightCone
            ? new[]
            {
                "PatcherLoader.dll", "DynamicPatcher.dll",
                "DynamicPatcher/Projects/Projects.sln", "DynamicPatcher/compiler.config.json", "Bin/LcData01.mix"
            }
            : new[] { "Ladder.dll" };
        foreach (var file in required.Concat(mod))
            if (!File.Exists(Path.Combine(root, file)))
                throw new FileNotFoundException($"缺少游戏文件 {file}，请检查整合包。");
        if (!lightCone && !SettingsService.HasCyData(root))
            throw new FileNotFoundException("缺少游戏资源 CyData，请检查整合包。");

        // XNA checks external files declared by the mod. Rules inside MIX are resolved by the engine.
        const string definitions = "Resources/ClientDefinitions.ini";
        if (!File.Exists(Path.Combine(root, definitions))) return;
        var config = IniDocument.LoadFile(GamePathGuard.ResolveSafeChildPath(root, definitions));
        string[] Files(string key) => config.GetValue("Settings", key)
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (string file in Files("RequiredFiles"))
            if (!File.Exists(GamePathGuard.ResolveSafeChildPath(root, file)))
                throw new InvalidOperationException($"缺少整合包指定的文件 {file}，请检查游戏本体。");
        foreach (string file in Files("ForbiddenFiles"))
            if (File.Exists(GamePathGuard.ResolveSafeChildPath(root, file)))
                throw new InvalidOperationException($"检测到整合包禁止的文件 {file}，请检查游戏本体。");
    }
}
