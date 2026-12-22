using System.Text;

namespace Cylearun.Core;

public static class EncodingInitializer
{
    private static bool _initialized;
    private static readonly object Sync = new();

    public static void EnsureRegistered()
    {
        if (_initialized) return;
        lock (Sync)
        {
            if (_initialized) return;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _initialized = true;
        }
    }

    public static Encoding GbkEncoding
    {
        get
        {
            EnsureRegistered();
            return Encoding.GetEncoding(936);
        }
    }

    public static string ReadTextAutoEncoding(string filePath)
    {
        EnsureRegistered();
        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        try
        {
            var utf8Strict = new UTF8Encoding(false, true);
            return utf8Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return GbkEncoding.GetString(bytes);
        }
    }
}
