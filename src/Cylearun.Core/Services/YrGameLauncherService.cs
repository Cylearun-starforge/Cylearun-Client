using System.Diagnostics;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public sealed class LaunchCommandInfo
{
    public string ExecutablePath { get; init; } = string.Empty;
    public string Arguments { get; init; } = string.Empty;
    public string WorkingDirectory { get; init; } = string.Empty;
    public GameLaunchMethod ResolvedMethod { get; init; }
    public bool ExecutableExists { get; init; }

    public string DisplayCommandLine =>
        string.IsNullOrWhiteSpace(ExecutablePath)
            ? "(未检测到可用游戏可执行文件)"
            : $"\"{ExecutablePath}\" {Arguments}".Trim();
}

public enum SkirmishOutcome { Exited, Crashed, Unknown, CrashedDuringShutdown }

public sealed class LaunchResult
{
    public bool Launched { get; init; }
    public bool IsDryRun { get; init; }
    public string SpawnIniContent { get; init; } = string.Empty;
    public string SpawnIniPath { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public LaunchCommandInfo Command { get; init; } = new();
    public int? ProcessId { get; init; }
    public Task<SkirmishOutcome>? Completion { get; init; }
}

public sealed partial class YrGameLauncherService
{
    public LaunchCommandInfo ResolveLaunchCommand(string gameDirectory, LauncherSettings settings)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new LaunchCommandInfo
            {
                ExecutablePath = string.Empty,
                Arguments = "-SPAWN",
                WorkingDirectory = gameDirectory ?? string.Empty,
                ResolvedMethod = settings.LaunchMethod,
                ExecutableExists = false
            };
        }

        string syringe = Path.Combine(gameDirectory, "Syringe.exe");
        string gamemd = Path.Combine(gameDirectory, "gamemd.exe");
        string gamemdSpawn = Path.Combine(gameDirectory, "gamemd-spawn.exe");

