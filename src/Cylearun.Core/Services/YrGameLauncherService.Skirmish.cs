using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public sealed partial class YrGameLauncherService
{
    public LaunchCommandInfo ResolveSkirmishCommand(LauncherSettings settings)
    {
        string root = settings.GameDirectory;
#if DEBUG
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
        WriteSkirmishMap(selectedMap, Path.Combine(command.WorkingDirectory, "spawnmap.ini"),
            spawnIni.GetBool("Settings", "AlliesAllowed"));
        spawnIni.SaveFile(spawnPath);
        if (settings.SyncVideoSettingsToRa2MdIni)
            UpdateGameSettings(command.WorkingDirectory, settings, isCylearun: true);

        var logs = new SkirmishLogs(command.WorkingDirectory);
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
            Completion = ObserveSkirmishAsync(process, logs)
        };
    }

    private static async Task<SkirmishOutcome> ObserveSkirmishAsync(Process process, SkirmishLogs logs)
    {
        using (process)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode == 0 ? logs.ReadOutcome() : SkirmishOutcome.Crashed;
        }
    }

    private static byte[] ReadVerifiedMap(GameMapInfo source)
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

    private static void WriteSkirmishMap(GameMapInfo source, string destination, bool alliesAllowed)
    {
        ReadOnlySpan<byte> map = ReadVerifiedMap(source);
        // Bundled maps use mixed encodings and can contain repeated keys.
        using var output = File.Create(destination);
        if (alliesAllowed)
        {
            const string overlay = "[MultiplayerDialogSettings]\r\nAllyChangeAllowed=yes\r\nAlliesAllowed=yes\r\n\r\n";
            output.Write(Encoding.ASCII.GetBytes(overlay));
            if (map.StartsWith(Encoding.UTF8.Preamble))
                map = map[Encoding.UTF8.Preamble.Length..];
        }
        output.Write(map);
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
                "ruleslc.ini", "artlc.ini", "ailc.ini", "PatcherLoader.dll", "DynamicPatcher.dll",
                "DynamicPatcher/Projects/Projects.sln", "DynamicPatcher/compiler.config.json", "Bin/LcData01.mix"
            }
            : new[] { "Ladder.dll", "rulescy.ini", "artcy.ini" };
        foreach (var file in required.Concat(mod))
            if (!File.Exists(Path.Combine(root, file)))
                throw new FileNotFoundException($"缺少游戏文件 {file}，请检查整合包。");
        string data = Path.Combine(root, "Bin");
        if (!lightCone && (!Directory.Exists(data) || !Directory.EnumerateFiles(data, "CyData*.mix").Any()))
            throw new FileNotFoundException("缺少游戏资源 CyData，请检查整合包。");
    }
}
