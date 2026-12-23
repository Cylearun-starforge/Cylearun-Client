using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class CylearunMapTests
{
    private readonly string _game = Path.Combine(Path.GetTempPath(), "CylearunMaps-" + Guid.NewGuid());

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_game)) Directory.Delete(_game, recursive: true);
    }

    [TestMethod]
    public void SkirmishOffersOnlyIndexedBattleMapsWithTheTraditionalMode()
    {
        Write("INI", "CylearunMaps.ini", @"[MultiMaps]
1=Maps\Battle\围困之都
2=Maps\Battle\海战图
3=Maps\Battle\丢失的地图
4=Maps\Battle\..\Test\测试图

[Maps\Battle\围困之都]
GameModes=标准对决, 标准对决-传统,小队对决
MaxPlayers=4
[Maps\Battle\海战图]
GameModes=标准对决,标准对决-传统扩展
[Maps\Battle\丢失的地图]
GameModes=标准对决-传统
[Maps\Battle\..\Test\测试图]
GameModes=标准对决-传统
[Maps\Battle\未收录]
GameModes=标准对决-传统");
        const string map = @"[Header]
NumberStartingPoints=4
Waypoint1=259,82
Waypoint2=234,56
Waypoint3=254,43
Waypoint4=277,66
[Basic]
GameMode=standard,high";
        Write("Maps/Battle", "围困之都.map", map);
        Write("Maps/Battle", "海战图.map", map);
        Write("Maps/Battle", "未收录.map", map);
        Write("Maps/Test", "测试图.map", map);

        var entry = new MapCatalogService().LoadSkirmishMaps(_game).Single();

        Assert.AreEqual("围困之都", entry.Id);
        Assert.AreEqual("2-4 Player", entry.PlayerRangeLabel);
        Assert.IsFalse(entry.Description.Contains("1-4"), "The description must not override the map's actual capacity.");
        Assert.AreEqual(Path.Combine(_game, "Maps", "Battle", "围困之都.map"), entry.FilePath);
        CollectionAssert.AreEqual(new[] { "标准对决-传统" }, entry.Modes.ToArray());
        Assert.AreEqual(259, entry.SpawnPoints[0].CellX);
        Assert.AreEqual(82, entry.SpawnPoints[0].CellY);
    }

    [DataTestMethod]
    [DataRow(6, 4)]
    [DataRow(2, 2)]
    public void SkirmishCapsPlayersAndSelectableStartsAtTheLowerLimit(int catalogLimit, int expected)
    {
        Write("INI", "CylearunMaps.ini", $@"[MultiMaps]
26=Maps\Battle\谭雅的竞技场
[Maps\Battle\谭雅的竞技场]
GameModes=标准对决,标准对决-传统,小队对决,自由混战
MinPlayers=1
MaxPlayers={catalogLimit}");
        Write("Maps/Battle", "谭雅的竞技场.map", @"[Header]
NumberStartingPoints=4
Waypoint1=227,61
Waypoint2=282,60
Waypoint3=283,99
Waypoint4=229,99
Waypoint5=0,0
Waypoint6=0,0");

        var entry = new MapCatalogService().LoadSkirmishMaps(_game).Single();

        Assert.AreEqual(expected, entry.MaxPlayers);
        Assert.AreEqual(expected, entry.SpawnPoints.Count);
        Assert.AreEqual(expected, entry.SpawnPoints.Last().Index);
    }

    [TestMethod]
    public void MissingGameOrIncompleteInstallOffersNoSkirmishMaps()
    {
        var service = new MapCatalogService();
        Assert.AreEqual(0, service.LoadSkirmishMaps(_game).Count);

        Directory.CreateDirectory(_game);
        Assert.AreEqual(0, service.LoadSkirmishMaps(_game).Count);

        Write("INI", "CylearunMaps.ini", "[MultiMaps]\n1=Maps\\Battle\\围困之都");
        Assert.AreEqual(0, service.LoadSkirmishMaps(_game).Count);
    }

    [TestMethod]
    public void SiegeIsTheFirstChoiceEvenIfAnotherMapComesFirstInTheIndex()
    {
        Write("INI", "CylearunMaps.ini", @"[MultiMaps]
1=Maps\Battle\世仇
2=Maps\Battle\围困之都
[Maps\Battle\世仇]
GameModes=标准对决-传统
[Maps\Battle\围困之都]
GameModes=标准对决-传统");
        const string map = "[Header]\nNumberStartingPoints=2\nWaypoint1=1,1\nWaypoint2=2,2";
        Write("Maps/Battle", "世仇.map", map);
        Write("Maps/Battle", "围困之都.map", map);

        var maps = new MapCatalogService().LoadSkirmishMaps(_game);

        CollectionAssert.AreEqual(new[] { "围困之都", "世仇" }, maps.Select(m => m.Id).ToArray());
    }

    [TestMethod]
    public void MissingSecondStartCannotBeReplacedByAnUnrelatedLaterWaypoint()
    {
        Write("INI", "CylearunMaps.ini", @"[MultiMaps]
1=Maps\Battle\损坏的地图
[Maps\Battle\损坏的地图]
GameModes=标准对决-传统
MaxPlayers=2");
        Write("Maps/Battle", "损坏的地图.map", @"[Header]
NumberStartingPoints=3
Waypoint1=22,27
Waypoint2=0,0
Waypoint3=71,98");

        Assert.AreEqual(0, new MapCatalogService().LoadSkirmishMaps(_game).Count);
    }

    private void Write(string folder, string name, string contents)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_game, folder));
        File.WriteAllText(Path.Combine(directory.FullName, name), contents);
    }
}
