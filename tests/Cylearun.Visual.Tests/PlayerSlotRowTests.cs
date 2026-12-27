using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;
using VerifyMSTest;

namespace Cylearun.Visual.Tests;

[TestClass]
public class PlayerSlotRowTests : VerifyBase
{
    [TestMethod]
    public void GuestRefreshAfterOfficialMapRepairLetsTheHostReceiveReadyWithoutRestart()
    {
        var lines = File.ReadAllLines(Path.Combine(Output, "GuestMapRepair.txt"));
        CollectionAssert.AreEqual(new[]
        {
            "MapMismatch False READY 0 2 0 2", "None False READY 0 2 0 0", "Island 2", "None True READY 1 2 0 0"
        }, lines, string.Join(Environment.NewLine, lines));
    }

    [TestMethod]
    public void LongestBlockerAndPingStayWithinTheNameCardAtBothRoomWidths()
    {
        var design = Read("RoomGuest", ".fit");
        foreach (int width in new[] { 683, 340 })
        {
            var layout = width == 683 ? design : Read("RoomGuest", ".fit.340");
            Assert.AreEqual(width, layout.Width, 0.001);
            double scale = width / 683d;
            Assert.AreEqual(121 * scale, layout.Height, 0.001);
            Box Part(string id)
            {
                var box = layout.Parts[id];
                var normalized = new Box(box.X / scale, box.Y / scale, box.Width / scale, box.Height / scale);
                var expected = design.Parts[id];
                Assert.AreEqual(expected.X, normalized.X, 0.001, id);
                Assert.AreEqual(expected.Y, normalized.Y, 0.001, id);
                Assert.AreEqual(expected.Width, normalized.Width, 0.001, id);
                Assert.AreEqual(expected.Height, normalized.Height, 0.001, id);
                return normalized;
            }
            var card = Part("NameCard");
            var status = Part("RoomStatus");
            var badge = Part("RoomReadiness");
            var ping = Part("RoomPing");
            Assert.IsTrue(badge.X + badge.Width <= ping.X);
            foreach (var part in new[] { badge, ping })
            {
                Assert.IsTrue(part.Width > 0 && part.Height > 0);
                Assert.IsTrue(part.X >= status.X && part.X + part.Width <= status.X + status.Width);
                Assert.IsTrue(part.Y >= status.Y && part.Y + part.Height <= status.Y + status.Height);
                Assert.IsTrue(part.X >= card.X && part.X + part.Width <= card.X + card.Width);
                Assert.IsTrue(part.Y >= card.Y && part.Y + part.Height <= card.Y + card.Height);
            }
        }
    }

    [TestMethod]
    public void ReadOnlyGuestSeatShowsBlockerAndAdviceUntilTheIssueClears()
    {
        var badges = File.ReadAllLines(Path.Combine(Output, "RoomBadges.txt"));
        StringAssert.StartsWith(badges[0], "缺少地图|缺少地图，请补齐地图后刷新");
        StringAssert.StartsWith(badges[1], "地图不符|地图内容不一致，请安装相同地图后刷新");
        StringAssert.StartsWith(badges[2], "规则不符|规则不一致，请核对游戏本体和规则版本");
        StringAssert.StartsWith(badges[3], "中继不可用|中继不可用，请刷新中继列表");
        Assert.AreEqual("未准备|", badges[4]);
    }

    [DataTestMethod]
    [DataRow("Bot")]
    [DataRow("Human")]
    [DataRow("Empty")]
    public void BadgeNeverInvokesASeatActionOrTheFactionSelector(string state)
    {
        CollectionAssert.AreEqual(new[] { "徽章", "徽章", "徽章", "徽章" },
            File.ReadAllLines(Path.Combine(Output, $"PlayerSlotRow.{state}.badge.txt")));
        Assert.AreEqual(state == "Human", Read(state).Parts.ContainsKey("RankIcon"));
    }

#if DEBUG || DEVELOPER
    [TestMethod]
    public void RoomPreviewUsesTheBundledLauncherAndTwoHumanSeats()
    {
        var preview = File.ReadAllText(Path.Combine(Output, "RoomDryRun.txt"));
        StringAssert.Contains(preview, "Syringe.exe");
        StringAssert.Contains(preview, "-SPAWN -CD -SPEEDCONTROL -LOG");
        StringAssert.Contains(preview, "PlayerCount=2");
        StringAssert.Contains(preview, "[Tunnel]");
    }
#endif

