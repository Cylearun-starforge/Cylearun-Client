using System.Security.Cryptography;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;

namespace Cylearun.Core.Services;

/// <summary>
/// Holds the verified map open for reading through the engine handoff. On Windows
/// other readers can copy it, but a writer cannot replace it after verification.
/// </summary>
public sealed class RoomMapFile : IDisposable
{
    private sealed class ChangedMapException : IOException { }
    private readonly FileStream _file;
    public GameMapInfo Map { get; }
    public string Sha1 { get; }
    public string PublicName => PublicNameOf(Map);

    // Custom DisplayName may be the private filename. Group same-title revisions
    // by the authored name, using the file digest only for unnamed maps. The
    // full SHA-1 still decides whether a candidate is safe to launch.
    internal static string PublicNameOf(GameMapInfo map)
    {
        if (map.IsOfficial) return map.DisplayName;
        var digest = map.AuthoredTitleSha256 ?? map.SourceSha256;
        return digest.Length == 32 ? $"自定义地图 {Convert.ToHexString(digest, 0, 4)}" : "自定义地图";
    }

    private RoomMapFile(GameMapInfo map)
    {
        Map = map;
        _file = File.OpenRead(map.FilePath);
        try
        {
            if (_file.Length == 0) throw new IOException("地图文件为空。");
            if (!map.IsOfficial)
            {
                // The host's SHA-1 cannot qualify a file that changed since custom-map validation.
                using var snapshot = SHA256.Create();
                if (_file.Length != map.SourceLength || !snapshot.ComputeHash(_file).AsSpan().SequenceEqual(map.SourceSha256))
                    throw new ChangedMapException();
                _file.Position = 0;
            }
            using var hash = SHA1.Create();
            Sha1 = Convert.ToHexString(hash.ComputeHash(_file)).ToLowerInvariant();
        }
        catch
        {
            _file.Dispose();
            throw;
        }
    }

    public static RoomMapFile OpenSelected(IEnumerable<GameMapInfo> catalog, GameMapInfo? selected, string? mode = null)
    {
        if (selected == null || !catalog.Contains(selected))
            throw new InvalidOperationException("请选择本机游戏目录中的联机地图。");
        if (!selected.IsOfficial && !IsRoomNameSafe(selected.DisplayName))
            throw new InvalidOperationException("联机地图名称不能包含分号或控制字符，请更名后刷新地图。");
        if (mode != null && !selected.SupportsMode(mode))
            throw new InvalidOperationException("地图不支持所选游戏模式，请重新选择地图。");
        return TryOpen(selected, out _) ?? throw new InvalidOperationException(selected.IsOfficial
            ? "无法读取所选地图，请检查游戏文件。"
            : "非官方地图已变更或无法读取，请刷新地图后重新选择。");
    }

    public static RoomMapFile OpenForRoom(IEnumerable<GameMapInfo> catalog, MultiplayerRoomInfo room)
    {
        if (string.IsNullOrWhiteSpace(room.MapName) || room.MapSha1 is not { Length: 40 } ||
            !room.MapSha1.All(Uri.IsHexDigit))
            throw new InvalidOperationException("尚未收到房主的地图校验信息，请等待房间同步。");

        return FindForRoom(catalog, room, out var blocker) ?? throw new InvalidOperationException(blocker switch
        {
            RoomReadyBlocker.RuleMismatch => "本机地图不支持房间所选游戏模式，请检查游戏版本。",
            RoomReadyBlocker.MapMismatch => "本机地图与房间地图内容不一致，请检查游戏版本。",
            _ => "本机找不到可用的房间地图。非官方地图需双方事先安装同一份文件至 Maps\\Custom。"
        });
    }

    internal static RoomMapFile? FindForRoom(IEnumerable<GameMapInfo> catalog, MultiplayerRoomInfo room,
        out RoomReadyBlocker blocker)
    {
        bool different = false, unsupportedMode = false;
        foreach (var map in catalog)
        {
            if (map.DisplayName != room.MapName && PublicNameOf(map) != room.MapName) continue;
            if (!map.IsOfficial && room.GameVersion != CnCNetProtocol.RoomVersion(map.IsLightCone, fullOptions: true))
                continue;
            var file = TryOpen(map, out var changed);
            different |= changed;
            if (file == null) continue;
            if (!file.Sha1.Equals(room.MapSha1, StringComparison.OrdinalIgnoreCase)) different = true;
            else if (!map.SupportsMode(room.GameMode)) unsupportedMode = true;
            else
            {
                blocker = RoomReadyBlocker.None;
                return file;
            }
            file.Dispose();
        }
        blocker = unsupportedMode ? RoomReadyBlocker.RuleMismatch :
            different ? RoomReadyBlocker.MapMismatch : RoomReadyBlocker.MissingMap;
        return null;
    }

    public static RoomMapFile OpenForLaunch(IEnumerable<GameMapInfo> catalog,
        MultiplayerRoomInfo current, MultiplayerRoomInfo launch, Ini.IniDocument spawn)
    {
        // UIGameMode can be translated and need not be unique. Only the local match
        // snapshot carries the stable catalog ID that was used to prepare this launch.
        if (!spawn.IsNetworkMatch || spawn.MatchRules is not { } match)
            throw new InvalidOperationException("缺少本局联机模式信息，请等待房主重新开始。");
        return OpenForLaunch(catalog, current, launch, spawn.GetValue("Settings", "MapName"), match.GameMode);
    }

    public static RoomMapFile OpenForLaunch(IEnumerable<GameMapInfo> catalog,
        MultiplayerRoomInfo current, MultiplayerRoomInfo launch, string iniMapName, string? iniMode = null)
    {
        if (current.ChannelName != launch.ChannelName || current.GameVersion != launch.GameVersion || current.MapName != launch.MapName ||
            !string.Equals(current.MapSha1, launch.MapSha1, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("房间地图已变更，请等待房主重新开始。");
        var mode = GameModeCatalog.CatalogId(launch.GameMode);
        if (GameModeCatalog.CatalogId(current.GameMode) != mode ||
            (iniMode != null && GameModeCatalog.CatalogId(iniMode) != mode))
            throw new InvalidOperationException("房间模式已变更，请等待房主重新开始。");
        // Spawn settings use this machine's title, which can differ from the public label.
        var file = OpenForRoom(catalog, launch);
        if (iniMapName == file.Map.DisplayName) return file;
        file.Dispose();
        throw new InvalidOperationException("房间地图已变更，请等待房主重新开始。");
    }

    // A map title occupies one semicolon-delimited field in CTCP GAME.
    private static bool IsRoomNameSafe(string title) =>
        !string.IsNullOrWhiteSpace(title) && !title.Contains(';') && !title.Any(char.IsControl);

    private static RoomMapFile? TryOpen(GameMapInfo map, out bool changed)
    {
        changed = false;
        if (map.IsPreviewOnly || !File.Exists(map.FilePath)) return null;
        try
        {
            if (!map.IsOfficial)
            {
                var file = new FileInfo(map.FilePath);
                if (!IsRoomNameSafe(map.DisplayName) || file.Directory is not { Parent: { } maps } folder ||
                    file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    folder.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    maps.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            }
            return new RoomMapFile(map);
        }
        catch (ChangedMapException) { changed = true; return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Dispose() => _file.Dispose();
}
