using System.Windows.Threading;
using Cylearun.Core.Net.CnCNet;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Cylearun.Core;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Cylearun.Launcher.Infrastructure;

namespace Cylearun.Launcher.ViewModels;

public enum AppScreen
{
    Home,
    Skirmish,
    Campaign,
    DifficultActivity,
    MultiplayerLobby,
    ModHub
}

public enum CampaignSubPage
{
    Hub,
    MainStory,
    Expansion,
    Archives,
    FanMissions
}

public sealed class NewsSlideItem
{
    public int Index { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string ImageAsset { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
}

public sealed class CollectionItemViewModel
{
    public string Category { get; init; } = string.Empty;
    public string TabGroup { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public int Points { get; init; }
    public bool Unlocked { get; init; }
    public string IconAsset { get; init; } = "User/level.png";
}

public sealed class MatchRecordItem
{
    public string Result { get; init; } = "胜利";
    public string ResultHex { get; init; } = "#5CE882";
    public string MapName { get; init; } = string.Empty;
    public string FactionName { get; init; } = string.Empty;
    public string Mode { get; init; } = "标准对战";
    public string Duration { get; init; } = "18:42";
    public string TimeLabel { get; init; } = string.Empty;
}

public sealed class FriendItem
{
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = "在线";
    public string StatusHex { get; init; } = "#5CE882";
    public string Detail { get; init; } = string.Empty;
}

[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService = new();
    private readonly MapCatalogService _mapService = new();
    private readonly SaveGameService _saveService = new();
    private readonly YrGameLauncherService _launcherService = new();

    public LauncherSettings Settings { get; }

    // Navigation
    private AppScreen _currentScreen = AppScreen.Home;
    public AppScreen CurrentScreen
    {
        get => _currentScreen;
        set
        {
            if (SetProperty(ref _currentScreen, value))
            {
                OnPropertyChanged(nameof(ScreenKey));
                if (value == AppScreen.MultiplayerLobby && !SuppressAutoConnect && !_cncnet.IsConnected && !IsCnCNetConnecting)
                    _ = ConnectCnCNetAsync();
            }
        }
    }

    public string ScreenKey => _currentScreen.ToString();

    // Global Overlays
    private bool _isUserProfileOpen;
    public bool IsUserProfileOpen { get => _isUserProfileOpen; set => SetProperty(ref _isUserProfileOpen, value); }

    private bool _isCollectionOpen;
    public bool IsCollectionOpen { get => _isCollectionOpen; set => SetProperty(ref _isCollectionOpen, value); }

    private bool _isSettingsOpen;
    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set
        {
            if (SetProperty(ref _isSettingsOpen, value) && value)
            {
                RefreshGameStatus();
            }
        }
    }

    private bool _isLoadSaveOpen;
    public bool IsLoadSaveOpen
    {
        get => _isLoadSaveOpen;
        set
        {
            if (SetProperty(ref _isLoadSaveOpen, value) && value)
            {
                RefreshSaveGames();
            }
        }
    }

    private bool _isConquerOpen;
    public bool IsConquerOpen { get => _isConquerOpen; set => SetProperty(ref _isConquerOpen, value); }

    private bool _isNewsModalOpen;
    public bool IsNewsModalOpen { get => _isNewsModalOpen; set => SetProperty(ref _isNewsModalOpen, value); }

    private bool _isLaunchInspectorOpen;
    public bool IsLaunchInspectorOpen { get => _isLaunchInspectorOpen; set => SetProperty(ref _isLaunchInspectorOpen, value); }

    private bool _isDebugMode;
    public bool IsDebugMode { get => _isDebugMode; set => SetProperty(ref _isDebugMode, value); }

    // Status Toast
    private string _statusMessage = string.Empty;
    public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }

    // User profile proxies
    public string Username
    {
        get => Settings.Username;
        set
        {
            if (Settings.Username == value) return;
            Settings.Username = value;
            OnPropertyChanged();
            SyncHostProfile();
            SaveSettings();
        }
    }

    public string Clan
    {
        get => Settings.Clan;
        set
        {
            if (Settings.Clan == value) return;
            Settings.Clan = value;
            OnPropertyChanged();
            SyncHostProfile();
            SaveSettings();
        }
    }

    public string PlayerTitle
    {
        get => Settings.Title;
        set
        {
            if (Settings.Title == value) return;
            Settings.Title = value;
            OnPropertyChanged();
            SyncHostProfile();
            SaveSettings();
        }
    }

    public bool EnableParallax
    {
        get => Settings.EnableParallax;
        set { Settings.EnableParallax = value; OnPropertyChanged(); SaveSettings(); }
    }

    public bool UseSoftwareRendering
    {
        get => Settings.UseSoftwareRendering;
        set { Settings.UseSoftwareRendering = value; OnPropertyChanged(); SaveSettings(); }
    }

    public bool SyncVideoSettings
    {
        get => Settings.SyncVideoSettingsToRa2MdIni;
        set { Settings.SyncVideoSettingsToRa2MdIni = value; OnPropertyChanged(); SaveSettings(); }
    }

    public bool WindowedMode
    {
        get => Settings.WindowedMode;
        set { Settings.WindowedMode = value; OnPropertyChanged(); SaveSettings(); }
    }

    public bool StretchMovies
    {
        get => Settings.StretchMovies;
        set { Settings.StretchMovies = value; OnPropertyChanged(); SaveSettings(); }
    }

    public bool CloseAfterLaunch
    {
        get => Settings.CloseAfterLaunch;
        set { Settings.CloseAfterLaunch = value; OnPropertyChanged(); SaveSettings(); }
    }

    public string GameDirectory
    {
        get => Settings.GameDirectory;
        set
        {
            if (Settings.GameDirectory == value) return;
            Settings.GameDirectory = value;
            OnPropertyChanged();
            RefreshGameStatus();
            RefreshMaps();
            RefreshSaveGames();
            SaveSettings();
        }
    }

    public GameLaunchMethod LaunchMethod
    {
        get => Settings.LaunchMethod;
        set
        {
            if (Settings.LaunchMethod == value) return;
            Settings.LaunchMethod = value;
            OnPropertyChanged();
            RefreshGameStatus();
            SaveSettings();
        }
    }

    public IReadOnlyList<GameLaunchMethod> LaunchMethods => Enum.GetValues<GameLaunchMethod>();

    public string CustomExecutable
    {
        get => Settings.CustomExecutable;
        set { Settings.CustomExecutable = value; OnPropertyChanged(); SaveSettings(); }
    }

    public string CustomArguments
    {
        get => Settings.CustomArguments;
        set { Settings.CustomArguments = value; OnPropertyChanged(); SaveSettings(); }
    }

    public int ScreenWidth
    {
        get => Settings.ScreenWidth;
        set { Settings.ScreenWidth = value; OnPropertyChanged(); SaveSettings(); }
    }

    public int ScreenHeight
    {
        get => Settings.ScreenHeight;
        set { Settings.ScreenHeight = value; OnPropertyChanged(); SaveSettings(); }
    }

    public string Renderer
    {
        get => Settings.Renderer;
        set { Settings.Renderer = value; OnPropertyChanged(); SaveSettings(); }
    }

    public IReadOnlyList<string> RendererCandidates { get; } = new[]
    {
        "CNC-DDraw", "TS-DDraw", "DDrawCompat", "GDI", "默认"
    };

    private string _gameStatusSummary = "未配置游戏目录";
    public string GameStatusSummary { get => _gameStatusSummary; set => SetProperty(ref _gameStatusSummary, value); }

    private bool _isGameExecutableReady;
    public bool IsGameExecutableReady { get => _isGameExecutableReady; set => SetProperty(ref _isGameExecutableReady, value); }

    // Home News Carousel
    public ObservableCollection<NewsSlideItem> NewsSlides { get; } = new();
    private int _currentNewsIndex;
    public int CurrentNewsIndex
    {
        get => _currentNewsIndex;
        set
        {
            if (NewsSlides.Count == 0) return;
            int norm = ((value % NewsSlides.Count) + NewsSlides.Count) % NewsSlides.Count;
            if (SetProperty(ref _currentNewsIndex, norm))
                OnPropertyChanged(nameof(CurrentNewsSlide));
        }
    }
    public NewsSlideItem? CurrentNewsSlide => NewsSlides.Count > 0 ? NewsSlides[_currentNewsIndex] : null;

    // Collection Overlay
    public ObservableCollection<CollectionItemViewModel> AllCollectionItems { get; } = new();
    public ObservableCollection<CollectionItemViewModel> FilteredCollectionItems { get; } = new();
    private string _collectionTab = "成就";
    public string CollectionTab
    {
        get => _collectionTab;
        set { if (SetProperty(ref _collectionTab, value)) ApplyCollectionFilter(); }
    }
    private bool _hideLockedCollection;
    public bool HideLockedCollection
    {
        get => _hideLockedCollection;
        set { if (SetProperty(ref _hideLockedCollection, value)) ApplyCollectionFilter(); }
    }

    // Skirmish State
    public ObservableCollection<PlayerSlotViewModel> SkirmishSlots { get; } = new();
    public ObservableCollection<GameMapInfo> AllMaps { get; } = new();
    public ObservableCollection<GameMapInfo> FilteredMaps { get; } = new();
    public GameMatchOptions MatchOptions { get; } = new();

    private GameMapInfo? _selectedMap;
    public GameMapInfo? SelectedMap
    {
        get => _selectedMap;
        set
        {
            if (SetProperty(ref _selectedMap, value))
            {
                int maxSpawns = value?.MaxPlayers ?? 8;
                foreach (var s in SkirmishSlots) s.MaxSpawnLocations = maxSpawns;
                BroadcastOptions();
                OnPropertyChanged(nameof(CanAddSkirmishSlot));
            }
        }
    }

    public bool CanAddSkirmishSlot => SkirmishSlots.Count < (SelectedMap?.MaxPlayers ?? 8);

    // Match Option Bindable Proxies
    public bool OptCrate { get => MatchOptions.Crate; set { MatchOptions.Crate = value; OnPropertyChanged(); } }
    public bool OptFastGame { get => MatchOptions.FastGame; set { MatchOptions.FastGame = value; OnPropertyChanged(); } }
    public bool OptFreeRadar { get => MatchOptions.FreeRadar; set { MatchOptions.FreeRadar = value; OnPropertyChanged(); } }
    public bool OptAllyInGame { get => MatchOptions.AllyInGame; set { MatchOptions.AllyInGame = value; OnPropertyChanged(); } }
    public bool OptBuildOnAlly { get => MatchOptions.BuildOnAlly; set { MatchOptions.BuildOnAlly = value; OnPropertyChanged(); } }
    public bool OptAutoRepair { get => MatchOptions.AutoRepair; set { MatchOptions.AutoRepair = value; OnPropertyChanged(); } }
    public bool OptMultiEngineer { get => MatchOptions.MultiEngineer; set { MatchOptions.MultiEngineer = value; OnPropertyChanged(); } }
    public bool OptWarFog { get => MatchOptions.WarFog; set { MatchOptions.WarFog = value; OnPropertyChanged(); } }
    public bool OptHideLocation { get => MatchOptions.HideLocation; set { MatchOptions.HideLocation = value; OnPropertyChanged(); } }
    public bool OptDayNight { get => MatchOptions.DayNight; set { MatchOptions.DayNight = value; OnPropertyChanged(); } }
    public bool OptExtremeWeather { get => MatchOptions.ExtremeWeather; set { MatchOptions.ExtremeWeather = value; OnPropertyChanged(); } }

    public int OptCredits { get => MatchOptions.Credits; set { MatchOptions.Credits = value; OnPropertyChanged(); } }
    public int OptUnitCount { get => MatchOptions.UnitCount; set { MatchOptions.UnitCount = value; OnPropertyChanged(); } }
    public int OptFps { get => MatchOptions.Fps; set { MatchOptions.Fps = value; OnPropertyChanged(); } }
    public string OptBattleTime { get => MatchOptions.BattleTime; set { MatchOptions.BattleTime = value; OnPropertyChanged(); } }
    public string OptGameMode { get => MatchOptions.GameMode; set { MatchOptions.GameMode = value; OnPropertyChanged(); BroadcastOptions(); } }

    public IReadOnlyList<int> CreditOptions => GameMatchOptions.CreditCandidates;
    public IReadOnlyList<int> UnitOptions => GameMatchOptions.UnitCountCandidates;
    public IReadOnlyList<ChoiceOption<int>> FpsOptions => GameMatchOptions.FpsCandidates;
    public IReadOnlyList<ChoiceOption<string>> BattleTimeOptions => GameMatchOptions.BattleTimeCandidates;
    public IReadOnlyList<string> GameModeOptions => GameMatchOptions.GameModeCandidates;

    // Skirmish Overlays
    private bool _isSideSelectOpen;
    public bool IsSideSelectOpen { get => _isSideSelectOpen; set => SetProperty(ref _isSideSelectOpen, value); }

    private PlayerSlotViewModel? _editingSlot;
    public PlayerSlotViewModel? EditingSlot
    {
        get => _editingSlot;
        set
        {
            if (SetProperty(ref _editingSlot, value))
                OnPropertyChanged(nameof(IsEditingBot));
        }
    }
    public bool IsEditingBot => EditingSlot?.IsBot == true;

    public IReadOnlyList<FactionDefinition> BygoneFactions => FactionCatalog.BygoneFactions;
    public IReadOnlyList<FactionDefinition> FutureFactions => FactionCatalog.FutureFactions;

    private FactionDefinition _previewFaction = FactionCatalog.GetById("fue");
    public FactionDefinition PreviewFaction { get => _previewFaction; set => SetProperty(ref _previewFaction, value); }

    private bool _isMapSelectOpen;
    public bool IsMapSelectOpen
    {
        get => _isMapSelectOpen;
        set { if (SetProperty(ref _isMapSelectOpen, value) && value) ApplyMapFilter(); }
    }

    private string _mapSearchText = string.Empty;
    public string MapSearchText
    {
        get => _mapSearchText;
        set { if (SetProperty(ref _mapSearchText, value)) ApplyMapFilter(); }
    }

    private bool _showUnofficialMaps;
    public bool ShowUnofficialMaps
    {
        get => _showUnofficialMaps;
        set { if (SetProperty(ref _showUnofficialMaps, value)) ApplyMapFilter(); }
    }

    private GameMapInfo? _mapBrowserSelected;
    public GameMapInfo? MapBrowserSelected { get => _mapBrowserSelected; set => SetProperty(ref _mapBrowserSelected, value); }

    private bool _isSatelliteOpen;
    public bool IsSatelliteOpen { get => _isSatelliteOpen; set => SetProperty(ref _isSatelliteOpen, value); }

    private int _satelliteTabIndex;
    public int SatelliteTabIndex { get => _satelliteTabIndex; set => SetProperty(ref _satelliteTabIndex, value); }

    // Campaign State
    private CampaignSubPage _campaignSubPage = CampaignSubPage.Hub;
    public CampaignSubPage CampaignSubPage { get => _campaignSubPage; set => SetProperty(ref _campaignSubPage, value); }

    public CampaignDefinition MainStoryCampaign => CampaignCatalog.MainStory;
    public IReadOnlyList<CampaignDefinition> ExpansionDlcs => CampaignCatalog.ExpansionDlcs;
    public IReadOnlyList<CampaignDefinition> ArchiveMissions => CampaignCatalog.ArchiveMissions;
    public IReadOnlyList<CampaignDefinition> FanMissions => CampaignCatalog.FanMissions;

    private CampaignDefinition _selectedDlc = CampaignCatalog.ExpansionDlcs[0];
    public CampaignDefinition SelectedDlc { get => _selectedDlc; set => SetProperty(ref _selectedDlc, value); }

    private CampaignDefinition _selectedArchive = CampaignCatalog.ArchiveMissions[0];
    public CampaignDefinition SelectedArchive { get => _selectedArchive; set => SetProperty(ref _selectedArchive, value); }

    private CampaignDifficulty _selectedCampaignDifficulty = CampaignDifficulty.Normal;
    public CampaignDifficulty SelectedCampaignDifficulty
    {
        get => _selectedCampaignDifficulty;
        set => SetProperty(ref _selectedCampaignDifficulty, value);
    }

    // Savegames
    public ObservableCollection<SaveGameInfo> SaveGames { get; } = new();
    private SaveGameInfo? _selectedSaveGame;
    public SaveGameInfo? SelectedSaveGame { get => _selectedSaveGame; set => SetProperty(ref _selectedSaveGame, value); }

    // Raid / Difficult Activity State
    public IReadOnlyList<RaidMissionDefinition> RaidMissions => RaidMissionCatalog.All;
    private RaidMissionDefinition? _activeRaid;
    public RaidMissionDefinition? ActiveRaid
    {
        get => _activeRaid;
        set { if (SetProperty(ref _activeRaid, value)) OnPropertyChanged(nameof(IsRaidRoomOpen)); }
    }
    public bool IsRaidRoomOpen => _activeRaid != null;

    private bool _isRaidBriefOpen;
    public bool IsRaidBriefOpen { get => _isRaidBriefOpen; set => SetProperty(ref _isRaidBriefOpen, value); }

    public ObservableCollection<PlayerSlotViewModel> RaidSlots { get; } = new();
    public ObservableCollection<string> RaidChatLines { get; } = new();
    private string _raidChatInput = string.Empty;
    public string RaidChatInput { get => _raidChatInput; set => SetProperty(ref _raidChatInput, value); }

    public bool RaidRoomLocked { get; set; }
    public bool RaidAutoLock { get; set; }
    public bool RaidShowInLobby { get; set; } = true;

    // Multiplayer Lobby State
    public ObservableCollection<MultiplayerRoomInfo> AllRooms { get; } = new();
    public ObservableCollection<MultiplayerRoomInfo> FilteredRooms { get; } = new();
    private MultiplayerRoomInfo? _selectedRoom;
    public MultiplayerRoomInfo? SelectedRoom { get => _selectedRoom; set { if (SetProperty(ref _selectedRoom, value)) OnPropertyChanged(nameof(RoomCover)); } }

    private string _roomSearchText = string.Empty;
    public string RoomSearchText
    {
        get => _roomSearchText;
        set { if (SetProperty(ref _roomSearchText, value)) ApplyRoomFilter(); }
    }

    private string _playerSearchText = string.Empty;
    public string PlayerSearchText
    {
        get => _playerSearchText;
        set { if (SetProperty(ref _playerSearchText, value)) ApplyRoomFilter(); }
    }

    public bool StartFullscreen
    {
        get => Settings.StartFullscreen;
        set { Settings.StartFullscreen = value; OnPropertyChanged(); SaveSettings(); }
    }

    public string CnCNetNickname
    {
        get => Settings.CnCNetNickname;
        set { Settings.CnCNetNickname = value; OnPropertyChanged(); SaveSettings(); }
    }

    private readonly CnCNetLobbyCoordinator _cncnet = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _roomTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private static readonly string TunnelCache = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "Cylearun", "tunnels.json");
    private volatile bool _roomsDirty;
    private bool _syncingRoom;
    private GameMapInfo? _previousMap;
    private string _previousMode = "";
    private string _disconnectReason = "";
    public bool SuppressAutoConnect { get; set; }

