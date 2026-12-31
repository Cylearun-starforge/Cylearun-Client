#if DEBUG || DEVELOPER
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class DiagnosticsWorkbenchTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cy-f12-" + Guid.NewGuid().ToString("N"));

    [TestInitialize]
    public void Setup() => Directory.CreateDirectory(_root);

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
    public void ScanGameOptionsFindsNestedIniFilesInDeterministicOrderAndSkipsJunctions()
    {
        Write(@"INI\Game Options\DebugMode.ini", "[#include]\r\n9999=INI\\Debug\\DebugINI.ini\r\n");
        Write(@"INI\Game Options\SWAll.ini", "");
        Write(@"INI\Game Options\ConYard Start.ini", "[Americans]\r\nStartInMultiplayer.WithConst=yes\r\n");
        Write(@"INI\Game Options\RB\RandomBoxGO_1.ini", "[#include]\r\nRBGO01=RandomBoxGO_A.ini");
        Write(@"INI\Game Options\Time Light\Night.ini", "[Lighting]\r\nAmbient=0.280000\r\n");
        Write(@"INI\Game Options\notes.txt", "ignore non-ini");

        string external = Path.Combine(_root, "OutsideTarget");
        Directory.CreateDirectory(external);
        File.WriteAllText(Path.Combine(external, "Injected.ini"), "[General]\r\nHack=1\r\n");
        string junction = Path.Combine(_root, "INI", "Game Options", "Linked");
        CreateJunction(junction, external);

        try
        {
            var scanned = RuleOverlayCatalog.ScanGameOptions(_root);
            CollectionAssert.AreEqual(new[]
            {
                @"INI\Game Options\ConYard Start.ini",
                @"INI\Game Options\DebugMode.ini",
                @"INI\Game Options\RB\RandomBoxGO_1.ini",
                @"INI\Game Options\SWAll.ini",
                @"INI\Game Options\Time Light\Night.ini"
            }, scanned.Select(x => x.RelativePath).ToArray());

            CollectionAssert.AreEqual(new[]
            {
                "ConYard Start.ini",
                "DebugMode.ini",
                @"RB\RandomBoxGO_1.ini",
                "SWAll.ini",
                @"Time Light\Night.ini"
            }, scanned.Select(x => x.DisplayName).ToArray());
            Assert.IsTrue(scanned.All(x => !x.IsCustom));
        }
        finally
        {
            if (Directory.Exists(junction)) Directory.Delete(junction);
        }
    }

    [TestMethod]
    public void ResolveUnderRootAcceptsInRootIniAndRejectsOutsideOrLinkedFiles()
    {
        string custom = Write(@"INI\Custom\Experimental.ini", "[GACNST]\r\nStrength=2500\r\n");
        string builtIn = Write(@"INI\Game Options\Limited MCV.ini", "[AMCV]\r\nBuildLimitGroup.Nums=1\r\n");
        string txt = Write(@"INI\Custom\readme.txt", "not ini");

        var resolvedCustom = RuleOverlayCatalog.ResolveUnderRoot(_root, custom);
        Assert.AreEqual(@"INI\Custom\Experimental.ini", resolvedCustom.RelativePath);
        Assert.AreEqual(@"INI\Custom\Experimental.ini", resolvedCustom.DisplayName);
        Assert.IsTrue(resolvedCustom.IsCustom);

        var resolvedBuiltIn = RuleOverlayCatalog.ResolveUnderRoot(_root, builtIn);
        Assert.AreEqual(@"INI\Game Options\Limited MCV.ini", resolvedBuiltIn.RelativePath);
        Assert.AreEqual("Limited MCV.ini", resolvedBuiltIn.DisplayName);
        Assert.IsFalse(resolvedBuiltIn.IsCustom);

        string outsideDir = Path.Combine(Path.GetTempPath(), "cy-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outsideDir);
        string outsideIni = Path.Combine(outsideDir, "Outside.ini");
        File.WriteAllText(outsideIni, "[Rules]\r\nEscape=yes\r\n");
        string junction = Path.Combine(_root, "INI", "LinkedOutside");
        CreateJunction(junction, outsideDir);

        try
        {
            foreach (string rejected in new[]
            {
                outsideIni,
                @"..\Outside.ini",
                txt,
                Path.Combine(_root, "INI", "Custom", "Missing.ini"),
                Path.Combine(junction, "Outside.ini")
            })
            {
                Assert.ThrowsException<InvalidOperationException>(
                    () => RuleOverlayCatalog.ResolveUnderRoot(_root, rejected), rejected);
            }
        }
        finally
        {
            if (Directory.Exists(junction)) Directory.Delete(junction);
            if (Directory.Exists(outsideDir)) Directory.Delete(outsideDir, recursive: true);
        }
    }

    [TestMethod]
    public void DiagnosticOverlaysLayerAfterStandardOptionsSupportEmptySwAllAndEnterNetworkRuleHash()
    {
        Write(@"INI\Game Options\DebugMode.ini", "[#include]\r\n9999=INI\\Debug\\DebugINI.ini\r\n");
        Write(@"INI\Game Options\SWAll.ini", "");
        Write(@"INI\Game Options\SWNoBSW.ini", "[GAWEAT]\r\nTechLevel=11\r\nAIBuildThis=no\r\n");
        Write(@"INI\Game Options\RB\RandomBoxGO_1.ini", "[#include]\r\nRBGO01=RandomBoxGO_A.ini\r\n");
        Write(@"INI\Game Options\ConYard Start.ini", "[Americans]\r\nStartInMultiplayer.WithConst=yes\r\n");
        Write(@"INI\Game Options\Limited MCV.ini", "[AMCV]\r\nBuildLimitGroup.Types=AMCV,GACNST\r\nBuildLimitGroup.Nums=1\r\n");
        Write(@"INI\Game Options\Immune Derricks.ini", "[CAOILD]\r\nReturnable=yes\r\nArmor=special\r\nHunterSeeker.Ignore=yes\r\n");
        Write(@"INI\Game Options\CIV Building Returnable.ini", "[CAPOWR]\r\nReturnable=yes\r\n[CAOILD]\r\nReturnable=yes\r\n");
        Write(@"INI\Game Options\Time Light\Night.ini", "[Lighting]\r\nAmbient=0.280000\r\n");
        Write(@"INI\Custom\OverrideNight.ini", "[Lighting]\r\nAmbient=0.450000\r\n[CAOILD]\r\nArmor=concrete\r\n");

        var map = new GameMapInfo
        {
            DisplayName = "无限岛",
            IsLightCone = true,
            Modes = new[] { GameMatchOptions.TraditionalMode },
            MaxPlayers = 2,
            SpawnPoints = new[] { new MapWaypointMarker { Index = 1 }, new MapWaypointMarker { Index = 2 } }
        };
        var options = new GameMatchOptions { BattleTime = "00:00" };
        var sourceMap = Encoding.ASCII.GetBytes("[Basic]\r\nName=Infinite\r\n[Lighting]\r\nAmbient=1.000000\r\n");

        var baseline = MatchRuleFiles.Load(_root, map, options, network: true);
        var emptyOverlayLoad = MatchRuleFiles.Load(_root, map, options, network: true, Array.Empty<string>());
        Assert.AreEqual(baseline.Hash, emptyOverlayLoad.Hash);

        var selectedOverlays = new[]
        {
            @"INI\Game Options\SWAll.ini",
            @"INI\Game Options\SWNoBSW.ini",
            @"INI\Game Options\ConYard Start.ini",
            @"INI\Game Options\Limited MCV.ini",
            @"INI\Game Options\CIV Building Returnable.ini",
            @"INI\Game Options\Immune Derricks.ini",
            @"INI\Custom\OverrideNight.ini"
        };

        var hostRules = MatchRuleFiles.Load(_root, map, options, network: true, selectedOverlays);
        Assert.AreNotEqual(baseline.Hash, hostRules.Hash);

        var merged = IniDocument.Parse(Encoding.ASCII.GetString(hostRules.Apply(sourceMap)));
        Assert.AreEqual("11", merged.GetValue("GAWEAT", "TechLevel"));
        Assert.AreEqual("yes", merged.GetValue("Americans", "StartInMultiplayer.WithConst"));
        Assert.AreEqual("1", merged.GetValue("AMCV", "BuildLimitGroup.Nums"));
        Assert.AreEqual("yes", merged.GetValue("CAPOWR", "Returnable"));
        Assert.AreEqual("yes", merged.GetValue("CAOILD", "HunterSeeker.Ignore"));
        Assert.AreEqual("concrete", merged.GetValue("CAOILD", "Armor"));
        Assert.AreEqual("0.450000", merged.GetValue("Lighting", "Ambient"));

        // Include-based overlays (DebugMode.ini, RB\RandomBox*.ini) work in single-player skirmish
        // but are refused in R2 network rooms because peers' external/MIX include targets cannot be verified.
        var skirmishWithIncludes = MatchRuleFiles.Load(_root, map, options, network: false, new[]
        {
            @"INI\Game Options\DebugMode.ini",
            @"INI\Game Options\RB\RandomBoxGO_1.ini"
        });
        var skirmishMerged = IniDocument.Parse(Encoding.ASCII.GetString(skirmishWithIncludes.Apply(sourceMap)));
        Assert.AreEqual(@"INI\Debug\DebugINI.ini", skirmishMerged.GetValue("#include", "9999"));
        Assert.AreEqual("RandomBoxGO_A.ini", skirmishMerged.GetValue("#include", "RBGO01"));

        foreach (string includeOverlay in new[]
        {
            @"INI\Game Options\DebugMode.ini",
            @"INI\Game Options\RB\RandomBoxGO_1.ini"
        })
        {
            Assert.ThrowsException<InvalidOperationException>(
                () => MatchRuleFiles.Load(_root, map, options, network: true, new[] { includeOverlay }),
                includeOverlay);
        }

        // An R2 peer without matching overlays must be refused so peers cannot silently desync.
        var hostPublished = options with { RuleHash = hostRules.Hash };
        Assert.ThrowsException<InvalidOperationException>(
            () => MatchRuleFiles.Load(_root, map, hostPublished, network: true));

        // An R2 peer with the exact same overlays matches RuleHash and launches cleanly.
        var matchingPeer = MatchRuleFiles.Load(_root, map, hostPublished, network: true, selectedOverlays);
        Assert.AreEqual(hostRules.Hash, matchingPeer.Hash);

        // Escaping paths in diagnostic overlays are rejected.
        Assert.ThrowsException<InvalidOperationException>(
            () => MatchRuleFiles.Load(_root, map, options, network: false, new[] { @"..\Escape.ini" }));
    }

    [TestMethod]
    public void QuerySourceListsEveryLayerWithBeforeAndAfterValuesAndReportsMissingReferences()
    {
        string mapFile = Write(@"Maps\Battle\冷战.map", "[Header]\r\nWaypoint1=10,10\r\nWaypoint2=20,20\r\n[Lighting]\r\nAmbient=1.000000\r\nRed=0.900000\r\n");
        Write(@"INI\LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\冷战
[Maps\Battle\冷战]
GameModes=NightOps,MissingMode
ForcedOptions=MapLocks
[MapLocks]
chkNavalCombat=false
[NightOps]
UIName=极夜行动
MapCodeIniName=NightOps.ini
ForcedOptions=NightOpsLocks
ForcedSpawnIniOptions=NightOpsSpawn
[NightOpsLocks]
chkCrates=false
[NightOpsSpawn]
GameMode=1
[MissingMode]
UIName=缺文件模式
CustomIniPath=INI\Map Code\DoesNotExist.ini");

        Write(@"INI\Map Code\NightOps.ini", "[Lighting]\r\nAmbient=0.650000\r\n");
        Write(@"INI\Map Code\GlobalCode.ini", "[Lighting]\r\nAmbient=0.550000\r\n");
        Write(@"INI\Map Code\MultiplayerGlobalCode.ini", "[Lighting]\r\nAmbient=0.450000\r\n");
        Write(@"INI\Game Options\NavalCombat.ini", "[GAYARD]\r\nTechLevel=11\r\n");
        Write(@"INI\Game Options\Time Light\Night.ini", "[Lighting]\r\nAmbient=0.280000\r\n");
        Write(@"INI\Game Options\ConYard Start.ini", "[Americans]\r\nStartInMultiplayer.WithConst=yes\r\n");
        Write(@"INI\Custom\TuneLight.ini", "[Lighting]\r\nAmbient=0.120000\r\n");

        var map = new MapCatalogService().LoadSkirmishMaps(_root).Single();
        var options = new GameMatchOptions { GameMode = "NightOps", BattleTime = "00:00" };
        var overlays = new[] { @"INI\Game Options\ConYard Start.ini", @"INI\Custom\TuneLight.ini" };

        var trace = MatchRuleFiles.QuerySource(_root, map, options, network: true, "Lighting", "Ambient", overlays);
        Assert.AreEqual("Lighting", trace.Section);
        Assert.AreEqual("Ambient", trace.Key);
        Assert.AreEqual("0.120000", trace.FinalValue);
        Assert.AreEqual("NightOps", trace.ModeId);
        Assert.AreEqual("极夜行动", trace.ModeUiName);
        Assert.AreEqual("1", trace.EngineGameMode);
        Assert.IsNotNull(trace.LockedOptions);
        StringAssert.Contains(trace.LockedOptions["chkCrates"], "NightOps");
        StringAssert.Contains(trace.LockedOptions["chkNavalCombat"], "地图");

        CollectionAssert.AreEqual(new[]
        {
            (RuleLayerKind.Map, (string?)null, (string?)"1.000000", true),
            (RuleLayerKind.Mode, "1.000000", "0.650000", true),
            (RuleLayerKind.GlobalCode, "0.650000", "0.550000", true),
            (RuleLayerKind.MultiplayerGlobalCode, "0.550000", "0.450000", true),
            (RuleLayerKind.Options, "0.450000", "0.280000", true),
            (RuleLayerKind.DebugOverlay, "0.280000", "0.280000", false),
            (RuleLayerKind.DebugOverlay, "0.280000", "0.120000", true)
        }, trace.Layers.Select(l => (l.Kind, l.ValueBefore, l.ValueAfter, l.DefinesKey)).ToArray());

        // Verify final value agrees with real MatchRuleFiles.Apply output.
        var applied = IniDocument.Parse(Encoding.Latin1.GetString(
            MatchRuleFiles.Load(_root, map, options, network: true, overlays).Apply(File.ReadAllBytes(mapFile))));
        Assert.AreEqual(applied.GetValue("Lighting", "Ambient"), trace.FinalValue);

        // Single-player skips MultiplayerGlobalCode; zero debug overlays emits one skipped DebugOverlay entry.
        var single = MatchRuleFiles.QuerySource(_root, map, options, network: false, "Lighting", "Ambient");
        Assert.AreEqual("0.280000", single.FinalValue);
        var mpLayer = single.Layers.Single(l => l.Kind == RuleLayerKind.MultiplayerGlobalCode);
        Assert.IsTrue(mpLayer.Skipped);
        Assert.AreEqual("0.550000", mpLayer.ValueBefore);
        Assert.AreEqual("0.550000", mpLayer.ValueAfter);
        Assert.IsTrue(single.Layers.Single(l => l.Kind == RuleLayerKind.DebugOverlay).Skipped);

        // Missing mode INI and missing required option INI surface FileMissing with their referenced paths,
        // and EngineGameMode indicates omission when ForcedSpawnIniOptions defines no GameMode key.
        var missingTrace = MatchRuleFiles.QuerySource(_root, map,
            new GameMatchOptions { GameMode = "MissingMode", BrutalAi = true }, network: false, "Lighting", "Red");
        Assert.AreEqual("0.900000", missingTrace.FinalValue);
        Assert.AreEqual("(省略)", missingTrace.EngineGameMode);
        var missingMode = missingTrace.Layers.Single(l => l.Kind == RuleLayerKind.Mode);
        Assert.IsTrue(missingMode.FileMissing);
        StringAssert.Contains(missingMode.Source, @"INI\Map Code\DoesNotExist.ini");
        var missingOpt = missingTrace.Layers.Single(l => l.Kind == RuleLayerKind.Options);
        Assert.IsTrue(missingOpt.FileMissing);
        StringAssert.Contains(missingOpt.Source, "BrutalAI.ini");

        // Network QuerySource marks [#include] overlays as rejected without applying their keys,
        // while single-player QuerySource applies them normally.
        Write(@"INI\Game Options\DebugMode.ini", "[#include]\r\n9999=INI\\Debug\\DebugINI.ini\r\n");
        var rejectedNetwork = MatchRuleFiles.QuerySource(_root, map, options, network: true,
            "#include", "9999", new[] { @"INI\Game Options\DebugMode.ini" });
        Assert.IsNull(rejectedNetwork.FinalValue);
        var rejectedLayer = rejectedNetwork.Layers.Single(l => l.Kind == RuleLayerKind.DebugOverlay);
        Assert.IsTrue(rejectedLayer.Rejected);
        Assert.IsFalse(rejectedLayer.DefinesKey);
        StringAssert.Contains(rejectedLayer.RejectionReason, "#include");

        var acceptedLocal = MatchRuleFiles.QuerySource(_root, map, options, network: false,
            "#include", "9999", new[] { @"INI\Game Options\DebugMode.ini" });
        Assert.AreEqual(@"INI\Debug\DebugINI.ini", acceptedLocal.FinalValue);
        Assert.IsFalse(acceptedLocal.Layers.Single(l => l.Kind == RuleLayerKind.DebugOverlay).Rejected);
    }

    [TestMethod]
    public void QuerySourceAndApplyForcedOptionsTrackExactMapVsModeLockProvenanceAndDirectCreditsUnitCountLocks()
    {
        Write("ruleslc.ini", "[General]\r\n");
        Write(@"INI\LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\锁编队岛
2=Maps\Battle\标准竞技场
[标准对决-传统]
ForcedOptions=TradModeLocks
ForcedSpawnIniOptions=TradModeSpawn
[TradModeLocks]
chkCrates=true
chkShortGame=true
[TradModeSpawn]
Credits=25000
[TeamlessMode]
ForceNoTeams=true
ForcedSpawnIniOptions=TeamlessSpawn
[TeamlessSpawn]
Credits=30000
UnitCount=4
[Maps\Battle\锁编队岛]
GameModes=标准对决-传统,TeamlessMode
ForceNoTeams=true
Credits=5000
UnitCount=0
[Maps\Battle\标准竞技场]
GameModes=标准对决-传统,TeamlessMode");

        Write(@"Maps\Battle\锁编队岛.map", "[Header]\r\nWaypoint1=10,10\r\nWaypoint2=40,40\r\n[Basic]\r\nName=锁编队岛\r\n");
        Write(@"Maps\Battle\标准竞技场.map", "[Header]\r\nWaypoint1=10,10\r\nWaypoint2=40,40\r\n[Basic]\r\nName=标准竞技场\r\n");
        Write(@"Maps\Custom\自订生存.map", @"[Basic]
Name=自订生存
MultiplayerOnly=1
ForceNoTeams=true
[Header]
Waypoint1=15,25
Waypoint2=55,65
[ForcedOptions]
chkCrates=false
[ForcedSpawnIniOptions]
Credits=6500
UnitCount=2");

        var catalogService = new MapCatalogService();
        var customMap = catalogService.LoadCustomMaps(_root).Single();
        var customEffective = customMap.ApplyForcedOptions(new GameMatchOptions { Credits = 15000, UnitCount = 7 }, network: false);
        Assert.IsFalse(customEffective.Crate);
        Assert.IsTrue(customEffective.FastGame);
        Assert.AreEqual(6500, customEffective.Credits);
        Assert.AreEqual(2, customEffective.UnitCount);

        var customTrace = MatchRuleFiles.QuerySource(_root, customMap, new GameMatchOptions { NavalCombat = true },
            network: false, "Basic", "Name");
        Assert.IsNotNull(customTrace.LockedOptions);
        StringAssert.Contains(customTrace.LockedOptions["chkCrates"], "地图 自订生存");
        StringAssert.Contains(customTrace.LockedOptions["chkCrates"], "false");
        StringAssert.Contains(customTrace.LockedOptions["chkShortGame"], "模式 标准对决-传统");
        StringAssert.Contains(customTrace.LockedOptions["ForceNoTeams"], "地图 自订生存");
        StringAssert.Contains(customTrace.LockedOptions["Credits"], "地图 自订生存");
        StringAssert.Contains(customTrace.LockedOptions["Credits"], "6500");
        StringAssert.Contains(customTrace.LockedOptions["UnitCount"], "地图 自订生存");
        StringAssert.Contains(customTrace.LockedOptions["UnitCount"], "2");

        var officialMaps = catalogService.LoadSkirmishMaps(_root);
        var mapLocked = officialMaps.Single(m => m.Id == "锁编队岛");
        var mapLockedEffective = mapLocked.ApplyForcedOptions(new GameMatchOptions { Credits = 20000, UnitCount = 5 }, network: false);
        Assert.AreEqual(5000, mapLockedEffective.Credits);
        Assert.AreEqual(0, mapLockedEffective.UnitCount);

        var mapLockedTrace = MatchRuleFiles.QuerySource(_root, mapLocked, new GameMatchOptions { NavalCombat = true },
            network: true, "Basic", "Name");
        Assert.IsNotNull(mapLockedTrace.LockedOptions);
        StringAssert.Contains(mapLockedTrace.LockedOptions["ForceNoTeams"], "地图 锁编队岛");
        StringAssert.Contains(mapLockedTrace.LockedOptions["Credits"], "地图 锁编队岛");
        StringAssert.Contains(mapLockedTrace.LockedOptions["Credits"], "5000");
        StringAssert.Contains(mapLockedTrace.LockedOptions["UnitCount"], "地图 锁编队岛");
        StringAssert.Contains(mapLockedTrace.LockedOptions["UnitCount"], "0");

        var modeLocked = officialMaps.Single(m => m.Id == "标准竞技场");
        var modeOpts = new GameMatchOptions { GameMode = "TeamlessMode", Credits = 10000, UnitCount = 1, NavalCombat = true };
        var modeLockedEffective = modeLocked.ApplyForcedOptions(modeOpts, network: true);
        Assert.AreEqual(30000, modeLockedEffective.Credits);
        Assert.AreEqual(4, modeLockedEffective.UnitCount);

        var modeLockedTrace = MatchRuleFiles.QuerySource(_root, modeLocked, modeOpts, network: true, "Basic", "Name");
        Assert.IsNotNull(modeLockedTrace.LockedOptions);
        StringAssert.Contains(modeLockedTrace.LockedOptions["ForceNoTeams"], "模式 TeamlessMode");
        StringAssert.Contains(modeLockedTrace.LockedOptions["Credits"], "模式 TeamlessMode");
        StringAssert.Contains(modeLockedTrace.LockedOptions["Credits"], "30000");
        StringAssert.Contains(modeLockedTrace.LockedOptions["UnitCount"], "模式 TeamlessMode");
        StringAssert.Contains(modeLockedTrace.LockedOptions["UnitCount"], "4");
    }

    [TestMethod]
    public void LoadUnindexedDiagnosticMapsHonorsOmittedMultiMapsSectionsAndSoloTestMapsWithoutRelaxingCustomMaps()
    {
        Write("ruleslc.ini", "[General]\r\n");
        Write(@"INI\LightConeMaps.ini", @"[MultiMaps]
1=Maps\Battle\Arena
[测试]
ForcedSpawnIniOptions=测试Spawn
[测试Spawn]
GameMode=1
[Trial]
UIName=孤胆试炼
ForcedOptions=TrialLocks
[TrialLocks]
chkCrates=true
[Maps\Battle\Arena]
GameModes=标准对决-传统
[Maps\Test\testmap]
GameModes=测试
MinPlayers=1
MaxPlayers=1
Description=[1] 未入索引但有节定义的测试图
[Maps\Test\contradiction]
GameModes=测试
MaxPlayers=1
[Maps\Survival\solo_trial]
GameModes=Trial
MinPlayers=1");

        Write(@"Maps\Battle\Arena.map", "[Header]\r\nWaypoint1=10,10\r\nWaypoint2=40,40\r\n");
        Write(@"Maps\Test\testmap.map", "[Basic]\r\nMinPlayer=2\r\nMaxPlayer=2\r\n[Header]\r\nNumberStartingPoints=1\r\nWaypoint1=100,100\r\n");
        Write(@"Maps\Test\contradiction.map", "[Basic]\r\nMultiplayerOnly=yes\r\nMinPlayer=2\r\nMaxPlayer=2\r\n[Header]\r\nWaypoint1=10,10\r\nWaypoint2=40,40\r\n");
        const string soloMapBody = "[Basic]\r\nName=单人试炼\r\nMultiplayerOnly=yes\r\nMinPlayer=1\r\nMaxPlayer=1\r\n[Header]\r\nNumberStartingPoints=1\r\nWaypoint1=120,120\r\n";
        Write(@"Maps\Test\solo_wip.map", soloMapBody);
        Write(@"Maps\Survival\solo_trial.map", soloMapBody);
        Write(@"Maps\Custom\solo_custom_rejected.map", soloMapBody);
        Write(@"Maps\Test\campaign_only.map", "[Basic]\r\nName=纯单机剧情\r\nMultiplayerOnly=no\r\n[Header]\r\nNumberStartingPoints=1\r\nWaypoint1=120,120\r\n");

        var svc = new MapCatalogService();
        // Regular Maps\Custom policy remains strict: 1-start non-coop custom map is still rejected.
        Assert.AreEqual(0, svc.LoadCustomMaps(_root).Count);

        var discovered = svc.LoadUnindexedDiagnosticMaps(_root, "Test", new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        // contradiction (catalog MaxPlayers=1 < Basic MinPlayer=2) must NOT fall back to generic 2-player custom map!
        CollectionAssert.AreEquivalent(new[] { "testmap", "solo_wip" }, discovered.Select(m => m.Id).ToArray());

        var survivalDiscovered = svc.LoadUnindexedDiagnosticMaps(_root, "Survival", new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var soloTrial = survivalDiscovered.Single();
        Assert.AreEqual("solo_trial", soloTrial.Id);
        CollectionAssert.AreEqual(new[] { "Trial" }, soloTrial.Modes.ToArray());
        Assert.AreEqual(1, soloTrial.MinPlayers);
        Assert.AreEqual(1, soloTrial.MaxPlayers);
        Assert.IsTrue(soloTrial.ApplyForcedOptions(new GameMatchOptions { GameMode = "Trial", Crate = false }, network: false).Crate);

        var sectionMap = discovered.Single(m => m.Id == "testmap");
        CollectionAssert.AreEqual(new[] { "测试" }, sectionMap.Modes.ToArray());
        Assert.AreEqual(1, sectionMap.MinPlayers);
        Assert.AreEqual(1, sectionMap.MaxPlayers);
        Assert.AreEqual(@"Maps\Test\testmap", sectionMap.CatalogKey);
        Assert.AreEqual("[1] 未入索引但有节定义的测试图", sectionMap.CatalogDescription);
        var sectionIni = SpawnIniBuilder.BuildSkirmishIni(
            new[] { new PlayerSlot { State = SlotState.Human, Username = "Tester" } },
            new GameMatchOptions { GameMode = "测试" }, sectionMap, randomSeed: 7);
        Assert.AreEqual(@"Maps\Test\testmap", sectionIni.GetValue("Settings", "MapID"));
        Assert.AreEqual("1", sectionIni.GetValue("Settings", "GameMode"));

        var soloWip = discovered.Single(m => m.Id == "solo_wip");
        Assert.AreEqual(1, soloWip.MinPlayers);
        Assert.AreEqual(1, soloWip.MaxPlayers);
        var soloIni = SpawnIniBuilder.BuildSkirmishIni(
            new[] { new PlayerSlot { State = SlotState.Human, Username = "Tester" } },
            new GameMatchOptions { GameMode = soloWip.Modes[0] }, soloWip, randomSeed: 7);
        Assert.AreEqual("1", soloIni.GetValue("Settings", "PlayerCount"));
    }

    [TestMethod]
    public void LauncherSkirmishAppliesDiagnosticOverlaysHookIntoSpawnMapAndRuleHash()
    {
        Write(@"INI\Game Options\ConYard Start.ini", "[Americans]\r\nStartInMultiplayer.WithConst=yes\r\n");
        string mapPath = Write(@"Maps\Battle\Arena.map", "[Header]\r\nWaypoint1=10,10\r\nWaypoint2=50,50\r\n[Basic]\r\nName=Arena\r\n");
        Write(@"INI\CylearunMaps.ini", "[MultiMaps]\r\n1=Maps\\Battle\\Arena\r\n[Maps\\Battle\\Arena]\r\nGameModes=标准对决-传统\r\n");
        var map = new MapCatalogService().LoadSkirmishMaps(_root).Single();

        var hostOverlays = new[] { @"INI\Game Options\ConYard Start.ini" };
        var baseOptions = new GameMatchOptions();
        // Independent SHA-256 of single-player overlay:
        // [Basic] OriginalFilename=Arena.map + [MultiplayerDialogSettings] (yes/yes) + [Americans] StartInMultiplayer.WithConst=yes
        const string expectedSinglePlayerOverlayHash = "427dddc1c422f34aa15a99f794b044e2ab24eaa96273abada5ee49e1c9a73831";

        foreach (string required in new[]
        {
            "Syringe.exe", "gamemd.exe", "BINKW32.dll", "Blowfish.dll", "language.mix", "langmd.mix",
            "ra2.mix", "ra2md.mix", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll",
            "Ladder.dll", "rulescy.ini", "artcy.ini", "Bin/CyData01.mix"
        })
        {
            Write(required, "fixture");
        }
        var settings = new LauncherSettings
        {
            GameDirectory = _root,
            LaunchMethod = GameLaunchMethod.Custom,
            CustomExecutable = Environment.SystemDirectory + Path.DirectorySeparatorChar + "cmd.exe",
            CustomArguments = "/c exit 0",
            SyncVideoSettingsToRa2MdIni = false
        };
        var spawn = SpawnIniBuilder.BuildSkirmishIni(new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Host", ColorIndex = 0 },
            new PlayerSlot { State = SlotState.Bot, ColorIndex = 1 }
        }, baseOptions, map, randomSeed: 7);

        var launcher = new YrGameLauncherService { DiagnosticOverlays = () => hostOverlays };
        var launched = launcher.LaunchSkirmish(spawn, settings, map);
        launched.Completion!.GetAwaiter().GetResult();

        Assert.AreEqual(expectedSinglePlayerOverlayHash, launched.RuleHash);
        var spawnMap = IniDocument.LoadFile(Path.Combine(_root, "spawnmap.ini"));
        Assert.AreEqual("yes", spawnMap.GetValue("Americans", "StartInMultiplayer.WithConst"));
    }

    [TestMethod]
    public void DiagnosticDialogOverlayOnNoForcedMapWithAllyInGameFalseChangesRuleHashWithoutAlteringLegacyHash()
    {
        Write(@"INI\Custom\ForceDialogNo.ini",
            "[MultiplayerDialogSettings]\r\nAllyChangeAllowed=no\r\nAlliesAllowed=no\r\n");
        var map = new GameMapInfo
        {
            DisplayName = "PlainArena",
            Modes = new[] { GameMatchOptions.TraditionalMode },
            MaxPlayers = 2,
            SpawnPoints = new[] { new MapWaypointMarker { Index = 1 }, new MapWaypointMarker { Index = 2 } }
        };
        var options = new GameMatchOptions { AllyInGame = false };
        var sourceMapWithoutDialog = Encoding.ASCII.GetBytes("[Basic]\r\nName=PlainArena\r\n");

        // Independent legacy SHA-256 of "[MultiplayerDialogSettings]\r\nAllyChangeAllowed=no\r\nAlliesAllowed=no\r\n\r\n"
        string expectedLegacyHash = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes("[MultiplayerDialogSettings]\r\nAllyChangeAllowed=no\r\nAlliesAllowed=no\r\n\r\n")))
            .ToLowerInvariant();

        var legacy = MatchRuleFiles.Load(_root, map, options, network: true);
        Assert.AreEqual(expectedLegacyHash, legacy.Hash);
        Assert.IsFalse(Encoding.ASCII.GetString(legacy.Apply(sourceMapWithoutDialog))
            .Contains("[MultiplayerDialogSettings]", StringComparison.Ordinal));

        var withOverlay = MatchRuleFiles.Load(_root, map, options, network: true,
            new[] { @"INI\Custom\ForceDialogNo.ini" });
        StringAssert.Contains(Encoding.ASCII.GetString(withOverlay.Apply(sourceMapWithoutDialog)),
            "[MultiplayerDialogSettings]");
        Assert.AreNotEqual(legacy.Hash, withOverlay.Hash);

        // Peer without the overlay must reject the host's RuleHash instead of silently desyncing.
        Assert.ThrowsException<InvalidOperationException>(
            () => MatchRuleFiles.Load(_root, map, options with { RuleHash = withOverlay.Hash }, network: true));
    }

    private static void CreateJunction(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.Start(new ProcessStartInfo(
                "cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!;
            process.WaitForExit();
            Assert.AreEqual(0, process.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }
    }
}
#endif
