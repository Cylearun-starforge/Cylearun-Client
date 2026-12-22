using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media.Imaging;
using Cylearun.Core.Security;

namespace Cylearun.Launcher.Infrastructure;

public static class AssetManager
{
    private static readonly ConcurrentDictionary<string, BitmapSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static CyPackArchive? _mountedArchive;

    public static string AssetsRoot => Path.Combine(AppContext.BaseDirectory, "Assets");

    /// <summary>
    /// Optionally mounts an encrypted .cypak resource archive so images load directly from memory
    /// without extracting plaintext files to disk. Loose files remain available as a fallback.
    /// </summary>
    public static void MountEncryptedArchive(string archivePath, string passphrase)
    {
        if (!File.Exists(archivePath))
            return;
        _mountedArchive = CyPackArchive.OpenFile(archivePath, passphrase);
        Cache.Clear();
    }

    public static void UnmountArchive()
    {
        _mountedArchive = null;
        Cache.Clear();
    }

    public static string ResolvePath(string? relativeOrAbsolutePath)
    {
        if (string.IsNullOrWhiteSpace(relativeOrAbsolutePath))
            return string.Empty;

        if (Path.IsPathRooted(relativeOrAbsolutePath))
            return relativeOrAbsolutePath;

        var normalized = relativeOrAbsolutePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar)
            .TrimStart(Path.DirectorySeparatorChar);

        return Path.Combine(AssetsRoot, normalized);
    }

    public static BitmapSource? LoadImage(string? relativeOrAbsolutePath)
    {
        if (string.IsNullOrWhiteSpace(relativeOrAbsolutePath))
            return null;

        var cacheKey = relativeOrAbsolutePath.Replace('\\', '/').TrimStart('/');
        return Cache.GetOrAdd(cacheKey, key =>
        {
            if (!Path.IsPathRooted(relativeOrAbsolutePath) &&
                _mountedArchive != null &&
                _mountedArchive.TryGetEntry(key, out var bytes))
            {
                return LoadFromBytes(bytes);
            }

            var fullPath = ResolvePath(relativeOrAbsolutePath);
            if (fullPath.Length == 0 || !File.Exists(fullPath))
                return null;

            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(fullPath, UriKind.Absolute);
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        });
    }

    private static BitmapSource? LoadFromBytes(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = ms;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
