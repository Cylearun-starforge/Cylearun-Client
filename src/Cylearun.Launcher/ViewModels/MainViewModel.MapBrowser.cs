using System.IO;
using System.Windows.Input;
using Cylearun.Core.Models;
using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    private IReadOnlyList<GameMapInfo> _customMaps = Array.Empty<GameMapInfo>();
    private IEnumerable<GameMapInfo> InstalledRoomCustomMaps()
    {
        if (!Directory.Exists(Settings.GameDirectory) || SettingsService.IsLightCone(Settings.GameDirectory) != IsLightCone)
            return Array.Empty<GameMapInfo>();
        string folder = Path.GetFullPath(Path.Combine(Settings.GameDirectory, "Maps", "Custom"));
        return _customMaps.Where(map =>
            string.Equals(Path.GetDirectoryName(map.FilePath), folder, StringComparison.OrdinalIgnoreCase));
    }

    private int _playerFilter;
    private bool _favoritesOnly;
    private bool _isModeSelectOpen;
    private string? _pendingMode;
    private string _modeSearch = "";
    private string _customMapStatus = "";

    public string CustomMapStatus
    {
        get => _customMapStatus;
        private set => SetProperty(ref _customMapStatus, value);
    }

    public void RefreshCustomMaps()
    {
        if (ActiveRoomSession is { IsHost: false, UsesFullOptions: true })
        {
            RefreshCustomMapsCommand.Execute(null);
            return;
        }
        if (!IsMapSelectOpen || !ShowUnofficialMaps || !CanBrowseCustomMaps || _skirmishRunning) return;
        if (_previewMapsOnly)
        {
            CustomMapStatus = "请先在游戏设置中选择完整游戏目录。";
            return;
        }
        var path = MapBrowserSelected?.FilePath;
        _customMaps = _mapService.LoadCustomMaps(Settings.GameDirectory, IsRoomHost ? SelectedMap : null);
        _ = UpdateReadinessMapsAsync();
        // A replacement at the same path remains a candidate until the player confirms it.
        ApplyMapFilter();
        var previous = FilteredMaps.FirstOrDefault(m => m.FilePath == path);
        if (previous != null) MapBrowserSelected = previous;
        OnPropertyChanged(nameof(ModeCards));
        CustomMapStatus = _customMaps.Count == 0 ? "未找到可用地图，请检查 Maps\\Custom 目录和地图格式。"
            : $"已读取 {_customMaps.Count} 张非官方地图，当前筛选显示 {FilteredMaps.Count} 张。";
    }

    public void RefreshIntelligence()
    {
        if (SelectedMap is not { } current || IsInMultiplayerRoom || _skirmishRunning) return;
        try
        {
            var updated = MapIntelligenceFile.Refresh(current);
            int index = AllMaps.IndexOf(current);
            if (index >= 0) AllMaps[index] = updated;
            else _customMaps = _customMaps.Select(m => m == current ? updated : m).ToArray();
            _ = UpdateReadinessMapsAsync();
            SelectedMap = updated;
            MapBrowserSelected = updated;
            ApplyMapFilter();
            StatusMessage = "已重新读取战场情报。";
        }
        catch (InvalidDataException ex) { StatusMessage = ex.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusMessage = "读取失败，已保留当前情报。请检查地图及情报文件。";
        }
    }

    public string ModeSearch
    {
        get => _modeSearch;
        set { if (SetProperty(ref _modeSearch, value)) OnPropertyChanged(nameof(ModeCards)); }
    }

    private string BrowserMode => _pendingMode ?? OptGameMode;
    public bool CanBrowseCustomMaps => BrowserMode == GameMatchOptions.TraditionalMode &&
        (!IsInMultiplayerRoom || (!_previewMapsOnly && ActiveRoomSession is { IsHost: true, UsesFullOptions: true }));
    public string CurrentModeTitle => ModeTitle(OptGameMode);
    public string BrowserModeTitle => ModeTitle(BrowserMode);
    public string CurrentModeHint => (AllowTeams, !AllowAllianceChanges && !OptAllyInGame) switch
    {
        (false, true) => "所有参战者各自为战，无法组队或在游戏中结盟。",
        (true, true) => "可以在开局前组队，游戏中无法更改结盟关系。",
        (false, false) => "当前模式或地图不允许在开局前组队。",
        _ => "部署基地，采集资源，组建部队。在战场上击败敌方电脑。"
    };

    // The room and saved selections keep the stable key even when a label is translated.
    public IReadOnlyList<ChoiceOption<string?>> GameModeChoices { get; private set; } = Array.Empty<ChoiceOption<string?>>();
    public string CurrentModeLabel => GameModeChoices.FirstOrDefault(item => item.Key == OptGameMode)?.Value ?? OptGameMode;

    private string ModeTitle(string mode)
    {
        var label = GameModeChoices.FirstOrDefault(item => item.Key == mode)?.Value;
        return !string.IsNullOrWhiteSpace(label) && label != mode
            ? label : GameModeCatalog.CatalogId(mode).Replace("-", " · ");
    }

    private void RefreshModeBindings()
    {
        OnPropertyChanged(nameof(GameModeOptions));
        OnPropertyChanged(nameof(OptGameMode));
        OnPropertyChanged(nameof(CurrentModeTitle));
        OnPropertyChanged(nameof(CurrentModeLabel));
        OnPropertyChanged(nameof(CurrentModeHint));
        OnPropertyChanged(nameof(BrowserModeTitle));
        OnPropertyChanged(nameof(CanPickRandomMap));
        OnPropertyChanged(nameof(ModeCards));
    }

    public record ModeCard(string Id, string Name, string Summary);
    public IEnumerable<ModeCard> ModeCards
    {
        get
        {
            var maps = AllMaps.Concat(_customMaps).ToList();
            var term = ModeSearch.Trim();
            foreach (var mode in GameModeCatalog.Candidates(maps))
            {
                var matches = maps.Where(m => m.SupportsMode(mode)).ToList();
                if (matches.Count == 0) continue;
                string title = ModeTitle(mode);
                if (!title.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                    !mode.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                    !matches.Any(m => m.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase))) continue;
                yield return new ModeCard(mode, title, $"{matches.Count} 张地图" +
                    (mode == OptGameMode ? "    /    当前模式" : ""));
            }
        }
    }

    public bool IsModeSelectOpen
    {
        get => _isModeSelectOpen;
        set
        {
            if (!SetProperty(ref _isModeSelectOpen, value) || !value) return;
            ModeSearch = "";
            OnPropertyChanged(nameof(ModeCards));
        }
    }

    public bool FavoritesOnly
    {
        get => _favoritesOnly;
        set { if (SetProperty(ref _favoritesOnly, value)) ApplyMapFilter(); }
    }

    public IReadOnlyList<string> MapPlayerCounts { get; } = new[] { "全部人数", "2 人", "3 人", "4 人", "5 人", "6 人", "7 人", "8 人" };

    public int MapPlayerFilter
    {
        get => _playerFilter;
        set { if (SetProperty(ref _playerFilter, value)) ApplyMapFilter(); }
    }

    private bool HasVisibleMap() => MapBrowserSelected != null && MapBrowserSelected.SupportsMode(BrowserMode)
        && FilteredMaps.Contains(MapBrowserSelected)
        && (!IsInMultiplayerRoom || (IsRoomHost && (AllMaps.Contains(MapBrowserSelected) ||
            (CanBrowseCustomMaps && _customMaps.Contains(MapBrowserSelected)))));
    private static string FavoriteKey(GameMapInfo map)
    {
        if (!map.IsOfficial) return "Custom/" + map.Id;
        if (!string.IsNullOrWhiteSpace(map.CatalogKey))
        {
            string normalized = map.CatalogKey.Replace('\\', '/');
            return normalized.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase) &&
                   normalized.IndexOf('/', 5) > 5
                ? normalized[5..]
                : normalized;
        }
        return "Battle/" + map.Id;
    }

    public string FavoriteAction => MapBrowserSelected != null && IsFavorite(MapBrowserSelected) ? "取消收藏" : "收藏地图";
    private bool IsFavorite(GameMapInfo map) => Settings.FavoriteMaps.Contains(FavoriteKey(map), StringComparer.OrdinalIgnoreCase);

    public void ToggleMapFavorite()
    {
        if (MapBrowserSelected is not { } map || !HasVisibleMap()) return;
        string key = FavoriteKey(map);
        bool remove = IsFavorite(map);
        if (remove) Settings.FavoriteMaps.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        else Settings.FavoriteMaps.Add(key);
        try { SaveSettings(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (remove) Settings.FavoriteMaps.Add(key);
            else Settings.FavoriteMaps.Remove(key);
            StatusMessage = "无法保存地图收藏，请检查用户目录。";
        }
        OnPropertyChanged(nameof(FavoriteAction));
        ApplyMapFilter();
    }

    public void ResetMapFilter()
    {
        MapSearchText = "";
        MapPlayerFilter = 0;
        FavoritesOnly = false;
    }

    public bool CanPickRandomMap => RandomMapChoices().Any();

    private IEnumerable<GameMapInfo> RandomMapChoices()
    {
        if (!IsMapSelectOpen || !CanEditRules || _skirmishRunning || _previewMapsOnly)
            return Array.Empty<GameMapInfo>();
        // A host can choose a map before the first opponent joins. Observers need no starts.
        int players = Math.Max(2, IsInMultiplayerRoom ? RoomCombatants :
            SkirmishSlots.Count(slot => slot.IsOccupied && !slot.IsObserver));
        return FilteredMaps.Where(map => map.SupportsMode(BrowserMode) &&
            map.MinPlayers <= players && players <= map.MaxPlayers && File.Exists(map.FilePath));
    }

    public void PickRandomMap()
    {
        var choices = RandomMapChoices().Where(map => map != MapBrowserSelected).ToList();
        while (choices.Count > 0)
        {
            int index = Random.Shared.Next(choices.Count);
            var candidate = choices[index];
            try
            {
                using var file = RoomMapFile.OpenSelected(IsInMultiplayerRoom ? RoomMaps : FilteredMaps, candidate, BrowserMode);
                MapBrowserSelected = file.Map;
                return;
            }
            catch (InvalidOperationException)
            {
                // A map may have been removed or replaced while the picker was open.
                choices.RemoveAt(index);
            }
        }
    }

    public void ChooseMode(string mode)
    {
        if (IsInMultiplayerRoom || !AllMaps.Concat(_customMaps).Any(map => map.SupportsMode(mode))) return;
        _pendingMode = GameModeCatalog.DisplayName(mode);
        OnPropertyChanged(nameof(BrowserModeTitle));
        IsModeSelectOpen = false;
        ResetMapFilter();
        if (IsMapSelectOpen) ApplyMapFilter();
        else IsMapSelectOpen = true;
        var term = ModeSearch.Trim();
        if (term.Length == 0) return;
        var match = AllMaps.Concat(_customMaps)
            .Where(map => map.SupportsMode(mode) && map.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(map => map.DisplayName.Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(map => map.IsOfficial != ShowUnofficialMaps).FirstOrDefault();
        if (match == null) return;
        ShowUnofficialMaps = !match.IsOfficial;
        MapSearchText = term;
        MapBrowserSelected = match;
    }

    private void CommitMapChoice(GameMapInfo map, string mode)
    {
        // Keep the previous game intact until a compatible map passes the seat checks.
        bool changed = OptGameMode != mode;
        MatchOptions.GameMode = mode;
        if (changed) RefreshModeBindings();
        if (SelectedMap != map) SelectedMap = map;
        else if (changed) OnRulesChanged();
    }

    private void ApplyMapFilter()
    {
        CustomMapStatus = "";
        var selected = MapBrowserSelected;
        var kw = MapSearchText.Trim();
        var count = MapPlayerFilter + 1;
        FilteredMaps.Clear();
        var catalog = CanBrowseCustomMaps ? AllMaps.Concat(_customMaps) : AllMaps;
        foreach (var m in catalog)
        {
            if (!m.SupportsMode(BrowserMode)) continue;
            if (m.IsOfficial == ShowUnofficialMaps || (FavoritesOnly && !IsFavorite(m))) continue;
            if (count > 1 && (count < m.MinPlayers || count > m.MaxPlayers)) continue;
            if (kw.Length > 0 && !new[] { m.DisplayName, m.Id, m.Author, m.Theater, BrowserModeTitle }
                    .Any(term => term.Contains(kw, StringComparison.OrdinalIgnoreCase))) continue;
            FilteredMaps.Add(m);
        }
        MapBrowserSelected = selected != null && FilteredMaps.Contains(selected) ? selected : FilteredMaps.FirstOrDefault();
        OnPropertyChanged(nameof(CanPickRandomMap));
        CommandManager.InvalidateRequerySuggested();
    }
}
