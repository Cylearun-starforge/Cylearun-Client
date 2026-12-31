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
}

public enum CampaignSubPage
{
    Hub,
    MainStory,
    Expansion,
    Archives,
    FanMissions
}

public sealed class NewsSlideItem : ObservableObject
{
    private bool _isActive;
    public bool IsActive { get => _isActive; set => SetProperty(ref _isActive, value); }
    public int Index { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string ImageAsset { get; init; } = string.Empty;
    public string Body { get; init; } = string.Empty;
}

public sealed class WatchlistItem
{
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = "在线";
    public string StatusHex { get; init; } = "#5CE882";
}

[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed partial class MainViewModel : ObservableObject
{
    partial void AttachDiagnosticsHooks();
    partial void OnDiagnosticMapsRefreshed();

    private readonly SettingsService _settingsService;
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
    public bool IsUserProfileOpen
    {
        get => _isUserProfileOpen;
        set
        {
            if (SetProperty(ref _isUserProfileOpen, value) && value)
                Profile = new LocalProfile(MatchRecords);
        }
    }

    private bool _isCollectionOpen;
    public bool IsCollectionOpen
    {
        get => _isCollectionOpen;
        set
        {
            if (SetProperty(ref _isCollectionOpen, value) && value)
            {
                Profile = new LocalProfile(MatchRecords);
                ApplyCollectionFilter();
            }
        }
    }

    private bool _isSettingsOpen;
    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set
        {
            if (SetProperty(ref _isSettingsOpen, value))
            {
                if (value) RefreshGameSettingsContext();
                else CancelHotkeyRecording();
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

    // Status Toast
    private string _statusMessage = string.Empty;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    public string StatusMessage
    {
        get => _statusMessage;
        set
        {
            _toastTimer.Stop();
            SetProperty(ref _statusMessage, value);
            if (!string.IsNullOrEmpty(value)) _toastTimer.Start();
        }
    }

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

    public string Renderer
    {
        get => Settings.Renderer;
        set { Settings.Renderer = value; OnPropertyChanged(); SaveSettings(); }
    }

    public IReadOnlyList<string> RendererCandidates { get; } = new[]
    {
        "CNC-DDraw", "TS-DDraw", "DDrawCompat", "GDI", "默认"
    };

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
            if (!SetProperty(ref _currentNewsIndex, norm)) return;
            foreach (var slide in NewsSlides) slide.IsActive = slide.Index == norm;
            OnPropertyChanged(nameof(CurrentNewsSlide));
        }
    }
    public NewsSlideItem? CurrentNewsSlide => NewsSlides.Count > 0 ? NewsSlides[_currentNewsIndex] : null;

    // Skirmish State
    public ObservableCollection<PlayerSlotViewModel> SkirmishSlots { get; } = new();
    public ObservableCollection<GameMapInfo> AllMaps { get; } = new();
    public ObservableCollection<GameMapInfo> FilteredMaps { get; } = new();
    public GameMatchOptions MatchOptions { get; private set; } = new();

    private GameMapInfo? _selectedMap;
    public GameMapInfo? SelectedMap
    {
        get => _selectedMap;
        set
        {
            if (SetProperty(ref _selectedMap, value))
            {
                _cncnet.LocalMap = value;
                int maxSpawns = value?.MaxPlayers ?? 8;
                if (!IsInMultiplayerRoom)
                {
                    // An empty row can be turned into a computer, even when the add button is hidden.
                    for (int i = SkirmishSlots.Count - 1; i >= 0 && SkirmishSlots.Count > maxSpawns; i--)
                        if (SkirmishSlots[i].IsEmpty) SkirmishSlots.RemoveAt(i);
                    if (CurrentScreen == AppScreen.Skirmish && value != null && SkirmishCapacityWarning(value) is { } warning)
                        StatusMessage = warning;
                }
                else
                {
                    foreach (var s in RoomSlots) s.MaxSpawnLocations = maxSpawns;
                    OnPropertyChanged(nameof(RoomCapacity));
                    OnPropertyChanged(nameof(CanAddRoomAi));
                }
                foreach (var s in SkirmishSlots) s.MaxSpawnLocations = maxSpawns;
                RefreshRules();
                BroadcastOptions(mapChanged: true);
                OnPropertyChanged(nameof(CanAddSkirmishSlot));
            }
        }
    }

    public bool CanAddSkirmishSlot => ActiveModeDefinition?.HumanPlayersOnly != true &&
        SkirmishSlots.Count < Math.Min(8, (SelectedMap?.MaxPlayers ?? 8) + SkirmishSlots.Count(s => s.IsObserver));

    // Rule bindings and room snapshots are shared by both lobby views.
    public string OptGameMode
    {
        get => GameModeCatalog.DisplayName(MatchOptions.GameMode);
        set
        {
            if (_syncingRoom || !CanEditRules || string.IsNullOrEmpty(value)) return;
            string mode = GameModeCatalog.DisplayName(value);
            if (mode == OptGameMode || !GameModeOptions.Contains(mode)) return;
            bool Fits(GameMapInfo map) => map.SupportsMode(mode) &&
                (IsInMultiplayerRoom ? map.IsOfficial && RoomCombatants <= map.MaxPlayers : SkirmishCapacityWarning(map) == null);
            var map = SelectedMap != null && Fits(SelectedMap) ? SelectedMap : AllMaps.FirstOrDefault(Fits);
            if (map == null)
            {
                StatusMessage = "该模式没有能容纳当前参战人数的地图，请先减少参战人数。";
                OnPropertyChanged();
                return;
            }
            CommitMapChoice(map, mode);
        }
    }

    // A locked catalog value may be outside the choices offered to players.
    public IReadOnlyList<int> CreditOptions => AllowCreditsChanges ? GameMatchOptions.CreditCandidates : new[] { OptCredits };
    public IReadOnlyList<int> UnitOptions => AllowUnitCountChanges ? GameMatchOptions.UnitCountCandidates : new[] { OptUnitCount };
    public IReadOnlyList<ChoiceOption<int>> FpsOptions => GameMatchOptions.FpsCandidates;
    public IReadOnlyList<ChoiceOption<string>> BattleTimeOptions => GameMatchOptions.BattleTimeCandidates;
    public IReadOnlyList<string> GameModeOptions { get; private set; } = Array.Empty<string>();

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
            {
                OnPropertyChanged(nameof(IsEditingBot));
                NotifyRandomSelectorBindings();
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }
    public bool IsEditingBot => EditingSlot?.IsBot == true;

    public bool IsLightCone { get; private set; }
    public GameOptionsCatalog GameOptions { get; private set; } = FactionCatalog.Load(null, false);
    public IReadOnlyList<FactionDefinition> BygoneFactions => GameOptions.BygoneFactions;
    public IReadOnlyList<FactionDefinition> FutureFactions => GameOptions.FutureFactions;
    public IReadOnlyList<FactionDefinition> SelectableRandomSelectors =>
        GameOptions.RandomSelectors.Where(s => EditingSlot == null || EditingSlot.CanSelectFaction(s.Id)).ToArray();
    public bool HasRandomSelectors => SelectableRandomSelectors.Count > 0;
    public FactionDefinition? SelectedRandomSelector
    {
        get => SelectableRandomSelectors.FirstOrDefault(s => s.Id.Equals(PreviewFaction.Id, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value != null) PreviewFaction = value;
        }
    }
    private string DefaultFactionId => GameOptions.Sides.FirstOrDefault(s =>
        s.Id.Equals(IsLightCone ? "allied" : "fue", StringComparison.OrdinalIgnoreCase))?.Id
        ?? GameOptions.Sides.FirstOrDefault()?.Id ?? "random";

    private FactionDefinition _previewFaction = FactionCatalog.Random;
    public FactionDefinition PreviewFaction
    {
        get => _previewFaction;
        set
        {
            if (SetProperty(ref _previewFaction, value))
                OnPropertyChanged(nameof(SelectedRandomSelector));
        }
    }

    private void NotifyRandomSelectorBindings()
    {
        OnPropertyChanged(nameof(SelectableRandomSelectors));
        OnPropertyChanged(nameof(HasRandomSelectors));
        OnPropertyChanged(nameof(SelectedRandomSelector));
    }

    private bool _isMapSelectOpen;
    public bool IsMapSelectOpen
    {
        get => _isMapSelectOpen;
        set
        {
            if (!SetProperty(ref _isMapSelectOpen, value)) return;
            if (!value)
            {
                _pendingMode = null;
                OnPropertyChanged(nameof(BrowserModeTitle));
                return;
            }
            OnPropertyChanged(nameof(CanBrowseCustomMaps));
            ShowUnofficialMaps = CanBrowseCustomMaps && SelectedMap?.IsOfficial == false;
            MapBrowserSelected = SelectedMap;
            ApplyMapFilter();
        }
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
    public GameMapInfo? MapBrowserSelected
    {
        get => _mapBrowserSelected;
        set
        {
            if (!SetProperty(ref _mapBrowserSelected, value)) return;
            OnPropertyChanged(nameof(FavoriteAction));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private bool _isSatelliteOpen;
    public bool IsSatelliteOpen { get => _isSatelliteOpen; set => SetProperty(ref _isSatelliteOpen, value); }
    public bool CanAssignSpawn => LocalSpawnSlot is { IsObserver: false, CanEdit: true };
    public PlayerSlotViewModel? LocalSpawnSlot => IsInMultiplayerRoom
        ? RoomSlots.FirstOrDefault(s => s.IsHuman && s.Model.IsLocalPlayer)
        : SkirmishSlots.FirstOrDefault(s => s.IsHost);

    private int _satelliteTabIndex;
    public int SatelliteTabIndex { get => _satelliteTabIndex; set => SetProperty(ref _satelliteTabIndex, value); }

    // Campaign State
    private CampaignSubPage _campaignSubPage = CampaignSubPage.Hub;
    public CampaignSubPage CampaignSubPage
    {
        get => _campaignSubPage;
        set
        {
            if (!SetProperty(ref _campaignSubPage, value)) return;
            if (value == CampaignSubPage.FanMissions) RefreshFanMissionAvailability();
            else if (value != CampaignSubPage.Hub) RefreshInstalledCampaigns();
        }
    }

    public CampaignDefinition MainStoryCampaign => CampaignCatalog.MainStory;
    public IReadOnlyList<CampaignDefinition> ExpansionDlcs => CampaignCatalog.ExpansionDlcs;
    public IReadOnlyList<CampaignDefinition> FanMissions => CampaignCatalog.FanMissions;

    private CampaignDefinition _selectedDlc = CampaignCatalog.ExpansionDlcs[0];
    public CampaignDefinition SelectedDlc
    {
        get => _selectedDlc;
        set
        {
            if (!ExpansionDlcs.Contains(value) || !SetProperty(ref _selectedDlc, value)) return;
            OnPropertyChanged(nameof(DlcMissionStatus));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private CampaignDifficulty _selectedCampaignDifficulty = CampaignDifficulty.Normal;
    public CampaignDifficulty SelectedCampaignDifficulty
    {
        get => _selectedCampaignDifficulty;
        set => SetProperty(ref _selectedCampaignDifficulty, value);
    }

    // Savegames
    public ObservableCollection<SaveGameInfo> SaveGames { get; } = new();
    private SaveGameInfo? _selectedSaveGame;
    public SaveGameInfo? SelectedSaveGame
    {
        get => _selectedSaveGame;
        set
        {
            if (SetProperty(ref _selectedSaveGame, value))
                _saveService.TrackSelection(IsLoadSaveOpen ? value : null);
        }
    }

    // Raid / Difficult Activity State
    public IReadOnlyList<RaidMissionDefinition> RaidMissions => RaidMissionCatalog.All;
    private RaidMissionDefinition? _activeRaid;
    public RaidMissionDefinition? ActiveRaid
    {
        get => _activeRaid;
        set
        {
            if (!SetProperty(ref _activeRaid, value)) return;
            OnPropertyChanged(nameof(IsRaidRoomOpen));
            RefreshRaid();
        }
    }
    public bool IsRaidRoomOpen => _activeRaid != null;

    private bool _isRaidBriefOpen;
    public bool IsRaidBriefOpen { get => _isRaidBriefOpen; set => SetProperty(ref _isRaidBriefOpen, value); }

    public ObservableCollection<PlayerSlotViewModel> RaidSlots { get; } = new();
    public ObservableCollection<string> RaidChatLines { get; } = new();
    private string _raidChatInput = string.Empty;
    public string RaidChatInput { get => _raidChatInput; set => SetProperty(ref _raidChatInput, value); }

    public GameMapInfo? RaidMap => RaidMapFile.Find(AllMaps, ActiveRaid);
    public string RaidMapName => RaidMap?.DisplayName ?? $"缺少地图「{ActiveRaid?.MapId}」";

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

    private readonly CnCNetLobbyCoordinator _cncnet;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _roomTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private static readonly string TunnelCache = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "Cylearun", "tunnels.json");
    private volatile bool _roomsDirty;
    private bool _syncingRoom;
    private GameMapInfo? _previousMap;
    private GameMatchOptions? _previousRules;
    private string _disconnectReason = "";
    public bool SuppressAutoConnect { get; set; }

    private bool _isCnCNetConnected;
    public bool IsCnCNetConnected { get => _isCnCNetConnected; private set => SetProperty(ref _isCnCNetConnected, value); }
    private bool _isCnCNetConnecting;
    public bool IsCnCNetConnecting
    {
        get => _isCnCNetConnecting;
        private set { if (SetProperty(ref _isCnCNetConnecting, value)) OnPropertyChanged(nameof(CanSubmitIrcLogin)); }
    }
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
    public string EmptyRoomHint => IsCnCNetConnected ? "当前筛选下暂无房间，可点击「创建房间」发起对局"
        : IsCnCNetConnecting ? "正在连接 CnCNet 获取实时房间..." : CnCNetStatusText;
    private sealed class ChannelHistory
    {
        public ObservableCollection<string> Lines { get; } = new();
        public ObservableCollection<string> Users { get; } = new();
    }

    private readonly Dictionary<string, ChannelHistory> _channels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#cylearun"] = new()
    };
    public string CurrentChannel => "#cylearun";
    public ObservableCollection<string> OnlineChannelUsers => _channels[CurrentChannel].Users;
    public ObservableCollection<string> ActiveLobbyChatLines => _channels[CurrentChannel].Lines;
    public ObservableCollection<CnCNetTunnelInfo> AvailableTunnels { get; } = new();
    private CnCNetTunnelInfo? _selectedTunnel;
    public CnCNetTunnelInfo? SelectedTunnel
    {
        get => _selectedTunnel;
        set
        {
            if (!_syncingRoom && IsRoomHost && !RoomIdle) return;
            if (!SetProperty(ref _selectedTunnel, value) || value == null || !IsRoomHost || _syncingRoom) return;
            _ = RunLobbyAsync(() => _cncnet.ChangeTunnelAsync(value));
        }
    }

    public ObservableCollection<PlayerSlotViewModel> RoomSlots { get; } = new();
    public ObservableCollection<string> RoomChatLines { get; } = new();
    public CnCNetRoomSession? ActiveRoomSession { get; private set; }
    public bool IsInMultiplayerRoom => ActiveRoomSession != null;
    public bool IsRoomHost => ActiveRoomSession?.IsHost == true;
    public bool IsRoomReady => _guestReady?.Matches(ActiveRoomSession) == true;
    public bool IsRoomLocked => ActiveRoomSession?.Room.IsLocked == true;
    public string MultiplayerRoomTitle => ActiveRoomSession?.Room.RoomName ?? "";
    public string MultiplayerRoomChannel => ActiveRoomSession?.Room.ChannelName ?? "";
    public string MultiplayerRoomTunnelSummary => SelectedTunnel?.DisplayText ?? ActiveRoomSession?.Tunnel?.DisplayText
        ?? ActiveRoomSession?.Room.TunnelAddress ?? "";
    public string RoomActionText => IsRoomHost ? "开始联机游戏" :
        ActiveRoomSession?.HasPendingSeat == true ? "等待确认" : IsRoomReady ? "取消准备" : "准备就绪";
    public string RoomLockText => IsRoomLocked ? "解除锁定" : "锁定房间";
    public int OccupiedRoomSeats => RoomSlots.Count(s => s.IsOccupied);
    public int RoomCapacity => Math.Min(ActiveRoomSession?.Room.MaxPlayers ?? 8, SelectedMap?.MaxPlayers ?? 8);
    public bool CanAddRoomAi => ActiveModeDefinition?.HumanPlayersOnly != true &&
        IsRoomHost && RoomIdle && OccupiedRoomSeats < (ActiveRoomSession?.Room.MaxPlayers ?? 8)
        && RoomCombatants < RoomCapacity;
    public string? RoomCover => AllMaps.FirstOrDefault(m => m.DisplayName == SelectedRoom?.MapName)?.CoverImagePath;

    public ICommand ToggleLauncherFullscreenCommand { get; }
    public ICommand SendLobbyChatCommand { get; }
    public ICommand OpenCreateRoomCommand { get; }
    public ICommand ConfirmJoinPasswordCommand { get; }
    public ICommand CancelJoinPasswordCommand { get; }
    public ICommand LeaveMultiplayerRoomCommand { get; }
    public ICommand SendRoomChatCommand { get; }
    public ICommand RefreshCustomMapsCommand { get; }
    public ICommand ToggleRoomReadyCommand { get; }
    public ICommand ToggleRoomLockCommand { get; }
    public ICommand AddRoomAiSlotCommand { get; }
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

    public ObservableCollection<WatchlistItem> WatchlistItems { get; } = new();
    public ObservableCollection<MatchRecordEntry> MatchRecords { get; } = new();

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
    public ICommand SetCampaignDifficultyCommand { get; }
    public ICommand StartCampaignCommand { get; }
    public ICommand LaunchSelectedSaveCommand { get; }

    public ICommand OpenRaidCommand { get; }
    public ICommand CloseRaidRoomCommand { get; }
    public ICommand SendRaidChatCommand { get; }
    public ICommand StartRaidMatchCommand { get; }

    public ICommand RefreshRoomsCommand { get; }
    public ICommand ConfirmCreateRoomCommand { get; }
    public ICommand JoinSelectedRoomCommand { get; }
    public ICommand QuickMatchCommand { get; }

    public ICommand OpenCollectionTabCommand { get; }

    internal SupportLog? LocalSupport { get; }
    private readonly Func<bool> _hasGameProcess;

    public MainViewModel(bool offline = false, ComponentUpdateService? updates = null, SupportLog? support = null,
        SettingsService? settingsService = null, Func<bool>? hasGameProcess = null, MatchHistoryService? history = null,
        CnCNetLobbyCoordinator? lobby = null)
    {
        if (history != null) _history = history;
        _hasGameProcess = hasGameProcess ?? HasRunningGameProcess;
        LocalSupport = support;
        SuppressAutoConnect = offline;
        EncodingInitializer.EnsureRegistered();
        _settingsService = settingsService ?? new SettingsService();
        try { _network = lobby == null ? _settingsService.LoadNetworkProfile() : CnCNetNetworkProfile.Public; }
        catch (InvalidDataException ex) { _networkError = ex.Message; }
        _cncnet = lobby ?? CreateLobby();
        Settings = _settingsService.Load();
        if (LocalSupport != null) LocalSupport.GameDirectory = Settings.GameDirectory;
#if !DEBUG && !DEVELOPER
        // Player builds ignore launch protocol overrides even if settings.toml came from a diagnostic profile.
        var defaults = new LauncherSettings();
        Settings.LaunchMethod = defaults.LaunchMethod;
        Settings.CustomExecutable = defaults.CustomExecutable;
        Settings.CustomArguments = defaults.CustomArguments;
#endif
        _toastTimer.Tick += (_, _) => StatusMessage = "";

        // Initialize commands
        SaveRulesCommand = new RelayCommand(SaveRules, () => CanEditRules);
        LoadRulesCommand = new RelayCommand(LoadRules, () => CanEditRules && SavedRules != null);
        ResetRulesCommand = new RelayCommand(() => ApplyRules(DefaultRules()), () => CanEditRules);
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
        CommitSideCommand = new RelayCommand(() => CommitSide(PreviewFaction.Id),
            () => EditingSlot?.CanSelectFaction(PreviewFaction.Id) != false);
        CommitRandomSideCommand = new RelayCommand(() => CommitSide("random"),
            () => EditingSlot?.CanSelectFaction("random") != false);
        CommitObserverSideCommand = new RelayCommand(() => CommitSide("observer"), CanObserve);
        ConfirmMapSelectionCommand = new RelayCommand(() =>
        {
            if (!HasVisibleMap() || MapBrowserSelected is not { } map) return;
            if (IsInMultiplayerRoom)
            {
                if (RoomCombatants > map.MaxPlayers)
                {
                    StatusMessage = $"「{map.DisplayName}」最多支持 {map.MaxPlayers} 人，房间已有 {RoomCombatants} 人参战。请减少人数或选择更大的地图。";
                    return;
                }
            }
            else if (SkirmishCapacityWarning(map, choosingMap: true) is { } warning)
            {
                StatusMessage = warning;
                return;
            }
            try
            {
                using var verified = IsInMultiplayerRoom && !map.IsOfficial
                    ? RoomMapFile.OpenSelected(RoomMaps, map, BrowserMode) : null;
                CommitMapChoice(map, BrowserMode);
            }
            catch (InvalidOperationException ex)
            {
                CustomMapStatus = StatusMessage = ex.Message;
                return;
            }
            StatusMessage = "";
            IsMapSelectOpen = false;
        }, HasVisibleMap);
        AssignSpawnFromSatelliteCommand = new RelayCommand(p =>
        {
            if (!CanAssignSpawn || LocalSpawnSlot is not { } target) return;
            var slots = IsInMultiplayerRoom ? RoomSlots : SkirmishSlots;
            if (p is "Random") target.SetSpawnLocation(0);
            if (p is not int spawnIdx || SelectedMap?.SpawnPoints.Any(s => s.Index == spawnIdx) != true) return;
            if (slots.Any(s => s != target && s.IsOccupied && s.Model.SpawnLocation == spawnIdx))
            {
                StatusMessage = $"{spawnIdx} 号出生点已被占用。";
                return;
            }
            target.SetSpawnLocation(spawnIdx);
            StatusMessage = $"已将玩家出生点设置为 {spawnIdx} 号点位";
        }, _ => CanAssignSpawn);
        StartSkirmishCommand = new RelayCommand(async () => await PlaySkirmishAsync(), () => !_skirmishRunning);

        SetCampaignSubPageCommand = new RelayCommand(p =>
        {
            if (Enum.TryParse<CampaignSubPage>(p?.ToString(), true, out var page))
                CampaignSubPage = page;
        });
        SelectDlcCommand = new RelayCommand(p => { if (p is CampaignDefinition c) SelectedDlc = c; });
        SetCampaignDifficultyCommand = new RelayCommand(p =>
        {
            if (Enum.TryParse<CampaignDifficulty>(p?.ToString(), true, out var diff))
                SelectedCampaignDifficulty = diff;
        });
        StartCampaignCommand = new RelayCommand(StartCampaign, CanStartCampaign);
        LaunchSelectedSaveCommand = new RelayCommand(() =>
        {
            if (SelectedSaveGame == null) return;
            if (!_saveService.IsCurrent(Settings.GameDirectory, SelectedSaveGame))
            {
                RefreshSaveGames();
                SelectedSaveGame = null;
                StatusMessage = "存档已更改或移除。列表已刷新，请重新选择。";
                return;
            }
            var ini = SpawnIniBuilder.BuildLoadSaveIni(SelectedSaveGame.FileName, Username);
            LaunchGame(ini, SelectedSaveGame.DisplayTitle, "载入存档", "—");
        }, () => SelectedSaveGame != null);

        OpenRaidCommand = new RelayCommand(p =>
        {
            if (p is RaidMissionDefinition raid) OpenRaidRoom(raid);
        });
        CloseRaidRoomCommand = new RelayCommand(() => { ActiveRaid = null; IsRaidBriefOpen = false; });
        SendRaidChatCommand = new RelayCommand(SendRaidChat);
        StartRaidMatchCommand = new RelayCommand(async () => await PlaySkirmishAsync(raid: true),
            () => !_skirmishRunning && RaidMap != null && RaidSlots.Count >= 2);

        InitializeLobby();
        ToggleLauncherFullscreenCommand = new RelayCommand(() => (Application.Current.MainWindow as MainWindow)?.ToggleFullscreen());
        RefreshRoomsCommand = LobbyCommand(async () =>
        {
            if (!_cncnet.IsConnected) await ConnectCnCNetAsync();
            else await _cncnet.RefreshTunnelsAsync(TunnelCache, ct: _lifetime.Token);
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
        RefreshCustomMapsCommand = LobbyCommand(RefreshGuestMapsAsync);
        ToggleRoomReadyCommand = LobbyCommand(ToggleRoomReadyAsync, CanConfirmRoom);
        ToggleRoomLockCommand = LobbyCommand(_cncnet.ToggleLockAsync);
        AddRoomAiSlotCommand = LobbyCommand(AddRoomAiAsync);
        StartMultiplayerMatchCommand = LobbyCommand(() => IsRoomHost
            ? StartHostedMatchAsync() : ToggleRoomReadyAsync(), CanConfirmRoom);
        QuickMatchCommand = LobbyCommand(QuickMatchAsync);
        OpenLaddersCommand = new RelayCommand(() => StatusMessage = "天梯排位赛季服务即将开放");
        OpenUpdatePageCommand = new RelayCommand(OpenUpdatePage);
        AddWatchNickCommand = new RelayCommand(AddWatchNick);
        RemoveWatchNickCommand = new RelayCommand(p =>
        {
            if (p is string nick && Settings.Watchlist.Remove(nick)) SaveWatchlist();
        });
        OpenCollectionTabCommand = new RelayCommand(p =>
        {
            if (p is string tab) CollectionTab = tab;
            IsUserProfileOpen = false;
            IsCollectionOpen = true;
        });

        ReplaceSlides(NewsFeedService.CreateDefaultSlides());
        ResolutionPresets = CreateResolutions();
        RefreshWatchlist();
        RefreshRecords();
        InitializeUpdates(updates, offline);
        if (!offline) _ = RefreshFeedsAsync();
        AttachDiagnosticsHooks();
        RefreshMaps();
        RefreshSaveGames();
        InitializeGameSettingsPreferences();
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
        ShowRoomRules = false;
        IsUserProfileOpen = false;
        IsCollectionOpen = false;
        IsSettingsOpen = false;
        IsUpdateCenterOpen = false;
        IsLoadSaveOpen = false;
        IsConquerOpen = false;
        IsNewsModalOpen = false;
        IsSideSelectOpen = false;
        IsMapSelectOpen = false;
        IsModeSelectOpen = false;
        IsSatelliteOpen = false;
        IsRaidBriefOpen = false;
        IsFriendsDrawerOpen = false;
        IsRecordsDrawerOpen = false;
        IsCreateRoomOpen = false;
        CancelPassword();
        CancelIrcLogin();
    }

    private void InitializeSkirmishSlots()
    {
        PreviewFaction = GameOptions.GetById(DefaultFactionId);
        int PickColor(int preferred, params int[] avoid) =>
            GameOptions.Colors.Any(c => c.Index == preferred) && !avoid.Contains(preferred)
                ? preferred
                : (GameOptions.Colors.FirstOrDefault(c => !avoid.Contains(c.Index))?.Index ?? 0);
        int hostColor = PickColor(5);
        int botColor = PickColor(1, hostColor);
        int thirdColor = PickColor(2, hostColor, botColor);
        string botFaction = GameOptions.Sides.FirstOrDefault(s => s.Id.Equals("allied", StringComparison.OrdinalIgnoreCase))?.Id
            ?? DefaultFactionId;
        SkirmishSlots.Clear();
        SkirmishSlots.Add(new PlayerSlotViewModel(new PlayerSlot
        {
            State = SlotState.Human,
            Username = Settings.Username,
            Clan = Settings.Clan,
            Title = Settings.Title,
            FactionId = DefaultFactionId,
            ColorIndex = hostColor,
            SpawnLocation = 1,
            Team = PlayerTeam.A,
            IsHost = true
        }, 0, OpenSideSelectForSlot, onMutated: RefreshSeatLimits)
        { IsSkirmish = true, LightCone = IsLightCone, GameOptions = GameOptions, LocalSlots = SkirmishSlots });

        SkirmishSlots.Add(new PlayerSlotViewModel(new PlayerSlot
        {
            State = SlotState.Bot,
            Difficulty = BotDifficulty.Hard,
            FactionId = botFaction,
            ColorIndex = botColor,
            SpawnLocation = 2,
            Team = PlayerTeam.B
        }, 1, OpenSideSelectForSlot, RemoveSkirmishSlot) { IsSkirmish = true, LightCone = IsLightCone, GameOptions = GameOptions, LocalSlots = SkirmishSlots });

        SkirmishSlots.Add(new PlayerSlotViewModel(new PlayerSlot
        {
            State = SlotState.Empty,
            FactionId = "random",
            ColorIndex = thirdColor,
            SpawnLocation = 0,
            Team = PlayerTeam.None
        }, 2, OpenSideSelectForSlot, RemoveSkirmishSlot) { IsSkirmish = true, LightCone = IsLightCone, GameOptions = GameOptions, LocalSlots = SkirmishSlots });
    }

    private void RefreshRaid()
    {
        RaidSlots.Clear();
        RaidChatLines.Clear();
        RaidChatInput = "";
        OnPropertyChanged(nameof(RaidMap));
        OnPropertyChanged(nameof(RaidMapName));
        CommandManager.InvalidateRequerySuggested();
        if (ActiveRaid == null) return;
        var map = RaidMap;
        if (map == null)
        {
            RaidChatLines.Add("未找到指定的正式地图，请检查游戏整合包。仍可查看任务简报。");
            return;
        }
        int capacity = Math.Min(ActiveRaid.MaxPlayers, map.MaxPlayers);
        int minimum = Math.Max(2, map.MinPlayers);
        if (minimum > capacity)
        {
            RaidChatLines.Add($"地图至少需要 {minimum} 名参战者，超出本次演练的 {capacity} 人上限。");
            return;
        }
        RaidSlots.Add(new PlayerSlotViewModel(new PlayerSlot
        {
            State = SlotState.Human,
            Username = Settings.Username,
            Clan = Settings.Clan,
            Title = Settings.Title,
            FactionId = DefaultFactionId,
            ColorIndex = 5,
            SpawnLocation = 1,
            Team = PlayerTeam.A,
            IsHost = true
        }, 0, OpenSideSelectForSlot) { IsSkirmish = true, LightCone = IsLightCone, GameOptions = GameOptions, LocalSlots = RaidSlots, MaxSpawnLocations = map.MaxPlayers });

        for (int i = 1; i < capacity; i++)
        {
            RaidSlots.Add(new PlayerSlotViewModel(new PlayerSlot
            {
                State = i < minimum ? SlotState.Bot : SlotState.Empty,
                FactionId = "random",
                ColorIndex = i == 5 ? 0 : i,
                Team = PlayerTeam.B
            }, i, OpenSideSelectForSlot) { IsSkirmish = true, LightCone = IsLightCone, GameOptions = GameOptions, LocalSlots = RaidSlots, MaxSpawnLocations = map.MaxPlayers });
        }

        RaidChatLines.Add($"本地战术笔记  ·  {map.DisplayName}  ·  {minimum} 至 {capacity} 人");
        RaidChatLines.Add("点击空位添加电脑。点击电脑头像，选择「移除电脑」。切换队伍可以组成同盟，请保留至少一名敌对电脑。");
        RaidChatLines.Add("笔记仅在当前房间可见，离开后清空。");
    }

    private void AddSkirmishSlot()
    {
        if (!CanAddSkirmishSlot) return;
        int idx = SkirmishSlots.Count;
        var slot = new PlayerSlotViewModel(new PlayerSlot
        {
            State = SlotState.Bot,
            Difficulty = BotDifficulty.Hard,
            FactionId = "random",
            ColorIndex = PlayerSlotViewModel.AvailableColor(SkirmishSlots, idx),
            SpawnLocation = 0,
            Team = PlayerTeam.None
        }, idx, OpenSideSelectForSlot, RemoveSkirmishSlot)
        {
            IsSkirmish = true,
            LightCone = IsLightCone,
            GameOptions = GameOptions,
            TeamsAllowed = AllowTeams,
            ForcedCoopTeam = ActiveModeDefinition?.IsCoop == true,
            LocalSlots = SkirmishSlots,
            MaxSpawnLocations = SelectedMap?.MaxPlayers ?? 8
        };
        SkirmishSlots.Add(slot);
        slot.ApplyModeRestrictions(GameOptions, ActiveModeDefinition);
        OnPropertyChanged(nameof(CanAddSkirmishSlot));
    }

    private void RemoveSkirmishSlot(PlayerSlotViewModel slot)
    {
        if (slot.IsHost || !slot.IsBot) return;
        if (SkirmishSlots.Count <= 2)
        {
            slot.State = SlotState.Empty;
            return;
        }
        SkirmishSlots.Remove(slot);
        OnPropertyChanged(nameof(CanAddSkirmishSlot));
    }

    private void OpenSideSelectForSlot(PlayerSlotViewModel slot)
    {
        EditingSlot = slot;
        PreviewFaction = slot.Faction;
        IsSideSelectOpen = true;
    }

    private bool CanObserve() => ActiveModeDefinition?.IsCoop != true &&
        EditingSlot is { IsHuman: true, CanEdit: true } slot &&
        (slot.IsRoomSlot ? RoomSlots.Contains(slot) : SkirmishSlots.Contains(slot));

    private void CommitSide(string factionId)
    {
        if (EditingSlot is not { } slot || !slot.CanSelectFaction(factionId) ||
            !slot.CanEdit || (slot.IsRoomSlot && !RoomSlots.Contains(slot)) ||
            (factionId == "observer" && !CanObserve())) return;
        slot.SetFaction(factionId);
        IsSideSelectOpen = false;
    }

    private void OpenRaidRoom(RaidMissionDefinition raid)
    {
        ActiveRaid = raid;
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

    public void RefreshMaps()
    {
        if (LocalSupport != null) LocalSupport.GameDirectory = Settings.GameDirectory;
        bool lightCone = SettingsService.IsLightCone(Settings.GameDirectory);
        GameOptions = FactionCatalog.Load(Settings.GameDirectory);
        if (IsLightCone != lightCone || SkirmishSlots.Count == 0)
        {
            IsLightCone = lightCone;
            _cncnet.IsLightCone = lightCone;
            MatchOptions = DefaultRules();
            IsSideSelectOpen = false;
            EditingSlot = null;
            InitializeSkirmishSlots();
            OnPropertyChanged(nameof(IsLightCone));
        }
        OnPropertyChanged(nameof(BygoneFactions));
        OnPropertyChanged(nameof(FutureFactions));
        NotifyRandomSelectorBindings();
        _mapRefreshGeneration++;
        var previousFile = SelectedMap?.FilePath;
        var catalog = LoadMapCatalog(Settings.GameDirectory);
        _syncingRoom = true;
        try
        {
            ApplyMapCatalog(catalog);
            _ = UpdateReadinessMapsAsync();
            if (_cncnet.ActiveRoom is { } session) SelectedMap = ResolveRoomMap(session);
            else
            {
                if (!GameModeOptions.Contains(OptGameMode))
                    MatchOptions.GameMode = GameModeOptions.FirstOrDefault() ?? GameMatchOptions.TraditionalMode;
                SelectedMap = AllMaps.Concat(_customMaps)
                    .FirstOrDefault(m => m.FilePath == previousFile && m.SupportsMode(OptGameMode))
                    ?? AllMaps.FirstOrDefault(m => m.SupportsMode(OptGameMode));
            }
            RefreshModeBindings();
        }
        finally { _syncingRoom = false; }
        RefreshQuickMatchMaps();
        MapBrowserSelected = SelectedMap;
        ApplyMapFilter();
        if (IsRaidRoomOpen) RefreshRaid();
        if (CampaignSubPage == CampaignSubPage.FanMissions) RefreshFanMissionAvailability();
        else if (CampaignSubPage != CampaignSubPage.Hub) RefreshInstalledCampaigns();
        SyncGameSettingsDirectoryIfChanged();
        OnDiagnosticMapsRefreshed();
    }

    private int _mapRefreshGeneration;
    private sealed record MapCatalog(IReadOnlyList<GameMapInfo> Official, IReadOnlyList<GameMapInfo> Custom, bool PreviewOnly);

    private MapCatalog LoadMapCatalog(string directory)
    {
        IReadOnlyList<GameMapInfo> loaded;
        try
        {
            loaded = _mapService.LoadSkirmishMaps(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            loaded = Array.Empty<GameMapInfo>();
        }
        if (loaded.Count != 0) return new(loaded, _mapService.LoadCustomMaps(directory), false);
        var previews = _mapService.LoadMaps(new[] { Path.Combine(AppContext.BaseDirectory, "Assets", "DefaultMaps") });
        return new(previews, Array.Empty<GameMapInfo>(), true);
    }

    private void ApplyMapCatalog(MapCatalog catalog)
    {
        _previewMapsOnly = catalog.PreviewOnly;
        _customMaps = catalog.Custom;
        AllMaps.Clear();
        foreach (var m in catalog.Official) AllMaps.Add(m);
        GameModeOptions = GameModeCatalog.Candidates(AllMaps);
        GameModeChoices = GameModeOptions.Select(mode =>
        {
            var label = AllMaps.Select(m => m.GetMode(mode)?.UIName).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            return new ChoiceOption<string?>(mode, label ?? mode);
        }).ToArray();
        OnPropertyChanged(nameof(GameModeChoices));
    }

    public void RefreshSaveGames()
    {
        var path = SelectedSaveGame?.FullPath;
        SaveGames.Clear();
        foreach (var s in _saveService.LoadSaves(Settings.GameDirectory))
            SaveGames.Add(s);
        SelectedSaveGame = path == null ? SaveGames.FirstOrDefault() : SaveGames.FirstOrDefault(s => s.FullPath == path);
        CommandManager.InvalidateRequerySuggested();
    }

    private void UpdateStatus()
    {
        RefreshWatchlist();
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
            if (!_roomsDirty || SuppressAutoConnect) return;
            _roomsDirty = false;
            AllRooms.Clear();
            foreach (var room in _cncnet.Rooms) AllRooms.Add(room);
            ApplyRoomFilter();
            RefreshWatchlist();
        };
        _cncnet.NicknameChanged += nickname => OnUi(() => { ActiveIrcNick = nickname; UpdateStatus(); });
        _cncnet.ConnectionStateChanged += (connected, reason) => OnUi(() =>
        {
            IsCnCNetConnected = connected;
            ActiveIrcNick = connected ? _cncnet.CurrentNick : "";
            _disconnectReason = connected ? "" : IrcAccount == null ? reason : "请点击「刷新/重连」重新登录";
            if (connected)
            {
                // IRC registration completes independently of the HTTP directory and UDP probes.
                IsCnCNetConnecting = false;
                CancelIrcLogin();
            }
            else
            {
                foreach (var history in _channels.Values) history.Users.Clear();
                AllRooms.Clear();
                ApplyRoomFilter();
            }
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
        _cncnet.RoomStateChanged += OnRoomStateChanged;
        _cncnet.JoinError += error => OnUi(() => LobbyError = error);
        _cncnet.MatchLaunchReady += OnMatchLaunchReady;
    }

    public void Shutdown()
    {
        _updateSession?.Dispose();
        _toastTimer.Stop();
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

    private ICommand LobbyCommand(Func<Task> operation, Func<bool>? canExecute = null)
    {
        bool busy = false;
        return new RelayCommand(async () =>
        {
            if (busy || canExecute?.Invoke() == false) return;
            busy = true;
            try { await RunLobbyAsync(operation); }
            finally { busy = false; CommandManager.InvalidateRequerySuggested(); }
        }, () => !busy && canExecute?.Invoke() != false);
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
        a.ChannelName == b.ChannelName && a.GameVersion == b.GameVersion && a.IsOfficialYrChannel == b.IsOfficialYrChannel &&
        a.IsLoadedGame == b.IsLoadedGame && a.IsLadder == b.IsLadder &&
        a.MapName == b.MapName && a.MapSha1 == b.MapSha1 && a.GameMode == b.GameMode && a.TunnelAddress == b.TunnelAddress &&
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
            if (room.IsOfficialYrChannel) continue;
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
        if (SelectedTunnel == null) throw new InvalidOperationException("请等待中继列表加载并选择中继后再创建房间。");
        using var map = RoomMapFile.OpenSelected(RoomMaps, SelectedMap, OptGameMode);
        var options = EffectiveOptions(map.Map, network: true);
        if (_cncnet.ActiveLobbyChannel != CurrentChannel)
            _cncnet.SetActiveLobbyChannel(CurrentChannel);
        await _cncnet.CreateRoomAsync(string.IsNullOrWhiteSpace(NewRoomName) ? $"{ActiveIrcNick} 的房间" : NewRoomName.Trim(),
            NewRoomMaxPlayers, NewRoomPassword, SelectedTunnel, map.PublicName, map.Sha1, options, _lifetime.Token);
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
        if (room.GameVersion != CnCNetProtocol.RoomVersion(IsLightCone, true))
            throw new InvalidOperationException("该房间的客户端或本体版本不同，请使用相同版本后再加入。");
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
        _guestReady = _guestReady?.AfterRoomChange(session);
        if (MultiplayerRoomChannel != session?.Room.ChannelName)
        {
            ShowRoomRules = false;
            if (IsInMultiplayerRoom)
            {
                IsMapSelectOpen = false;
                IsSatelliteOpen = false;
                if (EditingSlot?.IsRoomSlot == true)
                {
                    EditingSlot = null;
                    IsSideSelectOpen = false;
                }
            }
            RoomChatLines.Clear();
            RoomChatInput = "";
        }
        if (session == null && IsInMultiplayerRoom && !IsRoomHost)
        {
            MatchOptions = _previousRules ?? new();
            SelectedMap = AllMaps.Concat(_customMaps).FirstOrDefault(m =>
                m.FilePath == _previousMap?.FilePath && m.SupportsMode(OptGameMode))
                ?? AllMaps.FirstOrDefault(m => m.SupportsMode(OptGameMode));
            _previousRules = null;
        }
        if (session is { IsHost: false } && !IsInMultiplayerRoom)
        {
            _previousMap = SelectedMap;
            _previousRules = MatchOptions;
        }
        ActiveRoomSession = session;
        if (session?.IsHost == true && IsLightCone && MatchOptions.Fps > 60) MatchOptions.Fps = 60;
        if (session == null && MatchOptions.Fps == 45) MatchOptions.Fps = 60;
        RoomSlots.Clear();
        if (session != null)
        {
            CancelPassword();
            IsCreateRoomOpen = false;
            _syncingRoom = true;
            try
            {
                SelectedTunnel = AvailableTunnels.FirstOrDefault(t => t.EndpointKey == session.Room.TunnelAddress);
                if (previewSlots == null) SelectedMap = ResolveRoomMap(session);
                if (!session.IsHost)
                    MatchOptions = session.MatchOptions is { } published ? published with { } :
                        new GameMatchOptions { GameMode = session.Room.GameMode };
                var slots = previewSlots ?? session.Slots;
                for (int i = 0; i < 8; i++)
                {
                    var seat = i < slots.Count ? slots[i] : new PlayerSlot();
                    var vmSlot = new PlayerSlotViewModel(
                        seat,
                        i,
                        openSideSelect: slot => { if (slot.CanEdit && RoomSlots.Contains(slot)) OpenSideSelectForSlot(slot); },
                        removeRequested: session.IsHost ? RemoveRoomOccupant : null,
                        onMutated: () => OnRoomSeatChanged(seat))
                    {
                        IsRoomSlot = true,
                        CanEdit = CanEditRoomSeats && (session.IsHost || seat.IsLocalPlayer),
                        LightCone = IsLightCone,
                        GameOptions = GameOptions,
                        LocalSlots = RoomSlots,
                        MaxSpawnLocations = SelectedMap?.MaxPlayers ?? 8
                    };
                    if (!session.IsHost && vmSlot.Model.IsLocalPlayer) vmSlot.Model.IsReady = IsRoomReady;
                    RoomSlots.Add(vmSlot);
                }
            }
            finally { _syncingRoom = false; }
        }
        RefreshModeBindings();
        RefreshRules();
        // A readiness update rebuilds every seat. Don't apply a pending faction to a replacement player.
        if (IsSideSelectOpen && EditingSlot is { IsRoomSlot: true } editing)
        {
            EditingSlot = CanEditRoomSeats ? RoomSlots.FirstOrDefault(s => s.CanEdit && (editing.IsHuman
                ? s.IsHuman && s.Model.Username.Equals(editing.Model.Username, StringComparison.OrdinalIgnoreCase)
                : s.IsBot && s.SlotIndex == editing.SlotIndex)) : null;
            if (EditingSlot == null) IsSideSelectOpen = false;
        }
        CommandManager.InvalidateRequerySuggested();
        foreach (var name in new[] { nameof(ActiveRoomSession), nameof(IsInMultiplayerRoom), nameof(IsRoomHost),
            nameof(IsRoomReady), nameof(RoomBlockerPrompt), nameof(IsRoomLocked), nameof(MultiplayerRoomTitle), nameof(MultiplayerRoomChannel),
            nameof(MultiplayerRoomTunnelSummary), nameof(RoomActionText), nameof(RoomLockText),
            nameof(OccupiedRoomSeats), nameof(RoomCapacity), nameof(CanAddRoomAi), nameof(CanAssignSpawn), nameof(LocalSpawnSlot) })
            OnPropertyChanged(name);
    }

    private List<PlayerSlot> OccupiedSlots()
    {
        var seats = RoomSlots.Where(s => s.IsOccupied).Select(s => s.Model).ToList();
        if (!AllowTeams)
            foreach (var seat in seats) seat.Team = PlayerTeam.None;
        return seats;
    }

    private void RemoveRoomOccupant(PlayerSlotViewModel slot)
    {
        if (!IsRoomHost || !RoomSlots.Contains(slot)) return;
        if (slot.CanKick)
        {
            _ = RunLobbyAsync(() => _cncnet.KickPlayerAsync(slot.Model.Username));
            return;
        }
        if (!slot.IsBot) return;
        slot.State = SlotState.Empty;
        OnPropertyChanged(nameof(OccupiedRoomSeats));
        OnPropertyChanged(nameof(CanAddRoomAi));
        BroadcastOptions();
    }

    private void OnRoomSeatChanged(PlayerSlot seat)
    {
        if (_syncingRoom || !RoomSlots.Any(s => s.Model == seat && s.CanEdit)) return;
        if (!AllowTeams) seat.Team = PlayerTeam.None;
        RefreshSeatLimits();
        if (IsRoomHost) BroadcastOptions();
        else if (!SuppressAutoConnect && seat.IsLocalPlayer && CanEditRoomSeats)
            _ = RunLobbyAsync(async () =>
            {
                try { await _cncnet.RequestPlayerOptionsAsync(seat); }
                catch { SyncRoom(_cncnet.ActiveRoom); throw; }
            });
    }

    private void BroadcastOptions(bool mapChanged = false)
    {
        if (IsRoomHost && !_syncingRoom && !SuppressAutoConnect)
            _ = RunLobbyAsync(() => BroadcastRoomOptionsAsync(OccupiedSlots(), mapChanged));
    }

    private Task AddRoomAiAsync()
    {
        var slots = OccupiedSlots();
        if (!CanAddRoomAi)
            throw new InvalidOperationException("没有可用的玩家位置");
        var bannedBotSides = ActiveModeDefinition?.DisallowedComputerPlayerSides
            .Where(i => i >= 0 && i < GameOptions.Sides.Count).ToHashSet() ?? new HashSet<int>();
        var allowedBotSides = GameOptions.Sides.Where(s => !bannedBotSides.Contains(s.CatalogIndex)).ToArray();
        string botFaction = allowedBotSides.Length == 1 ? allowedBotSides[0].Id : "random";
        slots.Add(new PlayerSlot
        {
            State = SlotState.Bot,
            FactionId = botFaction,
            ColorIndex = PlayerSlotViewModel.AvailableColor(RoomSlots, slots.Count),
            IsReady = true
        });
        return BroadcastRoomOptionsAsync(slots, mapChanged: false);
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
            var id = $"#cy-game{4200 + i}";
            AllRooms.Add(new MultiplayerRoomInfo
            {
                IsOfficialYrChannel = false, RoomId = id, ChannelName = id,
                HostName = players[i], RoomName = $"{players[i]} · 自由对战",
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

    public void ShowPreviewRoomForScreenshot(bool isHost = true, RoomReadyBlocker blocker = RoomReadyBlocker.None)
    {
        if (!SuppressAutoConnect || SelectedRoom == null) return;
        SyncRoom(new CnCNetRoomSession { Room = SelectedRoom, IsHost = isHost }, new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = ActiveIrcNick, IsHost = true, IsLocalPlayer = isHost, PingMs = 28 },
            new PlayerSlot { State = SlotState.Human, Username = "Nova", ColorIndex = 2, IsLocalPlayer = !isHost,
                ReadyBlocker = blocker, IsReady = blocker == RoomReadyBlocker.None, PingMs = 42 },
            new PlayerSlot { State = SlotState.Bot, IsReady = true, ColorIndex = 4 }
        });
        if (blocker == RoomReadyBlocker.None) RoomChatLines.Add("<Nova> 已准备，等待开始。");
        RoomChatLines.Add("<CY_Orion> 再等一位指挥官。");
    }

    private static string LocalFaction(IEnumerable<PlayerSlotViewModel> slots) =>
        slots.FirstOrDefault(s => s.Model.IsLocalPlayer)?.FactionNameZh ?? slots.FirstOrDefault()?.FactionNameZh ?? "—";

    private void LaunchGame(IniDocument ini, string map, string mode, string faction) =>
        LaunchGame(() => _launcherService.Launch(ini, Settings), map, mode, faction);

    private void LaunchGame(Func<LaunchResult> launch, string map, string mode, string faction) =>
        LaunchGame(launch, map, mode, faction, out _);

    private bool LaunchGame(Func<LaunchResult> launch, string map, string mode, string faction, out string failureMessage)
    {
        failureMessage = "";
        if (!CanPlayCurrentVersion())
        {
            failureMessage = StatusMessage;
            return false;
        }
        bool save = mode == "载入存档";
        var session = LocalSupport?.BeginMatch(new MatchDiagnostics(IsLightCone, save ? MatchKind.Save : MatchKind.Campaign,
            save ? "-" : map, "-", mode, new[] { Username }));
        LaunchResult result;
        try { result = launch(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                                   or System.ComponentModel.Win32Exception or ArgumentException)
        {
            session?.LaunchFailed(ex);
            if (CurrentScreen == AppScreen.Campaign && ex is InvalidOperationException &&
                CampaignSubPage is CampaignSubPage.MainStory or CampaignSubPage.Expansion or CampaignSubPage.Archives)
            {
                RefreshInstalledCampaigns();
                StatusMessage = "启动失败，战役目录或关卡已变更。列表已刷新，请重新选择。";
            }
            else StatusMessage = "启动失败，请检查游戏文件是否完整、可写且未被占用。";
            failureMessage = string.IsNullOrWhiteSpace(ex.Message) ? StatusMessage : ex.Message;
            return false;
        }
        if (result.Launched) session?.Started();
        else session?.LaunchFailed();
        StatusMessage = result.IsDryRun ? "当前客户端尚未内置游戏本体资源，请安装完整整合包后启动。" : result.Message;
        if (!result.Launched)
        {
            failureMessage = StatusMessage;
            return false;
        }
        try
        {
            _history.Add(new MatchRecordEntry
            {
                MapName = map, Mode = mode, FactionName = faction,
                Result = "已启动", TimestampIso = DateTimeOffset.Now.ToString("O")
            });
            RefreshRecords();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            session?.HistorySaveFailed(ex);
            StatusMessage = "游戏已启动，作战记录保存失败";
        }
        if (Settings.CloseAfterLaunch) Application.Current.Shutdown();
        return true;
    }

    public void SaveSettings() => _settingsService.Save(Settings);
}
