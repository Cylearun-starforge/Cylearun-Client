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
    private GameMapInfo? ReadMap() => new MapCatalogService().TryParseMapFile(InGame(MapName));

    [TestInitialize]
    public void CreateRoot() => Directory.CreateDirectory(_root);

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public void DetectsLightConeInstalledBesideTheClient()
    {
        File.WriteAllText(InGame("ruleslc.ini"), "[#include]");
        Assert.AreEqual(_root, SettingsService.AutoDetectGameDirectory(_root));
    }

    [TestMethod]
    public void LightConeUsesTestedWindowOnFirstLaunchAndKeepsExplicitSettings()
    {
        File.WriteAllText(InGame("ruleslc.ini"), "[#include]");
        var service = new SettingsService(InGame("test.toml"), _root);
        var first = service.Load();
        Assert.IsTrue(first.WindowedMode);
        Assert.IsFalse(first.BorderlessWindowed);
        Assert.AreEqual(1280, first.ScreenWidth);
        Assert.AreEqual(720, first.ScreenHeight);
        first.WindowedMode = false;
        first.ScreenWidth = 1600;
        service.Save(first);
        Assert.IsFalse(service.Load().WindowedMode);
        Assert.AreEqual(1600, service.Load().ScreenWidth);
    }

    [TestMethod]
    public void LightConePreviewUsesTheDevelopSpawnerArguments()
    {
        File.WriteAllText(InGame("ruleslc.ini"), "[#include]");
        var preview = _launcher.LaunchSkirmish(_spawn, Settings, null, dryRunOnly: true);

        // LightCone v0.9.01.06.Develop Resources/ClientDefinitions.ini
        Assert.AreEqual(InGame("Syringe.exe"), preview.Command.ExecutablePath);
        Assert.AreEqual("\"gamemd.exe\" -SPAWN -LOG -CD -icon Resources/clienticon.ico -b=48 -Speedcontrol",
            preview.Command.Arguments);
    }

    [TestMethod]
    public void LightConeLoadSaveDoesNotInheritRdLaunchOverridesOutsideDebug()
    {
        InstallBundle(lightCone: true);
        var settings = Settings;
        settings.LaunchMethod = GameLaunchMethod.DirectGamemd;
        var preview = _launcher.Launch(SpawnIniBuilder.BuildLoadSaveIni("BATTLE.SAV", "Commander"), settings, dryRunOnly: true);
#if DEBUG || DEVELOPER
        Assert.AreEqual(InGame("gamemd.exe"), preview.Command.ExecutablePath);
#else
        Assert.AreEqual(InGame("Syringe.exe"), preview.Command.ExecutablePath);
        StringAssert.Contains(preview.Command.Arguments, "-icon Resources/clienticon.ico -b=48 -Speedcontrol");
#endif
    }

    [TestMethod]
    public void LoadingALightConeSaveRequiresTheDevelopSpawnerEvenIfGamemdExists()
    {
        InstallBundle(lightCone: true);
        var spawn = SpawnIniBuilder.BuildLoadSaveIni("BATTLE.SAV", "Commander");
        var preview = _launcher.Launch(spawn, Settings, dryRunOnly: true);
        StringAssert.Contains(preview.Command.Arguments, "-icon Resources/clienticon.ico -b=48 -Speedcontrol");
        File.Delete(InGame("Syringe.exe"));
        var error = Assert.ThrowsException<FileNotFoundException>(() => _launcher.Launch(spawn, Settings));
        StringAssert.Contains(error.Message, "Syringe.exe");
        Assert.IsFalse(File.Exists(InGame("spawn.ini")));
    }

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
        var direct = _launcher.ResolveLaunchCommand(_root, settings);
        var calledMethods = ReadCalledMethodNames(typeof(YrGameLauncherService)
            .GetMethod(nameof(YrGameLauncherService.ResolveLaunchCommand))!);
#if DEBUG || DEVELOPER
        Assert.AreEqual(InGame("Example.exe"), command.ExecutablePath);
        Assert.AreEqual("-fixture", command.Arguments);
        Assert.AreEqual(GameLaunchMethod.Custom, direct.ResolvedMethod);
        CollectionAssert.Contains(calledMethods, "get_CustomExecutable");
        CollectionAssert.Contains(calledMethods, "get_CustomArguments");
