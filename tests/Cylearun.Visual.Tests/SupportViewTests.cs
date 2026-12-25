using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class SupportViewTests
{
    [TestMethod]
    public void FailedCustomLaunchesDistinguishMapsWithoutUsingLocalFileNames()
    {
        var rows = File.ReadAllLines(Path.Combine(Output, "FailedCustomMaps.txt")).Skip(2).ToArray();
        Assert.AreEqual(4, rows.Length);
        StringAssert.Contains(rows[1], " GameLaunchFailed ");
        StringAssert.Contains(rows[3], " GameLaunchFailed ");
        string text = string.Join("\n", rows);
        StringAssert.Contains(text, "map=\"自定义地图 0D47D2F4\"");
        StringAssert.Contains(text, "map=\"自定义地图 6D620A68\"");
        Assert.IsFalse(text.Contains("private-"));
    }

    [TestMethod]
    public void MissingGameStillReportsOneCorrelatedLaunchAttempt()
    {
        var rows = File.ReadAllLines(Path.Combine(Output, "FailedMatch.txt"));
        Assert.AreEqual(2, rows.Length);
        StringAssert.Contains(rows[0], " GameLaunchRequested ");
        StringAssert.Contains(rows[0], " match=skirmish ");
        StringAssert.Contains(rows[1], " GameLaunchFailed ");
        StringAssert.Contains(rows[1], " message=");
        Assert.AreEqual(rows[0].Split(" session=")[1].Split(' ')[0], rows[1].Split(" session=")[1].Split(' ')[0]);
    }

    [TestMethod]
    public void ReportPreviewShowsOnlyExportableRowsAndIdentifiesTheLastFailure()
    {
        CollectionAssert.AreEqual(new[]
        {
            "LauncherReport 启动器异常退出 / 只读 True / 可保存 True",
            "EngineReport 游戏在退出时发生异常 / 只读 True / 可保存 True",
            "EmptyReport 暂无可导出的日志 / 只读 True / 可保存 False",
            "StructuredReport 联机对局结束后回房失败 / 只读 True / 可保存 True"
        }, File.ReadAllLines(Path.Combine(Output, "SupportActions.txt")));
        CollectionAssert.AreEqual(new[]
        {
            "2026-12-23T16:21:40.500Z 0.3.0 LauncherStarted",
            "2026-12-23T16:22:20.300Z 0.3.0 GameStarted",
            "2026-12-23T16:28:21.900Z 0.3.0 GameCrashedDuringShutdown",
            "2026-12-23T16:30:12.000Z 0.3.0 LauncherCrashed InvalidOperationException 0x80131509 Launcher!06000011+00000002",
            "2026-12-23T16:31:20.100Z 0.3.0 LauncherStarted"
        }, File.ReadAllLines(Path.Combine(Output, "LauncherReport.txt")));
        Assert.AreEqual("", File.ReadAllText(Path.Combine(Output, "EmptyReport.txt")));
        var rows = File.ReadAllLines(Path.Combine(Output, "StructuredReport.txt"));
        Assert.AreEqual(5, rows.Length);
        Assert.AreEqual("2026-12-23T16:31:20.100Z 0.3.0 LauncherExited", rows[0]);
        StringAssert.Contains(rows[1], "engineVersion=v0.4.2.01.Develop match=multiplayer");
        StringAssert.Contains(File.ReadAllText(Path.Combine(Output, "MatchInfo.txt")),
            "联机房间   ·   LC v0.4.2.01.Develop   ·   开发者版 0.5.0-dev.1");
        StringAssert.Contains(rows[2], "mapSha1=12ae9564");
        StringAssert.Contains(rows[3], "0x006847A2 gamemd.exe+0x2847A2");
        StringAssert.Contains(rows[4], @"读取 <GAME>\Maps\siege.map 失败，无法写入 <USER>\Cache\room.ini。");
        Assert.IsFalse(rows[4].Contains("hidden") || rows[4].Contains("Alice"));
    }
}
