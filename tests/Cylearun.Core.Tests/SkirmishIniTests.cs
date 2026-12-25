using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class SkirmishIniTests
{
    [TestMethod]
    public void DuplicateColor_GivesTheComputerAnUnusedColor()
    {
        var players = Players();
        players[1].ColorIndex = 5;
        var ini = SpawnIniBuilder.BuildSkirmishIni(players, new(), Map);
        Assert.AreEqual("5", ini.GetValue("Settings", "Color"));
        Assert.AreEqual("0", ini.GetValue("HouseColors", "Multi2"));
    }

    [DataTestMethod]
    [DataRow("Test\r\n[Settings]")]
    [DataRow("Test;comment")]
    [DataRow("123456789012345")]
    public void Skirmish_RejectsInvalidNamesBeforeWritingTheIni(string name)
    {
        var players = Players();
        players[0].Username = name;
        Assert.ThrowsException<InvalidOperationException>(() => SpawnIniBuilder.BuildSkirmishIni(players, new(), Map));
    }

    [DataTestMethod]
    [DataRow(0, 2)] // No selected map
    [DataRow(1, 0)] // More occupied seats than the catalog permits
    [DataRow(4, 1)] // Duplicate fixed start
    [DataRow(4, 3)] // Catalog overstates the number of actual starts
    [DataRow(4, -1)]
    public void Skirmish_RejectsUnavailableOrConflictingStarts(int capacity, int botStart)
    {
        var players = Players();
        players[1].SpawnLocation = botStart;
        var map = capacity == 0 ? null : new GameMapInfo
        {
            MaxPlayers = capacity,
            SpawnPoints = new MapWaypointMarker[] { new() { Index = 1 }, new() { Index = 2 } }
        };
        Assert.ThrowsException<InvalidOperationException>(() => SpawnIniBuilder.BuildSkirmishIni(players, new(), map));
    }

    [DataTestMethod]
    [DataRow(SlotState.Empty, PlayerTeam.B, "allied")]
    [DataRow(SlotState.Human, PlayerTeam.B, "allied")]
    [DataRow(SlotState.Bot, PlayerTeam.A, "allied")]
    [DataRow(SlotState.Bot, PlayerTeam.B, "observer")]
    public void TraditionalSkirmish_RequiresOneHumanAndAnOpposingAI(
        SlotState state, PlayerTeam team, string faction)
    {
        var players = Players();
        players[1].State = state;
        players[1].Team = team;
        players[1].FactionId = faction;
        Assert.ThrowsException<InvalidOperationException>(() => SpawnIniBuilder.BuildSkirmishIni(players, new(), Map));
    }

    [TestMethod]
    public void Skirmish_PreservesCylearunColorsAboveEight()
    {
        var players = Players();
        players[0].ColorIndex = 12;
        players[1].ColorIndex = 13;
        var ini = SpawnIniBuilder.BuildSkirmishIni(players, new(), Map);
        Assert.AreEqual("12", ini.GetValue("Settings", "Color"));
        Assert.AreEqual("13", ini.GetValue("HouseColors", "Multi2"));
        Assert.AreEqual("#DC4BDC", players[0].ColorHex);
        Assert.AreEqual("#783C00", players[1].ColorHex);
    }

    [TestMethod]
    public void MatchOptions_UseEngineValuesForTheChosenSkirmish()
    {
        var options = new GameMatchOptions
        {
            Fps = 60, Credits = 20000, UnitCount = 5,
            AllyInGame = false, FastGame = false, BuildOnAlly = false, Crate = true
        };
        var ini = SpawnIniBuilder.BuildSkirmishIni(Players(), options, Map);
        var s = ini.GetSection("Settings")!;
        // GameOptions.ini cmbSkirmishGameSpeedCap uses index 1 for Faster (60 FPS).
        Assert.AreEqual("1", s.Get("GameSpeed"));
        Assert.AreEqual("20000", s.Get("Credits"));
        Assert.AreEqual("5", s.Get("UnitCount"));
        Assert.AreEqual("False", s.Get("AlliesAllowed"));
        Assert.AreEqual("False", s.Get("ShortGame"));
        Assert.AreEqual("False", s.Get("BuildOffAlly"));
        Assert.AreEqual("True", s.Get("Crates"));
        Assert.AreEqual("True", s.Get("MCVRedeploy"));
    }

    private static readonly GameMapInfo Map = new()
    {
        DisplayName = "围困之都",
        ModeDefinitions = new[] { new Services.GameModeDefinition
        {
            Id = "标准对决-传统", ForcedSpawnIniOptions = new Dictionary<string, string> { ["GameMode"] = "1" }
        } },
        MaxPlayers = 4,
        SpawnPoints = new MapWaypointMarker[]
        {
            new() { Index = 1 }, new() { Index = 2 }, new() { Index = 3 }, new() { Index = 4 }
        }
    };

    private static PlayerSlot[] Players() => new[]
    {
        new PlayerSlot { State = SlotState.Human, Username = "指挥官", FactionId = "fue", ColorIndex = 5, SpawnLocation = 1, Team = PlayerTeam.A },
        new PlayerSlot { State = SlotState.Bot, FactionId = "allied", ColorIndex = 1, SpawnLocation = 2, Team = PlayerTeam.B }
    };

    [TestMethod]
    public void OnlyBattlesRequestTheSpawnersStatisticsPacket()
    {
        var skirmish = SpawnIniBuilder.BuildSkirmishIni(Players(), new(), Map);
        var network = SpawnIniBuilder.BuildMatchIni(Players(), new(), Map,
            networkSession: new() { LocalPlayerName = "指挥官" });
        var campaign = SpawnIniBuilder.BuildCampaignIni(new(), default, "Commander");

        Assert.AreEqual("True", skirmish.GetValue("Settings", "WriteStatistics"));
        Assert.AreEqual("True", network.GetValue("Settings", "WriteStatistics"));
        Assert.IsFalse(campaign.GetSection("Settings")!.ContainsKey("WriteStatistics"));
    }

    [TestMethod]
    public void TraditionalMatch_UsesSkirmishSettingsAndCylearunHouseNumbers()
    {
        // Cylearun 0.4.2: captured spawn.ini, GameOptions.ini and 标准对决-传统ForcedSpawnIniOptions.
        var ini = SpawnIniBuilder.BuildSkirmishIni(Players(), new GameMatchOptions(), Map, randomSeed: 584258406);
        var settings = ini.GetSection("Settings")!;
        Assert.AreEqual("spawnmap.ini", settings.Get("Scenario"));
        Assert.AreEqual("1", settings.Get("GameMode"));
        Assert.AreEqual("标准对决-传统", settings.Get("UIGameMode"));
        Assert.AreEqual("围困之都", settings.Get("UIMapName"));
        Assert.AreEqual("1", settings.Get("PlayerCount"));
        Assert.AreEqual("1", settings.Get("AIPlayers"));
        Assert.AreEqual("584258406", settings.Get("Seed"));
        // Night build, default Chinese nickname: Player Count 0, crash 006847A2.
        Assert.AreEqual("Commander", settings.Get("Name"));
        Assert.AreEqual("False", settings.Get("IsSpectator"));
        Assert.AreEqual("7", settings.Get("Side"));
        Assert.AreEqual("5", settings.Get("Color"));
        Assert.AreEqual("True", settings.Get("AlliesAllowed"));
        Assert.AreEqual("1", ini.GetValue("HouseCountries", "Multi2"));
        Assert.AreEqual("1", ini.GetValue("HouseColors", "Multi2"));
        Assert.AreEqual("0", ini.GetValue("HouseHandicaps", "Multi2"));
        Assert.AreEqual("0", ini.GetValue("SpawnLocations", "Multi1"));
        Assert.AreEqual("1", ini.GetValue("SpawnLocations", "Multi2"));
        Assert.IsFalse(settings.ContainsKey("IsSinglePlayer"));
        Assert.IsFalse(settings.ContainsKey("AllyInGame"));
        Assert.IsFalse(ini.ContainsSection("AIStyles"));
        Assert.IsFalse(ini.ContainsSection("Multi1_Alliances"));
    }

    [DataTestMethod]
    [DataRow("指挥官", "Commander")]
    [DataRow("LC中文", "Commander")]
    [DataRow("LCAlpha", "LCAlpha")]
    public void EngineNameKeepsThePlayerInTheMatchWithoutRenamingTheProfile(string display, string engineName)
    {
        var players = Players();
        players[0].Username = display;
        var ini = SpawnIniBuilder.BuildSkirmishIni(players, new(), Map, randomSeed: 1365612473);
        Assert.AreEqual(engineName, ini.GetValue("Settings", "Name"));
        Assert.AreEqual(display, players[0].Username);
        Assert.AreEqual("围困之都", ini.GetValue("Settings", "UIMapName"));
    }
}
