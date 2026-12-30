using System.IO;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Cylearun.Diagnostics;
using Cylearun.Launcher.Controls;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel : IDiagnosticsHost
{
    private IReadOnlyList<RuleOverlayEntry> _scannedOverlays = Array.Empty<RuleOverlayEntry>();
    private readonly List<RuleOverlayEntry> _customOverlays = new();
    private readonly HashSet<string> _checkedOverlays = new(StringComparer.OrdinalIgnoreCase);
    private volatile string[] _activeDiagnosticOverlays = Array.Empty<string>();

    partial void AttachDiagnosticsHooks()
    {
        _launcherService.DiagnosticOverlays = () => _activeDiagnosticOverlays;
        _cncnet.DiagnosticOverlays = () => _activeDiagnosticOverlays;
        RefreshRuleOverlays();
    }

    partial void CollectDiagnosticOverlays(ref IReadOnlyList<string>? overlays) =>
        overlays = _activeDiagnosticOverlays;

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

    public IReadOnlyList<RuleOverlayEntry> AvailableRuleOverlays =>
        _customOverlays.Count == 0 ? _scannedOverlays : _scannedOverlays.Concat(_customOverlays).ToArray();

    public IReadOnlyList<string> ActiveDiagnosticOverlays => _activeDiagnosticOverlays;

    public IReadOnlyList<RuleOverlayEntry> RefreshRuleOverlays()
    {
        _scannedOverlays = RuleOverlayCatalog.ScanGameOptions(Settings.GameDirectory);
        _customOverlays.RemoveAll(c =>
        {
            if (_scannedOverlays.Any(s => s.RelativePath.Equals(c.RelativePath, StringComparison.OrdinalIgnoreCase)))
                return true;
            try
            {
                RuleOverlayCatalog.ResolveUnderRoot(Settings.GameDirectory, c.RelativePath);
                return false;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        });
        RebuildActiveOverlaySnapshot(notifyRoom: false);
        return AvailableRuleOverlays;
    }

    public bool IsDiagnosticOverlayActive(string relativePath) =>
        _checkedOverlays.Contains(relativePath);

    public void SetDiagnosticOverlay(string relativePath, bool enabled)
    {
        bool changed = enabled ? _checkedOverlays.Add(relativePath) : _checkedOverlays.Remove(relativePath);
        if (changed) RebuildActiveOverlaySnapshot(notifyRoom: true);
    }

    public RuleOverlayEntry AddCustomDiagnosticOverlay(string filePath)
    {
        var resolved = RuleOverlayCatalog.ResolveUnderRoot(Settings.GameDirectory, filePath);
        bool existsInScan = _scannedOverlays.Any(s =>
            s.RelativePath.Equals(resolved.RelativePath, StringComparison.OrdinalIgnoreCase));
        if (!existsInScan && !_customOverlays.Any(c =>
                c.RelativePath.Equals(resolved.RelativePath, StringComparison.OrdinalIgnoreCase)))
        {
            _customOverlays.Add(resolved);
        }
        _checkedOverlays.Add(resolved.RelativePath);
        RebuildActiveOverlaySnapshot(notifyRoom: true);
        return resolved;
    }

    public void ClearDiagnosticOverlays()
    {
        if (_checkedOverlays.Count == 0) return;
        _checkedOverlays.Clear();
        RebuildActiveOverlaySnapshot(notifyRoom: true);
    }

    private void RebuildActiveOverlaySnapshot(bool notifyRoom)
    {
        var available = AvailableRuleOverlays;
        var next = available
            .Where(e => _checkedOverlays.Contains(e.RelativePath))
            .Select(e => e.RelativePath)
            .ToArray();
        _checkedOverlays.IntersectWith(available.Select(e => e.RelativePath));
        _activeDiagnosticOverlays = next;

        if (!notifyRoom || !IsInMultiplayerRoom) return;
        if (IsRoomHost)
        {
            if (RoomIdle) OnRulesChanged();
            return;
        }
        if (IsRoomReady)
        {
            _guestReady = null;
            _ = RunLobbyAsync(() => _cncnet.SetGuestReadyAsync(null));
        }
        _ = UpdateReadinessMapsAsync();
    }

    public RuleSourceTrace QueryCurrentRuleSource(string section, string key)
    {
        bool raid = !IsInMultiplayerRoom && IsRaidRoomOpen;
        var map = raid ? RaidMap : SelectedMap;
        var options = raid
            ? MatchOptions with { GameMode = GameMatchOptions.TraditionalMode }
            : MatchOptions with { GameMode = GameModeCatalog.DisplayName(OptGameMode) };
        return MatchRuleFiles.QuerySource(
            Settings.GameDirectory, map, options, IsInMultiplayerRoom, section, key, _activeDiagnosticOverlays);
    }

    public string GenerateCurrentSpawnMapPreview(out byte[] rawBytes, out string summary)
    {
        if (string.IsNullOrWhiteSpace(Settings.GameDirectory) || !Directory.Exists(Settings.GameDirectory))
        {
            rawBytes = Array.Empty<byte>();
            summary = "尚未配置有效的游戏根目录";
            return "请先设置有效的游戏目录后再预览 spawnmap.ini。";
        }
        bool raid = !IsInMultiplayerRoom && IsRaidRoomOpen;
        var map = raid ? RaidMap : SelectedMap;
        if (map == null)
        {
            rawBytes = Array.Empty<byte>();
            summary = "当前未选择遭遇战或房间地图";
            return "请先选择地图。";
        }
        var options = raid
            ? MatchOptions with { GameMode = GameMatchOptions.TraditionalMode }
            : EffectiveOptions(map, network: IsInMultiplayerRoom);
        var rules = MatchRuleFiles.Load(Settings.GameDirectory, map, options, IsInMultiplayerRoom, _activeDiagnosticOverlays);
        byte[] source = !string.IsNullOrWhiteSpace(map.FilePath) && File.Exists(map.FilePath)
            ? File.ReadAllBytes(map.FilePath)
            : Array.Empty<byte>();
        rawBytes = rules.Apply(source);
        summary = $"地图: {map.DisplayName}  ·  RuleHash: {rules.Hash[..12]}…  ·  叠加: {_activeDiagnosticOverlays.Length} 项  ·  {rawBytes.Length:N0} 字节";
        if (rawBytes.Length <= 131_072)
            return Encoding.Latin1.GetString(rawBytes);

        const int slice = 65_536;
        return Encoding.Latin1.GetString(rawBytes, 0, slice) +
               "\r\n; ... [中间地形数据已在预览中省略，点击「导出当前预览」可保存完整 spawnmap.ini] ...\r\n" +
               Encoding.Latin1.GetString(rawBytes, rawBytes.Length - slice, slice);
    }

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

    public void ApplyGameDirectoryOverride(string path)
    {
        if (Settings.GameDirectory == path) return;
        Settings.GameDirectory = path;
        _customOverlays.Clear();
        _checkedOverlays.Clear();
        _activeDiagnosticOverlays = Array.Empty<string>();
        RefreshMaps();
        RefreshSaveGames();
        RefreshRuleOverlays();
        if (IsInMultiplayerRoom) RebuildActiveOverlaySnapshot(notifyRoom: true);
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
}
