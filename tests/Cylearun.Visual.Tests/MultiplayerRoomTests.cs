using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class MultiplayerRoomTests
{
    [TestMethod]
    public void ConfiguredLobbyConnectsIndependentlyOfRelayProbesAndTracksNicknameChanges() =>
        CollectionAssert.AreEqual(new[] { "NICK LocalPlayer", "JOIN #cylearun", "JOIN #cylearun-games",
            "LocalPlayer False 0", "Pilot 3 True True" }, File.ReadAllLines(Path.Combine(Output, "NetworkConnection.txt")));

    [TestMethod]
    public void PrivateIrcLoginCanCancelAPendingTlsHandshakeAndRetryWithAnEmptyPasswordBox() =>
        CollectionAssert.AreEqual(new[] { "True False False True", "False False 0 0", "True 0 True" },
            File.ReadAllLines(Path.Combine(Output, "IrcCancel.txt")));

    [TestMethod]
    public void PrivateIrcPromptShowsTheDestinationAndClearsThePasswordOnCancel() =>
        CollectionAssert.AreEqual(new[] { "True True False", "False True", "0 0", "1 False" },
            File.ReadAllLines(Path.Combine(Output, "IrcLogin.txt")));

    [TestMethod]
    public void LobbyShowsTheConfiguredNetworkAndDoesNotFallBackOnInvalidConfiguration()
    {
        var observations = File.ReadAllLines(Path.Combine(Output, "NetworkProfiles.txt"));
        StringAssert.Contains(observations[0], "虚幻官方大厅 #cylearun");
        StringAssert.Contains(observations[1], "自建大厅 #cylearun");
        StringAssert.Contains(observations[1], "localhost:6697");
        StringAssert.Contains(observations[2], "cncnet.toml");
        Assert.IsFalse(observations[2].Contains("invalid-configuration-marker"));
        Assert.IsFalse(observations[2].Contains("官方大厅"));
        StringAssert.Contains(observations[3], "虚幻官方大厅 #cylearun");
        StringAssert.Contains(observations[3], "irc.cncnet.org:6667");
    }

    [TestMethod]
    public void HostCanRefreshRelaysFromInsideTheRoom() =>
        CollectionAssert.AreEqual(new[] { "刷新中继" },
            File.ReadAllLines(Path.Combine(Output, "RoomHostRefresh.txt")));

    [TestMethod]
    public void HostStartAndGuestReadyStayDisabledUntilTheBlockerClears() =>
        CollectionAssert.AreEqual(new[] { "开始 False True", "准备 False True" },
            File.ReadAllLines(Path.Combine(Output, "RoomReadyActions.txt")));

    [TestMethod]
    public void BothSidesSeeMissingMapAdviceUntilRecoveryAndGuestCanRefreshInPlace()
    {
        var report = File.ReadAllLines(Path.Combine(Output, "RoomReadiness.txt"));
        StringAssert.Contains(report[0], "Nova");
        StringAssert.Contains(report[0], "缺少地图");
        StringAssert.Contains(report[0], "补齐地图后刷新");
        StringAssert.Contains(report[0], "更换官方地图");
        Assert.AreEqual(report[0], report[1]);
        Assert.AreEqual("刷新地图", report[2]);
        Assert.AreEqual("刷新中继", report[3]);
        Assert.AreEqual("0", report[4]);
    }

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