    private bool _isCnCNetConnected;
    public bool IsCnCNetConnected { get => _isCnCNetConnected; private set => SetProperty(ref _isCnCNetConnected, value); }
    private bool _isCnCNetConnecting;
    public bool IsCnCNetConnecting { get => _isCnCNetConnecting; private set => SetProperty(ref _isCnCNetConnecting, value); }
    private bool _isPasswordModalOpen;
    public bool IsPasswordModalOpen { get => _isPasswordModalOpen; private set => SetProperty(ref _isPasswordModalOpen, value); }
    private string _lobbyChatInput = "";
    public string LobbyChatInput { get => _lobbyChatInput; set => SetProperty(ref _lobbyChatInput, value); }
    private string _roomChatInput = "";
    public string RoomChatInput { get => _roomChatInput; set => SetProperty(ref _roomChatInput, value); }
    private string _joinRoomPassword = "";
    public string JoinRoomPassword { get => _joinRoomPassword; set => SetProperty(ref _joinRoomPassword, value); }
    private string _newRoomPassword = "";
    public string NewRoomPassword { get => _newRoomPassword; set => SetProperty(ref _newRoomPassword, value); }
    private MultiplayerRoomInfo? _pendingPasswordRoom;
    public MultiplayerRoomInfo? PendingPasswordRoom { get => _pendingPasswordRoom; private set => SetProperty(ref _pendingPasswordRoom, value); }
    private string _activeIrcNick = "";
    public string ActiveIrcNick { get => _activeIrcNick; private set => SetProperty(ref _activeIrcNick, value); }
    private string _lobbyError = "";
    public string LobbyError { get => _lobbyError; private set => SetProperty(ref _lobbyError, value); }
    public int OnlineChannelCount => OnlineChannelUsers.Count;
    public string CnCNetStatusText => IsCnCNetConnected
        ? $"已连接 · 在线 {OnlineChannelCount} 人 · 昵称 {ActiveIrcNick}"
        : IsCnCNetConnecting ? "正在连接 CnCNet 全球服务器..."
        : string.IsNullOrEmpty(_disconnectReason) ? "未连接 CnCNet" : $"连接中断 · {_disconnectReason}";
    public string EmptyRoomHint => IsCnCNetConnected ? "当前筛选下暂无房间，可点击「创建房间」发起对局"
        : IsCnCNetConnecting ? "正在连接 CnCNet 获取实时房间..." : CnCNetStatusText;
    public IReadOnlyList<ChoiceOption<string>> LobbyChannelOptions { get; } = new ChoiceOption<string>[]
    {
        new("#cncnet-yr", "尤里的复仇全球大厅 (#cncnet-yr)"),
        new("#cylearun", "虚幻专属频道 (#cylearun)")
    };

