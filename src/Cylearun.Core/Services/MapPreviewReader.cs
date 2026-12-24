using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using lzo.net;

namespace Cylearun.Core.Services;

internal static class MapPreviewReader
{
    // Westwood PreviewPack contains length-prefixed LZO blocks of RGB24 pixels.
    // A missing or damaged optional preview must not remove a playable map.
    public static MapPreview? Read(IniDocument map)
    {
        var size = map.GetValue("Preview", "Size").Split(',');
        var pack = map.GetSection("PreviewPack");
        if (pack == null || size.Length != 4 ||
            !int.TryParse(size[2], out int width) || !int.TryParse(size[3], out int height) ||
            width is < 1 or > 2048 || height is < 1 or > 2048 || width * height > 1_048_576)
            return null;

        var encoded = new StringBuilder();
        for (int i = 1; i <= pack.Entries.Count; i++)
        {
            if (!pack.TryGet(i.ToString(), out var part) || part.Length > 5_000_000 - encoded.Length) return null;
            encoded.Append(part);
        }
        try
        {
            var bytes = Convert.FromBase64String(encoded.ToString());
            var rgb = new byte[width * height * 3];
            int cursor = 0, written = 0;
            while (cursor < bytes.Length)
            {
                if (bytes.Length - cursor < 4) return null;
                int packed = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(cursor));
                int unpacked = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(cursor + 2));
                cursor += 4;
                if (packed < 4 || packed > bytes.Length - cursor || unpacked == 0 || unpacked > rgb.Length - written ||
                    bytes[cursor + packed - 3] != 17 || bytes[cursor + packed - 2] != 0 ||
                    bytes[cursor + packed - 1] != 0)
                    return null;
                // lzo.net 0.0.6 treats an initial literal-only run as a back-reference.
                if (bytes[cursor] > 17)
                {
                    if (bytes[cursor] - 17 != unpacked || packed != unpacked + 4) return null;
                    Array.Copy(bytes, cursor + 1, rgb, written, unpacked);
                    cursor += packed;
                    written += unpacked;
                    continue;
                }
                if (bytes[cursor] is 16 or 17) return null;
                using var input = new MemoryStream(bytes, cursor, packed, writable: false);
                using var stream = new LzoStream(input, CompressionMode.Decompress);
                int end = written + unpacked;
                while (written < end)
                {
                    int read = stream.Read(rgb, written, end - written);
                    if (read == 0) return null;
                    written += read;
                }
                cursor += packed;
            }
            return written == rgb.Length ? new MapPreview(width, height, rgb) : null;
        }
        catch (Exception e) when (e is FormatException or IOException or InvalidDataException or
                                  ArgumentException or IndexOutOfRangeException or InvalidOperationException)
        {
            return null;
        }
    }
}
