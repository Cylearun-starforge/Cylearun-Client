using System.Security.Cryptography;
using System.Text;
using Cylearun.Core.Configuration;
using Cylearun.Core.Models;
using Cylearun.Core.Security;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class ModernConfigAndSecurityTests
{
    [TestMethod]
    public void SettingsService_SavesAndLoadsToml_AndMigratesLegacyJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "CyTomlTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var legacyJson = Path.Combine(tempDir, "settings.json");
            File.WriteAllText(legacyJson, "{\"username\":\"MigratedCmdr\",\"screenWidth\":2560,\"screenHeight\":1440,\"startFullscreen\":true}");

            var tomlPath = Path.Combine(tempDir, "settings.toml");
            var svc = new SettingsService(tomlPath);
            var migrated = svc.Load();

            Assert.AreEqual("MigratedCmdr", migrated.Username);
            Assert.AreEqual(2560, migrated.ScreenWidth);
            Assert.AreEqual(1440, migrated.ScreenHeight);
            Assert.IsTrue(migrated.StartFullscreen);
            Assert.IsTrue(File.Exists(tomlPath), "Migration should write settings.toml");

            migrated.CnCNetNickname = "CY_Pilot";
            migrated.ModDirectories["cylearun"] = @"D:\Mods\Cylearun";
            svc.Save(migrated);

            var reloaded = new SettingsService(tomlPath).Load();
            Assert.AreEqual("CY_Pilot", reloaded.CnCNetNickname);
            Assert.AreEqual(@"D:\Mods\Cylearun", reloaded.ModDirectories["cylearun"]);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [TestMethod]
    public void ModManifestCodec_CompilesTomlToCompressedMessagePackAndBack()
    {
        const string toml = "Id = \"cylearun\"\n" +
                            "NameZh = \"虚幻\"\n" +
                            "NameEn = \"CYLEARUN\"\n" +
                            "Version = \"0.5.1d\"\n" +
                            "ExecutableName = \"Syringe.exe\"\n" +
                            "LaunchArguments = \"\\\"gamemd.exe\\\" -SPAWN\"\n" +
                            "LobbyChannel = \"#cylearun\"\n" +
                            "FactionIds = [\"fue\", \"allied\", \"soviet\"]\n";

        var manifest = ModManifestCodec.FromToml(toml);
        Assert.AreEqual("cylearun", manifest.Id);
        Assert.AreEqual("虚幻", manifest.NameZh);
        CollectionAssert.AreEqual(new[] { "fue", "allied", "soviet" }, manifest.FactionIds);

        var binary = ModManifestCodec.ToCompressedBinary(manifest);
        Assert.IsTrue(binary.Length > 0);

        var decoded = ModManifestCodec.FromCompressedBinary(binary);
        Assert.AreEqual("0.5.1d", decoded.Version);
        Assert.AreEqual("#cylearun", decoded.LobbyChannel);
        CollectionAssert.AreEqual(new[] { "fue", "allied", "soviet" }, decoded.FactionIds);
    }

    [TestMethod]
    public void CyPackArchive_RoundTripsInMemory_AndRejectsWrongKeyOrTampering()
    {
        var entries = new Dictionary<string, byte[]>
        {
            ["Config/mod.cybin"] = new byte[] { 1, 2, 3, 4, 5, 6 },
            ["Home\\banner.txt"] = Encoding.UTF8.GetBytes("cylearun-protected-asset")
        };

        var packed = CyPackArchive.Pack(entries, "super-secret-passphrase");
        var archive = CyPackArchive.Open(packed, "super-secret-passphrase");

        Assert.IsTrue(archive.TryGetEntry("home/banner.txt", out var bannerBytes));
        Assert.AreEqual("cylearun-protected-asset", Encoding.UTF8.GetString(bannerBytes));

        Assert.ThrowsException<CryptographicException>(() =>
            CyPackArchive.Open(packed, "wrong-passphrase"));

        var tampered = (byte[])packed.Clone();
        tampered[45] ^= 0xFF;
        Assert.ThrowsException<CryptographicException>(() =>
            CyPackArchive.Open(tampered, "super-secret-passphrase"));
    }

    [TestMethod]
    public void LocalSecretProtector_RoundTripsWithDpapi()
    {
        var secret = "cy_token_example_998877";
        var protectedValue = LocalSecretProtector.ProtectToBase64(secret);
        Assert.AreNotEqual(secret, protectedValue);
        StringAssert.StartsWith(protectedValue, OperatingSystem.IsWindows() ? "dpapi:" : "plain:");
        Assert.AreEqual(secret, LocalSecretProtector.UnprotectFromBase64(protectedValue));
    }

    [TestMethod]
    public void SettingsService_PrefersBundledGameDirectory_AndRoundTripsDebugMode()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "CyBundledTest_" + Guid.NewGuid().ToString("N"));
        var bundledGame = Path.Combine(tempRoot, "Game");
        Directory.CreateDirectory(bundledGame);
        File.WriteAllText(Path.Combine(bundledGame, "gamemd.exe"), "stub");
        try
        {
            var detected = SettingsService.AutoDetectGameDirectory(baseDirectory: tempRoot);
            Assert.AreEqual(bundledGame, detected);

            var tomlPath = Path.Combine(tempRoot, "settings.toml");
            var svc = new SettingsService(tomlPath);
            var settings = new LauncherSettings { DebugMode = false, GameDirectory = "" };
            svc.Save(settings);

            var reloaded = svc.Load();
            Assert.IsFalse(reloaded.DebugMode);

            reloaded.DebugMode = true;
            svc.Save(reloaded);
            Assert.IsTrue(svc.Load().DebugMode);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }
}
