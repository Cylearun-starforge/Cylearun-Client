using Cylearun.Core.Security;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class AssetPackTests
{
    private readonly DirectoryInfo _workspace = new(Path.Combine(Path.GetTempPath(), "AssetPack_" + Guid.NewGuid().ToString("N")));
    private string Assets => Path.Combine(_workspace.FullName, "Assets");
    private string Output => Path.Combine(_workspace.FullName, "海岸.cypak");

    [TestInitialize]
    public void SetUp() => Directory.CreateDirectory(Assets);

    [TestCleanup]
    public void CleanUp() => _workspace.Delete(true);

    private void Add(string relativePath, params byte[] bytes)
    {
        string path = Path.Combine(Assets, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    [TestMethod]
    public void PreviewListsClientPathsAndUncompressedSizeBeforeWritingAnything()
    {
        Add("Home/航线.png", 13, 10, 25);
        Add("Fonts/Display.otf", 42);
        var preview = AssetPackService.Inspect(Assets);

        CollectionAssert.AreEqual(new[] { "Fonts/Display.otf", "Home/航线.png" },
            preview.Files.Select(file => file.RelativePath).ToArray());
        Assert.AreEqual(4L, preview.TotalBytes);
        Assert.IsFalse(File.Exists(Output));
    }

    [TestMethod]
    public void OnlyTheAssetsFolderCanBeSelected()
    {
        Add("Home/航线.png", 1);
        Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Inspect(_workspace.FullName));
    }

    [DataTestMethod]
    [DataRow("Albums/Old.CYPAK")]
    [DataRow("Game/gamemd.exe")]
    [DataRow("Game/ra2md.mix")]
    [DataRow("Game/RA2CY.ini")]
    [DataRow("credentials.toml")]
    [DataRow("settings.json")]
    [DataRow(".env")]
    [DataRow("secret.key")]
    [DataRow(".git/cover.png")]
    [DataRow(" Home/cover.png")]
    public void PreflightRefusesUnsafeInputsInsteadOfSilentlySkippingThem(string relativePath)
    {
        Add("Home/cover.png", 1);
        Add(relativePath, 2);
        var error = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Inspect(Assets));
        StringAssert.Contains(error.Message, relativePath.Split('/')[0]);
    }

    [TestMethod]
    public void EmptyAssetsGiveAnActionableMessage()
    {
        var error = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Inspect(Assets));
        StringAssert.Contains(error.Message, "没有");
    }

    [TestMethod]
    public void PreflightLimitsTheWholeFolderBeforePackingIntoMemory()
    {
        Add("Home/航线.png", 1);
        using (var file = File.Create(Path.Combine(Assets, "music.wav")))
            file.SetLength(67_108_864);

        var error = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Inspect(Assets));
        StringAssert.Contains(error.Message, "64 MiB");
        StringAssert.Contains(error.Message, "music.wav");
    }

    [TestMethod]
    public void AFileTooBigEvenForItsOwnPackIsNamedWithAUsefulNextStep()
    {
        Add("声音/开场曲.wav");
        using (var file = File.OpenWrite(Path.Combine(Assets, "声音/开场曲.wav")))
            file.SetLength(67_108_865);

        var error = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Inspect(Assets));
        StringAssert.Contains(error.Message, "声音/开场曲.wav");
        StringAssert.Contains(error.Message, "64 MiB");
        StringAssert.Contains(error.Message, "压缩");
    }

    [TestMethod]
    public void LinkedDirectoriesCannotPullInOtherFolders()
    {
        var external = _workspace.CreateSubdirectory("External");
        File.WriteAllBytes(Path.Combine(external.FullName, "private.png"), new byte[] { 99 });
        string link = Path.Combine(Assets, "Linked");
        if (OperatingSystem.IsWindows())
        {
            // NTFS junctions are available even without permission to make symlinks.
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/d /c mklink /J Linked ..\\External",
                WorkingDirectory = Assets,
                CreateNoWindow = true
            })!;
            process.WaitForExit();
            Assert.AreEqual(0, process.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, external.FullName);
        }

        try
        {
            Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Inspect(Assets));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [TestMethod]
    public void HardLinksCannotDisguisePrivateFilesOnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        File.WriteAllBytes(Path.Combine(_workspace.FullName, "secret.key"), new byte[] { 99 });
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/d /c mklink /H cover.png ..\\secret.key",
            WorkingDirectory = Assets,
            CreateNoWindow = true
        })!;
        process.WaitForExit();
        Assert.AreEqual(0, process.ExitCode);

        Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Inspect(Assets));
    }

    [TestMethod]
    public void ViewerDeclinesAnOversizedDirectoryEvenWhenThePackageIsSmall()
    {
        var entries = Enumerable.Range(1, 4097).ToDictionary(i => $"图标/{i}.png", i => new byte[] { 7 });
        byte[] data = CyPackArchive.Pack(entries, "演示");

        var error = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.OpenForPreview(data, "演示"));
        StringAssert.Contains(error.Message, "4096");
        Assert.AreEqual(4097, CyPackArchive.Open(data, "演示").EntryNames.Count);
    }

    [TestMethod]
    public void ViewerCountsCombinedAssetBytesWithoutChargingNamesOrMetadata()
    {
        var files = new Dictionary<string, byte[]>
        {
            ["音乐/深海.ogg"] = new byte[67_108_862],
            ["图标/岛.png"] = new byte[] { 17, 59 }
        };
        var preview = AssetPackService.OpenForPreview(CyPackArchive.Pack(files, "演示"), "演示");
        Assert.IsTrue(preview.TryGetEntry("图标/岛.png", out byte[] icon));
        CollectionAssert.AreEqual(new byte[] { 17, 59 }, icon);
        Assert.IsTrue(preview.TryGetEntry("音乐/深海.ogg", out byte[] music));
        Assert.AreEqual(67_108_862, music.Length);

        files["图标/岛.png"] = new byte[] { 17, 59, 231 };
        var packed = CyPackArchive.Pack(files, "演示");
        var error = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.OpenForPreview(packed, "演示"));
        StringAssert.Contains(error.Message, "64 MiB");
    }

    [TestMethod]
    public void ViewerStopsExpansionOfHighlyCompressedIndexBeforeReadingFiles()
    {
        var entries = new Dictionary<string, byte[]> { ["音乐/录音.wav"] = new byte[83_886_081] };
        var packed = CyPackArchive.Pack(entries, "演示");
        Assert.IsTrue(packed.Length < 1_048_576);
        var error = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.OpenForPreview(packed, "演示"));
        StringAssert.Contains(error.Message, "展开");
    }

    [TestMethod]
    public void ViewerChecksThePackageSizeBeforeParsingAndExplainsUnreadableFiles()
    {
        var tooLarge = new byte[83_886_081];
        var limit = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.OpenForPreview(tooLarge, "演示"));
        StringAssert.Contains(limit.Message, "80 MiB");
        var truncated = Assert.ThrowsException<InvalidDataException>(() =>
            AssetPackService.OpenForPreview(new byte[] { 67, 89, 80, 75, 1 }, "演示"));
        StringAssert.Contains(truncated.Message, "完整");
    }

    [TestMethod]
    public void ViewerRejectsUnusableNamesBeforeShowingTheList()
    {
        string name = new string('汉', 32_768) + ".png";
        var packed = CyPackArchive.Pack(new Dictionary<string, byte[]> { [name] = new byte[] { 1 } }, "演示");
        var error = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.OpenForPreview(packed, "演示"));
        StringAssert.Contains(error.Message, "路径");
        Assert.IsTrue(error.Message.Length < 120);
    }

    [TestMethod]
    public void CreatedPackageCanBeReopenedByTheClientWithTheExactOriginalBytes()
    {
        Add("Home/海滩.png", 10, 20, 30);
        Add("DefaultMaps/前哨.map", 55, 25);
        var preview = AssetPackService.Inspect(Assets);

        long saved = AssetPackService.Create(preview, Output, "示例通行词 08", "示例通行词 08");

        Assert.AreEqual(new FileInfo(Output).Length, saved);
        var package = CyPackArchive.OpenFile(Output, "示例通行词 08");
        Assert.AreEqual(2, package.EntryNames.Count);
        Assert.IsTrue(package.TryGetEntry("home/海滩.png", out var image));
        CollectionAssert.AreEqual(new byte[] { 10, 20, 30 }, image);
        Assert.IsTrue(package.TryGetEntry("DefaultMaps\\前哨.map", out var map));
        CollectionAssert.AreEqual(new byte[] { 55, 25 }, map);
        CollectionAssert.AreEqual(new[] { "海岸.cypak" }, _workspace.GetFiles().Select(file => file.Name).ToArray());
    }

    [DataTestMethod]
    [DataRow("  ", "  ")]
    [DataRow("", "")]
    [DataRow("Moonlight-79", "MoonLight-79")]
    public void TwoMatchingNonblankPassphrasesAreRequired(string password, string confirmation)
    {
        Add("路线.png", 1);
        var preview = AssetPackService.Inspect(Assets);
        var error = Assert.ThrowsException<InvalidDataException>(() =>
            AssetPackService.Create(preview, Output, password, confirmation));

        Assert.IsFalse(File.Exists(Output));
        StringAssert.Contains(error.Message, "口令");
        Assert.IsFalse(error.Message.Contains("Moon"));
    }

    [DataTestMethod]
    [DataRow("Assets/嵌套.cypak")]
    [DataRow("Assets/Home/已打包.cypak")]
    [DataRow("Assets/Home/../不应生成.cypak")]
    [DataRow("海岸.cypak")]
    [DataRow("海岸.zip")]
    [DataRow(".cypak")]
    public void OnlyANewPackageOutsideAssetsCanBeWritten(string target)
    {
        Add("Home/路线.png", 12, 34);
        File.WriteAllBytes(Output, new byte[] { 22, 11 });
        var preview = AssetPackService.Inspect(Assets);

        Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Create(preview,
            Path.Combine(_workspace.FullName, target), "示例口令", "示例口令"));

        CollectionAssert.AreEqual(new byte[] { 22, 11 }, File.ReadAllBytes(Output));
        CollectionAssert.AreEquivalent(new[] { "海岸.cypak", "路线.png" },
            _workspace.GetFiles("*", SearchOption.AllDirectories).Select(file => file.Name).ToArray());
    }

    [DataTestMethod]
    [DataRow("new")]
    [DataRow("replaced")]
    public void AChangedFolderRequiresANewPreview(string change)
    {
        Add("Home/路线.png", 12, 34);
        var preview = AssetPackService.Inspect(Assets);
        var file = Path.Combine(Assets, "Home/路线.png");
        var timestamp = File.GetLastWriteTimeUtc(file);

        if (change == "new") Add("Home/新图.png", 55);
        else
        {
            Add("Home/路线.png", 45, 56);
            File.SetLastWriteTimeUtc(file, timestamp);
        }

        Assert.ThrowsException<InvalidDataException>(() =>
            AssetPackService.Create(preview, Output, "示例口令", "示例口令"));
        Assert.IsFalse(File.Exists(Output));
    }

    [TestMethod]
    public void HiddenFoldersCannotBecomeTheRoot()
    {
        if (!OperatingSystem.IsWindows()) return;
        Add("Home/路线.png", 1);
        File.SetAttributes(Assets, FileAttributes.Hidden);
        Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Inspect(Assets));
    }

    [TestMethod]
    public void DevicePathsCannotBypassTheOutputFolderCheck()
    {
        if (!OperatingSystem.IsWindows()) return;
        Add("Home/路线.png", 1);
        var preview = AssetPackService.Inspect(Assets);
        Assert.ThrowsException<InvalidDataException>(() => AssetPackService.ValidateDestination(preview,
            @"\\?\" + Path.Combine(Assets, "海岸.cypak")));
    }

    [TestMethod]
    public void VeryManyTinyFilesAlsoHitAPreflightLimit()
    {
        for (int i = 0; i < 4097; i++) Add($"{i}.png", 1);
        var error = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Inspect(Assets));
        StringAssert.Contains(error.Message, "4096");
    }

    [TestMethod]
    public void AmbiguousWindowsNamesCannotHideAnOutputInTheSource()
    {
        if (!OperatingSystem.IsWindows()) return;
        Add("Home/路线.png", 1);
        var preview = AssetPackService.Inspect(Assets);
        Assert.ThrowsException<InvalidDataException>(() => AssetPackService.ValidateDestination(preview,
            Path.Combine(_workspace.FullName, "Assets.", "海岸.cypak")));
    }

    [TestMethod]
    public void AFileOpenExclusivelyInAnEditorIsNamedInTheMessage()
    {
        Add("Home/未完成.png", 12, 34);
        using var held = File.Open(Path.Combine(Assets, "Home", "未完成.png"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var error = Assert.ThrowsException<InvalidDataException>(() => AssetPackService.Inspect(Assets));
        StringAssert.Contains(error.Message, "Home/未完成.png");
    }
}
