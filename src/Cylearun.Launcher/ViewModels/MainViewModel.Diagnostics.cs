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
    private IReadOnlyList<DiagnosticScenarioEntry> _testScenarios = Array.Empty<DiagnosticScenarioEntry>();
    private readonly Dictionary<string, GameMapInfo> _diagnosticMapsByKey = new(StringComparer.OrdinalIgnoreCase);

    partial void AttachDiagnosticsHooks()
    {
        _launcherService.DiagnosticOverlays = () => _activeDiagnosticOverlays;
        _cncnet.DiagnosticOverlays = () => _activeDiagnosticOverlays;
        RefreshRuleOverlaysCore(notifyRoom: false);
    }

    partial void OnDiagnosticMapsRefreshed() => RebuildTestScenariosCore();

    partial void AllowDiagnosticMapWhenPreviewOnly(GameMapInfo? map, ref bool allowed)
    {
        allowed = map != null && _diagnosticMapsByKey.Values.Any(m => ReferenceEquals(m, map));
    }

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

    public IReadOnlyList<RuleOverlayEntry> RefreshRuleOverlays() =>
        RefreshRuleOverlaysCore(notifyRoom: true);

    private IReadOnlyList<RuleOverlayEntry> RefreshRuleOverlaysCore(bool notifyRoom)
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
        RebuildActiveOverlaySnapshot(notifyRoom);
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
        if (!IsInMultiplayerRoom && IsLoadSaveOpen)
        {
            rawBytes = Array.Empty<byte>();
            summary = "读档模式直接加载 .SAV 存档，不生成 spawnmap.ini";
            return "; 当前处于载入存档界面：直接加载所选 .SAV 存档，不会生成或覆盖 spawnmap.ini。";
        }

        if (!IsInMultiplayerRoom && CurrentScreen == AppScreen.Campaign)
        {
            rawBytes = Array.Empty<byte>();
            summary = "战役 / 测试关卡直接通过 Scenario 启动，不生成 spawnmap.ini";
            return "; 当前处于战役 / 测试关卡界面：启动器直接加载关卡 Scenario 原文件，不会生成或覆盖 spawnmap.ini。";
        }

        if (string.IsNullOrWhiteSpace(Settings.GameDirectory) || !Directory.Exists(Settings.GameDirectory))
            throw new DirectoryNotFoundException("请先设置有效的游戏目录后再预览 spawnmap.ini。");

        bool raid = !IsInMultiplayerRoom && IsRaidRoomOpen;
        var map = raid ? RaidMap : SelectedMap;
        if (map == null || string.IsNullOrWhiteSpace(map.FilePath) || !File.Exists(map.FilePath))
            throw new FileNotFoundException("未找到所选地图文件，无法生成 spawnmap.ini 预览。");

        byte[] source = YrGameLauncherService.ReadVerifiedMap(map);
        var options = raid
            ? MatchOptions with { GameMode = GameMatchOptions.TraditionalMode }
            : EffectiveOptions(map, network: IsInMultiplayerRoom);
        var rules = MatchRuleFiles.Load(Settings.GameDirectory, map, options, IsInMultiplayerRoom, _activeDiagnosticOverlays);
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
        RefreshRuleOverlaysCore(notifyRoom: IsInMultiplayerRoom);
        if (IsSettingsOpen)
        {
            IsSettingsOpen = false;
            IsSettingsOpen = true;
        }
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

    public IReadOnlyList<DiagnosticScenarioEntry> AvailableTestScenarios => _testScenarios;

    public IReadOnlyList<DiagnosticScenarioEntry> RefreshTestScenarios()
    {
        if (!IsInMultiplayerRoom && !_skirmishRunning)
        {
            // RefreshMaps reloads LightConeMaps.ini / CylearunMaps.ini definitions and fresh file digests,
            // and triggers OnDiagnosticMapsRefreshed -> RebuildTestScenariosCore().
            RefreshMaps();
            return _testScenarios;
        }
        return RebuildTestScenariosCore();
    }

    private IReadOnlyList<DiagnosticScenarioEntry> RebuildTestScenariosCore()
    {
        _diagnosticMapsByKey.Clear();
        if (string.IsNullOrWhiteSpace(Settings.GameDirectory) || !Directory.Exists(Settings.GameDirectory))
        {
            _testScenarios = Array.Empty<DiagnosticScenarioEntry>();
            return _testScenarios;
        }

        string fullRoot = Path.GetFullPath(Settings.GameDirectory);
        var textTestMissions = CampaignMissions.Read(Settings.GameDirectory)
            .Where(m => m.Group.Equals("TEXT_TEST", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var excludedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in textTestMissions)
        {
            if (!string.IsNullOrWhiteSpace(m.Scenario))
            {
                try { excludedPaths.Add(Path.GetFullPath(Path.Combine(fullRoot, m.Scenario.Replace('/', '\\')))); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { }
            }
        }

        var testEntries = new List<DiagnosticScenarioEntry>();
        var survivalEntries = new List<DiagnosticScenarioEntry>();

        string RelativeToRoot(string path, string fallback)
        {
            if (string.IsNullOrWhiteSpace(path)) return fallback;
            try
            {
                string rel = Path.GetRelativePath(fullRoot, Path.GetFullPath(path)).Replace('/', '\\');
                if (!Path.IsPathRooted(rel) && !rel.StartsWith("..", StringComparison.Ordinal))
                    return rel;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { }
            return fallback;
        }

        void AddMapEntry(GameMapInfo map, DiagnosticScenarioKind kind)
        {
            string relPath = RelativeToRoot(map.FilePath, map.CatalogKey.Replace('/', '\\'));
            string key = "map:" + relPath;
            if (_diagnosticMapsByKey.ContainsKey(key)) return;
            _diagnosticMapsByKey[key] = map;
            if (!string.IsNullOrWhiteSpace(map.FilePath))
                excludedPaths.Add(Path.GetFullPath(map.FilePath));

            string title = !string.IsNullOrWhiteSpace(map.CatalogDescription) ? map.CatalogDescription : map.DisplayName;
            string modes = string.Join(", ", map.Modes.Select(GameModeCatalog.DisplayName));
            bool available = !string.IsNullOrWhiteSpace(map.FilePath) && File.Exists(map.FilePath);
            var entry = new DiagnosticScenarioEntry(
                key,
                kind,
                title,
                relPath,
                modes,
                available,
                available ? "" : "地图文件不存在");
            if (kind == DiagnosticScenarioKind.TestMap) testEntries.Add(entry);
            else survivalEntries.Add(entry);
        }

        if (!_previewMapsOnly)
        {
            foreach (var map in AllMaps)
            {
                string probe = (!string.IsNullOrWhiteSpace(map.CatalogKey)
                    ? map.CatalogKey
                    : RelativeToRoot(map.FilePath, "")).Replace('/', '\\');
                if (probe.StartsWith(@"Maps\Test\", StringComparison.OrdinalIgnoreCase))
                    AddMapEntry(map, DiagnosticScenarioKind.TestMap);
                else if (probe.StartsWith(@"Maps\Survival\", StringComparison.OrdinalIgnoreCase))
                    AddMapEntry(map, DiagnosticScenarioKind.SurvivalMap);
            }
        }

        foreach (var unindexedTest in _mapService.LoadUnindexedDiagnosticMaps(Settings.GameDirectory, "Test", excludedPaths))
            AddMapEntry(unindexedTest, DiagnosticScenarioKind.TestMap);
        foreach (var unindexedSurvival in _mapService.LoadUnindexedDiagnosticMaps(Settings.GameDirectory, "Survival", excludedPaths))
            AddMapEntry(unindexedSurvival, DiagnosticScenarioKind.SurvivalMap);

        var ordered = new List<DiagnosticScenarioEntry>(
            testEntries.Count + survivalEntries.Count + textTestMissions.Length);
        ordered.AddRange(testEntries.OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase));
        ordered.AddRange(survivalEntries.OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase));
        foreach (var m in textTestMissions)
        {
            ordered.Add(new DiagnosticScenarioEntry(
                "mission:" + m.Code,
                DiagnosticScenarioKind.TextTestMission,
                $"{m.Code} · {m.Title}",
                m.Scenario.Replace('/', '\\'),
                string.IsNullOrWhiteSpace(m.Chapter) ? "Text_Test" : m.Chapter,
                m.Available,
                m.Problem));
        }

        _testScenarios = ordered;
        return _testScenarios;
    }

    public void SelectTestScenario(string key)
    {
        if (IsInMultiplayerRoom)
            throw new InvalidOperationException("请先离开联机房间后再切换单机测试地图或测试关卡。");
        if (_skirmishRunning)
            throw new InvalidOperationException("对局正在运行，请先退出当前对局。");

        var entry = _testScenarios.FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            RebuildTestScenariosCore();
            entry = _testScenarios.FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("未找到指定的测试地图或测试关卡。");
        }

        CloseAllOverlays();
        ActiveRaid = null;

        if (entry.Kind == DiagnosticScenarioKind.TextTestMission)
        {
            string code = entry.Key["mission:".Length..];
            CurrentScreen = AppScreen.Campaign;
            if (CampaignSubPage != CampaignSubPage.Archives)
                CampaignSubPage = CampaignSubPage.Archives;
            else
                RefreshInstalledCampaigns();

            SelectedArchive = ArchiveMissions.FirstOrDefault(m => m.Code.Equals(code, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"未找到 Text_Test 测试关卡 {code}。");
            return;
        }

        if (!_diagnosticMapsByKey.TryGetValue(entry.Key, out var map) ||
            string.IsNullOrWhiteSpace(map.FilePath) || !File.Exists(map.FilePath))
            throw new FileNotFoundException("未找到所选测试地图文件，请刷新列表。");

        string primaryMode = GameModeCatalog.DisplayName(map.Modes.FirstOrDefault() ?? GameMatchOptions.TraditionalMode);
        CommitMapChoice(map, primaryMode);
        AdjustSkirmishSlotsForDiagnosticMap(map, primaryMode);
        CurrentScreen = AppScreen.Skirmish;
    }

    private void AdjustSkirmishSlotsForDiagnosticMap(GameMapInfo map, string mode)
    {
        var modeDef = map.GetMode(mode);
        int CountCombatants() => SkirmishSlots.Count(s => s.IsOccupied && !s.IsObserver);

        if (CountCombatants() > map.MaxPlayers)
        {
            for (int i = SkirmishSlots.Count - 1; i >= 0 && CountCombatants() > map.MaxPlayers; i--)
            {
                if (!SkirmishSlots[i].IsBot) continue;
                if (i >= 2) SkirmishSlots.RemoveAt(i);
                else SkirmishSlots[i].State = SlotState.Empty;
            }
        }
        else if (CountCombatants() < map.MinPlayers && modeDef?.HumanPlayersOnly != true && modeDef?.IsCoop != true)
        {
            var human = SkirmishSlots.FirstOrDefault(s => s.IsHuman);
            if (human != null && AllowTeams && human.Model.Team == PlayerTeam.None)
                human.Team = PlayerTeam.A;

            foreach (var empty in SkirmishSlots.Where(s => s.IsEmpty).ToArray())
            {
                if (CountCombatants() >= map.MinPlayers) break;
                empty.State = SlotState.Bot;
                if (AllowTeams)
                    empty.Team = human?.Model.Team == PlayerTeam.B ? PlayerTeam.A : PlayerTeam.B;
            }
            while (CountCombatants() < map.MinPlayers && CanAddSkirmishSlot)
            {
                AddSkirmishSlot();
                var added = SkirmishSlots[^1];
                if (AllowTeams)
                    added.Team = human?.Model.Team == PlayerTeam.B ? PlayerTeam.A : PlayerTeam.B;
            }
        }
        RefreshRules();
    }

    public async Task LaunchTestScenarioAsync(string key)
    {
        SelectTestScenario(key);
        if (!CanPlayCurrentVersion())
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(StatusMessage) ? "当前版本状态不允许启动游戏。" : StatusMessage);
        if (IsLocalGameRunning())
            throw new InvalidOperationException("游戏正在运行，请先退出当前对局。");

        if (key.StartsWith("mission:", StringComparison.OrdinalIgnoreCase))
        {
            if (SelectedArchive is not { } mission)
                throw new InvalidOperationException("未找到指定的 Text_Test 测试关卡。");
            if (!mission.Available)
                throw new InvalidOperationException($"测试关卡不可用：{mission.Problem}");
            if (!LaunchGame(() => _launcherService.LaunchMission(mission, SelectedCampaignDifficulty, Settings),
                    mission.Title, "战役", "—", out var missionError))
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(missionError) ? StatusMessage : missionError);
            }
            return;
        }

        var (launched, error) = await PlaySkirmishCoreAsync(raid: false);
        if (!launched)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? StatusMessage : error);
    }
}
