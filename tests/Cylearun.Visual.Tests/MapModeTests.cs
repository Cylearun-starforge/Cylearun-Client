using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class MapModeTests
{
    [TestMethod]
    public void RandomSelectionPreservesThePreviewIfTheOtherFileIsUnreadable()
    {
        Assert.AreEqual("冰天雪地", File.ReadAllText(Path.Combine(Output, "RandomLockedMap.txt")));
    }

    [TestMethod]
    public void RandomButtonFitsBetweenTheCustomMapStatusAndBackButton()
    {
        Assert.AreEqual("True", File.ReadAllText(Path.Combine(Output, "RandomMapLayout.txt")));
    }

    [TestMethod]
    public void RandomMapButtonSkipsUndersizedMapsAndDisablesWhenNoRoomMapFits()
    {
        CollectionAssert.AreEqual(new[]
        {
            "四人 冰天雪地 冰天雪地", "容量不足 False", "重新筛选 冰天雪地 True"
        }, File.ReadAllLines(Path.Combine(Output, "RandomHostMaps.txt")));
    }

    [TestMethod]
    public void RandomSelectionPreviewsAnotherMapInTheCurrentFilterUntilConfirmed()
    {
        CollectionAssert.AreEqual(new[]
        {
            "随机预览 无限岛 冰天雪地 True", "搜索 无限 无限岛", "取消 冰天雪地"
        }, File.ReadAllLines(Path.Combine(Output, "RandomMapChoices.txt")));
    }

    [TestMethod]
    public void HostRescanKeepsAnUnchangedSelectionAndRejectsAnEditedSinglePlayerMap()
    {
        CollectionAssert.AreEqual(new[] { "未变更 True", "切换游戏目录 True", "已变更 True True", "刷新 0 False" },
            File.ReadAllLines(Path.Combine(Output, "StaleRoomMaps.txt")));
    }

    [TestMethod]
    public void ManualRoomsKeepTheInstalledCustomMapWhileQuickMatchListsOfficialMapsOnly()
    {
        CollectionAssert.AreEqual(new[]
        {
            "建房 浅滩", "快速匹配 False", "非官方 浅滩", "换图 浅滩 False"
        }, File.ReadAllLines(Path.Combine(Output, "CustomRoomMaps.txt")));
    }

    [TestMethod]
    public void CloseQuartersHidesTheTraditionalOnlyCustomTab()
    {
        Assert.AreEqual("False", File.ReadAllText(Path.Combine(Output, "CloseQuartersCustomMaps.txt")));
    }

    [TestMethod]
    public void HostModeSwitchRequiresStartsForCombatantsOnly()
    {
        CollectionAssert.AreEqual(new[] { "自由混战 冰天雪地", "短兵相接 石油大亨" },
            File.ReadAllLines(Path.Combine(Output, "HostMapLimits.txt")));
    }

    [TestMethod]
    public void QuickMatchModeFiltersMapsAndClearsAnIncompatiblePreference()
    {
        CollectionAssert.AreEqual(new[]
        {
            "不限模式,标准对战[传统],自由混战,短兵相接,RandomWar",
            "不限地图 不限地图,冰天雪地", "不限地图 不限地图,石油大亨"
        }, File.ReadAllLines(Path.Combine(Output, "QuickMatchMapModes.txt")));
    }

    [TestMethod]
    public void HostSelectorKeepsAMatchingMapOrSelectsAnAvailableOne()
    {
        CollectionAssert.AreEqual(new[]
        {
            "标准对战[传统],自由混战,短兵相接,RandomWar", "自由混战 自由混战 冰天雪地",
            "RandomWar RandomWar 冰天雪地", "短兵相接 短兵相接 石油大亨"
        }, File.ReadAllLines(Path.Combine(Output, "HostMapModes.txt")));
    }

    [TestMethod]
    public void SkirmishConfirmsTheModeAndMapTogetherAndCancelPreservesBoth()
    {
        CollectionAssert.AreEqual(new[]
        {
            "候选 True 石油大亨", "选图标题 True", "取消 标准对战[传统] 冰天雪地",
            "确认 短兵相接 石油大亨 False", "房间标题 True"
        }, File.ReadAllLines(Path.Combine(Output, "SkirmishModes.txt")));
    }
}
