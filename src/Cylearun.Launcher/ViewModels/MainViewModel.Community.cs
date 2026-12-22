using System.Reflection;
using System.Diagnostics;
using System.Net.Http;
using System.Windows.Input;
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
    public bool HasUpdateAvailable => _update != null;
    public string UpdateBadgeText => $"发现新版本 {_update?.TagName}";

    private async Task RefreshFeedsAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var assembly = typeof(MainViewModel).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version!.ToString(3);
        var news = new NewsFeedService(FeedClient).FetchLatestAsync(Settings.NewsFeedUrls, timeout.Token);
        var update = new LauncherUpdateService(FeedClient).CheckForUpdateAsync(version, Settings.UpdateFeedUrls, _lifetime.Token);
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

    private async Task QuickMatchAsync()
    {
        var room = AllRooms.Where(r => !r.IsOfficialYrChannel && !r.IsLocked && !r.HasPassword &&
                r.CurrentPlayers < r.MaxPlayers)
            .OrderBy(r => r.PingMs > 0 ? r.PingMs : int.MaxValue).FirstOrDefault();
        if (room == null || !IsCnCNetConnected)
            StatusMessage = "当前暂无空闲公开房间，可点击下方「创建房间」发起对局";
        else
            await JoinRoomAsync(room);
    }
}
