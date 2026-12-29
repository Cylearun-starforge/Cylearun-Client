using System.Net;
using System.Net.Sockets;
using Cylearun.Core.Net.CnCNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class V3TunnelTests
{
    [TestMethod]
    public async Task FullStartupQueueMakesRoomForFreshPacketsAfterAnEngineDelay()
    {
        using var timeout = new CancellationTokenSource(25000);
        var ct = timeout.Token;
        using var relay = Loopback();
        using var game = Loopback();
        using var bridge = new V3LocalTunnelBridge(22, (IPEndPoint)relay.Client.LocalEndPoint!,
            new[] { (11u, (ushort)1) });
        bridge.Start();
        var endpoint = (await relay.ReceiveAsync(ct)).RemoteEndPoint;
        var old = new byte[1024];
        old[0] = 11;
        old[4] = 22;
        old[9] = 1;
        old[11] = 2;
        for (int i = 0; i < 72; i++)
        {
            await relay.SendAsync(old, endpoint, ct);
            if (i % 8 == 0) await Task.Delay(5, ct);
        }
        // One keep-alive interval also bounds the useful lifetime of pre-start data.
        var next = await relay.ReceiveAsync(ct);
        Assert.AreEqual(endpoint, next.RemoteEndPoint);
        CollectionAssert.AreEqual(new byte[] { 22, 0, 0, 0, 0, 0, 0, 0 }, next.Buffer);
        await Task.Delay(400, ct);
        await relay.SendAsync(new byte[] { 11, 0, 0, 0, 22, 0, 0, 0, 0, 1, 0, 2, 42 }, endpoint, ct);
        await Task.Delay(70, ct);
        await game.SendAsync(new byte[] { 0, 2, 0, 1, 1 }, new IPEndPoint(IPAddress.Loopback, bridge.LocalBridgePort), ct);
        await relay.ReceiveAsync(ct);
        await relay.SendAsync(new byte[] { 11, 0, 0, 0, 22, 0, 0, 0, 0, 1, 0, 2, 43 }, endpoint, ct);
        CollectionAssert.AreEqual(new byte[] { 0, 1, 0, 2, 42 }, (await game.ReceiveAsync(ct)).Buffer);
    }

    [TestMethod]
    public async Task ReusedRoutesRejectDatagramsAddressedToSeatsFromThePreviousGame()
    {
        using var timeout = new CancellationTokenSource(5000);
        var ct = timeout.Token;
        using var relay = Loopback();
        using var game = Loopback();
        using var bridge = new V3LocalTunnelBridge(22, (IPEndPoint)relay.Client.LocalEndPoint!,
            new[] { (11u, (ushort)1), (22u, (ushort)2), (33u, (ushort)3) });
        bridge.Start();
        var endpoint = (await relay.ReceiveAsync(ct)).RemoteEndPoint;
        await game.SendAsync(new byte[] { 0, 2, 0, 1, 100 }, new IPEndPoint(IPAddress.Loopback, bridge.LocalBridgePort), ct);
        await relay.ReceiveAsync(ct);
        await relay.SendAsync(new byte[] { 11, 0, 0, 0, 22, 0, 0, 0, 0, 3, 0, 2, 40 }, endpoint, ct);
        await relay.SendAsync(new byte[] { 11, 0, 0, 0, 22, 0, 0, 0, 0, 1, 0, 3, 41 }, endpoint, ct);
        await relay.SendAsync(new byte[] { 11, 0, 0, 0, 22, 0, 0, 0, 0, 1, 0, 2, 42 }, endpoint, ct);
        CollectionAssert.AreEqual(new byte[] { 0, 1, 0, 2, 42 }, (await game.ReceiveAsync(ct)).Buffer);
    }

    [TestMethod]
    public async Task EarlyPeerPacketsReachTheGameInOrderWhenItFirstSends()
    {
        using var timeout = new CancellationTokenSource(5000);
        var ct = timeout.Token;
        using var relay = Loopback();
        using var unrelated = Loopback();
        using var game = Loopback();
        using var bridge = new V3LocalTunnelBridge(22, (IPEndPoint)relay.Client.LocalEndPoint!,
            new[] { (11u, (ushort)1) });
        bridge.Start();
        var endpoint = (await relay.ReceiveAsync(ct)).RemoteEndPoint;

        // Outer IDs are little-endian uints, game ports are big-endian shorts.
        static byte[] Frame(byte seq) => new byte[] { 11, 0, 0, 0, 22, 0, 0, 0, 0, 1, 0, 2, 1, 34, 51, seq };
        await unrelated.SendAsync(Frame(99), endpoint, ct);
        await relay.SendAsync(Frame(1), endpoint, ct);
        await relay.SendAsync(Frame(2), endpoint, ct);
        // Reproduce the observed 70 ms stagger between engine startups.
        await Task.Delay(70, ct);
        await game.SendAsync(new byte[] { 0, 2, 0, 1, 1, 102, 119, 1 },
            new IPEndPoint(IPAddress.Loopback, bridge.LocalBridgePort), ct);
        var outgoing = await relay.ReceiveAsync(ct);
        CollectionAssert.AreEqual(new byte[] { 22, 0, 0, 0, 11, 0, 0, 0, 0, 2, 0, 1, 1, 102, 119, 1 }, outgoing.Buffer);
        await relay.SendAsync(Frame(3), endpoint, ct);
        for (byte seq = 1; seq <= 3; seq++)
            CollectionAssert.AreEqual(new byte[] { 0, 1, 0, 2, 1, 34, 51, seq }, (await game.ReceiveAsync(ct)).Buffer);
    }

    private static UdpClient Loopback() => new(new IPEndPoint(IPAddress.Loopback, 0));
}
