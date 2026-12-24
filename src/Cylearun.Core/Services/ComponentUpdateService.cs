using System.Security.Cryptography;

namespace Cylearun.Core.Services;

/// <summary>Only the channel pinned in a distribution can supply installable releases.</summary>
public sealed partial class ComponentUpdateService
{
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
        if (url.OriginalString != DeveloperIndex || !Environment.Is64BitProcess)
            throw new InvalidDataException("开发版更新源或平台不符。");
#endif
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
        if (Directory.Exists(_cache) && File.GetAttributes(_cache).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("更新目录不能是链接。");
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
#if DEVELOPER
        if (IsDeveloperChannel && (catalog.LauncherOnly is not { } launcher || !Environment.Is64BitProcess ||
            launcher.Url.OriginalString != DeveloperPackage(launcher.Version)))
            throw new InvalidDataException("开发版更新清单只能包含同一仓库对应版本的启动器。");
#endif
        return catalog;
    }

    public string PackagePath(UpdateComponent component) => Path.Combine(_cache, component + ".zip");

    private Task<HttpResponseMessage> GetUpdateAsync(Uri url, CancellationToken ct)
    {
#if DEVELOPER
        if (IsDeveloperChannel) return GetDeveloperAssetAsync(url, ct);
#endif
        return _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    public async Task<string> StageAsync(ComponentUpdate offer, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        using var session = OpenSession();
        EnsureNoPendingInstall();
        void CheckOffer()
        {
            if (!Enum.IsDefined(offer.Component) || ReadCached()?.Includes(offer) != true)
                throw new InvalidDataException("更新清单已改变，请重新检查。");
#if DEVELOPER
            if (IsDeveloperChannel && offer.Url.OriginalString != DeveloperPackage(offer.Version))
                throw new InvalidDataException("开发版更新包地址与签名清单不符。");
#endif
        }
        CheckOffer();
        using var response = await GetUpdateAsync(offer.Url, ct).ConfigureAwait(false);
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
            CheckOffer();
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
        return next;
    }
}
