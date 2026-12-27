using System.Text.RegularExpressions;

namespace Cylearun.Core.Services;

/// <summary>Only free text goes through this boundary. Never serialize a settings, room or exception object.</summary>
internal sealed class SupportRedactor
{
    // Double embedded quotes, leaving ordinary separators and Windows paths readable.
    internal const string Quoted = @"""(?:[^""\p{Cc}\p{Zl}\p{Zp}]|"""")*""";
    private static readonly Regex Values = new(Quoted);
    private static readonly Regex Breaks = new(@"[\p{Cc}\p{Zl}\p{Zp}]+");
    private static readonly Regex UserPath = Pattern(@"[a-z]:[\\/]+users[\\/]+[^\\/:*?""<>|]+");
    private static readonly Regex UserInfo = Pattern(@"(?<=://)[^\s/@]+@");
    // An untrusted password may itself contain quotes, spaces, & or ;. Stop at the first
    // credential in this free-text value. Other structured values are checked independently.
    private const string CredentialPrefix =
        @"(?:(?:(?:join|new)[-_ ]?)?room|join|custom|channel|irc|user|access|refresh|auth|api|client|session)[-_ ]?";
    private static readonly Regex Credentials = Pattern(
        @"(?<![a-z0-9])[-/""']*(?:(?:" + CredentialPrefix + @")?(?:password|passwd|passphrase|pass|pwd|token|secret|credentials?)" +
        @"|" + CredentialPrefix + @"key|key(?=\s*=|[""']\s*:)|authorization|bearer|cookie|房间密码|密码|口令|凭据)" +
        @"[""']?(?:\s*[:=：]|\s+).*|\bJOIN\s+#\S+\s+.+" +
        @"|\bMODE\s+#\S+\s+[-+a-z]*k[-+a-z]*\s+.+|(?<![\w.+-])[\w.+-]+@[\w.-]+:\s*.+");
    private static readonly Regex[] Profiles = new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Path.Combine(AppContext.BaseDirectory, "userdata")
    }.Where(p => p.Length > 0).OrderByDescending(p => p.Length).Select(Prefix).ToArray();

    private readonly Regex? _game;

    internal SupportRedactor(string? gameDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(gameDirectory)) _game = Prefix(gameDirectory);
    }

    private static Regex Pattern(string expression) => new(expression,
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    private static Regex Prefix(string path) => Pattern(string.Join(@"[\\/]+",
        path.TrimEnd('/', '\\').Split('/', '\\').Select(Regex.Escape)) + @"(?=[\\/\s""'<>:;,)]|$)");

    internal string Recheck(string row) => Values.Replace(row, m => Quote(m.Value[1..^1].Replace("\"\"", "\"")));

    internal string Quote(string value, int limit = 4096)
    {
        try
        {
            value = Breaks.Replace(value, " ");
            value = Credentials.Replace(UserInfo.Replace(value, ""), "");
            if (_game != null) value = _game.Replace(value, "<GAME>");
            foreach (var profile in Profiles) value = profile.Replace(value, "<USER>");
            value = UserPath.Replace(value, "<USER>");
            if (value.Length > limit) value = value[..limit] + "…";
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        catch (RegexMatchTimeoutException) { return "\"\""; }
    }
}
