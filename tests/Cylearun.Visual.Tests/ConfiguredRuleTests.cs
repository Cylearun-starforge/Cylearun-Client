using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class ConfiguredRuleTests
{
    [TestMethod]
    public void ModeCardsAndQuickMatchDisplayTheConfiguredLabelButSelectById()
    {
        CollectionAssert.AreEqual(new[] { "极夜行动", "极夜行动", "NightOps", "极夜行动" },
            File.ReadAllLines(Path.Combine(Output, "ConfiguredModeLabel.txt")));
    }

    [TestMethod]
    public void ForcedNumbersOutsideTheStandardListAreVisibleOnlyWhileForced()
    {
        CollectionAssert.AreEqual(new[] { "1000000 20 True True", "15000 3 False False" },
            File.ReadAllLines(Path.Combine(Output, "ConfiguredNumbers.txt")));
    }

    [TestMethod]
    public void SwitchingModesLocksConfiguredControlsAndRestoresPlayerChoices()
    {
        CollectionAssert.AreEqual(new[]
        {
            "自由混战 True False 20000 False",
            "标准对战[传统] False True 10000 True"
        }, File.ReadAllLines(Path.Combine(Output, "ConfiguredRuleSwitch.txt")));
    }
}
