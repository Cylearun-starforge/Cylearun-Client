using System.IO;
using System.Windows.Input;
using Cylearun.Core.Models;
using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    public ICommand SaveRulesCommand { get; }
    public ICommand LoadRulesCommand { get; }
    public ICommand ResetRulesCommand { get; }
    private GameMatchOptions? SavedRules => IsLightCone ? Settings.LightConeRules : Settings.CylearunRules;
    private GameMatchOptions DefaultRules() => IsLightCone
        ? new GameMatchOptions { Fps = 30, Credits = 15000, HideLocation = true }
        : new GameMatchOptions();

    private void SaveRules()
    {
        if (!CanEditRules) return;
        var previous = SavedRules;
        var saved = MatchOptions with { RuleHash = "", GameMode = GameMatchOptions.TraditionalMode };
        void Assign(GameMatchOptions? rules)
        {
            if (IsLightCone) Settings.LightConeRules = rules;
            else Settings.CylearunRules = rules;
        }
        try
        {
            Assign(saved);
            SaveSettings();
            CommandManager.InvalidateRequerySuggested();
            StatusMessage = "已保存本机规则预设，地图和模式保持不变。";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assign(previous);
            StatusMessage = "预设保存失败，请检查用户目录。";
        }
    }

    private void LoadRules()
    {
        if (SavedRules is { } saved) ApplyRules(saved);
    }

    private void ApplyRules(GameMatchOptions source)
    {
        if (!CanEditRules) return;
        if (!GameMatchOptions.CreditCandidates.Contains(source.Credits) || !GameMatchOptions.UnitCountCandidates.Contains(source.UnitCount) ||
            !BattleTimeOptions.Any(t => t.Key == source.BattleTime))
        {
            StatusMessage = "规则预设无效，请恢复默认设置。";
            return;
        }
        SetRule(source with
        {
            GameMode = OptGameMode, RuleHash = "", Fps = MatchSpeeds.Any(s => s.Key == source.Fps) ? source.Fps : 60,
            TechLevel = 10, WarFog = false, DayNight = false, ExtremeWeather = false,
            AutoRepair = !IsLightCone && source.AutoRepair, FreeRadar = IsLightCone && source.FreeRadar,
            NavalCombat = !IsLightCone || source.NavalCombat, BrutalAi = IsLightCone && source.BrutalAi,
            HideLocation = IsLightCone && source.HideLocation
        });
    }

    public bool RoomIdle => !_cncnet.IsHostingMatch;
    public bool CanEditRules => !IsInMultiplayerRoom || (IsRoomHost && RoomIdle);
    public bool CanEditRoomSeats => IsRoomHost ? RoomIdle :
        (ActiveRoomSession is { MatchOptions: not null, HasPendingSeat: false } && !IsRoomReady);
    private GameModeDefinition? ActiveModeDefinition => SelectedMap?.GetMode(MatchOptions.GameMode);
    public bool AllowTeams => ActiveModeDefinition?.ForceNoTeams != true && ActiveModeDefinition?.IsCoop != true;
    // The bound values reflect the active mode. Keep the player's own choices for switching back.
    private GameMatchOptions DisplayedRules => SelectedMap?.ApplyForcedOptions(MatchOptions, IsInMultiplayerRoom) ?? MatchOptions;
    private bool IsForced(string key) => ActiveModeDefinition?.ForcedOptions.ContainsKey(key) == true;
    public bool AllowAllianceChanges => !IsForced("chkIngameAllying");
    public bool AllowNavalChanges => SelectedMap?.DisableNavalCombat != true && !IsForced("chkNavalCombat");
    public string RuleNotice => !AllowTeams || !AllowNavalChanges || !AllowCreditsChanges || !AllowUnitCountChanges ||
        ActiveModeDefinition?.HumanPlayersOnly == true || ActiveModeDefinition?.ForcedOptions.Count > 0 ? "当前模式或地图已锁定部分规则" :
        IsInMultiplayerRoom && !IsRoomHost ? "规则由房主设置，变更后请重新准备" : "游戏规则";
    private static readonly ChoiceOption<int>[] NetworkSpeeds =
    {
        new(60, "快速 (60 FPS)"), new(45, "较快 (45 FPS)"), new(30, "正常 (30 FPS)"),
        new(20, "20 FPS"), new(15, "15 FPS"), new(12, "12 FPS"), new(10, "10 FPS")
    };
    public IReadOnlyList<ChoiceOption<int>> MatchSpeeds => IsInMultiplayerRoom && IsLightCone ? NetworkSpeeds : SkirmishSpeeds;
    private bool _showRoomRules;
    public bool ShowRoomRules { get => _showRoomRules; set => SetProperty(ref _showRoomRules, value); }

    private void SetRule(GameMatchOptions next)
    {
        if (!CanEditRules || _syncingRoom || next == MatchOptions) return;
        MatchOptions = next;
        OnRulesChanged();
    }

    public bool AllowCrateChanges => !IsForced("chkCrates");
    public bool OptCrate
    {
        get => DisplayedRules.Crate;
        set { if (AllowCrateChanges) SetRule(MatchOptions with { Crate = value }); }
    }
    public bool AllowFastGameChanges => !IsForced("chkShortGame");
    public bool OptFastGame
    {
        get => DisplayedRules.FastGame;
        set { if (AllowFastGameChanges) SetRule(MatchOptions with { FastGame = value }); }
    }
    public bool AllowBuildOnAllyChanges => !IsForced("chkBuildOffAlly");
    public bool OptBuildOnAlly
    {
        get => DisplayedRules.BuildOnAlly;
        set { if (AllowBuildOnAllyChanges) SetRule(MatchOptions with { BuildOnAlly = value }); }
    }
    public bool AllowMultiEngineerChanges => !IsForced("chkMultiEngineer");
    public bool OptMultiEngineer
    {
        get => DisplayedRules.MultiEngineer;
        set { if (AllowMultiEngineerChanges) SetRule(MatchOptions with { MultiEngineer = value }); }
    }
    public bool AllowMcvRedeployChanges => !IsForced("chkRedeplMCV");
    public bool OptMcvRedeploy
    {
        get => DisplayedRules.McvRedeploy;
        set { if (AllowMcvRedeployChanges) SetRule(MatchOptions with { McvRedeploy = value }); }
    }
    public bool AllowSuperweaponsChanges => !IsForced("chkSuperweapons");
    public bool OptSuperweapons
    {
        get => DisplayedRules.Superweapons;
        set { if (AllowSuperweaponsChanges) SetRule(MatchOptions with { Superweapons = value }); }
    }
    public bool AllowFreeRadarChanges => !IsForced("chkFreeRadar");
    public bool OptFreeRadar
    {
        get => DisplayedRules.FreeRadar;
        set { if (AllowFreeRadarChanges) SetRule(MatchOptions with { FreeRadar = value }); }
    }
    public bool AllowHideLocationChanges => !IsForced("chkNoSpawnPreviews") && !IsForced("chkNoSpawnPreview");
    public bool OptHideLocation
    {
        get => DisplayedRules.HideLocation;
        set { if (AllowHideLocationChanges) SetRule(MatchOptions with { HideLocation = value }); }
    }
    public bool AllowBrutalAiChanges => !IsForced("chkBrutalAI");
    public bool OptBrutalAi
    {
        get => DisplayedRules.BrutalAi;
        set { if (AllowBrutalAiChanges) SetRule(MatchOptions with { BrutalAi = value }); }
    }
    public bool AllowAutoRepairChanges => !IsForced("chkAutoRepair");
    public bool OptAutoRepair
    {
        get => DisplayedRules.AutoRepair;
        set { if (AllowAutoRepairChanges) SetRule(MatchOptions with { AutoRepair = value }); }
    }
    public bool AllowUnitCountChanges => ActiveModeDefinition?.LocksUnitCount != true;
    public int OptUnitCount
    {
        get => DisplayedRules.UnitCount;
        set { if (AllowUnitCountChanges && UnitOptions.Contains(value)) SetRule(MatchOptions with { UnitCount = value }); }
    }
    public bool AllowCreditsChanges => ActiveModeDefinition?.LocksCredits != true;
    public int OptCredits
    {
        get => DisplayedRules.Credits;
        set { if (AllowCreditsChanges && CreditOptions.Contains(value)) SetRule(MatchOptions with { Credits = value }); }
    }
    public bool AllowFpsChanges => !IsForced(IsInMultiplayerRoom ? "cmbGameSpeedCap" : "cmbSkirmishGameSpeedCap");
    public int OptFps
    {
        get => DisplayedRules.Fps;
        set { if (AllowFpsChanges && MatchSpeeds.Any(s => s.Key == value)) SetRule(MatchOptions with { Fps = value }); }
    }
    public bool AllowBattleTimeChanges => !IsForced("cmbCombatTime");
    public string OptBattleTime
    {
        get => DisplayedRules.BattleTime;
        set { if (AllowBattleTimeChanges && BattleTimeOptions.Any(t => t.Key == value)) SetRule(MatchOptions with { BattleTime = value }); }
    }
    public bool OptAllyInGame
    {
        get => DisplayedRules.AllyInGame;
        set { if (AllowAllianceChanges) SetRule(MatchOptions with { AllyInGame = value }); }
    }
    public bool OptNavalCombat
    {
        get => DisplayedRules.NavalCombat;
        set { if (AllowNavalChanges) SetRule(MatchOptions with { NavalCombat = value }); }
    }

    private void RefreshSeatLimits()
    {
        OnPropertyChanged(nameof(CanAssignSpawn));
        OnPropertyChanged(nameof(CanAddSkirmishSlot));
        OnPropertyChanged(nameof(CanAddRoomAi));
        OnPropertyChanged(nameof(RoomCombatants));
    }

    private void RefreshRules()
    {
        var modeDef = ActiveModeDefinition;
        if (!IsInMultiplayerRoom && modeDef?.HumanPlayersOnly == true)
        {
            for (int i = SkirmishSlots.Count - 1; i >= 0; i--)
            {
                if (!SkirmishSlots[i].IsBot) continue;
                if (i >= 2) SkirmishSlots.RemoveAt(i);
                else SkirmishSlots[i].State = SlotState.Empty;
            }
        }
        else if (IsInMultiplayerRoom && IsRoomHost && RoomIdle && modeDef?.HumanPlayersOnly == true)
        {
            foreach (var s in RoomSlots)
                if (s.IsBot) s.State = SlotState.Empty;
        }
        bool canAutoReassign = !IsInMultiplayerRoom;
        foreach (var slot in IsInMultiplayerRoom ? RoomSlots : SkirmishSlots)
        {
            slot.TeamsAllowed = AllowTeams;
            slot.ApplyModeRestrictions(GameOptions, modeDef, allowAutoReassign: canAutoReassign);
        }
        NotifyRandomSelectorBindings();
        RefreshSeatLimits();
        CommandManager.InvalidateRequerySuggested();
        foreach (var key in new[]
        {
            nameof(MatchOptions), nameof(CurrentModeHint), nameof(AllowAllianceChanges), nameof(AllowNavalChanges), nameof(RuleNotice),
            nameof(CanEditRules), nameof(CanEditRoomSeats), nameof(RoomIdle), nameof(MatchSpeeds),
            nameof(OptCrate), nameof(AllowCrateChanges),
            nameof(OptFastGame), nameof(AllowFastGameChanges),
            nameof(OptBuildOnAlly), nameof(AllowBuildOnAllyChanges),
            nameof(OptMultiEngineer), nameof(AllowMultiEngineerChanges),
            nameof(OptMcvRedeploy), nameof(AllowMcvRedeployChanges),
            nameof(OptSuperweapons), nameof(AllowSuperweaponsChanges),
            nameof(OptFreeRadar), nameof(AllowFreeRadarChanges),
            nameof(OptHideLocation), nameof(AllowHideLocationChanges),
            nameof(OptBrutalAi), nameof(AllowBrutalAiChanges),
            nameof(OptAutoRepair), nameof(AllowAutoRepairChanges),
            nameof(UnitOptions), nameof(CreditOptions),
            nameof(OptUnitCount), nameof(AllowUnitCountChanges),
            nameof(OptCredits), nameof(AllowCreditsChanges),
            nameof(OptFps), nameof(AllowFpsChanges),
            nameof(OptBattleTime), nameof(AllowBattleTimeChanges),
            nameof(OptAllyInGame),
            nameof(OptNavalCombat),
        }) OnPropertyChanged(key);
    }

    private GameMatchOptions EffectiveOptions(GameMapInfo map, bool network)
    {
        var choices = MatchOptions with
        {
            GameMode = GameModeCatalog.DisplayName(OptGameMode),
            Fps = network && IsLightCone && MatchOptions.Fps > 60 ? 60 : MatchOptions.Fps,
            RuleHash = ""
        };
        choices = map.ApplyForcedOptions(choices, network);
#if DEBUG || DEVELOPER
        if (network) choices.RuleHash = MatchRuleFiles.Load(Settings.GameDirectory, map, choices, true, _activeDiagnosticOverlays).Hash;
#else
        if (network) choices.RuleHash = MatchRuleFiles.Load(Settings.GameDirectory, map, choices, true).Hash;
#endif
        return choices;
    }
}
