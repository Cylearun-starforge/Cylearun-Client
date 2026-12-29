using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

[assembly: InternalsVisibleTo("Cylearun.Core.Tests")]

namespace Cylearun.Core.Net.CnCNet;

public sealed class CnCNetIrcClient : IDisposable
{
    // Keep a writer bound to the same transport for the whole connection, including login and reconnect.
    private sealed class Connection : IDisposable
    {
        public TcpClient Tcp { get; } = new();
        public Stream? Transport { get; set; }

        public void Dispose()
        {
            Tcp.Dispose();
            Transport?.Dispose();
        }
    }

    private sealed class QueuedLine
    {
        public string Line { get; set; } = string.Empty;
        public string? CoalesceKey { get; init; }
        public Action? BeforeWrite { get; init; }
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly (string Host, int[] Ports)[] servers;
    private readonly bool useTls;
    private readonly Func<NetworkCredential>? credentials;
    private readonly int burstCapacity;
    private readonly int refillIntervalMs;
    private readonly SemaphoreSlim writer = new(1);
    private readonly object queueLock = new();
    private readonly List<QueuedLine> queue = new();
    private readonly SemaphoreSlim queueSignal = new(0);
    private readonly Dictionary<string, List<string>> names = new(StringComparer.OrdinalIgnoreCase);

    private Connection? socket;
    private CancellationTokenSource? pumpCts;
    private double tokens;
    private long lastRefillTick;
    private bool disposed;

    public bool IsConnected { get; private set; }
    public string CurrentNick { get; private set; } = "";
    public string ConnectedHost { get; private set; } = "";
    public string? AuthenticatedAccount { get; private set; }
    internal bool RequiresCredentials => credentials != null;
    internal X509Certificate2? TrustedLoopbackCertificate { get; init; }

    public event Action<string>? Connected, Disconnected;
    public event Action<string, IReadOnlyList<string>>? ChannelUsersReceived;
    public event Action<string, string>? UserJoined, UserParted, UserQuit, UserRenamed;
    public event Action<string, string, string>? UserKicked, ChatMessageReceived;
    public event Action<string, int, string>? ChannelJoinFailed;
    public event Action<string, string, string, bool>? CtcpReceived;
    /// <summary>Diagnostic IRC traffic (isOutbound, line), excluding account negotiation and channel keys.</summary>
    public event Action<bool, string>? RawTraffic;

