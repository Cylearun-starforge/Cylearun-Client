using System.Security.Cryptography;
using System.Text;
using Tomlyn;

namespace Cylearun.Core.Services;

public sealed record ComponentUpdate(UpdateComponent Component, string Version, bool Required, Uri Url,
    long Bytes, string Sha256);

/// <summary>A release can target specific development builds without assuming version ordering.</summary>
public sealed class UpdateCatalog
{
    internal const int MaxBytes = 128 * 1024;
    private readonly Document _document;
    public long Revision => _document.Revision;
    internal ComponentUpdate? Launcher => _document.Launcher?.Offer(UpdateComponent.Launcher);
    internal ComponentUpdate? Game => _document.Game?.Offer(UpdateComponent.Game);

    private UpdateCatalog(Document document) => _document = document;

    public static UpdateCatalog Verify(byte[] signed, byte[] publicKey)
    {
        int split = Array.IndexOf(signed, (byte)'\n');
        if (signed.Length > MaxBytes || split <= 0 || split > 2048)
            throw new InvalidDataException("更新清单格式有误。");
        Document doc;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(publicKey, out int consumed);
            var bytes = signed.AsSpan(split + 1);
            if (consumed != publicKey.Length || rsa.KeySize < 2048 ||
                !rsa.VerifyData(bytes, Convert.FromBase64String(Encoding.ASCII.GetString(signed, 0, split)),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("更新清单签名无效。");
            doc = Toml.ToModel<Document>(new UTF8Encoding(false, true).GetString(bytes),
                options: new TomlModelOptions { ConvertPropertyName = name => name });
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or TomlException or DecoderFallbackException)
        {
            throw new InvalidDataException("无法验证更新清单。", ex);
        }
#if DEVELOPER
        const string expectedChannel = "developer";
        if (doc.Launcher == null || doc.Game != null || !Environment.Is64BitProcess)
            throw new InvalidDataException("开发版更新清单只能包含 win-x64 启动器。");
#else
        const string expectedChannel = "player";
#endif
        if (doc.Channel != expectedChannel) throw new InvalidDataException("更新清单渠道与当前版本不符。");
        if (doc.Launcher != null && doc.Platform != (Environment.Is64BitProcess ? "win-x64" : "win-x86"))
            throw new InvalidDataException("更新包与启动器的位数不匹配。");
        if (doc.Revision <= 0) throw new InvalidDataException("缺少更新清单序号。");
        doc.Game?.Validate(false);
        doc.Launcher?.Validate(true);
        return new UpdateCatalog(doc);
    }

    public IReadOnlyList<ComponentUpdate> ForVersions(string launcher, string game)
    {
        var results = new List<ComponentUpdate>();
        Add(UpdateComponent.Game, _document.Game, game);
        Add(UpdateComponent.Launcher, _document.Launcher, launcher.TrimStart('v', 'V'));
        return results;

        void Add(UpdateComponent component, Payload? item, string current)
        {
            if (item == null || string.IsNullOrWhiteSpace(current) || current == item.Version ||
                !item.From.Contains(current, StringComparer.Ordinal)) return;
            results.Add(item.Offer(component));
        }
    }

    internal bool Includes(ComponentUpdate offer)
    {
        var signed = offer.Component == UpdateComponent.Game ? Game : Launcher;
        return signed == offer && signed.Url.OriginalString == offer.Url.OriginalString;
    }

    private sealed class Document
    {
        public string Channel { get; set; } = "";
        public long Revision { get; set; }
        public string Platform { get; set; } = "";
        public Payload? Game { get; set; }
        public Payload? Launcher { get; set; }
    }

    private sealed class Payload
    {
        public string Version { get; set; } = "";
        public List<string> From { get; set; } = new();
        public bool Required { get; set; }
        public string Url { get; set; } = "";
        public long Bytes { get; set; }
        public string Sha256 { get; set; } = "";
        public ComponentUpdate Offer(UpdateComponent component) =>
            new(component, Version, Required, new Uri(Url), Bytes, Sha256);

        public void Validate(bool launcher)
        {
            if (launcher)
            {
                static string ReleaseNumber(string tag)
                {
                    var number = tag.StartsWith('v') || tag.StartsWith('V') ? tag[1..] : tag;
                    var parts = number.Split('-', 2);
                    var fields = parts[0].Split('.');
                    if (fields.Length != 3 || fields.Any(f => !int.TryParse(f, out int n) || f != n.ToString()) ||
                        parts.Length == 2 && parts[1].Split('.').Any(s => s.Length == 0))
                        throw new InvalidDataException("启动器版本号格式无效。");
                    return number;
                }
                Version = ReleaseNumber(Version);
                From = From.Select(ReleaseNumber).ToList();
            }

            static bool ValidVersion(string value) => value.Length is > 0 and <= 96 &&
                value.All(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                               (c >= '0' && c <= '9') || c is '.' or '-' or '_');

            if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.UserInfo != "" || uri.Fragment != "" || Bytes is <= 0 or > 8L * 1024 * 1024 * 1024 ||
                Sha256.Length != 64 || !Sha256.All(Uri.IsHexDigit) || !ValidVersion(Version) ||
                From.Count == 0 || From.Any(v => !ValidVersion(v) || v == Version ||
                    launcher && !LauncherUpdateService.IsNewerVersion(Version, v)))
                throw new InvalidDataException("更新清单中的版本、下载地址或校验信息有误。");
        }
    }
}
