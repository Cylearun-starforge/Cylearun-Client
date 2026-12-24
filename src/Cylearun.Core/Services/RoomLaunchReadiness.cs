using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;

namespace Cylearun.Core.Services;

/// <summary>One local Ready click. Host-supplied seat flags never grant permission to start a game.</summary>
public sealed class RoomLaunchReadiness
{
    private readonly string _channel, _host, _map, _sha1;

    public RoomLaunchReadiness(MultiplayerRoomInfo room)
    {
        _channel = room.ChannelName;
        _host = room.HostName;
        _map = room.MapName;
        _sha1 = room.MapSha1;
    }

    public RoomLaunchReadiness? AfterRoomChange(CnCNetRoomSession? session) => Matches(session) ? this : null;

    public static void RequireGuests(string hostNick, IReadOnlyList<PlayerSlot> seats)
    {
        if (seats.Any(s => s.State == SlotState.Human && !s.IsReady &&
            !string.Equals(s.Username, hostNick, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("请等待其他玩家准备就绪。");
    }

    public bool Matches(CnCNetRoomSession? session) =>
        session is { IsHost: false } && session.Room.ChannelName == _channel &&
        session.Room.HostName == _host && session.Room.MapName == _map &&
        string.Equals(session.Room.MapSha1, _sha1, StringComparison.OrdinalIgnoreCase);

    public static void RequireLaunch(CnCNetRoomSession current, NetworkMatchSessionConfig config,
        RoomLaunchReadiness? whenReceived, RoomLaunchReadiness? guestReady, bool gameRunning)
    {
        if (current.IsHost != config.IsHost)
            throw new InvalidOperationException("房间身份已改变，请重新开始。");
        if (!current.IsHost && (!ReferenceEquals(whenReceived, guestReady) || guestReady?.Matches(current) != true))
            throw new InvalidOperationException("请先在本机确认准备就绪。");
        if (gameRunning)
            throw new InvalidOperationException("游戏正在运行，请先退出当前对局。");
    }

    public static void CheckCapacity(MultiplayerRoomInfo room, GameMapInfo map, IniDocument ini)
    {
        // The room may already have received another snapshot by the time WPF handles the event.
        var humans = ini.GetInt("Settings", "PlayerCount");
        var bots = ini.GetInt("Settings", "AIPlayers", -1);
        if (humans < 1 || bots < 0)
            throw new InvalidOperationException("开局人数无效，请等待房主重新开始。");
        long count = (long)humans + bots;
        CheckCapacity(room, map, count);
        var positions = new List<int>();
        for (int i = 1; i <= count; i++)
        {
            var value = ini.GetValue("SpawnLocations", $"Multi{i}");
            if (string.IsNullOrEmpty(value)) continue;
            if (!int.TryParse(value, out int start) || start is < 0 or >= SpawnIniBuilder.MaxPlayers)
                throw new InvalidOperationException("出生点无效，请房主重新选择。");
            positions.Add(start + 1);
        }
        CheckStarts(map, positions);
    }

    public static void CheckCapacity(MultiplayerRoomInfo room, GameMapInfo map, IReadOnlyList<PlayerSlot> slots)
    {
        var active = slots.Where(s => s.State is SlotState.Human or SlotState.Bot).ToList();
        CheckCapacity(room, map, active.Count);
        CheckStarts(map, active.Select(s => s.SpawnLocation).Where(i => i != 0));
    }

    private static void CheckStarts(GameMapInfo map, IEnumerable<int> starts)
    {
        var remaining = map.SpawnPoints.Select(p => p.Index).ToHashSet();
        if (starts.Any(i => i is < 1 or > SpawnIniBuilder.MaxPlayers || !remaining.Remove(i)))
            throw new InvalidOperationException("出生点重复或不可用，请房主重新选择。");
    }

    private static void CheckCapacity(MultiplayerRoomInfo room, GameMapInfo map, long count)
    {
        if (count < map.MinPlayers)
            throw new InvalidOperationException($"当前地图至少需要 {map.MinPlayers} 人参战（含电脑）。");
        var limit = Math.Min(SpawnIniBuilder.MaxPlayers, Math.Min(room.MaxPlayers, map.MaxPlayers));
        if (map.SpawnPoints.Count > 0) limit = Math.Min(limit, map.SpawnPoints.Count);
        if (count > limit)
            throw new InvalidOperationException($"当前房间和地图最多允许 {limit} 人参战（含电脑）。");
    }
}
