using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class IniAndSpawnTests
{
    [TestMethod]
    public void IniDocument_RoundTrip_PreservesOrderAndStripsComments()
    {
        const string sample = "; Header comment\n" +
                              "[Settings]\n" +
                              "Name = Commander ; inline comment\n" +
                              "Credits=10000\n" +
                              "ShortGame=Yes\n\n" +
                              "[Custom]\n" +
                              "Alpha=1\n";

        var doc = IniDocument.Parse(sample);
        Assert.AreEqual("Commander", doc.GetValue("Settings", "Name"));
        Assert.AreEqual(10000, doc.GetInt("Settings", "Credits"));
        Assert.IsTrue(doc.GetBool("Settings", "ShortGame"));
        Assert.AreEqual("1", doc.GetValue("Custom", "Alpha"));

        var serialized = doc.Serialize();
        StringAssert.Contains(serialized, "[Settings]\r\nName=Commander\r\nCredits=10000\r\nShortGame=Yes\r\n");
    }

    [TestMethod]
    public void SpawnIniBuilder_Skirmish_BuildsPlayersAlliancesAndOptions()
    {
        var slots = new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "PlayerOne", FactionId = "fue", ColorIndex = 5, SpawnLocation = 1, Team = PlayerTeam.A, IsHost = true },
            new PlayerSlot { State = SlotState.Bot, Difficulty = BotDifficulty.Hard, FactionId = "allied", ColorIndex = 2, SpawnLocation = 3, Team = PlayerTeam.A },
            new PlayerSlot { State = SlotState.Bot, Difficulty = BotDifficulty.Easy, FactionId = "soviet", ColorIndex = 1, SpawnLocation = 0, Team = PlayerTeam.B },
            new PlayerSlot { State = SlotState.Empty }
        };

        var options = new GameMatchOptions
        {
            Credits = 25000,
            UnitCount = 5,
            Fps = 60,
            Crate = true,
            FastGame = true,
            MultiEngineer = true
        };

        var ini = SpawnIniBuilder.BuildMatchIni(slots, options, map: null, isSinglePlayer: true, randomSeed: 42);

        Assert.AreEqual("spawnmap.ini", ini.GetValue("Settings", "Scenario"));
        Assert.AreEqual("0", ini.GetValue("Settings", "GameSpeed"));
        Assert.AreEqual("25000", ini.GetValue("Settings", "Credits"));
        Assert.AreEqual("5", ini.GetValue("Settings", "UnitCount"));
        Assert.AreEqual("2", ini.GetValue("Settings", "AIPlayers"));
        Assert.AreEqual("PlayerOne", ini.GetValue("Settings", "Name"));
        Assert.AreEqual("6", ini.GetValue("Settings", "Side")); // fue = 6
        Assert.AreEqual("5", ini.GetValue("Settings", "Color"));

        // Bots mapped to Multi2 & Multi3
        Assert.AreEqual("0", ini.GetValue("HouseCountries", "Multi2")); // allied
        Assert.AreEqual("0", ini.GetValue("HouseHandicaps", "Multi2")); // Hard=0
        Assert.AreEqual("1", ini.GetValue("HouseCountries", "Multi3")); // soviet
        Assert.AreEqual("2", ini.GetValue("HouseHandicaps", "Multi3")); // Easy=2

        // Fixed spawns written 0-based; random omitted
        Assert.AreEqual("0", ini.GetValue("SpawnLocations", "Multi1"));
        Assert.AreEqual("2", ini.GetValue("SpawnLocations", "Multi2"));
        Assert.IsFalse(ini.GetSection("SpawnLocations")?.ContainsKey("Multi3") ?? false);

        // Team A bidirectional alliances (indices 0 and 1)
        Assert.AreEqual("1", ini.GetValue("Multi1_Alliances", "HouseAllyOne"));
        Assert.AreEqual("0", ini.GetValue("Multi2_Alliances", "HouseAllyOne"));
        Assert.IsNull(ini.GetSection("Multi3_Alliances"));
    }

    [TestMethod]
    public void SpawnIniBuilder_CampaignAndLoadSave_GenerateExpectedKeys()
    {
        var campIni = SpawnIniBuilder.BuildCampaignIni(CampaignCatalog.MainStory, CampaignDifficulty.Hard, "Hero");
        Assert.AreEqual("CY01M01.MAP", campIni.GetValue("Settings", "Scenario"));
        Assert.AreEqual("Yes", campIni.GetValue("Settings", "IsSinglePlayer"));
        Assert.AreEqual("2", campIni.GetValue("Settings", "Difficulty"));

        var saveIni = SpawnIniBuilder.BuildLoadSaveIni(@"C:\Fake\SAVE001.SAV", "Hero");
        Assert.AreEqual("Yes", saveIni.GetValue("Settings", "LoadSaveGame"));
        Assert.AreEqual("SAVE001.SAV", saveIni.GetValue("Settings", "SaveGameName"));
    }

    [TestMethod]
    public void MapCatalogService_LoadsBundledChineseMaps()
    {
        var defaultMapsDir = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Cylearun.Launcher", "Assets", "DefaultMaps"));
        Assert.IsTrue(Directory.Exists(defaultMapsDir), $"Default maps dir missing: {defaultMapsDir}");

        var service = new MapCatalogService();
        var maps = service.LoadMaps(new[] { defaultMapsDir });
        Assert.IsTrue(maps.Count >= 10, $"Expected >=10 bundled maps, got {maps.Count}");

        var siege = maps.FirstOrDefault(m => m.Id == "围困之都");
        Assert.IsNotNull(siege);
        Assert.IsTrue(siege.SpawnPoints.Count >= 2);
        Assert.IsTrue(File.Exists(siege.CoverImagePath));
    }

    [TestMethod]
    public void YrGameLauncherService_DryRunAndFilePrepWork()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "CylearunTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var svc = new YrGameLauncherService();
            var settings = new LauncherSettings { GameDirectory = tempDir, LaunchMethod = GameLaunchMethod.Auto };
            var ini = SpawnIniBuilder.BuildCampaignIni(CampaignCatalog.ExpansionDlcs[0], CampaignDifficulty.Normal, "Test");

            // Missing executables -> graceful dry-run with full INI preview
            var dry = svc.Launch(ini, settings);
            Assert.IsTrue(dry.IsDryRun);
            Assert.IsFalse(dry.Launched);
            StringAssert.Contains(dry.SpawnIniContent, "ALL01T.MAP");

            // Verify command resolution prefers Syringe when both exist
            File.WriteAllText(Path.Combine(tempDir, "Syringe.exe"), string.Empty);
            File.WriteAllText(Path.Combine(tempDir, "gamemd.exe"), string.Empty);
            var cmd = svc.ResolveLaunchCommand(tempDir, settings);
            Assert.AreEqual(GameLaunchMethod.Syringe, cmd.ResolvedMethod);
            Assert.IsTrue(cmd.ExecutableExists);

            // Non-destructive ra2md.ini update
            YrGameLauncherService.UpdateRa2MdVideoSettings(tempDir, new LauncherSettings
            {
                ScreenWidth = 1920,
                ScreenHeight = 1080,
                Renderer = "CNC-DDraw"
            });
            var ra2md = IniDocument.LoadFile(Path.Combine(tempDir, "ra2md.ini"));
            Assert.AreEqual("1920", ra2md.GetValue("Video", "ScreenWidth"));
            Assert.AreEqual("1080", ra2md.GetValue("Video", "ScreenHeight"));
            Assert.AreEqual("CNC-DDraw", ra2md.GetValue("Options", "Renderer"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
