using System.Net.Sockets;
using System.Text;

namespace Cylearun.Core.Net.CnCNet;

public sealed class CnCNetIrcClient : IDisposable
{
    private readonly (string Host, int[] Ports)[] servers;
    private readonly SemaphoreSlim normal = new(1), writer = new(1);
    private readonly Dictionary<string, List<string>> names = new(StringComparer.OrdinalIgnoreCase);
    private TcpClient? socket;
    private long nextWrite;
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

    public CnCNetIrcClient((string Host, int[] Ports)[]? servers = null) =>
        this.servers = servers ?? CnCNetProtocol.DefaultIrcServers;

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
                var hash = CnCNetProtocol.CalculateSha1HexLower(nickname + Environment.MachineName)[..9];
                await SendRawAsync($"USER yr.{hash} 0 * :{gameVersion} yr CnCNet").ConfigureAwait(false);
                await SendRawAsync($"NICK {nickname}").ConfigureAwait(false);
                var reader = new StreamReader(client.GetStream(), new UTF8Encoding(false), false);
                names.Clear();
                while (!IsConnected)
                {
                    var line = await reader.ReadLineAsync().WaitAsync(timeout.Token).ConfigureAwait(false);
                    if (line == null) throw new EndOfStreamException();
                    await HandleAsync(line).ConfigureAwait(false);
                }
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

    private async Task ReadAsync(TcpClient client, StreamReader reader)
    {
        string reason = "Connection closed";
        try
        {
            using (reader)
                while (await reader.ReadLineAsync().ConfigureAwait(false) is string line && socket == client)
                    await HandleAsync(line).ConfigureAwait(false);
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
                await SendRawAsync("PONG :" + text, true).ConfigureAwait(false);
                break;
            case "ERROR": throw new IOException(text);
            case "001":
                CurrentNick = target;
                IsConnected = true;
                Connected?.Invoke(text);
                break;
            case "433" when !IsConnected:
                CurrentNick = CurrentNick[..Math.Min(CurrentNick.Length, 11)] + Random.Shared.Next(1000, 10000);
                await SendRawAsync("NICK " + CurrentNick).ConfigureAwait(false);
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
        SendRawAsync("JOIN " + channel + (string.IsNullOrEmpty(key) ? "" : " " + key));
    public Task PartChannelAsync(string channel) => SendRawAsync("PART " + channel);
    public Task SendChatAsync(string target, string text) => SendRawAsync($"PRIVMSG {target} :{text}");
    public Task SendCtcpNoticeAsync(string target, string payload) => SendRawAsync($"NOTICE {target} :\u0001{payload}\u0001");

    public async Task SendRawAsync(string line, bool urgent = false)
    {
        if (line.Contains('\r') || line.Contains('\n') || line.Contains('\0') || Encoding.UTF8.GetByteCount(line) > 510)
            throw new ArgumentException("Invalid IRC line.", nameof(line));
        var client = socket ?? throw new InvalidOperationException("IRC disconnected.");
        if (!urgent) await normal.WaitAsync().ConfigureAwait(false);
        try
        {
            long delay = nextWrite - Environment.TickCount64;
            if (!urgent && delay > 0) await Task.Delay((int)delay).ConfigureAwait(false);
            await writer.WaitAsync().ConfigureAwait(false);
            try
            {
                if (client != socket) throw new IOException("IRC session ended.");
                await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n")).ConfigureAwait(false);
                if (!urgent) nextWrite = Environment.TickCount64 + 180;
            }
            finally { writer.Release(); }
        }
        finally { if (!urgent) normal.Release(); }
    }

    private void Close(TcpClient client, string reason)
    {
        if (Interlocked.CompareExchange(ref socket, null, client) != client) return;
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
            if (IsConnected) await SendRawAsync("QUIT :" + (quitMessage ?? "Leaving"), true).ConfigureAwait(false);
        }
        finally { Close(client, quitMessage ?? "Disconnected"); }
    }

    public void Dispose()
    {
        disposed = true;
        if (socket is { } client) Close(client, "Disposed");
    }
}
