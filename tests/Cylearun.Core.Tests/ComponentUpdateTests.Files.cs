using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

public partial class ComponentUpdateTests
{
    private sealed class FileServer : HttpMessageHandler
    {
        public byte[] Catalog = Array.Empty<byte>();
        public List<string> Ranges { get; } = new();
        public Func<long, long, HttpResponseMessage> Payload = (_, _) => throw new InvalidOperationException();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.OriginalString == Index)
                return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Catalog) });
            Ranges.Add(request.Headers.Range?.ToString() ?? "full");
            var range = request.Headers.Range?.Ranges.Single();
            return Task.FromResult(Payload(range?.From ?? -1, range?.To ?? -1));
        }

        public static HttpResponseMessage Part(long from, long to, byte[] bytes, long length = 128) =>
            new(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(bytes) { Headers = { ContentRange = new ContentRangeHeaderValue(from, to, length) } }
            };
    }

    private const string Abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
    private const string Abcd = "88d4266fd4e6338d13b845fcf289579d209c897823b9217da3e161936f031589";
    private static string FileLine(string name, string fields) =>
        "\n# CYFILE1 " + fields + " " + Convert.ToBase64String(Encoding.UTF8.GetBytes(name));
    private static string IndexedFeed => ReleaseFeed.Replace("Bytes = 4", "Bytes = 128") +
        FileLine("runtime.dll", $"30 3 0 3 {Abc}") +
        FileLine("Cylearun.Launcher.dll", $"88 4 0 4 {Abcd}");

    [DataTestMethod]
    [DataRow("runtime.dll", "96 3 0 3")]
    [DataRow("userdata/settings.toml", "96 3 0 3")]
    [DataRow("../Core.dll", "96 3 0 3")]
    [DataRow("other.dll", "90 3 0 3")]
    [DataRow("other.dll", "126 3 0 3")]
    [DataRow("other.dll", "96 3 9 3")]
    [DataRow("other.dll", "96 3 0 2")]
    [DataRow("other.dll", "96 0 0 0")]
    public void RejectsAmbiguousOrInvalidSignedRangesBeforeCaching(string path, string fields)
    {
        const string empty = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        string feed = IndexedFeed + FileLine(path, fields + " " + Abc);
        if (fields == "96 0 0 0") feed += FileLine("empty.txt", "96 0 0 0 " + empty);
        Assert.ThrowsException<InvalidDataException>(() => UpdateCatalog.Verify(Signed(feed), _key.ExportSubjectPublicKeyInfo()));
    }

    [TestMethod]
    public async Task LaterRangeIgnoredReusesOneValidatedFullResponse()
    {
        var server = new FileServer
        {
            Catalog = Signed(ReleaseFeed + FileLine("runtime.dll", $"0 3 0 3 {Abc}") +
                FileLine("other.dll", "3 1 0 1 18ac3e7343f016890c510e93f935261169d9e3f565436429830faf0934f4f8e4")),
            Payload = (start, _) => start == 0
                ? FileServer.Part(0, 2, Encoding.ASCII.GetBytes("abc"), 4)
                : new HttpResponseMessage { Content = new ByteArrayContent(Encoding.ASCII.GetBytes("abcd")) }
        };
        using var http = new HttpClient(server);
        var service = new ComponentUpdateService(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
        var offer = (await service.CheckAsync()).ForVersions("0.3.0-dev.1", "").Single();
        string package = await service.StageAsync(offer);
        CollectionAssert.AreEqual(new[] { "bytes=0-2", "bytes=3-3" }, server.Ranges);
        Assert.AreEqual("abcd", File.ReadAllText(package));
        Assert.AreEqual(0, Directory.GetFiles(_root, "*.part", SearchOption.AllDirectories).Length);
    }

    [TestMethod]
    public async Task BadRangeAndDamagedDeflateAreRejectedThenOnlyThisFileIsRetried()
    {
        // A raw DEFLATE stream for "abc", independently encoded with a fixed Huffman block.
        byte[] compressed = { 0x4b, 0x4c, 0x4a, 0x06, 0x00 };
        string feed = ReleaseFeed.Replace("Bytes = 4", "Bytes = 128") +
            FileLine("runtime.dll", $"37 5 8 3 {Abc}");
        var server = new FileServer { Catalog = Signed(feed) };
        using var http = new HttpClient(server);
        var service = new ComponentUpdateService(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
        var offer = (await service.CheckAsync()).ForVersions("0.3.0-dev.1", "").Single();
        var target = Path.Combine(_root, "runtime.dll");
        File.WriteAllText(target, "bad");
        server.Payload = (_, _) => FileServer.Part(38, 42, compressed);
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => service.StageAsync(offer));
        server.Payload = (_, _) => FileServer.Part(37, 41, compressed, 129);
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => service.StageAsync(offer));
        server.Payload = (_, _) => FileServer.Part(37, 41, new byte[] { 0x4b, 0x4c, 0x4a, 0x02, 0x00 });
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => service.StageAsync(offer));
        server.Payload = (_, _) => FileServer.Part(37, 41, compressed);
        await service.StageAsync(offer);
        CollectionAssert.AreEqual(Enumerable.Repeat("bytes=37-41", 4).ToArray(), server.Ranges);
        Assert.AreEqual("bad", File.ReadAllText(target));
    }

    [TestMethod]
    public async Task SupersededTransferLeavesNoOrphanedPartsWhenAnotherWindowChecks()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "runtime.dll"), "abc");
        var server = new FileServer { Catalog = Signed(IndexedFeed) };
        using var http = new HttpClient(server);
        ComponentUpdateService Open() => new(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
        var service = Open();
        var offer = (await service.CheckAsync()).ForVersions("0.3.0-dev.1", "").Single();
        server.Catalog = Signed(IndexedFeed.Replace("Revision = 1", "Revision = 2").Replace("88d426", "11d426"));
        server.Payload = (_, _) =>
        {
            Open().CheckAsync().GetAwaiter().GetResult();
            return FileServer.Part(88, 91, Encoding.ASCII.GetBytes("abcd"));
        };
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => service.StageAsync(offer));
        Assert.AreEqual(2L, service.ReadCached()!.Revision);
        Assert.AreEqual(0, Directory.GetFiles(_root, "*.part", SearchOption.AllDirectories).Length);
    }

    [TestMethod]
    public async Task NewSignedReleaseRetiresOnlyObsoleteDownloadParts()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "runtime.dll"), "abc");
        var server = new FileServer { Catalog = Signed(IndexedFeed),
            Payload = (_, _) => FileServer.Part(88, 91, Encoding.ASCII.GetBytes("a")) };
        using var http = new HttpClient(server);
        var service = new ComponentUpdateService(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
        var offer = (await service.CheckAsync()).ForVersions("0.3.0-dev.1", "").Single();
        await Assert.ThrowsExceptionAsync<EndOfStreamException>(() => service.StageAsync(offer));
        var part = Directory.GetFiles(_root, "*.part", SearchOption.AllDirectories).Single();
        var other = Path.Combine(Path.GetDirectoryName(part)!, "notes.txt");
        File.WriteAllText(other, "keep");
        server.Catalog = Signed(IndexedFeed.Replace("Revision = 1", "Revision = 2"));
        await service.CheckAsync();
        Assert.IsTrue(File.Exists(part));
        server.Catalog = Signed(IndexedFeed.Replace("Revision = 1", "Revision = 3").Replace("88d426", "11d426"));
        await service.CheckAsync();
        Assert.IsFalse(File.Exists(part));
        Assert.AreEqual("keep", File.ReadAllText(other));
    }

    [TestMethod]
    public async Task EmptyFileRepairsDamagedPartWithoutAnyRequest()
    {
        const string empty = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
        var server = new FileServer { Catalog = Signed(ReleaseFeed + FileLine("empty.txt", "1 0 0 0 " + empty)) };
        using var http = new HttpClient(server);
        var service = new ComponentUpdateService(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
        var offer = (await service.CheckAsync()).ForVersions("0.3.0-dev.1", "").Single();
        var marker = await service.StageAsync(offer);
        string part = Directory.GetFiles(Path.GetDirectoryName(marker)!, "*.part").Single();
        File.WriteAllText(part, "damaged");
        await service.StageAsync(offer);
        Assert.AreEqual(0L, new FileInfo(part).Length);
        Assert.AreEqual(0, server.Ranges.Count);
    }

    [TestMethod]
    public async Task IndexedUpdateSkipsMatchingRuntimeAndResumesTruncatedFileAcrossRestarts()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "runtime.dll"), "abc");
        var server = new FileServer { Catalog = Signed(IndexedFeed) };
        using var http = new HttpClient(server);
        ComponentUpdateService Open() => new(_root, new Uri(Index), _key.ExportSubjectPublicKeyInfo(), http);
        var service = Open();
        var offer = (await service.CheckAsync()).ForVersions("0.3.0-dev.1", "").Single();
        server.Payload = (_, _) => FileServer.Part(88, 91, Encoding.ASCII.GetBytes("ab"));
        await Assert.ThrowsExceptionAsync<EndOfStreamException>(() => service.StageAsync(offer));
        server.Payload = (_, _) => FileServer.Part(90, 91, Encoding.ASCII.GetBytes("cd"));
        await Open().StageAsync(offer);
        await Open().StageAsync(offer);
        CollectionAssert.AreEqual(new[] { "bytes=88-91", "bytes=90-91" }, server.Ranges);
        Assert.IsFalse(File.Exists(Path.Combine(_root, "Cylearun.Launcher.dll")));
        Assert.IsFalse(File.Exists(service.PackagePath(UpdateComponent.Launcher)));
    }
}