        switch (settings.LaunchMethod)
        {
            case GameLaunchMethod.Syringe:
                return MakeInfo(syringe, "\"gamemd.exe\" -SPAWN", gameDirectory, GameLaunchMethod.Syringe);
            case GameLaunchMethod.SpawnerExe:
                return MakeInfo(gamemdSpawn, "-SPAWN", gameDirectory, GameLaunchMethod.SpawnerExe);
            case GameLaunchMethod.DirectGamemd:
                return MakeInfo(gamemd, "-SPAWN", gameDirectory, GameLaunchMethod.DirectGamemd);
            case GameLaunchMethod.Custom:
                var customExe = Path.IsPathRooted(settings.CustomExecutable)
                    ? settings.CustomExecutable
                    : Path.Combine(gameDirectory, settings.CustomExecutable);
                return MakeInfo(customExe, settings.CustomArguments, gameDirectory, GameLaunchMethod.Custom);
            default:
                if (File.Exists(syringe) && File.Exists(gamemd))
                    return MakeInfo(syringe, "\"gamemd.exe\" -SPAWN", gameDirectory, GameLaunchMethod.Syringe);
                if (File.Exists(gamemdSpawn))
                    return MakeInfo(gamemdSpawn, "-SPAWN", gameDirectory, GameLaunchMethod.SpawnerExe);
                if (File.Exists(gamemd))
                    return MakeInfo(gamemd, "-SPAWN", gameDirectory, GameLaunchMethod.DirectGamemd);
                return MakeInfo(syringe, "\"gamemd.exe\" -SPAWN", gameDirectory, GameLaunchMethod.Syringe);
        }
    }

    public LaunchResult Launch(
        IniDocument spawnIni,
        LauncherSettings settings,
        string? overrideGameDirectory = null,
        string? sourceMapPath = null,
        bool dryRunOnly = false)
    {
        string targetDir = !string.IsNullOrWhiteSpace(overrideGameDirectory)
            ? overrideGameDirectory!
            : settings.GameDirectory;

        string serializedIni = spawnIni.Serialize();
        var cmd = ResolveLaunchCommand(targetDir, settings);

        if (dryRunOnly || !cmd.ExecutableExists)
        {
            string reason = dryRunOnly
                ? "已生成完整 spawn.ini 启动配置（预览模式，未实际启动进程）。"
                : string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir)
                    ? "尚未配置有效的红警2尤里的复仇游戏本体目录。spawn.ini 已生成，可直接预览、导出或一键绑定游戏目录后启动。"
                    : $"目录中未检测到 Syringe.exe / gamemd-spawn.exe / gamemd.exe。spawn.ini 已生成，请检查启动方式或游戏目录：{targetDir}";

            return new LaunchResult
            {
                Launched = false,
                IsDryRun = true,
                SpawnIniContent = serializedIni,
                SpawnIniPath = string.IsNullOrWhiteSpace(targetDir) ? "spawn.ini" : Path.Combine(targetDir, "spawn.ini"),
                Command = cmd,
                Message = reason
            };
        }

        // 1. Copy map to spawnmap.ini to avoid Unicode/space path issues inside YR engine
        if (!string.IsNullOrWhiteSpace(sourceMapPath) && File.Exists(sourceMapPath))
        {
            var destMap = Path.Combine(targetDir, "spawnmap.ini");
            bool isMultiplayer = !spawnIni.GetBool("Settings", "IsSinglePlayer", defaultValue: true);
            SpawnMapPreprocessor.WriteSpawnMap(sourceMapPath, destMap, isMultiplayer);
        }

        // 2. Write spawn.ini
        var spawnIniPath = Path.Combine(targetDir, "spawn.ini");
        spawnIni.SaveFile(spawnIniPath);

        // 3. Non-destructively sync video settings to ra2md.ini
        if (settings.SyncVideoSettingsToRa2MdIni)
        {
            UpdateRa2MdVideoSettings(targetDir, settings);
        }

        // 4. Start game process
        var psi = new ProcessStartInfo
        {
            FileName = cmd.ExecutablePath,
            Arguments = cmd.Arguments,
            WorkingDirectory = targetDir,
            UseShellExecute = true
        };

        var proc = Process.Start(psi);
        return new LaunchResult
        {
            Launched = proc != null,
            IsDryRun = false,
            SpawnIniContent = serializedIni,
            SpawnIniPath = spawnIniPath,
            Command = cmd,
            ProcessId = proc?.Id,
            Message = proc != null
                ? $"已写入 spawn.ini 并启动游戏进程 (PID: {proc.Id})。"
                : "写入 spawn.ini 成功，但启动进程未能返回句柄。"
        };
    }

    public static void UpdateRa2MdVideoSettings(string gameDirectory, LauncherSettings settings) =>
        UpdateGameSettings(gameDirectory, settings, isCylearun: false);

    private static void UpdateGameSettings(string gameDirectory, LauncherSettings settings, bool isCylearun)
    {
        var settingsPath = Path.Combine(gameDirectory, isCylearun ? "RA2CY.ini" : "ra2md.ini");
        var doc = File.Exists(settingsPath) ? IniDocument.LoadFile(settingsPath) : new IniDocument();
        doc.SetValue("Video", "ScreenWidth", settings.ScreenWidth);
        doc.SetValue("Video", "ScreenHeight", settings.ScreenHeight);
        doc.SetValue("Video", "StretchMovies", settings.StretchMovies, "yes", "no");
        // The CY cnc-ddraw profile controls its own window. Enabling both paths
        // leaves the legacy game window white even while the simulation runs.
        var path = Path.Combine(gameDirectory, "ddraw.ini");
        bool wrapperWindow = isCylearun && File.Exists(path) && File.Exists(Path.Combine(gameDirectory, "ddraw.dll"));
        doc.SetValue("Video", "Video.Windowed", settings.WindowedMode && !wrapperWindow, "yes", "no");
        doc.SetValue("Video", "NoWindowFrame", settings.BorderlessWindowed, "yes", "no");
        doc.SetValue("Video", "VideoBackBuffer", settings.BackBufferInVram, "yes", "no");

        static string Volume(int percent) => (Math.Clamp(percent, 0, 100) / 100.0)
            .ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        doc.SetValue("Audio", "ScoreVolume", Volume(settings.MusicVolumePercent));
        doc.SetValue("Audio", "SoundVolume", Volume(settings.SoundVolumePercent));
        doc.SetValue("Audio", "VoiceVolume", Volume(settings.SoundVolumePercent));
        doc.SetValue("Options", "ScrollRate", Math.Clamp(settings.ScrollRate, 0, 6));
        doc.SetValue("Options", "UnitActionLines", settings.UnitActionLines, "yes", "no");
        if (!isCylearun)
        {
            doc.SetValue("Options", "Renderer", settings.Renderer);
            doc.SetValue("Options", "DetailLevel", 2);
            doc.SetValue("Audio", "IsScoreShuffle", "yes");
        }
        doc.SaveFile(settingsPath);

        if (!File.Exists(path)) return;
        var wrapper = IniDocument.LoadFile(path);
        wrapper.SetValue("ddraw", "width", settings.ScreenWidth);
        wrapper.SetValue("ddraw", "height", settings.ScreenHeight);
        wrapper.SetValue("ddraw", "windowed", settings.WindowedMode, "true", "false");
        wrapper.SetValue("ddraw", "border", !settings.BorderlessWindowed, "true", "false");
        wrapper.SaveFile(path);
    }

    private static LaunchCommandInfo MakeInfo(string exePath, string args, string workDir, GameLaunchMethod method) =>
        new()
        {
            ExecutablePath = exePath,
            Arguments = args,
            WorkingDirectory = workDir,
            ResolvedMethod = method,
            ExecutableExists = File.Exists(exePath)
        };
}