#else
        Assert.AreEqual(InGame("Syringe.exe"), command.ExecutablePath);
        StringAssert.Contains(command.Arguments, "-SPEEDCONTROL -LOG");
        Assert.AreNotEqual(GameLaunchMethod.Custom, direct.ResolvedMethod);
        CollectionAssert.DoesNotContain(calledMethods, "get_CustomExecutable");
        CollectionAssert.DoesNotContain(calledMethods, "get_CustomArguments");
#endif
    }

    private static List<string> ReadCalledMethodNames(System.Reflection.MethodInfo method)
    {
        var oneByte = new System.Reflection.Emit.OpCode[256];
        var twoByte = new System.Reflection.Emit.OpCode[256];
        foreach (var field in typeof(System.Reflection.Emit.OpCodes).GetFields(
                     System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
        {
            if (field.GetValue(null) is not System.Reflection.Emit.OpCode op) continue;
            ushort v = unchecked((ushort)op.Value);
            if (v < 0x100) oneByte[v] = op;
            else if ((v & 0xFF00) == 0xFE00) twoByte[v & 0xFF] = op;
        }

        byte[] il = method.GetMethodBody()!.GetILAsByteArray()!;
        var module = method.Module;
        var names = new List<string>();
        int pos = 0;
        while (pos < il.Length)
        {
            var op = il[pos] == 0xFE ? twoByte[il[++pos]] : oneByte[il[pos]];
            pos++;
            switch (op.OperandType)
            {
                case System.Reflection.Emit.OperandType.InlineNone:
                    break;
                case System.Reflection.Emit.OperandType.ShortInlineBrTarget:
                case System.Reflection.Emit.OperandType.ShortInlineI:
                case System.Reflection.Emit.OperandType.ShortInlineVar:
                    pos += 1;
                    break;
                case System.Reflection.Emit.OperandType.InlineVar:
                    pos += 2;
                    break;
                case System.Reflection.Emit.OperandType.InlineI8:
                case System.Reflection.Emit.OperandType.InlineR:
                    pos += 8;
                    break;
                case System.Reflection.Emit.OperandType.InlineSwitch:
                    int count = BitConverter.ToInt32(il, pos);
                    pos += 4 + 4 * count;
                    break;
                case System.Reflection.Emit.OperandType.InlineMethod:
                    int token = BitConverter.ToInt32(il, pos);
                    pos += 4;
                    if (module.ResolveMethod(token) is { } target)
                        names.Add(target.Name);
                    break;
                default:
                    pos += 4;
                    break;
            }
        }
        return names;
    }

    private void InstallBundle(bool lightCone = false)
    {
        Directory.CreateDirectory(InGame("Bin"));
        var shared = new[]
        {
            "Syringe.exe", "gamemd.exe", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll",
            "ra2.mix", "ra2md.mix", "BINKW32.dll", "Blowfish.dll", "language.mix", "langmd.mix"
        };
        var mod = lightCone
            ? new[]
            {
                "ruleslc.ini", "artlc.ini", "ailc.ini", "Bin/LcData01.mix", "PatcherLoader.dll", "DynamicPatcher.dll",
                "DynamicPatcher/Projects/Projects.sln", "DynamicPatcher/compiler.config.json", "Resources/clienticon.ico"
            }
            : new[] { "Ladder.dll", "rulescy.ini", "artcy.ini", "Bin/CyData100.mix" };
        foreach (string name in shared.Concat(mod))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(InGame(name))!);
            File.WriteAllText(InGame(name), "fixture");
        }
        File.WriteAllText(InGame(MapName), "[Map]\r\nSize=0,0,100,100\r\n");
        File.WriteAllText(InGame("version"), "2027 experimental");
    }

    [TestMethod]
    public void LightConePreflightAcceptsDevelopFilesWithoutTheLegacyLadder()
    {
        InstallBundle(lightCone: true);
        _launcher.ValidateMatch(Settings, ReadMap()!);
    }

    [TestMethod]
    public void RejectsAStaleBattleMapAfterReplacingCyWithLightCone()
    {
        InstallBundle(lightCone: false);
        Directory.CreateDirectory(InGame("Maps/Battle"));
        Directory.CreateDirectory(InGame("INI"));
        File.WriteAllText(InGame("Maps/Battle/世仇.map"),
            "[Header]\nNumberStartingPoints=2\nWaypoint1=12,40\nWaypoint2=36,28\n[Map]\nSize=0,0,100,100\n");
        File.WriteAllText(InGame("INI/CylearunMaps.ini"),
            "[MultiMaps]\n1=Maps\\Battle\\世仇\n[Maps\\Battle\\世仇]\nGameModes=标准对决-传统\nMaxPlayers=2\n");
        var map = new MapCatalogService().LoadSkirmishMaps(_root).Single();
        InstallBundle(lightCone: true);
        var error = Assert.ThrowsException<InvalidOperationException>(() => _launcher.ValidateMatch(Settings, map));
        StringAssert.Contains(error.Message, "刷新地图");
        Assert.IsFalse(File.Exists(InGame("spawn.ini")));
    }

    [TestMethod]
    public void LightConeDoesNotTreatOtherArchivesAsTheBaseDataFile()
    {
        InstallBundle(lightCone: true);
        File.Move(InGame("Bin/LcData01.mix"), InGame("Bin/LcData03.mix"));
        var error = Assert.ThrowsException<FileNotFoundException>(() =>
            _launcher.ValidateMatch(Settings, ReadMap()!));
        StringAssert.Contains(error.Message, "LcData01.mix");
    }

    [DataTestMethod]
    [DataRow("ruleslc.ini")]
    [DataRow("artlc.ini")]
    [DataRow("ailc.ini")]
    [DataRow("Bin/LcData01.mix")]
    [DataRow("PatcherLoader.dll")]
    [DataRow("DynamicPatcher.dll")]
    [DataRow("DynamicPatcher/Projects/Projects.sln")]
    [DataRow("DynamicPatcher/compiler.config.json")]
    public void LightConeRejectsAnIncompleteDevelopBundleBeforeWriting(string missing)
    {
        InstallBundle(lightCone: true);
        File.Delete(InGame(missing));
        File.WriteAllText(InGame("spawn.ini"), "original");
        var error = Assert.ThrowsException<FileNotFoundException>(() =>
            _launcher.LaunchSkirmish(_spawn, Settings, ReadMap()));

        StringAssert.Contains(error.Message, missing.StartsWith("Bin/") ? "LcData" : Path.GetFileName(missing));
        Assert.AreEqual("original", File.ReadAllText(InGame("spawn.ini")));
        Assert.IsFalse(File.Exists(InGame("spawnmap.ini")));
        Assert.IsFalse(File.Exists(InGame("RA2LC.ini")));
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
        var selected = ReadMap();
        File.Delete(InGame(missing));
        foreach (var file in new[] { "spawnmap.ini", "spawn.ini", "RA2CY.ini", "ddraw.ini" })
            File.WriteAllText(InGame(file), "original");

        var error = Assert.ThrowsException<FileNotFoundException>(
            () => _launcher.LaunchSkirmish(_spawn, Settings, selected));

        Assert.IsFalse(error.Message.Contains(_root));
        StringAssert.Contains(error.Message, missing == MapName ? "地图" :
            missing.StartsWith("Bin/") ? "CyData" : missing);
        foreach (var file in new[] { "spawnmap.ini", "spawn.ini", "RA2CY.ini", "ddraw.ini" })
            Assert.AreEqual("original", File.ReadAllText(InGame(file)));
        Assert.IsFalse(File.Exists(InGame("ra2md.ini")));
    }

    [TestMethod]
    public void BeforeSignallingReadyCheckTheBundleAndCatalogWithoutWritingAnyFiles()
    {
        InstallBundle();
        var selected = ReadMap()!;
        _launcher.ValidateMatch(Settings, selected);
        File.Delete(InGame("Ares.dll"));
        Assert.ThrowsException<FileNotFoundException>(() => _launcher.ValidateMatch(Settings, selected));
        File.WriteAllText(InGame("Ares.dll"), "fixture");
        File.WriteAllText(InGame(MapName), "[Map]\r\nSize=0,0,105,100\r\n");
        Assert.ThrowsException<InvalidOperationException>(() => _launcher.ValidateMatch(Settings, selected));
        foreach (var name in new[] { "spawn.ini", "spawnmap.ini", "RA2CY.ini" })
            Assert.IsFalse(File.Exists(InGame(name)));
    }

    [TestMethod]
    public void ReplacingTheSelectedCustomMapBeforeLaunchLeavesAllGameFilesAlone()
    {
        InstallBundle();
        Directory.CreateDirectory(InGame("Maps/Custom"));
        string path = InGame("Maps/Custom/港口.map");
        const string map = "[Basic]\nMultiplayerOnly=1\n[Header]\nWaypoint1=15,25\nWaypoint2=35,45\n";
        File.WriteAllText(path, map + "[Triggers]\n1=A");
        var selected = new MapCatalogService().LoadCustomMaps(_root).Single();
        var timestamp = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, map + "[Triggers]\n1=B");
        File.SetLastWriteTimeUtc(path, timestamp);
        string[] files = { "spawnmap.ini", "spawn.ini", "RA2CY.ini", "ddraw.ini" };
        foreach (string file in files) File.WriteAllText(InGame(file), "original");

        var error = Assert.ThrowsException<InvalidOperationException>(
            () => _launcher.LaunchSkirmish(_spawn, Settings, selected));

        foreach (string file in files) Assert.AreEqual("original", File.ReadAllText(InGame(file)), file);
        StringAssert.Contains(error.Message, "地图");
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
            if (Path.GetFileName(file) == ""stats.dmp.next"")
                File.Copy(file, ""stats.dmp"", overwrite: true);
            else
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

    private void InstallTestProcess(bool lightCone = false)
    {
        InstallBundle(lightCone);
        Directory.CreateDirectory(InGame("debug"));
        foreach (string file in Directory.GetFiles(FixtureOutput.Value))
        {
            string name = Path.GetFileName(file);
            File.Copy(file, InGame(name == "Syringe" ? "Syringe.exe" : name), overwrite: true);
        }
    }

    [TestMethod]
    public async Task LightConeWritesPlayerSettingsOnlyToItsOwnProfile()
    {
        InstallTestProcess(lightCone: true);
        File.WriteAllText(InGame("RA2LC.ini"), "[Channels]\nLC=True\n[Video]\nScreenWidth=1920");
        File.WriteAllText(InGame("RA2CY.ini"), "old client");
        File.WriteAllText(InGame("RA2MD.ini"), "vanilla");
        var settings = Settings;
        settings.ScreenWidth = 1280;
        var launch = _launcher.LaunchSkirmish(_spawn, settings, ReadMap());
        await launch.Completion!;

        var profile = IniDocument.LoadFile(InGame("RA2LC.ini"));
        Assert.AreEqual("1280", profile.GetValue("Video", "ScreenWidth"));
        Assert.AreEqual("True", profile.GetValue("Channels", "LC"));
        Assert.AreEqual("old client", File.ReadAllText(InGame("RA2CY.ini")));
        Assert.AreEqual("vanilla", File.ReadAllText(InGame("RA2MD.ini")));
    }

    [TestMethod]
    public void CyLoadSaveWritesPlayerSettingsAndModRendererToRa2CyIniLeavingVanillaRa2MdUntouched()
    {
        InstallTestProcess(lightCone: false);
        File.WriteAllText(InGame("RA2CY.ini"), "[Video]\nClientResolutionX=1680\n[Video]\nScreenWidth=1920\n");
        File.WriteAllText(InGame("ra2md.ini"), "VANILLA-SENTINEL");
        File.WriteAllText(InGame("ddraw.dll"), "fixture");
        File.WriteAllText(InGame("ddraw.ini"), "[ddraw]\nwindowed=false\nborder=true\nrenderer=opengl\n");

        var settings = Settings;
        settings.ScreenWidth = 1280;
        settings.ScreenHeight = 720;
        settings.WindowedMode = true;
        settings.BorderlessWindowed = true;
        settings.VoiceVolumePercent = 65;
        settings.IsScoreShuffle = false;
        settings.DetailLevel = 1;
        settings.ShowDesignatorRange = false;

        var saveIni = SpawnIniBuilder.BuildLoadSaveIni("CY001.SAV", "Commander");
        var result = _launcher.Launch(saveIni, settings);
        Assert.IsTrue(result.Launched);
        if (result.ProcessId is int pid)
        {
            try { Process.GetProcessById(pid).WaitForExit(5000); }
            catch (ArgumentException) { }
        }

        Assert.AreEqual("VANILLA-SENTINEL", File.ReadAllText(InGame("ra2md.ini")));
        var cy = IniDocument.LoadFile(InGame("RA2CY.ini"));
        Assert.AreEqual("1280", cy.GetValue("Video", "ScreenWidth"));
        Assert.AreEqual("720", cy.GetValue("Video", "ScreenHeight"));
        Assert.AreEqual("1680", cy.GetValue("Video", "ClientResolutionX"));
        // CY cnc-ddraw wrapper owns windowed mode, so engine Video.Windowed stays "no".
        Assert.AreEqual("no", cy.GetValue("Video", "Video.Windowed"));
        Assert.AreEqual("0.65", cy.GetValue("Audio", "VoiceVolume"));
        Assert.AreEqual("False", cy.GetValue("Audio", "IsScoreShuffle"));
        Assert.AreEqual("1", cy.GetValue("Options", "DetailLevel"));
        Assert.AreEqual("False", cy.GetValue("Phobos", "ShowDesignatorRange"));

        var wrapper = IniDocument.LoadFile(InGame("ddraw.ini"));
        Assert.AreEqual("true", wrapper.GetValue("ddraw", "windowed"));
        Assert.AreEqual("false", wrapper.GetValue("ddraw", "border"));
        Assert.AreEqual("opengl", wrapper.GetValue("ddraw", "renderer"));
    }

    [TestMethod]
    public async Task UnknownVersion_LaunchesInGameDirectoryWithFreshSpawnFiles_WithoutAssumingSuccess()
    {
        InstallTestProcess();
        File.WriteAllText(InGame("spawnmap.ini"), "old map");
        var result = _launcher.LaunchSkirmish(_spawn, Settings, ReadMap());
        Assert.IsTrue(result.Launched);
        Assert.IsNotNull(result.ProcessId);
        Assert.IsNotNull(result.Completion);
        Assert.AreEqual(SkirmishOutcome.Unknown, (await result.Completion).Outcome);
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
        var result = _launcher.LaunchSkirmish(_spawn, settings, ReadMap());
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
        var result = _launcher.LaunchSkirmish(_spawn, settings, ReadMap());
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
    public async Task RuleEditsAreConfinedToTheLaunchCopyAndCheckedBeforeWriting()
    {
        InstallTestProcess();
        var folder = Directory.CreateDirectory(InGame("INI/Game Options")).FullName;
        File.WriteAllText(Path.Combine(folder, "Free Radar.ini"), "[Basic]\nFreeRadar=yes");
        var preview = Path.Combine(folder, "NoSpawnPreview.ini");
        File.WriteAllText(preview, "[Header]\nSize=0,0,0,0\n[Preview]\nSize=0,0,0,0");
        var original = "[Header]\r\nSize=0,0,42,42\r\n[Basic]\r\nName=Roads\r\n[PreviewPack]\r\n1=xYz";
        File.WriteAllText(InGame(MapName), original);
        var map = ReadMap()!;
        var options = new GameMatchOptions { FreeRadar = true, HideLocation = true };
        options.RuleHash = MatchRuleFiles.Load(_root, map, options, network: true).Hash;
        var slots = new[] { new PlayerSlot { Username = "Host", State = SlotState.Human, IsLocalPlayer = true },
            new PlayerSlot { State = SlotState.Human, Username = "Guest", ColorIndex = 2 } };
        var ini = SpawnIniBuilder.BuildMatchIni(slots, options, map, networkSession: new() { LocalPlayerName = "Host" });
        var launched = _launcher.LaunchSkirmish(ini, Settings, map);
        await launched.Completion!;
        // Independent hashes of the unmodified Roads bytes and the CRLF dialog/header/preview/radar overlay.
        Assert.AreEqual("adfcfd70d82e9c3b3df911cb9fa87fb20ecc1708", launched.MapSha1);
        Assert.AreEqual("9ed3e27772c59bfecd09987e3c4a240f1021cd995d05c24a0801dbc87fb5c96f", launched.RuleHash);
        var file = IniDocument.LoadFile(InGame("spawnmap.ini"));
        Assert.AreEqual("0,0,0,0", file.GetValue("Preview", "Size"));
        Assert.AreEqual("yes", file.GetValue("Basic", "FreeRadar"));
        Assert.AreEqual("xYz", file.GetValue("PreviewPack", "1"));
        Assert.AreEqual(original, File.ReadAllText(InGame(MapName)));
        File.WriteAllText(preview, "[Preview]\nSize=0,0,30,30");
        File.WriteAllText(InGame("spawn.ini"), "keep");
        Assert.ThrowsException<InvalidOperationException>(() => _launcher.LaunchSkirmish(ini, Settings, map));
        Assert.AreEqual("keep", File.ReadAllText(InGame("spawn.ini")));
    }

    [TestMethod]
    public async Task AllianceOverlay_PreservesLegacyMapBytesAndRepeatedKeys()
    {
        InstallTestProcess();
        byte[] map = System.Text.Encoding.Latin1.GetBytes("[Basic]\r\nName=\xD6\xD0\xB9\xFA\r\n[Triggers]\r\n+=a\r\n+=b\r\n");
        File.WriteAllBytes(InGame(MapName), map);
        var result = _launcher.LaunchSkirmish(_spawn, Settings, ReadMap());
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
        var result = _launcher.LaunchSkirmish(_spawn, Settings, ReadMap());

        Assert.AreEqual(expected, (await result.Completion!).Outcome);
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
        var result = _launcher.LaunchSkirmish(_spawn, Settings, ReadMap());

        Assert.AreEqual(SkirmishOutcome.Crashed, (await result.Completion!).Outcome);
    }

    [DataTestMethod]
    [DataRow(0, "主动退出")]
    [DataRow(1, "完赛")]
    public async Task Completion_AccessViolationAfterDisconnectStillPersistsMatch(int saw, string expected)
    {
        InstallTestProcess(lightCone: true);
        File.WriteAllText(InGame("debug/debug.log.next"), $"Sending game results.  SawCompletion={saw}\r\n" +
            "Processing EXIT event on frame 336\r\nDisconnect_Gracefully\r\nGame loop finished.\r\n");
        File.WriteAllText(InGame("syringe.log.next"), ChildAccessViolation);

        var launch = _launcher.LaunchSkirmish(_spawn, Settings, ReadMap());
        var conclusion = await launch.Completion!;
        Assert.IsTrue(conclusion.SilentShutdownFault);
        Assert.AreEqual(saw, conclusion.SawCompletion);
        Assert.AreEqual(336, conclusion.ExitFrame);
        Assert.IsTrue(conclusion.Duration > TimeSpan.Zero);
        Assert.AreEqual(expected, conclusion.MatchResult);

        var history = new MatchHistoryService(InGame("records.toml"));
        history.Add(conclusion.ToRecord("围困之都", "传统", "地联", DateTimeOffset.Now)!);
        var saved = history.Load().Single();
        Assert.AreEqual(expected, saved.Result);
        Assert.AreEqual("围困之都", saved.MapName);
        StringAssert.Matches(saved.Duration, new(@"^\d\d:[0-5]\d$"));
    }

    // Captured LC ffa/syringe.log. Earlier first-chance exceptions may be handled.
    private const string LcAccessViolation =
        "[22:10:00] SyringeDebugger::HandleException: Exception (Code: 0xC0000005 at 0x76FF430D)!\r\n";
    private const string ChildExitOne = "[22:10:00] SyringeDebugger::Run: Done with exit code 1 (1).\r\n" +
        "[22:10:00] WinMain: SyringeDebugger::Run finished.\r\n[22:10:00] WinMain: Exiting on success.\r\n";

    [DataTestMethod]
    [DataRow("", LcAccessViolation + ChildExitOne, SkirmishOutcome.Crashed, false)]
    [DataRow(ClosedEngineLog, LcAccessViolation + ChildExitOne, SkirmishOutcome.Exited, true)]
    [DataRow(ClosedEngineLog, LcAccessViolation + "Continuing\r\n" + ChildExitOne, SkirmishOutcome.Crashed, false)]
    [DataRow(ClosedEngineLog, ChildExitOne, SkirmishOutcome.Crashed, false)]
    [DataRow(ClosedEngineLog, LcAccessViolation + "SyringeDebugger::Run: Done with exit code 0 (0).", SkirmishOutcome.Exited, false)]
    public async Task Completion_OnlyTerminalAccessViolationAfterLoopIsSilent(
        string engine, string syringe, SkirmishOutcome outcome, bool silent)
    {
        InstallTestProcess();
        File.WriteAllText(InGame("debug/debug.log.next"), engine);
        File.WriteAllText(InGame("syringe.log.next"), syringe);
        var conclusion = await _launcher.LaunchSkirmish(_spawn, Settings, ReadMap()).Completion!;
        Assert.AreEqual(outcome, conclusion.Outcome);
        Assert.AreEqual(silent, conclusion.SilentShutdownFault);
        if (outcome == SkirmishOutcome.Crashed)
            Assert.IsNull(conclusion.ToRecord("围困之都", "传统", "地联", DateTimeOffset.Now));
    }

    [DataTestMethod]
    [DataRow("debug/debug.log", "Exception handler fired!\r\nException C0000005 at 004F671D", "0x004F671D")]
    [DataRow("syringe.log", LcAccessViolation + ChildExitOne, "0x76FF430D")]
    [DataRow("debug/snapshot-20230321-000642/except.txt",
        "Internal Error encountered!\r\nEIP: 0x006847A2\r\nC:\\Games\\gamemd.exe+0x2847A2\r\n", "0x006847A2 gamemd.exe+0x2847A2")]
    [DataRow("debug/debug.log", "Exception handler fired!\nEIP: 0x006847A2\ngamemd.exe+0x2847A2\nCall stack\nKERNEL32.DLL+0x1234", "0x006847A2 gamemd.exe+0x2847A2")]
    [DataRow("debug/debug.log", "Exception handler fired!\nEIP: 0x006847A2\nCall stack\nKERNEL32.DLL+0x1234", "0x006847A2")]
    public async Task Completion_OnlySummarizesCrashAddressAndModuleFromCurrentRun(string log, string text, string summary)
    {
        InstallTestProcess();
        Directory.CreateDirectory(InGame("debug/snapshot-20230321-000642"));
        File.WriteAllText(InGame("debug/debug.log"), "Exception C0000005 at 005BDCEB\r\n");
        File.WriteAllText(InGame(log + ".next"), text);
        var conclusion = await _launcher.LaunchSkirmish(_spawn, Settings, ReadMap()).Completion!;
        Assert.AreEqual(SkirmishOutcome.Crashed, conclusion.Outcome);
        Assert.AreEqual(summary, conclusion.CrashSummary);
        Assert.IsNull(conclusion.MatchResult);
        Assert.IsFalse(conclusion.SilentShutdownFault);
    }

    // PacketClass fields NAM3="Pilot\0", CMP3=0x0100. Same-size defeat packet changes only CMP3.
    private const string WinPacket = "002000004E414D330007000650696C6F74000000434D50330005000400000100";
    private const string LossPacket = "002000004E414D330007000650696C6F74000000434D50330005000400000200";

    [DataTestMethod]
    [DataRow(null, WinPacket, "", false, "胜利")]
    [DataRow(WinPacket, null, "Sending game results.  SawCompletion=1\r\n", false, "完赛")]
    [DataRow(WinPacket, LossPacket, "Sending game results.  SawCompletion=1\r\n", false, "失败")]
    [DataRow(WinPacket, WinPacket, "Sending game results.  SawCompletion=1\r\n", false, "完赛")]
    [DataRow(null, WinPacket, "Sending game results.  SawCompletion=0\r\n", false, "主动退出")]
    [DataRow(null, WinPacket, "Sending game results.  SawCompletion=1\r\n", true, "完赛")]
    public async Task Completion_OnlyUsesCurrentStatisticsForLocalCombatant(
        string? oldPacket, string? newPacket, string results, bool observer, string expected)
    {
        InstallTestProcess();
        var ini = IniDocument.Parse($"[Settings]\nScenario=spawnmap.ini\nName=Pilot\nPlayerCount=2\nIsSpectator={observer}");
        var timestamp = new DateTime(2025, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        if (oldPacket != null)
        {
            File.WriteAllBytes(InGame("stats.dmp"), Convert.FromHexString(oldPacket));
            File.SetLastWriteTimeUtc(InGame("stats.dmp"), timestamp);
        }
        if (newPacket != null)
        {
            File.WriteAllBytes(InGame("stats.dmp.next"), Convert.FromHexString(newPacket));
            // Identical bytes with a new timestamp are ambiguous. Changed bytes
            // with the same timestamp (e.g. coarse filesystem resolution) are fresh.
            File.SetLastWriteTimeUtc(InGame("stats.dmp.next"), oldPacket == newPacket ? timestamp.AddMinutes(1) : timestamp);
        }
        File.WriteAllText(InGame("debug/debug.log.next"), results + ClosedEngineLog);
        File.WriteAllText(InGame("syringe.log.next"), ChildAccessViolation);
        var conclusion = await _launcher.LaunchSkirmish(ini, Settings, ReadMap()).Completion!;
        Assert.AreEqual(SkirmishOutcome.Exited, conclusion.Outcome);
        Assert.IsTrue(conclusion.SilentShutdownFault);
        Assert.AreEqual(expected, conclusion.MatchResult);
        Assert.AreEqual(expected, conclusion.ToRecord("围困之都", "传统", "地联", DateTimeOffset.Now)!.Result);
    }

    private const string ClosedEngineLog =
        "Game loop finished. Average FPS = 59\r\nClosing log file on request 111\r\n";
    private const string ChildAccessViolation =
        "SyringeDebugger::Run: Done with exit code C0000005 (3221225477).\r\n" +
        "WinMain: Exiting on success.\r\n";

    [DataTestMethod]
    [DataRow(ClosedEngineLog, ChildAccessViolation, SkirmishOutcome.Exited)]
    [DataRow("Sending game results.  SawCompletion=1\r\nProcessing EXIT event on frame 448\r\nDisconnect_Gracefully\r\nGame loop finished. Average FPS = 50\r\nMessageListClass::Init(Width: 632)\r\n", ChildAccessViolation, SkirmishOutcome.Exited)]
    [DataRow("Sending game results.  SawCompletion=0\r\nProcessing EXIT event on frame 448\r\nDisconnect_Gracefully\r\nGame loop finished.\r\n", ChildAccessViolation, SkirmishOutcome.Exited)]
    [DataRow("Processing EXIT event on frame 448\r\nMessageListClass::Init(Width: 632)\r\nGame loop finished.\r\n", ChildAccessViolation, SkirmishOutcome.Crashed)]
    [DataRow("Game loop finished.\r\nMessageListClass::Init(Width: 632)\r\n", ChildAccessViolation, SkirmishOutcome.Crashed)]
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

        var result = _launcher.LaunchSkirmish(_spawn, Settings, ReadMap());

        Assert.AreEqual(expected, (await result.Completion!).Outcome);
    }

    [TestMethod]
    public async Task Completion_NewEngineCrashReportTakesPriorityOverShutdownEvidence()
    {
        InstallTestProcess();
        Directory.CreateDirectory(InGame("debug/snapshot-20230321-000642"));
        File.WriteAllText(InGame("debug/snapshot-20230321-000642/except.txt.next"), "Internal Error encountered!");
        File.WriteAllText(InGame("debug/debug.log.next"), ClosedEngineLog);
        File.WriteAllText(InGame("syringe.log.next"), ChildAccessViolation);

        var result = _launcher.LaunchSkirmish(_spawn, Settings, ReadMap());

        Assert.AreEqual(SkirmishOutcome.Crashed, (await result.Completion!).Outcome);
    }

    [TestMethod]
    public async Task Completion_ReportsEarlySyringeCrashEvenBeforeEngineLogExists()
    {
        InstallTestProcess();
        File.WriteAllText(InGame("early-exit"), "");
        var result = _launcher.LaunchSkirmish(_spawn, Settings, ReadMap());

        Assert.AreEqual(SkirmishOutcome.Crashed, (await result.Completion!).Outcome);
    }
}
