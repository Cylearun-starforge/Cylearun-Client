using System.Security.Cryptography;
using System.IO.Compression;
using System.Text;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public partial class ComponentUpdateTests
{
    private const string PlayerHeader = "Channel = 'player'\n";
    private const string DeveloperHeader = "Channel = 'developer'\n";
    private static readonly string GamePolicy = (Environment.Is64BitProcess ? "Platform = 'win-x64'\n" : "Platform = 'win-x86'\n") + @"Revision = 7
[Game]
Version = 'v0.4.2.05.D'
From = ['v0.4.2.01.Develop']
Required = true
Url = 'https://assets.example.test/game.zip'
Bytes = 3
Sha256 = 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'
";
    private const string Launcher = @"[Launcher]
Version = '0.3.1'
From = ['0.3.0']
Required = false
Url = 'https://assets.example.test/launcher.zip'
Bytes = 4
Sha256 = '88d4266fd4e6338d13b845fcf289579d209c897823b9217da3e161936f031589'";

    private static readonly string Feed = PlayerHeader + GamePolicy + Launcher;
#if DEVELOPER
    private const string EditionFeed = DeveloperHeader + "Platform = 'win-x64'\nRevision = 7\n" + Launcher;
#else
    private static readonly string EditionFeed = Feed;
#endif

    [DataTestMethod]
    [DataRow("https:", "http:")]
    [DataRow("Bytes = 4", "Bytes = 0")]
    [DataRow("88d426", "broken")]
    [DataRow("From = ['0.3.0']", "From = ['0.3.2']")]
    [DataRow("From = ['0.3.0']", "From = []")]
    [DataRow("From = ['0.3.0']", "From = ['0.3.nope']")]
    public void InvalidComponentCannotReplaceAGoodCatalog(string source, string replacement)
    {
        var doc = Signed(EditionFeed.Replace(source, replacement));
        Assert.ThrowsException<InvalidDataException>(() => UpdateCatalog.Verify(doc, _key.ExportSubjectPublicKeyInfo()));
    }

    [TestMethod]
    public void SignedVersionsUseTheSameNumericRangeAsTheLauncher()
    {
        var key = _key.ExportSubjectPublicKeyInfo();
        var catalog = UpdateCatalog.Verify(Signed(EditionFeed.Replace("0.3.1", "v2147483648.0.0")), key);
        Assert.AreEqual("2147483648.0.0", catalog.ForVersions("0.3.0", "").Single().Version);
        Assert.ThrowsException<InvalidDataException>(() =>
            UpdateCatalog.Verify(Signed(EditionFeed.Replace("0.3.1", "vv0.3.1")), key));
    }

    [TestMethod]
    public void ChangesToTheSignedPolicyAreRejected()
    {
        var doc = Signed(EditionFeed);
        doc[^2] ^= 1;
        Assert.ThrowsException<InvalidDataException>(() => UpdateCatalog.Verify(doc, _key.ExportSubjectPublicKeyInfo()));
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "CyUpdates-" + Guid.NewGuid());
    private static readonly Uri Channel = new("https://assets.example.test/win-x64.signed");

    private const string Releases = "https://github.com/Cylearun-starforge/Cylearun-Client/releases/";
#if DEVELOPER
    private const string Asset = "Developer-win-x64";
    private const string Index = Releases + "download/v0.0.0-developer-channel/Developer-win-x64.signed";
    private const string Header = DeveloperHeader;
#else
    private static readonly string Asset = Environment.Is64BitProcess ? "Player-win-x64" : "Player-win-x86";
    private static readonly string Index = Releases + "latest/download/" + Asset + ".signed";
    private const string Header = PlayerHeader;
#endif
    private const string ReleaseTag = Releases + "download/v0.3.0/";
    private static readonly string Package = ReleaseTag + Asset + ".zip";
    private static string ReleaseFeed => Header + LauncherPolicy;
    private static readonly string LauncherPolicy = (Environment.Is64BitProcess ? "Platform = 'win-x64'" : "Platform = 'win-x86'") + @"
Revision = 1
[Launcher]
Version = '0.3.0'
From = ['0.3.0-dev.1']
Required = false
Url = '" + Package + @"'
Bytes = 4
Sha256 = '88d4266fd4e6338d13b845fcf289579d209c897823b9217da3e161936f031589'";

    [DataTestMethod]
    [DataRow("")]
    [DataRow("Channel = 'unknown'")]
#if DEVELOPER
    [DataRow("Channel = 'player'")]
#else
    [DataRow("Channel = 'developer'")]
#endif
    public void SignedCatalogRequiresTheCompiledEdition(string header)
    {
        var bytes = Signed(header + "\n" + LauncherPolicy);
        Assert.ThrowsException<InvalidDataException>(() => UpdateCatalog.Verify(bytes, _key.ExportSubjectPublicKeyInfo()));
    }

    [TestMethod]
    public void ChannelMustBeCoveredByTheSignature()
    {
#if DEVELOPER
        const string expected = DeveloperHeader, other = PlayerHeader;
#else
        const string expected = PlayerHeader, other = DeveloperHeader;
#endif
        var valid = Signed(expected + LauncherPolicy);
        var key = _key.ExportSubjectPublicKeyInfo();
        Assert.AreEqual(1L, UpdateCatalog.Verify(valid, key).Revision);
        var tampered = Encoding.UTF8.GetString(Signed(other + LauncherPolicy)).Replace(other, expected);
        Assert.ThrowsException<InvalidDataException>(() => UpdateCatalog.Verify(Encoding.UTF8.GetBytes(tampered), key));
    }

    private sealed class ReleasesHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        public Dictionary<string, string> Redirects { get; } = new();
        public byte[] Catalog { get; set; } = Array.Empty<byte>();
        public byte[] Package { get; set; } = Encoding.UTF8.GetBytes("abcd");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            if (Redirects.TryGetValue(url, out string? target))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Found)
                {
                    Headers = { Location = new Uri(target, UriKind.RelativeOrAbsolute) }
                });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(url.Contains(".signed") ? Catalog : Package)
            });
        }
    }

    [TestMethod]
    public async Task PinnedReleaseFollowsTheCatalogAndPackageToGitHubAssets()
    {
        string tagged = ReleaseTag + Asset + ".signed";
        const string catalog = "https://release-assets.githubusercontent.com/asset.signed?sig=one";
        const string package = "https://objects.githubusercontent.com/asset.zip?sig=two";
        var releases = new ReleasesHandler
        {
            Redirects = { [Index] = tagged, [tagged] = catalog, [Package] = package },
            Catalog = Signed(ReleaseFeed)
        };
        using var http = new HttpClient(releases);
        var source = new ComponentUpdateService(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
        var offer = (await source.CheckAsync()).ForVersions("0.3.0-dev.1", "").Single();
        Assert.AreEqual("abcd", File.ReadAllText(await source.StageAsync(offer)));
        CollectionAssert.AreEqual(new[] { Index, tagged, catalog, Package, package }, releases.Requests);
    }

    [TestMethod]
    public async Task OnlyDeveloperReleasesCanOfferDevTagsAndTheCacheCannotRollBack()
    {
        string candidate = ReleaseFeed.Replace("0.3.0-dev.1", "0.5.0-dev.9")
            .Replace("0.3.0", "0.5.0-dev.10").Replace("Revision = 1", "Revision = 2");
        var releases = new ReleasesHandler { Catalog = Signed(candidate) };
        using var http = new HttpClient(releases);
        var source = new ComponentUpdateService(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
#if DEVELOPER
        var offer = (await source.CheckAsync()).ForVersions("0.5.0-dev.9", "").Single();
        Assert.AreEqual("0.5.0-dev.10", offer.Version);
        releases.Catalog = Signed(ReleaseFeed);
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => source.CheckAsync());
        Assert.AreEqual(2L, source.ReadCached()!.Revision);
#else
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => source.CheckAsync());
        Assert.IsNull(source.ReadCached());
#endif
    }

