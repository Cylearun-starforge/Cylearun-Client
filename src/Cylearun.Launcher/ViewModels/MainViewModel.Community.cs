using System.Reflection;
using System.Diagnostics;
using System.Net.Http;
using System.Windows.Input;
using Cylearun.Core.Models;
using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    private static readonly HttpClient FeedClient = new();
    private readonly MatchHistoryService _history = new();
    private LauncherUpdateInfo? _update;
    private string _newWatchNick = "";

    public ICommand OpenLaddersCommand { get; }
    public ICommand OpenUpdatePageCommand { get; }
    public ICommand AddWatchNickCommand { get; }
    public ICommand RemoveWatchNickCommand { get; }
    public string NewWatchNick { get => _newWatchNick; set => SetProperty(ref _newWatchNick, value); }
    public bool HasUpdateAvailable => _update != null || LauncherUpdate != null || GameUpdate != null;
    public string UpdateBadgeText => MandatoryUpdate ? "需要更新后才能开始游戏" :
        LauncherUpdate != null || GameUpdate != null ? "有可用更新" : $"发现新版本 {_update?.TagName}";

    private async Task RefreshFeedsAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var assembly = typeof(MainViewModel).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version!.ToString(3);
        var news = new NewsFeedService(FeedClient).FetchLatestAsync(Settings.NewsFeedUrls, timeout.Token);
        var update = _updates == null
            ? new LauncherUpdateService(FeedClient).CheckForUpdateAsync(version, Settings.UpdateFeedUrls, _lifetime.Token)
            : Task.FromResult<LauncherUpdateInfo?>(null);
        try
        {
            if (await news.ConfigureAwait(false) is { Count: > 0 } slides)
                OnUi(() => ReplaceSlides(slides));
        }
        catch (OperationCanceledException) { }
        try
        {
            if (await update.ConfigureAwait(false) is { } info &&
                Uri.TryCreate(info.ReleaseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                OnUi(() =>
                {
                    _update = info;
                    OnPropertyChanged(nameof(UpdateBadgeText));
                    OnPropertyChanged(nameof(HasUpdateAvailable));
                });
        }
        catch (OperationCanceledException) { }
    }

    private void ReplaceSlides(IReadOnlyList<NewsSlideDefinition> slides)
    {
        _currentNewsIndex = 0;
        NewsSlides.Clear();
        foreach (var slide in slides)
            NewsSlides.Add(new NewsSlideItem
            {
                Index = NewsSlides.Count, IsActive = NewsSlides.Count == 0,
                Title = slide.Title, Subtitle = slide.Subtitle, Body = slide.Body, ImageAsset = slide.ImageAsset
            });
        OnPropertyChanged(nameof(CurrentNewsIndex));
        OnPropertyChanged(nameof(CurrentNewsSlide));
    }

    private void OpenUpdatePage()
    {
        if (_updates != null) { IsUpdateCenterOpen = true; return; }
        if (_update == null) return;
        try { Process.Start(new ProcessStartInfo(_update.ReleaseUrl) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { StatusMessage = "无法打开更新页面"; }
    }

    private void RefreshRecords()
    {
        MatchRecords.Clear();
        foreach (var record in _history.Load()) MatchRecords.Add(record);
    }

    private void AddWatchNick()
    {
        var nick = NewWatchNick.Trim();
        if (nick.Length == 0 || Settings.Watchlist.Contains(nick, StringComparer.OrdinalIgnoreCase)) return;
        Settings.Watchlist.Add(nick);
        NewWatchNick = "";
        SaveWatchlist();
    }

    private void SaveWatchlist()
    {
        SaveSettings();
        RefreshWatchlist();
    }

    private void RefreshWatchlist()
    {
        WatchlistItems.Clear();
        var comparer = StringComparer.OrdinalIgnoreCase;
        foreach (var nick in Settings.Watchlist)
        {
            var room = !IsCnCNetConnected ? null : AllRooms.FirstOrDefault(r => !r.IsOfficialYrChannel &&
                (comparer.Equals(r.HostName, nick) || r.PlayerNames.Contains(nick, comparer)));
            var online = IsCnCNetConnected && OnlineChannelUsers.Contains(nick, comparer);
            WatchlistItems.Add(new WatchlistItem
            {
                Name = nick,
                Status = room != null ? $"房间中 · {room.RoomName}" : online ? "在线 · #cylearun" : "离线",
                StatusHex = room != null ? "#39BEF1" : online ? "#5CE882" : "#7BA4B3"
            });
        }
    }

    private static readonly ChoiceOption<string?> AnyMode = new(null, "不限模式");
    private static readonly ChoiceOption<string?> AnyMap = new(null, "不限地图");
    private static readonly ChoiceOption<int?> AnySize = new(null, "不限人数");
    private ChoiceOption<string?> _quickMatchMode = AnyMode;
    public ChoiceOption<string?> QuickMatchMode
    {
        get => _quickMatchMode;
        set
        {
            if (value != null && SetProperty(ref _quickMatchMode, value))
                RefreshQuickMatchMapOptions();
        }
    }
    public ChoiceOption<string?> QuickMatchMap { get; set; } = AnyMap;
    public ChoiceOption<int?> QuickMatchSize { get; set; } = AnySize;
    public IReadOnlyList<ChoiceOption<string?>> QuickMatchModeOptions { get; private set; } = new[] { AnyMode };
    public IReadOnlyList<ChoiceOption<int?>> QuickMatchSizeOptions { get; } =
        Enumerable.Range(2, 7).Select(n => new ChoiceOption<int?>(n, $"房间上限 {n} 人")).Prepend(AnySize).ToArray();
    public IReadOnlyList<ChoiceOption<string?>> QuickMatchMapOptions { get; private set; } = new[] { AnyMap };

    private void RefreshQuickMatchMaps()
    {
        QuickMatchModeOptions = GameModeChoices.Count == 1 ? GameModeChoices : GameModeChoices.Prepend(AnyMode).ToArray();
        _quickMatchMode = QuickMatchModeOptions.FirstOrDefault(option => option.Key == QuickMatchMode.Key) ?? QuickMatchModeOptions[0];
        OnPropertyChanged(nameof(QuickMatchModeOptions));
        OnPropertyChanged(nameof(QuickMatchMode));
        RefreshQuickMatchMapOptions();
    }

    private void RefreshQuickMatchMapOptions()
    {
        var previous = QuickMatchMap;
        string? mode = QuickMatchMode.Key;
        QuickMatchMapOptions = RoomMaps.Where(map => map.IsOfficial && (mode == null || map.SupportsMode(mode)))
            .Select(map => map.DisplayName).Distinct()
            .Select(name => new ChoiceOption<string?>(name, name)).Prepend(AnyMap).ToArray();
        OnPropertyChanged(nameof(QuickMatchMapOptions));
        QuickMatchMap = QuickMatchMapOptions.FirstOrDefault(option => option == previous) ?? AnyMap;
        OnPropertyChanged(nameof(QuickMatchMap));
    }

    private QuickMatch MatchPreferences => new(QuickMatchMode.Key, QuickMatchMap.Key, QuickMatchSize.Key);

    private async Task QuickMatchAsync()
    {
        if (!IsCnCNetConnected || !_cncnet.IsConnected)
        {
            StatusMessage = "请先连接联机大厅，可点击「刷新/重连」。";
            return;
        }
        var maps = RoomMaps.ToArray();
        if (maps.Length == 0)
        {
            StatusMessage = "未找到可用的联机地图，请检查《虚幻》游戏文件。";
            return;
        }

        // The displayed rows are reused across repeated announcements. Use the latest timestamps.
        var visible = FilteredRooms.ToDictionary(room => room.RoomId);
        var rooms = _cncnet.Rooms.Where(r => visible.TryGetValue(r.RoomId, out var row) && SameListing(row, r)).ToArray();
        var preferences = MatchPreferences;
        var room = await Task.Run(() => preferences.FindRoom(rooms, maps), _lifetime.Token);
        if (_lifetime.IsCancellationRequested || CurrentScreen != AppScreen.MultiplayerLobby ||
            _cncnet.ActiveRoom != null || IsCreateRoomOpen || IsPasswordModalOpen) return;
        if (room == null)
        {
            StatusMessage = "没有符合条件的公开房间，请调整搜索条件或快速匹配设置。";
            return;
        }
        if (!_cncnet.IsConnected || MatchPreferences != preferences || !RoomMaps.SequenceEqual(maps) ||
            !FilteredRooms.Any(r => SameListing(r, room)) || !_cncnet.Rooms.Any(r => SameListing(r, room)))
        {
            StatusMessage = "房间信息或匹配条件已变化，请重新匹配。";
            return;
        }
        await JoinRoomAsync(room);
    }
}
