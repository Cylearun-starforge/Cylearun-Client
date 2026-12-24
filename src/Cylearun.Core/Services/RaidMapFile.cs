using System.Security.Cryptography;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

/// <summary>Keep the raid's source map read-locked until the engine handoff completes.</summary>
public sealed class RaidMapFile : IDisposable
{
    private readonly FileStream _source;
    public GameMapInfo Map { get; }

    private RaidMapFile(GameMapInfo map)
    {
        Map = map;
        _source = File.OpenRead(map.FilePath);
        try
        {
            using var hash = SHA256.Create();
            if (_source.Length != map.SourceLength || !hash.ComputeHash(_source).AsSpan().SequenceEqual(map.SourceSha256))
                throw new InvalidOperationException("突袭地图已变更，请重启客户端后再试。");
        }
        catch
        {
            _source.Dispose();
            throw;
        }
    }

    public static GameMapInfo? Find(IEnumerable<GameMapInfo> catalog, RaidMissionDefinition? mission) =>
        catalog.FirstOrDefault(m => m.IsIndexedBattleMap &&
            string.Equals(m.Id, mission?.MapId, StringComparison.OrdinalIgnoreCase));

    public static RaidMapFile OpenForLaunch(IEnumerable<GameMapInfo> catalog, RaidMissionDefinition? mission)
    {
        var map = Find(catalog, mission);
        if (map == null)
            throw new InvalidOperationException("未找到本次突袭所需的地图，请检查《虚幻》整合包。");
        try { return new RaidMapFile(map); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("无法读取突袭地图，请检查游戏文件。", ex);
        }
    }

    public void Dispose() => _source.Dispose();
}