#if DEVELOPER
    [DataTestMethod]
    [DataRow("mixed")]
    [DataRow("empty")]
    [DataRow("wrong platform")]
    public void DeveloperCatalogIsAlwaysLauncherOnlyAndX64(string kind)
    {
        string policy = kind switch
        {
            "mixed" => Feed.Replace(PlayerHeader, DeveloperHeader),
            "empty" => DeveloperHeader + "Revision = 1",
            _ => ReleaseFeed.Replace("win-x64", "win-x86")
        };
        Assert.ThrowsException<InvalidDataException>(() => UpdateCatalog.Verify(Signed(policy), _key.ExportSubjectPublicKeyInfo()));
    }

#endif
    [DataTestMethod]
    [DataRow(Releases + "download/v0.3.0/Another-win-x64.signed")]
    [DataRow(Releases + "download/v0.3.0/Player-win-arm64.signed")]
    [DataRow("https://github.com/unrelated/repo/releases/download/v0.3.0/Developer-win-x64.signed")]
    [DataRow("https://github.com/Cylearun-starforge/Cylearun-Client/issues")]
    [DataRow("https://objects.githubusercontent.com.evil.invalid/f")]
    [DataRow("http://release-assets.githubusercontent.com/f")]
    [DataRow("https://objects.githubusercontent.com:9001/f")]
    [DataRow("https://user@objects.githubusercontent.com/f")]
    [DataRow("https://objects.githubusercontent.com/f#fragment")]
    [DataRow("//untrusted.invalid/Developer-win-x64.signed")]
    public async Task DoesNotContactUnapprovedRedirectTargets(string target)
    {
        var delivery = new ReleasesHandler { Redirects = { [Index] = target } };
        using var http = new HttpClient(delivery);
        var service = new ComponentUpdateService(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => service.CheckAsync());
        CollectionAssert.AreEqual(new[] { Index }, delivery.Requests);
    }

    [TestMethod]
    public async Task PackageRedirectsAreBoundedAndCannotSwitchVersionOrPayload()
    {
        const string cdn = "https://release-assets.githubusercontent.com/download";
        var delivery = new ReleasesHandler
        {
            Redirects = { [Package] = cdn, [cdn] = cdn }, Catalog = Signed(ReleaseFeed)
        };
        using var http = new HttpClient(delivery);
        var service = new ComponentUpdateService(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
        var offer = (await service.CheckAsync()).ForVersions("0.3.0-dev.1", "").Single();
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => service.StageAsync(offer));
        Assert.AreEqual(6, delivery.Requests.Count);
        delivery.Redirects[cdn] = Releases + "download/v0.4.0/" + Asset + ".zip";
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => service.StageAsync(offer));
        Assert.AreEqual(cdn, delivery.Requests.Last());
        delivery.Redirects[cdn] = "https://untrusted.invalid/file.zip";
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => service.StageAsync(offer));
        Assert.AreEqual(cdn, delivery.Requests.Last());
        delivery.Redirects.Remove(cdn);
        delivery.Package = Encoding.UTF8.GetBytes("bad!");
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => service.StageAsync(offer));
        Assert.IsFalse(File.Exists(service.PackagePath(UpdateComponent.Launcher)));
    }

    [DataTestMethod]
    [DataRow("https://github.com/another/repo/releases/download/v0.3.0/Developer-win-x64.zip")]
