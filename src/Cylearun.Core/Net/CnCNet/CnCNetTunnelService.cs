using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cylearun.Core.Net.CnCNet;

public sealed class CnCNetTunnelInfo
{
    internal CnCNetTunnelInfo Copy() => (CnCNetTunnelInfo)MemberwiseClone();

    public string Address { get; set; } = "";
    public int Port { get; set; }
    public string Country { get; set; } = "";
    public string CountryCode { get; set; } = "";
    public string Name { get; set; } = "";
    public bool RequiresPassword { get; set; }
    public int Clients { get; set; }
    public int MaxClients { get; set; }
    public bool Official { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public int Version { get; set; } = 2;
    public int PingMs { get; set; } = -1;
    public string EndpointKey => $"{Address}:{Port}";
    public string DisplayText => $"[{CountryCode}] {Name} ({(PingMs > 0 ? PingMs + "ms" : "--")}) [v{Version}]";
}

public sealed class CnCNetTunnelService
{
    private static readonly HttpClient DefaultClient = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(8) };

    private readonly HttpClient http;
    private readonly CnCNetNetworkProfile profile;

    public CnCNetTunnelService(HttpClient? client = null, CnCNetNetworkProfile? profile = null)
    {
        http = client ?? DefaultClient;
        this.profile = profile ?? CnCNetNetworkProfile.Public;
    }

