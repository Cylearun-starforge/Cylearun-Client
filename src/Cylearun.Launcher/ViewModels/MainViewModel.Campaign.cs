using System.IO;
using System.Windows.Input;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    // The design has three visible slots. Empty slots are not launchable missions.
    public IReadOnlyList<CampaignDefinition?> FanMissionSlots { get; } =
        CampaignCatalog.FanMissions.Concat(Enumerable.Repeat<CampaignDefinition?>(
            null, Math.Max(0, 3 - CampaignCatalog.FanMissions.Count))).ToArray();

    private CampaignDefinition? _selectedFanMission = CampaignCatalog.FanMissions.FirstOrDefault();
    public CampaignDefinition? SelectedFanMission
    {
        get => _selectedFanMission;
        set
        {
            if (value != null && !FanMissions.Contains(value)) return;
            if (SetProperty(ref _selectedFanMission, value))
                RefreshFanMissionAvailability();
        }
    }

    private bool _canStartFanMission;
    public bool CanStartFanMission
    {
        get => _canStartFanMission;
        private set => SetProperty(ref _canStartFanMission, value);
    }

    private void RefreshFanMissionAvailability()
    {
        // BuildCampaignIni passes the catalog filename verbatim, relative to the game root.
        CanStartFanMission = SelectedFanMission != null &&
            !string.IsNullOrWhiteSpace(Settings.GameDirectory) &&
            File.Exists(Path.Combine(Settings.GameDirectory, SelectedFanMission.ScenarioFile));
        CommandManager.InvalidateRequerySuggested();
    }

    public IReadOnlyList<CampaignMission> ArchiveMissions { get; private set; } = Array.Empty<CampaignMission>();
    private CampaignMission? _selectedArchive;
    public CampaignMission? SelectedArchive
    {
        get => _selectedArchive;
        set
        {
            if (value != null && !ArchiveMissions.Contains(value)) return;
            if (SetProperty(ref _selectedArchive, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    private CampaignMission? Story => ArchiveMissions.FirstOrDefault(m => m.Group == "CYSTART" && m.Code == "ST00");
    private CampaignMission? Dlc => ArchiveMissions.FirstOrDefault(m => (SelectedDlc.Id, m.Group, m.Code) is
        ("dlc_ra2", "RAALL", "ALL01") or ("dlc_yr", "YRALL", "ALLMD01") or
        ("dlc_bear", "CYJXNH", "S01") or ("dlc_nbomb", "CYHDXCZ", "TY01"));

    private static string EntryStatus(CampaignMission? entry) =>
        entry is { Available: true } ? $"起始关卡  /  {entry.Title}" : entry?.Problem ?? "本体未提供起始关卡";

    public string StoryMissionStatus => EntryStatus(Story);
    public string DlcMissionStatus => EntryStatus(Dlc);
    public string ArchiveSummary => ArchiveMissions.Count == 0
        ? (IsLightCone ? @"请检查游戏目录中的 INI\BattleLC.ini" : @"请检查游戏目录中的 INI\BattleCY.ini")
        : $"已安装 {ArchiveMissions.Count(m => m.Available)} 关   /   目录共 {ArchiveMissions.Count} 关";

    private void RefreshInstalledCampaigns()
    {
        var previous = SelectedArchive?.Code;
        ArchiveMissions = CampaignMissions.Read(Settings.GameDirectory).OrderBy(m => m.Side).ToArray();
        OnPropertyChanged(nameof(ArchiveMissions));
        SelectedArchive = CampaignSubPage == CampaignSubPage.Archives
            ? ArchiveMissions.FirstOrDefault(m => m.Code == previous)
                ?? ArchiveMissions.FirstOrDefault(m => m.Available) ?? ArchiveMissions.FirstOrDefault()
            : null;
        OnPropertyChanged(nameof(ArchiveSummary));
        OnPropertyChanged(nameof(StoryMissionStatus));
        OnPropertyChanged(nameof(DlcMissionStatus));
        CommandManager.InvalidateRequerySuggested();
    }

    private CampaignMission? ResolveMission(object? parameter) => CampaignSubPage switch
    {
        CampaignSubPage.MainStory when parameter == null || parameter == MainStoryCampaign => Story,
        CampaignSubPage.Expansion when parameter == null || parameter == SelectedDlc => Dlc,
        CampaignSubPage.Archives when parameter == null || Equals(parameter, SelectedArchive) => SelectedArchive,
        _ => null
    };

    private bool CanStartCampaign(object? parameter) => CampaignSubPage == CampaignSubPage.FanMissions
        ? CanStartFanMission && (parameter == null || parameter == SelectedFanMission)
        : ResolveMission(parameter)?.Available == true;

    private void StartCampaign(object? parameter)
    {
        if (!CanPlayCurrentVersion()) return;
        if (IsLocalGameRunning())
        {
            StatusMessage = "游戏正在运行，请先退出当前对局。";
            return;
        }
        if (CampaignSubPage == CampaignSubPage.FanMissions)
        {
            RefreshFanMissionAvailability();
            if (!CanStartCampaign(parameter) || SelectedFanMission == null) return;
            var ini = SpawnIniBuilder.BuildCampaignIni(SelectedFanMission, SelectedCampaignDifficulty, Username);
            LaunchGame(ini, SelectedFanMission.TitleZh, "战役", "—");
            return;
        }
        if (ResolveMission(parameter) is not { Available: true } mission) return;
        LaunchGame(() => _launcherService.LaunchMission(mission, SelectedCampaignDifficulty, Settings),
            mission.Title, "战役", "—");
    }
}
