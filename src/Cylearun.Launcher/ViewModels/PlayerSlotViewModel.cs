using System.Windows.Input;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Cylearun.Launcher.Infrastructure;

namespace Cylearun.Launcher.ViewModels;

[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed class PlayerSlotViewModel : ObservableObject
{
    private readonly Action<PlayerSlotViewModel> _openSideSelect;
    private readonly Action<PlayerSlotViewModel>? _removeRequested;
    private readonly Action? _onMutated;
    private int _maxSpawnLocations = 8;

    public PlayerSlot Model { get; }
    public int SlotIndex { get; }
    public IReadOnlyList<PlayerSlotViewModel>? LocalSlots { get; init; }

    public int MaxSpawnLocations
    {
        get => _maxSpawnLocations;
        set
        {
            _maxSpawnLocations = Math.Max(1, Math.Min(8, value));
            if (Model.SpawnLocation > _maxSpawnLocations)
            {
                Model.SpawnLocation = 0;
                OnPropertyChanged(nameof(SpawnText));
            }
        }
    }

    public SlotState State
    {
        get => Model.State;
        set
        {
            if (Model.State == value) return;
            bool wasEmpty = IsEmpty;
            if (wasEmpty && value == SlotState.Bot && LocalSlots != null)
            {
                Model.ColorIndex = AvailableColor(LocalSlots, Model.ColorIndex);
                if (IsSpawnOccupied(Model.SpawnLocation)) Model.SpawnLocation = 0;
            }
            Model.State = value;
            if (wasEmpty && IsOccupied)
                ApplyModeRestrictions(ActiveOptions, _activeMode, allowAutoReassign: CanEdit);
            OnPropertyChanged(nameof(CanPickSpawn));
            NotifyAll();
        }
    }

    public bool IsHuman => Model.State == SlotState.Human;
    public bool IsBot => Model.State == SlotState.Bot;
    public bool IsEmpty => Model.State == SlotState.Empty;
    public bool IsOccupied => Model.State != SlotState.Empty;
    public bool IsHost => Model.IsHost;
    public bool IsRoomSlot { get; init; }
    public bool CanEdit { get; init; } = true;
    public bool IsObserver => IsHuman && Model.FactionId == "observer";
    public bool CanPickSpawn => CanEdit && IsOccupied && !IsObserver;
    private bool _teamsAllowed = true;
    public bool TeamsAllowed
    {
        get => _teamsAllowed;
        set
        {
            if (!SetProperty(ref _teamsAllowed, value)) return;
            OnPropertyChanged(nameof(Team));
            OnPropertyChanged(nameof(HasTeam));
            OnPropertyChanged(nameof(TeamLabel));
            OnPropertyChanged(nameof(TeamAsset));
        }
    }
    public bool LightCone { get; init; }
    private GameOptionsCatalog? _gameOptions;
    public GameOptionsCatalog? GameOptions
    {
        get => _gameOptions;
        set
        {
            if (ReferenceEquals(_gameOptions, value)) return;
            _gameOptions = value;
            OnPropertyChanged(nameof(ColorOptions));
            NotifyAll();
        }
    }
    private GameOptionsCatalog ActiveOptions => _gameOptions ?? FactionCatalog.Load(null, LightCone);
    private GameModeDefinition? _activeMode;
    private HashSet<int> _disallowedSides = new();
    private HashSet<int> _disallowedColorPositions = new();
    private bool _botsAllowed = true;
    public bool BotsAllowed
    {
        get => _botsAllowed;
        set => SetProperty(ref _botsAllowed, value);
    }
    private bool _forcedCoopTeam;
    public bool ForcedCoopTeam
    {
        get => _forcedCoopTeam;
        set
        {
            if (!SetProperty(ref _forcedCoopTeam, value)) return;
            OnPropertyChanged(nameof(Team));
            OnPropertyChanged(nameof(HasTeam));
            OnPropertyChanged(nameof(TeamLabel));
            OnPropertyChanged(nameof(TeamAsset));
        }
    }
    public bool CanRemoveBot => IsBot && !IsHost && (IsSkirmish || _removeRequested != null);
    public bool CanKick => IsHuman && IsRoomSlot && !IsHost && !Model.IsLocalPlayer && _removeRequested != null;
    public bool HasAvatarMenu => CanRemoveBot || CanKick;
    public string AvatarAction => CanKick ? "移出房间" : "移除电脑";
    public string AvatarHint => CanKick ? "点击或右键点击头像，可移出房间" : "点击或右键点击头像，可移除电脑";

    public string DisplayName => Model.DisplayName;
    public string Clan => Model.Clan;
    public string Title => Model.Title;
    public string AvatarAsset => IsHuman ? "User/avatar.png" : (IsBot ? "User/avatar_ai.png" : string.Empty);
    public string CardAsset => IsHuman ? "User/info_card.png" : (IsBot ? "User/info_card_ai.png" : string.Empty);

    public FactionDefinition Faction => ActiveOptions.GetById(Model.FactionId);
    public string FactionNameZh => Faction.NameZh;
    public string FactionNameEn => Faction.NameEn;
    public string FactionCardAsset => Faction.CardAsset;

    public string ColorHex => ActiveOptions.Colors.FirstOrDefault(c => c.Index == ColorIndex)?.Hex
        ?? ActiveOptions.Colors.FirstOrDefault()?.Hex
        ?? YrColorPalette.Get(ColorIndex).Hex;
    public string ColorHint => IsRoomSlot && !Model.IsHost && Model.IsLocalPlayer
        ? "选择未占用的颜色" : LocalSlots == null ? "选择颜色" : "选择颜色，选中已用颜色时双方会交换颜色";
    public IReadOnlyList<YrColorPalette.ColorOption> ColorOptions
    {
        get
        {
            var all = ActiveOptions.Colors;
            if (_disallowedColorPositions.Count == 0) return all;
            var filtered = all.Where((_, pos) => !_disallowedColorPositions.Contains(pos)).ToArray();
            return filtered.Length > 0 ? filtered : all;
        }
    }

    public static int AvailableColor(IReadOnlyList<PlayerSlotViewModel> slots, int preferred)
    {
        var palette = slots.FirstOrDefault()?.ColorOptions ?? YrColorPalette.Colors;
        var used = slots.Where(s => s.IsOccupied).Select(s => s.ColorIndex).ToHashSet();
        return used.Contains(preferred) || !palette.Any(c => c.Index == preferred)
            ? (palette.FirstOrDefault(color => !used.Contains(color.Index))?.Index ?? palette.FirstOrDefault()?.Index ?? preferred)
            : preferred;
    }

    public int ColorIndex
    {
        get => Model.ColorIndex;
        set
        {
            if (!CanEdit || !IsOccupied || value == Model.ColorIndex || !ColorOptions.Any(c => c.Index == value)) return;
            var other = LocalSlots?.FirstOrDefault(slot => slot.IsOccupied && slot.ColorIndex == value);
            if (other is { CanEdit: false })
            {
                OnPropertyChanged(nameof(ColorIndex));
                return;
            }
            int previous = Model.ColorIndex;
            ApplyColor(value);
            other?.ApplyColor(previous);
            _onMutated?.Invoke();
        }
    }

    private void ApplyColor(int index)
    {
        Model.ColorIndex = index;
        OnPropertyChanged(nameof(ColorIndex));
        OnPropertyChanged(nameof(ColorHex));
    }

    private PlayerTeam EffectiveTeam => ForcedCoopTeam && IsOccupied && !IsObserver
        ? PlayerTeam.A
        : (TeamsAllowed ? Model.Team : PlayerTeam.None);
    public string SpawnText => IsObserver ? "–" : Model.SpawnLocation <= 0 ? "R" : Model.SpawnLocation.ToString();
    public string TeamAsset => EffectiveTeam switch
    {
        PlayerTeam.A => "Game/teamA.png",
        PlayerTeam.B => "Game/teamB.png",
        PlayerTeam.C => "Game/teamC.png",
        PlayerTeam.D => "Game/teamD.png",
        _ => string.Empty
    };
    public bool HasTeam => EffectiveTeam != PlayerTeam.None;
    public string TeamLabel => EffectiveTeam switch
    {
        PlayerTeam.A => "A",
        PlayerTeam.B => "B",
        PlayerTeam.C => "C",
        PlayerTeam.D => "D",
        _ => "-"
    };
    public static IReadOnlyList<ChoiceOption<PlayerTeam>> TeamOptions { get; } = new ChoiceOption<PlayerTeam>[]
    {
        new(PlayerTeam.None, "无队伍"),
        new(PlayerTeam.A, "A 队"),
        new(PlayerTeam.B, "B 队"),
        new(PlayerTeam.C, "C 队"),
        new(PlayerTeam.D, "D 队")
    };

    public PlayerTeam Team
    {
        get => EffectiveTeam;
        set
        {
            if (!CanEdit || ForcedCoopTeam || !TeamsAllowed || !IsOccupied || Model.Team == value) return;
            Model.Team = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TeamAsset));
            OnPropertyChanged(nameof(HasTeam));
            OnPropertyChanged(nameof(TeamLabel));
            _onMutated?.Invoke();
        }
    }

    public string BotStyle
    {
        get => Model.BotStyle;
        set
        {
            if (Model.BotStyle == value) return;
            Model.BotStyle = value;
            OnPropertyChanged();
            _onMutated?.Invoke();
        }
    }

    public BotDifficulty Difficulty
    {
        get => Model.Difficulty;
        set
        {
            if (Model.Difficulty == value) return;
            Model.Difficulty = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(DifficultyLabel));
            _onMutated?.Invoke();
        }
    }

    public string DifficultyLabel => Model.Difficulty switch
    {
        BotDifficulty.Easy => "简单",
        BotDifficulty.Medium => "中等",
        _ => "冷酷"
    };

    public string PingText => $"{Model.PingMs}ms";
    public bool IsReadyBlocked => IsRoomSlot && IsHuman && !IsHost && Model.ReadyBlocker != RoomReadyBlocker.None;
    public string ReadyBlockerBadge => RoomReadinessProbe.Describe(Model.ReadyBlocker).Badge;
    public string ReadyBlockerHint => RoomReadinessProbe.Guidance(Model.ReadyBlocker);

    public IReadOnlyList<string> BotStyles => BotCombatStyles.All;
    public bool IsSkirmish { get; init; }
    public bool SupportsBotStyles => !IsSkirmish;
    public static IReadOnlyList<ChoiceOption<BotDifficulty>> DifficultyOptions { get; } = new ChoiceOption<BotDifficulty>[]
    {
        new(BotDifficulty.Easy, "难度 · 简单"),
        new(BotDifficulty.Medium, "难度 · 中等"),
        new(BotDifficulty.Hard, "难度 · 冷酷")
    };

    public ICommand CycleStateCommand { get; }
    public ICommand OpenSideSelectCommand { get; }
    public ICommand CycleFactionCommand { get; }
    public ICommand CycleSpawnCommand { get; }
    public ICommand CycleDifficultyCommand { get; }
    public ICommand RemoveCommand { get; }

    public PlayerSlotViewModel(
        PlayerSlot model,
        int slotIndex,
        Action<PlayerSlotViewModel> openSideSelect,
        Action<PlayerSlotViewModel>? removeRequested = null,
        Action? onMutated = null)
    {
        Model = model;
        SlotIndex = slotIndex;
        _openSideSelect = openSideSelect;
        _removeRequested = removeRequested;
        _onMutated = onMutated;

        CycleStateCommand = new RelayCommand(CycleState);
        OpenSideSelectCommand = new RelayCommand(() =>
        {
            if (Model.State == SlotState.Empty)
            {
                if (!BotsAllowed) return;
                Difficulty = BotDifficulty.Hard;
                State = SlotState.Bot;
            }
            _openSideSelect(this);
        });
        CycleFactionCommand = new RelayCommand(CycleFaction);
        CycleSpawnCommand = new RelayCommand(CycleSpawn);
        CycleDifficultyCommand = new RelayCommand(CycleDifficulty);
        RemoveCommand = new RelayCommand(() =>
        {
            if (!HasAvatarMenu) return;
            if (_removeRequested != null) _removeRequested(this);
            else CycleState();
        }, () => HasAvatarMenu);
    }

    private int AllowedSideCount => ActiveOptions.Sides.Count(s => !_disallowedSides.Contains(s.CatalogIndex));

    internal void ApplyModeRestrictions(GameOptionsCatalog options, GameModeDefinition? mode, bool allowAutoReassign = true)
    {
        _gameOptions = options;
        _activeMode = mode;
        var rawDisallowed = IsHuman ? mode?.DisallowedHumanPlayerSides : mode?.DisallowedComputerPlayerSides;
        _disallowedSides = rawDisallowed != null
            ? rawDisallowed.Where(i => i >= 0 && i < options.Sides.Count).ToHashSet()
            : new HashSet<int>();
        _disallowedColorPositions = mode?.DisallowedPlayerColors != null
            ? mode.DisallowedPlayerColors.Where(i => i >= 0 && i < options.Colors.Count).ToHashSet()
            : new HashSet<int>();
        BotsAllowed = mode?.HumanPlayersOnly != true;
        ForcedCoopTeam = mode?.IsCoop == true;

        if (IsOccupied && allowAutoReassign && CanEdit)
        {
            if (!CanSelectFaction(Model.FactionId))
            {
                Model.FactionId = AllowedSideCount == 1
                    ? options.Sides.First(s => !_disallowedSides.Contains(s.CatalogIndex)).Id
                    : "random";
            }
            var allowedColors = ColorOptions;
            if (Model.ColorIndex >= 0 && !allowedColors.Any(c => c.Index == Model.ColorIndex))
            {
                var used = LocalSlots?.Where(s => s != this && s.IsOccupied).Select(s => s.ColorIndex).ToHashSet()
                    ?? new HashSet<int>();
                Model.ColorIndex = allowedColors.FirstOrDefault(c => !used.Contains(c.Index))?.Index
                    ?? allowedColors.FirstOrDefault()?.Index ?? Model.ColorIndex;
            }
        }
        OnPropertyChanged(nameof(ColorOptions));
        NotifyAll();
    }

    internal bool CanSelectFaction(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (id.Equals("observer", StringComparison.OrdinalIgnoreCase))
            return !ForcedCoopTeam && (IsRoomSlot || IsSkirmish) && IsHuman;
        int allowedCount = AllowedSideCount;
        if (allowedCount == 0) return false;
        if (id.Equals("random", StringComparison.OrdinalIgnoreCase))
            return allowedCount > 1;

        var exactSide = ActiveOptions.Sides.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (exactSide != null) return !_disallowedSides.Contains(exactSide.CatalogIndex);

        var exactSelector = ActiveOptions.RandomSelectors.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (exactSelector != null)
            return exactSelector.RandomSideIndices.Count(i => _disallowedSides.Contains(i)) < exactSelector.RandomSideIndices.Count - 1;

        var namedSide = ActiveOptions.Sides.FirstOrDefault(s => s.NameZh.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (namedSide != null) return !_disallowedSides.Contains(namedSide.CatalogIndex);

        var namedSelector = ActiveOptions.RandomSelectors.FirstOrDefault(s => s.NameZh.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (namedSelector != null)
            return namedSelector.RandomSideIndices.Count(i => _disallowedSides.Contains(i)) < namedSelector.RandomSideIndices.Count - 1;

        return false;
    }

    public void SetFaction(string factionId)
    {
        if (!CanEdit || !CanSelectFaction(factionId)) return;
        Model.FactionId = factionId;
        if (IsObserver) Model.SpawnLocation = 0;
        OnPropertyChanged(nameof(IsObserver));
        OnPropertyChanged(nameof(CanPickSpawn));
        OnPropertyChanged(nameof(SpawnText));
        OnPropertyChanged(nameof(Faction));
        OnPropertyChanged(nameof(FactionNameZh));
        OnPropertyChanged(nameof(FactionNameEn));
        OnPropertyChanged(nameof(FactionCardAsset));
        OnPropertyChanged(nameof(Team));
        OnPropertyChanged(nameof(HasTeam));
        OnPropertyChanged(nameof(TeamLabel));
        OnPropertyChanged(nameof(TeamAsset));
        _onMutated?.Invoke();
    }

    private void CycleFaction()
    {
        var ids = new List<string>();
        if (CanSelectFaction("random")) ids.Add("random");
        ids.AddRange(ActiveOptions.RandomSelectors.Select(s => s.Id).Where(CanSelectFaction));
        ids.AddRange(ActiveOptions.Sides.Select(s => s.Id).Where(CanSelectFaction));
        if (IsRoomSlot && CanSelectFaction("observer")) ids.Add("observer");
        if (ids.Count == 0) return;
        int current = ids.FindIndex(id => id.Equals(Model.FactionId, StringComparison.OrdinalIgnoreCase) ||
            ActiveOptions.GetById(id).NameZh.Equals(Model.FactionId, StringComparison.OrdinalIgnoreCase));
        int next = (current + 1) % ids.Count;
        SetFaction(ids[next]);
    }

    public void SetSpawnLocation(int spawn)
    {
        if (IsObserver || !CanEdit) return;
        Model.SpawnLocation = Math.Clamp(spawn, 0, MaxSpawnLocations);
        OnPropertyChanged(nameof(SpawnText));
        _onMutated?.Invoke();
    }

    public void SyncHumanProfile(string username, string clan, string title)
    {
        if (!IsHuman || !IsHost) return;
        Model.Username = username;
        Model.Clan = clan;
        Model.Title = title;
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Clan));
        OnPropertyChanged(nameof(Title));
    }

    private void CycleState()
    {
        if (Model.IsHost) return;
        if (Model.State == SlotState.Empty && IsSkirmish && !BotsAllowed) return;
        var next = Model.State switch
        {
            SlotState.Empty => BotsAllowed ? SlotState.Bot : (!IsSkirmish ? SlotState.Human : SlotState.Empty),
            SlotState.Bot when !IsSkirmish => SlotState.Human,
            _ => SlotState.Empty
        };
        if (next == Model.State) return;
        if (next == SlotState.Human && (string.IsNullOrWhiteSpace(Model.Username) || Model.Username == "空位"))
            Model.Username = $"玩家{SlotIndex + 1}";
        State = next;
        _onMutated?.Invoke();
    }

    private void CycleSpawn()
    {
        if (!CanPickSpawn) return;
        var next = Model.SpawnLocation;
        do next = (next + 1) % (MaxSpawnLocations + 1);
        while (IsSpawnOccupied(next));
        SetSpawnLocation(next);
    }

    private bool IsSpawnOccupied(int spawn) => spawn > 0 &&
        LocalSlots?.Any(slot => slot != this && slot.IsOccupied && slot.Model.SpawnLocation == spawn) == true;

    private void CycleDifficulty()
    {
        if (!IsBot) return;
        Difficulty = Model.Difficulty switch
        {
            BotDifficulty.Hard => BotDifficulty.Medium,
            BotDifficulty.Medium => BotDifficulty.Easy,
            _ => BotDifficulty.Hard
        };
    }

    public void NotifyAll()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsHuman));
        OnPropertyChanged(nameof(IsReadyBlocked));
        OnPropertyChanged(nameof(ReadyBlockerBadge));
        OnPropertyChanged(nameof(ReadyBlockerHint));
        OnPropertyChanged(nameof(IsBot));
        OnPropertyChanged(nameof(CanRemoveBot));
        OnPropertyChanged(nameof(HasAvatarMenu));
        OnPropertyChanged(nameof(AvatarAction));
        OnPropertyChanged(nameof(AvatarHint));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsOccupied));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Clan));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(AvatarAsset));
        OnPropertyChanged(nameof(CardAsset));
        OnPropertyChanged(nameof(Faction));
        OnPropertyChanged(nameof(FactionNameZh));
        OnPropertyChanged(nameof(FactionNameEn));
        OnPropertyChanged(nameof(FactionCardAsset));
        OnPropertyChanged(nameof(ColorIndex));
        OnPropertyChanged(nameof(ColorHex));
        OnPropertyChanged(nameof(SpawnText));
        OnPropertyChanged(nameof(Team));
        OnPropertyChanged(nameof(TeamAsset));
        OnPropertyChanged(nameof(HasTeam));
        OnPropertyChanged(nameof(TeamLabel));
    }
}
