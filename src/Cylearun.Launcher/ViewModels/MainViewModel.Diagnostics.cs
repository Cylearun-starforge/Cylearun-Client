using System.IO;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Cylearun.Diagnostics;
using Cylearun.Launcher.Controls;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel : IDiagnosticsHost
{
    public string CurrentStatusSummary
    {
        get
        {
            var command = _launcherService.ResolveSkirmishCommand(Settings);
            return command.ExecutableExists ? command.DisplayCommandLine : "未找到游戏程序";
        }
    }

    public bool OfficialYrChannelsEnabled => _cncnet.IncludeOfficialYrChannels;
    public bool ShowPolygonWireframes
    {
        get => AlphaImageButton.ShowDebugWireframe;
        set => AlphaImageButton.SetDebugWireframeVisible(value);
    }

    public event Action<bool, string>? RawIrcTraffic
    {
        add => _cncnet.RawIrcTraffic += value;
        remove => _cncnet.RawIrcTraffic -= value;
    }

    public string GenerateCurrentSpawnIniPreview(out string commandLine)
    {
        if (!IsInMultiplayerRoom && !IsRaidRoomOpen)
        {
            var preview = PrepareSkirmish(preview: true);
            commandLine = preview.Command.DisplayCommandLine;
            return preview.SpawnIniContent;
        }
        var tunnel = SelectedTunnel ?? ActiveRoomSession?.Tunnel;
        var config = IsInMultiplayerRoom ? new NetworkMatchSessionConfig
        {
            LocalPlayerName = ActiveIrcNick, IsHost = IsRoomHost, GameId = 1, LocalPort = 1234,
            TunnelIp = tunnel?.Address ?? "127.0.0.1", TunnelPort = tunnel?.Port ?? 50000
        } : null;
        var slots = IsRaidRoomOpen ? RaidSlots : SkirmishSlots;
        var ini = SpawnIniBuilder.BuildMatchIni(config == null ? slots.Select(s => s.Model).ToList() : OccupiedSlots(),
            MatchOptions, SelectedMap, isSinglePlayer: config == null, networkSession: config);
        var result = _launcherService.Launch(ini, Settings, dryRunOnly: true);
        commandLine = result.Command.DisplayCommandLine;
        return result.SpawnIniContent;
    }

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
        HandleLaunchResult(_launcherService.Launch(ini, Settings), Path.GetFileName(savePath), "载入存档", "—");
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
}
