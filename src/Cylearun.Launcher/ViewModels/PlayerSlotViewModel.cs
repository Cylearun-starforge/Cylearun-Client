using System.Windows.Input;
using Cylearun.Core.Models;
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
            Model.State = value;
            NotifyAll();
        }
    }

    public bool IsHuman => Model.State == SlotState.Human;
    public bool IsBot => Model.State == SlotState.Bot;
    public bool IsEmpty => Model.State == SlotState.Empty;
    public bool IsOccupied => Model.State != SlotState.Empty;
    public bool IsHost => Model.IsHost;
    public bool ShowRemoveButton => !Model.IsHost;

    public string DisplayName => Model.DisplayName;
    public string Clan => Model.Clan;
    public string Title => Model.Title;
    public string AvatarAsset => IsHuman ? "User/avatar.png" : (IsBot ? "User/avatar_ai.png" : string.Empty);
    public string CardAsset => IsHuman ? "User/info_card.png" : (IsBot ? "User/info_card_ai.png" : string.Empty);

    public FactionDefinition Faction => FactionCatalog.GetById(Model.FactionId);
    public string FactionNameZh => Faction.NameZh;
    public string FactionNameEn => Faction.NameEn;
    public string FactionCardAsset => Faction.CardAsset;

    public string ColorHex => Model.ColorHex;
    public string SpawnText => Model.SpawnLocation <= 0 ? "R" : Model.SpawnLocation.ToString();
    public string TeamAsset => Model.Team switch
    {
        PlayerTeam.A => "Game/teamA.png",
        PlayerTeam.B => "Game/teamB.png",
        PlayerTeam.C => "Game/teamC.png",
        PlayerTeam.D => "Game/teamD.png",
        _ => string.Empty
    };
    public bool HasTeam => Model.Team != PlayerTeam.None;
    public string TeamLabel => Model.Team == PlayerTeam.None ? "-" : Model.TeamLetter;

    public string BotStyle
    {
        get => Model.BotStyle;
        set
        {
            if (Model.BotStyle == value) return;
            Model.BotStyle = value;
            OnPropertyChanged();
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
        }
    }

    public string DifficultyLabel => Model.Difficulty switch
    {
        BotDifficulty.Easy => "简单",
        BotDifficulty.Medium => "中等",
        _ => "冷酷"
    };

    public string PingText => $"{Model.PingMs}ms";

    public IReadOnlyList<string> BotStyles => BotCombatStyles.All;
    public bool SupportsBotStyles { get; init; } = true;
    public static IReadOnlyList<ChoiceOption<BotDifficulty>> DifficultyOptions { get; } = new ChoiceOption<BotDifficulty>[]
    {
        new(BotDifficulty.Easy, "难度 · 简单"),
        new(BotDifficulty.Medium, "难度 · 中等"),
        new(BotDifficulty.Hard, "难度 · 冷酷")
    };

    public ICommand CycleStateCommand { get; }
    public ICommand OpenSideSelectCommand { get; }
    public ICommand CycleFactionCommand { get; }
    public ICommand CycleColorCommand { get; }
    public ICommand CycleSpawnCommand { get; }
    public ICommand CycleTeamCommand { get; }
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
                Model.State = SlotState.Bot;
                Model.Difficulty = BotDifficulty.Hard;
                NotifyAll();
            }
            _openSideSelect(this);
        });
        CycleFactionCommand = new RelayCommand(CycleFaction);
        CycleColorCommand = new RelayCommand(CycleColor);
        CycleSpawnCommand = new RelayCommand(CycleSpawn);
        CycleTeamCommand = new RelayCommand(CycleTeam);
        CycleDifficultyCommand = new RelayCommand(CycleDifficulty);
        RemoveCommand = new RelayCommand(() => _removeRequested?.Invoke(this));
    }

    public void SetFaction(string factionId)
    {
        Model.FactionId = factionId;
        OnPropertyChanged(nameof(Faction));
        OnPropertyChanged(nameof(FactionNameZh));
        OnPropertyChanged(nameof(FactionNameEn));
        OnPropertyChanged(nameof(FactionCardAsset));
        _onMutated?.Invoke();
    }

    private void CycleFaction()
    {
        var ids = new List<string> { "random" };
        ids.AddRange(FactionCatalog.AllPlayable.Select(f => f.Id));
        ids.Add("observer");
        int current = ids.FindIndex(id => id.Equals(Model.FactionId, StringComparison.OrdinalIgnoreCase));
        int next = (current + 1) % ids.Count;
        SetFaction(ids[next]);
    }

    public void SetSpawnLocation(int spawn)
    {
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
        Model.State = Model.State switch
        {
            SlotState.Empty => SlotState.Bot,
            SlotState.Bot => SlotState.Human,
            _ => SlotState.Empty
        };
        if (Model.State == SlotState.Human && (string.IsNullOrWhiteSpace(Model.Username) || Model.Username == "空位"))
            Model.Username = $"玩家{SlotIndex + 1}";
        NotifyAll();
        _onMutated?.Invoke();
    }

    private void CycleColor()
    {
        Model.ColorIndex = (Model.ColorIndex + 1) % YrColorPalette.Colors.Count;
        OnPropertyChanged(nameof(ColorHex));
        _onMutated?.Invoke();
    }

    private void CycleSpawn()
    {
        Model.SpawnLocation = (Model.SpawnLocation + 1) % (MaxSpawnLocations + 1);
        OnPropertyChanged(nameof(SpawnText));
        _onMutated?.Invoke();
    }

    private void CycleTeam()
    {
        Model.Team = (PlayerTeam)(((int)Model.Team + 1) % 5);
        OnPropertyChanged(nameof(TeamAsset));
        OnPropertyChanged(nameof(HasTeam));
        OnPropertyChanged(nameof(TeamLabel));
        _onMutated?.Invoke();
    }

    private void CycleDifficulty()
    {
        if (!IsBot) return;
        Difficulty = Model.Difficulty switch
        {
            BotDifficulty.Hard => BotDifficulty.Medium,
            BotDifficulty.Medium => BotDifficulty.Easy,
            _ => BotDifficulty.Hard
        };
        _onMutated?.Invoke();
    }

    public void NotifyAll()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsHuman));
        OnPropertyChanged(nameof(IsBot));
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
        OnPropertyChanged(nameof(ColorHex));
        OnPropertyChanged(nameof(SpawnText));
        OnPropertyChanged(nameof(TeamAsset));
        OnPropertyChanged(nameof(HasTeam));
        OnPropertyChanged(nameof(TeamLabel));
    }
}
