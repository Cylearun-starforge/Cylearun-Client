using System.Net;
using System.Net.Sockets;
using Cylearun.Core.Net.CnCNet;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class CnCNetNetworkProfileTests
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "cncnet-" + Guid.NewGuid().ToString("N"));
    private string ConfigPath => Path.Combine(folder, "cncnet.toml");

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    [TestMethod]
    public void AbsentFilePreservesThePublicNetworkWithoutCredentials()
    {
        var network = CnCNetNetworkProfile.Load(ConfigPath);
        Assert.IsTrue(network.IsDefault);
        Assert.IsNull(network.IrcHost);
        Assert.IsNull(network.Account);
        Assert.IsFalse(File.Exists(ConfigPath));
    }

    private CnCNetNetworkProfile Load(string config)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(ConfigPath, config);
        return CnCNetNetworkProfile.Load(ConfigPath);
    }

    [TestMethod]
    public void UnreadableConfigNeverSelectsThePublicNetwork()
    {
        Directory.CreateDirectory(ConfigPath);
        Assert.ThrowsException<InvalidDataException>(() => CnCNetNetworkProfile.Load(ConfigPath));
    }

    [TestMethod]
    public void MalformedUtf8CannotSilentlyChangeTheConfiguredAccount()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(ConfigPath, Irc + Tunnel + "account = 'Alice", System.Text.Encoding.UTF8);
        using (var file = File.Open(ConfigPath, FileMode.Append))
        {
            file.WriteByte(0xff);
            file.WriteByte((byte)'\'');
        }
        Assert.ThrowsException<InvalidDataException>(() => CnCNetNetworkProfile.Load(ConfigPath));
    }

    [TestMethod]
    public void PrivateTlsProfileBindsTheAccountToOneIrcEndpoint()
    {
        var network = Load("irc = 'ircs://irc.example.org:6697'\naccount = 'Alice'\n" +
            "master_list = 'https://directory.example.org/relays'");
        Assert.IsFalse(network.IsDefault);
        Assert.AreEqual("irc.example.org", network.IrcHost);
        Assert.AreEqual(6697, network.IrcPort);
        Assert.IsTrue(network.UseTls);
        Assert.AreEqual("Alice", network.Account);
    }

    private const string Irc = "irc = 'ircs://irc.example.org:6697'\n";
    private const string Master = "master_list = 'https://directory.example.org/relays'\n";
    private const string Tunnel = "tunnel = '127.0.0.1:50001'\n";

    [TestMethod]
    public void ReadOnlyInstallationCanProvideTheNetworkWhenSettingsAreStoredElsewhere()
    {
        var install = Path.Combine(folder, "install");
        var bundled = Directory.CreateDirectory(Path.Combine(install, "userdata"));
        var settings = new SettingsService(Path.Combine(folder, "settings.toml"), install);
        File.WriteAllText(Path.Combine(bundled.FullName, "cncnet.toml"), Irc + Tunnel);
        Assert.AreEqual("irc.example.org", settings.LoadNetworkProfile().IrcHost);
        File.WriteAllText(ConfigPath, "irc = 'ircs://another.example.org:6697'\n" + Tunnel);
        Assert.AreEqual("another.example.org", settings.LoadNetworkProfile().IrcHost);
        File.WriteAllText(ConfigPath, "typo = 'invalid'");
        Assert.ThrowsException<InvalidDataException>(() => settings.LoadNetworkProfile());
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("# No endpoints here")]
    [DataRow(Irc)]
    [DataRow(Master)]
    [DataRow(Tunnel)]
    [DataRow(Irc + Master + Tunnel)]
    [DataRow(Irc + Master + Irc)]
    [DataRow(Irc + Master + "account = 12")]
    [DataRow(Irc + Master + "password = 'sensitive'")]
    [DataRow(Irc + Tunnel + "[auth]\ntoken = 'sensitive'")]
    [DataRow(Irc + Tunnel + "account = 'sensitive")]
    [DataRow(Irc + Tunnel + "account = 'a b'")]
    [DataRow(Irc + Tunnel + "account = \"sensitive\\r\\n\"")]
    [DataRow("irc = 'irc://irc.example.org:6667'\naccount = 'Alice'\n" + Master)]
    [DataRow("irc = 'ircs://IRC.GAMESURGE.NET.:6697'\naccount = 'Alice'\n" + Master)]
    [DataRow("irc = 'ircs://irc.cncnet.org:6697'\naccount = 'Alice'\n" + Tunnel)]
    [DataRow("irc = 'https://irc.example.org:443'\n" + Tunnel)]
    [DataRow("irc = 'ircs://irc.example.org'\n" + Tunnel)]
    [DataRow("irc = 'ircs://:6697'\n" + Tunnel)]
    [DataRow("irc = 'ircs://guest:sensitive@irc.example.org:6697'\n" + Tunnel)]
    [DataRow("irc = 'ircs://irc.example.org:6697/channel'\n" + Tunnel)]
    [DataRow("irc = 'ircs://irc.example.org:6697?pass=sensitive'\n" + Tunnel)]
    [DataRow("irc = 'irc://localhost:0'\n" + Master)]
    [DataRow("irc = 'irc://localhost:65536'\n" + Master)]
    [DataRow(Irc + "tunnel = 'udp://localhost:50001'")]
    [DataRow(Irc + "tunnel = '127.0.0.1'")]
    [DataRow(Irc + "tunnel = '127.0.0.1:0'")]
    [DataRow(Irc + "tunnel = '127.0.0.1:65536'")]
    [DataRow(Irc + "tunnel = '127.0.0.1:+123'")]
    [DataRow(Irc + "tunnel = '256.0.0.1:50001'")]
    [DataRow(Irc + "tunnel = 'foo..bar:50001'")]
    [DataRow(Irc + "tunnel = 'bad host:50001'")]
    [DataRow(Irc + "master_list = 'http://directory.example.org/relays'")]
    [DataRow(Irc + "master_list = 'https://alice:sensitive@directory.example.org/'")]
    [DataRow(Irc + "master_list = 'https://directory.example.org/?key=sensitive'")]
    [DataRow(Irc + "master_list = 'https://directory.example.org/#sensitive'")]
    [DataRow(Irc + "master_list = 'https://directory.example.org:/list'")]
    [DataRow(Irc + "master_list = 'https://directory.example.org:0/list'")]
    [DataRow(Irc + "master_list = 'https://999.0.0.1/list'")]
    [DataRow(Irc + "master_list = 'https://:443/list'")]
    public void InvalidOrAmbiguousConfigStopsWithoutDisclosingItsContents(string text)
    {
        var error = Assert.ThrowsException<InvalidDataException>(() => Load(text));
        Assert.IsFalse(error.ToString().Contains("sensitive"));
        Assert.IsNull(error.InnerException);
    }

    private sealed class DirectoryHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();
        public string? Response { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            if (Response == null) throw new HttpRequestException("Offline");
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Response) });
        }
    }

    private const string LocalRelay = "127.0.0.1:50001;Test;XX;Private;0;0;200;0;0;0;3;0";

    [TestMethod]
    public async Task DirectoryRequestsUseOnlyTheConfiguredHttpsUrl()
    {
        var directory = new DirectoryHandler { Response = LocalRelay };
        using var http = new HttpClient(directory);
        var service = new CnCNetTunnelService(http, Load(Irc + Master));
        var relays = await service.FetchAndPingTunnelsAsync(maxPingCount: 0);
        Assert.AreEqual("127.0.0.1:50001", relays.Single().EndpointKey);
        CollectionAssert.AreEqual(new[] { "https://directory.example.org/relays" }, directory.Requests);
    }

    [TestMethod]
    public async Task GuestWithFixedV3RelayProbesUdpWithoutDirectoryRequestsOrCache()
    {
        using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = relay.Client.LocalEndPoint!;
        var network = Load($"irc = 'irc://localhost:6667'\ntunnel = '{endpoint}'");
        Assert.AreEqual("localhost", network.IrcHost);
        Assert.AreEqual(6667, network.IrcPort);
        Assert.IsFalse(network.UseTls);
        Assert.IsNull(network.Account);

        var directory = new DirectoryHandler();
        using var http = new HttpClient(directory);
        using var timeout = new CancellationTokenSource(5000);
        var cache = Path.Combine(folder, "tunnels.txt");
        var service = new CnCNetTunnelService(http, network);
        var refresh = service.FetchAndPingTunnelsAsync(cache, ct: timeout.Token);
        var probe = await relay.ReceiveAsync(timeout.Token);
        Assert.AreEqual(50, probe.Buffer.Length);
        await relay.SendAsync(probe.Buffer.AsMemory(0, 12), probe.RemoteEndPoint, timeout.Token);
        var tunnel = (await refresh).Single();
        Assert.AreEqual(endpoint.ToString(), tunnel.EndpointKey);
        Assert.AreEqual(3, tunnel.Version);
        Assert.IsTrue(tunnel.PingMs > 0);
        Assert.AreEqual(0, directory.Requests.Count);
        Assert.IsFalse(File.Exists(cache));
    }

    [TestMethod]
    public async Task OfflineDirectoryReusesOnlyItsOwnIrcAndDirectoryCache()
    {
        var directory = new DirectoryHandler { Response = "127.0.0.1:50002;Test;XX;Public;0;0;200;0;0;0;3;0" };
        using var http = new HttpClient(directory);
        var cache = Path.Combine(folder, "tunnels.txt");
        Task<IReadOnlyList<CnCNetTunnelInfo>> Refresh(CnCNetNetworkProfile profile) =>
            new CnCNetTunnelService(http, profile).FetchAndPingTunnelsAsync(cache, maxPingCount: 0);

        await Refresh(CnCNetNetworkProfile.Public);
        Assert.AreEqual("https://cncnet.org/master-list", directory.Requests.Single());
        directory.Response = null;
        await Assert.ThrowsExceptionAsync<HttpRequestException>(() => Refresh(Load(Irc + Master)));

        directory.Response = LocalRelay;
        await Refresh(Load(Irc + Master));
        directory.Response = null;
        Assert.AreEqual("Private", (await Refresh(Load(Irc + Master))).Single().Name);
        Assert.AreEqual("Public", (await Refresh(CnCNetNetworkProfile.Public)).Single().Name);
        await Assert.ThrowsExceptionAsync<HttpRequestException>(() =>
            Refresh(Load("irc = 'ircs://other.example.org:6697'\n" + Master)));
        await Assert.ThrowsExceptionAsync<HttpRequestException>(() =>
            Refresh(Load(Irc + "master_list = 'https://directory.example.org/other'")));
    }
}
