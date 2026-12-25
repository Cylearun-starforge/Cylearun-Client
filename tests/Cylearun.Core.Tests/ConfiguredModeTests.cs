using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class ConfiguredModeTests
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "Mode-" + Guid.NewGuid());
    private void Write(string name, string text)
    {
        string path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private GameMapInfo Arena(string definition, string mapOptions = "")
    {
        Write("Maps/Battle/Arena.map", "[Header]\nWaypoint1=20,30\nWaypoint2=60,90");
        Write("INI/CylearunMaps.ini", @"[MultiMaps]
1=Maps\Battle\Arena
[Maps\Battle\Arena]
GameModes=Orbit,Blitz
" + mapOptions + "\n[Orbit]\n" + definition);
        return new MapCatalogService().LoadSkirmishMaps(root).Single();
    }

    [TestCleanup]
    public void Cleanup() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static PlayerSlot[] Players() => new[]
    {
        new PlayerSlot { State = SlotState.Human, Username = "Host", ColorIndex = 0 },
        new PlayerSlot { State = SlotState.Bot, ColorIndex = 1 }
    };

    [DataTestMethod]
    [DataRow(0, 120, 60)]
    [DataRow(1, 60, 45)]
    [DataRow(2, 30, 30)]
    [DataRow(6, 10, 10)]
    public void ForcedSpeedUsesTheActualSkirmishAndLightConeRoomChoices(int index, int skirmish, int room)
    {
        string rules = $"ForcedOptions=Lock\n[Lock]\ncmbSkirmishGameSpeedCap={index}\ncmbGameSpeedCap={index}";
        var cy = Arena(rules);
        var options = new GameMatchOptions { GameMode = "Orbit" };
        Assert.AreEqual(skirmish, cy.ApplyForcedOptions(options, false).Fps);
        Assert.AreEqual(skirmish, cy.ApplyForcedOptions(options, true).Fps);
        File.Move(Path.Combine(root, "INI/CylearunMaps.ini"), Path.Combine(root, "INI/LightConeMaps.ini"));
        var lc = new MapCatalogService().LoadSkirmishMaps(root).Single();
        Assert.AreEqual(skirmish, lc.ApplyForcedOptions(options, false).Fps);
        Assert.AreEqual(room, lc.ApplyForcedOptions(options, true).Fps);
        var ini = SpawnIniBuilder.BuildMatchIni(Players(), options, lc, false, 42,
            networkSession: new() { LocalPlayerName = "Host", IsHost = true, GameId = 1, LocalPort = 1234 });
        Assert.AreEqual(index, ini.GetInt("Settings", "GameSpeed", -1));
    }

    [TestMethod]
    public void CatalogTeamRestrictionIsIndependentFromInGameAllying()
    {
        var map = Arena("ForceNoTeams=true");
        var seats = Players();
        foreach (var seat in seats) seat.Team = PlayerTeam.A;
        var ini = SpawnIniBuilder.BuildSkirmishIni(seats, new() { GameMode = "Orbit" }, map, 7);
        Assert.IsFalse(ini.ContainsSection("Multi1_Alliances"));
        Assert.AreEqual("True", ini.GetValue("Settings", "AlliesAllowed"));
        Assert.AreEqual(PlayerTeam.A, seats[0].Team);
        RoomLaunchReadiness.CheckCapacity(new() { GameMode = "Orbit", MaxPlayers = 2 }, map, seats);
    }

    [TestMethod]
    public void MapCheckboxOverridesModeAndForcedSettingsOverridePlayerChoices()
    {
        Write("Resources/GameOptions.ini", "[cmbStartingUnits]\nItems=20,10,5,1,0\n[ForcedSpawnIniOptions]\nCredits=50000\nExtra=on");
        var map = Arena(@"ForcedOptions=Rules
[Rules]
chkIngameAllying=true
cmbStartingUnits=2
[Overrides]
chkIngameAllying=false
[OrbitForcedSpawnIniOptions]
Credits=31000", "ForcedOptions=Overrides");
        var options = new GameMatchOptions { GameMode = "Orbit" };
        var ini = SpawnIniBuilder.BuildSkirmishIni(Players(), options, map, 7);
        Assert.AreEqual("False", ini.GetValue("Settings", "AlliesAllowed"));
        Assert.AreEqual("5", ini.GetValue("Settings", "UnitCount"));
        Assert.AreEqual("on", ini.GetValue("Settings", "Extra"));
        Assert.AreEqual("31000", ini.GetValue("Settings", "Credits"));
        var result = MatchRuleFiles.Load(root, map, options, true).Apply(Array.Empty<byte>());
        StringAssert.Contains(Encoding.ASCII.GetString(result), "AlliesAllowed=no");
        Assert.IsTrue(options.AllyInGame);
        Assert.AreEqual(0, options.UnitCount);
    }

    [TestMethod]
    public void LocalizedModeNameIsWrittenToSpawnWithoutChangingRoomIdentity()
    {
        var map = Arena("UIName=夜战\n[Blitz]\nUIName=夜战");
        var localizedMap = Arena("UIName=Night battle");
        var catalog = new[] { map };
        using var selected = RoomMapFile.OpenSelected(catalog, map, "Orbit");
        var room = new MultiplayerRoomInfo { MapName = "Arena", GameMode = "Orbit", MapSha1 = selected.Sha1 };
        IniDocument Launch(string mode) => SpawnIniBuilder.BuildMatchIni(Players(), new() { GameMode = mode }, map,
            false, 42, networkSession: new() { LocalPlayerName = "Host", IsHost = true, GameId = 1, LocalPort = 1234 });
        var orbit = Launch("Orbit");
        Assert.AreEqual("夜战", orbit.GetValue("Settings", "UIGameMode"));
        using var accepted = RoomMapFile.OpenForLaunch(catalog, room, room, orbit);
        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var rejected = RoomMapFile.OpenForLaunch(catalog, room, room, Launch("Blitz"));
        });
        map = localizedMap;
        using var translated = RoomMapFile.OpenForLaunch(catalog, room, room, Launch("Orbit"));
    }

    [TestMethod]
    public void ModeFileKeysAreMergedInXnaOrderAndComparedBeforeNetworkLaunch()
    {
        var map = Arena("");
        var options = new GameMatchOptions { GameMode = "Orbit" };
        var source = Encoding.ASCII.GetBytes("[Rules]\nValue=map\n");
        IniDocument Apply(bool network) => IniDocument.Parse(Encoding.ASCII.GetString(
            MatchRuleFiles.Load(root, map, options, network).Apply(source)));

        Write("INI/Map Code/Orbit.ini", "[Rules]\nValue=mode\nModeOnly=1");
        Assert.AreEqual("mode", Apply(false).GetValue("Rules", "Value"));
        Write("INI/Map Code/GlobalCode.ini", "[Rules]\nValue=global");
        Assert.AreEqual("global", Apply(true).GetValue("Rules", "Value"));
        Write("INI/Map Code/MultiplayerGlobalCode.ini", "[Rules]\nValue=network");
        Assert.AreEqual("global", Apply(false).GetValue("Rules", "Value"));
        Assert.AreEqual("network", Apply(true).GetValue("Rules", "Value"));
        Write("INI/Game Options/Allies Allowed.ini", "[Rules]\nValue=option");
        Assert.AreEqual("option", Apply(false).GetValue("Rules", "Value"));
        Assert.AreEqual("option", Apply(true).GetValue("Rules", "Value"));
        Assert.AreEqual("1", Apply(true).GetValue("Rules", "ModeOnly"));

        options.RuleHash = MatchRuleFiles.Load(root, map, options, true).Hash;
        Write("INI/Map Code/Orbit.ini", "[Rules]\nValue=mode\nModeOnly=2");
        Assert.ThrowsException<InvalidOperationException>(() => MatchRuleFiles.Load(root, map, options, true));
    }

    [TestMethod]
    public void RoomFingerprintIncludesLocalRulesButNotTranslatedNames()
    {
        var options = new GameMatchOptions { GameMode = "Orbit" };
        var host = Arena("UIName=First\n[OrbitForcedSpawnIniOptions]\nGameMode=9");
        options.RuleHash = MatchRuleFiles.Load(root, host, options, true).Hash;
        var translated = Arena("UIName=轨道\n[OrbitForcedSpawnIniOptions]\nGameMode=9");
        MatchRuleFiles.Load(root, translated, options, true);
        foreach (var definition in new[]
        {
            "[OrbitForcedSpawnIniOptions]\nGameMode=10",
            "ForceNoTeams=true\n[OrbitForcedSpawnIniOptions]\nGameMode=9",
            "ForcedOptions=Lock\n[Lock]\nchkCrates=true\n[OrbitForcedSpawnIniOptions]\nGameMode=9"
        })
        {
            var guest = Arena(definition);
            Assert.ThrowsException<InvalidOperationException>(() => MatchRuleFiles.Load(root, guest, options, true));
        }
    }

    [TestMethod]
    public void CyBattleTagsExposeLandRushAndAllowPreassignedTeamsWithoutInGameAllying()
    {
        Write("INI/CylearunMaps.ini", @"[MultiMaps]
1=Maps\Battle\冷战
2=Maps\Battle\竞技场
[标准对决-传统]
[标准对决]
[小队对决]
[自由混战]
ForcedOptions=自由混战ForcedOptions
ForcedSpawnIniOptions=自由混战ForcedSpawnIniOptions
[自由混战ForcedOptions]
chkIngameAllying=false
[自由混战ForcedSpawnIniOptions]
GameMode=2
[抢地盘]
ForcedSpawnIniOptions=抢地盘ForcedSpawnIniOptions
[抢地盘ForcedSpawnIniOptions]
GameMode=1
[Maps\Battle\冷战]
GameModes=标准对决,标准对决-传统,自由混战,抢地盘
[Maps\Battle\竞技场]
GameModes=标准对决,标准对决-传统,小队对决,自由混战,抢地盘");
        foreach (string name in new[] { "冷战", "竞技场" })
            Write($"Maps/Battle/{name}.map", "[Header]\nWaypoint1=20,30\nWaypoint2=60,90\nWaypoint3=90,40");
        var maps = new MapCatalogService().LoadSkirmishMaps(root);
        Assert.AreEqual(2, maps.Count);
        var expected = new[] { "标准对战[传统]", "标准对决", "小队对决", "自由混战", "抢地盘" };
        CollectionAssert.AreEqual(expected, GameModeCatalog.Candidates(maps).ToArray());
        CollectionAssert.AreEqual(expected, GameModeCatalog.Candidates(maps.Reverse()).ToArray());
        foreach (var map in maps)
        {
            var land = SpawnIniBuilder.BuildSkirmishIni(Players(), new() { GameMode = "抢地盘" }, map, 7);
            Assert.AreEqual("1", land.GetValue("Settings", "GameMode"));
            var seats = Players().Append(new PlayerSlot { State = SlotState.Bot, ColorIndex = 2 }).ToArray();
            seats[0].Team = seats[2].Team = PlayerTeam.A;
            var free = SpawnIniBuilder.BuildSkirmishIni(seats, new() { GameMode = "自由混战" }, map, 7);
            Assert.AreEqual("2", free.GetValue("Settings", "GameMode"));
            Assert.AreEqual("False", free.GetValue("Settings", "AlliesAllowed"));
            Assert.AreEqual("2", free.GetValue("Multi1_Alliances", "HouseAllyOne"));
        }
    }

    [DataTestMethod]
    [DataRow("INI")]
    [DataRow("INI/Map Code")]
    public void ModeIniRejectsJunctionsInBothCustomAndMapCodeDirectories(string folder)
    {
        var custom = Arena("CustomIniPath=INI/Map Code/Orbit.ini");
        var byName = Arena("MapCodeININame=Orbit.ini");
        Write("INI/Map Code/Orbit.ini", "[Rules]\nInjected=yes");
        var target = Path.Combine(root, "Rules");
        var link = Path.GetFullPath(Path.Combine(root, folder));
        Directory.Move(link, target);
        if (OperatingSystem.IsWindows())
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!;
            process.WaitForExit();
            Assert.AreEqual(0, process.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, target);
        try
        {
            var options = new GameMatchOptions { GameMode = "Orbit" };
            Assert.ThrowsException<InvalidOperationException>(() => MatchRuleFiles.Load(root, custom, options, true));
            Assert.ThrowsException<InvalidOperationException>(() => MatchRuleFiles.Load(root, byName, options, true));
        }
        finally { Directory.Delete(link); }
    }

    [TestMethod]
    public void ModeIniUsesCustomPathThenMapCodeNameAndMissingFilesAreSilent()
    {
        Write("INI/Game Options/Allies Allowed.ini", "[MultiplayerDialogSettings]\nAlliesAllowed=yes\nAllyChangeAllowed=yes");
        Write("Custom/Orbit.ini", "[Settings]\nCustomSource=yes");
        Write("INI/Map Code/Orbit.ini", "[Settings]\nMapCodeSource=yes");
        Write("INI/Map Code/Renamed.ini", "[Settings]\nRenamedSource=yes");
        string Apply(string definition)
        {
            var snapshot = MatchRuleFiles.Load(root, Arena(definition), new() { GameMode = "Orbit" }, true);
            return Encoding.ASCII.GetString(snapshot.Apply(Array.Empty<byte>()));
        }
        string custom = Apply("CustomIniPath=Custom\\Orbit.ini\nMapCodeIniName=Renamed.ini");
        StringAssert.Contains(custom, "CustomSource=yes");
        Assert.IsFalse(custom.Contains("RenamedSource") || custom.Contains("MapCodeSource"));
        string renamed = Apply("MapCodeIniName=Renamed.ini\nCustomIniPath=");
        StringAssert.Contains(renamed, "RenamedSource=yes");
        Assert.IsFalse(renamed.Contains("MapCodeSource"));
        StringAssert.Contains(Apply(""), "MapCodeSource=yes");
        string missing = Apply("CustomIniPath=Custom\\Missing.ini\nMapCodeIniName=Renamed.ini");
        Assert.IsFalse(missing.Contains("RenamedSource") || missing.Contains("MapCodeSource"));
        Assert.IsFalse(Apply("MapCodeIniName=Missing.ini").Contains("MapCodeSource"));
    }

    [DataTestMethod]
    [DataRow("CustomIniPath")]
    [DataRow("MapCodeIniName")]
    public void ModeIniRefusesAbsoluteAndParentRelativePaths(string key)
    {
        foreach (string bad in new[] { @"..\Outside.ini", @"C:\Outside.ini", @"INI\..\..\Outside.ini", "/Absolute.ini", @"\\server\share\Outside.ini" })
        {
            var map = Arena(key + "=" + bad);
            Assert.ThrowsException<InvalidOperationException>(() => MatchRuleFiles.Load(root, map, new() { GameMode = "Orbit" }, true), bad);
        }
    }

    [TestMethod]
    public void NewModeCanBeSelectedAndSetsItsOwnEngineOptions()
    {
        var map = Arena("ForcedSpawnIniOptions=Launch\n[Launch]\nGameMode=17\nExtraFlag=yes");
        Assert.IsTrue(map.SupportsMode("Orbit"));
        var ini = SpawnIniBuilder.BuildSkirmishIni(Players(), new() { GameMode = "Orbit" }, map, 7);
        Assert.AreEqual("Orbit", ini.GetValue("Settings", "UIGameMode"));
        Assert.AreEqual("17", ini.GetValue("Settings", "GameMode"));
        Assert.AreEqual("yes", ini.GetValue("Settings", "ExtraFlag"));
    }
}
