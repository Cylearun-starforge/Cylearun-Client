using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class UpdateTests
{
#if DEVELOPER
    private const string RequiredVersion = "99.0.0";
#else
    private const string RequiredVersion = "v0.4.2.05.D";
#endif
#if DEVELOPER
    [TestMethod]
    public void DeveloperCenterIdentifiesTheLauncherOnlyChannelAndExplainsCancellation()
    {
        var text = File.ReadAllText(Path.Combine(Output, "DeveloperPolicy.txt"));
        StringAssert.Contains(text, "GitHub Releases");
        StringAssert.Contains(text, "仅更新启动器");
        StringAssert.Contains(text, "取消");
    }

    [TestMethod]
    public void AutomaticCountdownStartsWithAReadyShadowAndCancellationReclaimsItsRuntime()
    {
        Assert.AreEqual("True,False", File.ReadAllText(Path.Combine(Output, "DeveloperShadow.txt")));
    }

    [TestMethod]
    public void OnlyAnIdleHomeStartsTheFiveSecondCountdownAndClosingThePanelCancelsIt()
    {
        CollectionAssert.AreEqual(new[]
        {
            "True,False,False,True", "False,True,False,False", "False,True,False,False", "False,True,False,False"
        }, File.ReadAllLines(Path.Combine(Output, "DeveloperRestart.txt")));
    }

    [DataTestMethod]
    [DataRow("DeveloperBusy.txt")]
    [DataRow("DeveloperInGame.txt")]
    [DataRow("DeveloperStale.txt")]
    public void BusySessionsAndInvalidNewSignaturesNeverStartAnAutomaticDownload(string result)
    {
        foreach (string row in File.ReadAllLines(Path.Combine(Output, result)))
            Assert.AreEqual("0,False,99.0.0", row);
    }

    [TestMethod]
    public void DeveloperStartupShowsACancellableDownloadAndCancellationDiscardsThePackage()
    {
        Assert.AreEqual("1,True,False,False", File.ReadAllText(Path.Combine(Output, "DeveloperCancel.txt")));
    }
#endif
    [TestMethod]
    public void IndexedOfferDistinguishesFullSizeFromTransferSize()
    {
        var text = File.ReadAllText(Path.Combine(Output, "IndexedOffer.txt"));
        StringAssert.Contains(text, "按需下载");
        StringAssert.Contains(text, "完整包 116 MB");
    }

    [TestMethod]
    public void OfflineStartupUsesOnlyItsOwnSignedChannelAndPermittedGameRoot()
    {
#if DEBUG || DEVELOPER
        const string root = "ExternalLC";
#else
        const string root = "Game";
#endif
#if DEVELOPER
        const string player = "none", developer = "99.0.0";
#else
        const string player = "99.0.0", developer = "none";
#endif
        CollectionAssert.AreEqual(new[] { $"player {player} {root}", $"developer {developer} {root}" },
            File.ReadAllLines(Path.Combine(Output, "EditionStartup.txt")));
    }

    [TestMethod]
    public void UpdateDiagnosticsRecordOfflineFailureAndInterruptedInstallWithoutNetworkDetails()
    {
        var rows = File.ReadAllLines(Path.Combine(Output, "UpdateSupport.txt"));
        CollectionAssert.AreEqual(new[] { "UpdateCheckFailed", "UpdateInterrupted", "UpdateInterrupted" },
            rows.Select(row => row.Split(' ')[2]).ToArray());
        Assert.IsFalse(rows.Any(row => row.Contains("example.invalid") || row.Contains("private")));
    }

    [DataTestMethod]
    [DataRow("RecoveryAvailable", "可继续 True", "有修复指引 False")]
    [DataRow("RecoveryBlocked", "可继续 False", "有修复指引 True")]
    public void InterruptedOptionalInstallBlocksPlayAndProtectsTheCache(string state, string resume, string guidance)
    {
        CollectionAssert.AreEqual(new[]
        {
            "启动提示 True", "禁止开局 True", "检查更新 False", resume, "提供下载 False", guidance
        }, File.ReadAllLines(Path.Combine(Output, state + ".txt")));
    }

    [TestMethod]
    public void InterruptedInstallPointsToTheUpdaterBesideTheLauncher()
    {
        string guidance = File.ReadAllText(Path.Combine(Output, "RecoveryHint.txt"));
        StringAssert.Contains(guidance, "客户端根目录");
        StringAssert.Contains(guidance, "Cylearun.Updater.exe");
    }

    [TestMethod]
    public void ExistingClientChecksNewerVerifiedPolicyBeforeLaunching()
    {
        Assert.AreEqual("拦截 True " + RequiredVersion, File.ReadAllText(Path.Combine(Output, "SecondWindow.txt")));
    }

    [TestMethod]
    public void CachedRequiredUpdateInterceptsPlayWhenOffline()
    {
        CollectionAssert.AreEqual(new[] { "战役打开更新 True", "遭遇战打开更新 True", "目标版本 " + RequiredVersion, "预警 True" },
            File.ReadAllLines(Path.Combine(Output, "RequiredUpdate.txt")));
    }
}