#if DEVELOPER
    [DataRow(ReleaseTag + "Player-win-x64.zip")]
    [DataRow("game")]
#else
    [DataRow(ReleaseTag + "Developer-win-x64.zip")]
#endif
    [DataRow(Releases + "download/v0.3.1/Developer-win-x64.zip")]
    [DataRow("https://release-assets.githubusercontent.com/unpinned.zip")]
    [DataRow(ReleaseTag + "Developer-win-x64.zip?origin=mirror")]
    public async Task RejectsAValidSignatureForTheWrongPackageEvenFromCache(string invalid)
    {
        var bytes = Signed(invalid == "game" ? Feed.Replace(PlayerHeader, DeveloperHeader).Replace("https://assets.example.test/launcher.zip",
            Releases + "download/v0.3.1/Developer-win-x64.zip") : ReleaseFeed.Replace(Package, invalid));
        var releases = new ReleasesHandler { Catalog = bytes };
        using var client = new HttpClient(releases);
        var service = new ComponentUpdateService(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), client);
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => service.CheckAsync());
        Assert.IsNull(service.ReadCached());
        File.WriteAllBytes(Path.Combine(_root, ".updates", "catalog.signed"), bytes);
        Assert.ThrowsException<InvalidDataException>(() => service.ReadCached());
        CollectionAssert.AreEqual(new[] { Index }, releases.Requests);
    }