    private sealed class ChannelHistory
    {
        public ObservableCollection<string> Lines { get; } = new();
        public ObservableCollection<string> Users { get; } = new();
    }

    private readonly Dictionary<string, ChannelHistory> _channels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#cncnet-yr"] = new(), ["#cylearun"] = new()
    };
    private string _channel = "#cncnet-yr";
    public string CurrentChannel => _channel;
    public ObservableCollection<string> OnlineChannelUsers => _channels[_channel].Users;
    public ObservableCollection<string> ActiveLobbyChatLines => _channels[_channel].Lines;
    public string SelectedLobbyChannelKey
    {
        get => _channel;
        set
        {
            if (!LobbyChannelOptions.Any(c => c.Key == value) || !SetProperty(ref _channel, value)) return;
            OnPropertyChanged(nameof(CurrentChannel));
            OnPropertyChanged(nameof(OnlineChannelUsers));
            OnPropertyChanged(nameof(ActiveLobbyChatLines));
            UpdateStatus();
            ApplyRoomFilter();
        }
    }

    public ObservableCollection<CnCNetTunnelInfo> AvailableTunnels { get; } = new();
    private CnCNetTunnelInfo? _selectedTunnel;
    public CnCNetTunnelInfo? SelectedTunnel
    {
        get => _selectedTunnel;
        set
        {
            if (!SetProperty(ref _selectedTunnel, value) || value == null || !IsRoomHost || _syncingRoom) return;
            _ = RunLobbyAsync(() => _cncnet.ChangeTunnelAsync(value));
        }
    }

    public ObservableCollection<PlayerSlotViewModel> RoomSlots { get; } = new();
    public ObservableCollection<string> RoomChatLines { get; } = new();
    public CnCNetRoomSession? ActiveRoomSession { get; private set; }
    public bool IsInMultiplayerRoom => ActiveRoomSession != null;
    public bool IsRoomHost => ActiveRoomSession?.IsHost == true;
    public bool IsRoomReady => ActiveRoomSession?.IsReady == true;
    public bool IsRoomLocked => ActiveRoomSession?.Room.IsLocked == true;
    public string MultiplayerRoomTitle => ActiveRoomSession?.Room.RoomName ?? "";
    public string MultiplayerRoomChannel => ActiveRoomSession?.Room.ChannelName ?? "";
    public string MultiplayerRoomTunnelSummary => SelectedTunnel?.DisplayText ?? ActiveRoomSession?.Tunnel?.DisplayText
        ?? ActiveRoomSession?.Room.TunnelAddress ?? "";
    public string RoomActionText => IsRoomHost ? "开始联机游戏" : IsRoomReady ? "取消准备" : "准备就绪";
    public string RoomLockText => IsRoomLocked ? "解除锁定" : "锁定房间";
    public string? RoomCover => AllMaps.FirstOrDefault(m => m.DisplayName == SelectedRoom?.MapName)?.CoverImagePath;

    public ICommand ToggleLauncherFullscreenCommand { get; }
    public ICommand SwitchLobbyChannelCommand { get; }
    public ICommand SendLobbyChatCommand { get; }
    public ICommand OpenCreateRoomCommand { get; }
    public ICommand ConfirmJoinPasswordCommand { get; }
    public ICommand CancelJoinPasswordCommand { get; }
    public ICommand LeaveMultiplayerRoomCommand { get; }
    public ICommand SendRoomChatCommand { get; }
    public ICommand ToggleRoomReadyCommand { get; }
    public ICommand ToggleRoomLockCommand { get; }
    public ICommand AddRoomAiSlotCommand { get; }
    public ICommand PreviewRoomSpawnIniCommand { get; }
    public ICommand StartMultiplayerMatchCommand { get; }

    private bool _isFriendsDrawerOpen;
    public bool IsFriendsDrawerOpen { get => _isFriendsDrawerOpen; set => SetProperty(ref _isFriendsDrawerOpen, value); }

    private bool _isRecordsDrawerOpen;
    public bool IsRecordsDrawerOpen { get => _isRecordsDrawerOpen; set => SetProperty(ref _isRecordsDrawerOpen, value); }

    private bool _isCreateRoomOpen;
    public bool IsCreateRoomOpen { get => _isCreateRoomOpen; set => SetProperty(ref _isCreateRoomOpen, value); }

    private string _newRoomName = "我的虚幻对战房间";
    public string NewRoomName { get => _newRoomName; set => SetProperty(ref _newRoomName, value); }

    private int _newRoomMaxPlayers = 8;
    public int NewRoomMaxPlayers { get => _newRoomMaxPlayers; set => SetProperty(ref _newRoomMaxPlayers, value); }

    public string QuickMatchMode { get; set; } = "随机游戏模式";
    public string QuickMatchMap { get; set; } = "地图: 冰天雪地";
    public string QuickMatchSize { get; set; } = "房间规模: 8";
    public IReadOnlyList<string> QuickMatchModeOptions { get; } = new[] { "随机游戏模式", "标准对战[传统]", "天梯1v1", "2v2组队" };
    public IReadOnlyList<string> QuickMatchMapOptions { get; } = new[] { "地图: 冰天雪地", "地图: 围困之都", "地图: 标准锦标赛-A", "地图: 埃及之旅" };
    public IReadOnlyList<string> QuickMatchSizeOptions { get; } = new[] { "房间规模: 2", "房间规模: 4", "房间规模: 6", "房间规模: 8" };

    public ObservableCollection<FriendItem> Friends { get; } = new();
    public ObservableCollection<MatchRecordItem> MatchRecords { get; } = new();

    // Mod Hub State
    public ObservableCollection<ModPackDefinition> ModPacks { get; } = new();
    private ModPackDefinition? _activeMod;
    public ModPackDefinition? ActiveMod
    {
        get => _activeMod;
        set
        {
            if (SetProperty(ref _activeMod, value) && value != null)
            {
                Settings.ActiveModId = value.Id;
                SaveSettings();
                OnPropertyChanged(nameof(ActiveModDisplayLine));
            }
        }
    }
    public string ActiveModDisplayLine => ActiveMod == null ? "虚幻 (CY v0.5.1d)" : $"{ActiveMod.NameZh} ({ActiveMod.Version})";

    private bool _isPlayGroupMatrixOpen;
    public bool IsPlayGroupMatrixOpen { get => _isPlayGroupMatrixOpen; set => SetProperty(ref _isPlayGroupMatrixOpen, value); }

    // Launch Inspector State
    private LaunchResult? _lastLaunchResult;
    public LaunchResult? LastLaunchResult
    {
        get => _lastLaunchResult;
        set => SetProperty(ref _lastLaunchResult, value);
    }

    // Commands
    public ICommand NavigateCommand { get; }
    public ICommand BackToHomeCommand { get; }
    public ICommand ExitAppCommand { get; }

    public ICommand NextNewsCommand { get; }
    public ICommand PrevNewsCommand { get; }
    public ICommand SelectNewsCommand { get; }

    public ICommand AddSkirmishSlotCommand { get; }
    public ICommand SelectFactionPreviewCommand { get; }
    public ICommand CommitSideCommand { get; }
    public ICommand CommitRandomSideCommand { get; }
    public ICommand CommitObserverSideCommand { get; }
    public ICommand ConfirmMapSelectionCommand { get; }
    public ICommand AssignSpawnFromSatelliteCommand { get; }
    public ICommand StartSkirmishCommand { get; }

    public ICommand SetCampaignSubPageCommand { get; }
    public ICommand SelectDlcCommand { get; }
    public ICommand SelectArchiveCommand { get; }
    public ICommand SetCampaignDifficultyCommand { get; }
    public ICommand StartCampaignCommand { get; }
    public ICommand LaunchSelectedSaveCommand { get; }
    public ICommand BrowseExternalSaveCommand { get; }

    public ICommand OpenRaidCommand { get; }
    public ICommand CloseRaidRoomCommand { get; }
    public ICommand SendRaidChatCommand { get; }
    public ICommand StartRaidMatchCommand { get; }

    public ICommand RefreshRoomsCommand { get; }
    public ICommand ConfirmCreateRoomCommand { get; }
    public ICommand JoinSelectedRoomCommand { get; }
    public ICommand QuickMatchCommand { get; }

    public ICommand ActivateModCommand { get; }
    public ICommand ConfigureModDirectoryCommand { get; }
    public ICommand LaunchActiveModCommand { get; }

    public ICommand BrowseGameDirectoryCommand { get; }
    public ICommand AutoDetectGameDirectoryCommand { get; }
    public ICommand PreviewSpawnIniCommand { get; }
    public ICommand CopySpawnIniCommand { get; }
    public ICommand SaveSpawnIniCommand { get; }
    public ICommand OpenCollectionTabCommand { get; }

    public MainViewModel()
    {
        EncodingInitializer.EnsureRegistered();
        Settings = _settingsService.Load();
        _isDebugMode = Settings.DebugMode || IsDebugEnvironmentRequested();

        // Initialize commands
        NavigateCommand = new RelayCommand(p => NavigateTo(p?.ToString()));
        BackToHomeCommand = new RelayCommand(() =>
        {
            CloseAllOverlays();
            ActiveRaid = null;
            CampaignSubPage = CampaignSubPage.Hub;
            CurrentScreen = AppScreen.Home;
        });
        ExitAppCommand = new RelayCommand(() => Application.Current.Shutdown());

        NextNewsCommand = new RelayCommand(() => CurrentNewsIndex++);
        PrevNewsCommand = new RelayCommand(() => CurrentNewsIndex--);
        SelectNewsCommand = new RelayCommand(p => { if (p is int idx) CurrentNewsIndex = idx; });

        AddSkirmishSlotCommand = new RelayCommand(AddSkirmishSlot);
        SelectFactionPreviewCommand = new RelayCommand(p =>
        {
            if (p is FactionDefinition f) PreviewFaction = f;
        });
        CommitSideCommand = new RelayCommand(() => CommitSide(PreviewFaction.Id));
        CommitRandomSideCommand = new RelayCommand(() => CommitSide("random"));
        CommitObserverSideCommand = new RelayCommand(() => CommitSide("observer"));
        ConfirmMapSelectionCommand = new RelayCommand(() =>
        {
            if (MapBrowserSelected != null)
                SelectedMap = MapBrowserSelected;
            IsMapSelectOpen = false;
        });
        AssignSpawnFromSatelliteCommand = new RelayCommand(p =>
        {
            if (p is int spawnIdx && SkirmishSlots.Count > 0)
            {
                var target = SkirmishSlots.FirstOrDefault(s => s.IsHost) ?? SkirmishSlots[0];
                target.SetSpawnLocation(spawnIdx);
                StatusMessage = $"已将玩家出生点设置为 {spawnIdx} 号点位";
            }
        });
        StartSkirmishCommand = new RelayCommand(() => ExecuteMatchLaunch(SkirmishSlots, SelectedMap, true));

        SetCampaignSubPageCommand = new RelayCommand(p =>
        {
            if (Enum.TryParse<CampaignSubPage>(p?.ToString(), true, out var page))
                CampaignSubPage = page;
        });
        SelectDlcCommand = new RelayCommand(p => { if (p is CampaignDefinition c) SelectedDlc = c; });
        SelectArchiveCommand = new RelayCommand(p => { if (p is CampaignDefinition c) SelectedArchive = c; });
        SetCampaignDifficultyCommand = new RelayCommand(p =>
        {
            if (Enum.TryParse<CampaignDifficulty>(p?.ToString(), true, out var diff))
                SelectedCampaignDifficulty = diff;
        });
        StartCampaignCommand = new RelayCommand(p =>
        {
            var camp = p as CampaignDefinition ?? CampaignSubPage switch
            {
                CampaignSubPage.Expansion => SelectedDlc,
                CampaignSubPage.Archives => SelectedArchive,
                CampaignSubPage.FanMissions => SelectedArchive,
                _ => MainStoryCampaign
            };
            var ini = SpawnIniBuilder.BuildCampaignIni(camp, SelectedCampaignDifficulty, Username);
            HandleLaunchResult(_launcherService.Launch(ini, Settings));
        });
        LaunchSelectedSaveCommand = new RelayCommand(() =>
        {
            if (SelectedSaveGame == null) return;
            var ini = SpawnIniBuilder.BuildLoadSaveIni(SelectedSaveGame.FileName, Username);
            HandleLaunchResult(_launcherService.Launch(ini, Settings));
        });
        BrowseExternalSaveCommand = new RelayCommand(BrowseExternalSave);

        OpenRaidCommand = new RelayCommand(p =>
        {
            if (p is RaidMissionDefinition raid) OpenRaidRoom(raid);
        });
        CloseRaidRoomCommand = new RelayCommand(() => { ActiveRaid = null; IsRaidBriefOpen = false; });
        SendRaidChatCommand = new RelayCommand(SendRaidChat);
        StartRaidMatchCommand = new RelayCommand(() =>
        {
            var raidMap = AllMaps.FirstOrDefault(m => m.Id == ActiveRaid?.MapId) ?? SelectedMap;
            ExecuteMatchLaunch(RaidSlots, raidMap, true);
        });

        InitializeLobby();
        ToggleLauncherFullscreenCommand = new RelayCommand(() => (Application.Current.MainWindow as MainWindow)?.ToggleFullscreen());
        SwitchLobbyChannelCommand = new RelayCommand(p => SelectedLobbyChannelKey = p as string ?? "");
        RefreshRoomsCommand = LobbyCommand(async () =>
        {
            if (!_cncnet.IsConnected) await ConnectCnCNetAsync();
            else await _cncnet.RefreshTunnelsAsync(TunnelCache, _lifetime.Token);
            ApplyRoomFilter();
        });
        SendLobbyChatCommand = LobbyCommand(() => SendChatAsync(false));
        OpenCreateRoomCommand = new RelayCommand(() => { LobbyError = ""; NewRoomPassword = ""; IsCreateRoomOpen = true; });
        ConfirmCreateRoomCommand = LobbyCommand(CreateRoomAsync);
        JoinSelectedRoomCommand = LobbyCommand(() => JoinRoomAsync(SelectedRoom));
        ConfirmJoinPasswordCommand = LobbyCommand(() => JoinRoomAsync(PendingPasswordRoom, JoinRoomPassword));
        CancelJoinPasswordCommand = new RelayCommand(CancelPassword);
        LeaveMultiplayerRoomCommand = LobbyCommand(() => _cncnet.LeaveActiveRoomAsync(_lifetime.Token));
        SendRoomChatCommand = LobbyCommand(() => SendChatAsync(true));
        ToggleRoomReadyCommand = LobbyCommand(_cncnet.ToggleReadyAsync);
        ToggleRoomLockCommand = LobbyCommand(_cncnet.ToggleLockAsync);
        AddRoomAiSlotCommand = LobbyCommand(AddRoomAiAsync);
        PreviewRoomSpawnIniCommand = LobbyCommand(PreviewRoomSpawnAsync);
        StartMultiplayerMatchCommand = LobbyCommand(() => IsRoomHost
            ? _cncnet.LaunchHostedMatchAsync(OccupiedSlots(), MatchOptions, SelectedMap, ct: _lifetime.Token)
            : _cncnet.ToggleReadyAsync());
        QuickMatchCommand = new RelayCommand(() =>
        {
            IsCreateRoomOpen = false;
            CurrentScreen = AppScreen.Skirmish;
            StatusMessage = $"已创建快速匹配房间 ({QuickMatchMode} / {QuickMatchMap})";
        });

        ActivateModCommand = new RelayCommand(p =>
        {
            if (p is ModPackDefinition mod)
            {
                ActiveMod = mod;
                if (mod.IsInstalled)
                    GameDirectory = mod.InstallDirectory;
                StatusMessage = $"已切换当前模组：{mod.NameZh} ({mod.Version})";
            }
        });
        ConfigureModDirectoryCommand = new RelayCommand(p =>
        {
            if (p is ModPackDefinition mod) ConfigureModFolder(mod);
        });
        LaunchActiveModCommand = new RelayCommand(() =>
        {
            CurrentScreen = AppScreen.Home;
            StatusMessage = $"已加载 {ActiveModDisplayLine}";
        });

        BrowseGameDirectoryCommand = new RelayCommand(BrowseGameDirectory);
        AutoDetectGameDirectoryCommand = new RelayCommand(() =>
        {
            var found = SettingsService.AutoDetectGameDirectory();
            if (!string.IsNullOrEmpty(found))
            {
                GameDirectory = found;
                StatusMessage = $"已自动检测到游戏目录：{found}";
            }
            else
            {
                StatusMessage = "未自动检测到 gamemd.exe，请手动选择游戏根目录。";
            }
        });
        PreviewSpawnIniCommand = new RelayCommand(() =>
        {
            var ini = SpawnIniBuilder.BuildMatchIni(
                SkirmishSlots.Select(s => s.Model).ToList(),
                MatchOptions,
                SelectedMap,
                isSinglePlayer: true);
            LastLaunchResult = _launcherService.Launch(ini, Settings, sourceMapPath: SelectedMap?.FilePath, dryRunOnly: true);
            IsLaunchInspectorOpen = true;
        });
        CopySpawnIniCommand = new RelayCommand(() =>
        {
            if (LastLaunchResult != null && !string.IsNullOrEmpty(LastLaunchResult.SpawnIniContent))
            {
                Clipboard.SetText(LastLaunchResult.SpawnIniContent);
                StatusMessage = "已复制 spawn.ini 内容到剪贴板";
            }
        });
        SaveSpawnIniCommand = new RelayCommand(SaveSpawnIniToDisk);
        OpenCollectionTabCommand = new RelayCommand(p =>
        {
            if (p is string tab) CollectionTab = tab;
            IsCollectionOpen = true;
        });

        SeedStaticContent();
        InitializeModPacks();
        InitializeSkirmishSlots();
        InitializeRaidSlots();
        RefreshGameStatus();
        RefreshMaps();
        RefreshSaveGames();
    }

    private void NavigateTo(string? key)
    {
        CloseAllOverlays();
        switch (key)
        {
            case "Home":
                CurrentScreen = AppScreen.Home;
                break;
            case "Skirmish":
                CurrentScreen = AppScreen.Skirmish;
                break;
            case "Campaign":
                CampaignSubPage = CampaignSubPage.Hub;
                CurrentScreen = AppScreen.Campaign;
                break;
            case "DifficultActivity":
                ActiveRaid = null;
                CurrentScreen = AppScreen.DifficultActivity;
                break;
            case "MultiplayerLobby":
                CurrentScreen = AppScreen.MultiplayerLobby;
                ApplyRoomFilter();
                break;
            case "ModHub":
                IsPlayGroupMatrixOpen = false;
                CurrentScreen = AppScreen.ModHub;
                break;
            case "ModPlayGroup":
                IsPlayGroupMatrixOpen = true;
                CurrentScreen = AppScreen.ModHub;
                break;
            case "Settings":
                IsSettingsOpen = true;
                break;
            case "LoadSave":
                IsLoadSaveOpen = true;
                break;
            case "UserProfile":
                IsUserProfileOpen = true;
                break;
            case "Collection":
                IsCollectionOpen = true;
                break;
            case "Conquer":
                IsConquerOpen = true;
                break;
        }
    }

    public void CloseAllOverlays()
    {
        IsUserProfileOpen = false;
        IsCollectionOpen = false;
        IsSettingsOpen = false;
        IsLoadSaveOpen = false;
        IsConquerOpen = false;
        IsNewsModalOpen = false;
        IsSideSelectOpen = false;
        IsMapSelectOpen = false;
        IsSatelliteOpen = false;
        IsRaidBriefOpen = false;
        IsFriendsDrawerOpen = false;
        IsRecordsDrawerOpen = false;
        IsCreateRoomOpen = false;
        CancelPassword();
        IsLaunchInspectorOpen = false;
    }

    private void SeedStaticContent()
    {
        NewsSlides.Add(new NewsSlideItem
        {
            Index = 0,
            Title = "虚幻最新内测更新内容一览",
            Subtitle = "点击查阅 v0.5.08 版本更新日志",
            ImageAsset = "Home/info/A1.png",
            Body = "• 全新 WPF 原生客户端已重构完成，全面兼容 Windows 7 SP1 ~ Windows 11。\n• 支持 11 个旧世代与新世代阵营、自定义 spawn.ini 协议及 Syringe / gamemd-spawn 一键拉起。\n• 优化多分辨率自适应布局与视差背景硬件加速，告别旧版 Web 运行库依赖。"
        });
        NewsSlides.Add(new NewsSlideItem
        {
            Index = 1,
            Title = "新纪元阵营平衡性与突袭模式升级",
            Subtitle = "F.U.E / 游骑兵 / 先驱者 / 共和国 / 虫群",
            ImageAsset = "Home/info/A2.png",
            Body = "• 突袭模式新增 6 人协同房间与任务简报视图，支持快速配置 AI 队友与队伍分配。\n• 地图卫星情报页现已支持解析 .map Waypoint 坐标并交互式点选出生点位。\n• 联机大厅与 MOD 联合大厅已完成界面与本地播放集管理整合。"
        });

        // Collection items
        AllCollectionItems.Add(new CollectionItemViewModel { TabGroup = "成就", Category = "战役", Title = "余烬初燃", Description = "完成《虚幻》剧情战役序章", Points = 20, Unlocked = true });
        AllCollectionItems.Add(new CollectionItemViewModel { TabGroup = "成就", Category = "对战", Title = "钢铁洪流", Description = "在一场遭遇战中击败 3 名冷酷电脑", Points = 50, Unlocked = true });
        AllCollectionItems.Add(new CollectionItemViewModel { TabGroup = "成就", Category = "多人模式", Title = "联合指挥", Description = "完成一次 4 人以上协同突袭行动", Points = 40, Unlocked = false });
        AllCollectionItems.Add(new CollectionItemViewModel { TabGroup = "成就", Category = "其他", Title = "全阵营精通", Description = "使用全部 11 个阵营各赢得一场对局", Points = 100, Unlocked = false });
        AllCollectionItems.Add(new CollectionItemViewModel { TabGroup = "成就勋章", Category = "基础", Title = "先锋徽记", Description = "首次启动 Cylearun 虚幻客户端", Points = 10, Unlocked = true });
        AllCollectionItems.Add(new CollectionItemViewModel { TabGroup = "成就勋章", Category = "天梯", Title = "第一赛季精英", Description = "在天梯排位赛达到黄金段位以上", Points = 80, Unlocked = false });
        AllCollectionItems.Add(new CollectionItemViewModel { TabGroup = "个性化", Category = "基础", Title = "经典苍穹名片", Description = "默认指挥官名片背景", Points = 0, Unlocked = true });
        AllCollectionItems.Add(new CollectionItemViewModel { TabGroup = "皮肤", Category = "基础", Title = "虚幻全息主题", Description = "默认科幻青蓝 HUD 界面主题", Points = 0, Unlocked = true });
        ApplyCollectionFilter();


        Friends.Add(new FriendItem { Name = "Starforge_Alpha", Status = "在线 · 大厅中", StatusHex = "#5CE882", Detail = "当前频道：官方01" });
        Friends.Add(new FriendItem { Name = "IceField_Pro", Status = "游戏中", StatusHex = "#39BEF1", Detail = "冰天雪地 2v2" });
        Friends.Add(new FriendItem { Name = "Echo_Scout", Status = "离线", StatusHex = "#7BA4B3", Detail = "2 小时前在线" });

        MatchRecords.Add(new MatchRecordItem { Result = "胜利", ResultHex = "#5CE882", MapName = "冰天雪地", FactionName = "地球联合理事会", Mode = "标准对战", Duration = "21:14", TimeLabel = "今天 20:15" });
        MatchRecords.Add(new MatchRecordItem { Result = "胜利", ResultHex = "#5CE882", MapName = "围困之都", FactionName = "盟军", Mode = "遭遇战 1v3", Duration = "16:40", TimeLabel = "昨天 23:02" });
        MatchRecords.Add(new MatchRecordItem { Result = "失败", ResultHex = "#FF5A4E", MapName = "标准锦标赛-A", FactionName = "苏联", Mode = "天梯 1v1", Duration = "14:09", TimeLabel = "2天前" });
    }

    private void InitializeModPacks()
    {
        ModPacks.Clear();
        foreach (var pack in ModPackCatalog.CreateDefaultList())
        {
            if (Settings.ModDirectories.TryGetValue(pack.Id, out var savedDir))
                pack.InstallDirectory = savedDir;
            else if (pack.Id == "cylearun" && !string.IsNullOrWhiteSpace(Settings.GameDirectory))
                pack.InstallDirectory = Settings.GameDirectory;
            ModPacks.Add(pack);
        }

        ActiveMod = ModPacks.FirstOrDefault(m => m.Id == Settings.ActiveModId) ?? ModPacks.FirstOrDefault();
    }

    private void InitializeSkirmishSlots()
    {
        SkirmishSlots.Clear();
        SkirmishSlots.Add(new PlayerSlotViewModel(new PlayerSlot
        {
            State = SlotState.Human,
            Username = Settings.Username,
            Clan = Settings.Clan,
            Title = Settings.Title,
            FactionId = "fue",
            ColorIndex = 5,
            SpawnLocation = 1,
            Team = PlayerTeam.A,
            IsHost = true
        }, 0, OpenSideSelectForSlot));

        SkirmishSlots.Add(new PlayerSlotViewModel(new PlayerSlot
        {
            State = SlotState.Bot,
            Difficulty = BotDifficulty.Hard,
            FactionId = "allied",
            ColorIndex = 1,
            SpawnLocation = 2,
            Team = PlayerTeam.B
        }, 1, OpenSideSelectForSlot, RemoveSkirmishSlot));

        SkirmishSlots.Add(new PlayerSlotViewModel(new PlayerSlot
        {
            State = SlotState.Empty,
            FactionId = "random",
            ColorIndex = 2,
            SpawnLocation = 0,
            Team = PlayerTeam.None
        }, 2, OpenSideSelectForSlot, RemoveSkirmishSlot));
    }

    private void InitializeRaidSlots()
    {
        RaidSlots.Clear();
        RaidSlots.Add(new PlayerSlotViewModel(new PlayerSlot
        {
            State = SlotState.Human,
            Username = Settings.Username,
            Clan = Settings.Clan,
            Title = Settings.Title,
            FactionId = "fue",
            ColorIndex = 5,
            SpawnLocation = 1,
            Team = PlayerTeam.A,
            IsHost = true,
            PingMs = 12
        }, 0, OpenSideSelectForSlot));

        for (int i = 1; i < 6; i++)
        {
            RaidSlots.Add(new PlayerSlotViewModel(new PlayerSlot
            {
                State = SlotState.Empty,
                FactionId = "random",
                ColorIndex = i % YrColorPalette.Colors.Count,
                Team = PlayerTeam.A
            }, i, OpenSideSelectForSlot));
        }

        RaidChatLines.Add("[系统]: 已进入突袭房间，点击空位可添加协同玩家或 AI 队友。");
        RaidChatLines.Add("[房间]: TESTID: EX1 NOT NB");
        RaidChatLines.Add("[房间]: TESTID: EX1 NB");
    }

    private void AddSkirmishSlot()
    {
        if (!CanAddSkirmishSlot) return;
        int idx = SkirmishSlots.Count;
        SkirmishSlots.Add(new PlayerSlotViewModel(new PlayerSlot
        {
            State = SlotState.Bot,
            Difficulty = BotDifficulty.Hard,
            FactionId = "random",
            ColorIndex = idx % YrColorPalette.Colors.Count,
            SpawnLocation = 0,
            Team = PlayerTeam.None
        }, idx, OpenSideSelectForSlot, RemoveSkirmishSlot)
        {
            MaxSpawnLocations = SelectedMap?.MaxPlayers ?? 8
        });
        OnPropertyChanged(nameof(CanAddSkirmishSlot));
    }

    private void RemoveSkirmishSlot(PlayerSlotViewModel slot)
    {
        if (slot.IsHost || SkirmishSlots.Count <= 2) return;
        SkirmishSlots.Remove(slot);
        OnPropertyChanged(nameof(CanAddSkirmishSlot));
    }

    private void OpenSideSelectForSlot(PlayerSlotViewModel slot)
    {
        EditingSlot = slot;
        PreviewFaction = FactionCatalog.GetById(slot.Model.FactionId);
        IsSideSelectOpen = true;
    }

    private void CommitSide(string factionId)
    {
        EditingSlot?.SetFaction(factionId);
        IsSideSelectOpen = false;
    }

    private void OpenRaidRoom(RaidMissionDefinition raid)
    {
        ActiveRaid = raid;
        RaidChatLines.Add($"[系统]: 当前突袭任务已切换为「{raid.TitleZh}」（{raid.ModeLabel}）。");
    }

    private void SendRaidChat()
    {
        var text = RaidChatInput.Trim();
        if (text.Length == 0) return;
        RaidChatLines.Add($"[{Username}]: {text}");
        RaidChatInput = string.Empty;
    }

    private void SyncHostProfile()
    {
        foreach (var s in SkirmishSlots) s.SyncHumanProfile(Username, Clan, PlayerTitle);
        foreach (var s in RaidSlots) s.SyncHumanProfile(Username, Clan, PlayerTitle);
    }

    private static bool IsDebugEnvironmentRequested()
    {
        var env = Environment.GetEnvironmentVariable("CYLEARUN_DEBUG");
        if (string.Equals(env, "1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(env, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--debug", StringComparison.OrdinalIgnoreCase));
    }

    public void ToggleDebugMode()
    {
        IsDebugMode = !IsDebugMode;
        if (!IsDebugMode)
            IsLaunchInspectorOpen = false;
        StatusMessage = IsDebugMode
            ? "已开启开发者调试模式 (Ctrl+Shift+F12 关闭)"
            : "已关闭开发者调试模式";
    }

    public void RefreshGameStatus()
    {
        var cmd = _launcherService.ResolveLaunchCommand(Settings.GameDirectory, Settings);
        if (!cmd.ExecutableExists && string.IsNullOrWhiteSpace(Settings.GameDirectory))
        {
            var detected = SettingsService.AutoDetectGameDirectory(activeModId: ActiveMod?.Id);
            if (!string.IsNullOrEmpty(detected))
                cmd = _launcherService.ResolveLaunchCommand(detected, Settings);
        }

        IsGameExecutableReady = cmd.ExecutableExists;
        GameStatusSummary = cmd.ExecutableExists
            ? $"就绪：{cmd.ResolvedMethod} ({Path.GetFileName(cmd.ExecutablePath)})"
            : string.IsNullOrWhiteSpace(Settings.GameDirectory)
                ? "未检测到内置 Game 目录（仅调试模式需手动指定）"
                : $"未在目录中检测到游戏可执行文件：{Settings.GameDirectory}";
    }

    public void RefreshMaps()
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(Settings.GameDirectory))
        {
            dirs.Add(Path.Combine(Settings.GameDirectory, "Maps"));
            dirs.Add(Path.Combine(Settings.GameDirectory, "Maps", "Battle"));
            dirs.Add(Settings.GameDirectory);
        }

        var extraMaps = Environment.GetEnvironmentVariable("CYLEARUN_MAPS_DIR");
        if (!string.IsNullOrWhiteSpace(extraMaps) && Directory.Exists(extraMaps))
            dirs.Add(extraMaps);

        dirs.Add(Path.Combine(AppContext.BaseDirectory, "Assets", "DefaultMaps"));

        var loaded = _mapService.LoadMaps(dirs);
        AllMaps.Clear();
        foreach (var m in loaded) AllMaps.Add(m);

        SelectedMap = AllMaps.FirstOrDefault(m => m.Id == SelectedMap?.Id) ?? AllMaps.FirstOrDefault();
        MapBrowserSelected = SelectedMap;
        ApplyMapFilter();
    }

    private void ApplyMapFilter()
    {
        FilteredMaps.Clear();
        var kw = MapSearchText.Trim();
        foreach (var m in AllMaps)
        {
            if (ShowUnofficialMaps && m.IsOfficial) continue;
            if (!ShowUnofficialMaps && !m.IsOfficial) continue;
            if (kw.Length > 0 && m.DisplayName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            FilteredMaps.Add(m);
        }
        if (MapBrowserSelected == null && FilteredMaps.Count > 0)
            MapBrowserSelected = FilteredMaps[0];
    }

    public void RefreshSaveGames()
    {
        SaveGames.Clear();
        foreach (var s in _saveService.LoadSaves(Settings.GameDirectory))
            SaveGames.Add(s);
        SelectedSaveGame = SaveGames.FirstOrDefault();
    }

    private void ApplyCollectionFilter()
    {
        FilteredCollectionItems.Clear();
        foreach (var item in AllCollectionItems)
        {
            if (!item.TabGroup.Equals(CollectionTab, StringComparison.OrdinalIgnoreCase)) continue;
            if (HideLockedCollection && !item.Unlocked) continue;
            FilteredCollectionItems.Add(item);
        }
    }

    private void UpdateStatus()
    {
        OnPropertyChanged(nameof(OnlineChannelCount));
        OnPropertyChanged(nameof(CnCNetStatusText));
        OnPropertyChanged(nameof(EmptyRoomHint));
    }

    private void OnUi(Action action) => _dispatcher.BeginInvoke(new Action(() =>
    {
        if (!_lifetime.IsCancellationRequested) action();
    }));

    private void InitializeLobby()
    {
        // Avoid queuing dispatcher work for every IRC advertisement.
        _cncnet.RoomsUpdated += _ => _roomsDirty = true;
        _roomTimer.Tick += (_, _) =>
        {
            if (!_roomsDirty || CurrentScreen != AppScreen.MultiplayerLobby || SuppressAutoConnect) return;
            _roomsDirty = false;
            AllRooms.Clear();
            foreach (var room in _cncnet.Rooms) AllRooms.Add(room);
            ApplyRoomFilter();
        };
        _cncnet.ConnectionStateChanged += (connected, reason) => OnUi(() =>
        {
            IsCnCNetConnected = connected;
            ActiveIrcNick = connected ? _cncnet.CurrentNick : "";
            _disconnectReason = connected ? "" : reason;
            if (!connected)
                foreach (var history in _channels.Values) history.Users.Clear();
            UpdateStatus();
        });
        _cncnet.UsersUpdated += (channel, users) => OnUi(() =>
        {
            if (!_channels.TryGetValue(channel, out var history)) return;
            history.Users.Clear();
            foreach (var user in users) history.Users.Add(user);
            if (history.Users == OnlineChannelUsers) UpdateStatus();
        });
        _cncnet.ChatLineAdded += (channel, line) => OnUi(() => AppendChat(channel, line));
        _cncnet.TunnelsUpdated += tunnels => OnUi(() =>
        {
            var endpoint = ActiveRoomSession?.Room.TunnelAddress ?? SelectedTunnel?.EndpointKey;
            AvailableTunnels.Clear();
            foreach (var tunnel in tunnels.OrderBy(t => t.PingMs > 0 ? t.PingMs : int.MaxValue))
                AvailableTunnels.Add(tunnel);
            if (IsInMultiplayerRoom) SyncRoom(_cncnet.ActiveRoom);
            else SelectedTunnel = AvailableTunnels.FirstOrDefault(t => t.EndpointKey == endpoint)
                ?? AvailableTunnels.FirstOrDefault(t => t.Version == 3 && t.PingMs > 0);
        });
        _cncnet.RoomStateChanged += _ => OnUi(() => SyncRoom(_cncnet.ActiveRoom));
        _cncnet.JoinError += error => OnUi(() => LobbyError = error);
        _cncnet.MatchLaunchReady += (ini, config, room) => OnUi(() =>
        {
            if (_cncnet.ActiveRoom?.Room.ChannelName != room.ChannelName) return;
            try { HandleLaunchResult(_launcherService.Launch(ini, Settings, sourceMapPath: SelectedMap?.FilePath)); }
            catch (Exception ex) { LobbyError = ex.Message; }
        });
    }

    private async Task ConnectCnCNetAsync()
    {
        if (IsCnCNetConnecting || _cncnet.IsConnected || SuppressAutoConnect) return;
        IsCnCNetConnecting = true;
        LobbyError = "";
        UpdateStatus();
        _roomTimer.Start();
        try { await _cncnet.ConnectAsync(Username, CnCNetNickname, TunnelCache, _lifetime.Token); }
        catch (Exception ex) { _disconnectReason = ex.Message; }
        finally { IsCnCNetConnecting = false; UpdateStatus(); }
    }

    public void Shutdown()
    {
        _roomTimer.Stop();
        _lifetime.Cancel();
        _cncnet.Dispose();
        _lifetime.Dispose();
    }

    private async Task RunLobbyAsync(Func<Task> operation)
    {
        LobbyError = "";
        try { await operation(); }
        catch (Exception ex) { LobbyError = ex.Message; }
    }

    private ICommand LobbyCommand(Func<Task> operation)
    {
        bool busy = false;
        return new RelayCommand(async () =>
        {
            if (busy) return;
            busy = true;
            try { await RunLobbyAsync(operation); }
            finally { busy = false; CommandManager.InvalidateRequerySuggested(); }
        }, () => !busy);
    }

    private void AppendChat(string channel, string line)
    {
        var lines = _channels.TryGetValue(channel, out var history) ? history.Lines
            : channel.Equals(MultiplayerRoomChannel, StringComparison.OrdinalIgnoreCase) ? RoomChatLines : null;
        if (lines == null) return;
        if (lines.Count >= 200) lines.RemoveAt(0);
        lines.Add(line);
    }

    private async Task SendChatAsync(bool room)
    {
        var channel = room ? MultiplayerRoomChannel : CurrentChannel;
        var input = room ? RoomChatInput : LobbyChatInput;
        if (string.IsNullOrWhiteSpace(input)) return;
        if (room) await _cncnet.SendRoomChatAsync(input.Trim());
        else await _cncnet.SendLobbyChatAsync(channel, input.Trim());
        AppendChat(channel, $"<{ActiveIrcNick}> {input.Trim()}");
        if (room && RoomChatInput == input) RoomChatInput = "";
        if (!room && LobbyChatInput == input) LobbyChatInput = "";
    }

    private static bool SameListing(MultiplayerRoomInfo a, MultiplayerRoomInfo b) =>
        a.RoomId == b.RoomId && a.RoomName == b.RoomName && a.HostName == b.HostName &&
        a.MapName == b.MapName && a.GameMode == b.GameMode && a.TunnelAddress == b.TunnelAddress &&
        a.TunnelName == b.TunnelName && a.PingMs == b.PingMs && a.HasPassword == b.HasPassword &&
        a.IsLocked == b.IsLocked && a.CurrentPlayers == b.CurrentPlayers && a.MaxPlayers == b.MaxPlayers &&
        a.PlayerNames.SequenceEqual(b.PlayerNames);

    private void ApplyRoomFilter()
    {
        var selected = SelectedRoom?.RoomId;
        var roomKey = RoomSearchText.Trim();
        var playerKey = PlayerSearchText.Trim();
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        int index = 0;
        foreach (var room in AllRooms)
        {
            if (room.IsOfficialYrChannel != (_channel == "#cncnet-yr")) continue;
            if (!room.RoomName.Contains(roomKey, comparison) && !room.RoomId.Contains(roomKey, comparison)) continue;
            if (!room.HostName.Contains(playerKey, comparison) && !room.PlayerNames.Any(n => n.Contains(playerKey, comparison))) continue;
            if (index == FilteredRooms.Count) FilteredRooms.Add(room);
            else if (!SameListing(FilteredRooms[index], room)) FilteredRooms[index] = room;
            index++;
        }
        while (FilteredRooms.Count > index) FilteredRooms.RemoveAt(FilteredRooms.Count - 1);
        SelectedRoom = FilteredRooms.FirstOrDefault(r => r.RoomId == selected) ?? FilteredRooms.FirstOrDefault();
    }

    private async Task CreateRoomAsync()
    {
        if (!_cncnet.IsConnected) throw new InvalidOperationException("请先连接 CnCNet");
        if (NewRoomMaxPlayers is < 2 or > 8) throw new InvalidOperationException("人数范围为 2 至 8");
        if (_cncnet.ActiveLobbyChannel != CurrentChannel)
            _cncnet.SetActiveLobbyChannel(CurrentChannel);
        await _cncnet.CreateRoomAsync(string.IsNullOrWhiteSpace(NewRoomName) ? $"{ActiveIrcNick} 的房间" : NewRoomName.Trim(),
            NewRoomMaxPlayers, NewRoomPassword, SelectedTunnel, SelectedMap?.DisplayName ?? "", "", OptGameMode, _lifetime.Token);
        NewRoomPassword = "";
        IsCreateRoomOpen = false;
    }

    private void CancelPassword()
    {
        PendingPasswordRoom = null;
        JoinRoomPassword = "";
        IsPasswordModalOpen = false;
    }

    private async Task JoinRoomAsync(MultiplayerRoomInfo? room, string? password = null)
    {
        if (room == null) return;
        if (room.HasPassword && string.IsNullOrWhiteSpace(password))
        {
            PendingPasswordRoom = room;
            IsPasswordModalOpen = true;
            return;
        }
        await _cncnet.JoinRoomAsync(room, password, _lifetime.Token);
        if (_cncnet.ActiveRoom != null) CancelPassword();
    }

    private void SyncRoom(CnCNetRoomSession? session, IReadOnlyList<PlayerSlot>? previewSlots = null)
    {
        if (MultiplayerRoomChannel != session?.Room.ChannelName)
        {
            RoomChatLines.Clear();
            RoomChatInput = "";
        }
        if (session == null && IsInMultiplayerRoom && !IsRoomHost)
        {
            SelectedMap = _previousMap;
            OptGameMode = _previousMode;
        }
        if (session is { IsHost: false } && !IsInMultiplayerRoom)
        {
            _previousMap = SelectedMap;
            _previousMode = OptGameMode;
        }
        ActiveRoomSession = session;
        RoomSlots.Clear();
        if (session != null)
        {
            CancelPassword();
            IsCreateRoomOpen = false;
            _syncingRoom = true;
            try
            {
                SelectedTunnel = AvailableTunnels.FirstOrDefault(t => t.EndpointKey == session.Room.TunnelAddress);
                if (!session.IsHost)
                {
                    SelectedMap = AllMaps.FirstOrDefault(m => m.DisplayName == session.Room.MapName);
                    OptGameMode = session.Room.GameMode;
                }
                var slots = previewSlots ?? session.Slots;
                for (int i = 0; i < 8; i++)
                {
                    var vmSlot = new PlayerSlotViewModel(
                        i < slots.Count ? slots[i] : new PlayerSlot(),
                        i,
                        openSideSelect: slot => { if (IsRoomHost) slot.CycleFactionCommand.Execute(null); },
                        removeRequested: slot => { if (IsRoomHost && slot.IsBot) { slot.State = SlotState.Empty; BroadcastOptions(); } },
                        onMutated: () => { if (IsRoomHost) BroadcastOptions(); })
                    {
                        MaxSpawnLocations = SelectedMap?.MaxPlayers ?? 8
                    };
                    RoomSlots.Add(vmSlot);
                }
            }
            finally { _syncingRoom = false; }
        }
        foreach (var name in new[] { nameof(ActiveRoomSession), nameof(IsInMultiplayerRoom), nameof(IsRoomHost),
            nameof(IsRoomReady), nameof(IsRoomLocked), nameof(MultiplayerRoomTitle), nameof(MultiplayerRoomChannel),
            nameof(MultiplayerRoomTunnelSummary), nameof(RoomActionText), nameof(RoomLockText) })
            OnPropertyChanged(name);
    }

    private List<PlayerSlot> OccupiedSlots() => RoomSlots.Where(s => s.IsOccupied).Select(s => s.Model).ToList();

    private void BroadcastOptions()
    {
        if (IsRoomHost && !_syncingRoom && !SuppressAutoConnect)
            _ = RunLobbyAsync(() => _cncnet.BroadcastRoomStateAsync(OccupiedSlots(), SelectedMap?.DisplayName ?? "", OptGameMode));
    }

    private Task AddRoomAiAsync()
    {
        var slots = OccupiedSlots();
        if (!IsRoomHost || slots.Count >= Math.Min(ActiveRoomSession!.Room.MaxPlayers, SelectedMap?.MaxPlayers ?? 8))
            throw new InvalidOperationException("没有可用的玩家位置");
        slots.Add(new PlayerSlot { State = SlotState.Bot, ColorIndex = slots.Count, IsReady = true });
        return _cncnet.BroadcastRoomStateAsync(slots, SelectedMap?.DisplayName ?? "", OptGameMode);
    }

    private Task PreviewRoomSpawnAsync()
    {
        var tunnel = SelectedTunnel ?? ActiveRoomSession?.Tunnel;
        var config = new NetworkMatchSessionConfig
        {
            LocalPlayerName = ActiveIrcNick, IsHost = IsRoomHost, GameId = 1, LocalPort = 1234,
            TunnelIp = tunnel?.Address ?? "127.0.0.1", TunnelPort = tunnel?.Port ?? 50000
        };
        var ini = SpawnIniBuilder.BuildMatchIni(OccupiedSlots(), MatchOptions, SelectedMap, networkSession: config);
        LastLaunchResult = _launcherService.Launch(ini, Settings, sourceMapPath: SelectedMap?.FilePath, dryRunOnly: true);
        IsLaunchInspectorOpen = true;
        return Task.CompletedTask;
    }


    public void SeedPreviewLobbyForScreenshot()
    {
        if (!SuppressAutoConnect) return;
        IsCnCNetConnected = true;
        ActiveIrcNick = "CY_Orion";
        SelectedTunnel = new CnCNetTunnelInfo { CountryCode = "HK", Name = "Hong Kong 01",
            Address = "192.0.2.1", Port = 50000, Version = 3, PingMs = 28 };
        AvailableTunnels.Add(SelectedTunnel);
        string[] players = { ActiveIrcNick, "Nova", "Atlas", "Vega", "Luna", "Echo", "Falcon", "Jade" };
        foreach (var player in players) OnlineChannelUsers.Add(player);
        UpdateStatus();
        for (int i = 0; i < players.Length; i++)
        {
            var id = $"#cncnet-yr-game{4200 + i}";
            AllRooms.Add(new MultiplayerRoomInfo
            {
                RoomId = id, ChannelName = id, HostName = players[i], RoomName = $"{players[i]} · 自由对战",
                MapName = AllMaps.ElementAtOrDefault(i)?.DisplayName ?? "冰天雪地", GameMode = OptGameMode,
                CurrentPlayers = 2 + i % 3, MaxPlayers = 8, PingMs = 28 + i * 9, HasPassword = i % 3 == 1,
                TunnelName = SelectedTunnel.Name, TunnelAddress = SelectedTunnel.EndpointKey
            });
        }
        ApplyRoomFilter();
        ActiveLobbyChatLines.Add("<Nova> 有人一起打 2v2 吗？");
        ActiveLobbyChatLines.Add("<CY_Orion> 房间已开，欢迎加入！");
        ActiveLobbyChatLines.Add("<Atlas> 我来补位。");
    }

    public void ShowPreviewRoomForScreenshot()
    {
        if (!SuppressAutoConnect || SelectedRoom == null) return;
        SyncRoom(new CnCNetRoomSession { Room = SelectedRoom, IsHost = true }, new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = ActiveIrcNick, IsHost = true, IsLocalPlayer = true, PingMs = 28 },
            new PlayerSlot { State = SlotState.Human, Username = "Nova", ColorIndex = 2, IsReady = true, PingMs = 42 },
            new PlayerSlot { State = SlotState.Bot, IsReady = true, ColorIndex = 4 }
        });
        RoomChatLines.Add("<Nova> 已准备，等待开始。");
        RoomChatLines.Add("<CY_Orion> 再等一位指挥官。");
    }

    private void ExecuteMatchLaunch(IEnumerable<PlayerSlotViewModel> slots, GameMapInfo? map, bool isSinglePlayer)
    {
        try
        {
            var ini = SpawnIniBuilder.BuildMatchIni(
                slots.Select(s => s.Model).ToList(),
                MatchOptions,
                map,
                isSinglePlayer: isSinglePlayer);
            HandleLaunchResult(_launcherService.Launch(ini, Settings, sourceMapPath: map?.FilePath));
        }
        catch (Exception ex)
        {
            StatusMessage = $"启动失败：{ex.Message}";
        }
    }

    private void HandleLaunchResult(LaunchResult result)
    {
        LastLaunchResult = result;
        if (result.IsDryRun)
        {
            if (IsDebugMode)
            {
                StatusMessage = result.Message;
                IsLaunchInspectorOpen = true;
            }
            else
            {
                StatusMessage = "当前客户端尚未内置游戏本体资源（Game 目录），请安装完整整合包后启动。";
            }
            return;
        }

        StatusMessage = result.Message;
        if (!result.Launched)
        {
            if (IsDebugMode)
                IsLaunchInspectorOpen = true;
        }
        else if (Settings.CloseAfterLaunch)
        {
            Application.Current.Shutdown();
        }
    }

    private void BrowseGameDirectory()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "请选择红色警戒2：尤里的复仇 游戏根目录（包含 gamemd.exe / Syringe.exe）",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(Settings.GameDirectory) ? Settings.GameDirectory : string.Empty
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            GameDirectory = dialog.SelectedPath;
            if (ActiveMod != null && ActiveMod.Id == "cylearun")
            {
                ActiveMod.InstallDirectory = dialog.SelectedPath;
                Settings.ModDirectories[ActiveMod.Id] = dialog.SelectedPath;
                SaveSettings();
            }
        }
    }

    private void ConfigureModFolder(ModPackDefinition mod)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = $"请选择模组「{mod.NameZh}」的安装目录",
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(mod.InstallDirectory) ? mod.InstallDirectory : string.Empty
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            mod.InstallDirectory = dialog.SelectedPath;
            Settings.ModDirectories[mod.Id] = dialog.SelectedPath;
            SaveSettings();
            // Refresh collection view cleanly
            var idx = ModPacks.IndexOf(mod);
            if (idx >= 0)
            {
                ModPacks.RemoveAt(idx);
                ModPacks.Insert(idx, mod);
            }
            if (ActiveMod?.Id == mod.Id && mod.IsInstalled)
                GameDirectory = mod.InstallDirectory;
            StatusMessage = $"已绑定「{mod.NameZh}」目录：{dialog.SelectedPath}";
        }
    }

    private void BrowseExternalSave()
    {
        using var dialog = new System.Windows.Forms.OpenFileDialog
        {
            Filter = "红警存档文件 (*.SAV)|*.SAV|所有文件 (*.*)|*.*",
            Title = "选择要载入的存档文件"
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            var ini = SpawnIniBuilder.BuildLoadSaveIni(dialog.FileName, Username);
            HandleLaunchResult(_launcherService.Launch(ini, Settings));
        }
    }

    private void SaveSpawnIniToDisk()
    {
        if (LastLaunchResult == null) return;
        using var dialog = new System.Windows.Forms.SaveFileDialog
        {
            FileName = "spawn.ini",
            Filter = "INI 配置文件 (*.ini)|*.ini",
            Title = "导出 spawn.ini"
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            File.WriteAllText(dialog.FileName, LastLaunchResult.SpawnIniContent, new System.Text.UTF8Encoding(false));
            StatusMessage = $"已导出：{dialog.FileName}";
        }
    }

    public void SaveSettings() => _settingsService.Save(Settings);
}
