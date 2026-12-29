using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Cylearun.Core.Models;

namespace Cylearun.Core.Net.CnCNet;

public static class CnCNetProtocol
{
    public const string ProtocolRevision = "B";
    // R2 with per-seat blockers is incompatible with revision B clients.
    internal static string RevisionFor(string version) =>
        version == RoomVersion(false, true) || version == RoomVersion(true, true) ? "C" : ProtocolRevision;

    public const string DefaultGameId = "yr";
    public const string DefaultGameVersion = "8.37";
    // Identical maps can target different faction indices, palettes and random pools.
    public static string RoomVersion(bool lightCone, bool fullOptions = false) =>
        (lightCone ? "LC-0.9.01.06" : DefaultGameVersion) + (fullOptions ? "-R2" : "");

    public static bool SupportsRoomVersion(string version, bool lightCone) =>
        version == RoomVersion(lightCone) || version == RoomVersion(lightCone, true);
    public const string MasterTunnelListUrl = "https://cncnet.org/master-list";
    public const string YrChatChannel = "#cncnet-yr";
    public const string YrChatChannelKey = "ra1-derp";
    public const string YrGamesChannel = "#cncnet-yr-games";
    public const string CylearunChannel = "#cylearun";
    public const string CylearunGamesChannel = "#cylearun-games";
    public static readonly (string Host, int[] Ports)[] DefaultIrcServers =
    {
        ("irc.gamesurge.net", new[] { 6667, 6660, 6666, 6668, 6669 }),
        ("irc.cncnet.org", new[] { 6667, 6660, 6666, 6668 })
    };

    internal static bool IsPublicIrcHost(string asciiHost) => DefaultIrcServers.Any(s =>
        s.Host.Equals(asciiHost.TrimEnd('.'), StringComparison.OrdinalIgnoreCase));

    private static byte[] Hash(string input) => SHA1.HashData(Encoding.ASCII.GetBytes(input));
    public static string CalculateSha1HexLower(string asciiInput) => Convert.ToHexString(Hash(asciiInput)).ToLowerInvariant();
    public static string DeriveDefaultChannelKey(string channelName) => CalculateSha1HexLower(channelName)[..10];

    public static uint CalculateV3PlayerId(string nickname)
    {
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(Hash(nickname.ToLowerInvariant()));
        return id == 0 ? 1 : id;
    }

    public static string SanitizeIrcNickname(string displayUsername, string? preferredAsciiNick = null)
    {
        string source = string.IsNullOrWhiteSpace(preferredAsciiNick) ? displayUsername ?? "" : preferredAsciiNick;
        string nick = new(source.Where(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
            || "_-[]{}^|".Contains(c)).Take(15).ToArray());
        if (nick.Length < 3)
            return "CY_" + CalculateSha1HexLower((displayUsername ?? "user") + "|" + Environment.MachineName)[..8];
        if (char.IsDigit(nick[0]) || nick[0] == '-') nick = "CY_" + nick;
        return nick[..Math.Min(15, nick.Length)];
    }

    public static string GenerateGameChannelName(Random? rng = null, bool officialYr = false)
    {
        string prefix = officialYr ? "#cncnet-yr-game" : "#cy-game";
        return $"{prefix}{(rng ?? Random.Shared).Next(1000000, 9999999)}";
    }

    public static bool IsValidGameRoomChannelName(string channelName) =>
        channelName is { Length: > 5 } && channelName[0] == '#' &&
        !channelName.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == ',');

    public static bool TryParseCtcpGame(string senderNick, string ctcpMessage,
        IReadOnlyDictionary<string, CnCNetTunnelInfo>? tunnelsByEndpoint,
        out MultiplayerRoomInfo? room, out bool isClosed)
    {
        room = null;
        isClosed = false;
        if (!ctcpMessage.StartsWith("GAME ", StringComparison.Ordinal)) return false;
        var p = ctcpMessage[5..].Split(';');
        if (p.Length != 15 || p[0] != RevisionFor(p[1]) || !int.TryParse(p[2], out int max)
            || max is < 1 or > 8 || !IsValidGameRoomChannelName(p[3])
            || p[5].Length != 5 || p[5].Any(c => c != '0' && c != '1')) return false;

        var names = p[6].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        isClosed = p[5][2] == '1';
        room = new MultiplayerRoomInfo
        {
            RoomId = p[3], ChannelName = p[3], HostName = senderNick, RoomName = p[4],
            GameVersion = p[1], MaxPlayers = max, CurrentPlayers = names.Length, PlayerNames = names,
            IsLocked = p[5][0] == '1', HasPassword = p[5][1] == '1',
            IsLoadedGame = p[5][3] == '1', IsLadder = p[5][4] == '1',
            MapName = p[7], GameMode = p[8], TunnelAddress = p[9], IsDynamicTunnel = p[9] == "[DYN]",
            SkillLevel = int.TryParse(p[11], out int skill) ? skill : 0, MapSha1 = p[12],
            Difficulty = int.TryParse(p[14], out int difficulty) ? difficulty : -1
        };
        ResolveTunnel(room, tunnelsByEndpoint);
        return true;
    }

    internal static void ResolveTunnel(MultiplayerRoomInfo room, IReadOnlyDictionary<string, CnCNetTunnelInfo>? tunnels)
    {
        var tunnel = room.IsDynamicTunnel
            ? tunnels?.Values.Where(t => t.Version == 3 && !t.RequiresPassword && t.PingMs > 0).MinBy(t => t.PingMs)
            : tunnels?.GetValueOrDefault(room.TunnelAddress);
        room.PingMs = tunnel?.PingMs ?? -1;
        room.TunnelName = tunnel?.Name ?? "";
    }

    public static string BuildCtcpGame(string gameVersion, int maxPlayers, string channelName, string displayName,
        bool locked, bool hasPassword, bool isClosed, IEnumerable<string> playerNames, string mapName,
        string gameMode, string tunnelAddressOrDyn, int skillLevel = 0, string mapSha1 = "", string packedOptions = "",
        int difficulty = -1, bool isLoadedGame = false, bool isLadder = false)
    {
        var flags = string.Concat(new[] { locked, hasPassword, isClosed, isLoadedGame, isLadder }.Select(b => b ? "1" : "0"));
        var fields = new[] { RevisionFor(gameVersion), gameVersion, maxPlayers.ToString(), channelName, displayName,
            flags, string.Join(",", playerNames), mapName, gameMode, tunnelAddressOrDyn, "0",
            skillLevel.ToString(), mapSha1, packedOptions, difficulty.ToString() };
        return "GAME " + string.Join(";", fields.Select(f => f.Replace(';', ' ')));
    }
}
