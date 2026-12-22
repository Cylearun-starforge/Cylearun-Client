using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Cylearun.Core.Net.CnCNet;

public sealed class V3LocalTunnelBridge : IDisposable
{
    private readonly uint localId;
    private readonly IPEndPoint endpoint;
    private readonly Dictionary<ushort, uint> peers;
    private readonly UdpClient local, tunnel;
    private readonly object gate = new();
    private CancellationTokenSource? lifetime;
    private volatile IPEndPoint? game;
    private bool disposed;
    public int LocalBridgePort { get; }
    public bool IsRunning { get { lock (gate) return lifetime != null; } }

    public V3LocalTunnelBridge(uint localPlayerId, IPEndPoint tunnelEndpoint,
        IEnumerable<(uint PlayerId, ushort GamePortId)> players,
        UdpClient? localSocketOverride = null, UdpClient? tunnelSocketOverride = null)
    {
        localId = localPlayerId;
        endpoint = tunnelEndpoint;
        peers = players.Where(p => p.PlayerId != localId).ToDictionary(p => p.GamePortId, p => p.PlayerId);
        local = localSocketOverride ?? new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        tunnel = tunnelSocketOverride ?? new UdpClient(0);
        LocalBridgePort = ((IPEndPoint)local.Client.LocalEndPoint!).Port;
    }

    public void Start()
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(V3LocalTunnelBridge));
            if (lifetime != null) return;
            lifetime = new CancellationTokenSource();
            var ct = lifetime.Token;
            _ = KeepAliveAsync(ct);
            _ = ForwardAsync(local, true, ct);
            _ = ForwardAsync(tunnel, false, ct);
        }
    }

    private byte[] Frame(uint receiver, byte[] payload)
    {
        var packet = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet, localId);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), receiver);
        payload.CopyTo(packet, 8);
        return packet;
    }

    private async Task KeepAliveAsync(CancellationToken ct)
    {
        var packet = Frame(localId, Array.Empty<byte>());
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try { await tunnel.SendAsync(packet, endpoint, ct).ConfigureAwait(false); }
                catch (SocketException) { /* Retry on next interval. */ }
                await Task.Delay(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (ct.IsCancellationRequested) { }
    }

    private async Task ForwardAsync(UdpClient source, bool outbound, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var datagram = await source.ReceiveAsync(ct).ConfigureAwait(false);
                var data = datagram.Buffer;
                if (outbound)
                {
                    if (!IPAddress.IsLoopback(datagram.RemoteEndPoint.Address) || data.Length < 4 ||
                        !peers.TryGetValue(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(2)), out uint receiver)) continue;
                    game = datagram.RemoteEndPoint;
                    await tunnel.SendAsync(Frame(receiver, data), endpoint, ct).ConfigureAwait(false);
                }
                else
                {
                    var destination = game;
                    if (destination == null || !endpoint.Equals(datagram.RemoteEndPoint) || data.Length < 8 ||
                        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)) != localId ||
                        !peers.ContainsValue(BinaryPrimitives.ReadUInt32LittleEndian(data))) continue;
                    await local.SendAsync(data.AsMemory(8), destination, ct).ConfigureAwait(false);
                }
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { }
            catch (SocketException) { await Task.Delay(50).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (ObjectDisposedException) when (ct.IsCancellationRequested) { return; }
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
            game = null;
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
            tunnel.Dispose();
        }
    }
}
