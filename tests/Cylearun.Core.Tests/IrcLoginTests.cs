using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Cylearun.Core.Net.CnCNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class IrcLoginTests
{
    private sealed class Server : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(8));
        private TcpClient? peer;
        private StreamReader reader = null!;
        private StreamWriter writer = null!;

        public Server() => listener.Start();
        public bool HasPendingConnection => listener.Pending();
        public CancellationToken Token => timeout.Token;
        public (string Host, int[] Ports)[] Address => new[] { ("127.0.0.1", new[] { ((IPEndPoint)listener.LocalEndpoint).Port }) };

        public async Task AcceptAsync(X509Certificate2? certificate = null)
        {
            peer?.Dispose();
            peer = await listener.AcceptTcpClientAsync(Token);
            Stream stream = peer.GetStream();
            if (certificate != null)
            {
                var header = new byte[1];
                await peer.Client.ReceiveAsync(header, SocketFlags.Peek, Token);
                Assert.AreEqual((byte)0x16, header[0], "Expected a TLS handshake before any IRC traffic.");
                var tls = new SslStream(stream);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, Token);
                stream = tls;
            }
            reader = new StreamReader(stream, Encoding.UTF8, false);
            writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };
        }

        public Task<string?> ReceiveAsync() => reader.ReadLineAsync().WaitAsync(Token);
        public Task SendAsync(string line) => writer.WriteLineAsync(line).WaitAsync(Token);

        public async Task BeginSaslAsync(X509Certificate2 certificate, string challenge = "AUTHENTICATE +")
        {
            await AcceptAsync(certificate);
            Assert.AreEqual("CAP LS 302", await ReceiveAsync());
            await SendAsync(":irc.test CAP * LS :server-time sasl");
            Assert.AreEqual("CAP REQ :sasl", await ReceiveAsync());
            await SendAsync(":irc.test CAP * ACK :sasl");
            Assert.AreEqual("NICK Observer", await ReceiveAsync());
            StringAssert.StartsWith(await ReceiveAsync(), "USER yr.");
            Assert.AreEqual("AUTHENTICATE PLAIN", await ReceiveAsync());
            await SendAsync(challenge);
        }

        public void Dispose()
        {
            peer?.Dispose();
            listener.Stop();
            timeout.Dispose();
        }
    }

    private static X509Certificate2 LoopbackCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        // Reimport the in-memory PFX so Windows Schannel can use the test's private key.
        return new X509Certificate2(certificate.Export(X509ContentType.Pfx));
    }

    [TestMethod]
    public void CredentialsRequireTlsAndOneExplicitPrivateServer()
    {
        static NetworkCredential Credentials() => throw new AssertFailedException("Must not request credentials.");
        var local = ("127.0.0.1", new[] { 6697 });

        Assert.ThrowsException<ArgumentException>(() => new CnCNetIrcClient(new[] { local }, credentials: Credentials));
        Assert.ThrowsException<ArgumentException>(() => new CnCNetIrcClient(useTls: true, credentials: Credentials));
        Assert.ThrowsException<ArgumentException>(() => new CnCNetIrcClient(new[] { local, ("other.test", new[] { 6697 }) },
            useTls: true, credentials: Credentials));
        Assert.ThrowsException<ArgumentException>(() => new CnCNetIrcClient(new[] { ("IRC.GAMESURGE.NET.", new[] { 6697 }) },
            useTls: true, credentials: Credentials));
        Assert.ThrowsException<ArgumentException>(() => new CnCNetIrcClient(new[] { ("irc.cncnet.org", new[] { 6697 }) },
            useTls: true, credentials: Credentials));
        Assert.ThrowsException<ArgumentException>(() => new CnCNetIrcClient(new[] { ("irc。cncnet。org", new[] { 6697 }) },
            useTls: true, credentials: Credentials));
    }

    [TestMethod]
    public async Task UntrustedServerGetsNeitherCredentialsNorPlaintextRegistration()
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        bool requested = false;
        using var irc = new CnCNetIrcClient(server.Address, useTls: true, credentials: () =>
        {
            requested = true;
            return new NetworkCredential("pilot", "test-only");
        });
        var traffic = new List<string>();
        irc.RawTraffic += (_, line) => traffic.Add(line);
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        try { await server.AcceptAsync(certificate); }
        catch (Exception e) when (e is AuthenticationException or IOException) { /* The peer rejected our certificate. */ }
        await Assert.ThrowsExceptionAsync<IOException>(() => connect);

        Assert.IsFalse(requested);
        Assert.AreEqual(0, traffic.Count);
        Assert.IsFalse(irc.IsConnected);
        Assert.IsNull(irc.AuthenticatedAccount);
        Assert.AreEqual("", irc.ConnectedHost);
    }

    [TestMethod]
    public async Task TlsGuestUsesTheOriginalRegistrationAndEncryptedQueue()
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        using var irc = new CnCNetIrcClient(server.Address, useTls: true)
        {
            TrustedLoopbackCertificate = certificate
        };
        var connect = irc.ConnectAsync("Visitor", "8.37", server.Token);
        await server.AcceptAsync(certificate);
        StringAssert.StartsWith(await server.ReceiveAsync(), "USER yr.");
        Assert.AreEqual("NICK Visitor", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 001 Visitor :Welcome");
        await connect;
        await irc.JoinChannelAsync("#room");
        Assert.AreEqual("JOIN #room", await server.ReceiveAsync());
        Assert.IsNull(irc.AuthenticatedAccount);
        await irc.DisconnectAsync();
        Assert.AreEqual("QUIT :Leaving", await server.ReceiveAsync());
    }

    [TestMethod]
    public async Task SaslConfirmsTheServerAccountOnlyOnceRegistrationSucceeds()
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        using var irc = new CnCNetIrcClient(server.Address, useTls: true,
            credentials: () => new NetworkCredential("pilot", "实验 pass")) { TrustedLoopbackCertificate = certificate };
        var raw = new List<string>();
        irc.RawTraffic += (_, line) => raw.Add(line);
        string? accountAtWelcome = null;
        irc.Connected += _ => accountAtWelcome = irc.AuthenticatedAccount;
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.AcceptAsync(certificate);
        Assert.AreEqual("CAP LS 302", await server.ReceiveAsync());
        await server.SendAsync(":irc.test CAP * LS * :sasl=EXTERNAL,PLAIN account-tag");
        await server.SendAsync("PING :probe");
        Assert.AreEqual("PONG :probe", await server.ReceiveAsync());
        await server.SendAsync(":irc.test CAP * LS :server-time");
        Assert.AreEqual("CAP REQ :sasl", await server.ReceiveAsync());
        await server.SendAsync(":irc.test CAP * ACK :sasl");
        Assert.AreEqual("NICK Observer", await server.ReceiveAsync());
        StringAssert.StartsWith(await server.ReceiveAsync(), "USER yr.");
        Assert.AreEqual("AUTHENTICATE PLAIN", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 433 * Observer :In use");
        string retry = (await server.ReceiveAsync())!;
        StringAssert.Matches(retry, new(@"^NICK Observer[0-9]{4}$"));
        await server.SendAsync(":irc.test AUTHENTICATE +");
        Assert.AreEqual("AUTHENTICATE AHBpbG90AOWunumqjCBwYXNz", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 900 * Observer!u@test Pilot :Logged in");
        await server.SendAsync(":irc.test 903 * :SASL authentication successful");
        Assert.AreEqual("CAP END", await server.ReceiveAsync());
        Assert.IsNull(irc.AuthenticatedAccount);
        Assert.IsFalse(irc.IsConnected);
        await server.SendAsync($":irc.test 001 {retry[5..]} :Welcome");
        await connect;
        Assert.AreEqual("Pilot", irc.AuthenticatedAccount);
        Assert.AreEqual("Pilot", accountAtWelcome);
        Assert.AreEqual(retry[5..], irc.CurrentNick);

        await irc.DisconnectAsync();
        Assert.AreEqual("QUIT :Leaving", await server.ReceiveAsync());
        Assert.IsNull(irc.AuthenticatedAccount);
        CollectionAssert.Contains(raw, "QUIT :Leaving");
        Assert.IsFalse(raw.Any(line => line.Contains("AHBpbG90AOWunumqjCBwYXNz") || line.Contains("实验 pass")));
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task LoginUsesTheServerAccountAtWelcomeAndToleratesUnrelatedCapabilityChanges(bool capabilities)
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        using var irc = new CnCNetIrcClient(server.Address, useTls: true,
            credentials: () => new NetworkCredential("pilot", "实验 pass")) { TrustedLoopbackCertificate = certificate };
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.BeginSaslAsync(certificate);
        Assert.AreEqual("AUTHENTICATE AHBpbG90AOWunumqjCBwYXNz", await server.ReceiveAsync());
        if (capabilities) await server.SendAsync(":irc.test CAP * NEW :server-time\r\n:irc.test CAP * DEL :batch");
        await server.SendAsync(":irc.test 903 * :SASL successful");
        Assert.AreEqual("CAP END", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 900 Observer Observer!u@test Pilot :Logged in\r\n:irc.test 001 Observer :Welcome");
        await connect;
        Assert.AreEqual("Pilot", irc.AuthenticatedAccount);
    }

    [TestMethod]
    public async Task CredentialProviderErrorsArePrivateAndLeaveTheClientRetryable()
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        bool retry = false;
        using var irc = new CnCNetIrcClient(server.Address, useTls: true, credentials: () =>
            retry ? new NetworkCredential("pilot", "实验 pass") : throw new InvalidOperationException("private-value"))
            { TrustedLoopbackCertificate = certificate };
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.BeginSaslAsync(certificate);
        var error = await Assert.ThrowsExceptionAsync<IOException>(() => connect);
        Assert.IsFalse(error.ToString().Contains("private-value"));
        Assert.IsFalse(irc.IsConnected);
        Assert.IsNull(irc.AuthenticatedAccount);

        retry = true;
        connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.BeginSaslAsync(certificate);
        Assert.AreEqual("AUTHENTICATE AHBpbG90AOWunumqjCBwYXNz", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 903 * :SASL successful");
        Assert.AreEqual("CAP END", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 001 Observer :Welcome");
        await connect;
        Assert.AreEqual("pilot", irc.AuthenticatedAccount);
    }

    [TestMethod]
    public async Task ServerRejectingSaslNeverFallsBackOrEchoesCredentials()
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        var endpoints = server.Address;
        endpoints[0].Ports = new[] { endpoints[0].Ports[0], endpoints[0].Ports[0] };
        using var irc = new CnCNetIrcClient(endpoints, useTls: true,
            credentials: () => new NetworkCredential("pilot", "实验 pass")) { TrustedLoopbackCertificate = certificate };
        var output = new List<string>();
        irc.RawTraffic += (_, line) => output.Add(line);
        irc.ChatMessageReceived += (_, _, text) => output.Add(text);
        bool welcomed = false;
        irc.Connected += _ => welcomed = true;
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.BeginSaslAsync(certificate);
        Assert.AreEqual("AUTHENTICATE AHBpbG90AOWunumqjCBwYXNz", await server.ReceiveAsync());
        await server.SendAsync("PING :AHBpbG90AOWunumqjCBwYXNz");
        Assert.AreEqual("PONG :AHBpbG90AOWunumqjCBwYXNz", await server.ReceiveAsync());
        await server.SendAsync(":irc.test NOTICE * :实验 pass");
        await server.SendAsync(":irc.test 904 * :Login failed 实验 pass AHBpbG90AOWunumqjCBwYXNz\r\n:irc.test 001 Observer :Welcome");
        var error = await Assert.ThrowsExceptionAsync<IOException>(() => connect.WaitAsync(TimeSpan.FromSeconds(2)));
        output.Add(error.ToString());
        Assert.IsFalse(output.Any(line => line.Contains("AHBpbG90AOWunumqjCBwYXNz") || line.Contains("实验 pass")));
        Assert.IsFalse(welcomed);
        Assert.IsFalse(irc.IsConnected);
        Assert.AreEqual("", irc.ConnectedHost);
        Assert.IsNull(irc.AuthenticatedAccount);
    }

    [TestMethod]
    [DataRow("", "secret")]
    [DataRow("pilot", "")]
    [DataRow("pi\0lot", "secret")]
    [DataRow("pilot", "bad\0secret")]
    public async Task InvalidPlainFieldsCloseBeforeSendingAResponse(string account, string password)
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        using var irc = new CnCNetIrcClient(server.Address, useTls: true,
            credentials: () => new NetworkCredential(account, password)) { TrustedLoopbackCertificate = certificate };
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.BeginSaslAsync(certificate);
        Assert.IsNull(await server.ReceiveAsync());
        await Assert.ThrowsExceptionAsync<IOException>(() => connect);
        Assert.IsNull(irc.AuthenticatedAccount);
    }

    [TestMethod]
    [DataRow(293, "AUTHENTICATE +")]
    [DataRow(294, "AUTHENTICATE YQ==")]
    public async Task PlainChunksEndAtFourHundredCharacters(int length, string finalLine)
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        using var irc = new CnCNetIrcClient(server.Address, useTls: true,
            credentials: () => new NetworkCredential("pilot", new string('a', length))) { TrustedLoopbackCertificate = certificate };
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.BeginSaslAsync(certificate);
        await server.SendAsync("PING :after-chunks");
        StringAssert.Matches(await server.ReceiveAsync(), new(@"^AUTHENTICATE AHBpbG90AGFh(YWFh){97}$"));
        Assert.AreEqual(finalLine, await server.ReceiveAsync());
        Assert.AreEqual("PONG :after-chunks", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 903 * :SASL successful");
        Assert.AreEqual("CAP END", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 001 Observer :Welcome");
        await connect;
        Assert.AreEqual("pilot", irc.AuthenticatedAccount);
    }

    [TestMethod]
    [DataRow(":irc.test 001 Observer :Welcome")]
    [DataRow(":irc.test 421 * CAP :Unknown command")]
    [DataRow(":irc.test CAP * LS :server-time account-tag")]
    [DataRow(":irc.test CAP * LS :sasl=EXTERNAL,NOTPLAIN")]
    [DataRow(":irc.test CAP * NAK :sasl")]
    [DataRow(":irc.test CAP * ACK :sasl")]
    [DataRow(":irc.test 903 * :Out of order")]
    [DataRow("AUTHENTICATE +")]
    public async Task MissingOrOutOfOrderCapabilitiesCannotTriggerCredentialsOrWelcome(string reply)
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        bool requested = false, connected = false;
        using var irc = new CnCNetIrcClient(server.Address, useTls: true, credentials: () =>
        {
            requested = true;
            return new NetworkCredential("pilot", "test-only");
        }) { TrustedLoopbackCertificate = certificate };
        irc.Connected += _ => connected = true;
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.AcceptAsync(certificate);
        Assert.AreEqual("CAP LS 302", await server.ReceiveAsync());
        await server.SendAsync(reply + "\r\nPING :barrier");
        Assert.IsNull(await server.ReceiveAsync());
        await Assert.ThrowsExceptionAsync<IOException>(() => connect);
        Assert.IsFalse(requested);
        Assert.IsFalse(connected);
        Assert.IsNull(irc.AuthenticatedAccount);
    }

    [TestMethod]
    public async Task TrafficKeepsRoomModesButNeverShowsKeysOrAuthenticationPayloads()
    {
        using var server = new Server();
        using var irc = new CnCNetIrcClient(server.Address, burstCapacity: 10);
        var diagnostics = new List<string>();
        irc.RawTraffic += (_, line) => diagnostics.Add(line);
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.AcceptAsync();
        StringAssert.StartsWith(await server.ReceiveAsync(), "USER yr.");
        Assert.AreEqual("NICK Observer", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 001 Observer :Welcome");
        await connect;

        await irc.JoinChannelAsync("#room", "private-key");
        Assert.AreEqual("JOIN #room private-key", await server.ReceiveAsync());
        await irc.SendQueuedAsync("MODE #room +ntkl private-key 8");
        Assert.AreEqual("MODE #room +ntkl private-key 8", await server.ReceiveAsync());
        await irc.SendQueuedAsync("MODE #room -i");
        Assert.AreEqual("MODE #room -i", await server.ReceiveAsync());
        await server.SendAsync("@time=10 :Host!u@test MODE #room -k private-key");
        await server.SendAsync(":irc.test 324 Observer #room +ntlk 8 private-key");
        await server.SendAsync(":irc.test AUTHENTICATE private-key");
        await server.SendAsync("PING :barrier");
        Assert.AreEqual("PONG :barrier", await server.ReceiveAsync());

        Assert.IsFalse(diagnostics.Any(line => line.Contains("private-key")));
        Assert.IsTrue(diagnostics.Any(line => line.StartsWith("JOIN #room")));
        Assert.IsTrue(diagnostics.Any(line => line.StartsWith("MODE #room +ntkl")));
        CollectionAssert.Contains(diagnostics, "MODE #room -i");
        CollectionAssert.Contains(diagnostics, "PING :barrier");
    }

    [TestMethod]
    [DataRow(":irc.test 901 Observer Observer!u@test :Logged out")]
    [DataRow(":Observer!u@test ACCOUNT *")]
    public async Task LossOfTheLocalAccountEndsTheSessionInsteadOfContinuingAsAGuest(string logout)
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        using var irc = new CnCNetIrcClient(server.Address, useTls: true,
            credentials: () => new NetworkCredential("pilot", "实验 pass")) { TrustedLoopbackCertificate = certificate };
        var disconnected = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        irc.Disconnected += _ => disconnected.TrySetResult(irc.AuthenticatedAccount);
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.BeginSaslAsync(certificate);
        Assert.AreEqual("AUTHENTICATE AHBpbG90AOWunumqjCBwYXNz", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 903 * :SASL successful");
        Assert.AreEqual("CAP END", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 001 Observer :Welcome");
        await connect;

        await server.SendAsync(":Other!u@test ACCOUNT *\r\nPING :still-here");
        Assert.AreEqual("PONG :still-here", await server.ReceiveAsync());
        Assert.AreEqual("pilot", irc.AuthenticatedAccount);
        await server.SendAsync(logout + "\r\nPING :logged-out");
        Assert.IsNull(await server.ReceiveAsync());
        Assert.IsNull(await disconnected.Task.WaitAsync(server.Token));
        Assert.IsFalse(irc.IsConnected);
    }

    [TestMethod]
    public async Task AuthenticatedLobbyJoinsBothChannelsAndWaitsForManualLoginAfterLogout()
    {
        using var server = new Server();
        using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var certificate = LoopbackCertificate();
        string path = Path.GetTempFileName();
        CnCNetNetworkProfile network;
        try
        {
            File.WriteAllText(path, $"irc = \"ircs://127.0.0.1:{server.Address[0].Ports[0]}\"\n" +
                $"account = \"pilot\"\ntunnel = \"{relay.Client.LocalEndPoint}\"");
            network = CnCNetNetworkProfile.Load(path);
        }
        finally { File.Delete(path); }
        using var irc = new CnCNetIrcClient(new[] { (network.IrcHost!, new[] { network.IrcPort }) },
            useTls: network.UseTls, credentials: () => new NetworkCredential(network.Account, "实验 pass"))
            { TrustedLoopbackCertificate = certificate };
        using var lobby = new CnCNetLobbyCoordinator(irc, new CnCNetTunnelService(profile: network));
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lobby.ConnectionStateChanged += (connected, _) => { if (!connected) disconnected.TrySetResult(); };
        var connect = lobby.ConnectAsync("Observer", null, null, ct: server.Token);
        var request = await relay.ReceiveAsync(server.Token);
        await relay.SendAsync(request.Buffer.AsMemory(0, 12), request.RemoteEndPoint, server.Token);
        await server.BeginSaslAsync(certificate);
        Assert.AreEqual("AUTHENTICATE AHBpbG90AOWunumqjCBwYXNz", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 903 * :SASL successful");
        Assert.AreEqual("CAP END", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 001 Observer :Welcome");
        await connect;
        Assert.AreEqual("JOIN #cylearun", await server.ReceiveAsync());
        Assert.AreEqual("JOIN #cylearun-games", await server.ReceiveAsync());
        Assert.AreEqual("pilot", lobby.AuthenticatedAccount);
        Assert.IsTrue(lobby.Tunnels.Single().PingMs > 0);
        await server.SendAsync(":irc.test 901 Observer Observer!u@test :Logged out");
        await disconnected.Task.WaitAsync(server.Token);
        Assert.IsNull(lobby.AuthenticatedAccount);
        await Task.Delay(3400, server.Token); // The first anonymous reconnect would run after 3 seconds.
        Assert.IsFalse(server.HasPendingConnection);
    }

    [TestMethod]
    public async Task CancelledLoginDoesNotWriteCredentialsOrKeepTheConnection()
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(server.Token);
        using var irc = new CnCNetIrcClient(server.Address, useTls: true, credentials: () =>
        {
            cancellation.Cancel();
            return new NetworkCredential("pilot", "test-only");
        }) { TrustedLoopbackCertificate = certificate };
        var connect = irc.ConnectAsync("Observer", "8.37", cancellation.Token);
        await server.BeginSaslAsync(certificate);
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => connect);
        Assert.IsNull(await server.ReceiveAsync());
        Assert.AreEqual("", irc.ConnectedHost);
        Assert.IsNull(irc.AuthenticatedAccount);

        connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.AcceptAsync(certificate);
        Assert.AreEqual("CAP LS 302", await server.ReceiveAsync());
        await server.SendAsync(":irc.test CAP * LS :server-time");
        await Assert.ThrowsExceptionAsync<IOException>(() => connect);
    }

    [TestMethod]
    [DataRow("AUTHENTICATE extra +")]
    [DataRow(":irc.test 001 Observer :Welcome")]
    [DataRow(":irc.test 903 * :Unexpected success")]
    [DataRow(":irc.test 902 * :Locked nickname")]
    public async Task OnlyAnEmptyPlainChallengeCanRequestCredentials(string reply)
    {
        using var server = new Server();
        using var certificate = LoopbackCertificate();
        bool requested = false;
        using var irc = new CnCNetIrcClient(server.Address, useTls: true, credentials: () =>
        {
            requested = true;
            return new NetworkCredential("pilot", "test-only");
        }) { TrustedLoopbackCertificate = certificate };
        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.BeginSaslAsync(certificate, reply + "\r\nPING :barrier");
        Assert.IsNull(await server.ReceiveAsync());
        await Assert.ThrowsExceptionAsync<IOException>(() => connect);
        Assert.IsFalse(requested);
        Assert.IsNull(irc.AuthenticatedAccount);
    }

    [TestMethod]
    public async Task TaggedRoomTrafficPreservesCtcpAndDistinguishesAccountsFromNicknames()
    {
        using var server = new Server();
        using var irc = new CnCNetIrcClient(server.Address);
        var events = new List<string>();
        irc.UserJoined += (channel, nick) => events.Add($"join {channel} {nick}");
        irc.CtcpReceived += (channel, nick, body, notice) => events.Add($"ctcp {channel} {nick} {notice} {body}");
        irc.UserRenamed += (before, after) => events.Add($"nick {before} {after}");
        irc.ChatMessageReceived += (channel, nick, text) => events.Add($"chat {channel} {nick} {text}");

        var connect = irc.ConnectAsync("Observer", "8.37", server.Token);
        await server.AcceptAsync();
        StringAssert.StartsWith(await server.ReceiveAsync(), "USER yr.");
        Assert.AreEqual("NICK Observer", await server.ReceiveAsync());
        await server.SendAsync(":irc.test 001 Observer :Welcome");
        await connect;

        await server.SendAsync("@time=10;account=Lab :Pilot!u@test JOIN #room Lab :Real Name");
        await server.SendAsync("@account=Lab :Pilot!u@test NOTICE #room :\u0001LCREADY 1 2 0 0\u0001");
        await server.SendAsync("@account=Lab :Pilot!u@test NICK :Other");
        await server.SendAsync("@account=Lab :Other!u@test PRIVMSG #room :测试 : 原文");
        await server.SendAsync(":Observer!u@test NICK Viewer");
        await server.SendAsync("PING :barrier");
        Assert.AreEqual("PONG :barrier", await server.ReceiveAsync());

        CollectionAssert.AreEqual(new[]
        {
            "join #room Pilot", "ctcp #room Pilot True LCREADY 1 2 0 0", "nick Pilot Other",
            "chat #room Other 测试 : 原文", "nick Observer Viewer"
        }, events);
        Assert.AreEqual("Viewer", irc.CurrentNick);
        Assert.IsNull(irc.AuthenticatedAccount);
    }
}
