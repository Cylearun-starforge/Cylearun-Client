using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class MapPreviewTests
{
#if DEBUG || DEVELOPER
    [TestMethod]
    public void DiagnosticsFollowsTheSaveDialogAndClearsObsoleteCommands()
    {
        var preview = File.ReadAllText(Path.Combine(Output, "SaveDryRun.txt"));
        StringAssert.Contains(preview, "LoadSaveGame=Yes");
        StringAssert.Contains(preview, "SaveGameName=West.SAV");
        Assert.IsFalse(preview.Contains("Scenario="));
        CollectionAssert.AreEqual(new[] { "存档已更改或移除，请刷新列表后重新选择。", "", "请先选择存档。", "" },
            File.ReadAllLines(Path.Combine(Output, "InvalidSaveDryRun.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(Output, "CampaignFixture", "spawn.ini")));
    }

    [TestMethod]
    public void DiagnosticsReflectsTheSelectedMissionAndDifficultyWithoutWritingGameFiles()
    {
        var preview = File.ReadAllText(Path.Combine(Output, "CampaignDryRun.txt"));
        StringAssert.Contains(preview, @"Scenario=Maps\StartMission.map");
        StringAssert.Contains(preview, "DifficultyModeHuman=2");
        StringAssert.Contains(preview, "DifficultyModeComputer=0");
        Assert.IsFalse(File.Exists(Path.Combine(Output, "CampaignFixture", "spawn.ini")));
    }
#endif

    [TestMethod]
    public void StoryDlcAndArchivesUseTheInstalledMissionIndex()
    {
        CollectionAssert.AreEqual(new[]
        {
            "主线 True", "红色警戒2 False", "尤里的复仇 True", "档案 3", "初选 序幕-开拓者",
            "可开始 True", "缺文件可开始 False", "旧目录残留 False", "移除后可开始 False"
        }, File.ReadAllLines(Path.Combine(Output, "InstalledMissions.txt")));
    }

    [TestMethod]
    public void RescanningCustomMapsPicksUpNewFilesWithoutChangingTheRoomOrDroppingSearch()
    {
        CollectionAssert.AreEqual(new[]
        {
            "找到 1", "候选 沿岸岛屿", "作者 灯塔", "房间 围困之都", "移除后可确认 False", "搜索 沿岸"
        }, File.ReadAllLines(Path.Combine(Output, "RescanMaps.txt")));
    }

    [TestMethod]
    public void CampaignWriteFailureKeepsTheLauncherOpen() =>
        StringAssert.Contains(File.ReadAllText(Path.Combine(Output, "CampaignWriteFailure.txt")), "启动失败");

    [TestMethod]
    public void SearchInModeSelectorFollowsACustomMapIntoTheCorrectTab() =>
        Assert.AreEqual("非官方海岛", File.ReadAllText(Path.Combine(Output, "CustomMapChoice.txt")));

    [TestMethod]
    public void MapSearchNeverConfirmsAHiddenMapAndRandomClearsAnExplicitStart()
    {
        CollectionAssert.AreEqual(new[] { "作者匹配 1", "空结果可确认 False", "仍在选图 True", "出生点 R" },
            File.ReadAllLines(Path.Combine(Output, "MapChoices.txt")));
    }

    [TestMethod]
    public void SkirmishCyclesPastOccupiedStartsAndClearsAnOutOfRangeStartOnMapChange() =>
        CollectionAssert.AreEqual(new[] { "3", "狭道", "R", "1", "R", "2" },
            File.ReadAllLines(Path.Combine(Output, "SkirmishStarts.txt")));

    [TestMethod]
    public void SkirmishKeepsOccupiedSeatsWhenAMapIsTooSmallAndTrimsOnlyEmptySeatsWhenItFits() =>
        CollectionAssert.AreEqual(new[]
        {
            "平原 True fue,allied,空位,soviet",
            "「狭道」最多支持 2 人，当前有 3 人。请返回房间移除 1 名电脑，或选择更大的地图。",
            "狭道 False fue,soviet"
        }, File.ReadAllLines(Path.Combine(Output, "SkirmishCapacity.txt")));

    [TestMethod]
    public void SkirmishExplainsHowToRecoverWhenARefreshedMapHasFewerStarts()
    {
        const string expected = "「狭道」最多支持 2 人，当前有 3 人。请移除 1 名电脑，或选择更大的地图。";
        Assert.AreEqual(expected, File.ReadAllText(Path.Combine(Output, "SkirmishChangedCapacity.txt")));
#if DEBUG || DEVELOPER
        Assert.AreEqual(expected, File.ReadAllText(Path.Combine(Output, "SkirmishCapacityPreview.txt")));
#endif
    }

    [TestMethod]
    public void MapsMissingAnImageKeepWorkingStartChoicesWithoutPromisingPinNavigation()
    {
        CollectionAssert.AreEqual(new[] { "可用编号 1,2", "2 号出生点已被占用。", "出生点 2", "人数 True", "定位提示 False" },
            File.ReadAllLines(Path.Combine(Output, "NoTerrain.txt")));
    }

    [TestMethod]
    public void RefreshingLandmarksRepaintsTheAnchorWithoutSelectingItsLabel() =>
        CollectionAssert.AreEqual(new[] { "#FFD700", "#000000" },
            File.ReadAllLines(Path.Combine(Output, "LandmarkRefresh.txt")));

    [TestMethod]
    public void DenseLandmarkNamesStayInsideTheFrameAndClearSpawnsAndEachOther()
    {
        CollectionAssert.AreEqual(new[] { "边角 4", "可定位 24" },
            File.ReadAllLines(Path.Combine(Output, "CrowdedTerrain.txt")));
    }

    [TestMethod]
    public void BattlefieldPlacesStartsRelativeToTerrainAndShowsTheAuthorsBriefing()
    {
        var labels = File.ReadAllLines(Path.Combine(Output, "Battlefield.txt"));
        foreach (var expected in new[] { "点位 0.250,0.750", "浮桥", "北风", "雪地", "72 × 84" })
            CollectionAssert.Contains(labels, expected);
    }

    [TestMethod]
    public void RaidRoomHasItsOwnBattleMapCapacityAndVisibleFactionSelector()
    {
        CollectionAssert.AreEqual(new[]
        {
            "缺图可开始 False", "有图可开始 True", "地图 围困之都", "座位 2", "队友 Empty",
            "虚构聊天 False", "阵营可见 True", "遭遇战地图 浮岛", "阵营 random"
        }, File.ReadAllLines(Path.Combine(Output, "Raid.txt")));
        Assert.AreEqual("7 人可演练 False", File.ReadAllText(Path.Combine(Output, "RaidCapacity.txt")));
    }

    [TestMethod]
    public void MissingSaveRefreshesTheListAndRequiresANewSelection()
    {
        CollectionAssert.AreEqual(new[] { "已有存档 True", "移除后可载入 False", "存档已更改或移除。列表已刷新，请重新选择。" },
            File.ReadAllLines(Path.Combine(Output, "RemovedSave.txt")));
    }

    [TestMethod]
    public void BattlefieldCanReloadTheSidecarWithoutRestarting()
    {
        Assert.AreEqual("注意西桥。", File.ReadAllText(Path.Combine(Output, "RefreshedBriefing.txt")));
    }

    [TestMethod]
    public void SelectorFitsTheWholeMapInTheThumbnailAndDetails()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Output, "MapSelector.json")));
        var covers = json.RootElement;
        Assert.AreEqual(3, covers.GetArrayLength());
        // A 282-wide thumbnail and the details pane both need to keep the right edge.
        Assert.IsTrue(covers[0].GetProperty("Width").GetDouble() <= 282);
        Assert.IsTrue(covers[1].GetProperty("Width").GetDouble() <= 398);
        foreach (var cover in covers.EnumerateArray())
            Assert.AreEqual(590d / 350, cover.GetProperty("Width").GetDouble() /
                cover.GetProperty("Height").GetDouble(), 0.001);
    }

    [TestMethod]
    public void LightConeTerrainImagesStillShowTheSelectedMapName()
    {
        var labels = File.ReadAllLines(Path.Combine(Output, "TerrainCover.txt"));
        Assert.AreEqual(1, labels.Count(t => t == "围困之都"));
    }

    [TestMethod]
    public void MissingCoverReplacesThePreviousTitleWithTheSelectedMapName()
    {
        var labels = File.ReadAllLines(Path.Combine(Output, "MissingCover.txt"));
        Assert.AreEqual(1, labels.Count(t => t == "无图战区"));
        CollectionAssert.DoesNotContain(labels, "围困之都");
    }

    [TestMethod]
    public void SkirmishShowsTheFullCoverWithOneTitleAndCurrentCapacity()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Output, "MapPreview.json")));
        var map = json.RootElement;
        // The cover already includes both titles. The live player range replaces the printed one.
        Assert.AreEqual(0, map.GetProperty("Titles").GetInt32());
        Assert.AreEqual(1, map.GetProperty("Counts").GetInt32());
        // The 590 × 350 cover fits inside the PSD's 886 × 525 frame without clipping.
        Assert.AreEqual(885, map.GetProperty("Width").GetDouble(), 0.01);
        Assert.AreEqual(525, map.GetProperty("Height").GetDouble(), 0.01);
        Assert.AreEqual(780.5, map.GetProperty("X").GetDouble(), 0.01);
        Assert.AreEqual(75, map.GetProperty("Y").GetDouble(), 0.01);
    }
}
