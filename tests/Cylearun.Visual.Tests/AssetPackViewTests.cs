using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class AssetPackViewTests
{
    [TestMethod]
    public void FilteringTheOpenedArchiveSearchesPathsAndNeverLeavesAnUnrelatedPreview()
    {
        CollectionAssert.AreEqual(new[]
        {
            "目录 2 / 选中 -1 / 预览 0", "名称 1 / 找到 1 / 3", "无结果 0 / Visible",
            "清空 3 / 原始大小 5 B", "离开 0 / 0"
        }, File.ReadAllLines(Path.Combine(Output, "AssetSearch.txt")));
    }

    [TestMethod]
    public void StartingWithAPackRequiresAnExplicitUnlockAndClearsThePassphrase()
    {
        CollectionAssert.AreEqual(new[] { "等待输入 True / 0", "打开 3 / 口令长度 0" },
            File.ReadAllLines(Path.Combine(Output, "AssetPack.txt")));
    }
}
