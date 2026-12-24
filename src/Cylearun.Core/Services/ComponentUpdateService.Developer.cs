#if DEVELOPER
using System.Text.RegularExpressions;

namespace Cylearun.Core.Services;

public sealed partial class ComponentUpdateService
{
    private const string Releases = "https://github.com/Cylearun-starforge/Cylearun-Client/releases/";
    private const string DeveloperIndex = Releases + "latest/download/Developer-win-x64.signed";
    private static string DeveloperPackage(string version) => $"{Releases}download/v{version}/Developer-win-x64.zip";
    public bool IsDeveloperChannel => _channel.OriginalString == DeveloperIndex;

    // The distribution's HTTP handler disables redirects. Validate every hop before sending another GET.
    private async Task<HttpResponseMessage> GetDeveloperAssetAsync(Uri source, CancellationToken ct)
    {
        Uri target = source;
        for (int redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.UserAgent.ParseAdd("Cylearun-Developer/1.0");
            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                if (redirects >= 4 || response.Headers.Location is not { } location ||
                    !Uri.TryCreate(target, location, out var next) || !AllowedRedirect(source, next))
                    throw new InvalidDataException("开发版更新下载地址或重定向次数不符合要求。");
                target = next;
            }
        }
    }

    private static bool AllowedRedirect(Uri source, Uri next)
    {
        if (next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort || next.UserInfo != "" || next.Fragment != "")
            return false;
        if (next.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com") return true;
        if (!next.AbsoluteUri.StartsWith(Releases, StringComparison.Ordinal)) return false;
        if (source.OriginalString != DeveloperIndex) return next.AbsoluteUri == source.AbsoluteUri;
        return Regex.IsMatch(next.AbsoluteUri[Releases.Length..],
            @"\Adownload/v[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z._-]+)?/Developer-win-x64\.signed\z");
    }
}
#endif
