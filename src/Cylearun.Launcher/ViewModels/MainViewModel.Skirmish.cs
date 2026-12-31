using System.IO;
using System.Windows;
using System.Windows.Input;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed record MatchContext(MatchKind Kind, string MapName, string Mode, string Faction, SupportMatch? Session = null)
{
    public DateTimeOffset Started { get; } = DateTimeOffset.Now;
}

public sealed partial class MainViewModel
{
    private bool _skirmishRunning;
    private bool _previewMapsOnly;
    partial void AllowDiagnosticMapWhenPreviewOnly(GameMapInfo? map, ref bool allowed);
    public IReadOnlyList<ChoiceOption<int>> SkirmishSpeeds { get; } = new ChoiceOption<int>[]
    {
        new(120, "不限速"), new(60, "快速 (60 FPS)"), new(30, "正常 (30 FPS)"),
        new(20, "20 FPS"), new(15, "15 FPS"), new(12, "12 FPS"), new(10, "10 FPS")
    };

    private string? SkirmishCapacityWarning(GameMapInfo map, bool choosingMap = false)
    {
        bool humanOnly = map.GetMode(choosingMap ? BrowserMode : OptGameMode)?.HumanPlayersOnly == true;
        int players = SkirmishSlots.Count(s => s.IsOccupied && (!humanOnly || s.IsHuman) && s.Model.FactionId != "observer");
        if (players <= map.MaxPlayers) return null;
        string action = choosingMap ? "返回房间移除" : "移除";
        return $"「{map.DisplayName}」最多支持 {map.MaxPlayers} 人，当前有 {players} 人。" +
            $"请{action} {players - map.MaxPlayers} 名电脑，或选择更大的地图。";
    }

    private LaunchResult PrepareSkirmish(bool preview, bool raid = false)
    {
        using var mission = raid ? RaidMapFile.OpenForLaunch(AllMaps, ActiveRaid) : null;
        var map = raid ? mission!.Map : SelectedMap;
        var slots = raid ? RaidSlots : SkirmishSlots;
        bool diagnosticAllowed = false;
        if (!raid) AllowDiagnosticMapWhenPreviewOnly(map, ref diagnosticAllowed);
        if (!preview && ((_previewMapsOnly && !diagnosticAllowed) || map == null))
            throw new InvalidOperationException("未找到可用的遭遇战地图，请检查《虚幻》整合包。");
        if (!raid && map != null && SkirmishCapacityWarning(map) is { } warning)
            throw new InvalidOperationException(warning);

        var ini = SpawnIniBuilder.BuildSkirmishIni(slots.Select(s => s.Model).ToList(),
            raid ? MatchOptions with { GameMode = GameMatchOptions.TraditionalMode } :
                map == null ? MatchOptions : EffectiveOptions(map, network: false),
            map, randomSeed: preview ? 42 : null);
        return _launcherService.LaunchSkirmish(ini, Settings, map, dryRunOnly: preview);
    }

    private Task PlaySkirmishAsync(bool raid = false) => PlaySkirmishCoreAsync(raid);

    internal Task<(bool Launched, string? ErrorMessage)> PlaySkirmishCoreAsync(bool raid = false)
    {
        if (_skirmishRunning)
            return Task.FromResult<(bool, string?)>((false, "对局正在运行，请先退出当前对局。"));
        if (!CanPlayCurrentVersion())
            return Task.FromResult<(bool, string?)>((false, StatusMessage));
        var map = raid ? RaidMap : SelectedMap;
        var slots = raid ? RaidSlots : SkirmishSlots;
        var mode = GameModeCatalog.CatalogId(raid ? GameMatchOptions.TraditionalMode : OptGameMode);
        var kind = raid ? MatchKind.Raid : MatchKind.Skirmish;
        var session = LocalSupport?.BeginMatch(new MatchDiagnostics(IsLightCone, kind,
            map == null ? "" : RoomMapFile.PublicNameOf(map), map?.IsOfficial == true ? map.Id : "-", mode,
            slots.Where(s => s.IsHuman).Select(s => s.Model.DisplayName).ToArray()));
        var match = new MatchContext(kind, map?.DisplayName ?? "", raid ? "突袭演练" : mode, LocalFaction(slots), session);
        return PlayMatchAsync(() => PrepareSkirmish(preview: false, raid), match);
    }