    public CnCNetIrcClient(
        (string Host, int[] Ports)[]? servers = null,
        int burstCapacity = 2,
        int refillIntervalMs = 2000,
        bool useTls = false,
        Func<NetworkCredential>? credentials = null)
    {
        if (credentials != null)
        {
            if (!useTls || servers is not { Length: 1 } || servers[0].Ports is not { Length: > 0 } ||
                Uri.CheckHostName(servers[0].Host) == UriHostNameType.Unknown)
                throw new ArgumentException("IRC credentials require TLS and a single explicit private server.", nameof(servers));

            // Bind the credentials to this endpoint even if the caller later edits its settings.
            var (host, ports) = servers[0];
            if (!IPAddress.TryParse(host, out _))
                host = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host);
            if (CnCNetProtocol.IsPublicIrcHost(host))
                throw new ArgumentException("IRC credentials cannot be used on the public network.", nameof(servers));
            servers = new[] { (host, ports.ToArray()) };
        }
        this.servers = servers ?? CnCNetProtocol.DefaultIrcServers;
        this.useTls = useTls;
        this.credentials = credentials;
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
            var client = new Connection();
            if (Interlocked.CompareExchange(ref socket, client, null) != null)
            {
                client.Dispose();
                throw new InvalidOperationException("Already connecting or connected.");
            }
            try
            {
                await client.Tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
                Stream transport = client.Tcp.GetStream();
                if (useTls)
                {
                    var tls = new SslStream(transport);
                    var options = new SslClientAuthenticationOptions { TargetHost = host };
                    // Tests can trust one self-signed loopback leaf without changing the OS trust store.
                    if (TrustedLoopbackCertificate is { } trusted && host is "127.0.0.1" or "::1")
                        options.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                            certificate != null && chain != null &&
                            (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0 &&
                            chain.ChainStatus.All(s => s.Status == X509ChainStatusFlags.UntrustedRoot) &&
                            trusted.RawData.AsSpan().SequenceEqual(certificate.GetRawCertData());
                    try { await tls.AuthenticateAsClientAsync(options, timeout.Token).ConfigureAwait(false); }
                    catch
                    {
                        tls.Dispose();
                        throw;
                    }
                    transport = tls;
                }
                client.Transport = transport;
                CurrentNick = nickname;
                ConnectedHost = host;
                lock (queueLock)
                {
                    tokens = burstCapacity;
                    lastRefillTick = Environment.TickCount64;
                }

                var hash = CnCNetProtocol.CalculateSha1HexLower(nickname + Environment.MachineName)[..9];
                var userLine = $"USER yr.{hash} 0 * :{gameVersion} yr CnCNet";
                IrcSaslLogin? login = null;
                if (credentials == null)
                {
                    await SendRawAsync(userLine, urgent: true).ConfigureAwait(false);
                    await SendRawAsync($"NICK {nickname}", urgent: true).ConfigureAwait(false);
                }
                else
                {
                    Task SendLoginLine(string line)
                    {
                        ValidateIrcLine(line);
                        return WriteWireAsync(client, line, sensitive: true, ct: timeout.Token);
                    }

                    login = new IrcSaslLogin(credentials, SendLoginLine, nickname, userLine);
                    await SendLoginLine("CAP LS 302").ConfigureAwait(false);
                }
                var reader = new StreamReader(transport, new UTF8Encoding(false), false);
                names.Clear();
                while (!IsConnected)
                {
                    var line = await reader.ReadLineAsync().WaitAsync(timeout.Token).ConfigureAwait(false);
                    if (line == null) throw new EndOfStreamException();
                    if (login == null) RawTraffic?.Invoke(false, DiagnosticLine(line, false));
                    await HandleAsync(line, login).ConfigureAwait(false);
                }

                pumpCts = new CancellationTokenSource();
                _ = PumpOutboundAsync(client, pumpCts.Token);
                _ = ReadAsync(client, reader);
                return;
            }
            catch (Exception ex)
            {
                lastError = ex;
                client.Dispose();
                if (Interlocked.CompareExchange(ref socket, null, client) != client || disposed)
                    throw;
                IsConnected = false;
                AuthenticatedAccount = null;
                ConnectedHost = "";
                ct.ThrowIfCancellationRequested();
                if (ex is not (SocketException or IOException or OperationCanceledException or AuthenticationException))
                    throw;
                // Never submit the same credentials to another port after a TLS or login failure.
                if (credentials != null && (client.Transport != null || ex is AuthenticationException))
                    throw new IOException("IRC account login failed. Check TLS, SASL PLAIN support and credentials.", ex);
            }
        }
        throw new IOException("Unable to register with CnCNet IRC.", lastError);
    }

    private async Task PumpOutboundAsync(Connection client, CancellationToken ct)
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

    private async Task ReadAsync(Connection client, StreamReader reader)
    {
        string reason = "Connection closed";
        try
        {
            using (reader)
                while (await reader.ReadLineAsync().ConfigureAwait(false) is string line && socket == client)
                {
                    RawTraffic?.Invoke(false, DiagnosticLine(line, false));
                    await HandleAsync(line).ConfigureAwait(false);
                }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            reason = ex.Message;
        }
        finally { Close(client, reason); }
    }

