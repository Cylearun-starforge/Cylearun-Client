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
            if (IsEmpty && value == SlotState.Bot && LocalSlots != null)
            {
                Model.ColorIndex = AvailableColor(LocalSlots, Model.ColorIndex);
                if (IsSpawnOccupied(Model.SpawnLocation)) Model.SpawnLocation = 0;
            }
            Model.State = value;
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
        }
    }
    public bool LightCone { get; init; }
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

    public FactionDefinition Faction => LightCone
        ? LightConeOptions.GetById(Model.FactionId) : FactionCatalog.GetById(Model.FactionId);
    public string FactionNameZh => Faction.NameZh;
    public string FactionNameEn => Faction.NameEn;
    public string FactionCardAsset => Faction.CardAsset;

    public string ColorHex => ColorOptions[ColorIndex >= 0 && ColorIndex < ColorOptions.Count ? ColorIndex : 0].Hex;
    public string ColorHint => IsRoomSlot && !Model.IsHost && Model.IsLocalPlayer
        ? "选择未占用的颜色" : LocalSlots == null ? "选择颜色" : "选择颜色，选中已用颜色时双方会交换颜色";
    public IReadOnlyList<YrColorPalette.ColorOption> ColorOptions => LightCone ? LightConeOptions.Colors : YrColorPalette.Colors;

    public static int AvailableColor(IReadOnlyList<PlayerSlotViewModel> slots, int preferred)
    {
        var used = slots.Where(s => s.IsOccupied).Select(s => s.ColorIndex).ToHashSet();
        return used.Contains(preferred)
            ? YrColorPalette.Colors.First(color => !used.Contains(color.Index)).Index
            : preferred;
    }

    public int ColorIndex
    {
        get => Model.ColorIndex;
        set
        {
            if (!CanEdit || !IsOccupied || value == Model.ColorIndex || value < 0 || value >= ColorOptions.Count) return;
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

    public string SpawnText => IsObserver ? "–" : Model.SpawnLocation <= 0 ? "R" : Model.SpawnLocation.ToString();
    public string TeamAsset => Model.Team switch
    {
        PlayerTeam.A => "Game/teamA.png",
        PlayerTeam.B => "Game/teamB.png",
        PlayerTeam.C => "Game/teamC.png",
        PlayerTeam.D => "Game/teamD.png",
        _ => string.Empty
    };
    public bool HasTeam => TeamsAllowed && Model.Team != PlayerTeam.None;
    public string TeamLabel => Model.Team == PlayerTeam.None ? "-" : Model.TeamLetter;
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
        get => TeamsAllowed ? Model.Team : PlayerTeam.None;
        set
        {
            if (!CanEdit || !TeamsAllowed || !IsOccupied || Model.Team == value) return;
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
    public string ReadyBlockerBadge => Model.ReadyBlocker switch
    {
        RoomReadyBlocker.MissingMap => "缺少地图",
        RoomReadyBlocker.MapMismatch => "地图不符",
        RoomReadyBlocker.RuleMismatch => "规则不符",
        RoomReadyBlocker.TunnelUnavailable => "中继不可用",
        _ => ""
    };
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

    internal bool CanSelectFaction(string id)
    {
        if (id.Equals("observer", StringComparison.OrdinalIgnoreCase)) return (IsRoomSlot || IsSkirmish) && IsHuman;
        return !LightCone || id.Equals("random", StringComparison.OrdinalIgnoreCase) ||
            LightConeOptions.Factions.Any(f => f.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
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
        _onMutated?.Invoke();
    }

    private void CycleFaction()
    {
        var ids = new List<string> { "random" };
        var playable = LightCone ? LightConeOptions.Factions : FactionCatalog.AllPlayable;
        ids.AddRange(playable.Select(f => f.Id));
        if (IsRoomSlot && CanSelectFaction("observer")) ids.Add("observer");
        int current = ids.FindIndex(id => id.Equals(Model.FactionId, StringComparison.OrdinalIgnoreCase));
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
        var next = Model.State switch
        {
            SlotState.Empty => SlotState.Bot,
            SlotState.Bot when !IsSkirmish => SlotState.Human,
            _ => SlotState.Empty
        };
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
