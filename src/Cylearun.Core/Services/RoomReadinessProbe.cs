using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public static class RoomReadinessProbe
{
    public static string Guidance(RoomReadyBlocker blocker) => blocker switch
    {
        RoomReadyBlocker.MissingMap => "缺少地图，请补齐地图后刷新，或请房主更换官方地图。",
        RoomReadyBlocker.MapMismatch => "地图内容不一致，请安装相同地图后刷新，或请房主更换官方地图。",
        RoomReadyBlocker.RuleMismatch => "规则不一致，请核对游戏本体和规则版本后刷新。",
        RoomReadyBlocker.TunnelUnavailable => "中继不可用，请刷新中继列表，或请房主更换中继。",
        _ => ""
    };

    public static string DescribeBlockers(IEnumerable<PlayerSlot> seats) => string.Join("\n", seats
        .Where(s => s.State == SlotState.Human && s.ReadyBlocker != RoomReadyBlocker.None)
        .GroupBy(s => s.ReadyBlocker)
        .Select(group => $"{string.Join("、", group.Select(s => s.Username))}　{Guidance(group.Key)}"));
}
