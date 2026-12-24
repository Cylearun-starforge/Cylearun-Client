using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using System.Security.Cryptography;
using Tomlyn;

namespace Cylearun.Core.Services;

public static class MapIntelligenceFile
{
    private static readonly TomlModelOptions Options = new()
    {
        ConvertPropertyName = name => name,
        IgnoreMissingProperties = true
    };

    public static string ForMap(string mapPath) => Path.ChangeExtension(mapPath, ".intel.toml");

    public static MapIntelligenceEdit BeginEdit(GameMapInfo map)
    {
        var data = Read(map.FilePath, out var original);
        if (original == null) data.Author = map.WithIntelligence(data).Author;
        return new MapIntelligenceEdit(map, data, original);
    }

    internal static bool MatchesSource(Stream source, GameMapInfo map)
    {
        using var sha = SHA256.Create();
        return source.Length == map.SourceLength && sha.ComputeHash(source).AsSpan().SequenceEqual(map.SourceSha256);
    }

    public static GameMapInfo Refresh(GameMapInfo map)
    {
        using var source = File.OpenRead(map.FilePath);
        if (!MatchesSource(source, map))
            throw new InvalidDataException(map.IsOfficial ? "地图内容已改变，请重新打开客户端后选图。"
                : "地图内容已改变，请在非官方地图页刷新地图后重新选择。");
        return map.WithIntelligence(Load(map.FilePath));
    }

    public static MapIntelligence Load(string mapPath) => Read(mapPath, out _);

    internal static MapIntelligence Load(string mapPath, IniDocument map) => Read(mapPath, out _, map);

    private static MapIntelligence Read(string mapPath, out byte[]? bytes, IniDocument? map = null)
    {
        var path = ForMap(mapPath);
        bytes = null;
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            if (map == null && !File.Exists(mapPath)) return new MapIntelligence();
            var embedded = LightConeIntelligence.Read(map ?? IniDocument.LoadFile(mapPath,
                new[] { "Header", LightConeIntelligence.Section }));
            Validate(embedded);
            return embedded;
        }
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("请使用不超过 64 KB 的普通战场情报文件。");
        try
        {
            using var file = info.OpenRead();
            if (file.Length > 64 * 1024)
                throw new InvalidDataException("请使用不超过 64 KB 的普通战场情报文件。");
            using var input = new BinaryReader(file);
            bytes = input.ReadBytes((int)file.Length);
            using var reader = new StreamReader(new MemoryStream(bytes));
            var result = Toml.ToModel<MapIntelligence>(reader.ReadToEnd(), options: Options);
            Validate(result);
            return result;
        }
        catch (TomlException e)
        {
            throw new InvalidDataException("战场情报格式有误，原文件已保留。", e);
        }
    }

    public static void Save(string mapPath, MapIntelligence data)
    {
        Read(mapPath, out var original);
        Write(mapPath, data, original);
    }

    internal static byte[] Write(string mapPath, MapIntelligence data, byte[]? original)
    {
        if (!Path.GetExtension(mapPath).Equals(".map", StringComparison.OrdinalIgnoreCase) || !File.Exists(mapPath))
            throw new InvalidDataException("请先打开有效的 .map 地图。");
        return WriteFile(ForMap(mapPath), data, original);
    }

    internal static byte[] WriteFile(string path, MapIntelligence data, byte[]? original)
    {
        Validate(data);
        var bytes = System.Text.Encoding.UTF8.GetBytes(Toml.FromModel(data, options: Options));
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // Serialize editor windows. Windows cannot replace a destination with a live reader.
            using var guard = new FileStream(path + ".saving", FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            File.WriteAllBytes(temp, bytes);
            const string conflict = "情报文件已被其他程序更改。请先另存副本，再重新打开地图核对内容。";
            if (original == null)
            {
                if (File.Exists(path)) throw new InvalidDataException(conflict);
                File.Move(temp, path, overwrite: false);
            }
            else
            {
                if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException(conflict);
                using (var current = File.OpenRead(path))
                using (var reader = new BinaryReader(current))
                    if (current.Length != original.Length || !reader.ReadBytes(original.Length).AsSpan().SequenceEqual(original))
                        throw new InvalidDataException(conflict);
                File.Move(temp, path, overwrite: true);
            }
            return bytes;
        }
        finally { File.Delete(temp); }
    }

    private static void Validate(MapIntelligence data)
    {
        if (data.Author.Length > 48 || data.Briefing.Length > 600 || data.Landmarks.Count > 24)
            throw new InvalidDataException("作者限 48 字，说明限 600 字，标记最多 24 个。");
        foreach (var pin in data.Landmarks)
            if (string.IsNullOrWhiteSpace(pin.Label) || pin.Label.Length > 24 ||
                !(pin.X is >= 0 and <= 1 && pin.Y is >= 0 and <= 1))
                throw new InvalidDataException("请将标记放在地图内，并填写 1 至 24 字的名称。");
    }
}

public sealed class MapIntelligenceEdit
{
    private readonly GameMapInfo _map;
    private byte[]? _original;
    private (int Index, MapLandmark Point)? _removed;
    public MapIntelligence Data { get; }
    public bool CanRestore => _removed != null && Data.Landmarks.Count < 24;

    internal MapIntelligenceEdit(GameMapInfo map, MapIntelligence data, byte[]? original)
    {
        _map = map;
        Data = data;
        _original = original;
    }

    public void Move(int index, double x, double y)
    {
        if (!(x is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(x));
        if (!(y is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(y));
        var pin = Data.Landmarks[index];
        pin.X = x;
        pin.Y = y;
    }

    public void Remove(int index)
    {
        _removed = (index, Data.Landmarks[index]);
        Data.Landmarks.RemoveAt(index);
    }

    public int RestoreRemoved()
    {
        if (!CanRestore || _removed is not { } previous)
            throw new InvalidOperationException("无法恢复标记，请检查是否达到 24 个上限。");
        int index = Math.Min(previous.Index, Data.Landmarks.Count);
        Data.Landmarks.Insert(index, previous.Point);
        _removed = null;
        return index;
    }

    public void Save()
    {
        using var source = File.OpenRead(_map.FilePath);
        if (!MapIntelligenceFile.MatchesSource(source, _map))
            throw new InvalidDataException("地图已被替换。请先另存情报副本，再重新打开地图核对标记。");
        _original = MapIntelligenceFile.Write(_map.FilePath, Data, _original);
    }

    public void SaveCopy(string path)
    {
        string target = Path.GetFullPath(path);
        if (!target.EndsWith(".intel.toml", StringComparison.OrdinalIgnoreCase) || File.Exists(target) ||
            string.Equals(target, Path.GetFullPath(MapIntelligenceFile.ForMap(_map.FilePath)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请为情报副本选择一个新的 .intel.toml 文件名。");
        MapIntelligenceFile.WriteFile(target, Data, null);
    }
}