    private async Task<(bool Launched, string? ErrorMessage)> PlayMatchAsync(Func<LaunchResult> launchMatch, MatchContext match, IDisposable? bridge = null)
    {
        var session = match.Session;
        _skirmishRunning = true;
        bool closeLauncher = false;
        bool processLaunched = false;
        string? launchError = null;
        try
        {
            var launch = launchMatch();
            if (!launch.Launched || launch.Completion == null)
            {
                session?.LaunchFailed();
                launchError = "游戏未能启动，请检查《虚幻》整合包。";
                ReportMatchFailure(match.Kind, launchError);
                return (false, launchError);
            }
            processLaunched = true;
            session?.Started(launch.MapSha1, launch.RuleHash);
            closeLauncher = await CompleteMatchAsync(launch.Completion, match);
            if (match.Kind != MatchKind.Multiplayer) session?.ReturnToRoom(!closeLauncher);
            return (true, null);
        }
        catch (InvalidOperationException ex)
        {
            session?.LaunchFailed(ex);
            launchError = ex.Message;
            ReportMatchFailure(match.Kind, ex.Message);
        }
        catch (FileNotFoundException ex)
        {
            session?.LaunchFailed(ex);
            launchError = string.IsNullOrWhiteSpace(ex.Message) ? "游戏文件或所选地图缺失，请检查《虚幻》整合包。" : ex.Message;
            ReportMatchFailure(match.Kind, "游戏文件或所选地图缺失，请检查《虚幻》整合包。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            session?.LaunchFailed(ex);
            launchError = "启动失败，请检查游戏文件是否完整、可写且未被占用。";
            ReportMatchFailure(match.Kind, launchError);
        }
        finally
        {
            bridge?.Dispose();
            _skirmishRunning = false;
            if (closeLauncher) Application.Current.Shutdown();
            CommandManager.InvalidateRequerySuggested();
        }
        return (processLaunched, launchError);
    }

    private void ReportMatchFailure(MatchKind kind, string message)
    {
        StatusMessage = message;
        if (kind == MatchKind.Multiplayer) LobbyError = message;
    }

    // Only request launcher shutdown after a successful local settlement. Network
    // games keep the room open, and failures need the launcher to display them.
    public async Task<bool> CompleteMatchAsync(Task<MatchConclusion> completion, MatchContext match)
    {
        var window = Application.Current?.MainWindow;
        bool closeLauncher = false;
        window?.Hide();
        try
        {
            var conclusion = await completion;
            bool saved = ReportMatch(conclusion, match);
            closeLauncher = saved && match.Kind != MatchKind.Multiplayer && Settings.CloseAfterLaunch;
            return closeLauncher;
        }
        finally
        {
            if (window != null && !closeLauncher && !window.IsVisible && !window.Dispatcher.HasShutdownStarted)
            {
                window.Show();
                if (window.ShowActivated) window.Activate();
            }
        }
    }

    private bool ReportMatch(MatchConclusion conclusion, MatchContext match)
    {
        match.Session?.Conclude(conclusion);
        var record = conclusion.ToRecord(match.MapName, match.Mode, match.Faction, match.Started);
        if (record == null)
        {
            ReportMatchFailure(match.Kind, conclusion.Outcome switch
            {
                SkirmishOutcome.Crashed => "游戏异常退出。已保留本局设置，可以重新开始。",
                _ => "游戏已退出，未能确认本局结果。"
            });
            return false;
        }
        StatusMessage = match.Kind switch
        {
            MatchKind.Multiplayer => "联机对局已结束。",
            MatchKind.Raid => "已返回突袭演练房间。",
            _ => "已返回遭遇战，可以再次开始。"
        };
        try
        {
            _history.Add(record);
            RefreshRecords();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            match.Session?.HistorySaveFailed(ex);
            StatusMessage = "已返回房间，作战记录保存失败。";
            return false;
        }
    }
}