    [TestMethod]
    public void RoomHostCanRemoveTheComputerWithoutRemovingAnotherPlayer()
    {
        Assert.AreEqual("False,Empty,Nova", File.ReadAllText(Path.Combine(Output, "RoomRemoveBot.txt")));
    }

    [TestMethod]
    public void RestoringAComputerPreservesColorsAndStartsClaimedWhileItWasAbsent()
    {
        CollectionAssert.AreEqual(new[] { "Human,2,2", "Bot,0,R" },
            File.ReadAllLines(Path.Combine(Output, "ReactivatedBot.txt")));
    }

    [DataTestMethod]
    [DataRow("Skirmish", "1,5")]
    [DataRow("Raid", "1,5")]
    [DataRow("Room", "2,0")]
    public void SelectingAnOccupiedColorExchangesItWithTheOtherSeat(string mode, string expected)
    {
        Assert.AreEqual(expected, File.ReadAllText(Path.Combine(Output, mode + "ColorConflict.txt")));
    }

    [TestMethod]
    public void NewlyAddedComputerUsesAnUnclaimedColor()
    {
        var colors = File.ReadAllLines(Path.Combine(Output, "SkirmishAddedColors.txt"));
        Assert.AreEqual("3", colors[0]);
        Assert.AreEqual("6", colors[1]);
        Assert.AreEqual(3, colors.Distinct().Count());
    }

    [TestMethod]
    public void HostCanEditAllSeatsAndAnUnsyncedGuestHasNoEditControls()
    {
        var teams = File.ReadAllLines(Path.Combine(Output, "RoomTeams.txt"));
        var colors = File.ReadAllLines(Path.Combine(Output, "RoomColors.txt"));
        Assert.AreEqual("3", teams[0]);
        Assert.AreEqual("D,None", teams[^1]);
        Assert.AreEqual("3", colors[0]);
        Assert.AreEqual("13,#783C00,6,#00FFFF", colors[^1]);
        Assert.AreEqual(0, File.ReadAllLines(Path.Combine(Output, "RoomGuest.txt")).Length);
    }

    [TestMethod]
    public void SkirmishColorListAllowsDirectSelectionFromTheFullPalette()
    {
        var colors = File.ReadAllLines(Path.Combine(Output, "SkirmishColors.txt"));
        CollectionAssert.AreEqual(new[]
        {
            "2", "白色,深红,红色,橘色,黄色,蓝色,天蓝,深蓝,绿色,深绿,紫色,深紫,粉色,褐色", "13,#783C00,6,#00FFFF"
        }, colors);
    }

    [TestMethod]
    public void SkirmishPlayerAndComputerCanPickAnyTeamOrPlayUnallied()
    {
        var teams = File.ReadAllLines(Path.Combine(Output, "SkirmishTeams.txt"));
        CollectionAssert.AreEqual(new[] { "2", "无队伍,A 队,B 队,C 队,D 队", "D,None" }, teams);
    }

    [TestMethod]
    public void RemovingTheLastComputerLeavesAReusableEmptySeat()
    {
        var seats = File.ReadAllLines(Path.Combine(Output, "SkirmishLastSeat.txt"));
        Assert.AreEqual(2, seats.Length);
        Assert.AreEqual("空位", seats[1]);
    }

    [TestMethod]
    public void OnlyComputerAvatarMenusExposeRemovalAndDeletingTheAddedComputerFreesCapacity()
    {
        var states = File.ReadAllLines(Path.Combine(Output, "SkirmishRemove.txt"));
        Assert.AreEqual("移除电脑,移除电脑", states[0]);
        StringAssert.EndsWith(states[1], ",冷酷的电脑,空位");
        Assert.AreEqual("Visible", states[2]);
    }

    [DataTestMethod]
    [DataRow("Bot", "冷酷的电脑", "冷酷的电脑")]
    [DataRow("Empty", "冷酷的电脑", "冷酷的电脑")]
    [DataRow("Human", "用户名test", "用户名test")]
    public void AvatarAddsToAnEmptySlotButNeverRemovesWithoutAMenuChoice(string initial, string first, string second)
    {
        var names = File.ReadAllLines(Path.Combine(Output, $"PlayerSlotRow.{initial}.avatar.txt"));
        CollectionAssert.AreEqual(new[] { first, second }, names);
    }

