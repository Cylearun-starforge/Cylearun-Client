using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class CustomRoomMapTests
{
    private const string MapText = "[Basic]\nMultiplayerOnly=1\nGameMode=standard\n" +
        "[Header]\nWaypoint1=259,82\nWaypoint2=234,56";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"CustomRoom-{Guid.NewGuid()}");
    private readonly MapCatalogService _catalog = new();

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string Install(string peer, string text = MapText)
    {
        string game = Path.Combine(_root, peer);
        var folder = Directory.CreateDirectory(Path.Combine(game, "Maps", "Custom"));
        File.WriteAllText(Path.Combine(folder.FullName, "浅滩.map"), text);
        return game;
    }

    [TestMethod]
    public void CustomMapNamesMustFitOneRoomAdvertisementField()
    {
        string game = Install("host");
        string directory = Path.Combine(game, "Maps", "Custom");
        File.Move(Path.Combine(directory, "浅滩.map"), Path.Combine(directory, "浅滩;海岸.map"));
        var maps = _catalog.LoadCustomMaps(game);
        var map = maps.Single();
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var selected = RoomMapFile.OpenSelected(maps, map, "标准对战[传统]");
        });
    }

    [TestMethod]
    public void AnEditorPreviewCannotBypassTheCustomMapMultiplayerChecks()
    {
        var game = Install("editor", MapText.Replace("MultiplayerOnly=1", "MultiplayerOnly=0"));
        var invalid = Path.Combine(game, "Maps", "Custom", "浅滩.map");
        Assert.AreEqual(0, _catalog.LoadCustomMaps(game).Count);
        var preview = _catalog.TryParseMapFile(invalid)!;
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var file = RoomMapFile.OpenSelected(new[] { preview }, preview, "标准对战[传统]");
        });
    }

    [TestMethod]
    public void BothSidesRejectAReplacementEvenIfTheAdvertisedHashMatchesTheNewBytes()
    {
        string game = Install("host");
        var saved = _catalog.LoadCustomMaps(game);
        Install("host", MapText.Replace("259,82", "256,82"));
        var refreshed = _catalog.LoadCustomMaps(game);
        using var fresh = RoomMapFile.OpenSelected(refreshed, refreshed.Single(), "标准对战[传统]");
        var room = new MultiplayerRoomInfo
        {
            GameVersion = "8.37-R2", GameMode = "标准对战[传统]", MapName = "浅滩", MapSha1 = fresh.Sha1
        };
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var stale = RoomMapFile.OpenSelected(saved, saved.Single(), "标准对战[传统]");
        });
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var stale = RoomMapFile.OpenForLaunch(saved, room, room, "浅滩", "标准对决-传统");
        });
    }

    [TestMethod]
    public void ManualRoomsUseMatchingLocalCopiesOnlyOnTheFullOptionsProtocol()
    {
        var host = _catalog.LoadCustomMaps(Install("host"));
        var guest = _catalog.LoadCustomMaps(Install("guest"));
        using var selected = RoomMapFile.OpenSelected(host, host.Single(), "标准对战[传统]");
        var room = new MultiplayerRoomInfo
        {
            GameVersion = "8.37-R2", GameMode = "标准对战[传统]", MapName = "浅滩", MapSha1 = selected.Sha1
        };
        using var ready = RoomMapFile.OpenForRoom(guest, room);
        using var launch = RoomMapFile.OpenForLaunch(guest, room, room, "浅滩", "标准对决-传统");
        Assert.AreEqual(Path.Combine(_root, "guest", "Maps", "Custom", "浅滩.map"), launch.Map.FilePath);
        foreach (string version in new[] { "8.37", "LC-0.9.01.06-R2" })
        {
            room.GameVersion = version;
            Assert.ThrowsException<InvalidOperationException>(() =>
            {
                using var wrongVersion = RoomMapFile.OpenForRoom(guest, room);
            });
        }
    }
}
