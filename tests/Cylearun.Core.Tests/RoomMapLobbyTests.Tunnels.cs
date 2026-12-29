using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

public sealed partial class RoomMapLobbyTests
{
    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HostRenameReleasesOnlyTheUnclaimedGuestBridge(bool claimed)
    {
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY"));
        var launch = new TaskCompletionSource<NetworkMatchSessionConfig>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.MatchLaunchReady += (_, config, _) => launch.TrySetResult(config);
        await _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, options, new() { DisplayName = "冰天雪地" }, 1, Token);
        await DeliverState(await ReadNotice("LCMP"));
        await _output.WriteLineAsync(":Alice!u@h " + await ReadNotice("STARTV3"));
        var config = await launch.Task.WaitAsync(Token);
        using var running = claimed ? _guest.TakeMatchBridge(config) : null;
        var renamed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RoomStateChanged += session => { if (session?.Room.HostName == "AliceNew") renamed.TrySetResult(); };
        await _output.WriteLineAsync(":Alice!u@h NICK :AliceNew");
        await renamed.Task.WaitAsync(Token);
        if (claimed) Assert.IsTrue(running!.IsRunning);
        else Assert.ThrowsException<InvalidOperationException>(() => _guest.TakeMatchBridge(config));
    }

    [TestMethod]
    public async Task OversizeEightPlayerStartIsRejectedBeforeLockingTheRoomOrResolvingTheRelay()
    {
        var options = new GameMatchOptions();
        var channel = await CreateRulesRoom(options);
        await _host.ChangeTunnelAsync(new()
        {
            Address = "relay-chn-east-1.server.example.invalid", Port = 50001, Version = 3
        });
        await ReadNotice("LCMP");
        var guests = Enumerable.Range(1, 7).Select(i => $"LongPlayerName{i}").ToArray();
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $":server 353 Alice = {channel} :@Alice {string.Join(" ", guests)}\r\n:server 366 Alice {channel} :End\r\n"), Token);
        var state = DecodeState(await ReadNotice("LCMP"));
        foreach (string nick in guests)
            await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $":{nick}!u@h NOTICE {channel} :\u0001LCREADY 1 {state.Revision} 0 0\u0001\r\n"), Token);
        await RelayGuestNotice("PRIVMSG #cylearun :barrier");
        var sent = new List<string>();
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(Token);
        _host.RawIrcTraffic += (outbound, line) =>
        {
            if (!outbound) return;
            sent.Add(line);
            if (line == $"MODE {channel} +i") guard.Cancel(); // Never resolve test DNS.
        };
        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, options, new() { DisplayName = "冰天雪地" }, 1, guard.Token));
        StringAssert.Contains(error.Message, "IPv4");
        Assert.IsFalse(sent.Any(line => line == $"MODE {channel} +i" || line.Contains("\u0001LCMP ")));
        Assert.IsFalse(_host.IsHostingMatch);
    }

    [DataTestMethod]
    [DataRow("-9237", true)]
    [DataRow("29265", false)]
    [DataRow("-32769", false)]
    public async Task V2GuestReadsSignedSeatIdsAndRejectsDuplicateOrInvalidPorts(string wirePort, bool accept)
    {
        _directory.Entry = $"{_relay.Client.LocalEndPoint};Test;XX;Local;0;0;8;1;0;0;2;0";
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY"));
        IniDocument? host = null;
        _host.MatchLaunchReady += (ini, _, _) => host = ini;
        var result = new TaskCompletionSource<IniDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.MatchLaunchReady += (ini, _, _) => result.TrySetResult(ini);
        _guest.JoinError += message => result.TrySetException(new InvalidDataException(message));
        _directory.Entry = "[29265,-9237]";
        await _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, options, new GameMapInfo { DisplayName = "冰天雪地" }, 1, Token);
        await DeliverState(await ReadNotice("LCMP"));
        var notice = await ReadNotice("STARTV2");
        StringAssert.EndsWith(notice, ";Alice;127.0.0.1:29265;Bob;127.0.0.1:56299\u0001");
        Assert.AreEqual(56299, host!.GetInt("Other1", "Port"));
        await _output.WriteLineAsync(":Alice!user@host " + notice.Replace(":56299", ":" + wirePort));
        if (accept)
        {
            var guest = await result.Task.WaitAsync(Token);
            Assert.AreEqual(56299, guest.GetInt("Settings", "Port"));
            Assert.AreEqual(29265, guest.GetInt("Other1", "Port"));
            Assert.AreEqual(((IPEndPoint)_relay.Client.LocalEndPoint!).Port, guest.GetInt("Tunnel", "Port"));
        }
        else
            await Assert.ThrowsExceptionAsync<InvalidDataException>(() => result.Task.WaitAsync(Token));
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task V3RegistrationBelongsToOneUninterruptedRoomMembership(bool newRoom)
    {
        var options = new GameMatchOptions();
        CnCNetLobbyCoordinator.CympState? state = null;
        _host.RawIrcTraffic += (sent, line) =>
        {
            if (sent && line.Contains("\u0001LCMP ")) state = DecodeState(line);
        };
        await PrepareRulesRoom(options);

        async Task<(uint Alice, uint Bob)> Start()
        {
            var session = _host.ActiveRoom!;
            var channel = session.Room.ChannelName;
            await RelayGuestNotice($"NOTICE {channel} :\u0001LCREADY 1 {state!.Revision} {state.PreviousGame} 0\u0001");
            await _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, options,
                new GameMapInfo { DisplayName = "冰天雪地" }, 1, Token);
            var fields = (await ReadNotice("STARTV3")).Split('\u0001')[1].Split(';');
            var registration = await _relay.ReceiveAsync(Token);
            Assert.AreEqual(uint.Parse(fields[1]), BinaryPrimitives.ReadUInt32LittleEndian(registration.Buffer));
            // An unclaimed launch must also let go of its bridge on return.
            await _host.FinishHostedMatchAsync(int.Parse(fields[0].Split(' ')[1]));
            await ReadNotice("LCMP");
            return (uint.Parse(fields[1]), uint.Parse(fields[4]));
        }

        var first = await Start();
        if (newRoom)
            await PrepareRulesRoom(options);
        else
        {
            var channel = _host.ActiveRoom!.Room.ChannelName;
            int before = state!.Revision;
            await RelayGuestNotice($"PART {channel} :bye");
            await RelayGuestNotice($"JOIN :{channel}");
            CnCNetLobbyCoordinator.CympState roster;
            do { roster = DecodeState(await ReadNotice("LCMP")); }
            while (roster.Revision <= before || !roster.Slots.Any(s => s.N == "Bob"));
        }
        var second = await Start();
        Assert.AreEqual(!newRoom, first.Alice == second.Alice);
        Assert.AreNotEqual(first.Bob, second.Bob, "A rejoining nick may have a new UDP endpoint.");
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ChangingMapKeepsBothV3RegistrationsAndDeliversEveryDatagramInBothGames(bool reselectRelay)
    {
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        var registrations = new Dictionary<uint, IPEndPoint>();
        NetworkMatchSessionConfig? host = null;
        var guest = new TaskCompletionSource<NetworkMatchSessionConfig>(TaskCreationOptions.RunContinuationsAsynchronously);
        _host.MatchLaunchReady += (_, config, _) => host = config;
        _guest.MatchLaunchReady += (_, config, _) => guest.TrySetResult(config);
        _guest.JoinError += error => guest.TrySetException(new InvalidOperationException(error));

        // Rowtag 4.2.x rejects re-binding a live ID to a different UDP endpoint.
        async Task Register(uint id, byte round)
        {
            var packet = await _relay.ReceiveAsync(Token);
            Assert.AreEqual(8, packet.Buffer.Length);
            Assert.AreEqual(id, BinaryPrimitives.ReadUInt32LittleEndian(packet.Buffer));
            Assert.AreEqual(0u, BinaryPrimitives.ReadUInt32LittleEndian(packet.Buffer.AsSpan(4)));
            if (round == 1) registrations.Add(id, packet.RemoteEndPoint);
            else
            {
                Assert.IsTrue(registrations.TryGetValue(id, out var original), "The same members must keep their IDs.");
                Assert.AreEqual(original, packet.RemoteEndPoint);
            }
        }
        async Task Relay(uint from, uint to, byte[] payload)
        {
            var packet = await _relay.ReceiveAsync(Token);
            Assert.AreEqual(registrations[from], packet.RemoteEndPoint);
            Assert.AreEqual(from, BinaryPrimitives.ReadUInt32LittleEndian(packet.Buffer));
            Assert.AreEqual(to, BinaryPrimitives.ReadUInt32LittleEndian(packet.Buffer.AsSpan(4)));
            CollectionAssert.AreEqual(payload, packet.Buffer[8..]);
            await _relay.SendAsync(packet.Buffer, registrations[to], Token);
        }

        for (byte round = 1; round <= 2; round++)
        {
            var map = new GameMapInfo { DisplayName = round == 1 ? "冰天雪地" : "世仇" };
            if (round == 2)
            {
                if (reselectRelay)
                {
                    var previous = _host.ActiveRoom!.Tunnel!;
                    await _host.ChangeTunnelAsync(new() { Address = "127.0.0.2", Port = 50001, Version = 3 });
                    await DeliverState(await ReadNotice("LCMP"));
                    await _host.ChangeTunnelAsync(previous);
                    await DeliverState(await ReadNotice("LCMP"));
                }
                await _host.BroadcastRoomStateAsync(_host.ActiveRoom!.Slots, map.DisplayName, options, NewMap);
                await DeliverState(await ReadNotice("LCMP"));
            }
            guest = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await _guest.ToggleReadyAsync();
            await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY 1"));
            await _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, options, map, round, Token);
            await DeliverState(await ReadNotice("LCMP"));
            var start = await ReadNotice("STARTV3");
            var fields = start.Split('\u0001')[1].Split(';');
            Assert.AreEqual(7, fields.Length);
            Assert.AreEqual("Alice", fields[2]);
            Assert.AreEqual("Bob", fields[5]);
            uint a = uint.Parse(fields[1]), b = uint.Parse(fields[4]);
            await Register(a, round);
            await _output.WriteLineAsync(":Alice!user@host " + start);
            var other = await guest.Task.WaitAsync(Token);
            await Register(b, round);
            Assert.IsNotNull(host);
            Assert.AreEqual(host.GameId, other.GameId);
            using (var first = _host.TakeMatchBridge(host))
            using (var second = _guest.TakeMatchBridge(other))
            using (var gameA = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var gameB = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                Assert.AreEqual(first!.LocalBridgePort, host.TunnelPort);
                Assert.AreEqual(second!.LocalBridgePort, other.TunnelPort);
                for (byte seq = 1; seq <= 3; seq++)
                {
                    byte[] toB = { 0, 1, 0, 2, round, 34, 51, seq }, toA = { 0, 2, 0, 1, round, 102, 119, seq };
                    await gameA.SendAsync(toB, new IPEndPoint(IPAddress.Loopback, host.TunnelPort), Token);
                    await Relay(a, b, toB);
                    await gameB.SendAsync(toA, new IPEndPoint(IPAddress.Loopback, other.TunnelPort), Token);
                    await Relay(b, a, toA);
                    CollectionAssert.AreEqual(toB, (await gameB.ReceiveAsync(Token)).Buffer);
                    CollectionAssert.AreEqual(toA, (await gameA.ReceiveAsync(Token)).Buffer);
                }
            }
            // Anything arriving while both engines are closed belongs to the old round.
            var stale = new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 2, round, 34, 51, 4 };
            BinaryPrimitives.WriteUInt32LittleEndian(stale, a);
            BinaryPrimitives.WriteUInt32LittleEndian(stale.AsSpan(4), b);
            await _relay.SendAsync(stale, registrations[b], Token);
            await _host.FinishHostedMatchAsync(host.GameId);
            await DeliverState(await ReadNotice("LCMP"));
        }
    }
}