    [TestMethod]
    public void OutsideSkirmishAvatarStillCyclesFromComputerToHumanThenEmpty()
    {
        var names = File.ReadAllLines(Path.Combine(Output, "PlayerSlotRow.Bot.style.avatar.txt"));
        CollectionAssert.AreEqual(new[] { "玩家2", "空位" }, names);
    }

    [DataTestMethod]
    [DataRow("Human")]
    [DataRow("Bot")]
    [DataRow("Empty")]
    public async Task LayoutMatchesDesign(string state)
    {
        var name = $"PlayerSlotRow.{state}";
        await VerifyFile(Path.Combine(Output, name + ".json"))
            .UseDirectory("Snapshots").UseFileName(name).DisableDiff();
        if (Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
            ImageSnapshot.Verify(TestContext, Path.Combine(Output, name + ".png"));
    }

    [TestMethod]
    public async Task RoomGuestLayoutMatchesDesign() =>
        await VerifyFile(Path.Combine(Output, "PlayerSlotRow.RoomGuest.json"))
            .UseDirectory("Snapshots").UseFileName("PlayerSlotRow.RoomGuest").DisableDiff();

    private record Box(double X, double Y, double Width, double Height);
    private record Layout(double Width, double Height, Dictionary<string, Box> Parts);

    private static Layout Read(string state, string suffix = "") =>
        JsonSerializer.Deserialize<Layout>(File.ReadAllText(Path.Combine(Output, $"PlayerSlotRow.{state}{suffix}.json")))!;

    [DataTestMethod]
    [DataRow("Human")]
    [DataRow("Bot")]
    [DataRow("Empty")]
    [DataRow("RoomGuest")]
    public void FramesKeepPsdOverhang(string state)
    {
        var design = Read(state);
        Assert.AreEqual(683, design.Width);
        Assert.AreEqual(121, design.Height);
        var avatar = design.Parts["Avatar"];
        foreach (var card in new[] { design.Parts["NameCard"], design.Parts["FactionCard"] })
        {
            // 自定义游戏.psd: avatar y=142..263, cards y=148..258, including glow.
            Assert.AreEqual(6, card.Y - avatar.Y);
            Assert.AreEqual(5, avatar.Y + avatar.Height - card.Y - card.Height);
        }
    }

    [DataTestMethod]
    [DataRow("Human")]
    [DataRow("Bot")]
    [DataRow("Empty")]
    public void PartsScaleUniformlyAndStayCentered(string state)
    {
        var design = Read(state);
        foreach (var width in new[] { 400, 540, 1024 })
            Check($".{width}", width, width * 121d / 683);
        Check(".host", 400, 200);

        void Check(string suffix, double width, double height)
        {
            var actual = Read(state, suffix);
            Assert.AreEqual(width, actual.Width, 0.001, suffix);
            Assert.AreEqual(height, actual.Height, 0.001, suffix);
            double scale = Math.Min(width / 683, height / 121);
            double left = (width - 683 * scale) / 2;
            double top = (height - 121 * scale) / 2;
            CollectionAssert.AreEquivalent(design.Parts.Keys.ToArray(), actual.Parts.Keys.ToArray(), suffix);
            foreach (var (id, box) in actual.Parts)
            {
                var normalized = new Box(Math.Round((box.X - left) / scale, 2), Math.Round((box.Y - top) / scale, 2),
                    Math.Round(box.Width / scale, 2), Math.Round(box.Height / scale, 2));
                Assert.AreEqual(design.Parts[id], normalized, $"{state}{suffix} {id}");
            }
        }
    }

    [TestMethod]
    public void RequiredResourcesLoad()
    {
        var failures = File.ReadAllLines(Path.Combine(Output, "ResourceFailures.txt"));
        Assert.AreEqual(0, failures.Length, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void BotStyleReplacesDifficultyInTheSameBox()
    {
        var styled = Read("Bot", ".style");
        Assert.IsFalse(styled.Parts.ContainsKey("Difficulty"));
        Assert.AreEqual(Read("Bot").Parts["Difficulty"], styled.Parts["BotStyle"]);
    }
}
