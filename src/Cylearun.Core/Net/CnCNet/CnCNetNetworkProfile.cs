using System.Globalization;
using System.Net;
using System.Text;
using Tomlyn;

namespace Cylearun.Core.Net.CnCNet;

public sealed class CnCNetNetworkProfile
{
    public static CnCNetNetworkProfile Public { get; } = new() { MasterList = new Uri(CnCNetProtocol.MasterTunnelListUrl) };

    public bool IsDefault => IrcHost == null;
    public bool UsesPublicIrc => IrcHost == null || CnCNetProtocol.IsPublicIrcHost(IrcHost);
    public string? Account { get; private init; }
    public string? IrcHost { get; private init; }
    public int IrcPort { get; private init; }
    public bool UseTls { get; private init; }
    internal (string Host, int Port)? StaticTunnel { get; private init; }
    internal Uri? MasterList { get; private init; }

    private CnCNetNetworkProfile() { }

    public static CnCNetNetworkProfile Load(string path)
    {
        string text;
        try { text = File.ReadAllText(path, new UTF8Encoding(false, true)); }
        catch (FileNotFoundException) { return Public; }
        catch (DirectoryNotFoundException) { return Public; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidDataException("无法读取 cncnet.toml，请检查文件和权限。");
        }

        try { return Parse(text); }
        // Parser diagnostics may include the full line, including a misplaced password.
        catch (Exception ex) when (ex is TomlException or ArgumentException or FormatException) { throw InvalidConfig(); }
    }

    private static InvalidDataException InvalidConfig() =>
        new("请检查 cncnet.toml。请指定 IRC 地址和一个中继来源，配置文件中不得填写密码。");

    private static CnCNetNetworkProfile Parse(string text)
    {
        var config = Toml.ToModel(text);
        if (config.Any(pair => pair.Key is not ("irc" or "account" or "master_list" or "tunnel") ||
                pair.Value is not string { Length: > 0 }) ||
            !config.TryGetValue("irc", out var address) ||
            config.ContainsKey("master_list") == config.ContainsKey("tunnel"))
            throw InvalidConfig();

        var url = (string)address;
        bool tls = url.StartsWith("ircs://", StringComparison.OrdinalIgnoreCase);
        if (!tls && !url.StartsWith("irc://", StringComparison.OrdinalIgnoreCase)) throw InvalidConfig();
        var irc = ParseEndpoint(url[(tls ? "ircs://" : "irc://").Length..]);
        var account = config.TryGetValue("account", out var user) ? (string)user : null;
        if (account != null && (!tls || account.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            CnCNetProtocol.IsPublicIrcHost(irc.Host)))
            throw new InvalidDataException("cncnet.toml 中的账号必须使用独立的 ircs:// 服务器，且不能含空格或控制字符。");
        return new CnCNetNetworkProfile
        {
            IrcHost = irc.Host, IrcPort = irc.Port, UseTls = tls, Account = account,
            MasterList = config.TryGetValue("master_list", out var master) ? ParseMasterListUrl((string)master) : null,
            StaticTunnel = config.TryGetValue("tunnel", out var tunnel) ? ParseEndpoint((string)tunnel) : null
        };
    }

    private static Uri ParseMasterListUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" ||
            uri.Port == 0 || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new InvalidDataException("cncnet.toml 中的 master_list 必须是 HTTPS 地址，不能包含登录信息、查询参数或片段。");

        var authority = value["https://".Length..].Split('/', 2)[0];
        if (authority.Contains('@') || authority.EndsWith(':')) throw InvalidConfig();
        if (uri.HostNameType != UriHostNameType.IPv6) NormalizeHost(authority.Split(':')[0]);
        return uri;
    }

    private static (string Host, int Port) ParseEndpoint(string value)
    {
        var parts = value.Split(':');
        if (parts.Length != 2 || !ushort.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture,
                out ushort port) || port == 0 || value.Any(char.IsControl)) throw InvalidConfig();
        return (NormalizeHost(parts[0]), port);
    }

    private static string NormalizeHost(string value)
    {
        var host = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(value).ToLowerInvariant();
        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.ToString() != host) throw InvalidConfig();
        }
        else if (Uri.CheckHostName(host) != UriHostNameType.Dns || host.All(c => char.IsDigit(c) || c == '.'))
            throw InvalidConfig();
        return host;
    }
}
