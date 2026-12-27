using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class ProfileTests
{
    private static string[] Labels(string name) => File.ReadAllLines(Path.Combine(Output, name + ".txt"));

    [TestMethod]
    public void SilentShutdownReturnsToSameRoomAndRefreshesHistoryWhileCrashOnlyReportsFailure()
    {
        CollectionAssert.AreEqual(new[]
        {
            "hidden=True visible=True room=True 联机对局已结束。 []",
            "围困之都 胜利 01:02:03",
            "hidden=True visible=True room=True 联机对局已结束。 []",
            "冰天雪地 主动退出 03:09",
            "hidden=True visible=True room=True 游戏异常退出。已保留本局设置，可以重新开始。 [游戏异常退出。已保留本局设置，可以重新开始。]",
            "2 2"
        }, Labels("MatchReturn"));
    }

    [TestMethod]
    public void CloseAfterLaunchWaitsForSkirmishAndRaidRecordsAndStaysOpenForFailures()
    {
        CollectionAssert.AreEqual(new[]
        {
            "pending=True count=2",
            "close=True visible=False count=3 已返回遭遇战，可以再次开始。",
            "传统 胜利 01:05",
            "pending=True count=3",
            "close=True visible=False count=4 已返回突袭演练房间。",
            "突袭演练 主动退出 00:24",
            "pending=True count=4",
            "close=False visible=True count=4 游戏异常退出。已保留本局设置，可以重新开始。"
        }, Labels("CloseAfterLaunch"));
    }

    [TestMethod]
    public void BothRaidHistoryFormatsCountWithoutSuggestingCompletion()
    {
        var profile = Labels("RaidProfile");
        CollectionAssert.Contains(profile, "突袭启动  2 次");
        CollectionAssert.Contains(profile, "突袭演练  ·  已退出");
        CollectionAssert.Contains(profile, "本机成就  4 项     勋章  1 枚");
        Assert.IsFalse(profile.Any(label => label.Contains("突袭完成")));
    }

    [TestMethod]
    public void CategorySelectionResetsBetweenTabsAndCombinesWithHideLocked()
    {
        CollectionAssert.Contains(Labels("CampaignAchievements"), "战役启程");
        CollectionAssert.DoesNotContain(Labels("CampaignAchievements"), "接续作战");
        CollectionAssert.Contains(Labels("Medals"), "先锋徽记");
        CollectionAssert.AreEqual(new[] { "全部" }, Labels("ActiveMedalCategory"));
        CollectionAssert.Contains(Labels("StoryHidden"), "还没有获得此分类中的项目");
        CollectionAssert.Contains(Labels("StoryMedals"), "战役徽记");
        CollectionAssert.DoesNotContain(Labels("StoryMedals"), "先锋徽记");
    }

    [TestMethod]
    public void HideLockedShowsEarnedMedalsOrExplainsWhyTheListIsEmpty()
    {
        CollectionAssert.Contains(Labels("MedalsHidden"), "还没有获得此分类中的项目");
        CollectionAssert.DoesNotContain(Labels("MedalsHidden"), "先锋徽记");
        CollectionAssert.Contains(Labels("MedalsEarned"), "先锋徽记");
        CollectionAssert.DoesNotContain(Labels("MedalsEarned"), "战役徽记");
        CollectionAssert.Contains(Labels("Custom"), "暂无个性化物品");
        CollectionAssert.Contains(Labels("Skins"), "暂无皮肤");
        CollectionAssert.DoesNotContain(Labels("Skins"), "隐藏未获得");
    }

    [TestMethod]
    public void RecentLaunchesOnlyCountTowardsLocalMilestones()
    {
        CollectionAssert.DoesNotContain(Labels("CollectionEmpty"), "已获得");
        CollectionAssert.DoesNotContain(Labels("MedalsEmpty"), "已获得");
        var collection = Labels("Collection");
        CollectionAssert.Contains(collection, "启动一次战役");
        Assert.AreEqual(3, collection.Count(text => text == "已获得"));
        Assert.AreEqual(1, collection.Count(text => text == "未获得"));
        Assert.IsFalse(collection.Any(text => text.Contains("成就点") || text.Contains("击败") || text.Contains("赢得")));
        var medals = Labels("Medals");
        CollectionAssert.Contains(medals, "先锋徽记");
        CollectionAssert.Contains(medals, "战役徽记");
        CollectionAssert.Contains(medals, "1 / 3");
        Assert.AreEqual(1, medals.Count(text => text == "已获得"));
        Assert.AreEqual(1, medals.Count(text => text == "未获得"));
    }

    [TestMethod]
    public void CollectionBackRestoresProfileOnTopOfTheOriginalScreen()
    {
        CollectionAssert.Contains(Labels("Collection"), "收藏");
        CollectionAssert.DoesNotContain(Labels("Collection"), "用户信息档");
        CollectionAssert.Contains(Labels("ProfileAfterCollection"), "用户信息档");
        CollectionAssert.DoesNotContain(Labels("ProfileAfterCollection"), "成就勋章");
        CollectionAssert.AreEqual(new[] { "Campaign" }, Labels("ProfileScreen"));
    }

    [TestMethod]
    public void ProfileReflectsRecentLocalRecordsWithoutClaimingResultsOrAnAccount()
    {
        CollectionAssert.Contains(Labels("ProfileEmpty"), "暂无本机作战记录");
        var profile = Labels("Profile");
        CollectionAssert.Contains(profile, "本机作战记录  3 条");
        CollectionAssert.Contains(profile, "战役启动  1 次");
        CollectionAssert.Contains(profile, "载入存档  1 次");
        CollectionAssert.Contains(profile, "突袭启动  0 次");
        Assert.IsFalse(profile.Any(label => label.Contains("ID:") || label.Contains("胜率") ||
            label.Contains("黄金") || label.Contains("成就点")));
    }
}
