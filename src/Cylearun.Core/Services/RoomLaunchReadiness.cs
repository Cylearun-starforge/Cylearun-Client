using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;

namespace Cylearun.Core.Services;

/// <summary>One local Ready click. Host-supplied seat flags never grant permission to start a game.</summary>
public sealed class RoomLaunchReadiness
{
    private readonly string _channel, _host, _map, _sha1, _mode;
    private readonly GameMatchOptions? _options;
    private readonly int _revision;
    private readonly Seat[] _seats = Array.Empty<Seat>();

    private readonly record struct Seat(SlotState State, string NickOrStyle, string Faction, int Color,
        int Start, PlayerTeam Team, BotDifficulty Difficulty);

    // The launcher omits empty seats. Ignore readiness, UI decorations and local network details.
    private static IEnumerable<Seat> Describe(IEnumerable<PlayerSlot> seats) =>
        seats.Where(s => s.State != SlotState.Empty).Select(s => new Seat(s.State,
            s.State == SlotState.Human ? s.Username : s.BotStyle, s.FactionId, s.ColorIndex, s.SpawnLocation,
            s.Team, s.State == SlotState.Bot ? s.Difficulty : default));

    internal static bool SameSeats(IEnumerable<PlayerSlot> left, IEnumerable<PlayerSlot> right) =>
        Describe(left).SequenceEqual(Describe(right));

    public RoomLaunchReadiness(MultiplayerRoomInfo room)
    {
        _channel = room.ChannelName;
        _host = room.HostName;
        _map = room.MapName;
        _sha1 = room.MapSha1;
        _mode = room.GameMode;
    }

    public RoomLaunchReadiness(CnCNetRoomSession session) : this(session.Room)
    {
        _options = session.MatchOptions?.Copy();
        _revision = session.RulesRevision;
        _seats = Describe(session.Slots).ToArray();
    }

    public RoomLaunchReadiness? AfterRoomChange(CnCNetRoomSession? session) => Matches(session) ? this : null;