#if !DEVELOPER
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WrongPlatformCannotWithdrawOrReplaceCachedGamePolicy(bool includeGame)
    {
        var delivery = new Delivery { Document = Signed(PlayerHeader + GamePolicy) };
        using var client = new HttpClient(delivery);
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), client);
        Assert.AreEqual(7L, (await updates.CheckAsync()).Revision);
        string otherPlatform = Environment.Is64BitProcess ? "win-x86" : "win-x64";
        string game = includeGame ? GamePolicy[GamePolicy.IndexOf("[Game]", StringComparison.Ordinal)..] : "";
        delivery.Document = Signed(PlayerHeader + $"Platform = '{otherPlatform}'\nRevision = 8\n" + game);
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => updates.CheckAsync());
        Assert.AreEqual(7L, updates.ReadCached()!.Revision);
    }

    // Only player catalogs can apply a game hotfix or resume a Game installation.
    private string Pending => Path.Combine(_root, ".updates", "install.pending");

    private void PrepareInterruptedGame()
    {
        string game = Directory.CreateDirectory(Path.Combine(_root, "Game")).FullName;
        string cache = Directory.CreateDirectory(Path.Combine(_root, ".updates")).FullName;
        File.WriteAllText(Path.Combine(game, "version"), "[DTA]\nVersion=v0.4.2.01.Develop");
        File.WriteAllText(Path.Combine(game, "ra2md.ini"), "my preferences");
        File.WriteAllText(Path.Combine(game, "battle.mix"), "partially updated");
        string package = Path.Combine(cache, "Game.zip");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            using (var output = zip.CreateEntry("version").Open())
                output.Write(Encoding.ASCII.GetBytes("[DTA]\nVersion=v0.4.2.05.D"));
            using var content = zip.CreateEntry("battle.mix").Open();
            content.Write(Encoding.ASCII.GetBytes("complete"));
        }
        var data = File.ReadAllBytes(package);
        string sha = Convert.ToHexString(SHA256.HashData(data));
        File.WriteAllBytes(Path.Combine(cache, "catalog.signed"), Signed(Feed
            .Replace("Bytes = 3", $"Bytes = {data.Length}")
            .Replace("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", sha)));
        File.WriteAllText(Pending, "Game\n7\nv0.4.2.01.Develop\n" + sha);
    }

    [TestMethod]
    public async Task InterruptedInstallKeepsItsSignedPolicyAndPackageUntilResolved()
    {
        PrepareInterruptedGame();
        var delivery = new Delivery { Document = Signed(PlayerHeader + "Revision = 9") };
        using var http = new HttpClient(delivery);
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        var offer = updates.ReadPendingInstall()!;
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => updates.CheckAsync());
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => updates.StageAsync(offer));
        Assert.AreEqual(0, delivery.Requests);
        Assert.IsTrue(File.Exists(Pending));
    }

    [DataTestMethod]
    [DataRow("changed policy")]
    [DataRow("changed package")]
    [DataRow("wrong component")]
    [DataRow("wrong hash")]
    [DataRow("other version")]
    [DataRow("bad signature")]
    [DataRow("no record")]
    [DataRow("another permitted source")]
    [DataRow("missing package")]
    [DataRow("different offer")]
    [DataRow("record is directory")]
    public void RecoveryRefusesInvalidInputsAndDoesNotReplaceTheInstallation(string change)
    {
        PrepareInterruptedGame();
        using var http = new HttpClient(new Delivery());
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        var confirmed = updates.ReadPendingInstall()!;
        switch (change)
        {
            case "changed policy": File.WriteAllText(Pending, File.ReadAllText(Pending).Replace("\n7\n", "\n2\n")); break;
            case "changed package":
                string path = updates.PackagePath(UpdateComponent.Game);
                var bytes = File.ReadAllBytes(path);
                bytes[^1] ^= 1;
                File.WriteAllBytes(path, bytes);
                break;
            case "wrong component": File.WriteAllText(Pending, File.ReadAllText(Pending).Replace("Game", "../Game")); break;
            case "wrong hash": File.AppendAllText(Pending, "A"); break;
            case "other version": File.WriteAllText(Path.Combine(_root, "Game", "version"), "[DTA]\nVersion=else"); break;
            case "bad signature": File.AppendAllText(Path.Combine(_root, ".updates", "catalog.signed"), "\n"); break;
            case "no record": File.Delete(Pending); break;
            case "another permitted source":
                string catalog = Path.Combine(_root, ".updates", "catalog.signed");
                string policy = File.ReadAllText(catalog).Split('\n', 2)[1];
                File.WriteAllBytes(catalog, Signed(policy.Replace("'v0.4.2.01.Develop'", "'v0.4.2.01.Develop','other'")));
                File.WriteAllText(Path.Combine(_root, "Game", "version"), "[DTA]\nVersion=other");
                break;
            case "missing package": File.Delete(updates.PackagePath(UpdateComponent.Game)); break;
            case "different offer": confirmed = confirmed with { Version = "another" }; break;
            case "record is directory": File.Delete(Pending); Directory.CreateDirectory(Pending); break;
        }
        var error = Assert.ThrowsException<InvalidDataException>(() => updates.ResumeInterruptedInstall(confirmed));
        if (change is "changed package" or "missing package") StringAssert.Contains(error.Message, "完整安装包");
        Assert.AreEqual("partially updated", File.ReadAllText(Path.Combine(_root, "Game", "battle.mix")));
        Assert.AreEqual(change != "no record", ComponentUpdateService.HasInstallRecord(_root));
        Assert.AreEqual(change != "missing package", File.Exists(updates.PackagePath(UpdateComponent.Game)));
    }

    [TestMethod]
    public void InterruptedInstallReplaysOnlyTheVerifiedCacheAndLeavesSettingsAlone()
    {
        PrepareInterruptedGame();
        var keep = new[] { ".update-old/backup/battle.mix", "Game/Maps/Custom/island.map",
            "Game/Saved Games/Last.SAV", "Game/Maps/Custom/island.intel.toml", "Cylearun.Core.dll" };
        foreach (var relative in keep)
        {
            var path = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "keep");
        }
        using var http = new HttpClient(new Delivery());
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        Assert.AreEqual(UpdateComponent.Game, updates.ReadPendingInstall()!.Component);
        using (updates.OpenSession())
            Assert.ThrowsException<IOException>(() => updates.ResumeInterruptedInstall());
        updates.ResumeInterruptedInstall();
        Assert.AreEqual("v0.4.2.05.D", updates.ReadInstalled().Game);
        Assert.AreEqual("complete", File.ReadAllText(Path.Combine(_root, "Game", "battle.mix")));
        Assert.AreEqual("my preferences", File.ReadAllText(Path.Combine(_root, "Game", "ra2md.ini")));
        Assert.IsNull(updates.ReadPendingInstall());
        Assert.IsFalse(File.Exists(Pending));
        Assert.IsFalse(File.Exists(updates.PackagePath(UpdateComponent.Game)));
        foreach (var relative in keep) Assert.AreEqual("keep", File.ReadAllText(Path.Combine(_root, relative)));
    }

    private sealed class Delivery : HttpMessageHandler
    {
        public byte[] Document { get; set; } = Array.Empty<byte>();
        public byte[] Package { get; set; } = new byte[] { 97, 98, 99 };
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(request.RequestUri == Channel ? Document : Package)
            });
        }
    }

    [TestMethod]
    public void InstallCachedRequiresTheExpectedRevisionAndFinishesWithoutARecord()
    {
        PrepareInterruptedGame();
        using var http = new HttpClient(new Delivery());
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        Assert.ThrowsException<InvalidDataException>(() => updates.InstallCached(UpdateComponent.Game, 7));
        File.Delete(Pending);
        Assert.ThrowsException<InvalidDataException>(() => updates.InstallCached(UpdateComponent.Game, 6));
        Assert.IsFalse(File.Exists(Pending));
        updates.InstallCached(UpdateComponent.Game, 7);
        Assert.AreEqual("v0.4.2.05.D", updates.ReadInstalled().Game);
        Assert.IsFalse(File.Exists(Pending));
        Assert.IsFalse(File.Exists(updates.PackagePath(UpdateComponent.Game)));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InstallCachedKeepsThePreviousInterruptionAfterRollbackButClearsAFreshAttempt(bool interrupted)
    {
        if (!OperatingSystem.IsWindows()) return;
        PrepareInterruptedGame();
        if (!interrupted) File.Delete(Pending);
        using var http = new HttpClient(new Delivery());
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        var marker = Path.Combine(_root, "Game", "version");
        var path = Path.Combine(_root, "Game", "battle.mix");
        using (File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Assert.ThrowsException<InvalidDataException>(() =>
            {
                if (interrupted) updates.ResumeInterruptedInstall();
                else updates.InstallCached(UpdateComponent.Game, 7);
            });
            StringAssert.Contains(error.Message, "已撤销");
        }
        Assert.AreEqual("partially updated", File.ReadAllText(path));
        Assert.AreEqual("v0.4.2.01.Develop", updates.ReadInstalled().Game);
        Assert.AreEqual(interrupted, File.Exists(Pending));
        Assert.IsTrue(File.Exists(updates.PackagePath(UpdateComponent.Game)));
    }

    [TestMethod]
    public void AfterTheVersionCommitRecoveryOnlyVerifiesAndNeverOverwritesLaterEdits()
    {
        PrepareInterruptedGame();
        using var http = new HttpClient(new Delivery());
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        var file = Path.Combine(_root, "Game", "battle.mix");
        File.WriteAllText(Path.Combine(_root, "Game", "version"), "[DTA]\nVersion=v0.4.2.05.D");
        File.WriteAllText(file, "my newer content");
        Assert.ThrowsException<InvalidDataException>(() => updates.ResumeInterruptedInstall());
        Assert.AreEqual("my newer content", File.ReadAllText(file));
        Assert.IsTrue(File.Exists(Pending));
        File.WriteAllText(file, "complete");
        var stamp = File.GetLastWriteTimeUtc(file);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try { updates.ResumeInterruptedInstall(); }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
        Assert.IsFalse(File.Exists(Pending));
        Assert.AreEqual(stamp, File.GetLastWriteTimeUtc(file));
    }

    [TestMethod]
    public async Task LastVerifiedPolicySurvivesAnOfflineRestartAndRejectsOlderRevisions()
    {
        var delivery = new Delivery { Document = Signed(Feed) };
        using var client = new HttpClient(delivery);
        var source = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), client);
        Assert.IsNull(source.ReadCached());
        Assert.AreEqual(7L, (await source.CheckAsync()).Revision);
        delivery.Document = Signed(Feed.Replace("Revision = 7", "Revision = 6"));
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => source.CheckAsync());
        delivery.Document = Signed(PlayerHeader + "Revision = 7");
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => source.CheckAsync());
        delivery.Document = new byte[] { 0, 0, 1 };
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => source.CheckAsync());
        var restarted = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), client);
        Assert.IsTrue(restarted.ReadCached()!.ForVersions("0.3.1", "v0.4.2.01.Develop").Single().Required);
        delivery.Document = Signed(PlayerHeader + "Revision = 8");
        Assert.AreEqual(0, (await restarted.CheckAsync()).ForVersions("0.3.1", "v0.4.2.01.Develop").Count);
    }

    [TestMethod]
    public async Task StagingPublishesOnlyTheSignedBytesAndRejectsAnObsoleteDownload()
    {
        var delivery = new Delivery { Document = Signed(Feed) };
        using var client = new HttpClient(delivery);
        var source = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), client);
        var item = (await source.CheckAsync()).ForVersions("0.3.1", "v0.4.2.01.Develop").Single();
        foreach (var bad in new[] { new byte[] { 97, 98 }, new byte[] { 97, 98, 100 }, new byte[] { 97, 98, 99, 100 } })
        {
            delivery.Package = bad;
            await Assert.ThrowsExceptionAsync<InvalidDataException>(() => source.StageAsync(item));
            Assert.AreEqual(0, Directory.GetFiles(_root, "*.zip", SearchOption.AllDirectories).Length);
        }
        delivery.Package = new byte[] { 97, 98, 99 };
        string path = await source.StageAsync(item);
        CollectionAssert.AreEqual(new byte[] { 97, 98, 99 }, File.ReadAllBytes(path));
        delivery.Document = Signed(PlayerHeader + "Revision = 8");
        await source.CheckAsync();
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => source.StageAsync(item));
        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "Game")));
    }

