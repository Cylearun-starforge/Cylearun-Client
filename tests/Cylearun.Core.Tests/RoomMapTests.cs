using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class RoomMapTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CyRoomMaps-" + Guid.NewGuid());

    [TestMethod]
    public void GuestFindsTheMatchingFileAmongSameNameMapsInItsOwnCatalog()
    {
        var previous = Map("previous", "冰天雪地", "abc");
        var wrong = Map("wrong", "围困之都", "xyz");
        var expected = Map("other-name", "围困之都", "abc");
        var room = new MultiplayerRoomInfo
        {
            MapName = "围困之都", MapSha1 = "A9993E364706816ABA3E25717850C26C9CD0D89D"
        };
        using var map = RoomMapFile.OpenForRoom(new[] { previous, wrong, expected }, room);
        Assert.AreEqual("other-name", map.Map.Id);
    }

    [TestMethod]
    public void HostNeverAdvertisesAnEmptyMapOrAPreviewFromAnotherCatalog()
    {
        var map = Map("empty", "围困之都", "");
        var preview = Map("preview", "围困之都", "abc");
        Assert.ThrowsException<InvalidOperationException>(() => { using var file = RoomMapFile.OpenSelected(new[] { map }, map); });
        Assert.ThrowsException<InvalidOperationException>(() => { using var file = RoomMapFile.OpenSelected(new[] { map }, preview); });
    }

    [TestMethod]
    public void HandoffRejectsEarlierLaunchWhenRoomReplacedTheMapWithAnotherOfSameName()
    {
        var old = Map("prior", "围困之都", "abc");
        var launch = new MultiplayerRoomInfo { ChannelName = "#cy-game1", MapName = "围困之都", MapSha1 = "a9993e364706816aba3e25717850c26c9cd0d89d" };
        var current = new MultiplayerRoomInfo { ChannelName = "#cy-game1", MapName = "围困之都", MapSha1 = "2fd4e1c67a2d28fced849ee1bb76e7391b93eb12" };
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var file = RoomMapFile.OpenForLaunch(new[] { old }, current, launch, "围困之都");
        });
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [DataTestMethod]
    [DataRow("xyz")]
    [DataRow(null)]
    public void BothPlayersRecheckChangedOrDeletedFilesImmediatelyBeforeLaunch(string? replacement)
    {
        var map = Map("a", "围困之都", "abc");
        var room = new MultiplayerRoomInfo
        {
            MapName = "围困之都", MapSha1 = "a9993e364706816aba3e25717850c26c9cd0d89d"
        };
        var catalog = new[] { map };
        using (RoomMapFile.OpenForRoom(catalog, room)) { }
        if (replacement == null) File.Delete(map.FilePath);
        else File.WriteAllText(map.FilePath, replacement);

        Assert.ThrowsException<InvalidOperationException>(() => { using var file = RoomMapFile.OpenForRoom(catalog, room); });
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var file = RoomMapFile.OpenForLaunch(catalog, room, room, "围困之都");
        });
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("abc")]
    [DataRow("xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]
    public void InvalidRoomDigestsNeverFallBackToLocalMapName(string sha1)
    {
        var map = Map("local", "围困之都", "abc");
        var room = new MultiplayerRoomInfo { MapName = "围困之都", MapSha1 = sha1 };
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var file = RoomMapFile.OpenForRoom(new[] { map }, room);
        });
    }

    private GameMapInfo Map(string id, string displayName, string contents)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, id + ".map");
        File.WriteAllText(path, contents);
        return new GameMapInfo { Id = id, DisplayName = displayName, FilePath = path };
    }

    [TestMethod]
    public void HostAdvertisesTheSha1OfTheExactFileBytes()
    {
        var map = Map("local", "围困之都", "abc");
        using var selected = RoomMapFile.OpenSelected(new[] { map }, map);
        // RFC 3174, test vector "abc".
        Assert.AreEqual("a9993e364706816aba3e25717850c26c9cd0d89d", selected.Sha1);
        Assert.AreEqual("围困之都", selected.Map.DisplayName);
    }
}
