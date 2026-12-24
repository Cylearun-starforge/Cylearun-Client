using System.IO;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Cylearun.Diagnostics;
using Cylearun.Launcher.Controls;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel : IDiagnosticsHost
{
#if DEBUG
    public string CurrentStatusSummary
    {
        get
        {
            var command = _launcherService.ResolveSkirmishCommand(Settings);
            return command.ExecutableExists ? command.DisplayCommandLine : "未找到游戏程序";
        }
    }

    public bool OfficialYrChannelsEnabled => _cncnet.IncludeOfficialYrChannels;
#endif
    public bool ShowPolygonWireframes
    {
        get => AlphaImageButton.ShowDebugWireframe;
        set => AlphaImageButton.SetDebugWireframeVisible(value);
    }

#if DEBUG
    public event Action<bool, string>? RawIrcTraffic
    {
        add => _cncnet.RawIrcTraffic += value;
        remove => _cncnet.RawIrcTraffic -= value;
    }
#endif

    public string GenerateCurrentSpawnIniPreview(out string commandLine)
    {
        if (!IsInMultiplayerRoom && IsLoadSaveOpen)
        {
            commandLine = "";
            if (SelectedSaveGame is not { } save) return "请先选择存档。";
            // F12 refreshes every 600 ms. Reserve the full scan and content hash for launch.
            const string changed = "存档已更改或移除，请刷新列表后重新选择。";
            try
            {
                var file = new FileInfo(save.FullPath);
                if (!file.Exists || file.Length != save.FileSizeBytes || file.LastWriteTime != save.LastModified ||
                    file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return changed;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return changed; }
            var saveIni = SpawnIniBuilder.BuildLoadSaveIni(save.FileName, Username);
            var savePreview = _launcherService.Launch(saveIni, Settings, dryRunOnly: true);
            commandLine = savePreview.Command.DisplayCommandLine;
            return savePreview.SpawnIniContent;
        }
        if (!IsInMultiplayerRoom && CurrentScreen == AppScreen.Campaign)
        {
            commandLine = "";
            if (CampaignSubPage == CampaignSubPage.FanMissions && CanStartFanMission && SelectedFanMission != null)
            {
                var legacy = SpawnIniBuilder.BuildCampaignIni(SelectedFanMission, SelectedCampaignDifficulty, Username);
                var demo = _launcherService.Launch(legacy, Settings, dryRunOnly: true);
                commandLine = demo.Command.DisplayCommandLine;
                return demo.SpawnIniContent;
            }
            if (ResolveMission(null) is not { Available: true } mission) return "请先选择已安装的战役关卡。";
            try
            {
                var missionPreview = _launcherService.LaunchMission(mission, SelectedCampaignDifficulty, Settings, dryRunOnly: true);
                commandLine = missionPreview.Command.DisplayCommandLine;
                return missionPreview.SpawnIniContent;
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return "战役目录或关卡无法读取，请返回战役列表重新选择。";
            }
        }
        if (!IsInMultiplayerRoom)
        {
            var preview = PrepareSkirmish(preview: true, raid: IsRaidRoomOpen);
            commandLine = preview.Command.DisplayCommandLine;
            return preview.SpawnIniContent;
        }
        var tunnel = SelectedTunnel ?? ActiveRoomSession?.Tunnel;
        var config = new NetworkMatchSessionConfig
        {
            LocalPlayerName = ActiveIrcNick, IsHost = IsRoomHost, GameId = 1, LocalPort = 1234,
            TunnelIp = tunnel?.Address ?? "127.0.0.1", TunnelPort = tunnel?.Port ?? 50000
        };
        var ini = SpawnIniBuilder.BuildMatchIni(OccupiedSlots(), MatchOptions, SelectedMap,
            isSinglePlayer: false, networkSession: config);
        var result = _launcherService.LaunchSkirmish(ini, Settings, SelectedMap, dryRunOnly: true);
        commandLine = result.Command.DisplayCommandLine;
        return result.SpawnIniContent;
    }

#if DEBUG
    public void ApplyGameDirectoryOverride(string path)
    {
        if (Settings.GameDirectory == path) return;
        Settings.GameDirectory = path;
        RefreshMaps();
        RefreshSaveGames();
    }

    public string? AutoDetectGameDirectory() => SettingsService.AutoDetectGameDirectory();

    public void UpdateLaunchProtocol(GameLaunchMethod method, string customExe, string customArgs)
    {
        Settings.LaunchMethod = method;
        Settings.CustomExecutable = customExe;
        Settings.CustomArguments = customArgs;
    }

    public void LoadExternalSaveFile(string savePath)
    {
        if (!Directory.Exists(Settings.GameDirectory)) throw new DirectoryNotFoundException("请先设置游戏目录");
        var folder = Path.Combine(Settings.GameDirectory, "Saved Games");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Path.GetFileName(savePath));
        if (!string.Equals(target, savePath, StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(target)) target = Path.Combine(folder, $"CY{Guid.NewGuid():N}.SAV");
            File.Copy(savePath, target);
            RefreshSaveGames();
        }
        var ini = SpawnIniBuilder.BuildLoadSaveIni(target, Username);
        LaunchGame(ini, Path.GetFileName(savePath), "载入存档", "—");
    }

    public Task SetOfficialYrChannelsEnabledAsync(bool enabled) =>
        _cncnet.SetDiagnosticOfficialChannelEnabledAsync(enabled, _lifetime.Token);

    public void InjectOfflineDemoRooms()
    {
        if (_cncnet.IsConnected || IsCnCNetConnecting || SuppressAutoConnect) return;
        SuppressAutoConnect = true;
        AllRooms.Clear();
        SeedPreviewLobbyForScreenshot();
        RefreshWatchlist();
        CurrentScreen = AppScreen.MultiplayerLobby;
    }
#endif
}
