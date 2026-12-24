using System.Text;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class LightConeIntelligenceTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CylearunIntel-" + Guid.NewGuid());
    private string MapPath => Path.Combine(_root, "Maps", "Custom", "港口.map");
    private const string Map = "[Basic]\nAuthor=原作者\nMultiplayerOnly=yes\nMaxPlayer=2\n" +
        "[Header]\nStartX=228\nStartY=35\nWidth=55\nHeight=50\nWaypoint1=233,75\nWaypoint2=278,43\n";
    private const string Intelligence = "[CylearunIntel]\nVersion=1\nAuthor=海风\nBriefing=守住桥头。\n";

    [TestInitialize]
    public void SetUp() => Directory.CreateDirectory(Path.GetDirectoryName(MapPath)!);

    [TestCleanup]
    public void CleanUp() => Directory.Delete(_root, recursive: true);

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EditorAndCustomCatalogReadTheMapUntilASidecarIsSaved(bool gbk)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = (gbk ? Encoding.GetEncoding(936) : Encoding.UTF8).GetBytes(Map + Intelligence);
        File.WriteAllBytes(MapPath, bytes);
        var map = new MapCatalogService().LoadCustomMaps(_root).Single();
        Assert.AreEqual("海风", map.Author);
        Assert.AreEqual("守住桥头。", map.Description);
        var edit = MapIntelligenceFile.BeginEdit(map);
        Assert.AreEqual("海风", edit.Data.Author);
        Assert.AreEqual("守住桥头。", edit.Data.Briefing);
        edit.Data.Briefing = "重兵布防西岸。";
        edit.Save();
        Assert.AreEqual("重兵布防西岸。", MapIntelligenceFile.Refresh(map).Description);
        File.Delete(Path.ChangeExtension(MapPath, ".intel.toml"));
        Assert.AreEqual("守住桥头。", MapIntelligenceFile.Refresh(map).Description);
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(MapPath));
    }

    [TestMethod]
    public void SplitIntelRetainsSpacesAcrossMapSaveAndEditorReload()
    {
        // LightCone's INI checker defaults to 128 bytes. Numbered lines may be sorted by the editor.
        File.WriteAllText(MapPath, Map + "[CylearunIntel]\nVersion=1\n" +
            "AuthorParts=2\nAuthor1=|海风|\nAuthor2=|工作室|\n" +
            "BriefingParts=3\nBriefing2=| B 组 |\nBriefing1=|A 组进攻，|\nBriefing3=|守桥。|\n");
        var map = new MapCatalogService().LoadCustomMaps(_root).Single();
        Assert.AreEqual("海风工作室", map.Author);
        Assert.AreEqual("A 组进攻， B 组 守桥。", map.Description);
        var edit = MapIntelligenceFile.BeginEdit(map);
        Assert.AreEqual("A 组进攻， B 组 守桥。", edit.Data.Briefing);
        edit.Save();
        Assert.AreEqual("海风工作室", MapIntelligenceFile.Refresh(map).Author);
    }

    [TestMethod]
    public void BrushCellsAlignWithPreviewAndDoNotAddStartingLocations()
    {
        // 白杨木屋.map pairs the cells 97052 and 20065 with header positions (233,75) and (278,43).
        File.WriteAllText(MapPath, Map + Intelligence + "Point1=52,97,西岸,桥头\nPoint3=65,20,高地\nPoint4=60,60,油井");
        var map = new MapCatalogService().LoadCustomMaps(_root).Single();
        Assert.AreEqual(2, map.SpawnPoints.Count);
        Assert.AreEqual(2, map.MaxPlayers);
        Assert.AreEqual(3, map.Landmarks.Count);
        Assert.AreEqual("西岸,桥头", map.Landmarks[0].Label);
        Assert.AreEqual(0.090909, map.Landmarks[0].X, 0.000001);
        Assert.AreEqual(0.8, map.Landmarks[0].Y, 0.000001);
        Assert.AreEqual(0.909091, map.Landmarks[1].X, 0.000001);
        Assert.AreEqual(0.16, map.Landmarks[1].Y, 0.000001);
        Assert.AreEqual("油井", MapIntelligenceFile.BeginEdit(map).Data.Landmarks[2].Label);
    }

    [TestMethod]
    public void BadBrushEntriesCannotHideTheMapOrDiscardOtherValidIntelligence()
    {
        File.WriteAllText(MapPath, Map + Intelligence + "Point1=52,97,\nPoint2=bad\nPoint3=52,97,渡口\n" +
            "Point4=-2147483648,2147483647,越界\nPoint25=52,97,溢出\n");
        var map = new MapCatalogService().LoadCustomMaps(_root).Single();
        Assert.AreEqual("守住桥头。", map.Description);
        Assert.AreEqual("渡口", map.Landmarks.Single().Label);
        Assert.AreEqual(2, map.SpawnPoints.Count);
    }

    [TestMethod]
    public void InvalidEmbeddedTextDoesNotPreventEditingValidPins()
    {
        File.WriteAllText(MapPath, Map + "[CylearunIntel]\nVersion=1\nAuthor=" + new string('甲', 49) +
            "\nBriefing=损坏\0文字\nPoint1=52,97,港池");
        var map = new MapCatalogService().LoadCustomMaps(_root).Single();
        var edit = MapIntelligenceFile.BeginEdit(map);
        Assert.AreEqual("原作者", edit.Data.Author);
        Assert.AreEqual("", edit.Data.Briefing);
        Assert.AreEqual("港池", edit.Data.Landmarks.Single().Label);
    }
}
