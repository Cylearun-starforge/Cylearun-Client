using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public class ComponentInstallerTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"Cylearun-{Guid.NewGuid():N}");
    private string Game => Path.Combine(_root, "Game");
    private string Package => Path.Combine(_root, "patch.zip");
    private const string Version = "v0.4.2.05.D";
    private const string VersionIni = "[DTA]\r\nVersion=v0.4.2.05.D\r\n";

    [TestInitialize]
    public void SetUp()
    {
        Directory.CreateDirectory(Game);
        File.WriteAllText(Path.Combine(Game, "version"), "[DTA]\nVersion=old");
    }

    [TestCleanup]
    public void CleanUp() => Directory.Delete(_root, true);

    private string Zip(params (string Name, string Text)[] entries) =>
        ZipBytes(entries.Select(e => (e.Name, Encoding.UTF8.GetBytes(e.Text))).ToArray());

    private string ZipBytes(params (string Name, byte[] Data)[] entries)
    {
        using (var archive = ZipFile.Open(Package, ZipArchiveMode.Create))
            foreach (var entry in entries)
            {
                using var output = archive.CreateEntry(entry.Name).Open();
                output.Write(entry.Data);
            }
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Package))).ToLowerInvariant();
    }

    [TestMethod]
    public void RechecksTheDownloadedBytesBeforeOpeningTheArchive()
    {
        string digest = Zip(("version", VersionIni));
        File.WriteAllText(Package, "tampered");
        var error = Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Game, Package, digest, Version));
        StringAssert.Contains(error.Message, "SHA-256");
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
    }

    [TestMethod]
    public void GamePatchUpdatesTheBundledGameAndKeepsUnlistedFiles()
    {
        File.WriteAllText(Path.Combine(_root, "Cylearun.Launcher.exe"), "launcher");
        File.WriteAllText(Path.Combine(Game, "ra2.mix"), "unlisted");
        string digest = Zip(("version", VersionIni), ("INI/", ""), ("INI/Rules/地图.ini", "new"));

        ComponentInstaller.Apply(_root, UpdateComponent.Game, Package, digest, Version);

        Assert.AreEqual("new", File.ReadAllText(Path.Combine(Game, "INI", "Rules", "地图.ini")));
        Assert.AreEqual(VersionIni, File.ReadAllText(Path.Combine(Game, "version")));
        Assert.AreEqual("launcher", File.ReadAllText(Path.Combine(_root, "Cylearun.Launcher.exe")));
        Assert.AreEqual("unlisted", File.ReadAllText(Path.Combine(Game, "ra2.mix")));
    }

    [DataTestMethod]
    [DataRow("other", VersionIni)]
    [DataRow("version", "[Other]\nVersion=v0.4.2.05.D")]
    [DataRow("version", "[DTA]\nVersion=v0.4.2.05.d")]
    public void RequiresTheDeclaredGameVersionBeforeInstallingAnyFile(string name, string text)
    {
        string digest = Zip(("rulescy.ini", "new"), (name, text));
        Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Game, Package, digest, Version));
        Assert.IsFalse(File.Exists(Path.Combine(Game, "rulescy.ini")));
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
    }

    private static byte[] VersionedDll => File.ReadAllBytes(typeof(ComponentInstallerTests).Assembly.Location);
    private static string DllVersion => typeof(ComponentInstallerTests).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    [DataTestMethod]
    [DataRow("Cylearun.Updater", ".exe")]
    [DataRow("Cylearun.Support", ".dll")]
    [DataRow("Cylearun.Updater", "")]
    [DataRow("Cylearun.Support", "")]
    [DataRow("Cylearun.Updater", ".deps.json")]
    [DataRow("Cylearun.Support", ".runtimeconfig.json")]
    [DataRow("Cylearun.Launcher", ".runtimeconfig.json")]
    public void FlatUpdateRequiresAllThreeProgramsAndTheirRuntimeManifests(string tool, string missing)
    {
        var entries = new List<(string, byte[])> { ("Cylearun.Core.dll", File.ReadAllBytes(typeof(ComponentInstaller).Assembly.Location)) };
        foreach (string name in new[] { "Cylearun.Launcher", "Cylearun.Updater", "Cylearun.Support" })
        foreach (string suffix in new[] { ".exe", ".dll", ".deps.json", ".runtimeconfig.json" })
        {
            File.WriteAllText(Path.Combine(_root, name + suffix), "original");
            if (name != tool || (missing.Length != 0 && suffix != missing)) entries.Add((name + suffix, new byte[] { 42 }));
        }
        string digest = ZipBytes(entries.ToArray());
        var error = Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Launcher, Package, digest, DllVersion));
        StringAssert.Contains(error.Message, "缺少 " + tool + missing);
        string[] originals = Directory.GetFiles(_root, "Cylearun.*");
        Assert.AreEqual(12, originals.Length);
        foreach (string file in originals) Assert.AreEqual("original", File.ReadAllText(file));
    }

    [TestMethod]
    public void RenamingATestAssemblyCannotTurnItIntoAValidLauncher()
    {
        File.WriteAllText(Path.Combine(_root, "Cylearun.Launcher.exe"), "old");
        string digest = ZipBytes(("Cylearun.Launcher.exe", VersionedDll),
            ("Cylearun.Launcher.dll", VersionedDll), ("Cylearun.Core.dll", VersionedDll),
            (@"Assets\icon.png", new byte[] { 7, 8, 9 }));

        Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Launcher, Package, digest, $"v{DllVersion}+build9"));
        Assert.AreEqual("old", File.ReadAllText(Path.Combine(_root, "Cylearun.Launcher.exe")));
        Assert.IsFalse(File.Exists(Path.Combine(_root, "Assets", "icon.png")));
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
    }

    [DataTestMethod]
    [DataRow("missing-exe")]
    [DataRow("missing-dll")]
    [DataRow("missing-core")]
    [DataRow("invalid-exe")]
    [DataRow("invalid-dll")]
    [DataRow("wrong-version")]
    public void RejectsAnIncompleteOrMislabeledLauncher(string fault)
    {
        File.WriteAllText(Path.Combine(_root, "Cylearun.Launcher.exe"), "old");
        string digest = ZipBytes(
            (fault == "missing-exe" ? "other.exe" : "Cylearun.Launcher.exe",
                fault == "invalid-exe" ? new byte[] { 42 } : VersionedDll),
            (fault == "missing-dll" ? "other.dll" : "Cylearun.Launcher.dll",
                fault == "invalid-dll" ? new byte[] { 42 } : VersionedDll),
            (fault == "missing-core" ? "other-core.dll" : "Cylearun.Core.dll",
                File.ReadAllBytes(typeof(ComponentInstaller).Assembly.Location)));

        Assert.ThrowsException<InvalidDataException>(() => ComponentInstaller.Apply(_root,
            UpdateComponent.Launcher, Package, digest, fault == "wrong-version" ? "99.98.97" : DllVersion));
        Assert.AreEqual("old", File.ReadAllText(Path.Combine(_root, "Cylearun.Launcher.exe")));
        Assert.IsFalse(File.Exists(Path.Combine(_root, "Cylearun.Launcher.dll")));
    }

    [DataTestMethod]
    [DataRow("Game/INI/hotfix.ini")]
    [DataRow("Cylearun.Launcher.exe")]
    [DataRow("Cylearun.Core.dll")]
    [DataRow("Updater/Updater.exe")]
    [DataRow("Cylearun.Updater.exe")]
    [DataRow("Cylearun.Support.dll")]
    [DataRow("Cylearun.Diagnostics.dll")]
    [DataRow(".updates/part.zip")]
    [DataRow("uSeRdAtA/profile")]
    [DataRow("settings.toml")]
    [DataRow("records.toml")]
    [DataRow("Settings.json")]
    [DataRow("RA2CY.ini")]
    [DataRow("RA2LC.ini")]
    [DataRow("KeyboardMD.ini")]
    [DataRow("RA2MD.ini")]
    [DataRow("ddraw.ini")]
    [DataRow("keyboard.ini")]
    [DataRow("spawn.ini")]
    [DataRow("spawnmap.ini")]
    [DataRow("last.SaV")]
    [DataRow("Saved Games/metadata")]
    [DataRow(@"Maps\CuStoM\mine.yrm")]
    [DataRow("Maps/Multiplayer/official.intel.toml")]
    [DataRow("logs/current.txt")]
    [DataRow("debug/snapshot-1/except.txt")]
    [DataRow("syringe.log")]
    [DataRow("memory.dmp")]
    public void AProtectedGameEntryRejectsTheEntirePatch(string name)
    {
        string digest = Zip(("version", VersionIni), ("new.mix", "new"), (name, "overwrite"));
        Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Game, Package, digest, Version));
        Assert.IsFalse(File.Exists(Path.Combine(Game, "new.mix")));
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
    }

    [DataTestMethod]
    [DataRow("gAmE/version")]
    [DataRow("version")]
    [DataRow("maps/official.map")]
    [DataRow("INI/rulescy.ini")]
    [DataRow("Syringe.exe")]
    [DataRow("gamemd.exe")]
    [DataRow("unexpected/nested/file.txt")]
    [DataRow("other.blob")]
    [DataRow("userdata/custom.ini")]
    [DataRow("Updater/Updater.dll")]
    [DataRow(".updates/cache.json")]
    [DataRow("Assets/Cylearun.Diagnostics.dll")]
    [DataRow("Cylearun.Diagnostics.deps.json")]
    [DataRow(".updates/runner/Cylearun.Updater.exe")]
    [DataRow("Tools/Cylearun.Diagnostics.dll")]
    [DataRow("Cylearun.Diagnostics.dll/")]
    public void LauncherCannotWriteTheGameOrPrivateDirectories(string name)
    {
        string digest = Zip((name, ""));
        var error = Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Launcher, Package, digest, DllVersion));
        StringAssert.Contains(error.Message, "受保护的路径");
        Assert.IsFalse(File.Exists(Path.Combine(_root, "Cylearun.Launcher.exe")));
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
    }

    [TestMethod]
    public void DeveloperOnlyAllowsDiagnosticsAtTheRootOfTheLauncherPackage()
    {
        var digest = Zip(("Cylearun.Diagnostics.dll", "module"));
        var error = Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Launcher, Package, digest, "0.3.0"));
