using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Cylearun.Core.Net.CnCNet;

public sealed class V3LocalTunnelBridge : IDisposable
{
    private const int MaxEarlyPackets = 64;
    private const int MaxEarlyBytes = 64 * 1024;
    private const int EarlyLifetimeMs = 15000;
    private readonly Dictionary<ushort, uint> peers = new();
    private readonly ushort? localSeat;
    private readonly UdpClient local;
    private readonly V3TunnelConnection connection;
    private readonly bool ownsConnection;
    private readonly object gate = new();
    private CancellationTokenSource? lifetime;
    private Task forwarding = Task.CompletedTask;
    private IPEndPoint? game;
    private readonly Queue<(byte[] Packet, long Expires)> early = new();
    private int earlyBytes;
    private bool disposed;
    public int LocalBridgePort { get; }
    public bool IsRunning { get { lock (gate) return lifetime != null; } }

    public V3LocalTunnelBridge(uint localPlayerId, IPEndPoint tunnelEndpoint,
        IEnumerable<(uint PlayerId, ushort GamePortId)> players,
        UdpClient? localSocketOverride = null, UdpClient? tunnelSocketOverride = null)
        : this(new V3TunnelConnection(localPlayerId, tunnelEndpoint, tunnelSocketOverride), players,
            localSocketOverride, ownsConnection: true) { }

    internal V3LocalTunnelBridge(V3TunnelConnection connection, IEnumerable<(uint PlayerId, ushort GamePortId)> players,
        UdpClient? socket = null, bool ownsConnection = false)
    {
        this.connection = connection;
        this.ownsConnection = ownsConnection;
        try
        {
            foreach (var (player, seat) in players)
            {
                if (player == connection.PlayerId) localSeat = seat;
                else peers.Add(seat, player);
            }
            local = socket ?? new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            LocalBridgePort = ((IPEndPoint)local.Client.LocalEndPoint!).Port;
        }
        catch
        {
            if (ownsConnection) connection.Dispose();
            throw;
        }
    }

    public void Start()
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(V3LocalTunnelBridge));
            if (lifetime != null) return;
            var run = new CancellationTokenSource();
            var ct = run.Token;
            try { connection.Attach(data => Receive(data, ct)); }
            catch { run.Dispose(); throw; }
            lifetime = run;
            forwarding = ForwardAsync(forwarding, ct);
        }
    }

    private async Task ForwardAsync(Task previous, CancellationToken ct)
    {
        // A quick Stop/Start must never leave two pending reads on the same UdpClient.
        await previous.ConfigureAwait(false);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var datagram = await local.ReceiveAsync(ct).ConfigureAwait(false);
                var data = datagram.Buffer;
                if (!IPAddress.IsLoopback(datagram.RemoteEndPoint.Address) || data.Length < 4 ||
                    !peers.TryGetValue(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2)), out uint receiver)) continue;
                lock (gate)
                {
                    if (ct.IsCancellationRequested) return;
                    game = datagram.RemoteEndPoint;
                    while (early.TryDequeue(out var queued))
                    {
                        earlyBytes -= queued.Packet.Length;
                        if (queued.Expires > Environment.TickCount64) Deliver(queued.Packet);
                    }
                }
                await connection.SendAsync(receiver, data, ct).ConfigureAwait(false);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { }
            catch (SocketException) { await Task.Delay(50).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (ObjectDisposedException) when (ct.IsCancellationRequested) { return; }
        }
    }

    private void Receive(byte[] data, CancellationToken ct)
    {
        uint sender = BinaryPrimitives.ReadUInt32LittleEndian(data);
        // Routes can outlive a seat assignment. A full roster also lets us check the game header.
        if (localSeat.HasValue)
        {
            if (BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(10)) != localSeat.Value ||
                !peers.TryGetValue(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(8)), out uint peer) ||
                sender != peer) return;
        }
        else if (!peers.ContainsValue(sender)) return;
        lock (gate)
        {
            if (ct.IsCancellationRequested) return;
            if (game != null) { Deliver(data); return; }
            long now = Environment.TickCount64;
            while (early.TryPeek(out var head) && head.Expires <= now)
                earlyBytes -= early.Dequeue().Packet.Length;
            if (early.Count >= MaxEarlyPackets || earlyBytes + data.Length > MaxEarlyBytes) return;
            early.Enqueue((data, now + EarlyLifetimeMs));
            earlyBytes += data.Length;
        }
    }

    // Loopback delivery and the first queue drain share the lock so a live packet cannot overtake them.
    private void Deliver(byte[] packet)
    {
        try { local.Client.SendTo(packet, 8, packet.Length - 8, SocketFlags.None, game!); }
        catch (SocketException) { /* The engine may have closed its UDP socket. */ }
    }

    public void Stop()
    {
        lock (gate)
        {
            if (lifetime == null) return;
            lifetime.Cancel();
            lifetime.Dispose();
            lifetime = null;
            connection.Detach();
            game = null;
            early.Clear();
            earlyBytes = 0;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Stop();
            local.Dispose();
            if (ownsConnection) connection.Dispose();
        }
    }
}
