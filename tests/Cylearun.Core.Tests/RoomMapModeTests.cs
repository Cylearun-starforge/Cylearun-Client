using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class RoomMapModeTests
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"RoomMapMode-{Guid.NewGuid()}.map");

    [TestInitialize]
    public void WriteMap() => File.WriteAllText(_path, "abc");

    [TestCleanup]
    public void Cleanup() => File.Delete(_path);

    private GameMapInfo Map(params string[] modes) => new()
    {
        DisplayName = "冰天雪地", FilePath = _path, Modes = modes
    };

    private static MultiplayerRoomInfo Room(string mode) => new()
    {
        ChannelName = "#cy-game1", MapName = "冰天雪地", GameMode = mode,
        MapSha1 = "a9993e364706816aba3e25717850c26c9cd0d89d" // RFC 3174, "abc".
    };

    [TestMethod]
    public void HandoffChecksTheWrittenModeEvenWhenItsNumericGameModeIsUnchanged()
    {
        var catalog = new[] { Map("标准对决", "标准对决-传统") };
        var room = Room("标准对战[传统]");
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var rejected = RoomMapFile.OpenForLaunch(catalog, room, room, "冰天雪地", "标准对决");
        });
        using var file = RoomMapFile.OpenForLaunch(catalog, room, room, "冰天雪地", "标准对决-传统");
        Assert.AreSame(catalog[0], file.Map);
    }

    [TestMethod]
    public void HandoffRejectsAnOlderModeEvenWhenBothModesUseTheSameMap()
    {
        var catalog = new[] { Map("标准对决", "标准对决-传统") };
        var current = Room("标准对战[传统]");
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var rejected = RoomMapFile.OpenForLaunch(catalog, current, Room("标准对决"), "冰天雪地");
        });
        using var file = RoomMapFile.OpenForLaunch(catalog, current, Room("标准对战(传统)"), "冰天雪地");
        Assert.AreSame(catalog[0], file.Map);
    }

    [TestMethod]
    public void HostCannotAdvertiseACloseQuartersMapAsTraditional()
    {
        var selection = Map("短兵相接");
        var catalog = new[] { selection };
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var rejected = RoomMapFile.OpenSelected(catalog, selection, "标准对战[传统]");
        });
        using var file = RoomMapFile.OpenSelected(catalog, selection, "短兵相接");
        Assert.AreEqual("冰天雪地", file.Map.DisplayName);
    }

    [TestMethod]
    public void GuestRequiresTheAdvertisedModeEvenWhenNameAndHashMatch()
    {
        var traditional = Map("标准对决-传统");
        var freeForAll = Map("自由混战");
        var room = Room("自由混战");
        var error = Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var rejected = RoomMapFile.OpenForRoom(new[] { traditional }, room);
        });
        StringAssert.Contains(error.Message, "模式");

        using var file = RoomMapFile.OpenForRoom(new[] { traditional, freeForAll }, room);
        Assert.AreSame(freeForAll, file.Map);
    }
}
