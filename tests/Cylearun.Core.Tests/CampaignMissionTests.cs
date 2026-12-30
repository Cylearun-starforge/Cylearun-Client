using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public class CampaignMissionTests
{
    private readonly string _game = Path.Combine(Path.GetTempPath(), "cy-missions-" + Guid.NewGuid().ToString("N"));
    private void Install(string catalog, params string[] files)
    {
        Directory.CreateDirectory(Path.Combine(_game, "INI"));
        Directory.CreateDirectory(Path.Combine(_game, "Maps"));
        File.WriteAllText(Path.Combine(_game, "INI", "BattleCY.ini"), catalog);
        foreach (string file in files)
            File.WriteAllText(Path.Combine(_game, "Maps", file), "[Basic]\nMultiplayerOnly=0");
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_game)) Directory.Delete(_game, true);
    }

    [TestMethod]
    public void LightConeReadsPrequelsWithBareScenarioNamesAndSkipsDevelopmentTests()
    {
        Directory.CreateDirectory(Path.Combine(_game, "INI"));
        File.WriteAllText(Path.Combine(_game, "ruleslc.ini"), "[#include]");
        File.WriteAllText(Path.Combine(_game, "RA2LC.ini"), "[Options]\nGameSpeed=2");
        File.WriteAllText(Path.Combine(_game, "rr01.map"), "[Basic]\nMultiplayerOnly=0");
        File.WriteAllText(Path.Combine(_game, "INI", "BattleLC.ini"), @"[Battles]
RA2RE=RA2RE
RA2RE_1=RR01
YRRE=YRRE
YRRE_1=YRR01
Text_Test=Text_Test
testA03=TEST03
[RA2RE]
Description=—— 前传 - 红色警戒 ——
Side=0
[RR01]
Scenario=rr01.map
Description=第一关-孤独守卫
Side=0
[YRRE]
Description=—— 前传 - 叛徒没有明天 ——
Side=0
[YRR01]
Scenario=YRR01.MAP
Description=第一关-时空异客
Side=2
[Text_Test]
Description=—— *测试用关卡* ——
Side=0
[TEST03]
Scenario=TEST03.MAP
Description=循环关卡测试
Side=0");
        var entries = CampaignMissions.Read(_game);
#if DEBUG || DEVELOPER
        CollectionAssert.AreEqual(new[] { "RR01", "YRR01", "TEST03" }, entries.Select(m => m.Code).ToArray());
        Assert.IsFalse(entries[2].Available);
#else
        CollectionAssert.AreEqual(new[] { "RR01", "YRR01" }, entries.Select(m => m.Code).ToArray());
#endif
        Assert.IsFalse(entries[1].Available);
        StringAssert.Contains(entries[1].Problem, "独立关卡地图");
        var launch = new YrGameLauncherService().LaunchMission(entries[0], CampaignDifficulty.Normal,
            new LauncherSettings { GameDirectory = _game }, dryRunOnly: true);
        var ini = IniDocument.Parse(launch.SpawnIniContent);
        Assert.AreEqual("rr01.map", ini.GetValue("Settings", "Scenario"));
        Assert.AreEqual("0", ini.GetValue("Settings", "Side"));
        Assert.AreEqual("2", ini.GetValue("Settings", "GameSpeed"));
        // LightCone Resources/ClientDefinitions.ini sets SidebarHack=no.
        Assert.IsFalse(ini.GetSection("Settings")!.ContainsKey("SidebarHack"));
    }

    [TestMethod]
    [DataRow(CampaignDifficulty.Easy, "no", "0", "2")]
    [DataRow(CampaignDifficulty.Normal, "no", "1", "1")]
    [DataRow(CampaignDifficulty.Hard, "no", "2", "0")]
    [DataRow(CampaignDifficulty.Hard, "yes", "1", "0")]
    public void MissionPreviewUsesDirectScenarioAndSeparateDifficulties(CampaignDifficulty difficulty,
        string alwaysNormal, string human, string computer)
    {
        Install(@"[Battles]
YR=YRALL
11=ALLMD01
[YRALL]
Description=尤里的复仇
Side=2
[ALLMD01]
Scenario=Maps\ALLMD01.MAP
Description=光阴似箭
Side=2
PlayerAlwaysOnNormalDifficulty=" + alwaysNormal, "ALLMD01.MAP");
        File.WriteAllText(Path.Combine(_game, "RA2CY.ini"), "[Options]\nGameSpeed=0");
        var mission = CampaignMissions.Read(_game).Single();
        var service = new YrGameLauncherService();
        var result = service.LaunchMission(mission, difficulty,
            new LauncherSettings { GameDirectory = _game, ScreenHeight = 768 }, dryRunOnly: true);
        var ini = IniDocument.Parse(result.SpawnIniContent);
        Assert.IsTrue(result.IsDryRun);
        StringAssert.Contains(result.Command.Arguments, "-CD -SPEEDCONTROL -LOG");
        Assert.AreEqual(@"Maps\ALLMD01.MAP", ini.GetValue("Settings", "Scenario"));
        Assert.AreEqual("2", ini.GetValue("Settings", "Side"));
        Assert.AreEqual("1", ini.GetValue("Settings", "GameSpeed"));
        Assert.AreEqual("Yes", ini.GetValue("Settings", "IsSinglePlayer"));
        Assert.AreEqual(human, ini.GetValue("Settings", "DifficultyModeHuman"));
        Assert.AreEqual(computer, ini.GetValue("Settings", "DifficultyModeComputer"));
        Assert.AreEqual("Resources/l600s21.pcx", ini.GetValue("Settings", "CustomLoadScreen"));
        Assert.IsFalse(ini.GetSection("Settings")!.ContainsKey("CampaignID"));
        Assert.IsFalse(File.Exists(Path.Combine(_game, "spawn.ini")));
        Assert.IsFalse(File.Exists(Path.Combine(_game, "spawnmap.ini")));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void OldMissionSelectionCannotApproveAnotherInstallationOrDifferentMapBytes(bool otherRoot)
    {
        const string index = @"[Battles]
CY0=CYSTART
CS1=ST00
[CYSTART]
Side=1
Description=序章
[ST00]
Side=1
Description=开拓者
Scenario=Maps\StartMission.map";
        Install(index, "StartMission.map");
        var original = CampaignMissions.Read(_game).Single();
        string directory = _game;
        if (otherRoot)
        {
            directory = Path.Combine(_game, "Other");
            Directory.CreateDirectory(Path.Combine(directory, "INI"));
            Directory.CreateDirectory(Path.Combine(directory, "Maps"));
            File.Copy(Path.Combine(_game, "INI", "BattleCY.ini"), Path.Combine(directory, "INI", "BattleCY.ini"));
            File.Copy(Path.Combine(_game, "Maps", "StartMission.map"), Path.Combine(directory, "Maps", "StartMission.map"));
        }
        else File.AppendAllText(Path.Combine(directory, "Maps", "StartMission.map"), "\nPlayer=Other");
        var settings = new LauncherSettings { GameDirectory = directory };
        var service = new YrGameLauncherService();
        Assert.ThrowsException<InvalidOperationException>(() =>
            service.LaunchMission(original, CampaignDifficulty.Normal, settings, dryRunOnly: true));
        Assert.IsTrue(service.LaunchMission(CampaignMissions.Read(directory).Single(), CampaignDifficulty.Normal, settings,
            dryRunOnly: true).IsDryRun);
    }

    [TestMethod]
    [DataRow("[Basic]\nMultiplayerOnly=1", false)]
    [DataRow("not a map", false)]
    [DataRow("[Basic]\nMultiplayerOnly=no", true)]
    [DataRow("[Basic]\nMultiplayerOnly=false", true)]
    public void ArchiveAndLauncherAgreeAboutSinglePlayerScenarios(string bytes, bool eligible)
    {
        Install(@"[Battles]
CY0=CYSTART
CS1=ST00
[CYSTART]
Description=序章
Side=1
[ST00]
Description=开拓者
Scenario=Maps\StartMission.map
Side=1", "StartMission.map");
        File.WriteAllText(Path.Combine(_game, "Maps", "StartMission.map"), bytes);
        var mission = CampaignMissions.Read(_game).Single();
        Assert.AreEqual(eligible, mission.Available);
        LaunchResult Preview() => new YrGameLauncherService().LaunchMission(mission, CampaignDifficulty.Normal,
            new LauncherSettings { GameDirectory = _game }, dryRunOnly: true);
        if (eligible) Assert.IsTrue(Preview().IsDryRun);
        else Assert.ThrowsException<InvalidOperationException>(() => Preview());
    }

    [TestMethod]
    public void ReadsOnlyListedStoryAndExpansionEntriesInBattleOrder()
    {
        Install(@"[Battles]
TESTA=TEST01
RA2=RAALL
1=ALL01
CY0=CYSTART
CS1=ST00
CS2=ST01
CS3=ST03
[TEST01]
Side=0
Scenario=Maps\Test.MAP
Description=测试关卡
[CYSTART]
Description=—— 序章 ——
Side=1
[ST00]
Description=序幕-开拓者
Scenario=Maps\StartMission.map
Side=1
LongDescription=地点:比邻星b@@任务讯息
[ST01]
Scenario=Maps\ST01.MAP
Side=1
Description=费城审判
[ST03]
Scenario=Maps\demosov.MAP
Side=1
Description=阴霾
[RAALL]
Description=—— DLC 红色警戒2 ——
Side=2
[ALL01]
Scenario=Maps\ALL01.MAP
Side=2
Description=孤独守卫
[A01]
Description=未列入目录的关卡
Scenario=Maps\A01.MAP
Side=1", "StartMission.map", "ALL01.MAP", "A01.MAP", "Test.MAP", "demosov.MAP");
        var entries = CampaignMissions.Read(_game);
        CollectionAssert.AreEqual(new[] { "ALL01", "ST00", "ST01", "ST03" }, entries.Select(x => x.Code).ToArray());
        Assert.AreEqual("CYSTART", entries[1].Group);
        Assert.AreEqual("序章", entries[1].Chapter);
        Assert.AreEqual("序幕-开拓者", entries[1].Title);
        Assert.AreEqual("地点:比邻星b\n\n任务讯息", entries[1].Briefing);
        Assert.IsTrue(entries[1].Available);
        StringAssert.Contains(entries[2].Problem, "未安装");
        StringAssert.Contains(entries[3].Problem, "演示");
    }

    [TestMethod]
    public void TextTestMissionsAndMapsTestScenariosResolveOnlyInDiagnosticsAndDeveloperBuilds()
    {
        Directory.CreateDirectory(Path.Combine(_game, "INI"));
        Directory.CreateDirectory(Path.Combine(_game, "Maps", "Test"));
        File.WriteAllText(Path.Combine(_game, "ruleslc.ini"), "[#include]");
        File.WriteAllText(Path.Combine(_game, "RA2LC.ini"), "[Options]\nGameSpeed=3");
        File.WriteAllText(Path.Combine(_game, "rr01.map"), "[Basic]\nMultiplayerOnly=0");
        File.WriteAllText(Path.Combine(_game, "TEST03.MAP"), "[Basic]\nMultiplayerOnly=0");
        File.WriteAllText(Path.Combine(_game, "Maps", "Test", "TEST01.MAP"), "[Basic]\nMultiplayerOnly=0");
        File.WriteAllText(Path.Combine(_game, "INI", "BattleLC.ini"), @"[Battles]
RA2RE=RA2RE
RA2RE_1=RR01
RA2RE_2=RR_TEST_PATH
Text_Test=Text_Test
testA01=TEST01
testA02=TEST02
testA03=TEST03
[RA2RE]
Description=—— 前传 - 红色警戒 ——
Side=0
[RR01]
Scenario=rr01.map
Description=第一关-孤独守卫
Side=0
[RR_TEST_PATH]
Scenario=Maps\Test\TEST01.MAP
Description=越界引用测试图
Side=0
[Text_Test]
Description=—— *测试用关卡* ——
Side=0
[TEST01]
Scenario=Maps\Test\TEST01.MAP
Description=单位数值测试
Side=0
LongDescription=测试单位互相攻击
[TEST02]
Scenario=Maps\Test\TEST02.MAP
Description=美术资源测试
Side=0
[TEST03]
Scenario=TEST03.MAP
Description=循环关卡测试
Side=0");

        var entries = CampaignMissions.Read(_game);
#if DEBUG || DEVELOPER
        CollectionAssert.AreEqual(new[] { "RR01", "RR_TEST_PATH", "TEST01", "TEST02", "TEST03" },
            entries.Select(m => m.Code).ToArray());
        var test01 = entries.Single(m => m.Code == "TEST01");
        Assert.AreEqual("TEXT_TEST", test01.Group);
        Assert.AreEqual("*测试用关卡*", test01.Chapter);
        Assert.AreEqual("单位数值测试", test01.Title);
        Assert.AreEqual("测试单位互相攻击", test01.Briefing);
        Assert.IsTrue(test01.Available);
        Assert.IsFalse(entries.Single(m => m.Code == "TEST02").Available);
        Assert.IsTrue(entries.Single(m => m.Code == "TEST03").Available);

        var launch = new YrGameLauncherService().LaunchMission(test01, CampaignDifficulty.Hard,
            new LauncherSettings { GameDirectory = _game }, dryRunOnly: true);
        var ini = IniDocument.Parse(launch.SpawnIniContent);
        Assert.AreEqual(@"Maps\Test\TEST01.MAP", ini.GetValue("Settings", "Scenario"));
        Assert.AreEqual("3", ini.GetValue("Settings", "GameSpeed"));
        Assert.AreEqual("Yes", ini.GetValue("Settings", "IsSinglePlayer"));
#else
        CollectionAssert.AreEqual(new[] { "RR01", "RR_TEST_PATH" }, entries.Select(m => m.Code).ToArray());
        Assert.IsFalse(entries.Single(m => m.Code == "RR_TEST_PATH").Available);
#endif

        // CY BattleCY.ini behavior with Side=1 chapters remains unchanged across all builds.
        var cyRoot = Path.Combine(_game, "CyUnchanged");
        Directory.CreateDirectory(Path.Combine(cyRoot, "INI"));
        Directory.CreateDirectory(Path.Combine(cyRoot, "Maps"));
        File.WriteAllText(Path.Combine(cyRoot, "Maps", "X.map"), "[Basic]\nMultiplayerOnly=0");
        File.WriteAllText(Path.Combine(cyRoot, "INI", "BattleCY.ini"), @"[Battles]
H=Text_Test
M=CY01
[Text_Test]
Description=序章
Side=1
[CY01]
Description=第一关
Side=1
Scenario=Maps\X.map");
        CollectionAssert.AreEqual(new[] { "CY01" }, CampaignMissions.Read(cyRoot).Select(m => m.Code).ToArray());
    }
}
