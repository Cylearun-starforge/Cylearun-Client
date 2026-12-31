using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class LightConeTests
{
    [TestMethod]
    public void LightConeOnlyOffersTraditionalMatchesInTheRoomAndQuickMatch()
    {
        CollectionAssert.AreEqual(new[] { "标准对战[传统]", "标准对战[传统]", "标准对战[传统]", "标准对战[传统]" },
            File.ReadAllLines(Path.Combine(Output, "LightConeModes.txt")));
    }

    [TestMethod]
    public void LightConeUsesTheBundledLobbyDefaults() =>
        Assert.AreEqual("30,15000,True", File.ReadAllText(Path.Combine(Output, "LightConeDefaults.txt")));

    [TestMethod]
    public void RandomSelectionDescribesTheSixPlayableSides()
    {
        var description = File.ReadAllText(Path.Combine(Output, "LightConeRandom.txt"));
        StringAssert.Contains(description, "六个阵营");
        Assert.IsFalse(description.Contains("新世代"));
    }

    [TestMethod]
    public void LightConeSelectorLabelsAllSixChoicesWithoutAnEmptyFuturePanel()
    {
        var selector = File.ReadAllLines(Path.Combine(Output, "LightConeSelector.txt"));
        CollectionAssert.IsSubsetOf(new[] { "盟军", "回声", "苏联", "俄罗斯", "军团", "教会" }, selector);
        CollectionAssert.DoesNotContain(selector, "新世代阵营");
    }

    [TestMethod]
    public void LightConeSeatsUseTheGameOptionsColorNamesAndSwatches()
    {
        // [MPColors] entries 5 and 13 are (180,220,20) and (230,150,230).
        CollectionAssert.AreEqual(new[]
        {
            "深红,褐色,红色,橙色,黄色,草绿,绿色,灰绿,天蓝,蓝色,深蓝,紫色,深紫,粉色", "#B4DC14", "#E696E6"
        }, File.ReadAllLines(Path.Combine(Output, "LightConeColors.txt")));
    }

    [TestMethod]
    public void MissingCampaignIndexPointsToTheLightConeFile()
    {
        StringAssert.Contains(File.ReadAllText(Path.Combine(Output, "LightConeCampaign.txt")), @"INI\BattleLC.ini");
    }

    [TestMethod]
    public void SkirmishStartsWithTheAlliesAndOffersTheSixLightConeSides()
    {
        // LightCone Develop Resources/GameOptions.ini [General] Sides and the bundled spawn.ini Side=0.
        CollectionAssert.AreEqual(new[] { "allied", "allied", "盟军,回声,苏联,俄罗斯,军团,教会" },
            File.ReadAllLines(Path.Combine(Output, "LightConeFactions.txt")));
    }

    [TestMethod]
    public void SkirmishAndRaidPlayersCycleBackToRandomAfterTheChurch()
    {
        string[] seats = File.ReadAllLines(Path.Combine(Output, "LightConeCycles.txt"));
        Assert.AreEqual("allied", seats[0]);
        foreach (var cycle in seats.Skip(1))
            Assert.AreEqual("盟军,回声,苏联,俄罗斯,军团,教会,随机", cycle);
    }

    [TestMethod]
    public void SavedRuleSelectionsSurviveRestart() =>
        Assert.AreEqual("7,18:00,True,False,True", File.ReadAllText(Path.Combine(Output, "RestoredRules.txt")));

    [TestMethod]
    public void LobbyOptionsChangeRealMatchSettings() =>
        CollectionAssert.AreEqual(new[] { "True,True,False", "0,1,2,3,4,5,6,7,8,9,10" },
            File.ReadAllLines(Path.Combine(Output, "LocalRules.txt")));

    [TestMethod]
    public void HumanPlayersCanObserveButComputerSeatsCannot()
    {
        CollectionAssert.AreEqual(new[]
        {
            "random", "True,observer", "盟军,回声,苏联,俄罗斯,军团,教会,观察者", "True,observer", "False,random"
        }, File.ReadAllLines(Path.Combine(Output, "LightConeChoices.txt")));
    }

    [TestMethod]
    public void LightConeSurvivalClearsBotsEnforcesCoopSeatRulesAndBuildsLaunchableSkirmish()
    {
        CollectionAssert.AreEqual(new[]
        {
            "随机北方,allied,仅余一派|selector:随机北方:随机北方|allied:盟军|随机北方,allied",
            "isaiah,教会|收藏地图",
            "SURVIVAL,绝境逢生,False,0",
            "random,0,5,False,False,A",
            @"绝境逢生,Maps\Survival\SURVIVAL,1,3,6",
            "CoopRoomLaunch:True,A,2,3,False"
        }, File.ReadAllLines(Path.Combine(Output, "LightConeSurvival.txt")));
    }
}
