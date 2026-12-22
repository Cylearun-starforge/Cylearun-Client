using MessagePack;
using Tomlyn;

namespace Cylearun.Core.Configuration;

/// <summary>
/// Data-driven MOD package manifest authored in TOML (mod.toml) and optionally compiled
/// into compact LZ4-compressed MessagePack (mod.cybin) for fast startup and harder inspection.
/// </summary>
[MessagePackObject]
public sealed class ModManifest
{
    [Key(0)] public string Id { get; set; } = string.Empty;
    [Key(1)] public string NameZh { get; set; } = string.Empty;
    [Key(2)] public string NameEn { get; set; } = string.Empty;
    [Key(3)] public string Version { get; set; } = "0.1.0";
    [Key(4)] public string ExecutableName { get; set; } = "Syringe.exe";
    [Key(5)] public string LaunchArguments { get; set; } = "\"gamemd.exe\" -SPAWN";
    [Key(6)] public string LobbyChannel { get; set; } = "#cylearun";
    [Key(7)] public string AccentHex { get; set; } = "#39BEF1";
    [Key(8)] public string Description { get; set; } = string.Empty;
    [Key(9)] public List<string> FactionIds { get; set; } = new();
    [Key(10)] public Dictionary<string, string> ForcedSpawnOptions { get; set; } = new();
}

/// <summary>
/// High-performance codec converting human-readable TOML manifests to/from MessagePack+LZ4 binaries.
/// Works natively on .NET 6.0 (Windows 7 SP1 through Windows 11).
/// </summary>
public static class ModManifestCodec
{
    private static readonly MessagePackSerializerOptions BinaryOptions =
        MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray);

    private static readonly TomlModelOptions TomlOptions = new()
    {
        ConvertPropertyName = name => name
    };

    public static ModManifest FromToml(string tomlText)
    {
        if (string.IsNullOrWhiteSpace(tomlText))
            throw new ArgumentException("TOML content must not be empty.", nameof(tomlText));

        var manifest = Toml.ToModel<ModManifest>(tomlText, options: TomlOptions);
        manifest.FactionIds ??= new List<string>();
        manifest.ForcedSpawnOptions ??= new Dictionary<string, string>();
        return manifest;
    }

    public static string ToToml(ModManifest manifest)
    {
        if (manifest == null) throw new ArgumentNullException(nameof(manifest));
        return Toml.FromModel(manifest, options: TomlOptions);
    }

    public static byte[] ToCompressedBinary(ModManifest manifest)
    {
        if (manifest == null) throw new ArgumentNullException(nameof(manifest));
        return MessagePackSerializer.Serialize(manifest, BinaryOptions);
    }

    public static ModManifest FromCompressedBinary(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty)
            throw new InvalidDataException("Binary manifest payload is empty.");

        var manifest = MessagePackSerializer.Deserialize<ModManifest>(data, BinaryOptions);
        manifest.FactionIds ??= new List<string>();
        manifest.ForcedSpawnOptions ??= new Dictionary<string, string>();
        return manifest;
    }
}
