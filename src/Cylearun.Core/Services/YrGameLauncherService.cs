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
    public string MapSha1 { get; init; } = "";
    public string RuleHash { get; init; } = "";
    public Task<MatchConclusion>? Completion { get; init; }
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

        bool useModCommand = SettingsService.IsCylearunMod(gameDirectory);
#if DEBUG || DEVELOPER
        useModCommand &= settings.LaunchMethod is GameLaunchMethod.Auto or GameLaunchMethod.Syringe;
#else
        if (settings.LaunchMethod is not (GameLaunchMethod.Auto or GameLaunchMethod.Syringe))
            settings = new LauncherSettings { GameDirectory = gameDirectory };
#endif
        if (useModCommand) return ResolveModCommand(gameDirectory);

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
#if DEBUG || DEVELOPER
            case GameLaunchMethod.Custom:
                var customExe = Path.IsPathRooted(settings.CustomExecutable)
                    ? settings.CustomExecutable
                    : Path.Combine(gameDirectory, settings.CustomExecutable);
                return MakeInfo(customExe, settings.CustomArguments, gameDirectory, GameLaunchMethod.Custom);
#endif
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

        var cmd = ResolveLaunchCommand(targetDir, settings);
        bool isCylearun = SettingsService.IsCylearunMod(targetDir);
        if (isCylearun && !dryRunOnly) ValidateCylearunFiles(cmd);
        return ExecuteLaunch(spawnIni, settings, cmd, sourceMapPath, dryRunOnly, isCylearun);
    }

    public LaunchResult LaunchMission(CampaignMission mission, CampaignDifficulty difficulty, LauncherSettings settings,
        bool dryRunOnly = false)
    {
        string root = settings.GameDirectory;
        using var source = CampaignMissions.OpenCurrent(root, mission);

        string options = ModSettingsPath(root);
        int speed = File.Exists(options) ? IniDocument.LoadFile(options).GetInt("Options", "GameSpeed", 1) : 1;
        var spawn = CampaignMissions.BuildSpawn(mission, difficulty, speed, settings.ScreenHeight);
        var command = ResolveSkirmishCommand(settings);
        if (!dryRunOnly) ValidateCylearunFiles(command);
        // Resources/ClientDefinitions.ini sets CopyMissionsToSpawnmapINI=false.
        return ExecuteLaunch(spawn, settings, command, null, dryRunOnly, isCylearun: true);
    }

    private static LaunchResult ExecuteLaunch(IniDocument spawnIni, LauncherSettings settings,
        LaunchCommandInfo cmd, string? sourceMapPath, bool dryRunOnly, bool isCylearun)
    {
        string targetDir = cmd.WorkingDirectory;
        string serializedIni = spawnIni.Serialize();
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

        // 1. Validate & synchronize the profile read by the selected game BEFORE writing spawn files (ADR 0004).
        if (settings.SyncVideoSettingsToRa2MdIni)
        {
            UpdateGameSettings(targetDir, settings, isCylearun);
        }

        // 2. Copy map to spawnmap.ini to avoid Unicode/space path issues inside YR engine
        if (!string.IsNullOrWhiteSpace(sourceMapPath) && File.Exists(sourceMapPath))
        {
            var destMap = Path.Combine(targetDir, "spawnmap.ini");
            bool isMultiplayer = !spawnIni.GetBool("Settings", "IsSinglePlayer", defaultValue: true);
            SpawnMapPreprocessor.WriteSpawnMap(sourceMapPath, destMap, isMultiplayer);
        }

        // 3. Write spawn.ini
        var spawnIniPath = Path.Combine(targetDir, "spawn.ini");
        spawnIni.SaveFile(spawnIniPath);

        // 4. Start game process
        var psi = new ProcessStartInfo
        {
            FileName = cmd.ExecutablePath,
            Arguments = cmd.Arguments,
            WorkingDirectory = targetDir,
            UseShellExecute = !isCylearun
        };

        using var proc = Process.Start(psi);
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

    public sealed record ModProfileDefaults(
        string CompatibilityRenderer,
        int DetailLevel,
        bool ToolTips,
        bool SidebarCameoText,
        bool ShowDesignatorRange,
        int? VoiceVolumePercent,
        bool InGameMusic,
        bool IsScoreRepeat,
        bool IsScoreShuffle)
    {
        public static readonly ModProfileDefaults Default = new("", 2, true, true, true, null, true, false, true);
    }

    public static ModProfileDefaults ReadModProfileDefaults(string? gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
            return ModProfileDefaults.Default;

        IniDocument doc;
        try
        {
            string settingsPath = RendererService.ResolveModSettingsPath(gameDirectory);
            if (!File.Exists(settingsPath))
                return ModProfileDefaults.Default;

            doc = IniDocument.LoadFile(settingsPath);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
                                       or UnauthorizedAccessException or ArgumentException)
        {
            return ModProfileDefaults.Default;
        }
        int? voicePercent = null;
        string rawVoice = doc.GetValue("Audio", "VoiceVolume").Trim();
        if (double.TryParse(rawVoice, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double parsedVoice))
        {
            voicePercent = Math.Clamp((int)Math.Round(parsedVoice * 100.0), 0, 100);
        }

        return new ModProfileDefaults(
            CompatibilityRenderer: doc.GetValue("Compatibility", "Renderer").Trim(),
            DetailLevel: Math.Clamp(doc.GetInt("Options", "DetailLevel", ModProfileDefaults.Default.DetailLevel), 0, 2),
            ToolTips: doc.GetBool("Options", "ToolTips", ModProfileDefaults.Default.ToolTips),
            SidebarCameoText: doc.GetBool("Options", "SidebarCameoText", ModProfileDefaults.Default.SidebarCameoText),
            ShowDesignatorRange: doc.GetBool("Phobos", "ShowDesignatorRange", ModProfileDefaults.Default.ShowDesignatorRange),
            VoiceVolumePercent: voicePercent,
            InGameMusic: doc.GetBool("Audio", "InGameMusic", ModProfileDefaults.Default.InGameMusic),
            IsScoreRepeat: doc.GetBool("Audio", "IsScoreRepeat", ModProfileDefaults.Default.IsScoreRepeat),
            IsScoreShuffle: doc.GetBool("Audio", "IsScoreShuffle", ModProfileDefaults.Default.IsScoreShuffle));
    }

    public static string ModSettingsPath(string root)
    {
        if (!Directory.Exists(root))
            return Path.Combine(root, SettingsService.IsLightCone(root) ? "RA2LC.ini" : "RA2CY.ini");

        try
        {
            return RendererService.ResolveModSettingsPath(root);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    public static RendererOption? SaveGameSettings(string gameDirectory, LauncherSettings settings,
        RendererOsVersion? osOverride = null)
    {
        RendererOption? applied = null;
        if (RendererService.HasRenderersIni(gameDirectory))
        {
            applied = new RendererService().ApplyRenderer(
                gameDirectory,
                settings.Renderer,
                settings.WindowedMode,
                settings.BorderlessWindowed,
                settings.ScreenWidth,
                settings.ScreenHeight,
                osOverride);
            settings.Renderer = applied.InternalName;
        }

        UpdateGameSettings(gameDirectory, settings, isCylearun: true);
        return applied;
    }

    public static void UpdateGameSettings(string gameDirectory, LauncherSettings settings, bool isCylearun = true)
    {
        string settingsPath;
        try
        {
            settingsPath = isCylearun
                ? ModSettingsPath(gameDirectory)
                : Directory.Exists(gameDirectory)
                    ? GamePathGuard.ResolveSafeChildPath(gameDirectory, "ra2md.ini", singleFileNameOnly: true)
                    : Path.Combine(gameDirectory, "ra2md.ini");
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }

        RendererService.EnsureWritableTargetIfPresent(settingsPath);

        var doc = File.Exists(settingsPath) ? IniDocument.LoadFile(settingsPath) : new IniDocument();
        RendererOption? activeRenderer = isCylearun
            ? new RendererService().TryResolveActiveRendererForSync(
                gameDirectory,
                doc.GetValue("Compatibility", "Renderer"),
                settings.Renderer)
            : null;

        // Preflight wrapper INI destination BEFORE writing settingsPath so an invalid/reparse/read-only wrapper never leaves partial writes.
        string? wrapperPath = null;
        try
        {
            if (activeRenderer != null)
            {
                if (activeRenderer.UsesCustomWrapperWindowSettings && !string.IsNullOrEmpty(activeRenderer.ConfigFileName))
                {
                    wrapperPath = GamePathGuard.ResolveSafeChildPath(
                        gameDirectory, Path.GetFileName(activeRenderer.ConfigFileName), singleFileNameOnly: true);
                }
            }
            else
            {
                wrapperPath = Directory.Exists(gameDirectory)
                    ? GamePathGuard.ResolveSafeChildPath(gameDirectory, "ddraw.ini", singleFileNameOnly: true)
                    : Path.Combine(gameDirectory, "ddraw.ini");
            }
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }

        if (wrapperPath != null)
            RendererService.EnsureWritableTargetIfPresent(wrapperPath);

        doc.SetValue("Video", "ScreenWidth", settings.ScreenWidth);
        doc.SetValue("Video", "ScreenHeight", settings.ScreenHeight);
        doc.SetValue("Video", "StretchMovies", settings.StretchMovies, "yes", "no");
        doc.SetValue("Video", "VideoBackBuffer", settings.BackBufferInVram, "yes", "no");

        if (activeRenderer != null)
        {
            bool hasWrapperFile = wrapperPath != null && File.Exists(wrapperPath);
            string existingComp = doc.GetValue("Compatibility", "Renderer").Trim();
            string rendererNameToWrite = !string.IsNullOrEmpty(existingComp) ? existingComp : activeRenderer.InternalName;
            RendererService.WriteModRendererAndWindowFlags(
                doc,
                rendererNameToWrite,
                settings.WindowedMode,
                settings.BorderlessWindowed,
                hasWrapperFile && activeRenderer.UsesCustomWindowedOption,
                hasWrapperFile && activeRenderer.UsesCustomBorderlessOption);
        }
        else
        {
            // The CY cnc-ddraw profile controls its own window. Enabling both paths
            // leaves the legacy game window white even while the simulation runs.
            var ddrawIniPath = Path.Combine(gameDirectory, "ddraw.ini");
            bool wrapperWindow = isCylearun && File.Exists(ddrawIniPath) && File.Exists(Path.Combine(gameDirectory, "ddraw.dll"));
            string? compRenderer = isCylearun && !string.IsNullOrWhiteSpace(settings.Renderer) &&
                                   (!doc.ContainsSection("Compatibility") || !string.Equals(settings.Renderer, "CNC-DDraw", StringComparison.Ordinal))
                ? settings.Renderer
                : null;
            RendererService.WriteModRendererAndWindowFlags(
                doc,
                compRenderer,
                settings.WindowedMode,
                settings.BorderlessWindowed,
                usesCustomWindowed: wrapperWindow,
                usesCustomBorderless: false);
        }

        static string Volume(int percent) => (Math.Clamp(percent, 0, 100) / 100.0)
            .ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        doc.SetValue("Audio", "ScoreVolume", Volume(settings.MusicVolumePercent));
        doc.SetValue("Audio", "SoundVolume", Volume(settings.SoundVolumePercent));
        if (isCylearun)
        {
            if (settings.VoiceVolumePercent.HasValue)
                doc.SetValue("Audio", "VoiceVolume", Volume(settings.VoiceVolumePercent.Value));
            else if (string.IsNullOrWhiteSpace(doc.GetValue("Audio", "VoiceVolume")))
                doc.SetValue("Audio", "VoiceVolume", Volume(settings.SoundVolumePercent));

            if (settings.InGameMusic.HasValue)
                doc.SetValue("Audio", "InGameMusic", settings.InGameMusic.Value, "yes", "no");
            if (settings.IsScoreRepeat.HasValue)
                doc.SetValue("Audio", "IsScoreRepeat", settings.IsScoreRepeat.Value, "yes", "no");
            if (settings.IsScoreShuffle.HasValue)
                doc.SetValue("Audio", "IsScoreShuffle", settings.IsScoreShuffle.Value, "True", "False");
        }
        else
        {
            doc.SetValue("Audio", "VoiceVolume", Volume(settings.VoiceVolumePercent ?? settings.SoundVolumePercent));
            doc.SetValue("Audio", "IsScoreShuffle", settings.IsScoreShuffle ?? true, "yes", "no");
        }

        doc.SetValue("Options", "ScrollRate", Math.Clamp(settings.ScrollRate, 0, 6));
        doc.SetValue("Options", "UnitActionLines", settings.UnitActionLines, "yes", "no");
        if (isCylearun)
        {
            if (settings.DetailLevel.HasValue)
                doc.SetValue("Options", "DetailLevel", Math.Clamp(settings.DetailLevel.Value, 0, 2));
            if (settings.ToolTips.HasValue)
                doc.SetValue("Options", "ToolTips", settings.ToolTips.Value, "True", "False");
            if (settings.SidebarCameoText.HasValue)
                doc.SetValue("Options", "SidebarCameoText", settings.SidebarCameoText.Value, "yes", "no");
            if (settings.ShowDesignatorRange.HasValue)
                doc.SetValue("Phobos", "ShowDesignatorRange", settings.ShowDesignatorRange.Value, "True", "False");
        }
        else
        {
            doc.SetValue("Options", "Renderer", settings.Renderer);
            doc.SetValue("Options", "DetailLevel", Math.Clamp(settings.DetailLevel ?? 2, 0, 2));
        }

        doc.SaveFile(settingsPath);

        if (wrapperPath == null || !File.Exists(wrapperPath))
            return;

        if (activeRenderer != null)
        {
            var wrapperDoc = IniDocument.LoadFile(wrapperPath);
            RendererService.WriteWrapperWindowSettings(
                wrapperDoc, activeRenderer, settings.WindowedMode, settings.BorderlessWindowed,
                settings.ScreenWidth, settings.ScreenHeight);
            wrapperDoc.SaveFile(wrapperPath);
            return;
        }

        var wrapper = IniDocument.LoadFile(wrapperPath);
        wrapper.SetValue("ddraw", "width", settings.ScreenWidth);
        wrapper.SetValue("ddraw", "height", settings.ScreenHeight);
        wrapper.SetValue("ddraw", "windowed", settings.WindowedMode, "true", "false");
        wrapper.SetValue("ddraw", "border", !settings.BorderlessWindowed, "true", "false");
        wrapper.SaveFile(wrapperPath);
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
