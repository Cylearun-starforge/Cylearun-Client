using System.Security.Cryptography;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

/// <summary>
/// Holds the verified map open for reading through the engine handoff. On Windows
/// other readers can copy it, but a writer cannot replace it after verification.
/// </summary>
public sealed class RoomMapFile : IDisposable
{
    private readonly FileStream _file;
    public GameMapInfo Map { get; }
    public string Sha1 { get; }

    private RoomMapFile(GameMapInfo map)
    {
        Map = map;
        _file = File.OpenRead(map.FilePath);
        try
        {
            if (_file.Length == 0) throw new IOException("地图文件为空。");
            using var hash = SHA1.Create();
            Sha1 = Convert.ToHexString(hash.ComputeHash(_file)).ToLowerInvariant();
        }
        catch
        {
            _file.Dispose();
            throw;
        }
    }

    public static RoomMapFile OpenSelected(IEnumerable<GameMapInfo> catalog, GameMapInfo? selected)
    {
        if (selected == null || !catalog.Contains(selected))
            throw new InvalidOperationException("请选择本机游戏目录中的联机地图。");
        return TryOpen(selected) ?? throw new InvalidOperationException("无法读取所选地图，请检查游戏文件。");
    }

    public static RoomMapFile OpenForRoom(IEnumerable<GameMapInfo> catalog, MultiplayerRoomInfo room)
    {
        if (string.IsNullOrWhiteSpace(room.MapName) || room.MapSha1 is not { Length: 40 } ||
            !room.MapSha1.All(Uri.IsHexDigit))
            throw new InvalidOperationException("尚未收到房主的地图校验信息，请等待房间同步。");

        bool different = false;
        foreach (var map in catalog)
        {
            if (map.DisplayName != room.MapName) continue;
            var file = TryOpen(map);
            if (file == null) continue;
            if (file.Sha1.Equals(room.MapSha1, StringComparison.OrdinalIgnoreCase)) return file;
            different = true;
            file.Dispose();
        }
        throw new InvalidOperationException(different
            ? "本机地图与房间地图内容不一致，请检查游戏版本。"
            : "本机缺少房间地图或无法读取，请检查游戏文件。");
    }

    public static RoomMapFile OpenForLaunch(IEnumerable<GameMapInfo> catalog,
        MultiplayerRoomInfo current, MultiplayerRoomInfo launch, string iniMapName)
    {
        if (current.ChannelName != launch.ChannelName || current.MapName != launch.MapName ||
            iniMapName != launch.MapName || !string.Equals(current.MapSha1, launch.MapSha1, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("房间地图已变更，请等待房主重新开始。");
        return OpenForRoom(catalog, launch);
    }

    private static RoomMapFile? TryOpen(GameMapInfo map)
    {
        if (!File.Exists(map.FilePath)) return null;
        try { return new RoomMapFile(map); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Dispose() => _file.Dispose();
}
