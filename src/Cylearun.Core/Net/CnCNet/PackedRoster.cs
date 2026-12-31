using Cylearun.Core.Models;
using MessagePack;
using static Cylearun.Core.Net.CnCNet.CnCNetLobbyCoordinator;

namespace Cylearun.Core.Net.CnCNet;

// Optional R2 encoding for a long IRC notice. Each occupied seat keeps all engine
// inputs plus its IRC nickname or bot style. Clan and title are presentation only.
[MessagePackObject]
public sealed class PackedRoster
{
    // Stable wire identifiers, independent of the CY and LC engine side indices.
    private static readonly string[] Factions =
    {
        "random", "observer", "allied", "soviet", "yuri", "echo", "russian", "isaiah",
        "fue", "ranger", "pioneer", "republic", "gemoor"
    };

    private const int ExtendedSentinel = 0x0f;

    [Key(0)] public byte[] Seats { get; set; } = Array.Empty<byte>();
    [Key(1)] public string[] Names { get; set; } = Array.Empty<string>();
    [Key(2)] public int?[]? ExtendedFactions { get; set; }
    [Key(3)] public int?[]? ExtendedColors { get; set; }

    internal static PackedRoster Pack(CympSeat[] slots, GameOptionsCatalog catalog)
    {
        var seats = new byte[3 * slots.Length];
        var names = new string[slots.Length];
        int?[]? extendedFactions = null;
        int?[]? extendedColors = null;
        for (int i = 0; i < slots.Length; i++)
        {
            var s = slots[i];
            if (Factions.Length >= ExtendedSentinel || string.IsNullOrWhiteSpace(s.F) ||
                s.F.Any(char.IsControl) || s.Blocker > RoomReadyBlocker.TunnelUnavailable ||
                s.S is < 0 or > 2 || s.D is < 0 or > 2 || s.T is < 0 or > 4 ||
                s.P is < 0 or > 8 || s.C < -1)
                throw new InvalidOperationException("席位选项无效，请重新选择。");
            int faction = Array.IndexOf(Factions, s.F);
            if (faction < 0)
            {
                if (!catalog.TryEncodeOrdinal(s.F, out int ordinal))
                    throw new InvalidOperationException("席位阵营在当前游戏配置中无效，请重新选择。");
                faction = ExtendedSentinel;
                extendedFactions ??= new int?[slots.Length];
                extendedFactions[i] = ordinal;
            }
            int colorCode = s.C < YrColorPalette.Colors.Count ? s.C + 1 : ExtendedSentinel;
            if (colorCode == ExtendedSentinel)
            {
                extendedColors ??= new int?[slots.Length];
                extendedColors[i] = s.C;
            }
            seats[3 * i] = (byte)(s.S | (s.R ? 4 : 0) | (s.T << 3) | (s.D << 6));
            seats[3 * i + 1] = (byte)(colorCode | (s.P << 4));
            seats[3 * i + 2] = (byte)(((int)s.Blocker << 4) | (faction & 0x0f));
            names[i] = s.S == (int)SlotState.Bot ? s.B : s.N;
        }
        return new PackedRoster
        {
            Seats = seats,
            Names = names,
            ExtendedFactions = extendedFactions,
            ExtendedColors = extendedColors
        };
    }

    internal CympSeat[] Unpack(GameOptionsCatalog catalog)
    {
        if (Names.Length > 8 || Seats.Length != 3 * Names.Length ||
            (ExtendedFactions != null && ExtendedFactions.Length != Names.Length) ||
            (ExtendedColors != null && ExtendedColors.Length != Names.Length))
            throw new InvalidDataException("席位数量无效。");
        var result = new CympSeat[Names.Length];
        for (int i = 0; i < Names.Length; i++)
        {
            int seat = Seats[3 * i], location = Seats[3 * i + 1], status = Seats[3 * i + 2];
            int faction = status & 0x0f;
            var blocker = (RoomReadyBlocker)(status >> 4);
            if (Factions.Length >= ExtendedSentinel || blocker > RoomReadyBlocker.TunnelUnavailable)
                throw new InvalidDataException("阵营或准备状态无效。");
            string factionId;
            if (faction == ExtendedSentinel)
            {
                int? ordinal = ExtendedFactions?[i];
                if (ordinal == null)
                    throw new InvalidDataException("阵营或准备状态无效。");
                factionId = catalog.DecodeOrdinal(ordinal.Value);
            }
            else if (faction < Factions.Length)
            {
                factionId = Factions[faction];
            }
            else
            {
                throw new InvalidDataException("阵营或准备状态无效。");
            }

            int colorCode = location & 15;
            int colorIndex;
            if (colorCode == ExtendedSentinel)
            {
                int? extColor = ExtendedColors?[i];
                if (extColor is not >= 14)
                    throw new InvalidDataException("席位颜色无效。");
                colorIndex = extColor.Value;
            }
            else
            {
                colorIndex = colorCode - 1;
            }

            bool bot = (seat & 3) == (int)SlotState.Bot;
            result[i] = new CympSeat
            {
                S = seat & 3, R = (seat & 4) != 0, T = (seat >> 3) & 7, D = seat >> 6,
                C = colorIndex, P = location >> 4, F = factionId, Blocker = blocker,
                N = bot ? "" : Names[i], B = bot ? Names[i] : BotCombatStyles.All[0]
            };
        }
        return result;
    }
}