    public static void RequireGuests(string hostNick, IReadOnlyList<PlayerSlot> seats)
    {
        var blockers = RoomReadinessProbe.DescribeBlockers(seats);
        if (blockers.Length != 0) throw new InvalidOperationException(blockers);
        if (seats.Any(s => s.State == SlotState.Human && !s.IsReady &&
            !string.Equals(s.Username, hostNick, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("请等待其他玩家准备就绪。");
    }

    public bool Matches(CnCNetRoomSession? session) =>
        session is { IsHost: false } && session.Room.ChannelName == _channel &&
        session.Room.HostName == _host && session.Room.MapName == _map &&
        string.Equals(session.Room.MapSha1, _sha1, StringComparison.OrdinalIgnoreCase) &&
        session.Room.GameMode == _mode && (!session.UsesFullOptions ||
            (_revision > 0 && _revision == session.RulesRevision && _options != null && _options == session.MatchOptions &&
             session.Slots.Any(s => s.State == SlotState.Human && s.IsLocalPlayer) &&
             _seats.SequenceEqual(Describe(session.Slots))));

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
        var modeDef = map.GetMode(room.GameMode);
        bool isCoop = modeDef?.IsCoop == true;
        int coopHouses = isCoop ? modeDef!.AllyHouses.Count + modeDef.EnemyHouses.Count : 0;
        var humans = ini.GetInt("Settings", "PlayerCount");
        var bots = ini.GetInt("Settings", "AIPlayers", -1);
        if (humans < 1 || bots < coopHouses)
            throw new InvalidOperationException("开局人数无效，请等待房主重新开始。");
        long totalHouses = (long)humans + bots;
        if (totalHouses > SpawnIniBuilder.MaxPlayers)
            throw new InvalidOperationException($"参战者与合作电脑合计不能超过 {SpawnIniBuilder.MaxPlayers} 个席位。");
        long playerSeatCount = totalHouses - coopHouses;
        if (modeDef?.HumanPlayersOnly == true && bots > coopHouses)
            throw new InvalidOperationException("当前模式或地图仅允许人类玩家参战，请房主移除电脑席位。");
        CheckRoomSize(room, playerSeatCount);
        int observers = 0;
        var positions = new List<int>();
        for (int i = 1; i <= playerSeatCount; i++)
        {
            var value = ini.GetValue("SpawnLocations", $"Multi{i}");
            if (ini.GetBool("IsSpectator", $"Multi{i}"))
            {
                if (isCoop)
                    throw new InvalidOperationException("合作任务不支持观察者模式。");
                // XNA puts all human houses first, followed by AI houses.
                if (i > humans || value != "90")
                    throw new InvalidOperationException("观察者席位无效，请房主重新设置。");
                observers++;
                continue;
            }
            if (string.IsNullOrEmpty(value)) continue;
            if (!int.TryParse(value, out int start) || start is < 0 or >= SpawnIniBuilder.MaxPlayers)
                throw new InvalidOperationException("出生点无效，请房主重新选择。");
            positions.Add(start + 1);
        }
        CheckMapSize(map, playerSeatCount - observers, isCoop);
        CheckStarts(map, positions);
    }

    public static void CheckCapacity(MultiplayerRoomInfo room, GameMapInfo map, IReadOnlyList<PlayerSlot> slots)
    {
        var modeDef = map.GetMode(room.GameMode);
        bool isCoop = modeDef?.IsCoop == true;
        int coopHouses = isCoop ? modeDef!.AllyHouses.Count + modeDef.EnemyHouses.Count : 0;
        var active = slots.Where(s => s.State is SlotState.Human or SlotState.Bot).ToList();
        if (active.Count + coopHouses > SpawnIniBuilder.MaxPlayers)
            throw new InvalidOperationException($"参战者与合作电脑合计不能超过 {SpawnIniBuilder.MaxPlayers} 个席位。");
        var gameOptions = map.GameOptions ?? FactionCatalog.Load((IniDocument?)null, map.IsLightCone);
        var disallowedColorIds = new HashSet<int>();
        if (modeDef != null)
        {
            foreach (int pos in modeDef.DisallowedPlayerColors)
                if (pos >= 0 && pos < gameOptions.Colors.Count)
                    disallowedColorIds.Add(gameOptions.Colors[pos].Index);
        }
        int uniqueAllowedColors = gameOptions.Colors.Select(c => c.Index).Where(idx => !disallowedColorIds.Contains(idx)).Distinct().Count();
        if (uniqueAllowedColors < active.Count)
            throw new InvalidOperationException("当前模式或地图的可用颜色数量不足，无法为所有席位分配不重复的颜色。");
        CheckRoomSize(room, active.Count);
        if (modeDef?.HumanPlayersOnly == true && active.Any(s => s.State == SlotState.Bot))
            throw new InvalidOperationException("当前模式或地图仅允许人类玩家参战，请移除电脑席位。");
        if (active.Any(s => s.State == SlotState.Bot && IsObserver(s)))
            throw new InvalidOperationException("电脑不能设为观察者。");
        if (isCoop && active.Any(IsObserver))
            throw new InvalidOperationException("合作任务不支持观察者模式。");
        var playing = active.Where(s => !IsObserver(s)).ToArray();
        CheckMapSize(map, playing.Length, isCoop);
        if (!isCoop && modeDef?.ForceNoTeams != true && playing[0].Team != PlayerTeam.None &&
            playing.All(s => s.Team == playing[0].Team))
            throw new InvalidOperationException("请设置至少两名互相敌对的参战者（含电脑）。");
        CheckStarts(map, playing.Select(s => s.SpawnLocation).Where(i => i != 0));
    }

    private static bool IsObserver(PlayerSlot slot) =>
        string.Equals(slot.FactionId, "observer", StringComparison.OrdinalIgnoreCase);

    private static void CheckStarts(GameMapInfo map, IEnumerable<int> starts)
    {
        var remaining = map.SpawnPoints.Select(p => p.Index).ToHashSet();
        if (starts.Any(i => i is < 1 or > SpawnIniBuilder.MaxPlayers || !remaining.Remove(i)))
            throw new InvalidOperationException("出生点重复或不可用，请房主重新选择。");
    }

    private static void CheckRoomSize(MultiplayerRoomInfo room, long count)
    {
        int limit = Math.Min(SpawnIniBuilder.MaxPlayers, room.MaxPlayers);
        if (count > limit)
            throw new InvalidOperationException($"当前房间最多允许 {limit} 个席位（含电脑和观察者）。");
    }

    private static void CheckMapSize(GameMapInfo map, long count, bool isCoop = false)
    {
        int minimum = Math.Max(isCoop ? 1 : 2, map.MinPlayers);
        if (count < minimum)
            throw new InvalidOperationException($"当前地图至少需要 {minimum} 人参战（含电脑，不含观察者）。");
        var limit = map.MaxPlayers;
        if (map.SpawnPoints.Count > 0) limit = Math.Min(limit, map.SpawnPoints.Count);
        if (count > limit)
            throw new InvalidOperationException($"当前地图最多允许 {limit} 人参战（含电脑，不含观察者）。");
    }
}
