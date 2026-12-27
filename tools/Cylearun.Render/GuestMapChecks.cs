using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Cylearun.Core.Services;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Render;

internal static partial class Program
{
    private const string RepairedIsland = "[Header]\nWaypoint1=15,25\nWaypoint2=35,45";

    private static void InspectGuestMapRepair(string output)
    {
        using var result = File.CreateText(Path.Combine(output, "GuestMapRepair.txt"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            try { await RepairInRoomAsync(output, result, timeout.Token); }
            catch (Exception ex) { result.WriteLine(ex); }
            finally { frame.Continue = false; }
        });
        Dispatcher.PushFrame(frame);
    }

    private static string InstallIsland(DirectoryInfo root)
    {
        var path = Path.Combine(root.CreateSubdirectory("Maps/Battle").FullName, "Island.map");
        File.WriteAllText(Path.Combine(root.CreateSubdirectory("INI").FullName, "CylearunMaps.ini"),
            @"[MultiMaps]
1=Maps\Battle\Island
[Maps\Battle\Island]
GameModes=标准对决-传统");
        root.CreateSubdirectory("Bin");
        foreach (var file in new[] { "Syringe.exe", "gamemd.exe", "BINKW32.dll", "Blowfish.dll", "language.mix",
            "langmd.mix", "ra2.mix", "ra2md.mix", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll",
            "Ladder.dll", "rulescy.ini", "artcy.ini", "Bin/CyData01.mix" })
            File.WriteAllText(Path.Combine(root.FullName, file), "");
        File.WriteAllText(path, RepairedIsland + "\nWaypoint3=55,65");
        return path;
    }

    private sealed class RelayDirectory : HttpMessageHandler
    {
        public string Entry { get; init; } = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(Entry) });
    }

    private static async Task RepairInRoomAsync(string output, TextWriter result, CancellationToken ct)
    {
        var root = Directory.CreateDirectory(Path.Combine(output, "GuestMapFixture"));
        var path = InstallIsland(root);
        using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var master = new HttpClient(new RelayDirectory { Entry = $"{relay.Client.LocalEndPoint};Test;XX;Local;0;0;8;1;0;0;3;0" });
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var servers = new[] { ("127.0.0.1", new[] { ((IPEndPoint)listener.LocalEndpoint).Port }) };
        using var alice = new CnCNetIrcClient(servers, burstCapacity: 20, refillIntervalMs: 10);
        using var bob = new CnCNetIrcClient(servers, burstCapacity: 20, refillIntervalMs: 10);
        using var host = new CnCNetLobbyCoordinator(alice, stateDebounceMs: 0);
        var guest = new CnCNetLobbyCoordinator(bob, new CnCNetTunnelService(master));
        var vm = new MainViewModel(offline: true, lobby: guest, hasGameProcess: () => false,
            settingsService: new SettingsService(Path.Combine(root.FullName, "settings.toml"), root.FullName));
        try
        {
            vm.Settings.GameDirectory = root.FullName;
            vm.RefreshMaps();
            using var hostSocket = await Register(alice, "Alice");
            using var guestSocket = await Register(bob, "Bob");
            using var fromHost = new StreamReader(hostSocket.GetStream());
            using var fromGuest = new StreamReader(guestSocket.GetStream());
            var refresh = guest.RefreshTunnelsAsync(ct: ct);
            var packet = await relay.ReceiveAsync(ct);
            await relay.SendAsync(packet.Buffer, packet.RemoteEndPoint, ct);
            await refresh.WaitAsync(ct);
            // Known SHA-1 for the two-player map and SHA-256 for the default multiplayer rules.
            var rules = new GameMatchOptions { GameMode = "标准对决-传统",
                RuleHash = "a90dbf09be64084bf531d1586daf78190445afdaa7a260f948f9d742f8fda4c4" };
            await host.CreateRoomAsync("Test", 2, null, guest.Tunnels.Single(), "Island",
                "73f3706327b9b95e7da7bbe56f494c10473a5009", rules, ct);
            var room = host.ActiveRoom!.Room;
            await guest.JoinRoomAsync(room, ct: ct);
            await Send(hostSocket, $":server 353 Alice = {room.ChannelName} :@Alice Bob\r\n:server 366 Alice {room.ChannelName} :End");
            await Send(guestSocket, ":Alice!user@host " + await ReadNotice(fromHost, "CYMP"));
            await RelayStatus();

            File.WriteAllText(path, RepairedIsland);
            vm.RefreshCustomMapsCommand.Execute(null);
            await RelayStatus();
            result.WriteLine($"{vm.SelectedMap?.DisplayName} {vm.SelectedMap?.MaxPlayers}");
            if (!vm.ToggleRoomReadyCommand.CanExecute(null)) throw new InvalidOperationException(vm.RoomBlockerPrompt);
            vm.ToggleRoomReadyCommand.Execute(null);
            await RelayStatus();

            async Task RelayStatus()
            {
                var line = await ReadNotice(fromGuest, "READY");
                var received = new TaskCompletionSource<PlayerSlot>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnChange(CnCNetRoomSession? snapshot)
                {
                    if (snapshot?.Slots.SingleOrDefault(s => s.Username == "Bob") is { } seat) received.TrySetResult(seat);
                }
                host.RoomStateChanged += OnChange;
                try
                {
                    await Send(hostSocket, ":Bob!user@host " + line);
                    var seat = await received.Task.WaitAsync(ct);
                    result.WriteLine($"{seat.ReadyBlocker} {seat.IsReady} {line.Split('\u0001')[1]}");
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                }
                finally { host.RoomStateChanged -= OnChange; }
            }
        }
        catch (OperationCanceledException) { result.WriteLine($"Room timeout. {vm.LobbyError}"); }
        finally { listener.Stop(); vm.Shutdown(); }

        async Task<TcpClient> Register(CnCNetIrcClient client, string nick)
        {
            var connected = client.ConnectAsync(nick, "8.37", ct);
            var socket = await listener.AcceptTcpClientAsync(ct);
            await Send(socket, $":server 001 {nick} :Welcome");
            await connected.WaitAsync(ct);
            return socket;
        }
        ValueTask Send(TcpClient socket, string line) =>
            socket.GetStream().WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), ct);
        async Task<string> ReadNotice(StreamReader input, string command)
        {
            while (await input.ReadLineAsync().WaitAsync(ct) is { } line)
                if (line.Contains("\u0001" + command + " ")) return line;
            throw new EndOfStreamException();
        }
    }
}
