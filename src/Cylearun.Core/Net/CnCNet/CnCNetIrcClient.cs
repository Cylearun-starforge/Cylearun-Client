using System.Net.Sockets;
using System.Text;

namespace Cylearun.Core.Net.CnCNet;

public sealed class CnCNetIrcClient : IDisposable
{
    private sealed class QueuedLine
    {
        public string Line { get; set; } = string.Empty;
        public string? CoalesceKey { get; init; }
        public Action? BeforeWrite { get; init; }
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly (string Host, int[] Ports)[] servers;
    private readonly int burstCapacity;
    private readonly int refillIntervalMs;
    private readonly SemaphoreSlim writer = new(1);
    private readonly object queueLock = new();
    private readonly List<QueuedLine> queue = new();
    private readonly SemaphoreSlim queueSignal = new(0);
    private readonly Dictionary<string, List<string>> names = new(StringComparer.OrdinalIgnoreCase);

    private TcpClient? socket;
    private CancellationTokenSource? pumpCts;
    private double tokens;
    private long lastRefillTick;
    private bool disposed;

    public bool IsConnected { get; private set; }
    public string CurrentNick { get; private set; } = "";
    public string ConnectedHost { get; private set; } = "";

    public event Action<string>? Connected, Disconnected;
    public event Action<string, IReadOnlyList<string>>? ChannelUsersReceived;
    public event Action<string, string>? UserJoined, UserParted, UserQuit;
    public event Action<string, string, string>? UserKicked, ChatMessageReceived;
    public event Action<string, int, string>? ChannelJoinFailed;
    public event Action<string, string, string, bool>? CtcpReceived;
    /// <summary>Raised for every raw IRC line: (isOutbound, line).</summary>
    public event Action<bool, string>? RawTraffic;

    public CnCNetIrcClient(
        (string Host, int[] Ports)[]? servers = null,
        int burstCapacity = 2,
        int refillIntervalMs = 2000)
    {
        this.servers = servers ?? CnCNetProtocol.DefaultIrcServers;
        this.burstCapacity = Math.Max(1, burstCapacity);
        this.refillIntervalMs = Math.Max(1, refillIntervalMs);
        tokens = this.burstCapacity;
        lastRefillTick = Environment.TickCount64;
    }

