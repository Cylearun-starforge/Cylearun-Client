using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Cylearun.Core.Services;

/// <summary>Only the channel pinned in a distribution can supply installable releases.</summary>
public sealed partial class ComponentUpdateService
{
    private const string Releases = "https://github.com/Cylearun-starforge/Cylearun-Client/releases/";
    private const string StableVersion = @"\A(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}";
#if !DEVELOPER
    private static readonly string Asset = Environment.Is64BitProcess ? "Player-win-x64" : "Player-win-x86";
    private static readonly string ReleaseIndex = Releases + "latest/download/" + Asset + ".signed";
    private const string ReleaseVersion = StableVersion + @"\z";
#endif
    private bool IsReleaseChannel => _channel.OriginalString == ReleaseIndex;
    private readonly Uri _channel;
    private readonly byte[] _key;
    private readonly HttpClient _client;
    private readonly string _cache;
    private string CatalogPath => Path.Combine(_cache, "catalog.signed");
    public InstalledVersions ReadInstalled() => InstalledVersions.Read(InstallRoot);

    public static ComponentUpdateService? ForDistribution(string installRoot, HttpClient http)
    {
        // Trust is fixed at build time. Neither settings.toml nor the news feed grants install rights.
        using var channel = typeof(ComponentUpdateService).Assembly.GetManifestResourceStream("Cylearun.UpdateChannel");
        if (channel == null) return null;
        using var reader = new StreamReader(channel);
        var url = new Uri(reader.ReadLine()?.Trim() ?? "", UriKind.Absolute);
#if DEVELOPER
        if (!Environment.Is64BitProcess) throw new InvalidDataException("开发版更新仅支持 win-x64。");
#endif
        if (url.OriginalString != ReleaseIndex)
            throw new InvalidDataException("更新源与当前版本或平台不符。");
        var key = Convert.FromBase64String(reader.ReadToEnd());
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(key, out int consumed);
        if (consumed != key.Length || rsa.KeySize < 2048) throw new InvalidDataException("发布公钥无效。");
        return new ComponentUpdateService(installRoot, url, key, http);
    }

    public ComponentUpdateService(string installRoot, Uri channel, byte[] publicKey, HttpClient client)
    {
        if (!channel.IsAbsoluteUri || channel.Scheme != Uri.UriSchemeHttps || channel.UserInfo != "")
            throw new ArgumentException("更新源必须使用 HTTPS。", nameof(channel));
        _channel = channel;
        _key = publicKey.ToArray();
        _client = client;
        _cache = Path.Combine(Path.GetFullPath(installRoot), ".updates");
    }

