using System.Diagnostics;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class SkirmishLaunchTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"CY test {Guid.NewGuid():N}");
    private readonly YrGameLauncherService _launcher = new();
    private readonly IniDocument _spawn = IniDocument.Parse("[Settings]\nScenario=spawnmap.ini\nAlliesAllowed=True");
    private LauncherSettings Settings => new() { GameDirectory = _root };
    private string InGame(string name) => Path.Combine(_root, name);
    private const string MapName = "围困之都.map";

    [TestInitialize]
    public void CreateRoot() => Directory.CreateDirectory(_root);

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public void Preview_ShowsCylearunCommandAndSettingsWithoutTouchingAnIncompleteBundle()
    {
        File.WriteAllText(InGame("gamemd.exe"), "stub");
        var result = _launcher.LaunchSkirmish(_spawn, Settings, null, dryRunOnly: true);

        Assert.IsTrue(result.IsDryRun);
        Assert.IsFalse(result.Launched);
        Assert.IsNull(result.Completion);
        Assert.AreEqual(_root, result.Command.WorkingDirectory);
        Assert.AreEqual(InGame("Syringe.exe"), result.Command.ExecutablePath);
        Assert.IsFalse(result.Command.ExecutableExists);
        // Cylearun Client/client.log, 2023-03-21 00:06:28
        Assert.AreEqual("\"gamemd.exe\" -SPAWN -CD -SPEEDCONTROL -LOG -name 命令与征服：红色警戒2虚幻 -icon Resources/Cylearun.ico -LEGALUSE -SPAWN",
            result.Command.Arguments);
        StringAssert.Contains(result.SpawnIniContent, "Scenario=spawnmap.ini");
        CollectionAssert.AreEqual(new[] { InGame("gamemd.exe") }, Directory.GetFiles(_root));
    }

    [TestMethod]
    public void CustomLaunchProtocol_IsOnlyAvailableInDiagnosticsBuilds()
    {
        var settings = Settings;
        settings.LaunchMethod = GameLaunchMethod.Custom;
        settings.CustomExecutable = "Example.exe";
        settings.CustomArguments = "-fixture";
        var command = _launcher.ResolveSkirmishCommand(settings);
#if DEBUG
        Assert.AreEqual(InGame("Example.exe"), command.ExecutablePath);
        Assert.AreEqual("-fixture", command.Arguments);
#else
        Assert.AreEqual(InGame("Syringe.exe"), command.ExecutablePath);
        StringAssert.Contains(command.Arguments, "-SPEEDCONTROL -LOG");
#endif
    }

    private void InstallBundle()
    {
        Directory.CreateDirectory(InGame("Bin"));
        foreach (string name in new[]
                 {
                     "Syringe.exe", "gamemd.exe", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll",
                     "Ladder.dll", "rulescy.ini", "artcy.ini", "ra2.mix", "ra2md.mix", "Bin/CyData100.mix",
                     "BINKW32.dll", "Blowfish.dll", "language.mix", "langmd.mix"
                 })
            File.WriteAllText(InGame(name), "fixture");
        File.WriteAllText(InGame(MapName), "[Map]\r\nSize=0,0,100,100\r\n");
        File.WriteAllText(InGame("version"), "2027 experimental");
    }

    [DataTestMethod]
    [DataRow(MapName)]
    [DataRow("Syringe.exe")]
    [DataRow("gamemd.exe")]
    [DataRow("BINKW32.dll")]
    [DataRow("Blowfish.dll")]
    [DataRow("language.mix")]
    [DataRow("langmd.mix")]
    [DataRow("Ares.dll")]
    [DataRow("Phobos.dll")]
    [DataRow("cncnet5.dll")]
    [DataRow("rename.dll")]
    [DataRow("Ladder.dll")]
    [DataRow("rulescy.ini")]
    [DataRow("artcy.ini")]
    [DataRow("ra2.mix")]
    [DataRow("ra2md.mix")]
    [DataRow("Bin/CyData100.mix")]
    public void MissingSelectedMapOrBundleFile_RejectsLaunchBeforeAnyWrites(string missing)
    {
        InstallBundle();
        File.Delete(InGame(missing));
        foreach (var file in new[] { "spawnmap.ini", "spawn.ini", "RA2CY.ini", "ddraw.ini" })
            File.WriteAllText(InGame(file), "original");

        var error = Assert.ThrowsException<FileNotFoundException>(
            () => _launcher.LaunchSkirmish(_spawn, Settings, InGame(MapName)));

        Assert.IsFalse(error.Message.Contains(_root));
        StringAssert.Contains(error.Message, missing == MapName ? "地图" :
            missing.StartsWith("Bin/") ? "CyData" : missing);
        foreach (var file in new[] { "spawnmap.ini", "spawn.ini", "RA2CY.ini", "ddraw.ini" })
            Assert.AreEqual("original", File.ReadAllText(InGame(file)));
        Assert.IsFalse(File.Exists(InGame("ra2md.ini")));
    }

    // Exercise the process boundary without a game installation. Build once with
    // the test SDK and resolve all dependencies locally, including on offline CI.
    private static readonly string FixtureRoot = Path.Combine(Path.GetTempPath(), $"CY fixture {Guid.NewGuid():N}");
    private static readonly Lazy<string> FixtureOutput = new(BuildTestProcess);

    private static string BuildTestProcess()
    {
        Directory.CreateDirectory(FixtureRoot);
        File.WriteAllText(Path.Combine(FixtureRoot, "Syringe.csproj"), @"
<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net6.0</TargetFramework>
    <LangVersion>10.0</LangVersion>
    <RestoreSources>$(MSBuildProjectDirectory)</RestoreSources>
  </PropertyGroup>
</Project>");
        File.WriteAllText(Path.Combine(FixtureRoot, "fixture.cs"), @"
using System.IO;
class Fixture {
    static void Main() {
        File.WriteAllText(""handoff.txt"", File.ReadAllText(""spawn.ini""));
        if (File.Exists(""early-exit"")) System.Environment.Exit(unchecked((int)0xc0000409));
        foreach (string file in Directory.GetFiles(""."", ""*.next"", SearchOption.AllDirectories))
            File.AppendAllText(Path.ChangeExtension(file, null), File.ReadAllText(file));
    }
}");
        using var build = Process.Start(new ProcessStartInfo("dotnet", "build --nologo -o output")
        {
            WorkingDirectory = FixtureRoot, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        })!;
        string output = build.StandardOutput.ReadToEnd();
        build.WaitForExit();
        Assert.AreEqual(0, build.ExitCode, output);
        return Path.Combine(FixtureRoot, "output");
    }

    [ClassCleanup]
    public static void CleanupFixture()
    {
        if (Directory.Exists(FixtureRoot)) Directory.Delete(FixtureRoot, recursive: true);
    }

    private void InstallTestProcess()
    {
        InstallBundle();
        Directory.CreateDirectory(InGame("debug"));
        foreach (string file in Directory.GetFiles(FixtureOutput.Value))
        {
            string name = Path.GetFileName(file);
            File.Copy(file, InGame(name == "Syringe" ? "Syringe.exe" : name), overwrite: true);
        }
    }

    [TestMethod]
    public async Task UnknownVersion_LaunchesInGameDirectoryWithFreshSpawnFiles_WithoutAssumingSuccess()
    {
        InstallTestProcess();
        File.WriteAllText(InGame("spawnmap.ini"), "old map");
        var result = _launcher.LaunchSkirmish(_spawn, Settings, InGame(MapName));
        Assert.IsTrue(result.Launched);
        Assert.IsNotNull(result.ProcessId);
        Assert.IsNotNull(result.Completion);
        Assert.AreEqual(SkirmishOutcome.Unknown, await result.Completion);
        StringAssert.Contains(File.ReadAllText(InGame("handoff.txt")), "Scenario=spawnmap.ini");
        Assert.AreEqual("[MultiplayerDialogSettings]\r\nAllyChangeAllowed=yes\r\nAlliesAllowed=yes\r\n\r\n" +
                        "[Map]\r\nSize=0,0,100,100\r\n", File.ReadAllText(InGame("spawnmap.ini")));
    }

    [TestMethod]
    public async Task CncDdrawOwnsWindowedModeWithoutEnablingTheEnginesLegacyWindow()
    {
        InstallTestProcess();
        File.WriteAllText(InGame("ddraw.dll"), "fixture");
        File.WriteAllText(InGame("ddraw.ini"), "[ddraw]\nwindowed=false\nrenderer=gdi");
        var settings = Settings;
        settings.WindowedMode = true;
        var result = _launcher.LaunchSkirmish(_spawn, settings, InGame(MapName));
        await result.Completion!;
        Assert.AreEqual("no", IniDocument.LoadFile(InGame("RA2CY.ini")).GetValue("Video", "Video.Windowed"));
        var wrapper = IniDocument.LoadFile(InGame("ddraw.ini"));
        Assert.AreEqual("true", wrapper.GetValue("ddraw", "windowed"));
        Assert.AreEqual("gdi", wrapper.GetValue("ddraw", "renderer"));
    }

    [TestMethod]
    public async Task Skirmish_AppliesPlayerPreferencesToCYAndExistingWrapper_PreservingOtherSettings()
    {
        InstallTestProcess();
        File.WriteAllText(InGame("RA2CY.ini"), "[Video]\nClientResolutionX=1680\n[Audio]\nIsScoreShuffle=no\n[Options]\nDetailLevel=1");
        File.WriteAllText(InGame("ddraw.ini"), "[ddraw]\nrenderer=auto\n[other]\nwindowed=false");
        File.WriteAllText(InGame("ra2md.ini"), "vanilla");
        var settings = Settings;
        settings.ScreenWidth = 1280;
        settings.ScreenHeight = 720;
        settings.WindowedMode = true;
        settings.MusicVolumePercent = 30;
        _spawn.SetValue("Settings", "AlliesAllowed", "False");
        var result = _launcher.LaunchSkirmish(_spawn, settings, InGame(MapName));
        await result.Completion!;

        var cy = IniDocument.LoadFile(InGame("RA2CY.ini"));
        Assert.AreEqual("1280", cy.GetValue("Video", "ScreenWidth"));
        Assert.AreEqual("720", cy.GetValue("Video", "ScreenHeight"));
        Assert.AreEqual("yes", cy.GetValue("Video", "Video.Windowed"));
        Assert.AreEqual("1680", cy.GetValue("Video", "ClientResolutionX"));
        Assert.AreEqual("0.30", cy.GetValue("Audio", "ScoreVolume"));
        Assert.AreEqual("no", cy.GetValue("Audio", "IsScoreShuffle"));
        Assert.AreEqual("1", cy.GetValue("Options", "DetailLevel"));
        var wrapper = IniDocument.LoadFile(InGame("ddraw.ini"));
        Assert.AreEqual("true", wrapper.GetValue("ddraw", "windowed"));
        Assert.AreEqual("false", wrapper.GetValue("ddraw", "border"));
        Assert.AreEqual("auto", wrapper.GetValue("ddraw", "renderer"));
        Assert.AreEqual("false", wrapper.GetValue("other", "windowed"));
        Assert.AreEqual("vanilla", File.ReadAllText(InGame("ra2md.ini")));
        Assert.AreEqual("[Map]\r\nSize=0,0,100,100\r\n", File.ReadAllText(InGame("spawnmap.ini")));
    }

    [TestMethod]
    public async Task AllianceOverlay_PreservesLegacyMapBytesAndRepeatedKeys()
    {
        InstallTestProcess();
        byte[] map = System.Text.Encoding.Latin1.GetBytes("[Basic]\r\nName=\xD6\xD0\xB9\xFA\r\n[Triggers]\r\n+=a\r\n+=b\r\n");
        File.WriteAllBytes(InGame(MapName), map);
        var result = _launcher.LaunchSkirmish(_spawn, Settings, InGame(MapName));
        await result.Completion!;

        byte[] output = File.ReadAllBytes(InGame("spawnmap.ini"));
        CollectionAssert.AreEqual(map, output[^map.Length..]);
    }

    [DataTestMethod]
    [DataRow("Processing EXIT event on frame 5502\r\nGame loop finished. Average FPS = 59\r\n", SkirmishOutcome.Exited)]
    [DataRow("Reading scenario: spawnmap.ini\r\nEntering Create_Connections\r\n", SkirmishOutcome.Unknown)]
    public async Task Completion_OnlyUsesThisRunEvenWhenLogsAreAppended(string newLog, SkirmishOutcome expected)
    {
        InstallTestProcess();
        File.WriteAllText(InGame("syringe.log"), "SyringeDebugger::Run: Done with exit code C0000005 (3221225477).");
        File.WriteAllText(InGame("debug/debug.log"), "Game loop finished. Average FPS = 53\r\nException handler fired!\r\n");
        File.WriteAllText(InGame("debug/debug.log.next"), newLog);
        var result = _launcher.LaunchSkirmish(_spawn, Settings, InGame(MapName));

        Assert.AreEqual(expected, await result.Completion!);
    }

    [DataTestMethod]
    [DataRow("debug/debug.log", "Exception handler fired!\r\nException C0000005 at 004F671D")]
    [DataRow("syringe.log", "[00:06:44] SyringeDebugger::Run: Done with exit code C0000005 (3221225477).\r\n" +
                            "[00:06:44] WinMain: Exiting on success.")]
    [DataRow("debug/snapshot-20230321-000642/except.txt", "Internal Error encountered!")]
    public async Task Completion_CrashEvidenceOverridesGameLoopEndAndWrapperSuccess(string log, string text)
    {
        InstallTestProcess();
        Directory.CreateDirectory(InGame("debug/snapshot-20230321-000642"));
        File.WriteAllText(InGame("debug/debug.log.next"), "Game loop finished. Average FPS = 53\r\n");
        File.AppendAllText(InGame(log + ".next"), text);
        var result = _launcher.LaunchSkirmish(_spawn, Settings, InGame(MapName));

        Assert.AreEqual(SkirmishOutcome.Crashed, await result.Completion!);
    }

    private const string ClosedEngineLog =
        "Game loop finished. Average FPS = 59\r\nClosing log file on request 111\r\n";
    private const string ChildAccessViolation =
        "SyringeDebugger::Run: Done with exit code C0000005 (3221225477).\r\n" +
        "WinMain: Exiting on success.\r\n";

    [DataTestMethod]
    [DataRow(ClosedEngineLog, ChildAccessViolation, SkirmishOutcome.CrashedDuringShutdown)]
    [DataRow(ClosedEngineLog + "Exception handler fired!\r\n", ChildAccessViolation, SkirmishOutcome.Crashed)]
    [DataRow("Closing log file on request 111\r\nGame loop finished.\r\n", ChildAccessViolation, SkirmishOutcome.Crashed)]
    [DataRow(ClosedEngineLog, "SyringeDebugger::Run: Done with exit code C0000005 (3221225477).", SkirmishOutcome.Crashed)]
    [DataRow("", ChildAccessViolation, SkirmishOutcome.Crashed)]
    [DataRow(ClosedEngineLog, "", SkirmishOutcome.Exited)]
    public async Task Completion_RequiresFreshOrderedEvidenceFromBothLogsForShutdownCrash(
        string engineLog, string syringeLog, SkirmishOutcome expected)
    {
        InstallTestProcess();
        File.WriteAllText(InGame("debug/debug.log"), ClosedEngineLog);
        File.WriteAllText(InGame("syringe.log"), ChildAccessViolation);
        File.WriteAllText(InGame("debug/debug.log.next"), engineLog);
        File.WriteAllText(InGame("syringe.log.next"), syringeLog);

        var result = _launcher.LaunchSkirmish(_spawn, Settings, InGame(MapName));

        Assert.AreEqual(expected, await result.Completion!);
    }

    [TestMethod]
    public async Task Completion_NewEngineCrashReportTakesPriorityOverShutdownEvidence()
    {
        InstallTestProcess();
        Directory.CreateDirectory(InGame("debug/snapshot-20230321-000642"));
        File.WriteAllText(InGame("debug/snapshot-20230321-000642/except.txt.next"), "Internal Error encountered!");
        File.WriteAllText(InGame("debug/debug.log.next"), ClosedEngineLog);
        File.WriteAllText(InGame("syringe.log.next"), ChildAccessViolation);

        var result = _launcher.LaunchSkirmish(_spawn, Settings, InGame(MapName));

        Assert.AreEqual(SkirmishOutcome.Crashed, await result.Completion!);
    }

    [TestMethod]
    public async Task Completion_ReportsEarlySyringeCrashEvenBeforeEngineLogExists()
    {
        InstallTestProcess();
        File.WriteAllText(InGame("early-exit"), "");
        var result = _launcher.LaunchSkirmish(_spawn, Settings, InGame(MapName));

        Assert.AreEqual(SkirmishOutcome.Crashed, await result.Completion!);
    }
}