#endif

    [TestMethod]
    public void BundledVersionsReadDtaSuffixAndUseOnlyTheLocalLauncherAssembly()
    {
        var game = Directory.CreateDirectory(Path.Combine(_root, "Game"));
        File.WriteAllText(Path.Combine(game.FullName, "version"), "[DTA]\nVersion=v0.4.2.01.Develop\n[FileVersions]\nVersion=fake");
        File.Copy(typeof(ComponentUpdateTests).Assembly.Location, Path.Combine(_root, "Cylearun.Launcher.dll"));
        var versions = InstalledVersions.Read(_root);
        Assert.AreEqual("v0.4.2.01.Develop", versions.Game);
        Assert.AreEqual("1.0.0", versions.Launcher);
        File.Delete(Path.Combine(game.FullName, "version"));
        Assert.AreEqual("", InstalledVersions.Read(_root).Game);
    }

    private ComponentUpdate PrepareLauncherCache(ComponentUpdateService updates, bool interrupted)
    {
        string cache = Directory.CreateDirectory(Path.Combine(_root, ".updates")).FullName;
        File.Copy(typeof(ComponentUpdateTests).Assembly.Location, Path.Combine(_root, "Cylearun.Launcher.dll"));
        File.WriteAllBytes(Path.Combine(cache, "catalog.signed"), Signed(EditionFeed
            .Replace("'0.3.0'", "'1.0.0'").Replace("'0.3.1'", "'1.0.1'")));
        File.WriteAllText(Path.Combine(cache, "Launcher.zip"), "abcd");
        if (interrupted) File.WriteAllText(Path.Combine(cache, "install.pending"),
            "Launcher\n7\n1.0.0\n88d4266fd4e6338d13b845fcf289579d209c897823b9217da3e161936f031589");
        return updates.ReadCached()!.ForVersions("1.0.0", "").Single();
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ShadowUpdaterCopiesItsRuntimeAndPassesTheCallingProcessId(bool interrupted)
    {
        using var http = new HttpClient();
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        var offer = PrepareLauncherCache(updates, interrupted);
        string runner = Directory.CreateDirectory(Path.Combine(_root, ".updates", "runner")).FullName;
        File.WriteAllText(Path.Combine(runner, "stale.dll"), "obsolete");
        File.WriteAllText(Path.Combine(_root, "Cylearun.Updater.deps.json"), @"{
            ""runtimeTarget"": { ""name"": ""win-x64"" }, ""targets"": { ""win-x64"": {
              ""app/1.0.0"": { ""runtime"": { ""lib/net6.0/Tomlyn.dll"": {}, ""PresentationCore.dll"": {} },
                              ""native"": { ""coreclr.dll"": {}, ""hostfxr.dll"": {} } }
            } } }");
        var files = new[] { "Cylearun.Updater.exe", "Cylearun.Updater.dll", "Cylearun.Updater.runtimeconfig.json",
            "Cylearun.Core.dll", "Tomlyn.dll", "PresentationCore.dll", "coreclr.dll", "hostfxr.dll" };
        foreach (string name in files.Append("unrelated.dll").Append("Cylearun.Support.exe").Append("settings.toml"))
            File.WriteAllText(Path.Combine(_root, name), "client");

        using var session = updates.OpenSession();
        var start = updates.PrepareUpdater(offer, interrupted ? null : 7);

        Assert.AreEqual(Path.Combine(runner, "Cylearun.Updater.exe"), start.FileName);
        Assert.AreEqual(runner, start.WorkingDirectory);
        Assert.IsFalse(start.UseShellExecute);
        CollectionAssert.AreEqual(new[] { interrupted ? "--resume" : "--install", Environment.ProcessId.ToString(),
            "Launcher", interrupted ? "88d4266fd4e6338d13b845fcf289579d209c897823b9217da3e161936f031589" : "7" },
            start.ArgumentList.ToArray());
        CollectionAssert.AreEquivalent(files.Append("Cylearun.Updater.deps.json").ToArray(),
            Directory.GetFiles(runner).Select(Path.GetFileName).ToArray());
        foreach (string name in files)
        {
            File.Delete(Path.Combine(_root, name));
            Assert.AreEqual("client", File.ReadAllText(Path.Combine(runner, name)));
        }
    }

    [DataTestMethod]
    [DataRow("idle")]
    [DataRow("pending")]
    [DataRow("running")]
    public void CleanupReclaimsOnlyIdleShadowRuntimes(string state)
    {
        using var http = new HttpClient();
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        PrepareLauncherCache(updates, interrupted: state == "pending");
        string runner = Directory.CreateDirectory(Path.Combine(_root, ".updates", "runner")).FullName;
        string exe = Path.Combine(runner, "Cylearun.Updater.exe");
        File.WriteAllText(exe, "old");
        File.WriteAllText(Path.Combine(runner, "hostfxr.dll"), "host");
        using var active = state == "running" ? File.Open(exe, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        updates.CleanupIdleUpdater();
        if (state == "idle") Assert.IsFalse(Directory.Exists(runner));
        else
        {
            Assert.AreEqual("old", File.ReadAllText(exe));
            Assert.AreEqual("host", File.ReadAllText(Path.Combine(runner, "hostfxr.dll")));
        }
    }

    [TestMethod]
    public void APartiallyReplacedRootCannotDestroyTheLastCompleteRecoveryCopy()
    {
        using var http = new HttpClient();
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        var offer = PrepareLauncherCache(updates, interrupted: true);
        string manifest = Path.Combine(_root, "Cylearun.Updater.deps.json");
        File.WriteAllText(manifest, @"{""runtimeTarget"":{""name"":""test""},""targets"":{""test"":{}}}");
        foreach (string name in new[] { "Cylearun.Updater.exe", "Cylearun.Updater.dll", "Cylearun.Core.dll", "Cylearun.Updater.runtimeconfig.json" })
            File.WriteAllText(Path.Combine(_root, name), "old");
        var first = updates.PrepareUpdater(offer);
        File.WriteAllText(manifest, @"{""runtimeTarget"":{""name"":""test""},""targets"":{""test"":{
            ""app/2"":{ ""runtime"":{ ""new.dll"":{} } } }}}");
        File.WriteAllText(Path.Combine(_root, "Cylearun.Updater.exe"), "new");
        Assert.ThrowsException<FileNotFoundException>(() => updates.PrepareUpdater(offer));
        Assert.AreEqual("old", File.ReadAllText(first.FileName));
        Assert.IsFalse(File.ReadAllText(Path.Combine(first.WorkingDirectory, "Cylearun.Updater.deps.json")).Contains("new.dll"));
        File.WriteAllText(Path.Combine(_root, "new.dll"), "new");
        var second = updates.PrepareUpdater(offer);
        Assert.AreEqual("new", File.ReadAllText(second.FileName));
        Assert.AreEqual("new", File.ReadAllText(Path.Combine(second.WorkingDirectory, "new.dll")));
    }

    [DataTestMethod]
    [DataRow("hash")]
    [DataRow("signature")]
    [DataRow("revision")]
    [DataRow("pending")]
    public void ShadowUpdaterVerifiesTheSelectedPackageBeforeTouchingTheRunner(string fault)
    {
        using var http = new HttpClient();
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        var offer = PrepareLauncherCache(updates, interrupted: false);
        string cache = Path.Combine(_root, ".updates");
        string runner = Directory.CreateDirectory(Path.Combine(cache, "runner")).FullName;
        string sentinel = Path.Combine(runner, "stale.dll");
        File.WriteAllText(sentinel, "keep");
        if (fault == "hash") File.WriteAllText(Path.Combine(cache, "Launcher.zip"), "abce");
        if (fault == "signature") File.AppendAllText(Path.Combine(cache, "catalog.signed"), " ");
        Assert.ThrowsException<InvalidDataException>(() =>
            updates.PrepareUpdater(offer, fault == "pending" ? null : fault == "revision" ? 8 : 7));
        Assert.AreEqual("keep", File.ReadAllText(sentinel));
    }

    [DataTestMethod]
    [DataRow(".updates")]
    [DataRow(".updates/runner")]
    [DataRow("Client")]
    public void ShadowUpdaterRefusesJunctionsBeforeWritingToTheClient(string relative)
    {
        using var http = new HttpClient();
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), http);
        var offer = PrepareLauncherCache(updates, interrupted: true);
        string target = Path.Combine(_root, "private");
        string link = Path.Combine(_root, relative);
        if (relative == ".updates") Directory.Move(link, target);
        else Directory.CreateDirectory(target);
        string sentinel = Path.Combine(target, "old.dll");
        File.WriteAllText(sentinel, "keep");
        if (OperatingSystem.IsWindows())
        {
            using var command = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                $"/d /c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true })!;
            command.WaitForExit();
            Assert.AreEqual(0, command.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, target);
        try
        {
            if (relative == "Client") updates = new ComponentUpdateService(link, Channel, _key.ExportSubjectPublicKeyInfo(), http);
            Assert.ThrowsException<InvalidDataException>(() => updates.PrepareUpdater(offer));
            Assert.AreEqual("keep", File.ReadAllText(sentinel));
            Assert.IsFalse(Directory.Exists(Path.Combine(target, ".updates")));
        }
        finally { Directory.Delete(link); }
    }

    [TestMethod]
    public void VerifiedDistributionCanOnlyApplyBetweenLauncherSessions()
    {
        Directory.CreateDirectory(_root);
        var updates = new ComponentUpdateService(_root, Channel, _key.ExportSubjectPublicKeyInfo(), new HttpClient());
        using (var playing = updates.OpenSession())
        {
            using var another = updates.OpenSession();
            Assert.ThrowsException<IOException>(() => updates.OpenSession(installing: true));
        }
        using var applying = updates.OpenSession(installing: true);
        Assert.ThrowsException<IOException>(() => updates.OpenSession());
    }

    [TestMethod]
    public void RejectsAFeedForADifferentArchitecture()
    {
        var data = Signed(EditionFeed.Replace("win-x64", "win-arm32").Replace("win-x86", "win-arm32"));
        Assert.ThrowsException<InvalidDataException>(() => UpdateCatalog.Verify(data, _key.ExportSubjectPublicKeyInfo()));
    }

    private readonly RSA _key = RSA.Create(2048);
    [TestCleanup]
    public void Cleanup()
    {
        _key.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private byte[] Signed(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var signature = _key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return Encoding.UTF8.GetBytes(Convert.ToBase64String(signature) + "\n" + text);
    }

    [TestMethod]
    public void LauncherReleaseTagsMatchInstalledNumbersWithoutRewritingGameVersions()
    {
        var catalog = UpdateCatalog.Verify(Signed(EditionFeed.Replace("'0.3.0'", "'v0.3.0'")
            .Replace("Required = false", "Required = true")), _key.ExportSubjectPublicKeyInfo());
        var update = catalog.ForVersions("0.3.0", "0.4.2.01.Develop").Single();
        Assert.AreEqual(UpdateComponent.Launcher, update.Component);
        Assert.IsTrue(update.Required);
    }

#if !DEVELOPER
    [TestMethod]
    public void GameHotfixCanBeRequiredWhileLauncherUpgradeCanWait()
    {
        var catalog = UpdateCatalog.Verify(Signed(Feed), _key.ExportSubjectPublicKeyInfo());
        var changes = catalog.ForVersions("0.3.0", "v0.4.2.01.Develop");
        Assert.AreEqual(7L, catalog.Revision);
        Assert.AreEqual(2, changes.Count);
        var hotfix = changes.Single(x => x.Component == UpdateComponent.Game);
        Assert.AreEqual("v0.4.2.05.D", hotfix.Version);
        Assert.IsTrue(hotfix.Required);
        Assert.IsFalse(changes.Single(x => x.Component == UpdateComponent.Launcher).Required);
        Assert.AreEqual(0, catalog.ForVersions("0.3.1", "v0.4.2.05.D").Count);
        Assert.AreEqual(0, catalog.ForVersions("0.3.2", "unidentified").Count);
    }
#endif
}
