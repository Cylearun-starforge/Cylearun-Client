using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;

namespace Cylearun.Core.Services;

public static class RoomReadinessProbe
{
    internal static (GameMapInfo? Map, RoomReadyBlocker Blocker) Evaluate(
        CnCNetRoomSession session, string directory, IReadOnlyList<GameMapInfo> maps) =>
#if DEBUG || DEVELOPER
        Evaluate(session, directory, maps, null);

    internal static (GameMapInfo? Map, RoomReadyBlocker Blocker) Evaluate(
        CnCNetRoomSession session, string directory, IReadOnlyList<GameMapInfo> maps,
        IReadOnlyList<string>? diagnosticOverlays)
#else
        EvaluateCore(session, directory, maps);

    private static (GameMapInfo? Map, RoomReadyBlocker Blocker) EvaluateCore(
        CnCNetRoomSession session, string directory, IReadOnlyList<GameMapInfo> maps)
#endif
    {
        using var file = RoomMapFile.FindForRoom(maps, session.Room, out var blocker);
        if (file == null) return (null, blocker);
        if (session.MatchOptions?.RuleHash is not { Length: 64 }) return (file.Map, RoomReadyBlocker.RuleMismatch);
        try
        {
#if DEBUG || DEVELOPER
            MatchRuleFiles.Load(directory, file.Map, session.MatchOptions, network: true, diagnosticOverlays);
#else
            MatchRuleFiles.Load(directory, file.Map, session.MatchOptions, network: true);
#endif
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
                                   or ArgumentException or InvalidDataException or NotSupportedException)
        {
            return (file.Map, RoomReadyBlocker.RuleMismatch);
        }
        return (file.Map, session.Tunnel != null && string.Equals(session.Room.TunnelAddress,
            session.Tunnel.EndpointKey, StringComparison.OrdinalIgnoreCase)
            ? RoomReadyBlocker.None : RoomReadyBlocker.TunnelUnavailable);
    }

    public static (string Badge, string Guidance) Describe(RoomReadyBlocker blocker) => blocker switch
    {
        RoomReadyBlocker.MissingMap => ("缺少地图", "缺少地图，请补齐地图后刷新，或请房主更换官方地图。"),
        RoomReadyBlocker.MapMismatch => ("地图不符", "地图内容不一致，请安装相同地图后刷新，或请房主更换官方地图。"),
        RoomReadyBlocker.RuleMismatch => ("规则不符", "规则不一致，请核对游戏本体和规则版本后刷新。"),
        RoomReadyBlocker.TunnelUnavailable => ("中继不可用", "中继不可用，请刷新中继列表，或请房主更换中继。"),
        _ => ("", "")
    };

    public static string Guidance(RoomReadyBlocker blocker) => Describe(blocker).Guidance;

    public static string DescribeBlockers(IEnumerable<PlayerSlot> seats) => string.Join("\n", seats
        .Where(s => s.State == SlotState.Human && s.ReadyBlocker != RoomReadyBlocker.None)
        .GroupBy(s => s.ReadyBlocker)
        .Select(group => $"{string.Join("、", group.Select(s => s.Username))}　{Guidance(group.Key)}"));
}
