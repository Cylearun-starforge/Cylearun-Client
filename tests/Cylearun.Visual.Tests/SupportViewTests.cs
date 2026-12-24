using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class SupportViewTests
{
    [TestMethod]
    public void ReportPreviewShowsOnlyExportableRowsAndIdentifiesTheLastFailure()
    {
        CollectionAssert.AreEqual(new[]
        {
            "LauncherReport 启动器异常退出 / 只读 True / 可保存 True",
            "EngineReport 游戏在退出时发生异常 / 只读 True / 可保存 True",
            "EmptyReport 暂无可导出的日志 / 只读 True / 可保存 False"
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
    }
}