    private async Task HandleAsync(string line, IrcSaslLogin? login = null)
    {
        if (line.StartsWith('@'))
        {
            int end = line.IndexOf(' ');
            if (end < 1) return;
            line = line[(end + 1)..].TrimStart(' ');
        }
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
        if (login != null && args[0] is not ("PING" or "433"))
        {
            await login.ReceiveAsync(args, text).ConfigureAwait(false);
            if (args[0] != "001") return;
            AuthenticatedAccount = login.Account;
        }
        switch (args[0])
        {
            case "PING":
                await SendRawAsync("PONG :" + text, urgent: true).ConfigureAwait(false);
                break;
            case "ERROR": throw new IOException(text);
            case "901" when AuthenticatedAccount != null:
            case "ACCOUNT" when AuthenticatedAccount != null && nick.Equals(CurrentNick, StringComparison.OrdinalIgnoreCase)
                && !text.Equals(AuthenticatedAccount, StringComparison.OrdinalIgnoreCase):
                throw new IOException("IRC account session ended.");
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
            case "NICK" when IsConnected && nick.Length > 0 && text.Length > 0:
                if (nick.Equals(CurrentNick, StringComparison.OrdinalIgnoreCase)) CurrentNick = text;
                foreach (var pending in names.Values)
                    for (int i = 0; i < pending.Count; i++)
                        if (pending[i].Equals(nick, StringComparison.OrdinalIgnoreCase)) pending[i] = text;
                UserRenamed?.Invoke(nick, text);
                break;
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
    private static string NoticeLine(string target, string payload) => $"NOTICE {target} :\u0001{payload}\u0001";

    internal static bool FitsRoomNotice(string target, string payload)
    {
        // Reserve space for the server's ":nick!user@host " prefix in the forwarded line.
        const int prefixAllowance = 64;
        return Encoding.UTF8.GetByteCount(NoticeLine(target, payload)) <= 510 - prefixAllowance;
    }

    public Task SendCtcpNoticeAsync(string target, string payload, string? coalesceKey = null) =>
        SendQueuedAsync(NoticeLine(target, payload), coalesceKey);

    internal Task SendCheckedNoticeAsync(string target, string payload, Action beforeWrite) =>
        QueueLineAsync(NoticeLine(target, payload), null, default, beforeWrite);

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

    private async Task WriteWireAsync(Connection client, string line, Action? beforeWrite = null,
        bool sensitive = false, CancellationToken ct = default)
    {
        await writer.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (client != socket || client.Transport == null) throw new IOException("IRC session ended.");
            beforeWrite?.Invoke();
            if (!sensitive && (credentials == null || IsConnected)) RawTraffic?.Invoke(true, DiagnosticLine(line, true));
            await client.Transport.WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), ct).ConfigureAwait(false);
        }
        finally { writer.Release(); }
    }

    private static string DiagnosticLine(string line, bool outbound)
    {
        var fields = line.Split(' ', 7, StringSplitOptions.RemoveEmptyEntries);
        int command = line.StartsWith('@') ? 1 : 0;
        if (command < fields.Length && fields[command].StartsWith(':')) command++;
        if (command >= fields.Length) return line;
        // A combined MODE can put the key anywhere among its arguments. Keep the flags only.
        int firstPrivate = fields[command].ToUpperInvariant() switch
        {
            "PASS" or "AUTHENTICATE" => command + 1,
            "JOIN" when outbound => command + 2,
            "MODE" when fields.Length > command + 2 && fields[command + 2].Contains('k') => command + 3,
            "324" when fields.Length > command + 3 && fields[command + 3].Contains('k') => command + 4,
            _ => fields.Length
        };
        return firstPrivate < fields.Length ? string.Join(" ", fields, 0, firstPrivate) + " [redacted]" : line;
    }

    private static void ValidateIrcLine(string line)
    {
        if (line.Contains('\r') || line.Contains('\n') || line.Contains('\0') || Encoding.UTF8.GetByteCount(line) > 510)
            throw new ArgumentException("Invalid IRC line.", nameof(line));
    }

    private void Close(Connection client, string reason)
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
        AuthenticatedAccount = null;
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
