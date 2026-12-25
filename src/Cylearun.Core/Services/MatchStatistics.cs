using System.Security.Cryptography;
using Cylearun.Core.Ini;

namespace Cylearun.Core.Services;

// Capture identity and the previous packet before starting Syringe. The spawner
// may not write statistics at all, and local engine names can be ASCII aliases.
internal sealed class MatchStatistics
{
    private sealed record Stamp(DateTime ModifiedUtc, long Length, string Hash);
    private readonly string _path;
    private readonly string _localName;
    private readonly bool _singlePlayer;
    private readonly Stamp? _baseline;

    public MatchStatistics(string gameDirectory, IniDocument spawn)
    {
        _path = Path.Combine(gameDirectory, "stats.dmp");
        _localName = spawn.GetValue("Settings", "Name");
        _singlePlayer = spawn.GetInt("Settings", "PlayerCount") == 1 && !spawn.IsNetworkMatch;
        if (!spawn.GetBool("Settings", "IsSpectator")) _baseline = Capture(out _);
    }

    public string Result()
    {
        // A touched file or a byte-identical rewrite cannot prove a new result.
        // A changed packet may still have the old timestamp on coarse filesystems.
        if (_baseline == null || Capture(out var packet) is not { } current ||
            current.Length < 0 || current.ModifiedUtc < _baseline.ModifiedUtc || current.Hash == _baseline.Hash)
            return "完赛";
        return StatsDump.ResolveResult(packet, _localName, _singlePlayer);
    }

    private Stamp? Capture(out byte[] packet)
    {
        packet = Array.Empty<byte>();
        try
        {
            using var reader = new BinaryReader(File.OpenRead(_path));
            long length = reader.BaseStream.Length;
            var modified = File.GetLastWriteTimeUtc(_path);
            // PacketClass stores its size in a 16-bit field.
            if (length > ushort.MaxValue) return new(modified, length, "");
            packet = reader.ReadBytes((int)length);
            if (packet.Length != length) return null;
            return new(modified, length, Convert.ToHexString(SHA256.HashData(packet)));
        }
        catch (FileNotFoundException)
        {
            return new(default, -1, "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable baseline cannot establish that a later packet is fresh.
            return null;
        }
    }
}
