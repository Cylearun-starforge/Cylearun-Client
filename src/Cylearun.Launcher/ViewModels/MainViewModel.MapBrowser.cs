using System.IO;
using System.Windows.Input;
using Cylearun.Core.Models;
using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    private IReadOnlyList<GameMapInfo> _customMaps = Array.Empty<GameMapInfo>();
    private int _playerFilter;
    private bool _favoritesOnly;
    private bool _isModeSelectOpen;
    private string _modeSearch = "";
    private string _customMapStatus = "";

    public string CustomMapStatus
    {
        get => _customMapStatus;
        private set => SetProperty(ref _customMapStatus, value);
    }

    public void RefreshCustomMaps()
    {
        if (!IsMapSelectOpen || !ShowUnofficialMaps || IsInMultiplayerRoom || _skirmishRunning) return;
        if (_previewMapsOnly)
        {
            CustomMapStatus = "请先在游戏设置中选择完整游戏目录。";
            return;
        }
        var path = MapBrowserSelected?.FilePath;
        _customMaps = _mapService.LoadCustomMaps(Settings.GameDirectory);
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

    public record ModeCard(string Name, string Summary, bool Playable);
    public IEnumerable<ModeCard> ModeCards
    {
        get
        {
            const string traditional = "标准对决-传统";
            var maps = AllMaps.Concat(_customMaps).ToList();
            var term = ModeSearch.Trim();
            foreach (var mode in maps.SelectMany(m => m.CatalogModes).Prepend(traditional).Distinct())
            {
                var matches = maps.Where(m => m.CatalogModes.Contains(mode)).ToList();
                if (!mode.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                    !matches.Any(m => m.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase))) continue;
                yield return new ModeCard(mode.Replace("-", " · "), $"{matches.Count} 张地图    /    " +
                    (mode == traditional ? "当前模式" : "尚未开放"), mode == traditional);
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

    private bool HasVisibleMap() => MapBrowserSelected != null && FilteredMaps.Contains(MapBrowserSelected)
        && (!IsInMultiplayerRoom || (IsRoomHost && AllMaps.Contains(MapBrowserSelected)));
    private static string FavoriteKey(GameMapInfo map) => (map.IsOfficial ? "Battle/" : "Custom/") + map.Id;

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

    public void ChooseTraditionalMode()
    {
        IsModeSelectOpen = false;
        ResetMapFilter();
        IsMapSelectOpen = true;
        var term = ModeSearch.Trim();
        if (term.Length == 0) return;
        var match = AllMaps.Concat(_customMaps)
            .Where(map => map.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(map => map.DisplayName.Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(map => map.IsOfficial != ShowUnofficialMaps).FirstOrDefault();
        if (match == null) return;
        ShowUnofficialMaps = !match.IsOfficial;
        MapSearchText = term;
        MapBrowserSelected = match;
    }

    private void ApplyMapFilter()
    {
        CustomMapStatus = "";
        var selected = MapBrowserSelected;
        var kw = MapSearchText.Trim();
        var count = MapPlayerFilter + 1;
        FilteredMaps.Clear();
        var catalog = IsInMultiplayerRoom ? AllMaps : AllMaps.Concat(_customMaps);
        foreach (var m in catalog)
        {
            if (m.IsOfficial == ShowUnofficialMaps || (FavoritesOnly && !IsFavorite(m))) continue;
            if (count > 1 && (count < m.MinPlayers || count > m.MaxPlayers)) continue;
            if (kw.Length > 0 && !new[] { m.DisplayName, m.Id, m.Author, m.Theater, "标准对决 传统" }
                    .Any(term => term.Contains(kw, StringComparison.OrdinalIgnoreCase))) continue;
            FilteredMaps.Add(m);
        }
        MapBrowserSelected = selected != null && FilteredMaps.Contains(selected) ? selected : FilteredMaps.FirstOrDefault();
        CommandManager.InvalidateRequerySuggested();
    }
}