    public static IReadOnlyList<CnCNetTunnelInfo> ParseMasterList(string rawContent)
    {
        static int Number(string? s) => int.TryParse(s, out var n) ? n : 0;
        static double Coordinate(string? s) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0;
        var result = new List<CnCNetTunnelInfo>();
        using var reader = new StringReader(rawContent);
        while (reader.ReadLine() is string line)
        {
            var p = line.Split(';', StringSplitOptions.TrimEntries);
            if (p.Length < 8 || p[0].StartsWith("address", StringComparison.OrdinalIgnoreCase)) continue;
            var endpoint = p[0].Split(':', StringSplitOptions.TrimEntries);
            int version = p.Length > 10 && p[10] != "" ? Number(p[10]) : 2;
            if (endpoint.Length != 2 || Uri.CheckHostName(endpoint[0]) == UriHostNameType.Unknown
                || !ushort.TryParse(endpoint[1], out ushort port) || port == 0 || version is not (2 or 3)
                || !(p[4] == "0" || p[4] == "" || p[4].Equals("false", StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(new CnCNetTunnelInfo
            {
                Address = endpoint[0], Port = port, Country = p[1], CountryCode = p[2], Name = p[3],
                Clients = Number(p[5]), MaxClients = Number(p[6]), Official = Number(p[7]) > 0 || p[7].Equals("true", StringComparison.OrdinalIgnoreCase),
                Latitude = Coordinate(p.ElementAtOrDefault(8)), Longitude = Coordinate(p.ElementAtOrDefault(9)), Version = version
            });
        }
        return result;
    }

    private async Task<IReadOnlyList<CnCNetTunnelInfo>> GetTunnelListAsync(string? cacheFilePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (profile.StaticTunnel is { } relay)
        {
            return new[]
            {
                new CnCNetTunnelInfo
                {
                    Address = relay.Host, Port = relay.Port, Version = 3,
                    Name = $"{relay.Host}:{relay.Port}", CountryCode = "自建"
                }
            };
        }

        // Both cache writes and offline reads must stay within this IRC network and directory.
        if (!profile.IsDefault && !string.IsNullOrWhiteSpace(cacheFilePath))
        {
            string identity = $"{profile.UseTls}:{profile.IrcHost}:{profile.IrcPort}\n{profile.MasterList!.AbsoluteUri}";
            cacheFilePath += "." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32];
        }

        try
        {
            var raw = await http.GetStringAsync(profile.MasterList, ct).ConfigureAwait(false);
            var list = ParseMasterList(raw);
            if (list.Count == 0) throw new InvalidDataException("Empty tunnel list.");
            if (!string.IsNullOrWhiteSpace(cacheFilePath))
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cacheFilePath))!);
                    await File.WriteAllTextAsync(cacheFilePath, raw, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Optional cache. */ }
            }
            return list;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && File.Exists(cacheFilePath)
            && ex is HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            return ParseMasterList(await File.ReadAllTextAsync(cacheFilePath!, ct).ConfigureAwait(false));
        }
    }

    public async Task<IReadOnlyList<CnCNetTunnelInfo>> FetchAndPingTunnelsAsync(string? cacheFilePath = null,
        int maxPingCount = 24, CancellationToken ct = default)
    {
        var list = await GetTunnelListAsync(cacheFilePath, ct).ConfigureAwait(false);
        using var gate = new SemaphoreSlim(8);
        var candidates = list.OrderByDescending(t => t.Official).ThenByDescending(t => t.Version).Take(maxPingCount);
        await Task.WhenAll(candidates.Select(async t =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try { t.PingMs = await ProbeAsync(t, ct).ConfigureAwait(false); }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
        return list.OrderBy(t => t.PingMs > 0 ? t.PingMs : int.MaxValue)
            .ThenByDescending(t => t.Official).ThenBy(t => t.Clients).ToArray();
    }

    internal static async Task<IPAddress> ResolveAsync(string address, CancellationToken ct) =>
        (await Dns.GetHostAddressesAsync(address, ct).ConfigureAwait(false))
            .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork)
            ?? throw new SocketException((int)SocketError.HostNotFound);

    private static async Task<int> ProbeAsync(CnCNetTunnelInfo t, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(1200);
        try
        {
            using var udp = new UdpClient();
            udp.Connect(await ResolveAsync(t.Address, timeout.Token).ConfigureAwait(false), t.Port);
            // Rowtag 4.2.x echoes the first 12 bytes for V2 and V3. Keep both route IDs zero.
            var packet = new byte[50];
            Random.Shared.NextBytes(packet.AsSpan(8, 4));
            var watch = Stopwatch.StartNew();
            await udp.SendAsync(packet, timeout.Token).ConfigureAwait(false);
            while (true)
            {
                var response = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                if (t.Version == 2 && response.Buffer.Length != 12) continue;
                if (response.Buffer.AsSpan().StartsWith(packet.AsSpan(0, 12)))
                    return Math.Max(1, (int)watch.ElapsedMilliseconds);
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
        }
        if (t.Version == 3) return -1;
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(t.Address, 1000).WaitAsync(ct).ConfigureAwait(false);
            return reply.Status == IPStatus.Success ? Math.Max(1, (int)reply.RoundtripTime) : -1;
        }
        catch (PingException) { return -1; }
    }

    public async Task<int[]> RequestV2PortsAsync(CnCNetTunnelInfo tunnel, int clientCount, CancellationToken ct = default)
    {
        if (clientCount is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(clientCount));
        var url = new UriBuilder("http", tunnel.Address, tunnel.Port, "request") { Query = $"clients={clientCount}" };
        string response = await http.GetStringAsync(url.Uri, ct).ConfigureAwait(false);
        var ports = JsonSerializer.Deserialize<int[]>(response);
        if (ports == null || ports.Length != clientCount)
            throw new InvalidDataException("Invalid V2 tunnel ports.");
        var seen = new HashSet<int>();
        for (int i = 0; i < ports.Length; i++)
            if (!TryNormalizeV2Port(ports[i], out ports[i]) || !seen.Add(ports[i]))
                throw new InvalidDataException("Invalid or duplicate V2 tunnel port.");
        return ports;
    }

    internal static bool TryNormalizeV2Port(int value, out int port)
    {
        // Rowtag sends signed shorts. STARTV2 and spawn.ini use the same 16 bits as unsigned IDs.
        port = value is >= short.MinValue and <= ushort.MaxValue ? unchecked((ushort)value) : 0;
        return port != 0;
    }
}
