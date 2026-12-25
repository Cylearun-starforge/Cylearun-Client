using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class SpectatorTests
{
    private static readonly GameMapInfo Duel = new()
    {
        MaxPlayers = 2,
        SpawnPoints = new MapWaypointMarker[] { new() { Index = 1 }, new() { Index = 2 } }
    };

    private static PlayerSlot[] WatchedDuel() => new[]
    {
        new PlayerSlot { State = SlotState.Human, Username = "Viewer", FactionId = "observer", ColorIndex = 12, SpawnLocation = 1 },
        new PlayerSlot { State = SlotState.Bot, FactionId = "allied", ColorIndex = 1, SpawnLocation = 1 },
        new PlayerSlot { State = SlotState.Bot, FactionId = "soviet", ColorIndex = 3, SpawnLocation = 2 }
    };

    [TestMethod]
    public void LocalSpectatorLeavesBothStartsAvailableForTheTwoComputers()
    {
        // CY GameOptions.ini [General], XNA PlayerHouseInfo.RandomizeStart and GameLobbyBase.WriteSpawnIni.
        var ini = SpawnIniBuilder.BuildSkirmishIni(WatchedDuel(), new(), Duel);
        Assert.AreEqual("1", ini.GetValue("Settings", "PlayerCount"));
        Assert.AreEqual("2", ini.GetValue("Settings", "AIPlayers"));
        Assert.AreEqual("14", ini.GetValue("Settings", "Side"));
        Assert.AreEqual("12", ini.GetValue("Settings", "Color"));
        Assert.AreEqual("True", ini.GetValue("Settings", "IsSpectator"));
        Assert.AreEqual("True", ini.GetValue("IsSpectator", "Multi1"));
        Assert.AreEqual("90", ini.GetValue("SpawnLocations", "Multi1"));
        Assert.AreEqual("0", ini.GetValue("SpawnLocations", "Multi2"));
        Assert.AreEqual("1", ini.GetValue("SpawnLocations", "Multi3"));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SpectatorStillNeedsOneOfEightHouseSlots(bool network)
    {
        var map = new GameMapInfo
        {
            MaxPlayers = 8,
            SpawnPoints = Enumerable.Range(1, 8).Select(i => new MapWaypointMarker { Index = i }).ToArray()
        };
        var seats = WatchedDuel().Concat(Enumerable.Range(0, 6)
            .Select(_ => new PlayerSlot { State = SlotState.Bot })).ToArray();
        Assert.ThrowsException<InvalidOperationException>(() => network
            ? SpawnIniBuilder.BuildMatchIni(seats, new(), map, networkSession: new() { LocalPlayerName = "Viewer" })
            : SpawnIniBuilder.BuildSkirmishIni(seats, new(), map));
    }

    [DataTestMethod]
    [DataRow(SlotState.Empty)]
    [DataRow(SlotState.Bot)]
    public void SpectatorCannotWatchOneComputerOrAnAlliedPair(SlotState second)
    {
        var slots = WatchedDuel();
        slots[1].Team = slots[2].Team = PlayerTeam.A;
        slots[2].State = second;
        var trainingMap = new GameMapInfo { MinPlayers = 1, MaxPlayers = 2, SpawnPoints = Duel.SpawnPoints };
        Assert.ThrowsException<InvalidOperationException>(() =>
            SpawnIniBuilder.BuildSkirmishIni(slots, new(), trainingMap));
    }

    [DataTestMethod]
    [DataRow(SlotState.Empty, "allied")]
    [DataRow(SlotState.Bot, "allied")]
    [DataRow(SlotState.Bot, "observer")]
    public void NetworkSpectatorNeedsTwoOpponentsAndCannotBeAnAI(SlotState second, string faction)
    {
        var slots = WatchedDuel();
        slots[1].State = SlotState.Human;
        slots[1].Username = "Host";
        slots[1].Team = slots[2].Team = PlayerTeam.A;
        slots[2].State = second;
        slots[2].FactionId = faction;
        Assert.ThrowsException<InvalidOperationException>(() =>
            SpawnIniBuilder.BuildMatchIni(slots, new(), Duel, networkSession: new() { LocalPlayerName = "Host" }));
    }

    [DataTestMethod]
    [DataRow(90)]
    [DataRow(91)] // One-based input 91 would become the spectator waypoint 90.
    public void NetworkCombatantCannotClaimTheSpectatorWaypoint(int start)
    {
        var slots = WatchedDuel();
        slots[1].State = SlotState.Human;
        slots[1].Username = "Host";
        slots[1].SpawnLocation = start;
        Assert.ThrowsException<InvalidOperationException>(() =>
            SpawnIniBuilder.BuildMatchIni(slots, new(), Duel, networkSession: new() { LocalPlayerName = "Host" }));
    }

    [TestMethod]
    public void LightConePeersAgreeOnSpectatorHouseAndTheNextRandomCountry()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var folder = Directory.CreateDirectory(Path.Combine(root, "Maps", "Custom"));
        try
        {
            File.WriteAllText(Path.Combine(root, "ruleslc.ini"), "[#include]");
            File.WriteAllText(Path.Combine(folder.FullName, "Duel.map"),
                "[Basic]\nMultiplayerOnly=yes\n[Header]\nWaypoint1=273,80\nWaypoint2=239,110");
            var map = new MapCatalogService().LoadCustomMaps(root).Single();
            var slots = WatchedDuel();
            slots[1].State = SlotState.Human;
            slots[1].Username = "Host";
            slots[2].FactionId = "random";
            foreach (string local in new[] { "Host", "Viewer" })
            {
                var ini = SpawnIniBuilder.BuildMatchIni(slots, new(), map, randomSeed: 42,
                    networkSession: new() { LocalPlayerName = local });
                string viewer = local == "Host" ? "Other1" : "Settings";
                Assert.AreEqual("2", ini.GetValue("Settings", "PlayerCount"));
                Assert.AreEqual("True", ini.GetValue(viewer, "IsSpectator"));
                Assert.AreEqual("0", ini.GetValue(viewer, "Side"));
                Assert.AreEqual("12", ini.GetValue(viewer, "Color"));
                Assert.AreEqual("True", ini.GetValue("IsSpectator", "Multi2"));
                Assert.AreEqual("0", ini.GetValue("SpawnLocations", "Multi1"));
                Assert.AreEqual("90", ini.GetValue("SpawnLocations", "Multi2"));
                Assert.AreEqual("1", ini.GetValue("SpawnLocations", "Multi3"));
                // XNA PlayerHouseInfo.RandomizeSide draws for the spectator before applying
                // SpectatorInternalSideIndex. Seed 42 yields 4 then 0 for six countries.
                Assert.AreEqual("0", ini.GetValue("HouseCountries", "Multi3"));
            }
        }
        finally { Directory.Delete(root, true); }
    }
}
