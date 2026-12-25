using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class XnaRulesTests
{
    private static PlayerSlot[] Seats() => new[]
    {
        new PlayerSlot { State = SlotState.Human, Username = "LC", ColorIndex = 0 },
        new PlayerSlot { State = SlotState.Bot, ColorIndex = 1 }
    };

    private static GameMapInfo Arena(string mode) => new()
    {
        DisplayName = "冰天雪地", Modes = new[] { mode }, MaxPlayers = 2,
        ModeDefinitions = new[] { new GameModeDefinition
        {
            Id = "自由混战", ForceNoTeams = true,
            ForcedOptions = new Dictionary<string, string> { ["chkIngameAllying"] = "false" },
            ForcedSpawnIniOptions = new Dictionary<string, string> { ["GameMode"] = "2" }
        } },
        SpawnPoints = new[] { new MapWaypointMarker { Index = 1 }, new MapWaypointMarker { Index = 2 } }
    };

    [TestMethod]
    public void OfficialMapUsesCatalogLabelInSpawnAndItsRealNameInTheLocalMapCopy()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "INI"));
            Directory.CreateDirectory(Path.Combine(root, "Maps", "Battle"));
            File.WriteAllText(Path.Combine(root, "ruleslc.ini"), "[General]");
            File.WriteAllText(Path.Combine(root, "INI", "LightConeMaps.ini"),
                "[MultiMaps]\n1=Maps\\Battle\\无限岛\n[Maps\\Battle\\无限岛]\nDescription=[2] 无限岛\nGameModes=标准对决-传统\nMaxPlayers=2");
            string file = Path.Combine(root, "Maps", "Battle", "无限岛.map");
            File.WriteAllText(file, "[Header]\nWaypoint1=75,54\nWaypoint2=112,81\n[Basic]\nName=Infinite Island");
            var map = new MapCatalogService().LoadSkirmishMaps(root).Single();
            var ini = SpawnIniBuilder.BuildSkirmishIni(Seats(), new(), map, 42);
            Assert.AreEqual("[2] 无限岛", ini.GetValue("Settings", "UIMapName"));
            Assert.AreEqual(@"Maps\Battle\无限岛", ini.GetValue("Settings", "MapID"));
            var local = MatchRuleFiles.Load(root, map, new(), false).Apply(File.ReadAllBytes(file));
            StringAssert.Contains(Encoding.UTF8.GetString(local), "OriginalFilename=无限岛.map");
            var online = MatchRuleFiles.Load(root, map, new(), true).Apply(File.ReadAllBytes(file));
            Assert.IsFalse(Encoding.UTF8.GetString(online).Contains("OriginalFilename"));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DisablingAlliancesOverridesAnExistingLateMapDialogWithoutDuplicatingIt()
    {
        var bytes = Encoding.ASCII.GetBytes("[Basic]\nName=A\n[MultiplayerDialogSettings]\nAlliesAllowed=yes\nAllyChangeAllowed=yes\nOther=1");
        var rules = MatchRuleFiles.Load(Path.GetTempPath(), Arena("标准对决-传统"), new() { AllyInGame = false }, network: true);
        var output = Encoding.ASCII.GetString(rules.Apply(bytes));
        StringAssert.StartsWith(output, "[MultiplayerDialogSettings]");
        Assert.AreEqual(1, output.Split("[MultiplayerDialogSettings]").Length - 1);
        var ini = IniDocument.Parse(output);
        Assert.AreEqual("no", ini.GetValue("MultiplayerDialogSettings", "AlliesAllowed"));
        Assert.AreEqual("no", ini.GetValue("MultiplayerDialogSettings", "AllyChangeAllowed"));
        Assert.AreEqual("1", ini.GetValue("MultiplayerDialogSettings", "Other"));
    }

    [TestMethod]
    public void SameMapButDifferentRuleFilesCannotStartTogether()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string folder = Directory.CreateDirectory(Path.Combine(root, "INI", "Game Options")).FullName;
        try
        {
            string path = Path.Combine(folder, "BrutalAI.ini");
            File.WriteAllText(path, "[General]\nTeamDelays=500,1000,1500");
            var options = new GameMatchOptions { BrutalAi = true };
            var map = Arena("标准对决-传统");
            var host = MatchRuleFiles.Load(root, map, options, network: true);
            var received = options with { RuleHash = host.Hash };
            File.WriteAllText(path, "[General]\nTeamDelays=1,2,3");
            var guest = Assert.ThrowsException<InvalidOperationException>(
                () => MatchRuleFiles.Load(root, map, received, network: true));
            StringAssert.Contains(guest.Message, "规则");
            StringAssert.Contains(Encoding.ASCII.GetString(host.Apply(Array.Empty<byte>())), "TeamDelays=500,1000,1500");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void MapOverridesUpdateExistingSectionsWithoutReencodingLegacyText()
    {
        // NavalCombat.ini is reversed. Existing GAYARD keys on many real maps must not win.
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string folder = Directory.CreateDirectory(Path.Combine(root, "INI", "Game Options")).FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "NavalCombat.ini"), "[GAYARD]\nTechLevel=11\nAIBuildsThis=no");
            var source = Encoding.Latin1.GetBytes("[Basic]\r\nName=\xD6\xD0\r\n[Triggers]\r\n+=a\r\n+=b\r\n" +
                "[GAYARD]\r\nPower=11\r\nTechLevel=3\r\n[MultiplayerDialogSettings]\r\nAlliesAllowed=no\r\n");
            var rules = MatchRuleFiles.Load(root, new() { DisableNavalCombat = true }, new(), network: true);
            var result = Encoding.Latin1.GetString(rules.Apply(source));
            StringAssert.StartsWith(result, "[MultiplayerDialogSettings]\r\n");
            StringAssert.Contains(result, "Name=\xD6\xD0\r\n[Triggers]\r\n+=a\r\n+=b");
            Assert.AreEqual(1, result.Split("[GAYARD]").Length - 1);
            var parsed = IniDocument.Parse(result);
            Assert.AreEqual("11", parsed.GetValue("GAYARD", "TechLevel"));
            Assert.AreEqual("11", parsed.GetValue("GAYARD", "Power"));
            Assert.AreEqual("no", parsed.GetValue("GAYARD", "AIBuildsThis"));
            Assert.AreEqual("yes", parsed.GetValue("MultiplayerDialogSettings", "AlliesAllowed"));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void NetworkFreeForAllUsesModeTwoAndDropsAlliancesOnBothPeers()
    {
        var slots = Seats();
        slots[1].State = SlotState.Human;
        slots[1].Username = "Guest";
        foreach (var s in slots) s.Team = PlayerTeam.B;
        foreach (var local in slots)
        {
            var ini = SpawnIniBuilder.BuildMatchIni(slots, new() { GameMode = "自由混战", Fps = 20 },
                Arena("自由混战"), networkSession: new() { LocalPlayerName = local.Username });
            Assert.AreEqual("2", ini.GetValue("Settings", "GameMode"));
            Assert.AreEqual("False", ini.GetValue("Settings", "AlliesAllowed"));
            Assert.AreEqual("3", ini.GetValue("Settings", "GameSpeed"));
            Assert.IsFalse(ini.ContainsSection("Multi1_Alliances"));
        }
    }

    [TestMethod]
    public void UnconfiguredRandomWarLeavesTheNumericGameModeUnset()
    {
        var ini = SpawnIniBuilder.BuildSkirmishIni(Seats(), new() { GameMode = "RandomWar" }, Arena("RandomWar"), 42);
        Assert.AreEqual("RandomWar", ini.GetValue("Settings", "UIGameMode"));
        Assert.IsFalse(ini.GetSection("Settings")!.ContainsKey("GameMode"));
    }

    [TestMethod]
    public void FreeForAllOverridesStaleAlliancesWithoutChangingSavedTeams()
    {
        // LightConeMaps.ini [自由混战], [自由混战ForcedOptions], [自由混战ForcedSpawnIniOptions].
        var slots = Seats();
        foreach (var slot in slots) slot.Team = PlayerTeam.A;
        var ini = SpawnIniBuilder.BuildSkirmishIni(slots, new() { GameMode = "自由混战" }, Arena("自由混战"), 42);
        Assert.AreEqual("自由混战", ini.GetValue("Settings", "UIGameMode"));
        Assert.AreEqual("2", ini.GetValue("Settings", "GameMode"));
        Assert.AreEqual("False", ini.GetValue("Settings", "AlliesAllowed"));
        Assert.IsFalse(ini.ContainsSection("Multi1_Alliances"));
        Assert.AreEqual(PlayerTeam.A, slots[1].Team);
    }

    [TestMethod]
    public void LocalGameHonorsGameLobbyBaseCheckboxAndSpeedIndex()
    {
        // LC Resources/GameLobbyBase.ini and SkirmishLobby.ini
        var ini = SpawnIniBuilder.BuildSkirmishIni(Seats(), new() { MultiEngineer = true, Fps = 15 },
            Arena("标准对决-传统"), 42);
        Assert.AreEqual("True", ini.GetValue("Settings", "MultiEngineer"));
        Assert.AreEqual("4", ini.GetValue("Settings", "GameSpeed"));
        Assert.AreEqual("False", ini.GetValue("Settings", "Superweapons"));
    }
}