    private void CheckCacheDirectory()
    {
        for (var directory = new DirectoryInfo(InstallRoot); directory != null; directory = directory.Parent)
            if (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("安装目录不能是链接或联接点。");
        try
        {
            if (File.GetAttributes(_cache).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("更新目录不能是链接。");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
    }

    // A client holds a shared handle. The installer needs exclusive access after the parent exits.
    public IDisposable OpenSession(bool installing = false)
    {
        CheckCacheDirectory();
        Directory.CreateDirectory(_cache);
        return new FileStream(Path.Combine(_cache, "session.lock"), FileMode.OpenOrCreate,
            FileAccess.Read, installing ? FileShare.None : FileShare.Read);
    }

    public UpdateCatalog? ReadCached()
    {
        CheckCacheDirectory();
        var file = new FileInfo(CatalogPath);
        if (!file.Exists) return null;
        if (file.Length > UpdateCatalog.MaxBytes || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("更新清单文件无效。");
        return VerifyCatalog(File.ReadAllBytes(CatalogPath));
    }

    private UpdateCatalog VerifyCatalog(byte[] data)
    {
        var catalog = UpdateCatalog.Verify(data, _key);
        if (IsReleaseChannel)
        {
            if (catalog.Launcher is { } launcher && (!Regex.IsMatch(launcher.Version, ReleaseVersion) ||
                launcher.Url.OriginalString != $"{Releases}download/v{launcher.Version}/{Asset}.zip"))
                throw new InvalidDataException("启动器更新包与发布版本或平台不符。");
            if (catalog.Game is { } game && !IsTaggedAsset(game.Url.OriginalString, game.Url.Segments.Last()))
                throw new InvalidDataException("游戏更新包不在当前仓库的发布页。");
        }
        return catalog;
    }

    public string PackagePath(UpdateComponent component) => Path.Combine(_cache, component + ".zip");

    // The distribution's HTTP handler disables redirects. Validate every hop before sending another GET.
    private async Task<HttpResponseMessage> GetUpdateAsync(Uri source, CancellationToken ct,
        System.Net.Http.Headers.RangeHeaderValue? range = null)
    {
        if (!IsReleaseChannel && range == null)
            return await _client.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        Uri target = source;
        for (int redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.Range = range;
            request.Headers.UserAgent.ParseAdd("CylearunLauncher/1.0");
            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                if (redirects >= 4 || response.Headers.Location is not { } location ||
                    !Uri.TryCreate(target, location, out var next) || !AllowedRedirect(target, next))
                    throw new InvalidDataException("更新下载地址或重定向次数不符合要求。");
                target = next;
            }
        }
    }

    private static bool AllowedRedirect(Uri current, Uri next)
    {
        if (next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort || next.UserInfo != "" || next.Fragment != "")
            return false;
        if (next.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com") return true;
        // Only the catalog entry point can resolve to a tagged catalog in this repository.
        return current.OriginalString == ReleaseIndex && IsTaggedAsset(next.AbsoluteUri, Asset + ".signed");
    }

    private static bool IsTaggedAsset(string url, string file)
    {
        const string prefix = Releases + "download/v";
        if (!url.StartsWith(prefix, StringComparison.Ordinal)) return false;
        int slash = url.IndexOf('/', prefix.Length);
        return slash >= 0 && url[(slash + 1)..] == file && Regex.IsMatch(url[prefix.Length..slash], ReleaseVersion);
    }

    public async Task<string> StageAsync(ComponentUpdate offer, IProgress<int>? progress = null,
        CancellationToken ct = default, IProgress<long>? plannedBytes = null)
    {
        using var session = OpenSession();
        EnsureNoPendingInstall();
        var catalog = ReadCached();
        void CheckOffer()
        {
            var current = ReadCached();
            if (!Enum.IsDefined(offer.Component) || current?.Includes(offer) != true || current.Revision != catalog?.Revision)
                throw new InvalidDataException("更新清单已改变，请重新检查。");
        }
        CheckOffer();
        if (offer.Component == UpdateComponent.Launcher && catalog!.Files.Count != 0)
            return await Task.Run(() => StageFilesAsync(offer, catalog.Files, progress, plannedBytes, CheckOffer, ct), ct)
                .ConfigureAwait(false);
        plannedBytes?.Report(offer.Bytes);
        using var response = await GetUpdateAsync(offer.Url, ct).ConfigureAwait(false);
        return await SavePackageAsync(offer, response, progress, CheckOffer, ct).ConfigureAwait(false);
    }

    private async Task<string> SavePackageAsync(ComponentUpdate offer, HttpResponseMessage response,
        IProgress<int>? progress, Action checkOffer, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long bytes && bytes != offer.Bytes)
            throw new InvalidDataException("更新包大小不符。");

        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[81920];
        long total = 0;
        int previous = -1;
        var temp = Path.Combine(_cache, Path.GetRandomFileName());
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        bool created = false;
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                created = true;
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > offer.Bytes) throw new InvalidDataException("更新包过大。");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    int percent = (int)(total * 100 / offer.Bytes);
                    if (percent != previous) progress?.Report(previous = percent);
                }
            }
            if (total != offer.Bytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(offer.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包未通过完整性检查。");
            ct.ThrowIfCancellationRequested();
            checkOffer();
            string destination = PackagePath(offer.Component);
            File.Move(temp, destination, overwrite: true);
            created = false;
            return destination;
        }
        finally { if (created) File.Delete(temp); }
    }

    public async Task<UpdateCatalog> CheckAsync(CancellationToken ct = default)
    {
        using var session = OpenSession();
        EnsureNoPendingInstall();
        using var response = await GetUpdateAsync(_channel, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[UpdateCatalog.MaxBytes + 1];
        int count = 0;
        while (count < buffer.Length)
        {
            int read = await input.ReadAsync(buffer.AsMemory(count), ct).ConfigureAwait(false);
            if (read == 0) break;
            count += read;
        }
        var bytes = buffer[..count];
        var next = VerifyCatalog(bytes);
        CheckCacheDirectory();
        Directory.CreateDirectory(_cache);
        using var gate = new FileStream(Path.Combine(_cache, "check.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None);
        UpdateCatalog? previous;
        try { previous = ReadCached(); }
        catch (InvalidDataException) when (File.Exists(CatalogPath) &&
            !File.GetAttributes(CatalogPath).HasFlag(FileAttributes.ReparsePoint))
        {
            // A new, independently verified feed can repair a corrupt local cache.
            previous = null;
        }
        if (previous != null && next.Revision < previous.Revision)
            throw new InvalidDataException("更新清单序号过旧。");
        if (next.Revision == previous?.Revision)
        {
            if (!File.ReadAllBytes(CatalogPath).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("同一版本的更新清单内容不一致。");
            return previous;
        }
        string temporary = Path.Combine(_cache, Path.GetRandomFileName());
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, ct).ConfigureAwait(false);
            File.Move(temporary, CatalogPath, overwrite: true);
        }
        finally { File.Delete(temporary); }
        if (previous?.Launcher is { } old && previous.HasLauncherFileIndex &&
            !old.Sha256.Equals(next.Launcher?.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var parts = LockParts();
                CleanupParts(old, previous.Files);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        return next;
    }
}
