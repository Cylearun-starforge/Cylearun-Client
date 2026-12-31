using System.Text;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

public partial class ComponentUpdateTests
{
    [TestMethod]
    public async Task IndexedInstallValidatesUnchangedAndStagedFilesTogetherBeforeReplacingTheLauncher()
    {
        Directory.CreateDirectory(_root);
        File.Copy(typeof(ComponentUpdateTests).Assembly.Location, Path.Combine(_root, "Cylearun.Launcher.dll"));
        string core = Path.Combine(_root, "Cylearun.Core.dll");
        File.WriteAllText(core, "abc");
        string feed = ReleaseFeed.Replace("0.3.0-dev.1", "1.0.0").Replace("0.3.0", "1.0.1")
            .Replace("Bytes = 4", "Bytes = 128") +
            FileLine("Cylearun.Core.dll", $"30 3 0 3 {Abc}") +
            FileLine("Cylearun.Launcher.dll", $"88 4 0 4 {Abcd}");
        var server = new FileServer
        {
            Catalog = Signed(feed),
            Payload = (_, _) => FileServer.Part(88, 91, Encoding.ASCII.GetBytes("abcd"))
        };
        using var http = new HttpClient(server);
        var service = new ComponentUpdateService(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
        var offer = (await service.CheckAsync()).ForVersions("1.0.0", "").Single();
        File.SetAttributes(core, FileAttributes.ReadOnly);
        try
        {
            await service.StageAsync(offer);
            var error = Assert.ThrowsException<InvalidDataException>(() => service.InstallCached(UpdateComponent.Launcher, 1));
            // A matching read-only Core still counts towards the release, but the apphost is missing.
            StringAssert.Contains(error.Message, "缺少 Cylearun.Launcher.exe");
            Assert.AreEqual("1.0.0", service.ReadInstalled().Launcher);
            Assert.AreEqual("abc", File.ReadAllText(core));
            Assert.IsFalse(ComponentUpdateService.HasInstallRecord(_root));
            Assert.AreEqual(0, Directory.GetDirectories(_root, ".update-*").Length);
        }
        finally { File.SetAttributes(core, FileAttributes.Normal); }
    }
}
