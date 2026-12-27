using System.Text.Json;
using Tomlyn;

namespace Cylearun.Core.Services;

public sealed class LauncherUpdateInfo
{
    public string TagName { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string ReleaseUrl { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public bool IsPrerelease { get; set; }
}

public sealed class LauncherUpdateService
{
    private static readonly TomlModelOptions TomlOptions = new() { ConvertPropertyName = name => name };
    private readonly HttpClient _http;

    public LauncherUpdateService(HttpClient? httpClient = null) => _http = httpClient ?? new HttpClient();

    public static bool IsNewerVersion(string candidateVersion, string currentVersion)
    {
        if (!TryParseSemVer(candidateVersion, out var candidate, out var pre) ||
            !TryParseSemVer(currentVersion, out var current, out var currentPre)) return false;

        int core = CompareIdentifiers(candidate, current);
        if (core != 0) return core > 0;
        if (pre.Length == 0 || currentPre.Length == 0) return pre.Length == 0 && currentPre.Length != 0;
        return CompareIdentifiers(pre, currentPre) > 0;
    }

    private static bool Numeric(string s) => s.Length > 0 && s.All(c => c is >= '0' and <= '9');

    private static bool TryParseSemVer(string tag, out string[] core, out string[] prerelease)
    {
        static bool Identifier(string s) => s.Length > 0 &&
            s.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-');
        static bool LeadingZero(string s) => s.Length > 1 && s[0] == '0';

        core = prerelease = Array.Empty<string>();
        if (string.IsNullOrEmpty(tag)) return false;
        if (tag[0] is 'v' or 'V') tag = tag[1..];
        var build = tag.Split('+', 2);
        if (build.Length == 2 && !build[1].Split('.').All(Identifier)) return false;
        var parts = build[0].Split('-', 2);
        core = parts[0].Split('.');
        if (core.Length != 3 || core.Any(s => !Numeric(s) || LeadingZero(s))) return false;
        if (parts.Length == 1) return true;

        // This release train accepts both dev.10 and dev-10 as a sequence of identifiers.
        prerelease = parts[1].Split('.', '-');
        return prerelease.All(s => Identifier(s) && !(Numeric(s) && LeadingZero(s)));
    }

    private static int CompareIdentifiers(string[] left, string[] right)
    {
        for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            bool numeric = Numeric(left[i]);
            if (numeric != Numeric(right[i])) return numeric ? -1 : 1;
            // No leading zeroes, so length then ordinal compares integers of any size.
            if (numeric && left[i].Length != right[i].Length) return left[i].Length.CompareTo(right[i].Length);
            int cmp = string.CompareOrdinal(left[i], right[i]);
            if (cmp != 0) return cmp;
        }
        return left.Length.CompareTo(right.Length);
    }

    public async Task<LauncherUpdateInfo?> CheckForUpdateAsync(
        string currentVersion,
        IEnumerable<string> urls,
        CancellationToken ct = default)
    {
        foreach (var url in urls)
        {
            if (string.IsNullOrWhiteSpace(url)) continue;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd("CylearunLauncher/1.0");
                req.Headers.Accept.ParseAdd("application/json");
                using var resp = await _http.SendAsync(req, timeout.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;

                var body = await resp.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                var info = ParseResponse(body, url);
                if (info == null || string.IsNullOrWhiteSpace(info.TagName)) continue;

                return IsNewerVersion(info.TagName, currentVersion) ? info : null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Silent fallback across mirrors / offline mode
            }
        }

        return null;
    }

    private static LauncherUpdateInfo? ParseResponse(string body, string url)
    {
        var trimmed = body.TrimStart();
        if (url.EndsWith(".toml", StringComparison.OrdinalIgnoreCase) && !trimmed.StartsWith('{'))
            return Toml.ToModel<LauncherUpdateInfo>(body, options: TomlOptions);

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        string tag = root.TryGetProperty("tag_name", out var tn) ? tn.GetString() ?? ""
            : root.TryGetProperty("TagName", out var t2) ? t2.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(tag)) return null;

        return new LauncherUpdateInfo
        {
            TagName = tag,
            Version = tag.TrimStart('v', 'V'),
            ReleaseUrl = root.TryGetProperty("html_url", out var hu) ? hu.GetString() ?? ""
                : root.TryGetProperty("ReleaseUrl", out var ru) ? ru.GetString() ?? "" : "",
            Notes = root.TryGetProperty("body", out var bd) ? bd.GetString() ?? "" : "",
            IsPrerelease = root.TryGetProperty("prerelease", out var pr) && pr.GetBoolean()
        };
    }
}
