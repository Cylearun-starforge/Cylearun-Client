using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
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
        // Keep the exact spawner flags used by the bundled Cylearun client.
        const string arguments = "\"gamemd.exe\" -SPAWN -CD -SPEEDCONTROL -LOG " +
                                 "-name 命令与征服：红色警戒2虚幻 -icon Resources/Cylearun.ico -LEGALUSE -SPAWN";
        return MakeInfo(Path.Combine(root, "Syringe.exe"), arguments, root, GameLaunchMethod.Syringe);
    }

    public LaunchResult LaunchSkirmish(IniDocument spawnIni, LauncherSettings settings, string? sourceMapPath,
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

        ValidateSkirmishFiles(command, sourceMapPath);
        WriteSkirmishMap(sourceMapPath, Path.Combine(command.WorkingDirectory, "spawnmap.ini"),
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

    private static void WriteSkirmishMap(string source, string destination, bool alliesAllowed)
    {
        // Bundled maps use mixed encodings and can contain repeated keys.
        ReadOnlySpan<byte> map = File.ReadAllBytes(source);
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

    private static void ValidateSkirmishFiles(LaunchCommandInfo command, [NotNull] string? sourceMapPath)
    {
        string root = command.WorkingDirectory;
        if (!Directory.Exists(root))
            throw new FileNotFoundException("未找到游戏本体，请检查整合包。");
        if (!File.Exists(sourceMapPath) || string.Equals(Path.GetFullPath(sourceMapPath),
                Path.GetFullPath(Path.Combine(root, "spawnmap.ini")), StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException("未找到所选地图，请重新选择。");
        if (!command.ExecutableExists)
            throw new FileNotFoundException($"缺少启动程序 {Path.GetFileName(command.ExecutablePath)}。");

        // ClientDefinitions.ini RequiredFiles plus Cylearun engine extensions and rules.
        string[] required =
        {
            "gamemd.exe", "BINKW32.dll", "Blowfish.dll", "language.mix", "langmd.mix", "ra2.mix", "ra2md.mix",
            "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll", "Ladder.dll", "rulescy.ini", "artcy.ini"
        };
        foreach (var file in required)
            if (!File.Exists(Path.Combine(root, file)))
                throw new FileNotFoundException($"缺少游戏文件 {file}，请检查整合包。");
        string data = Path.Combine(root, "Bin");
        if (!Directory.Exists(data) || !Directory.EnumerateFiles(data, "CyData*.mix").Any())
            throw new FileNotFoundException("缺少游戏资源 CyData，请检查整合包。");
    }
}
