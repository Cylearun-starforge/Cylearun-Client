using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class RoomLaunchReadinessTests
{
    private static CnCNetRoomSession Guest() => new()
    {
        Room = new MultiplayerRoomInfo
        {
            ChannelName = "#cy-game1735105", HostName = "Nova", MaxPlayers = 4,
            MapName = "围困之都", MapSha1 = "A9993E364706816ABA3E25717850C26C9CD0D89D"
        }
    };

    [TestMethod]
    public void BlockedGuestsAreNamedBeforeLaunchEvenIfAReadyFlagIsStale()
    {
        var seats = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Alice" },
            new PlayerSlot { State = SlotState.Human, Username = "Bob", ReadyBlocker = RoomReadyBlocker.MissingMap, IsReady = true },
            new PlayerSlot { State = SlotState.Human, Username = "Carol", ReadyBlocker = RoomReadyBlocker.RuleMismatch }
        };
        var error = Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.RequireGuests("Alice", seats));
        StringAssert.Contains(error.Message, "Bob");
        StringAssert.Contains(error.Message, "补齐地图");
        StringAssert.Contains(error.Message, "Carol");
        StringAssert.Contains(error.Message, "核对游戏本体和规则版本");
    }

    [TestMethod]
    public void GuestCannotLaunchWithoutLocalReadiness()
    {
        Assert.ThrowsException<InvalidOperationException>(() =>
            RoomLaunchReadiness.RequireLaunch(Guest(), new(), null, null, gameRunning: false));
    }

    [TestMethod]
    public void CancelAndReadyAgainCannotApproveALaunchAlreadyInTheQueue()
    {
        var guest = Guest();
        var original = new RoomLaunchReadiness(guest.Room);
        var next = new RoomLaunchReadiness(guest.Room);
        Assert.ThrowsException<InvalidOperationException>(() =>
            RoomLaunchReadiness.RequireLaunch(guest, new(), original, null, gameRunning: false));
        Assert.ThrowsException<InvalidOperationException>(() =>
            RoomLaunchReadiness.RequireLaunch(guest, new(), original, next, gameRunning: false));
        Assert.ThrowsException<InvalidOperationException>(() =>
            RoomLaunchReadiness.RequireLaunch(guest, new(), null, next, gameRunning: false));
        RoomLaunchReadiness.RequireLaunch(guest, new(), next, next, gameRunning: false);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ReturningToTheSameRoomAndMapDoesNotRestorePreviousReadiness(bool leftRoom)
    {
        var original = Guest();
        var changed = Guest();
        changed.Room.MapName = "冰天雪地";
        var ready = new RoomLaunchReadiness(original.Room);
        var remaining = ready.AfterRoomChange(leftRoom ? null : changed);
        Assert.ThrowsException<InvalidOperationException>(() =>
            RoomLaunchReadiness.RequireLaunch(original, new(), remaining, remaining, gameRunning: false));
    }

    [DataTestMethod]
    [DataRow(8, 4)]
    [DataRow(4, 8)]
    public void LaunchUsesActualHumanAndAiCountsEvenIfTheListingStillShowsOnePlayer(int roomLimit, int mapLimit)
    {
        var room = Guest().Room;
        room.MaxPlayers = roomLimit;
        var map = new GameMapInfo { MaxPlayers = mapLimit };
        var ini = IniDocument.Parse("[Settings]\nPlayerCount=2\nAIPlayers=2\n");
        RoomLaunchReadiness.CheckCapacity(room, map, ini);
        ini.SetValue("Settings", "AIPlayers", 3);
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, ini));
    }

    [DataTestMethod]
    [DataRow(8, 2)]
    [DataRow(2, 8)]
    public void HostCountsBotsButSkipsEmptySeatsBeforeSendingStart(int roomLimit, int mapLimit)
    {
        var room = Guest().Room;
        room.MaxPlayers = roomLimit;
        var map = new GameMapInfo { MaxPlayers = mapLimit };
        var slots = new List<PlayerSlot>
        {
            new() { State = SlotState.Human, Username = "Nova" },
            new() { State = SlotState.Empty },
            new() { State = SlotState.Bot }
        };
        RoomLaunchReadiness.CheckCapacity(room, map, slots);
        slots.Add(new PlayerSlot { State = SlotState.Human, Username = "Echo" });
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, slots));
    }

    [TestMethod]
    public void HostAndGuestCannotStartBelowTheMapMinimum()
    {
        var room = Guest().Room;
        var map = new GameMapInfo { MinPlayers = 2, MaxPlayers = 4 };
        var host = new[] { new PlayerSlot { State = SlotState.Human } };
        var ini = IniDocument.Parse("[Settings]\nPlayerCount=1\nAIPlayers=0");
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, host));
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, ini));
    }

    [DataTestMethod]
    [DataRow(1, 0)]
    [DataRow(3, 2)]
    public void HostAndGuestRejectDuplicateOrMissingWaypoints(int playerStart, int engineStart)
    {
        var room = Guest().Room;
        var map = new GameMapInfo { MaxPlayers = 2,
            SpawnPoints = new[] { new MapWaypointMarker { Index = 1 }, new MapWaypointMarker { Index = 2 } } };
        var roster = new[] {
            new PlayerSlot { State = SlotState.Human, SpawnLocation = 1 },
            new PlayerSlot { State = SlotState.Bot, SpawnLocation = playerStart }
        };
        var ini = IniDocument.Parse($"[Settings]\nPlayerCount=1\nAIPlayers=1\n[SpawnLocations]\nMulti1=0\nMulti2={engineStart}");
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, roster));
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, ini));
        roster[1].SpawnLocation = 0;
        RoomLaunchReadiness.CheckCapacity(room, map, roster);
        ini.SetValue("SpawnLocations", "Multi2", 1);
        RoomLaunchReadiness.CheckCapacity(room, map, ini);
    }

    [TestMethod]
    public void SpectatorsNeedARoomSeatButNeverTakeAMapStart()
    {
        var room = Guest().Room;
        var map = new GameMapInfo { MaxPlayers = 2,
            SpawnPoints = new[] { new MapWaypointMarker { Index = 1 }, new MapWaypointMarker { Index = 2 } } };
        var slots = new PlayerSlot[]
        {
            new() { State = SlotState.Human, FactionId = "observer", SpawnLocation = 1 },
            new() { State = SlotState.Human, SpawnLocation = 1 },
            new() { State = SlotState.Bot, SpawnLocation = 2 }
        };
        var ini = IniDocument.Parse("[Settings]\nPlayerCount=2\nAIPlayers=1\n[IsSpectator]\nMulti1=True\n" +
            "[SpawnLocations]\nMulti1=90\nMulti2=0\nMulti3=1");
        RoomLaunchReadiness.CheckCapacity(room, map, slots);
        RoomLaunchReadiness.CheckCapacity(room, map, ini);
        room.MaxPlayers = 2;
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, slots));
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, ini));
        room.MaxPlayers = 4;
        slots[2].FactionId = "observer";
        ini.SetValue("IsSpectator", "Multi3", "True");
        ini.SetValue("SpawnLocations", "Multi3", 90);
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, slots));
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, ini));
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, slots[..2]));
        ini.SetValue("Settings", "AIPlayers", 0);
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, ini));
        ini.SetValue("IsSpectator", "Multi1", "False");
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, ini));
    }

    [TestMethod]
    public void ObserversCannotCountAsTheOpposingTeam()
    {
        var room = Guest().Room;
        var map = new GameMapInfo { MaxPlayers = 2 };
        var slots = new PlayerSlot[]
        {
            new() { State = SlotState.Human, FactionId = "observer", Team = PlayerTeam.B },
            new() { State = SlotState.Human, Team = PlayerTeam.A },
            new() { State = SlotState.Bot, Team = PlayerTeam.A }
        };
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.CheckCapacity(room, map, slots));
        map = new GameMapInfo { MaxPlayers = 2, ModeDefinitions = new[] { new GameModeDefinition { Id = "自由混战", ForceNoTeams = true } } };
        room.GameMode = "自由混战";
        RoomLaunchReadiness.CheckCapacity(room, map, slots);
        room.GameMode = "小队对决";
        slots[2].Team = PlayerTeam.None;
        RoomLaunchReadiness.CheckCapacity(room, map, slots);
    }

    [TestMethod]
    public void ALocalGameBlocksEvenAnApprovedLaunch()
    {
        var guest = Guest();
        var ready = new RoomLaunchReadiness(guest.Room);
        Assert.ThrowsException<InvalidOperationException>(() =>
            RoomLaunchReadiness.RequireLaunch(guest, new(), ready, ready, gameRunning: true));
    }

    [TestMethod]
    public void HostWaitsForEveryOtherHumanButNotBotsOrItsOwnSlot()
    {
        var seats = new[]
        {
            new PlayerSlot { Username = "Orion", State = SlotState.Human },
            new PlayerSlot { Username = "Nova", State = SlotState.Human },
            new PlayerSlot { State = SlotState.Bot }
        };
        Assert.ThrowsException<InvalidOperationException>(() => RoomLaunchReadiness.RequireGuests("Orion", seats));
        seats[1].IsReady = true;
        RoomLaunchReadiness.RequireGuests("ORION", seats);
    }

    [TestMethod]
    public void HostCanLaunchDirectlyButCannotAcceptAQueuedGuestLaunch()
    {
        var host = new CnCNetRoomSession { IsHost = true, Room = Guest().Room };
        var hosted = new NetworkMatchSessionConfig { IsHost = true };
        RoomLaunchReadiness.RequireLaunch(host, hosted, null, null, gameRunning: false);
        Assert.ThrowsException<InvalidOperationException>(() =>
            RoomLaunchReadiness.RequireLaunch(host, new(), null, null, gameRunning: false));
        var ready = new RoomLaunchReadiness(host.Room);
        Assert.ThrowsException<InvalidOperationException>(() =>
            RoomLaunchReadiness.RequireLaunch(Guest(), hosted, ready, ready, gameRunning: false));
    }

    [TestMethod]
    public void ANewSnapshotCanCarryReadinessOnlyForTheSameRoomHostAndMap()
    {
        var guest = Guest();
        var ready = new RoomLaunchReadiness(guest.Room);
        var next = Guest();
        next.Room.MapSha1 = "a9993e364706816aba3e25717850c26c9cd0d89d";
        RoomLaunchReadiness.RequireLaunch(next, new(), ready, ready.AfterRoomChange(next), gameRunning: false);

        // The host can change the bytes without changing the displayed map name.
        guest.Room.MapSha1 = "2fd4e1c67a2d28fced849ee1bb76e7391b93eb12";
        var otherMap = Guest();
        otherMap.Room.MapName = "冰天雪地";
        var otherHost = Guest();
        otherHost.Room.HostName = "Echo";
        var otherRoom = Guest();
        otherRoom.Room.ChannelName = "#cy-game4032719";
        foreach (var changed in new[] { guest, otherMap, otherHost, otherRoom })
            Assert.ThrowsException<InvalidOperationException>(() =>
                RoomLaunchReadiness.RequireLaunch(changed, new(), ready, ready, gameRunning: false));
    }
}
