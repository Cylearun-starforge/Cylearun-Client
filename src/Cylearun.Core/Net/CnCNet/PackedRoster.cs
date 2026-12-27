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

    [Key(0)] public byte[] Seats { get; set; } = Array.Empty<byte>();
    [Key(1)] public string[] Names { get; set; } = Array.Empty<string>();

    internal static PackedRoster Pack(CympSeat[] slots)
    {
        var seats = new byte[3 * slots.Length];
        var names = new string[slots.Length];
        for (int i = 0; i < slots.Length; i++)
        {
            var s = slots[i];
            int faction = Array.IndexOf(Factions, s.F);
            if (Factions.Length > 16 || faction < 0 || s.Blocker > RoomReadyBlocker.TunnelUnavailable ||
                s.S is < 0 or > 2 || s.D is < 0 or > 2 || s.T is < 0 or > 4 ||
                s.P is < 0 or > 8 || s.C < -1 || s.C >= YrColorPalette.Colors.Count)
                throw new InvalidOperationException("席位选项无效，请重新选择。");
            seats[3 * i] = (byte)(s.S | (s.R ? 4 : 0) | (s.T << 3) | (s.D << 6));
            seats[3 * i + 1] = (byte)((s.C + 1) | (s.P << 4));
            seats[3 * i + 2] = (byte)(((int)s.Blocker << 4) | (faction & 0x0f));
            names[i] = s.S == (int)SlotState.Bot ? s.B : s.N;
        }
        return new PackedRoster { Seats = seats, Names = names };
    }

    internal CympSeat[] Unpack()
    {
        if (Names.Length > 8 || Seats.Length != 3 * Names.Length)
            throw new InvalidDataException("席位数量无效。");
        var result = new CympSeat[Names.Length];
        for (int i = 0; i < Names.Length; i++)
        {
            int seat = Seats[3 * i], location = Seats[3 * i + 1], status = Seats[3 * i + 2];
            int faction = status & 0x0f;
            var blocker = (RoomReadyBlocker)(status >> 4);
            if (Factions.Length > 16 || faction >= Factions.Length || blocker > RoomReadyBlocker.TunnelUnavailable)
                throw new InvalidDataException("阵营或准备状态无效。");
            bool bot = (seat & 3) == (int)SlotState.Bot;
            result[i] = new CympSeat
            {
                S = seat & 3, R = (seat & 4) != 0, T = (seat >> 3) & 7, D = seat >> 6,
                C = (location & 15) - 1, P = location >> 4, F = Factions[faction], Blocker = blocker,
                N = bot ? "" : Names[i], B = bot ? Names[i] : BotCombatStyles.All[0]
            };
        }
        return result;
    }
}
