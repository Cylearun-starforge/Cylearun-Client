using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MessagePack;

namespace Cylearun.Core.Security;

/// <summary>
/// Encrypted, integrity-verified virtual asset &amp; config container (.cypak).
/// Uses PBKDF2-SHA256 + AES-256-CBC + HMAC-SHA256 (Encrypt-then-MAC) with Deflate compression
/// and MessagePack index serialization so it runs natively on Windows 7 SP1 through Windows 11
/// without CNG AES-GCM platform exceptions.
/// </summary>
public sealed class CyPackArchive
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("CYPK");
    private const byte FormatVersion = 1;
    private const int SaltSize = 16;
    private const int IvSize = 16;
    private const int HmacSize = 32;
    private const int KeyIterations = 100_000;
    private const int HeaderSize = 4 + 1 + SaltSize + IvSize; // 37 bytes

    private static readonly MessagePackSerializerOptions IndexOptions =
        MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray);

    private readonly Dictionary<string, byte[]> _entries;

    private CyPackArchive(Dictionary<string, byte[]> entries)
    {
        _entries = entries;
    }

    public IReadOnlyCollection<string> EntryNames => _entries.Keys;

    public bool TryGetEntry(string relativePath, out byte[] bytes)
    {
        var key = NormalizeKey(relativePath);
        if (_entries.TryGetValue(key, out var found))
        {
            bytes = found;
            return true;
        }
        bytes = Array.Empty<byte>();
        return false;
    }

    public static byte[] Pack(IReadOnlyDictionary<string, byte[]> entries, string passphrase)
    {
        if (entries == null) throw new ArgumentNullException(nameof(entries));
        if (string.IsNullOrEmpty(passphrase))
            throw new ArgumentException("Passphrase must not be empty.", nameof(passphrase));

        var normalized = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in entries)
            normalized[NormalizeKey(kv.Key)] = kv.Value;

        var rawIndex = MessagePackSerializer.Serialize(normalized, IndexOptions);
        var compressed = CompressDeflate(rawIndex);

        var salt = new byte[SaltSize];
        var iv = new byte[IvSize];
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(iv);

        DeriveKeys(passphrase, salt, out var encKey, out var macKey);

        byte[] ciphertext;
        using (var aes = Aes.Create())
        {
            aes.KeySize = 256;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = encKey;
            aes.IV = iv;
            using var encryptor = aes.CreateEncryptor();
            ciphertext = encryptor.TransformFinalBlock(compressed, 0, compressed.Length);
        }

        // Format: [Magic 4][Version 1][Salt 16][IV 16][CiphertextLen 4 LE][Ciphertext N][HMAC-SHA256 32]
        int payloadLen = HeaderSize + 4 + ciphertext.Length;
        var output = new byte[payloadLen + HmacSize];
        Magic.CopyTo(output, 0);
        output[4] = FormatVersion;
        Buffer.BlockCopy(salt, 0, output, 5, SaltSize);
        Buffer.BlockCopy(iv, 0, output, 5 + SaltSize, IvSize);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(HeaderSize, 4), ciphertext.Length);
        Buffer.BlockCopy(ciphertext, 0, output, HeaderSize + 4, ciphertext.Length);

        using (var hmac = new HMACSHA256(macKey))
        {
            var tag = hmac.ComputeHash(output, 0, payloadLen);
            Buffer.BlockCopy(tag, 0, output, payloadLen, HmacSize);
        }

        return output;
    }

    public static void PackToFile(string outputPath, IReadOnlyDictionary<string, byte[]> entries, string passphrase)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllBytes(outputPath, Pack(entries, passphrase));
    }

    public static CyPackArchive Open(ReadOnlySpan<byte> archiveBytes, string passphrase) =>
        Open(archiveBytes, passphrase, IndexOptions);

    internal static CyPackArchive Open(ReadOnlySpan<byte> archiveBytes, string passphrase,
        MessagePackSerializerOptions indexOptions)
    {
        if (string.IsNullOrEmpty(passphrase))
            throw new ArgumentException("Passphrase must not be empty.", nameof(passphrase));

        if (archiveBytes.Length < HeaderSize + 4 + HmacSize)
            throw new InvalidDataException("Archive is truncated or malformed.");

        if (!archiveBytes[..4].SequenceEqual(Magic))
            throw new InvalidDataException("Invalid CYPK archive header.");

        if (archiveBytes[4] != FormatVersion)
            throw new NotSupportedException($"Unsupported CYPK version: {archiveBytes[4]}");

        var salt = archiveBytes.Slice(5, SaltSize).ToArray();
        var iv = archiveBytes.Slice(5 + SaltSize, IvSize).ToArray();
        int ciphertextLen = BinaryPrimitives.ReadInt32LittleEndian(archiveBytes.Slice(HeaderSize, 4));
        int expectedLen = HeaderSize + 4 + ciphertextLen + HmacSize;
        if (ciphertextLen < 0 || archiveBytes.Length != expectedLen)
            throw new InvalidDataException("Archive length does not match header metadata.");

        int signedLength = HeaderSize + 4 + ciphertextLen;
        DeriveKeys(passphrase, salt, out var encKey, out var macKey);

        var storedTag = archiveBytes.Slice(signedLength, HmacSize);
        byte[] computedTag;
        using (var hmac = new HMACSHA256(macKey))
        {
            computedTag = hmac.ComputeHash(archiveBytes[..signedLength].ToArray());
        }

        if (!CryptographicOperations.FixedTimeEquals(storedTag, computedTag))
            throw new CryptographicException("Archive integrity check failed (invalid passphrase or tampered data).");

        var ciphertext = archiveBytes.Slice(HeaderSize + 4, ciphertextLen).ToArray();
        byte[] compressed;
        using (var aes = Aes.Create())
        {
            aes.KeySize = 256;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = encKey;
            aes.IV = iv;
            using var decryptor = aes.CreateDecryptor();
            compressed = decryptor.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
        }

        var rawIndex = DecompressDeflate(compressed, indexOptions.Security.MaximumDecompressedSize);
        var entries = MessagePackSerializer.Deserialize<Dictionary<string, byte[]>>(rawIndex, indexOptions);
        var caseInsensitive = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in entries)
            caseInsensitive[NormalizeKey(kv.Key)] = kv.Value;

        return new CyPackArchive(caseInsensitive);
    }

    public static CyPackArchive OpenFile(string path, string passphrase) =>
        Open(File.ReadAllBytes(path), passphrase);

    public static string NormalizeKey(string path) =>
        path.Replace('\\', '/').Trim().TrimStart('/');

    private static void DeriveKeys(string passphrase, byte[] salt, out byte[] encKey, out byte[] macKey)
    {
        using var kdf = new Rfc2898DeriveBytes(passphrase, salt, KeyIterations, HashAlgorithmName.SHA256);
        var keyMaterial = kdf.GetBytes(64);
        encKey = keyMaterial[..32];
        macKey = keyMaterial[32..64];
    }

    private static byte[] CompressDeflate(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(raw, 0, raw.Length);
        }
        return ms.ToArray();
    }

    private static ReadOnlyMemory<byte> DecompressDeflate(byte[] compressed, int limit)
    {
        using var input = new MemoryStream(compressed);
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        // MessagePack limits its own LZ4 expansion. Enforce the same budget on the outer stream.
        var buffer = new byte[81920];
        int read;
        while ((read = deflate.Read(buffer)) != 0)
        {
            if (read > limit - output.Length)
                throw new InvalidDataException("Expanded CYPK index exceeds the configured limit.");
            output.Write(buffer, 0, read);
        }
        return output.GetBuffer().AsMemory(0, (int)output.Length);
    }
}
