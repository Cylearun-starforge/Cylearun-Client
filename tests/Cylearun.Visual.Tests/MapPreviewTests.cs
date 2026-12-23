using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class MapPreviewTests
{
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
