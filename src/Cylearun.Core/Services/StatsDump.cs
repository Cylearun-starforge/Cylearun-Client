using System.Buffers.Binary;
using System.Text;

namespace Cylearun.Core.Services;

public static class StatsDump
{
    public static string ResolveResult(ReadOnlySpan<byte> packet, string localName, bool singlePlayer)
    {
        if (packet.Length < 4 || BinaryPrimitives.ReadUInt16BigEndian(packet) != packet.Length)
            return "完赛";

        var names = new string?[8];
        var completions = new int?[8];
        packet = packet[4..]; // PacketClass size and packet ID
        while (!packet.IsEmpty)
        {
            if (packet.Length < 8) return "完赛";
            var tag = Encoding.ASCII.GetString(packet[..4]);
            var type = BinaryPrimitives.ReadUInt16BigEndian(packet[4..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
            var padded = (length + 3) & ~3;
            if (packet.Length < 8 + padded) return "完赛";
            foreach (var pad in packet.Slice(8 + length, padded - length))
                if (pad != 0) return "完赛";
            var value = packet.Slice(8, length);
            packet = packet[(8 + padded)..];

            var slot = tag[3] - '0';
            if (slot is < 0 or > 7) continue;
            if (tag.StartsWith("NAM", StringComparison.Ordinal))
            {
                if (names[slot] != null || type != 7 || length == 0 || value.IndexOf((byte)0) != length - 1)
                    return "完赛";
                names[slot] = Encoding.Latin1.GetString(value[..^1]);
            }
            else if (tag.StartsWith("CMP", StringComparison.Ordinal))
            {
                if (completions[slot] != null) return "完赛";
                completions[slot] = (type, length) switch
                {
                    (3 or 4, 2) => BinaryPrimitives.ReadUInt16BigEndian(value),
                    (5 or 6, 4) => BinaryPrimitives.ReadInt32BigEndian(value),
                    _ => null
                };
                if (completions[slot] == null) return "完赛";
            }
        }

        int localSlot = -1;
        for (int i = 0; i < names.Length; i++)
        {
            var name = names[i];
            if (string.IsNullOrWhiteSpace(name) || name.Equals("Special", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Neutral", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Computer", StringComparison.OrdinalIgnoreCase)) continue;
            bool matches = name.Equals("<human player>", StringComparison.OrdinalIgnoreCase)
                ? singlePlayer : name.Equals(localName, StringComparison.OrdinalIgnoreCase);
            if (!matches) continue;
            if (localSlot >= 0) return "完赛";
            localSlot = i;
        }
        return localSlot >= 0 ? Result(completions[localSlot] ?? 0) : "完赛";
    }

    private static string Result(int flags)
    {
        const int won = 0x0100, defeated = 0x0200, quit = 0x0010, disconnected = 0x0002;
        const int draw = 0x0040, incomplete = 0x0008;
        if ((flags & (draw | incomplete)) != 0) return "完赛";
        if ((flags & won) != 0) return (flags & defeated) == 0 ? "胜利" : "完赛";
        return (flags & (defeated | quit | disconnected)) != 0 ? "失败" : "完赛";
    }
}
