using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class XnaMapRuleParityTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "XnaParity-" + Guid.NewGuid().ToString("N"));

    [TestInitialize]
    public void Init() => Directory.CreateDirectory(_root);

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Write(string relativePath, string content)
    {
        string full = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    [TestMethod]
    public void ExtraIniNameAppliesAfterMapAndBeforeModeCodeAndEntersRuleHash()
    {
        Write("INI/LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\Arena
[标准对决-传统]
MapCodeIniName=Standard.ini
[Maps\Battle\Arena]
GameModes=标准对决-传统
ExtraININame=ArenaExtra.ini");
        string mapPath = Write("Maps/Battle/Arena.map", @"[Header]
Waypoint1=20,30
Waypoint2=60,90
[E1]
Strength=100
Cost=100
Sight=4");
        Write("INI/Map Code/ArenaExtra.ini", @"[E1]
Strength=250
Cost=150");
        Write("INI/Map Code/Standard.ini", @"[E1]
Cost=200");

        var map = new MapCatalogService().LoadSkirmishMaps(_root).Single();
        var options = new GameMatchOptions();
        var hostRules = MatchRuleFiles.Load(_root, map, options, network: true);
        var merged = IniDocument.Parse(Encoding.ASCII.GetString(hostRules.Apply(File.ReadAllBytes(mapPath))));

        // ExtraIniName overrides map (Strength 100 -> 250), mode overrides ExtraIniName (Cost 150 -> 200), untouched map key stays (Sight=4).
        Assert.AreEqual("250", merged.GetValue("E1", "Strength"));
        Assert.AreEqual("200", merged.GetValue("E1", "Cost"));
        Assert.AreEqual("4", merged.GetValue("E1", "Sight"));

        // Changing ExtraIniName content must invalidate R2 RuleHash on guest.
        var published = options with { RuleHash = hostRules.Hash };
        Write("INI/Map Code/ArenaExtra.ini", @"[E1]
Strength=300
Cost=150");
        Assert.ThrowsException<InvalidOperationException>(() =>
            MatchRuleFiles.Load(_root, map, published, network: true));

        // Custom map [Basic] ExtraIniName also resolves under INI\Map Code\ and rejects path traversal.
        Write("Maps/Custom/CustomArena.map", @"[Basic]
MultiplayerOnly=1
ExtraIniName=ArenaExtra.ini
[Header]
Waypoint1=20,30
Waypoint2=60,90");
        var customMap = new MapCatalogService().LoadCustomMaps(_root).Single();
        var customMerged = IniDocument.Parse(Encoding.ASCII.GetString(
            MatchRuleFiles.Load(_root, customMap, new(), network: true).Apply(Array.Empty<byte>())));
        Assert.AreEqual("300", customMerged.GetValue("E1", "Strength"));

        Write("Maps/Custom/BadExtra.map", @"[Basic]
MultiplayerOnly=1
ExtraIniName=..\Escape.ini
[Header]
Waypoint1=20,30
Waypoint2=60,90");
        var badCustom = new MapCatalogService().LoadCustomMaps(_root).Single(m => m.Id == "BadExtra");
        Assert.ThrowsException<InvalidOperationException>(() =>
            MatchRuleFiles.Load(_root, badCustom, new(), network: true));
    }

    [TestMethod]
    public void OptionGameModeIncludesMergesModeSpecificIncludeStripsDirectiveAndEntersRuleHash()
    {
        Write("INI/LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\Arena
[标准对决-传统]
[小队对决]
[UnsafeMode]
[Maps\Battle\Arena]
GameModes=标准对决-传统,小队对决,UnsafeMode");
        Write("Maps/Battle/Arena.map", @"[Header]
Waypoint1=20,30
Waypoint2=60,90
[General]
TeamDelays=900,1200,1500");
        Write("INI/Game Options/BrutalAI.ini", @"[General]
TeamDelays=500,1000,1500
AIVirtualPurifiers=10,10,10
[GameModeIncludes]
小队对决=INI\Map Code\BrutalTeam.ini
UnsafeMode=..\Escape.ini");
        Write("INI/Map Code/BrutalTeam.ini", @"[General]
TeamDelays=250,500,750
TeamBonus=yes");

        var map = new MapCatalogService().LoadSkirmishMaps(_root).Single();

        // Traditional mode: applies BrutalAI.ini, ignores 小队对决 include, and strips [GameModeIncludes] from output.
        var traditionalOut = Encoding.ASCII.GetString(MatchRuleFiles.Load(
            _root, map, new GameMatchOptions { BrutalAi = true }, network: true).Apply(Array.Empty<byte>()));
        Assert.IsFalse(traditionalOut.Contains("GameModeIncludes", StringComparison.OrdinalIgnoreCase));
        var traditionalIni = IniDocument.Parse(traditionalOut);
        Assert.AreEqual("500,1000,1500", traditionalIni.GetValue("General", "TeamDelays"));
        Assert.AreEqual("", traditionalIni.GetValue("General", "TeamBonus"));

        // 小队对决 mode: applies BrutalAI.ini first, then INI\Map Code\BrutalTeam.ini overriding TeamDelays while keeping AIVirtualPurifiers.
        var teamOpts = new GameMatchOptions { GameMode = "小队对决", BrutalAi = true };
        var hostTeam = MatchRuleFiles.Load(_root, map, teamOpts, network: true);
        var teamOut = Encoding.ASCII.GetString(hostTeam.Apply(Array.Empty<byte>()));
        Assert.IsFalse(teamOut.Contains("GameModeIncludes", StringComparison.OrdinalIgnoreCase));
        var teamIni = IniDocument.Parse(teamOut);
        Assert.AreEqual("250,500,750", teamIni.GetValue("General", "TeamDelays"));
        Assert.AreEqual("10,10,10", teamIni.GetValue("General", "AIVirtualPurifiers"));
        Assert.AreEqual("yes", teamIni.GetValue("General", "TeamBonus"));

        // R2 RuleHash includes the [GameModeIncludes] target INI content.
        var guestOpts = teamOpts with { RuleHash = hostTeam.Hash };
        Write("INI/Map Code/BrutalTeam.ini", @"[General]
TeamDelays=100,200,300
TeamBonus=yes");
        Assert.ThrowsException<InvalidOperationException>(() =>
            MatchRuleFiles.Load(_root, map, guestOpts, network: true));

        // Unsafe [GameModeIncludes] path outside game root is rejected.
        Assert.ThrowsException<InvalidOperationException>(() =>
            MatchRuleFiles.Load(_root, map, new GameMatchOptions { GameMode = "UnsafeMode", BrutalAi = true }, network: true));
    }

    [TestMethod]
    public void ReplaceMapDirectivesRemapAndDeleteObjectsInXnaLayerOrderAndEnterRuleHash()
    {
        Write("INI/LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\Arena
[标准对决-传统]
MapCodeIniName=Mode.ini
[Maps\Battle\Arena]
GameModes=标准对决-传统");
        Write("Maps/Battle/Arena.map", "[Header]\r\nWaypoint1=20,30\r\nWaypoint2=60,90\r\n");

        // Mode INI remaps all 5 XNA object categories, deletes CAOILD, and adds unit 99=MTNK AFTER its own ReplaceMapUnits.
        Write("INI/Map Code/Mode.ini", @"[ReplaceMapAircraft]
ORCA=BEAG
[ReplaceMapInfantry]
E1=E2
[ReplaceMapUnits]
MTNK=HTNK
[ReplaceMapStructures]
GAPOWR=NAPOWR
CAOILD=
[ReplaceMapTerrain]
TREE01=TIBTRE01
TREE02=
[Units]
99=Neutral,MTNK,256,10,20,64,Guard,None");

        // Option INI (BrutalAI) chains HTNK->APOC and remaps Mode.ini's added 99=MTNK->LTNK.
        Write("INI/Game Options/BrutalAI.ini", @"[ReplaceMapUnits]
HTNK=APOC
MTNK=LTNK");

        var source = Encoding.Latin1.GetBytes(
            "[Basic]\r\nName=\xD6\xD0\r\n" +
            "[Aircraft]\r\n0=Americans,ORCA,256,40,40,0,Guard,None\r\n" +
            "[Infantry]\r\n0=Americans,E1,256,52,61,0,Guard,0,None,0,1,0\r\n" +
            "[Units]\r\n0=Neutral,MTNK,256,50,60,128,Guard,None\r\n1=Neutral,HARV,256,55,65,128,Harvest,None\r\n" +
            "[Structures]\r\n0=Americans,GAPOWR,256,64,64,0,None,1,0,1,1,0,GAPOWRUP,None,None,1,0\r\n1=Neutral,CAOILD,256,70,70,0,None,1,0,0\r\n" +
            "[Terrain]\r\n114088=TREE01\r\n115089=TREE02\r\n116090=TREE03\r\n");

        var map = new MapCatalogService().LoadSkirmishMaps(_root).Single();
        var opts = new GameMatchOptions { BrutalAi = true };
        var host = MatchRuleFiles.Load(_root, map, opts, network: true);
        var output = Encoding.Latin1.GetString(host.Apply(source));

        Assert.IsFalse(output.Contains("ReplaceMap", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(output, "Name=\xD6\xD0\r\n");

        var parsed = IniDocument.Parse(output);
        Assert.AreEqual("Americans,BEAG,256,40,40,0,Guard,None", parsed.GetValue("Aircraft", "0"));
        Assert.AreEqual("Americans,E2,256,52,61,0,Guard,0,None,0,1,0", parsed.GetValue("Infantry", "0"));
        // Map's MTNK -> HTNK (Mode.ini) -> APOC (BrutalAI.ini); Mode.ini's own [Units] 99=MTNK -> LTNK (BrutalAI.ini).
        Assert.AreEqual("Neutral,APOC,256,50,60,128,Guard,None", parsed.GetValue("Units", "0"));
        Assert.AreEqual("Neutral,HARV,256,55,65,128,Harvest,None", parsed.GetValue("Units", "1"));
        Assert.AreEqual("Neutral,LTNK,256,10,20,64,Guard,None", parsed.GetValue("Units", "99"));
        // Upgrading GAPOWR must not corrupt GAPOWRUP upgrade ID; empty replacement leaves empty key value.
        Assert.AreEqual("Americans,NAPOWR,256,64,64,0,None,1,0,1,1,0,GAPOWRUP,None,None,1,0", parsed.GetValue("Structures", "0"));
        Assert.IsTrue(parsed.GetSection("Structures")!.ContainsKey("1"));
        Assert.AreEqual("", parsed.GetValue("Structures", "1"));
        Assert.AreEqual("TIBTRE01", parsed.GetValue("Terrain", "114088"));
        Assert.IsTrue(parsed.GetSection("Terrain")!.ContainsKey("115089"));
        Assert.AreEqual("", parsed.GetValue("Terrain", "115089"));
        Assert.AreEqual("TREE03", parsed.GetValue("Terrain", "116090"));

        // Changing a ReplaceMap-only file must change R2 RuleHash and reject mismatched peers.
        var published = opts with { RuleHash = host.Hash };
        Write("INI/Game Options/BrutalAI.ini", @"[ReplaceMapUnits]
HTNK=V3
MTNK=LTNK");
        Assert.ThrowsException<InvalidOperationException>(() =>
            MatchRuleFiles.Load(_root, map, published, network: true));
    }

    [TestMethod]
    public void CatalogLoadsIndexedSurvivalAndGatesTestModeMapsByBuildConfiguration()
    {
        Write("ruleslc.ini", "[General]");
        Write("INI/LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\无限岛
1001=Maps\Survival\SURVIVAL
9993=Maps\Test\开箱子
[标准对决-传统]
ForcedSpawnIniOptions=标准对决-传统ForcedSpawnIniOptions
[标准对决-传统ForcedSpawnIniOptions]
GameMode=1
[测试]
ForcedSpawnIniOptions=测试ForcedSpawnIniOptions
[测试ForcedSpawnIniOptions]
GameMode=1
[Survival]
UIName=绝境逢生
[Maps\Battle\无限岛]
GameModes=标准对决-传统
MaxPlayers=2
Description=[2] 无限岛
[Maps\Survival\SURVIVAL]
GameModes=Survival
MinPlayers=1
MaxPlayers=4
IsCoopMission=true
Description=[4] 坚守-军事封锁
Briefing=生存模式测试地图
Author=StarForge
[Maps\Test\开箱子]
GameModes=测试
MinPlayers=1
MaxPlayers=1
Description=[1] 随机工具箱测试地图");

        Write("Maps/Battle/无限岛.map", "[Header]\nWaypoint1=20,30\nWaypoint2=60,90");
        Write("Maps/Survival/SURVIVAL.map", "[Header]\nWaypoint1=104,93\nWaypoint2=96,93\nWaypoint3=104,107\nWaypoint4=96,107");
        Write("Maps/Test/开箱子.map", "[Basic]\nMinPlayer=2\nMaxPlayer=2\n[Header]\nNumberStartingPoints=1\nWaypoint1=256,41");
        Write("Maps/Custom/不应计入官方.map", "[Basic]\nMultiplayerOnly=1\n[Header]\nWaypoint1=20,30\nWaypoint2=60,90");

        var maps = new MapCatalogService().LoadSkirmishMaps(_root);
        var survival = maps.SingleOrDefault(m => m.Id == "SURVIVAL");
        Assert.IsNotNull(survival);
        Assert.AreEqual(1, survival.MinPlayers);
        Assert.AreEqual(4, survival.MaxPlayers);
        Assert.AreEqual("StarForge", survival.Author);
        Assert.AreEqual("生存模式测试地图", survival.Description);

        var idDoc = SpawnIniBuilder.BuildSkirmishIni(
            new[] { new PlayerSlot { State = SlotState.Human, Username = "Player" } },
            new GameMatchOptions { GameMode = "Survival" }, survival, randomSeed: 42);
        Assert.AreEqual(@"Maps\Survival\SURVIVAL", idDoc.GetValue("Settings", "MapID"));
        Assert.AreEqual("[4] 坚守-军事封锁", idDoc.GetValue("Settings", "UIMapName"));

#if DEBUG || DEVELOPER
        var crateTest = maps.SingleOrDefault(m => m.Id == "开箱子");
        Assert.IsNotNull(crateTest);
        Assert.AreEqual(1, crateTest.MinPlayers);
        Assert.AreEqual(1, crateTest.MaxPlayers);
        CollectionAssert.Contains(GameModeCatalog.Candidates(maps).ToArray(), "测试");
#else
        Assert.IsNull(maps.SingleOrDefault(m => m.Id == "开箱子"));
        CollectionAssert.DoesNotContain(GameModeCatalog.Candidates(maps).ToArray(), "测试");
#endif
    }

    [TestMethod]
    public void GameOptionsIniDrivesSidesInternalIndicesColorsAndRandomSelectorsWithBuiltInFallback()
    {
        // Fallback without GameOptions.ini: CY 11 sides (1..11) & 14 CY colors; LC 6 sides (0..5) & 14 LC colors.
        var cyFallback = FactionCatalog.Load(_root);
        Assert.AreEqual(11, cyFallback.Sides.Count);
        Assert.AreEqual("#EEEEEE", cyFallback.Colors[0].Hex);
        Write("ruleslc.ini", "[General]");
        var lcFallback = FactionCatalog.Load(_root);
        CollectionAssert.AreEqual(new[] { "盟军", "回声", "苏联", "俄罗斯", "军团", "教会" },
            lcFallback.Sides.Select(s => s.NameZh).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5 },
            lcFallback.Sides.Select(s => s.SideIndex).ToArray());
        Assert.AreEqual("#820A00", lcFallback.Colors[0].Hex);

        // Custom GameOptions.ini overrides Sides, InternalSideIndices, SpectatorInternalSideIndex, RandomSelectors, MPColors.
        Write("Resources/GameOptions.ini", @"[General]
Sides=盟军,回声,苏联,异端
InternalSideIndices=10,20,30,40,99
SpectatorInternalSideIndex=77

[RandomSelectors]
随机北方=1,2,2,9
单阵营无效=0,9
格式错误=0,bad,1

[MPColors]
金黄=255,223,94,3
赤红=222,0,0,7
海蓝=39,60,179,11");
        Write("INI/LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\Arena
[标准对决-传统]
[Maps\Battle\Arena]
GameModes=标准对决-传统");
        Write("Maps/Battle/Arena.map", "[Header]\nWaypoint1=20,30\nWaypoint2=60,90\nWaypoint3=80,50");

        var loaded = FactionCatalog.Load(_root);
        CollectionAssert.AreEqual(new[] { "allied", "echo", "soviet", "异端" },
            loaded.Sides.Select(s => s.Id).ToArray());
        CollectionAssert.AreEqual(new[] { 10, 20, 30, 40 },
            loaded.Sides.Select(s => s.SideIndex).ToArray());
        Assert.AreEqual(1, loaded.RandomSelectors.Count);
        Assert.AreEqual("随机北方", loaded.RandomSelectors[0].NameZh);
        CollectionAssert.AreEqual(new[] { 1, 2, 2 }, loaded.RandomSelectors[0].RandomSideIndices.ToArray());
        CollectionAssert.AreEqual(new[]
        {
            new YrColorPalette.ColorOption(3, "金黄", "#FFDF5E"),
            new YrColorPalette.ColorOption(7, "赤红", "#DE0000"),
            new YrColorPalette.ColorOption(11, "海蓝", "#273CB3")
        }, YrColorPalette.Load(_root).ToArray());

        var map = new MapCatalogService().LoadSkirmishMaps(_root).Single();
        var rolledSides = new HashSet<int>();
        for (int seed = 1; seed <= 20; seed++)
        {
            var slots = new[]
            {
                new PlayerSlot { State = SlotState.Human, Username = "Player", FactionId = "随机北方", ColorIndex = -1 },
                new PlayerSlot { State = SlotState.Bot, FactionId = "异端", ColorIndex = -1 }
            };
            var ini = SpawnIniBuilder.BuildSkirmishIni(slots, new(), map, randomSeed: seed);
            rolledSides.Add(ini.GetInt("Settings", "Side", -1));
            Assert.AreEqual("40", ini.GetValue("HouseCountries", "Multi2"));
            Assert.AreEqual("3", ini.GetValue("Settings", "Color"));
            Assert.AreEqual("7", ini.GetValue("HouseColors", "Multi2"));
        }
        CollectionAssert.AreEquivalent(new[] { 20, 30 }, rolledSides.ToArray());

        var watchSlots = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Viewer", FactionId = "observer", ColorIndex = 3 },
            new PlayerSlot { State = SlotState.Bot, FactionId = "allied", ColorIndex = 7 },
            new PlayerSlot { State = SlotState.Bot, FactionId = "echo", ColorIndex = 11 }
        };
        var watchIni = SpawnIniBuilder.BuildSkirmishIni(watchSlots, new(), map, randomSeed: 5);
        Assert.AreEqual("77", watchIni.GetValue("Settings", "Side"));

        // Omitted InternalSideIndices defaults to 0..N-1 per XNA PlayerHouseInfo.InternalSideIndex.
        Write("Resources/GameOptions.ini", "[General]\nSides=GDI,Nod");
        var zeroBased = FactionCatalog.Load(_root);
        CollectionAssert.AreEqual(new[] { 0, 1 }, zeroBased.Sides.Select(s => s.SideIndex).ToArray());
    }

    [TestMethod]
    public void LightConeSurvivalLaunchesInSkirmishWithCoopEnemyHousesAlliancesAndForcedRules()
    {
        // Golden fixture from real LC LightConeMaps.ini [Survival] + [Maps\Survival\SURVIVAL], GameOptions.ini, GameLobbyBase.ini, and Survival.ini.
        Write("ruleslc.ini", "[General]");
        Write("Resources/GameOptions.ini", @"[General]
Sides=盟军,回声,苏联,俄罗斯,军团,教会
InternalSideIndices=0,1,2,3,4,5,6
SpectatorInternalSideIndex=0
[ForcedSpawnIniOptions]
FogOfWar=No");
        Write("Resources/GameLobbyBase.ini", @"[cmbStartingUnits]
Items=10,9,8,7,6,5,4,3,2,1,0
[cmbCredits]
Items=50000,45000,40000,35000,30000,25000,20000,15000,10000");
        Write("INI/Map Code/Survival.ini", "; Survival\r\n\r\n\r\n;END;");
        Write("INI/Game Options/NavalCombat.ini", "[GAYARD]\nTechLevel=11\nAIBuildsThis=no");
        Write("INI/LightConeMaps.ini", @"[MultiMaps]
1001=Maps\Survival\SURVIVAL

[DisableNavalForcedOptions]
chkNavalCombat=false

[Survival]
UIName=绝境逢生
CustomIniPath=INI\Map Code\Survival.ini
ForcedOptions=SurvivalForcedOptions
ForcedSpawnIniOptions=SurvivalForcedSpawnIniOptions
CoopDifficultyLevel=0
HumanPlayersOnly=true

[SurvivalForcedOptions]
chkShortGame=false
chkFreeRadar=false
chkIngameAllying=false
chkBuildOffAlly=true
chkRedeplMCV=true
cmbStartingUnits=10
cmbCombatTime=0

[SurvivalForcedSpawnIniOptions]
cmbCredits=4
cmbGameSpeedCap=2
cmbSuperweapons=0

[Maps\Survival\SURVIVAL]
EnforceMaxPlayers=True
GameModes=Survival
MinPlayers=1
MaxPlayers=4
Description=[4] 坚守-军事封锁
Size=0,0,100,100
LocalSize=3,5,94,89
PreviewSize=639,322
Waypoint0=104093
Waypoint1=96093
Waypoint2=104107
Waypoint3=96107
IsCoopMission=true
Briefing=生存模式测试地图
EnemyHouse0=0,11,4
EnemyHouse1=0,11,5
EnemyHouse2=0,11,6
ForcedOptions=DisableNavalForcedOptions
Author=StarForge");
        string mapPath = Write("Maps/Survival/SURVIVAL.map", @"[Header]
NumberStartingPoints=4
Waypoint1=104,93
Waypoint2=96,93
Waypoint3=104,107
Waypoint4=96,107
[Basic]
Name=Survival Defense");

        var survival = new MapCatalogService().LoadSkirmishMaps(_root).Single();
        var options = new GameMatchOptions { GameMode = "Survival", Credits = 15000, Fps = 30 };

        // Solo human skirmish (0 user bots) succeeds because IsCoopMission=true & MinPlayers=1.
        var solo = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Player1", FactionId = "echo", ColorIndex = 3, SpawnLocation = 2, Team = PlayerTeam.None }
        };
        var spawn = SpawnIniBuilder.BuildSkirmishIni(solo, options, survival, randomSeed: 123);

        Assert.AreEqual("绝境逢生", spawn.GetValue("Settings", "UIGameMode"));
        Assert.AreEqual("[4] 坚守-军事封锁", spawn.GetValue("Settings", "UIMapName"));
        Assert.AreEqual(@"Maps\Survival\SURVIVAL", spawn.GetValue("Settings", "MapID"));
        Assert.AreEqual("1", spawn.GetValue("Settings", "PlayerCount"));
        Assert.AreEqual("3", spawn.GetValue("Settings", "AIPlayers"));
        Assert.AreEqual("1", spawn.GetValue("Settings", "Side"));
        Assert.AreEqual("3", spawn.GetValue("Settings", "Color"));
        Assert.AreEqual("False", spawn.GetValue("Settings", "ShortGame"));
        Assert.AreEqual("False", spawn.GetValue("Settings", "AlliesAllowed"));
        Assert.AreEqual("True", spawn.GetValue("Settings", "BuildOffAlly"));
        Assert.AreEqual("True", spawn.GetValue("Settings", "MCVRedeploy"));
        Assert.AreEqual("0", spawn.GetValue("Settings", "UnitCount"));
        Assert.AreEqual("No", spawn.GetValue("Settings", "FogOfWar"));

        // Player1 is Multi1 at waypoint 1 (2 - 1); EnemyHouse0..2 are Multi2..Multi4 at waypoints 4, 5, 6 with side 0, color 11, handicap 0.
        Assert.AreEqual("1", spawn.GetValue("SpawnLocations", "Multi1"));
        Assert.IsFalse(spawn.ContainsSection("Multi1_Alliances"));
        for (int i = 0; i < 3; i++)
        {
            string tag = $"Multi{i + 2}";
            Assert.AreEqual("0", spawn.GetValue("HouseHandicaps", tag));
            Assert.AreEqual("0", spawn.GetValue("HouseCountries", tag));
            Assert.AreEqual("11", spawn.GetValue("HouseColors", tag));
            Assert.AreEqual((4 + i).ToString(), spawn.GetValue("SpawnLocations", tag));
        }
        // Enemy houses Multi2..Multi4 (indices 1, 2, 3) are mutually allied.
        Assert.AreEqual("2", spawn.GetValue("Multi2_Alliances", "HouseAllyOne"));
        Assert.AreEqual("3", spawn.GetValue("Multi2_Alliances", "HouseAllyTwo"));
        Assert.AreEqual("1", spawn.GetValue("Multi3_Alliances", "HouseAllyOne"));
        Assert.AreEqual("3", spawn.GetValue("Multi3_Alliances", "HouseAllyTwo"));
        Assert.AreEqual("1", spawn.GetValue("Multi4_Alliances", "HouseAllyOne"));
        Assert.AreEqual("2", spawn.GetValue("Multi4_Alliances", "HouseAllyTwo"));

        // Comment-only Survival.ini + DisableNavalForcedOptions must merge cleanly for spawnmap.ini.
        var rules = MatchRuleFiles.Load(_root, survival, options, network: false);
        var mapCopy = IniDocument.Parse(Encoding.ASCII.GetString(rules.Apply(File.ReadAllBytes(mapPath))));
        Assert.AreEqual("11", mapCopy.GetValue("GAYARD", "TechLevel"));

        // HumanPlayersOnly=true rejects user AI slots; IsCoopMission=true rejects spectators.
        var withBot = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Player1", FactionId = "echo", ColorIndex = 3 },
            new PlayerSlot { State = SlotState.Bot, FactionId = "allied", ColorIndex = 1 }
        };
        Assert.ThrowsException<InvalidOperationException>(() =>
            SpawnIniBuilder.BuildSkirmishIni(withBot, options, survival, randomSeed: 123));

        var withObserver = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Viewer", FactionId = "observer", ColorIndex = 3 }
        };
        Assert.ThrowsException<InvalidOperationException>(() =>
            SpawnIniBuilder.BuildSkirmishIni(withObserver, options, survival, randomSeed: 123));
    }

    [TestMethod]
    public void CoopSupportsAllyHousesDifficultyMultiplayerOnlyAndDisallowedSidesAndColors()
    {
        Write("ruleslc.ini", "[General]");
        Write("Resources/GameOptions.ini", @"[General]
Sides=盟军,回声,苏联,俄罗斯,军团,教会
InternalSideIndices=0,1,2,3,4,5");
        Write("INI/LightConeMaps.ini", @"[MultiMaps]
1=Maps\Survival\JointOps
[CoopNet]
CoopDifficultyLevel=2
MultiplayerOnly=true
DisallowedPlayerSides=0,1,2,3
[Maps\Survival\JointOps]
GameModes=CoopNet
MinPlayers=1
MaxPlayers=2
IsCoopMission=true
DisallowedPlayerSides=4
DisallowedPlayerColors=0,1,2
AllyHouse0=1,8,2
EnemyHouse0=2,11,3");
        Write("Maps/Survival/JointOps.map", "[Header]\nWaypoint1=20,30\nWaypoint2=60,90");

        var map = new MapCatalogService().LoadSkirmishMaps(_root).Single();
        var opts = new GameMatchOptions { GameMode = "CoopNet" };

        // MultiplayerOnly=true blocks local skirmish even with two opposing seats, but allows network session!
        var localSeats = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Host", Team = PlayerTeam.A },
            new PlayerSlot { State = SlotState.Bot, Team = PlayerTeam.B }
        };
        var mpOnlyErr = Assert.ThrowsException<InvalidOperationException>(() =>
            SpawnIniBuilder.BuildSkirmishIni(localSeats, opts, map, randomSeed: 7));
        StringAssert.Contains(mpOnlyErr.Message, "联机");

        // In network co-op: 2 humans on different teams are forced onto Team A + allied with AllyHouse0 (Multi3),
        // AutoSurrender=False is written, only side 5 (教会) is allowed (0..3 disallowed by mode, 4 by map),
        // and disallowed colors 0,1,2 are skipped in favor of 3 and 4!
        var pair = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Host", IsLocalPlayer = true, FactionId = "random", ColorIndex = 0, SpawnLocation = 1, Team = PlayerTeam.B },
            new PlayerSlot { State = SlotState.Human, Username = "Mate", FactionId = "allied", ColorIndex = 1, SpawnLocation = 2, Team = PlayerTeam.C }
        };
        var room = new MultiplayerRoomInfo { ChannelName = "#lc-coop", HostName = "Host", GameMode = "CoopNet", MaxPlayers = 2 };
        RoomLaunchReadiness.CheckCapacity(room, map, pair);
        var netIni = SpawnIniBuilder.BuildMatchIni(pair, opts, map, isSinglePlayer: false, randomSeed: 99,
            networkSession: new NetworkMatchSessionConfig { LocalPlayerName = "Host", IsHost = true, GameId = 10, LocalPort = 5000 });
        RoomLaunchReadiness.CheckCapacity(room, map, netIni);

        Assert.AreEqual("2", netIni.GetValue("Settings", "PlayerCount"));
        Assert.AreEqual("2", netIni.GetValue("Settings", "AIPlayers"));
        Assert.AreEqual("False", netIni.GetValue("Settings", "AutoSurrender"));
        Assert.AreEqual("5", netIni.GetValue("Settings", "Side"));
        Assert.AreEqual("5", netIni.GetValue("Other1", "Side"));
        Assert.AreEqual("3", netIni.GetValue("Settings", "Color"));
        Assert.AreEqual("4", netIni.GetValue("Other1", "Color"));

        // Multi3 is AllyHouse0 (side 1, color 8, waypoint 2, handicap 2); Multi4 is EnemyHouse0 (side 2, color 11, waypoint 3, handicap 2).
        Assert.AreEqual("2", netIni.GetValue("HouseHandicaps", "Multi3"));
        Assert.AreEqual("1", netIni.GetValue("HouseCountries", "Multi3"));
        Assert.AreEqual("8", netIni.GetValue("HouseColors", "Multi3"));
        Assert.AreEqual("2", netIni.GetValue("SpawnLocations", "Multi3"));
        Assert.AreEqual("2", netIni.GetValue("HouseHandicaps", "Multi4"));
        Assert.AreEqual("2", netIni.GetValue("HouseCountries", "Multi4"));
        Assert.AreEqual("11", netIni.GetValue("HouseColors", "Multi4"));
        Assert.AreEqual("3", netIni.GetValue("SpawnLocations", "Multi4"));

        // Multi1 (0), Multi2 (1), and AllyHouse0 Multi3 (2) are all mutually allied; EnemyHouse0 Multi4 (3) has no allies.
        Assert.AreEqual("1", netIni.GetValue("Multi1_Alliances", "HouseAllyOne"));
        Assert.AreEqual("2", netIni.GetValue("Multi1_Alliances", "HouseAllyTwo"));
        Assert.AreEqual("0", netIni.GetValue("Multi2_Alliances", "HouseAllyOne"));
        Assert.AreEqual("2", netIni.GetValue("Multi2_Alliances", "HouseAllyTwo"));
        Assert.AreEqual("0", netIni.GetValue("Multi3_Alliances", "HouseAllyOne"));
        Assert.AreEqual("1", netIni.GetValue("Multi3_Alliances", "HouseAllyTwo"));
        Assert.IsFalse(netIni.ContainsSection("Multi4_Alliances"));
    }
}