    public async Task ConnectAsync(string nickname, string gameVersion, CancellationToken ct = default)
    {
        if (disposed) throw new ObjectDisposedException(nameof(CnCNetIrcClient));
        if (socket != null) throw new InvalidOperationException("Already connecting or connected.");
        Exception? lastError = null;
        foreach (var (host, ports) in servers)
        foreach (var port in ports)
        {
            ct.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var client = new TcpClient();
            socket = client;
            try
            {
                await client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
                CurrentNick = nickname;
                ConnectedHost = host;
                lock (queueLock)
                {
                    tokens = burstCapacity;
                    lastRefillTick = Environment.TickCount64;
                }

                var hash = CnCNetProtocol.CalculateSha1HexLower(nickname + Environment.MachineName)[..9];
                await SendRawAsync($"USER yr.{hash} 0 * :{gameVersion} yr CnCNet", urgent: true).ConfigureAwait(false);
                await SendRawAsync($"NICK {nickname}", urgent: true).ConfigureAwait(false);
                var reader = new StreamReader(client.GetStream(), new UTF8Encoding(false), false);
                names.Clear();
                while (!IsConnected)
                {
                    var line = await reader.ReadLineAsync().WaitAsync(timeout.Token).ConfigureAwait(false);
                    if (line == null) throw new EndOfStreamException();
                    RawTraffic?.Invoke(false, line);
                    await HandleAsync(line).ConfigureAwait(false);
                }

                pumpCts = new CancellationTokenSource();
                _ = PumpOutboundAsync(client, pumpCts.Token);
                _ = ReadAsync(client, reader);
                return;
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
            {
                lastError = ex;
                client.Dispose();
                if (Interlocked.CompareExchange(ref socket, null, client) != client || disposed)
                    throw;
                ct.ThrowIfCancellationRequested();
            }
        }
        throw new IOException("Unable to register with CnCNet IRC.", lastError);
    }

    private async Task PumpOutboundAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && socket == client)
            {
                await queueSignal.WaitAsync(ct).ConfigureAwait(false);
                while (!ct.IsCancellationRequested && socket == client)
                {
                    int waitMs;
                    QueuedLine? next = null;
                    lock (queueLock)
                    {
                        if (queue.Count == 0) break;
                        RefillTokensLocked();
                        double cost = 1.0 + Math.Floor(Encoding.UTF8.GetByteCount(queue[0].Line) / 120.0) * 0.5;
                        cost = Math.Min(cost, burstCapacity);
                        if (tokens >= cost)
                        {
                            tokens -= cost;
                            next = queue[0];
                            queue.RemoveAt(0);
                            waitMs = 0;
                        }
                        else
                        {
                            waitMs = Math.Max(5, (int)Math.Ceiling((cost - tokens) * refillIntervalMs));
                        }
                    }

                    if (next == null)
                    {
                        await Task.Delay(waitMs, ct).ConfigureAwait(false);
                        continue;
                    }

                    try
                    {
                        await WriteWireAsync(client, next.Line, next.BeforeWrite).ConfigureAwait(false);
                        next.Completion.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        next.Completion.TrySetException(ex);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private void RefillTokensLocked()
    {
        long now = Environment.TickCount64;
        long elapsed = now - lastRefillTick;
        if (elapsed <= 0) return;
        tokens = Math.Min(burstCapacity, tokens + elapsed / (double)refillIntervalMs);
        lastRefillTick = now;
    }

    private async Task ReadAsync(TcpClient client, StreamReader reader)
    {
        string reason = "Connection closed";
        try
        {
            using (reader)
                while (await reader.ReadLineAsync().ConfigureAwait(false) is string line && socket == client)
                {
                    RawTraffic?.Invoke(false, line);
                    await HandleAsync(line).ConfigureAwait(false);
                }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            reason = ex.Message;
        }
        finally { Close(client, reason); }
    }

    private async Task HandleAsync(string line)
    {
        string nick = "";
        if (line.StartsWith(':'))
        {
            int end = line.IndexOf(' ');
            if (end < 1) return;
            nick = line[1..end].Split('!')[0];
            line = line[(end + 1)..];
        }
        int trailing = line.IndexOf(" :", StringComparison.Ordinal);
        var args = (trailing < 0 ? line : line[..trailing]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (args.Length == 0) return;
        string text = trailing < 0 ? args[^1] : line[(trailing + 2)..];
        string target = args.Length > 1 ? args[1] : text;
        switch (args[0])
        {
            case "PING":
                await SendRawAsync("PONG :" + text, urgent: true).ConfigureAwait(false);
                break;
            case "ERROR": throw new IOException(text);
            case "001":
                CurrentNick = target;
                IsConnected = true;
                Connected?.Invoke(text);
                break;
            case "433" when !IsConnected:
                CurrentNick = CurrentNick[..Math.Min(CurrentNick.Length, 11)] + Random.Shared.Next(1000, 10000);
                await SendRawAsync("NICK " + CurrentNick, urgent: true).ConfigureAwait(false);
                break;
            case "353" when args.Length >= 4:
                if (!names.TryGetValue(args[3], out var list)) names[args[3]] = list = new();
                list.AddRange(text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(n => n.TrimStart('@', '+', '%', '~', '&')));
                break;
            case "366" when args.Length >= 3:
                names.Remove(args[2], out var users);
                ChannelUsersReceived?.Invoke(args[2], users?.ToArray() ?? Array.Empty<string>());
                break;
            case "JOIN": UserJoined?.Invoke(target, nick); break;
            case "PART": UserParted?.Invoke(target, nick); break;
            case "QUIT": UserQuit?.Invoke(nick, text); break;
            case "KICK" when args.Length >= 3: UserKicked?.Invoke(target, args[2], nick); break;
            case "PRIVMSG":
            case "NOTICE":
                if (text.Length >= 2 && text[0] == '\u0001' && text[^1] == '\u0001')
                    CtcpReceived?.Invoke(target, nick, text[1..^1], args[0] == "NOTICE");
                else ChatMessageReceived?.Invoke(target, nick, text);
                break;
            default:
                if (args.Length >= 3 && int.TryParse(args[0], out int code) &&
                    code is 403 or 405 or 437 or 471 or 473 or 474 or 475 or 476 or 477 or 489)
                    ChannelJoinFailed?.Invoke(args[2], code, text);
                break;
        }
    }

    public Task JoinChannelAsync(string channel, string? key = null) =>
        SendQueuedAsync("JOIN " + channel + (string.IsNullOrEmpty(key) ? "" : " " + key));
    public Task PartChannelAsync(string channel) => SendQueuedAsync("PART " + channel);
    public Task SendChatAsync(string target, string text) => SendQueuedAsync($"PRIVMSG {target} :{text}");
    public Task SendCtcpNoticeAsync(string target, string payload, string? coalesceKey = null) =>
        SendQueuedAsync($"NOTICE {target} :\u0001{payload}\u0001", coalesceKey);

    internal Task SendCheckedNoticeAsync(string target, string payload, Action beforeWrite) =>
        QueueLineAsync($"NOTICE {target} :\u0001{payload}\u0001", null, default, beforeWrite);

    internal Task KickAsync(string channel, string nick, Action beforeWrite) =>
        QueueLineAsync($"KICK {channel} {nick} :Removed by host", null, default, beforeWrite);

    public Task SendQueuedAsync(string line, string? coalesceKey = null, CancellationToken ct = default) =>
        QueueLineAsync(line, coalesceKey, ct, null);

    private Task QueueLineAsync(string line, string? coalesceKey, CancellationToken ct, Action? beforeWrite)
    {
        ValidateIrcLine(line);
        if (socket == null) throw new InvalidOperationException("IRC disconnected.");
        ct.ThrowIfCancellationRequested();

        if (!IsConnected && beforeWrite != null) throw new InvalidOperationException("IRC disconnected.");
        if (!IsConnected)
            return SendRawAsync(line, urgent: true);

        QueuedLine item;
        lock (queueLock)
        {
            if (!string.IsNullOrEmpty(coalesceKey))
            {
                var existing = queue.FirstOrDefault(q => q.CoalesceKey == coalesceKey);
                if (existing != null)
                {
                    existing.Line = line;
                    return existing.Completion.Task;
                }
            }

            item = new QueuedLine { Line = line, CoalesceKey = coalesceKey, BeforeWrite = beforeWrite };
            queue.Add(item);
            queueSignal.Release();
        }

        return ct.CanBeCanceled ? item.Completion.Task.WaitAsync(ct) : item.Completion.Task;
    }

    public async Task SendRawAsync(string line, bool urgent = false)
    {
        ValidateIrcLine(line);
        var client = socket ?? throw new InvalidOperationException("IRC disconnected.");
        if (!urgent)
        {
            await SendQueuedAsync(line).ConfigureAwait(false);
            return;
        }

        await WriteWireAsync(client, line).ConfigureAwait(false);
    }

    private async Task WriteWireAsync(TcpClient client, string line, Action? beforeWrite = null)
    {
        await writer.WaitAsync().ConfigureAwait(false);
        try
        {
            if (client != socket) throw new IOException("IRC session ended.");
            beforeWrite?.Invoke();
            RawTraffic?.Invoke(true, line);
            await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n")).ConfigureAwait(false);
        }
        finally { writer.Release(); }
    }

    private static void ValidateIrcLine(string line)
    {
        if (line.Contains('\r') || line.Contains('\n') || line.Contains('\0') || Encoding.UTF8.GetByteCount(line) > 510)
            throw new ArgumentException("Invalid IRC line.", nameof(line));
    }

    private void Close(TcpClient client, string reason)
    {
        if (Interlocked.CompareExchange(ref socket, null, client) != client) return;
        try { pumpCts?.Cancel(); } catch { }
        pumpCts?.Dispose();
        pumpCts = null;

        List<QueuedLine> pending;
        lock (queueLock)
        {
            pending = new List<QueuedLine>(queue);
            queue.Clear();
        }
        foreach (var item in pending)
            item.Completion.TrySetCanceled();

        client.Dispose();
        IsConnected = false;
        ConnectedHost = "";
        Disconnected?.Invoke(reason);
    }

    public async Task DisconnectAsync(string? quitMessage = null)
    {
        if (socket is not { } client) return;
        try
        {
            if (IsConnected) await SendRawAsync("QUIT :" + (quitMessage ?? "Leaving"), urgent: true).ConfigureAwait(false);
        }
        finally { Close(client, quitMessage ?? "Disconnected"); }
    }

    public void Dispose()
    {
        disposed = true;
        if (socket is { } client) Close(client, "Disposed");
    }
}
