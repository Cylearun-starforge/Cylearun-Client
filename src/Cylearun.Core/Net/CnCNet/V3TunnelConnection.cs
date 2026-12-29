using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Cylearun.Core.Net.CnCNet;

/// <summary>One room owns the relay mapping. Each game borrows it until its bridge stops.</summary>
internal sealed class V3TunnelConnection : IDisposable
{
    private readonly UdpClient socket;
    private readonly IPEndPoint endpoint;
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly byte[] registration = new byte[8];
    private volatile Action<byte[]>? receive;
    private bool released;

    internal uint PlayerId { get; }

    internal V3TunnelConnection(uint playerId, IPEndPoint endpoint, UdpClient? socket = null)
    {
        PlayerId = playerId;
        this.endpoint = endpoint;
        this.socket = socket ?? new UdpClient(0);
        // Rowtag registers [sender, 0]. A [sender, sender] datagram is ignored.
        BinaryPrimitives.WriteUInt32LittleEndian(registration, playerId);
        _ = ReceiveAsync(lifetime.Token);
        _ = KeepAliveAsync(lifetime.Token);
    }

    internal bool Matches(uint id, IPEndPoint relay) => id == PlayerId && endpoint.Equals(relay);

    internal void Attach(Action<byte[]> handler)
    {
        lock (gate)
        {
            if (released) throw new ObjectDisposedException(nameof(V3TunnelConnection));
            if (receive != null) throw new InvalidOperationException("上一局游戏仍在使用中继，请先退出游戏。");
            receive = handler;
            Register();
        }
    }

    private void Register()
    {
        try { socket.Send(registration, registration.Length, endpoint); }
        catch (SocketException) { /* Retry at the next interval. */ }
    }

    private async Task KeepAliveAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                lock (gate)
                {
                    if (!ct.IsCancellationRequested && receive != null) Register();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    internal ValueTask<int> SendAsync(uint receiverId, byte[] payload, CancellationToken ct)
    {
        var packet = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet, PlayerId);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), receiverId);
        payload.CopyTo(packet, 8);
        return socket.SendAsync(packet, endpoint, ct);
    }

    // Keep exactly one receive loop even between games. Discard packets while there is no bridge.
    private async Task ReceiveAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var packet = await socket.ReceiveAsync(ct).ConfigureAwait(false);
                if (endpoint.Equals(packet.RemoteEndPoint) && packet.Buffer.Length >= 12 &&
                    BinaryPrimitives.ReadUInt32LittleEndian(packet.Buffer.AsSpan(4)) == PlayerId)
                    receive?.Invoke(packet.Buffer);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { }
            catch (SocketException) { await Task.Delay(50).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (ObjectDisposedException) when (ct.IsCancellationRequested) { return; }
        }
    }

    internal void Detach()
    {
        lock (gate)
        {
            receive = null;
            if (released) Close();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (released) return;
            released = true;
            if (receive == null) Close();
        }
    }

    private void Close()
    {
        lifetime.Cancel();
        socket.Dispose();
        lifetime.Dispose();
    }
}
