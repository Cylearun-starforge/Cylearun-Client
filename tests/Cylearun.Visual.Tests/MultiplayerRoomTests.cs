using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class MultiplayerRoomTests
{
    [TestMethod]
    public void GuestSeesAdvertisedMapModeAndRelayEvenWhenLocalCatalogHasNoMatch()
    {
        var labels = File.ReadAllLines(Path.Combine(Output, "GuestRoomInfo.txt"));
        foreach (string label in new[] { "海港要塞", "联合作战", "中继 01", "准备就绪", "房间聊天", "离开房间" })
            CollectionAssert.Contains(labels, label);
        CollectionAssert.DoesNotContain(labels, "更换地图");
    }

    [TestMethod]
    public void FactionSelectionSurvivesARoomRefreshWithoutAllowingAvatarClicksToChangePlayerType() =>
        CollectionAssert.AreEqual(new[] { "选择阵营 True Nova", "确认 allied False", "可改席位类型 0" },
            File.ReadAllLines(Path.Combine(Output, "RoomFactions.txt")));

    [TestMethod]
    public void GuestSkipsOccupiedStartsAndCannotTakeAnotherPlayersColor() =>
        Assert.AreEqual("2,4,1", File.ReadAllText(Path.Combine(Output, "GuestSelection.txt")));

    [TestMethod]
    public void HostCanKickAnotherHumanAndRemoveTheComputerButNotKickThemselves() =>
        CollectionAssert.AreEquivalent(new[] { "移出房间", "移除电脑" },
            File.ReadAllLines(Path.Combine(Output, "RoomSeatActions.txt")));

    [TestMethod]
    public void HostCanSetLaunchOptionsAndOnlyRoomChatIsActive() =>
        CollectionAssert.AreEqual(new[] { "25000,5,30", "True,False,False,False", "聊天 True", "大厅聊天 False" },
            File.ReadAllLines(Path.Combine(Output, "RoomOptions.txt")));

    [TestMethod]
    public void HostCanOpenAllRulesAdjustLightingAndReturnToTheRoom() =>
        CollectionAssert.AreEqual(new[] { "打开 True", "返回 False 18:00" },
            File.ReadAllLines(Path.Combine(Output, "AllRoomRules.txt")));

    [TestMethod]
    public void BattlefieldIntelligenceAssignsStartsToTheHostAndLeavesSkirmishAlone() =>
        CollectionAssert.AreEqual(new[] { "战场情报 True", "房主 3", "遭遇战 1", "刷新 False" },
            File.ReadAllLines(Path.Combine(Output, "RoomIntelligence.txt")));

    [TestMethod]
    public void HostChoosesRoomMapsByRoomCapacityAndSeesOnlyTheMultiplayerCatalog()
    {
        CollectionAssert.AreEqual(new[]
        {
            "选择地图 True", "非官方入口 False", "容量不足 围困之都 True", "更换成功 平原 False"
        }, File.ReadAllLines(Path.Combine(Output, "RoomMaps.txt")));
    }

    [TestMethod]
    public void RoomAlignsOccupiedPlayersFullMapCoverAndLaunchButtonWithCustomGameArtwork()
    {
        // 自定义游戏.psd has a 75px bleed. Eight seats fit at a 118px pitch.
        CollectionAssert.AreEqual(new[]
        {
            "61,67,123,121", "61,185,123,121", "61,303,123,121",
            "780.5,75,885,525", "777,614,285,97"
        }, File.ReadAllLines(Path.Combine(Output, "RoomLayout.txt")));
    }
}
