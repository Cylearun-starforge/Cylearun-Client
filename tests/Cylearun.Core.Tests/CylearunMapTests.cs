using Cylearun.Core.Ini;
using Cylearun.Core.Services;
using Cylearun.Core.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class CylearunMapTests
{
    private readonly string _game = Path.Combine(Path.GetTempPath(), "CylearunMaps-" + Guid.NewGuid());

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_game)) Directory.Delete(_game, recursive: true);
    }

    [TestMethod]
    public void LightConeResolvesForcedNavalRestrictionsPerMap()
    {
        Write("INI", "LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\无限岛
4=Maps\Battle\世仇
[DisableNavalForcedOptions]
chkNavalCombat=false
[Maps\Battle\无限岛]
GameModes=标准对决-传统
[Maps\Battle\世仇]
GameModes=标准对决-传统
ForcedOptions=DisableNavalForcedOptions");
        const string header = "[Header]\nWaypoint1=273,80\nWaypoint2=239,110";
        Write("Maps/Battle", "无限岛.map", header);
        Write("Maps/Battle", "世仇.map", header);

        var maps = new MapCatalogService().LoadSkirmishMaps(_game);

        Assert.IsTrue(maps.Single(m => m.Id == "世仇").DisableNavalCombat);
        Assert.IsFalse(maps.Single(m => m.Id == "无限岛").DisableNavalCombat);
    }

    [TestMethod]
    public void TraditionalAliasesSelectTheSameCatalogEntryWithoutEnablingOtherModes()
    {
        Write("INI", "CylearunMaps.ini", "[标准对决-传统]\nForcedSpawnIniOptions=TraditionalSpawn\n[TraditionalSpawn]\nGameMode=1");
        Write("Maps/Custom", "围困之都.map", "[Basic]\nMultiplayerOnly=1\n[Header]\nWaypoint1=5,20\nWaypoint2=80,30");
        var map = new MapCatalogService().LoadCustomMaps(_game).Single();

        foreach (string mode in new[] { "标准对战[传统]", "标准对战(传统)", "标准对决-传统" })
        {
            Assert.IsTrue(map.SupportsMode(mode));
            Assert.AreEqual("标准对决-传统", GameModeCatalog.CatalogId(mode));
            Assert.AreEqual("标准对战[传统]", GameModeCatalog.DisplayName(mode));
            Assert.AreEqual("1", map.GetMode(mode)!.ForcedSpawnIniOptions["GameMode"]);
        }
        Assert.IsFalse(map.SupportsMode("标准对决"));
        Assert.IsFalse(map.SupportsMode("标准对决-传统扩展"));
    }

    [TestMethod]
    public void LightConeOffersTheXnaModesForSnowValleyIncludingItsRandomWarTag()
    {
        // LightConeMaps.ini, 503. RandomWar is a map tag with a commented-out section.
        Write("INI", "LightConeMaps.ini", @"[MultiMaps]
503=Maps\Battle\冰天雪地
[标准对决]
ForcedSpawnIniOptions=标准对决ForcedSpawnIniOptions
[标准对决ForcedSpawnIniOptions]
GameMode=1
[小队对决]
ForcedSpawnIniOptions=小队对决ForcedSpawnIniOptions
[小队对决ForcedSpawnIniOptions]
GameMode=1
[自由混战]
ForceNoTeams=true
ForcedSpawnIniOptions=自由混战ForcedSpawnIniOptions
[自由混战ForcedSpawnIniOptions]
GameMode=2
; [RandomWar]
; UIName=命运之骰
[Maps\Battle\冰天雪地]
GameModes=标准对决,标准对决-传统,小队对决,自由混战,RandomWar");
        Write("Maps/Battle", "冰天雪地.map", "[Header]\nWaypoint1=234,61\nWaypoint2=283,61");

        var map = new MapCatalogService().LoadSkirmishMaps(_game).Single();

        CollectionAssert.AreEqual(new[] { "标准对决", "标准对决-传统", "小队对决", "自由混战", "RandomWar" },
            map.Modes.ToArray());
        var players = new[] { new PlayerSlot { State = SlotState.Human, Username = "Host" }, new PlayerSlot { State = SlotState.Bot } };
        var spawn = SpawnIniBuilder.BuildSkirmishIni(players, new() { GameMode = "RandomWar" }, map, 42);
        Assert.AreEqual("RandomWar", spawn.GetValue("Settings", "UIGameMode"));
        Assert.IsFalse(spawn.GetSection("Settings")!.ContainsKey("GameMode"));
    }

    [TestMethod]
    public void LightConeLoadsBattleMapsThatSupportOnlyCloseQuarters()
    {
        // LightCone v0.9.01.06.Develop, INI/LightConeMaps.ini and Maps/Battle/油桶之乱.map.
        Write("INI", "LightConeMaps.ini", @"[MultiMaps]
2001=Maps\Battle\油桶之乱
[短兵相接]
CustomIniPath=INI\Map Code\Standard.ini
ForcedSpawnIniOptions=短兵相接ForcedSpawnIniOptions
[短兵相接ForcedSpawnIniOptions]
GameMode=1
[Maps\Battle\油桶之乱]
GameModes=短兵相接
MinPlayers=1
MaxPlayers=8");
        Write("Maps/Battle", "油桶之乱.map", @"[Header]
NumberStartingPoints=8
Waypoint1=256,61
Waypoint2=241,76
Waypoint3=256,91
Waypoint4=271,76
Waypoint5=249,68
Waypoint6=264,68
Waypoint7=249,83
Waypoint8=264,83");

        var map = new MapCatalogService().LoadSkirmishMaps(_game).Single();

        Assert.AreEqual("油桶之乱", map.DisplayName);
        Assert.AreEqual(8, map.MaxPlayers);
        CollectionAssert.AreEqual(new[] { "短兵相接" }, map.Modes.ToArray());
    }

    [TestMethod]
    public void LightConeReadsThreeRealStartsWhenTheEditorWroteAnEmptyHeader()
    {
        // LightCone v0.9.01.06.Develop, Maps/Battle/剑拔弩张.map and INI/LightConeMaps.ini.
        Write("", "ruleslc.ini", "[#include]");
        Write("INI", "LightConeMaps.ini", @"[MultiMaps]
108=Maps\Battle\剑拔弩张
[Maps\Battle\剑拔弩张]
GameModes=标准对决,标准对决-传统,自由混战,RandomWar
MaxPlayers=3");
        Write("Maps/Battle", "剑拔弩张.map", @"[Header]
NumberStartingPoints=0
[Basic]
Name=aaa
MaxPlayer=3
MinPlayer=2
MultiplayerOnly=1
[Map]
Size=0,0,140,160
LocalSize=6,8,114,140
[Waypoints]
0=216104
1=72127
2=177229
21=250143");

        var map = new MapCatalogService().LoadSkirmishMaps(_game).Single();
        Assert.AreEqual("剑拔弩张", map.DisplayName);
        Assert.AreEqual(3, map.MaxPlayers);
        CollectionAssert.AreEqual(new[] { (1, 200, 160), (2, 283, 100), (3, 282, 203) },
            map.SpawnPoints.Select(p => (p.Index, p.CellX, p.CellY)).ToArray());
        Assert.AreEqual(0.071, map.SpawnPoints[0].NormX, 0.001);
        Assert.AreEqual(0.15, map.SpawnPoints[1].NormY, 0.001);
    }

    [TestMethod]
    public void LightConeUsesItsOwnBattleMapIndexEvenWhenAnOlderIndexRemains()
    {
        Write("", "ruleslc.ini", "[#include]");
        Write("INI", "CylearunMaps.ini", "[MultiMaps]");
        Write("INI", "LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\无限岛
[Maps\Battle\无限岛]
GameModes=标准对决,标准对决-传统,RandomWar
MaxPlayers=2");
        Write("Maps/Battle", "无限岛.map", @"[Header]
NumberStartingPoints=2
Waypoint1=273,80
Waypoint2=239,110
[Basic]
Name=Infinite island");

        var map = new MapCatalogService().LoadSkirmishMaps(_game).Single();

        Assert.AreEqual("无限岛", map.DisplayName);
        Assert.AreEqual(2, map.MaxPlayers);
    }

    [DataTestMethod]
    [DataRow(false, "allied", "0", "soviet", "2")]
    [DataRow(true, "echo", "1", "russian", "3")]
    [DataRow(false, "yuri", "4", "isaiah", "5")]
    public void LightConeUsesTheDevelopCountryIndicesForPlayersAndBots(bool custom, string player,
        string playerCountry, string bot, string botCountry)
    {
        // INI/General/General_Countries.ini [Countries] and Resources/GameOptions.ini [General].
        Write("", "ruleslc.ini", "[#include]");
        Write("INI", "LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\无限岛
[Maps\Battle\无限岛]
GameModes=标准对决-传统");
        Write(custom ? "Maps/Custom" : "Maps/Battle", "无限岛.map",
            "[Basic]\nMultiplayerOnly=yes\n[Header]\nWaypoint1=273,80\nWaypoint2=239,110");
        var catalog = new MapCatalogService();
        var map = (custom ? catalog.LoadCustomMaps(_game) : catalog.LoadSkirmishMaps(_game)).Single();
        var slots = new[]
        {
            new PlayerSlot { State = SlotState.Human, FactionId = player },
            new PlayerSlot { State = SlotState.Bot, FactionId = bot }
        };

        var ini = SpawnIniBuilder.BuildSkirmishIni(slots, new(), map);
        Assert.AreEqual(playerCountry, ini.GetValue("Settings", "Side"));
        Assert.AreEqual(botCountry, ini.GetValue("HouseCountries", "Multi2"));
    }

    [TestMethod]
    public void LightConeRandomSelectionStaysWithinItsSixPlayableCountries()
    {
        Write("", "ruleslc.ini", "[#include]");
        Write("Maps/Custom", "无限岛.map",
            "[Basic]\nMultiplayerOnly=yes\n[Header]\nWaypoint1=273,80\nWaypoint2=239,110");
        var map = new MapCatalogService().LoadCustomMaps(_game).Single();
        var slots = new[]
        {
            new PlayerSlot { State = SlotState.Human, FactionId = "random" },
            new PlayerSlot { State = SlotState.Bot, FactionId = "random" }
        };
        var sides = new HashSet<int>();
        for (int seed = 0; seed < 32; seed++)
        {
            var ini = SpawnIniBuilder.BuildSkirmishIni(slots, new(), map, randomSeed: seed);
            sides.Add(ini.GetInt("Settings", "Side", -1));
            sides.Add(ini.GetInt("HouseCountries", "Multi2", -1));
        }
        CollectionAssert.AreEquivalent(new[] { 0, 1, 2, 3, 4, 5 }, sides.ToArray());
    }

    [TestMethod]
    public void LightConeRejectsANonTraditionalModeFromARemoteRoom()
    {
        Write("", "ruleslc.ini", "[#include]");
        Write("Maps/Custom", "无限岛.map",
            "[Basic]\nMultiplayerOnly=yes\n[Header]\nWaypoint1=273,80\nWaypoint2=239,110");
        var map = new MapCatalogService().LoadCustomMaps(_game).Single();
        var slots = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Host", IsLocalPlayer = true },
            new PlayerSlot { State = SlotState.Human, Username = "Guest" }
        };
        var error = Assert.ThrowsException<InvalidOperationException>(() =>
            SpawnIniBuilder.BuildMatchIni(slots, new() { GameMode = "极速经济[高矿]" }, map, networkSession: new()));
        StringAssert.Contains(error.Message, "传统");
    }

    [TestMethod]
    public void LightConeRejectsARoomWithAnUnsupportedLegacyFaction()
    {
        Write("", "ruleslc.ini", "[#include]");
        Write("Maps/Custom", "无限岛.map",
            "[Basic]\nMultiplayerOnly=yes\n[Header]\nWaypoint1=273,80\nWaypoint2=239,110");
        var map = new MapCatalogService().LoadCustomMaps(_game).Single();
        var slots = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Host", IsLocalPlayer = true, FactionId = "allied" },
            new PlayerSlot { State = SlotState.Human, Username = "Guest", FactionId = "fue" }
        };
        var error = Assert.ThrowsException<InvalidOperationException>(() =>
            SpawnIniBuilder.BuildMatchIni(slots, new(), map, networkSession: new()));
        StringAssert.Contains(error.Message, "阵营");
    }

    [TestMethod]
    public void SkirmishOffersOnlyIndexedBattleMapsAndKeepsAllDeclaredTags()
    {
        Write("INI", "CylearunMaps.ini", @"[MultiMaps]
1=Maps\Battle\围困之都
2=Maps\Battle\海战图
3=Maps\Battle\丢失的地图
4=Maps\Battle\..\Test\测试图

[Maps\Battle\围困之都]
GameModes=标准对决, 标准对决-传统,小队对决
MaxPlayers=4
[Maps\Battle\海战图]
GameModes=标准对决,标准对决-传统扩展
[Maps\Battle\丢失的地图]
GameModes=标准对决-传统
[Maps\Battle\..\Test\测试图]
GameModes=标准对决-传统
[Maps\Battle\未收录]
GameModes=标准对决-传统");
        const string map = @"[Header]
NumberStartingPoints=4
Waypoint1=259,82
Waypoint2=234,56
Waypoint3=254,43
Waypoint4=277,66
[Basic]
GameMode=standard,high";
        Write("Maps/Battle", "围困之都.map", map);
        Write("Maps/Battle", "海战图.map", map);
        Write("Maps/Battle", "未收录.map", map);
        Write("Maps/Test", "测试图.map", map);

        var maps = new MapCatalogService().LoadSkirmishMaps(_game);
        CollectionAssert.AreEquivalent(new[] { "围困之都", "海战图" }, maps.Select(m => m.Id).ToArray());
        var naval = maps.Single(m => m.Id == "海战图");
        Assert.IsFalse(naval.SupportsMode("标准对决-传统"));
        Assert.IsTrue(naval.SupportsMode("标准对决-传统扩展"));
        var entry = maps.Single(m => m.Id == "围困之都");

        Assert.AreEqual("围困之都", entry.Id);
        Assert.AreEqual("2-4 Player", entry.PlayerRangeLabel);
        Assert.IsFalse(entry.Description.Contains("1-4"), "The description must not override the map's actual capacity.");
        Assert.AreEqual(Path.Combine(_game, "Maps", "Battle", "围困之都.map"), entry.FilePath);
        CollectionAssert.AreEqual(new[] { "标准对决", "标准对决-传统", "小队对决" }, entry.Modes.ToArray());
        CollectionAssert.AreEqual(new[] { "标准对决", "标准对决-传统", "小队对决" }, entry.CatalogModes.ToArray());
        Assert.AreEqual(259, entry.SpawnPoints[0].CellX);
        Assert.AreEqual(82, entry.SpawnPoints[0].CellY);
    }

    [DataTestMethod]
    [DataRow(6, 4)]
    [DataRow(2, 2)]
    public void SkirmishCapsPlayersAndSelectableStartsAtTheLowerLimit(int catalogLimit, int expected)
    {
        Write("INI", "CylearunMaps.ini", $@"[MultiMaps]
26=Maps\Battle\谭雅的竞技场
[Maps\Battle\谭雅的竞技场]
GameModes=标准对决,标准对决-传统,小队对决,自由混战
MinPlayers=1
MaxPlayers={catalogLimit}");
        Write("Maps/Battle", "谭雅的竞技场.map", @"[Header]
NumberStartingPoints=4
Waypoint1=227,61
Waypoint2=282,60
Waypoint3=283,99
Waypoint4=229,99
Waypoint5=0,0
Waypoint6=0,0");

        var entry = new MapCatalogService().LoadSkirmishMaps(_game).Single();

        Assert.AreEqual(expected, entry.MaxPlayers);
        Assert.AreEqual(expected, entry.SpawnPoints.Count);
        Assert.AreEqual(expected, entry.SpawnPoints.Last().Index);
    }

    [TestMethod]
    public void FixedCapacityMapsShowOneCountThroughoutTheRoomAndBriefing()
    {
        Write("Maps/Custom", "渡口.map", "[Basic]\nMultiplayerOnly=1\n[Header]\nWaypoint1=5,20\nWaypoint2=80,30");
        var entry = new MapCatalogService().LoadCustomMaps(_game).Single();

        Assert.AreEqual("可供 2 人参战，设有 2 个出生点。", entry.Description);
        Assert.AreEqual("2 Player", entry.PlayerRangeLabel);
        Assert.AreEqual("(2)", entry.PlayerCountBadge);
    }

    [TestMethod]
    public void MissingGameOrIncompleteInstallOffersNoSkirmishMaps()
    {
        var service = new MapCatalogService();
        Assert.AreEqual(0, service.LoadSkirmishMaps(_game).Count);

        Directory.CreateDirectory(_game);
        Assert.AreEqual(0, service.LoadSkirmishMaps(_game).Count);

        Write("INI", "CylearunMaps.ini", "[MultiMaps]\n1=Maps\\Battle\\围困之都");
        Assert.AreEqual(0, service.LoadSkirmishMaps(_game).Count);
    }

    [TestMethod]
    public void RaidRequiresTheIndexedBattleMapEvenWhenAnotherSourceUsesTheSameId()
    {
        const string twoStarts = "[Basic]\nMultiplayerOnly=1\n[Header]\nWaypoint1=15,25\nWaypoint2=35,45";
        Write("INI", "CylearunMaps.ini", @"[MultiMaps]
1=Maps\Battle\冰天雪地
[Maps\Battle\冰天雪地]
GameModes=标准对决-传统");
        Write("Maps/Battle", "冰天雪地.map", twoStarts);
        Write("Maps/Custom", "围困之都.map", twoStarts);
        Write("DefaultMaps", "围困之都.map", twoStarts);
        var service = new MapCatalogService();
        var candidates = service.LoadSkirmishMaps(_game).Concat(service.LoadCustomMaps(_game))
            .Concat(service.LoadMaps(new[] { Path.Combine(_game, "DefaultMaps") })).ToArray();
        Assert.AreEqual(3, candidates.Length);

        Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var file = RaidMapFile.OpenForLaunch(candidates, new RaidMissionDefinition { MapId = "围困之都" });
        });
        using var match = RaidMapFile.OpenForLaunch(candidates, new RaidMissionDefinition { MapId = "冰天雪地" });
        Assert.AreEqual(Path.Combine(_game, "Maps", "Battle", "冰天雪地.map"), match.Map.FilePath);
        if (OperatingSystem.IsWindows())
            Assert.ThrowsException<IOException>(() => File.WriteAllText(match.Map.FilePath, "changed"));
        var destination = Path.Combine(_game, "spawnmap.ini");
        SpawnMapPreprocessor.WriteSpawnMap(match.Map.FilePath, destination, isMultiplayer: false);
        Assert.AreEqual(twoStarts, File.ReadAllText(destination));
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void RaidRejectsDeletedOrChangedMapsBeforeReplacingPreviousSpawnFiles(bool deleted)
    {
        Write("INI", "CylearunMaps.ini", @"[MultiMaps]
1=Maps\Battle\围困之都
[Maps\Battle\围困之都]
GameModes=标准对决-传统");
        const string map = "[Header]\nWaypoint1=15,25\nWaypoint2=35,45\n[Triggers]\n1=";
        Write("Maps/Battle", "围困之都.map", map + "A");
        var maps = new MapCatalogService().LoadSkirmishMaps(_game);
        var path = maps.Single().FilePath;
        if (deleted) File.Delete(path);
        else File.WriteAllText(path, map + "B");
        Write("", "spawn.ini", "previous match");
        Write("", "spawnmap.ini", "previous map");

        var error = Assert.ThrowsException<InvalidOperationException>(() =>
        {
            using var file = RaidMapFile.OpenForLaunch(maps, new RaidMissionDefinition { MapId = "围困之都" });
        });
        Assert.IsFalse(error.Message.Contains(_game));
        Assert.AreEqual("previous match", File.ReadAllText(Path.Combine(_game, "spawn.ini")));
        Assert.AreEqual("previous map", File.ReadAllText(Path.Combine(_game, "spawnmap.ini")));
    }

    [TestMethod]
    public void SiegeIsTheFirstChoiceEvenIfAnotherMapComesFirstInTheIndex()
    {
        Write("INI", "CylearunMaps.ini", @"[MultiMaps]
1=Maps\Battle\世仇
2=Maps\Battle\围困之都
[Maps\Battle\世仇]
GameModes=标准对决-传统
[Maps\Battle\围困之都]
GameModes=标准对决-传统");
        const string map = "[Header]\nNumberStartingPoints=2\nWaypoint1=1,1\nWaypoint2=2,2";
        Write("Maps/Battle", "世仇.map", map);
        Write("Maps/Battle", "围困之都.map", map);

        var maps = new MapCatalogService().LoadSkirmishMaps(_game);

        CollectionAssert.AreEqual(new[] { "围困之都", "世仇" }, maps.Select(m => m.Id).ToArray());
    }

    [TestMethod]
    public void MissingSecondStartCannotBeReplacedByAnUnrelatedLaterWaypoint()
    {
        Write("INI", "CylearunMaps.ini", @"[MultiMaps]
1=Maps\Battle\损坏的地图
[Maps\Battle\损坏的地图]
GameModes=标准对决-传统
MaxPlayers=2");
        Write("Maps/Battle", "损坏的地图.map", @"[Header]
NumberStartingPoints=3
Waypoint1=22,27
Waypoint2=0,0
Waypoint3=71,98");

        Assert.AreEqual(0, new MapCatalogService().LoadSkirmishMaps(_game).Count);
    }

    [TestMethod]
    public void IntelligenceUsesTheMapBoundsInsteadOfStretchingTheOutermostStartsToTheEdges()
    {
        Write("Maps/Battle", "海港.map", @"[Header]
StartX=200
StartY=50
Width=100
Height=80
NumberStartingPoints=2
Waypoint1=220,90
Waypoint2=275,110
[Map]
Theater=URBAN
Size=0,0,105,90
LocalSize=2,4,101,80
[Basic]
Author=小白
[Structures]
1=Neutral,CAOILD,256,58,111,0
2=Neutral,CAOILD,256,52,105,0
3=Neutral,CAHOSP,256,44,102,0
4=Neutral,GAPOWR,256,11,11,0");
        var map = new MapCatalogService().TryParseMapFile(Path.Combine(_game, "Maps/Battle/海港.map"))!;
        Assert.AreEqual(0.20, map.SpawnPoints[0].NormX, 0.001);
        Assert.AreEqual(0.50, map.SpawnPoints[0].NormY, 0.001);
        Assert.AreEqual("小白", map.Author);
        Assert.AreEqual("城市", map.Theater);
        Assert.AreEqual("105 × 90", map.SizeLabel);
        Assert.AreEqual("101 × 80", map.PlayableSizeLabel);
        Assert.AreEqual(2, map.Facilities["科技钻油井"]);
        Assert.AreEqual(1, map.Facilities["科技医院"]);
        Assert.AreEqual(2, map.Facilities.Count);
    }

    [TestMethod]
    public void EmbeddedPreviewReadsNumberedLzoChunksInRgbOrder()
    {
        // One 10-byte LZO literal block containing two pixels, red and blue-green.
        Write("Maps/Battle", "港口.map", "[Preview]\nSize=0,0,2,1\n[PreviewPack]\n2=AAQP8RAAA=\n1=CgAGABf/AA");
        var map = new MapCatalogService().TryParseMapFile(Path.Combine(_game, "Maps/Battle/港口.map"))!;
        Assert.IsNotNull(map.Preview);
        Assert.AreEqual(2, map.Preview.Width);
        Assert.AreEqual(1, map.Preview.Height);
        CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 0, 64, 255 }, map.Preview.Rgb);
    }

    [TestMethod]
    public void ConsecutivePreviewBlocksAppendWithoutOverwritingEarlierPixels()
    {
        Write("Maps/Battle", "双岛.map", "[Preview]\nSize=0,0,2,2\n[PreviewPack]\n1=CgAGAAP/AAAAQP8RAAAKAAYAAwD/AAQJJBEAAA==");
        var map = new MapCatalogService().TryParseMapFile(Path.Combine(_game, "Maps/Battle/双岛.map"))!;
        CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 0, 64, 255, 0, 255, 0, 4, 9, 36 }, map.Preview!.Rgb);
    }

    [DataTestMethod]
    [DataRow("106,61", "yAsAIAXQ5PDQ5PDQ")]
    [DataRow("65535,65535", "CgAGAAP/AAAAQP8RAAA=")]
    [DataRow("2,1", "??")]
    [DataRow("2,1", "CgAGAAP/AAAAQP8RAAE=")]
    public void DamagedPreviewLeavesTheMapBrowsable(string size, string data)
    {
        Write("Maps/Battle", "孤岛.map", $"[Preview]\nSize=0,0,{size}\n[PreviewPack]\n1={data}");
        var map = new MapCatalogService().TryParseMapFile(Path.Combine(_game, "Maps/Battle/孤岛.map"));
        Assert.IsNotNull(map);
        Assert.IsNull(map.Preview);
    }

    [TestMethod]
    public void ReloadingIntelligenceUpdatesTheBriefingButNeverAdoptsAReplacedMap()
    {
        Write("Maps/Custom", "港口.map", "[Basic]\nMultiplayerOnly=1\nAuthor=船长\n[Header]\nWaypoint1=5,20\nWaypoint2=80,30");
        var catalog = new MapCatalogService();
        var original = catalog.LoadCustomMaps(_game).Single();
        Write("Maps/Custom", "港口.intel.toml", "Author='编队'\nBriefing='注意北岸。'\n[[Landmarks]]\nX=0.25\nY=0.15\nLabel='港池'");
        var updated = MapIntelligenceFile.Refresh(original);
        Assert.AreEqual("编队", updated.Author);
        Assert.AreEqual("注意北岸。", updated.Description);
        Assert.AreEqual("港池", updated.Landmarks.Single().Label);
        Assert.AreEqual("船长", original.Author);
        Write("Maps/Custom", "港口.intel.toml", "broken=[");
        Assert.ThrowsException<InvalidDataException>(() => MapIntelligenceFile.Refresh(updated));
        Assert.AreEqual("港池", updated.Landmarks.Single().Label);
        File.Delete(Path.Combine(_game, "Maps", "Custom", "港口.intel.toml"));
        var reset = MapIntelligenceFile.Refresh(updated);
        Assert.AreEqual("船长", reset.Author);
        Assert.AreEqual(0, reset.Landmarks.Count);
        Write("Maps/Custom", "港口.map", "[Basic]\nMultiplayerOnly=1\nAuthor=船长\n[Header]\nWaypoint1=6,20\nWaypoint2=80,30");
        Assert.ThrowsException<InvalidDataException>(() => MapIntelligenceFile.Refresh(reset));
    }

    [TestMethod]
    public void SidecarAddsBriefingAndLandmarksWithoutEditingMapOrChangingCapacity()
    {
        const string original = "[Basic]\nAuthor=原作者\nMaxPlayer=4";
        Write("Maps/Battle", "群岛.map", original);
        Write("Maps/Battle", "群岛.intel.toml", @"Author=""海风""
Briefing=""关注东北渡口。""
MaxPlayer=8
[[Landmarks]]
Label=""渡口""
X=0.75
Y=0.25");
        var path = Path.Combine(_game, "Maps/Battle/群岛.map");
        var map = new MapCatalogService().TryParseMapFile(path)!;
        Assert.AreEqual("海风", map.Author);
        Assert.AreEqual("关注东北渡口。", map.Description);
        Assert.AreEqual(4, map.MaxPlayers);
        var pin = map.Landmarks.Single();
        Assert.AreEqual("渡口", pin.Label);
        Assert.AreEqual(0.75, pin.X);
        Assert.AreEqual(0.25, pin.Y);
        Assert.AreEqual(original, File.ReadAllText(path));
    }

    [TestMethod]
    [DataRow("created")]
    [DataRow("edited")]
    [DataRow("removed")]
    public void EditingNeverSilentlyReplacesAnotherAuthorsSidecar(string change)
    {
        Write("Maps/Custom", "水坝.map", "[Basic]\nAuthor=Nova");
        var path = Path.Combine(_game, "Maps/Custom/水坝.map");
        var sidecar = Path.Combine(_game, "Maps/Custom/水坝.intel.toml");
        const string first = "Author='海风'\n# A";
        const string other = "Author='海风'\n# B";
        if (change != "created") File.WriteAllText(sidecar, first);
        var edit = MapIntelligenceFile.BeginEdit(new MapCatalogService().TryParseMapFile(path)!);
        edit.Data.Briefing = "防守堤坝。";
        if (change == "removed") File.Delete(sidecar);
        else File.WriteAllText(sidecar, other);
        Assert.ThrowsException<InvalidDataException>(() => edit.Save());
        if (change == "removed") Assert.IsFalse(File.Exists(sidecar));
        else Assert.AreEqual(other, File.ReadAllText(sidecar));
        Assert.AreEqual("防守堤坝。", edit.Data.Briefing);
    }

    [TestMethod]
    public void SecondSaveOnTheSameEditAcceptsOnlyItsOwnLastWrite()
    {
        Write("Maps/Custom", "水坝.map", "[Basic]\nAuthor=Nova");
        var path = Path.Combine(_game, "Maps/Custom/水坝.map");
        var edit = MapIntelligenceFile.BeginEdit(new MapCatalogService().TryParseMapFile(path)!);
        edit.Data.Briefing = "一版";
        edit.Save();
        edit.Data.Briefing = "二版";
        edit.Save();
        Assert.AreEqual("二版", MapIntelligenceFile.Load(path).Briefing);
    }

    [TestMethod]
    public void AFullMapCanMoveAPinAndRecoverAnAccidentalDeletionInItsOriginalOrder()
    {
        Write("Maps/Custom", "峭壁.map", "[Basic]\nName=Cliff");
        var path = Path.Combine(_game, "Maps/Custom/峭壁.map");
        var edit = MapIntelligenceFile.BeginEdit(new MapCatalogService().TryParseMapFile(path)!);
        for (int i = 1; i <= 24; i++)
            edit.Data.Landmarks.Add(new MapLandmark { Label = $"路口{i}", X = i / 25d, Y = .1 });
        edit.Move(3, .7, .45);
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => edit.Move(3, double.NaN, 2));
        edit.Remove(3);
        Assert.AreEqual("路口5", edit.Data.Landmarks[3].Label);
        Assert.IsTrue(edit.CanRestore);
        Assert.AreEqual(3, edit.RestoreRemoved());
        Assert.IsFalse(edit.CanRestore);
        edit.Save();
        var pins = MapIntelligenceFile.Load(path).Landmarks;
        Assert.AreEqual(24, pins.Count);
        Assert.AreEqual("路口4", pins[3].Label);
        Assert.AreEqual(.7, pins[3].X);
        Assert.AreEqual(.45, pins[3].Y);
        Assert.AreEqual("路口5", pins[4].Label);
    }

    [TestMethod]
    public void ConflictCanBeRecoveredToANewFileWithoutTouchingTheOtherWindow()
    {
        Write("Maps/Custom", "草原.map", "[Basic]\nName=Grassland");
        var path = Path.Combine(_game, "Maps/Custom/草原.map");
        var map = new MapCatalogService().TryParseMapFile(path)!;
        var a = MapIntelligenceFile.BeginEdit(map);
        var b = MapIntelligenceFile.BeginEdit(map);
        a.Data.Author = "小江";
        a.Save();
        b.Data.Author = "阿彦";
        Assert.ThrowsException<InvalidDataException>(() => b.Save());
        string draft = Path.Combine(_game, "Maps/Custom/草原-副本.intel.toml");
        b.SaveCopy(draft);
        b.Data.Author = "不允许覆盖";
        Assert.ThrowsException<InvalidDataException>(() => b.SaveCopy(draft));
        Assert.ThrowsException<InvalidDataException>(() => b.SaveCopy(Path.Combine(_game, "原图.map")));
        Assert.ThrowsException<InvalidDataException>(() => b.Save());
        Assert.AreEqual("小江", MapIntelligenceFile.Load(path).Author);
        StringAssert.Contains(File.ReadAllText(draft), "阿彦");
        Assert.IsFalse(File.Exists(Path.Combine(_game, "原图.map")));
        Assert.AreEqual(3, Directory.GetFiles(Path.Combine(_game, "Maps/Custom")).Length);
    }

    [TestMethod]
    public void StaleEditorCannotAttachItsPinsToAChangedMap()
    {
        Write("Maps/Custom", "渡口.map", "[Basic]\nAuthor=North\nMultiplayerOnly=1");
        var path = Path.Combine(_game, "Maps/Custom/渡口.map");
        var map = new MapCatalogService().TryParseMapFile(path)!;
        var edit = MapIntelligenceFile.BeginEdit(map);
        Assert.AreEqual("North", edit.Data.Author);
        edit.Data.Briefing = "穿过西桥。";
        Write("Maps/Custom", "渡口.map", "[Basic]\nAuthor=South\nMultiplayerOnly=1");
        Assert.ThrowsException<InvalidDataException>(() => edit.Save());
        Assert.IsFalse(File.Exists(Path.Combine(_game, "Maps/Custom/渡口.intel.toml")));
        Assert.AreEqual("穿过西桥。", edit.Data.Briefing);
    }

    [TestMethod]
    public void EditorWritesOnlyItsCompanionAndPreservesGoodDataOnFailedSave()
    {
        Write("Maps/Custom", "礁石.map", "[Basic]\nName=原图");
        var map = Path.Combine(_game, "Maps/Custom/礁石.map");
        var data = new MapIntelligence { Author = "青禾", Briefing = "沿海岸推进。" };
        data.Landmarks.Add(new MapLandmark { Label = "港口", X = .15, Y = .8 });
        MapIntelligenceFile.Save(map, data);
        string intel = Path.Combine(_game, "Maps/Custom/礁石.intel.toml");
        var saved = File.ReadAllText(intel);
        StringAssert.Contains(saved, "港口");
        StringAssert.Contains(saved, "Briefing");
        data.Landmarks[0].X = double.NaN;
        Assert.ThrowsException<InvalidDataException>(() => MapIntelligenceFile.Save(map, data));
        Assert.AreEqual(saved, File.ReadAllText(intel));
        Assert.AreEqual("[Basic]\nName=原图", File.ReadAllText(map));
        Assert.AreEqual(.15, new MapCatalogService().TryParseMapFile(map)!.Landmarks.Single().X, .001);
    }

    [TestMethod]
    public void LocalCustomMapsRequireStandardGameAndUsableStartsAndStayOutOfOfficialCatalog()
    {
        const string header = "[Header]\nNumberStartingPoints=2\nWaypoint1=15,25\nWaypoint2=35,45\n";
        const string basic = "[Basic]\nOfficial=yes\nGameMode=standard,high\nMultiplayerOnly=1";
        Write("Maps/Custom", "群山.map", header + basic);
        Write("Maps/Custom", "单人.map", header + "[Basic]\nGameMode=standard\nMultiplayerOnly=0");
        Write("Maps/Custom", "任务.map", header + "[Basic]\nGameMode=mission");
        Write("Maps/Custom", "缺出生点.map", "[Header]\nWaypoint1=1,1\n" + basic);
        Write("Maps/Custom", "忽略.yrm", header + basic);
        Write("Maps/Custom/Sub", "子目录.map", header + basic);
        var service = new MapCatalogService();
        var map = service.LoadCustomMaps(_game).Single();
        Assert.AreEqual("群山", map.DisplayName);
        Assert.IsFalse(map.IsOfficial);
        Assert.AreEqual(2, map.MaxPlayers);
        CollectionAssert.AreEqual(new[] { "标准对决-传统" }, map.Modes.ToArray());
        Assert.AreEqual(0, service.LoadSkirmishMaps(_game).Count);
    }

    [TestMethod]
    public void CustomMapsWithoutGameModeRequireMultiplayerAndTwoConsecutiveStarts()
    {
        // 围困之都.map uses MultiplayerOnly without a GameMode key.
        const string starts = "[Header]\nNumberStartingPoints=2\nWaypoint1=259,82\nWaypoint2=234,56\n";
        const string multiplayer = "[Basic]\nMultiplayerOnly=1";
        Write("Maps/Custom", "老地图.map", starts + multiplayer);
        Write("Maps/Custom", "未注明用途.map", starts + "[Basic]\nName=未知");
        Write("Maps/Custom", "单机任务.map", starts + "[Basic]\nMultiplayerOnly=0");
        Write("Maps/Custom", "非传统.map", starts + multiplayer + "\nGameMode=high");
        Write("Maps/Custom", "缺二号点.map", "[Header]\nWaypoint1=259,82\nWaypoint3=254,43\n" + multiplayer);

        var map = new MapCatalogService().LoadCustomMaps(_game).Single();

        Assert.AreEqual("老地图", map.Id);
        Assert.AreEqual(2, map.MaxPlayers);
        CollectionAssert.AreEqual(new[] { "标准对决-传统" }, map.Modes.ToArray());
    }

    [TestMethod]
    public void ARepeatedStartDoesNotProvideTwoUsableCustomMapLocations()
    {
        Write("Maps/Custom", "重复点.map",
            "[Basic]\nMultiplayerOnly=yes\n[Header]\nWaypoint1=259,82\nWaypoint2=259,82\nWaypoint3=254,43");

        Assert.AreEqual(0, new MapCatalogService().LoadCustomMaps(_game).Count);
    }

    [TestMethod]
    public void CustomMapsCannotLowerTheDeclaredMinimumToFitTooFewStarts()
    {
        Write("Maps/Custom", "四人战场.map", "[Basic]\nMultiplayerOnly=1\nMinPlayer=4\n" +
            "[Header]\nNumberStartingPoints=2\nWaypoint1=15,25\nWaypoint2=35,45");
        var catalog = new MapCatalogService();
        var editorMap = catalog.TryParseMapFile(Path.Combine(_game, "Maps/Custom/四人战场.map"))!;

        StringAssert.Contains(editorMap.CustomSkirmishWarning, "至少 4 个");
        Assert.AreEqual(0, catalog.LoadCustomMaps(_game).Count);
    }

    [DataTestMethod]
    [DataRow("MultiplayerOnly=0", "Waypoint2=234,56", "多人")]
    [DataRow("MultiplayerOnly=1\nGameMode=high", "Waypoint2=234,56", "标准")]
    [DataRow("MultiplayerOnly=1", "Waypoint3=234,56", "出生点")]
    [DataRow("MultiplayerOnly=1", "Waypoint2=259,82", "出生点")]
    [DataRow("MultiplayerOnly=1", "Waypoint2=234,56", "")]
    public void EditorCanExplainWhyAMapWillNotAppearInCustomSkirmishes(
        string settings, string secondStart, string reason)
    {
        Write("Maps/Custom", "预检.map", $"[Basic]\n{settings}\n[Header]\nWaypoint1=259,82\n{secondStart}");
        var catalog = new MapCatalogService();
        var map = catalog.TryParseMapFile(Path.Combine(_game, "Maps/Custom/预检.map"))!;

        if (reason.Length == 0) Assert.AreEqual("", map.CustomSkirmishWarning);
        else StringAssert.Contains(map.CustomSkirmishWarning, reason);
        Assert.AreEqual(reason.Length == 0 ? 1 : 0, catalog.LoadCustomMaps(_game).Count);
    }

    private void Write(string folder, string name, string contents)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_game, folder));
        File.WriteAllText(Path.Combine(directory.FullName, name), contents);
    }
}
