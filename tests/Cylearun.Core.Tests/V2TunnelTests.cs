using System.Net;
using System.Net.Sockets;
using System.Text;
using Cylearun.Core.Net.CnCNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class V2TunnelTests
{
    [DataTestMethod]
    // The first two rows are local captures from Rowtag 4.2.0 and 4.2.1.
    [DataRow("[29265,-9237]", new[] { 29265, 56299 })]
    [DataRow("[15979,-25221,20677,23371,-1611,21217,-32262,-19260]",
        new[] { 15979, 40315, 20677, 23371, 63925, 21217, 33274, 46276 })]
    [DataRow("[-32768,32767,-1]", new[] { 32768, 32767, 65535 })]
    [DataRow("[1,32768,65535]", new[] { 1, 32768, 65535 })]
    public async Task AllocationPreservesSeatOrderAndAllSixteenBits(string response, int[] expected)
    {
        CollectionAssert.AreEqual(expected, await RequestPortsAsync(expected.Length, response));
    }

    [DataTestMethod]
    [DataRow("[-1,65535]")]
    [DataRow("[32768,-32768]")]
    [DataRow("[51,51]")]
    [DataRow("[0,51]")]
    [DataRow("[-32769,51]")]
    [DataRow("[65536,51]")]
    [DataRow("[51]")]
    [DataRow("[51,52,53]")]
    [DataRow("null")]
    public async Task AllocationRequiresOneDistinctNonzeroSixteenBitIdPerPlayer(string response)
    {
        await Assert.ThrowsExceptionAsync<InvalidDataException>(() => RequestPortsAsync(2, response));
    }

    [TestMethod]
    public async Task UdpProbeWaitsForTheMatchingTwelveByteEcho()
    {
        using var timeout = new CancellationTokenSource(5000);
        var ct = timeout.Token;
        using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var http = new HttpClient(new TunnelDirectory(relay.Client.LocalEndPoint!));
        var refresh = new CnCNetTunnelService(http).FetchAndPingTunnelsAsync(ct: ct);
        var request = await relay.ReceiveAsync(ct);
        Assert.AreEqual(50, request.Buffer.Length);
        // Finish before ICMP on localhost could mask an ignored UDP response.
        timeout.CancelAfter(900);
        var wrongTag = request.Buffer[..12];
        wrongTag[11] ^= 1;
        await relay.SendAsync(request.Buffer.AsMemory(0, 4), request.RemoteEndPoint, ct);
        await relay.SendAsync(wrongTag, request.RemoteEndPoint, ct);
        await relay.SendAsync(request.Buffer.AsMemory(0, 13), request.RemoteEndPoint, ct);
        await Task.Delay(100, ct);
        Assert.IsFalse(refresh.IsCompleted, "Only the exact echo identifies this probe.");
        await relay.SendAsync(request.Buffer.AsMemory(0, 12), request.RemoteEndPoint, ct);
        Assert.IsTrue((await refresh).Single().PingMs > 0);
    }

    private sealed class TunnelDirectory : HttpMessageHandler
    {
        private readonly string entry;
        public TunnelDirectory(EndPoint endpoint) => entry = $"{endpoint};Test;XX;Rowtag;0;0;8;1;0;0;2";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(entry) });
    }

    private static async Task<int[]> RequestPortsAsync(int clients, string json)
    {
        using var timeout = new CancellationTokenSource(5000);
        var ct = timeout.Token;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
            var tunnel = new CnCNetTunnelInfo { Address = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port };
            var allocation = new CnCNetTunnelService(http).RequestV2PortsAsync(tunnel, clients, ct);
            using var socket = await listener.AcceptTcpClientAsync(ct);
            var stream = socket.GetStream();
            using var reader = new StreamReader(stream);
            Assert.AreEqual($"GET /request?clients={clients} HTTP/1.1", await reader.ReadLineAsync().WaitAsync(ct));
            while (await reader.ReadLineAsync().WaitAsync(ct) is { Length: > 0 }) { }
            var reply = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n{json}";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), ct);
            return await allocation;
        }
        finally { listener.Stop(); }
    }
}
