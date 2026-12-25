using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class QuickMatchTests
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"CyMatch-{Guid.NewGuid()}.map");

    [TestInitialize]
    public void WriteMap() => File.WriteAllText(_path, "abc");

    [TestCleanup]
    public void Cleanup() => File.Delete(_path);

    private GameMapInfo[] Maps => new[]
    {
        new GameMapInfo { DisplayName = "围困之都", FilePath = _path, MaxPlayers = 6 },
        new GameMapInfo { DisplayName = "冰天雪地", FilePath = _path, MaxPlayers = 8 }
    };

    private static MultiplayerRoomInfo Room(int number, int ping) => new()
    {
        RoomId = $"#cy-game{number}", ChannelName = $"#cy-game{number}",
        RoomName = "周末对战", HostName = "Atlas", PlayerNames = new[] { "Atlas" },
        IsOfficialYrChannel = false, GameVersion = "8.37-R2", GameMode = "标准对战[传统]",
        MapName = "围困之都", MapSha1 = "A9993E364706816ABA3E25717850C26C9CD0D89D",
        MaxPlayers = 4, CurrentPlayers = 1, PingMs = ping,
        TunnelAddress = "192.0.2.1:50000", TunnelName = "Hong Kong 01"
    };

    [TestMethod]
    public void BrowseOnlyLegacyRoomsNeverWinQuickMatch()
    {
        var legacy = Room(1000001, 1);
        legacy.GameVersion = "8.37";
        var current = Room(1000002, 50);
        Assert.AreSame(current, new QuickMatch().FindRoom(new[] { legacy, current }, Maps));
    }

    [TestMethod]
    public void QuickMatchNeverEntersAnInstalledCustomMapWithoutManualSelection()
    {
        string root = _path + ".game";
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Maps", "Custom"));
            File.WriteAllText(Path.Combine(root, "ruleslc.ini"), "[#include]");
            string path = Path.Combine(root, "Maps", "Custom", "世仇.map");
            File.WriteAllText(path, "[Basic]\nMultiplayerOnly=yes\n[Header]\nWaypoint1=17,55\nWaypoint2=26,36");
            var maps = new MapCatalogService().LoadCustomMaps(root);
            var lc = Room(1000002, 40);
            lc.MapName = "世仇";
            lc.MapSha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(path)));
            lc.GameVersion = "LC-0.9.01.06-R2";
            using var manual = RoomMapFile.OpenForRoom(maps, lc);
            Assert.IsNull(new QuickMatch().FindRoom(new[] { lc }, maps));
            Assert.IsNull(new QuickMatch(MapName: "世仇").FindRoom(new[] { lc }, maps));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [DataTestMethod]
    [DataRow("标准对战(传统)", "标准对战[传统]")]
    [DataRow("自由混战", "自由混战")]
    [DataRow("RandomWar", "RandomWar")]
    public void LightConeMatchesOnlyModesPlayableOnTheAdvertisedMap(string advertised, string requested)
    {
        string root = _path + ".game";
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "INI"));
            Directory.CreateDirectory(Path.Combine(root, "Maps", "Battle"));
            File.WriteAllText(Path.Combine(root, "INI", "LightConeMaps.ini"), @"[MultiMaps]
108=Maps\Battle\剑拔弩张
[自由混战]
ForcedSpawnIniOptions=自由混战ForcedSpawnIniOptions
[自由混战ForcedSpawnIniOptions]
GameMode=2
[Maps\Battle\剑拔弩张]
GameModes=标准对决-传统,自由混战,RandomWar");
            string path = Path.Combine(root, "Maps", "Battle", "剑拔弩张.map");
            File.WriteAllText(path, "[Header]\nWaypoint1=17,55\nWaypoint2=26,36");
            var maps = new MapCatalogService().LoadSkirmishMaps(root);
            var room = Room(1000001, 40);
            room.GameVersion = "LC-0.9.01.06-R2";
            room.MapName = "剑拔弩张";
            room.MapSha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(path)));
            room.GameMode = advertised;
            var cy = Room(1000002, 1);
            cy.MapName = room.MapName;
            cy.MapSha1 = room.MapSha1;
            cy.GameMode = room.GameMode;
            Assert.AreSame(room, new QuickMatch(requested).FindRoom(new[] { cy, room }, maps));

            room.GameMode = "短兵相接";
            Assert.IsNull(new QuickMatch().FindRoom(new[] { room }, maps));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ChoosesTheLowestPingAmongRoomsMatchingAllThreePreferences()
    {
        var otherMode = Room(1000001, 5);
        otherMode.GameMode = "极速经济[高矿]";
        var otherMap = Room(1000002, 10);
        otherMap.MapName = "冰天雪地";
        var otherSize = Room(1000003, 15);
        otherSize.MaxPlayers = 6;
        var rooms = new[] { otherMode, otherMap, otherSize, Room(1000004, 50), Room(1000005, 35) };

        var match = new QuickMatch("标准对战[传统]", "围困之都", 4);
        Assert.AreEqual("#cy-game1000005", match.FindRoom(rooms, Maps)?.RoomId);
    }

    [TestMethod]
    public void UnrestrictedSearchNeverEntersAPrivateFullOrUnsupportedSession()
    {
        var locked = Room(1000001, 1);
        locked.IsLocked = true;
        var password = Room(1000002, 2);
        password.HasPassword = true;
        var full = Room(1000003, 3);
        full.PlayerNames = new[] { "Atlas", "Echo", "Luna", "Iris" };
        full.CurrentPlayers = 4;
        var vanilla = Room(1000004, 4);
        vanilla.IsOfficialYrChannel = true;
        var saved = Room(1000005, 5);
        saved.IsLoadedGame = true;
        var ladder = Room(1000006, 6);
        ladder.IsLadder = true;

        var rooms = new[] { locked, password, full, vanilla, saved, ladder };
        Assert.IsNull(new QuickMatch().FindRoom(rooms, Maps));
    }

    [TestMethod]
    public void SkipsMissingOrDifferentFilesAndRequiresTheAdvertisedDigest()
    {
        var missing = Room(1000001, 1);
        missing.MapName = "白令海峡";
        var incomplete = Room(1000002, 2);
        incomplete.MapSha1 = "";
        var different = Room(1000003, 3);
        different.MapSha1 = "2fd4e1c67a2d28fced849ee1bb76e7391b93eb12";
        var rooms = new[] { missing, incomplete, different, Room(1000004, 40) };
        var match = new QuickMatch();
        Assert.AreEqual("#cy-game1000004", match.FindRoom(rooms, Maps)?.RoomId);

        File.WriteAllText(_path, "xyz");
        Assert.IsNull(match.FindRoom(rooms, Maps));
    }

    [TestMethod]
    public void SkipsUnrecognizedOrIncompleteAdvertisements()
    {
        var otherVersion = Room(1000001, 1);
        otherVersion.GameVersion = "8.36";
        var otherMode = Room(1000002, 2);
        otherMode.GameMode = "未知";
        var foreign = Room(1000003, 3);
        foreign.RoomId = foreign.ChannelName = "#cncnet-yr-game7654321";
        var noHost = Room(1000004, 4);
        noHost.PlayerNames = new[] { "Echo" };
        var noPlayer = Room(1000005, 5);
        noPlayer.CurrentPlayers = 0;
        noPlayer.PlayerNames = Array.Empty<string>();
        var unresolved = Room(1000006, -1);
        unresolved.TunnelName = "";
        var stale = Room(1000007, 7);
        stale.LastUpdatedUtc = DateTime.UtcNow.AddMinutes(-5);

        var rooms = new[] { otherVersion, otherMode, foreign, noHost, noPlayer, unresolved, stale };
        Assert.IsNull(new QuickMatch().FindRoom(rooms, Maps));
    }

    [TestMethod]
    public void AListingWithOpenSlotsCanStillHaveNoMapStartsLeft()
    {
        var room = Room(1000001, 14);
        room.MaxPlayers = 8;
        room.PlayerNames = new[] { "Atlas", "Echo", "Nova", "Luna", "Jade", "Iris" };
        room.CurrentPlayers = 6;
        Assert.IsNull(new QuickMatch().FindRoom(new[] { room }, Maps));
    }
}