#if DEVELOPER
        StringAssert.Contains(error.Message, "缺少核心程序集");
#else
        StringAssert.Contains(error.Message, "受保护的路径");
#endif
        Assert.IsFalse(File.Exists(Path.Combine(_root, "Cylearun.Diagnostics.dll")));
    }

    [DataTestMethod]
    [DataRow("../outside")]
    [DataRow(@"INI\..\..\outside")]
    [DataRow("/absolute")]
    [DataRow(@"C:\absolute")]
    [DataRow("safe:stream")]
    [DataRow("Maps//custom/file")]
    [DataRow("Maps/./custom/file")]
    [DataRow("Maps/Custom./file")]
    [DataRow("userdata /settings")]
    [DataRow("AUX.ini")]
    [DataRow("CON .txt")]
    [DataRow("LPT².zip")]
    [DataRow("SAVEDG~1/file")]
    [DataRow("ini/invalid?.txt")]
    [DataRow("INI/trailing.")]
    [DataRow("INI/.. /")]
    [DataRow("INI/really/deep/01/02/03/04/05/06/07/08/09/10/11/12/13/14/15/16/17/18/19/20/21/22/23/24/25/26/27/28/29/30/31/32/file")]
    public void RejectsUnsafeWindowsNamesEvenForDirectoryEntries(string name)
    {
        string digest = Zip(("version", VersionIni), (name, ""));
        Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Game, Package, digest, Version));
        Assert.IsFalse(File.Exists(Path.Combine(_root, "outside")));
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
    }

    [DataTestMethod]
    [DataRow("INI/one.ini", @"ini\ONE.ini")]
    [DataRow("INI", "ini/nested/file")]
    [DataRow("INI/nested/file", "ini")]
    [DataRow("INI", @"INI\")]
    [DataRow("INI/", "ini/")]
    [DataRow("INI", "ini/nested/")]
    public void RejectsConflictingEntriesBeforeReplacingFiles(string first, string second)
    {
        string digest = Zip(("version", VersionIni), (first, ""), (second, ""));
        Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Game, Package, digest, Version));
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
    }

    [DataTestMethod]
    [DataRow(0x400)] // Windows reparse point
    [DataRow(unchecked((int)0xA1FF0000))] // Unix symlink
    [DataRow(0x10000000)] // Unix FIFO
    [DataRow(0x10)] // Directory marked as a file
    public void RejectsArchiveLinksAndSpecialFiles(int attributes)
    {
        Zip(("version", VersionIni), ("INI/rules.ini", "../outside"));
        using (var archive = ZipFile.Open(Package, ZipArchiveMode.Update))
            archive.GetEntry("INI/rules.ini")!.ExternalAttributes = attributes;

        string digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Package)));
        Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Game, Package, digest, Version));
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
    }

    [DataTestMethod]
    [DataRow(1)]
    [DataRow(500)]
    public void EntryLengthMustMatchTheActualDecompressedBytes(int declaredLength)
    {
        Zip(("version", VersionIni), ("new.mix", "real payload"));
        byte[] bytes = File.ReadAllBytes(Package);
        // ZIP central directory record, uncompressed length at offset 24.
        int index = bytes.AsSpan().LastIndexOf(new byte[] { 0x50, 0x4b, 0x01, 0x02 });
        BitConverter.GetBytes(declaredLength).CopyTo(bytes, index + 24);
        File.WriteAllBytes(Package, bytes);

        string digest = Convert.ToHexString(SHA256.HashData(bytes));
        Assert.ThrowsException<InvalidDataException>(() =>
            ComponentInstaller.Apply(_root, UpdateComponent.Game, Package, digest, Version));
        Assert.IsFalse(File.Exists(Path.Combine(Game, "new.mix")));
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
    }

    [TestMethod]
    public void ExistingJunctionCannotRedirectAPatchIntoUserdata()
    {
        string link = Path.Combine(Game, "INI");
        string privateDir = Directory.CreateDirectory(Path.Combine(_root, "userdata")).FullName;
        string original = Path.Combine(privateDir, "rules.ini");
        File.WriteAllText(original, "private");
        if (OperatingSystem.IsWindows())
        {
            // Junctions need no developer mode or elevated symlink privileges on Windows.
            using var command = Process.Start(new ProcessStartInfo("cmd.exe", @"/d /c mklink /J INI ..\userdata")
                { WorkingDirectory = Game, UseShellExecute = false, CreateNoWindow = true })!;
            command.WaitForExit();
            Assert.AreEqual(0, command.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, privateDir);

        try
        {
            string digest = Zip(("version", VersionIni), ("INI/rules.ini", "new"));
            Assert.ThrowsException<InvalidDataException>(() =>
                ComponentInstaller.Apply(_root, UpdateComponent.Game, Package, digest, Version));
            Assert.AreEqual("private", File.ReadAllText(original));
            Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
        }
        finally { Directory.Delete(link); }
    }

    [TestMethod]
    public void AWindowsFileLockRollsBackReplacementsAndNewFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        string changed = Path.Combine(Game, "artcy.ini");
        string blocked = Path.Combine(Game, "locked.mix");
        File.WriteAllText(changed, "old art");
        File.WriteAllText(blocked, "old mix");
        string digest = Zip(("artcy.ini", "new art"), ("INI/nested/added.ini", "new"),
            ("locked.mix", "new mix"), ("version", VersionIni));

        using (File.Open(blocked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Assert.ThrowsException<InvalidDataException>(() =>
                ComponentInstaller.Apply(_root, UpdateComponent.Game, Package, digest, Version));
            StringAssert.Contains(error.Message, "已撤销");
            StringAssert.Contains(error.Message, "locked.mix");
        }

        Assert.AreEqual("old art", File.ReadAllText(changed));
        Assert.AreEqual("old mix", File.ReadAllText(blocked));
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
        Assert.IsFalse(Directory.Exists(Path.Combine(Game, "INI")));
        CollectionAssert.AreEquivalent(new[] { Game }, Directory.GetDirectories(_root));
    }

    [TestMethod]
    public void AnInvalidZipReportsAReadableErrorEvenWithAMatchingDigest()
    {
        File.WriteAllText(Package, "abc");
        var error = Assert.ThrowsException<InvalidDataException>(() => ComponentInstaller.Apply(_root, UpdateComponent.Game,
            Package, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Version));
        StringAssert.Contains(error.Message, "更新包");
        StringAssert.Contains(error.Message, "ZIP");
        Assert.AreEqual("[DTA]\nVersion=old", File.ReadAllText(Path.Combine(Game, "version")));
    }
}
