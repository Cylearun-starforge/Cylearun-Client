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
        if (!TryParseSemVer(candidateVersion, out var cCore, out var cPre)) return false;
        if (!TryParseSemVer(currentVersion, out var curCore, out var curPre)) return false;

        int coreCmp = cCore.CompareTo(curCore);
        if (coreCmp != 0) return coreCmp > 0;

        bool cIsStable = string.IsNullOrEmpty(cPre);
        bool curIsStable = string.IsNullOrEmpty(curPre);
        if (cIsStable && !curIsStable) return true;
        if (!cIsStable && curIsStable) return false;
        if (cIsStable) return false;

        return ComparePrerelease(cPre!, curPre!) > 0;
    }

    private static bool TryParseSemVer(string raw, out Version core, out string? prerelease)
    {
        core = new Version(0, 0, 0);
        prerelease = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var trimmed = raw.Trim().TrimStart('v', 'V');
        var plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0) trimmed = trimmed[..plusIdx];

        var dashIdx = trimmed.IndexOf('-');
        string corePart = dashIdx >= 0 ? trimmed[..dashIdx] : trimmed;
        prerelease = dashIdx >= 0 ? trimmed[(dashIdx + 1)..] : null;

        var segs = corePart.Split('.');
        if (segs.Length < 2 || segs.Length > 4) return false;
        if (!int.TryParse(segs[0], out int major) || !int.TryParse(segs[1], out int minor)) return false;
        int patch = segs.Length >= 3 && int.TryParse(segs[2], out int p) ? p : 0;
        core = new Version(major, minor, patch);
        return true;
    }

    private static int ComparePrerelease(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        int len = Math.Min(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            bool na = int.TryParse(pa[i], out int ia);
            bool nb = int.TryParse(pb[i], out int ib);
            int cmp = na && nb ? ia.CompareTo(ib) : string.Compare(pa[i], pb[i], StringComparison.OrdinalIgnoreCase);
            if (cmp != 0) return cmp;
        }
        return pa.Length.CompareTo(pb.Length);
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
