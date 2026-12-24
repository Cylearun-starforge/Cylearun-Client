using System.Diagnostics;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class SaveGameTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"CY-saves-{Guid.NewGuid():N}");

    [TestMethod]
    public void EmptySaveAndOtherExtensionsAreNotPlayable()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Path.Combine(_root, "empty.SAV"), Array.Empty<byte>());
        File.WriteAllText(Path.Combine(_root, "old.SAV.bak"), "backup");
        File.WriteAllText(Path.Combine(_root, "good.SAV"), "usable");
        var saves = new SaveGameService().LoadSaves(_root);
        CollectionAssert.AreEqual(new[] { "good.SAV" }, saves.Select(x => x.FileName).ToArray());
    }

    [TestMethod]
    public void ADisappearingSaveMustNotFallBackToTheSameNameInAnotherFolder()
    {
        string preferred = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "Saved Games")).FullName, "007.SAV");
        File.WriteAllText(Path.Combine(_root, "007.SAV"), "another game");
        File.WriteAllText(preferred, "current game");
        var service = new SaveGameService();
        var save = service.LoadSaves(_root).Single();
        Assert.AreEqual(preferred, save.FullPath);
        Assert.IsTrue(service.IsCurrent(_root, save));
        File.AppendAllText(preferred, "replacement");
        Assert.IsFalse(service.IsCurrent(_root, save));
        File.Delete(preferred);
        Assert.IsFalse(service.IsCurrent(_root, save));
    }

    [TestMethod]
    public void LinkedSaveDirectoryMakesRootSelectionUnsafe()
    {
        var external = Directory.CreateDirectory(Path.Combine(_root, "external"));
        File.WriteAllText(Path.Combine(external.FullName, "slot.SAV"), "other");
        File.WriteAllText(Path.Combine(_root, "slot.SAV"), "original");
        var service = new SaveGameService();
        var selected = service.LoadSaves(_root).Single();

        CreateDirectoryLink("Saved Games");

        try
        {
            Assert.IsFalse(service.IsCurrent(_root, selected));
            Assert.AreEqual(0, service.LoadSaves(_root).Count);
        }
        finally { Directory.Delete(Path.Combine(_root, "Saved Games")); }
    }

    [TestMethod]
    public void ALinkedEntryShadowsOnlyItsOwnSaveName()
    {
        Directory.CreateDirectory(Path.Combine(_root, "external"));
        Directory.CreateDirectory(Path.Combine(_root, "Saved Games"));
        File.WriteAllText(Path.Combine(_root, "slot.SAV"), "original");
        File.WriteAllText(Path.Combine(_root, "another.SAV"), "other");
        string name = Path.Combine("Saved Games", "slot.sav");
        CreateDirectoryLink(name);
        try
        {
            var saves = new SaveGameService().LoadSaves(_root);
            CollectionAssert.AreEqual(new[] { "another.SAV" }, saves.Select(s => s.FileName).ToArray());
        }
        finally { Directory.Delete(Path.Combine(_root, name)); }
    }

    [TestMethod]
    public void ALockedSaveIsNeitherPlayableNorReplacedByTheRootCopy()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, "Saved Games")).FullName;
        string path = Path.Combine(folder, "locked.SAV");
        File.WriteAllText(path, "preferred");
        File.WriteAllText(Path.Combine(_root, "locked.SAV"), "other");
        var service = new SaveGameService();
        var selected = service.LoadSaves(_root).Single();
        using var held = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.IsFalse(service.IsCurrent(_root, selected));
        Assert.AreEqual(0, service.LoadSaves(_root).Count);
    }

    [TestMethod]
    public void SelectionDetectsChangedContentsEvenWithTheSameHeaderSizeAndTimestamp()
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "slot.SAV");
        string header = new string('a', 512);
        File.WriteAllText(path, header + "first");
        var service = new SaveGameService();
        var selected = service.LoadSaves(_root).Single();
        service.TrackSelection(selected);
        Assert.IsTrue(service.IsCurrent(_root, selected));

        File.WriteAllText(path, header + "other");
        File.SetLastWriteTime(path, selected.LastModified);
        Assert.IsFalse(service.IsCurrent(_root, selected));
    }

    private void CreateDirectoryLink(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            using var command = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{name}\" external")
            {
                WorkingDirectory = _root,
                CreateNoWindow = true,
                UseShellExecute = false
            })!;
            command.WaitForExit();
            Assert.AreEqual(0, command.ExitCode);
        }
        else Directory.CreateSymbolicLink(Path.Combine(_root, name), Path.Combine(_root, "external"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
