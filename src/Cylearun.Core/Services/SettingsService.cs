using System.Text.Json;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Tomlyn;

namespace Cylearun.Core.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions LegacyJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly TomlModelOptions TomlOptions = new()
    {
        ConvertPropertyName = name => name
    };

    public string SettingsFilePath { get; }
    public string LegacyJsonPath { get; }

    private readonly string _baseDirectory;

    public SettingsService(string? customPath = null, string? baseDirectory = null)
    {
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
        SettingsFilePath = customPath ?? ResolveDefaultUserDataPath("settings.toml");
        var dir = Path.GetDirectoryName(SettingsFilePath) ?? AppContext.BaseDirectory;
        LegacyJsonPath = Path.Combine(dir, "settings.json");
    }

    public static string ResolveDefaultUserDataPath(string fileName)
    {
        try
        {
            var portableDir = Path.Combine(AppContext.BaseDirectory, "userdata");
            Directory.CreateDirectory(portableDir);
            var probe = Path.Combine(portableDir, Path.GetRandomFileName());
            using (var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                file.WriteByte(1);
            return Path.Combine(portableDir, fileName);
        }
        catch
        {
            var appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CylearunLauncher");
            Directory.CreateDirectory(appData);
            return Path.Combine(appData, fileName);
        }
    }

    public CnCNetNetworkProfile LoadNetworkProfile()
    {
        // The install directory may be readable even when settings must go to LocalAppData.
        const string fileName = "cncnet.toml";
        var selected = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(SettingsFilePath))!, fileName);
        var installed = Path.GetFullPath(Path.Combine(_baseDirectory, "userdata", fileName));
        var profile = CnCNetNetworkProfile.Load(selected);
        if (profile.IsDefault && !string.Equals(selected, installed, StringComparison.OrdinalIgnoreCase))
            return CnCNetNetworkProfile.Load(installed);
        return profile;
    }

    public LauncherSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var content = File.ReadAllText(SettingsFilePath);
                LauncherSettings? loaded = SettingsFilePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    ? JsonSerializer.Deserialize<LauncherSettings>(content, LegacyJsonOptions)
                    : Toml.ToModel<LauncherSettings>(content, options: TomlOptions);
                if (loaded != null)
                {
                    Normalize(loaded);
                    return loaded;
                }
            }

            // One-time migration from legacy settings.json to settings.toml
            if (!SettingsFilePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && File.Exists(LegacyJsonPath))
            {
                var json = File.ReadAllText(LegacyJsonPath);
                var migrated = JsonSerializer.Deserialize<LauncherSettings>(json, LegacyJsonOptions);
                if (migrated != null)
                {
                    Normalize(migrated);
                    Save(migrated);
                    return migrated;
                }
            }
        }
        catch
        {
            // Fall through to defaults on corrupted file
        }

        var defaults = new LauncherSettings();
        Normalize(defaults);
        if (IsLightCone(defaults.GameDirectory))
        {
            defaults.WindowedMode = true;
            defaults.BorderlessWindowed = false;
            defaults.ScreenWidth = 1280;
            defaults.ScreenHeight = 720;
        }
        return defaults;
    }

    private void Normalize(LauncherSettings settings)
    {
        settings.Watchlist ??= new List<string>();
        settings.FavoriteMaps ??= new List<string>();
        if (settings.NewsFeedUrls == null || settings.NewsFeedUrls.Count == 0)
            settings.NewsFeedUrls = new LauncherSettings().NewsFeedUrls;
        if (settings.UpdateFeedUrls == null || settings.UpdateFeedUrls.Count == 0)
            settings.UpdateFeedUrls = new LauncherSettings().UpdateFeedUrls;

        settings.GameDirectory = ResolveGameDirectory(_baseDirectory, settings.GameDirectory) ?? "";
    }

    public void Save(LauncherSettings settings)
    {
        var dir = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string output = SettingsFilePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? JsonSerializer.Serialize(settings, LegacyJsonOptions)
            : Toml.FromModel(settings, options: TomlOptions);
        File.WriteAllText(SettingsFilePath, output);
    }

    public static string? AutoDetectGameDirectory(string? baseDirectory = null) =>
        ResolveGameDirectory(baseDirectory, null);

    private static string? ResolveGameDirectory(string? baseDirectory, string? saved)
    {
        var root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        string bundled = Path.Combine(root, "Game");
        string? local = Directory.Exists(bundled) ? bundled : IsGameRoot(root) ? root : null;
#if DEBUG || DEVELOPER
        string? external = Environment.GetEnvironmentVariable("CYLEARUN_GAME_DIR");
        if (Directory.Exists(external)) return external;
        // A copied profile can still point at a previous installation. Prefer a local copy
        // unless the saved directory is recognizable as an LC or CY game.
        if (Directory.Exists(saved) && (local == null || IsGameRoot(saved))) return saved;
#endif
        return local;
    }

    private static bool IsGameRoot(string root) => IsCylearunMod(root);

    public static bool IsCylearunMod(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory)) return false;
        return IsLightCone(gameDirectory) ||
               File.Exists(Path.Combine(gameDirectory, "rulescy.ini")) ||
               File.Exists(Path.Combine(gameDirectory, "artcy.ini")) ||
               File.Exists(Path.Combine(gameDirectory, "INI", "CylearunMaps.ini")) ||
               HasCyData(gameDirectory);
    }

    internal static bool HasCyData(string root)
    {
        var bin = Path.Combine(root, "Bin");
        try { return Directory.Exists(bin) && Directory.EnumerateFiles(bin, "CyData*.mix").Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static bool IsLightCone(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory)) return false;
        // Packed installations can omit every loose rules/art/AI file.
        if (File.Exists(Path.Combine(gameDirectory, "Bin", "LcData01.mix")))
        {
            // A CY install may retain the LC archive after changing editions.
            bool onlyCyRuntime = File.Exists(Path.Combine(gameDirectory, "Ladder.dll")) &&
                                 !File.Exists(Path.Combine(gameDirectory, "PatcherLoader.dll")) &&
                                 !File.Exists(Path.Combine(gameDirectory, "DynamicPatcher.dll"));
            return !onlyCyRuntime || !HasCyData(gameDirectory);
        }
        if (HasCyData(gameDirectory)) return false;
        if (File.Exists(Path.Combine(gameDirectory, "ruleslc.ini"))) return true;
        if (File.Exists(Path.Combine(gameDirectory, "rulescy.ini"))) return false;
        // Still recognize incomplete development installs without the base archive.
        return File.Exists(Path.Combine(gameDirectory, "artlc.ini")) ||
               File.Exists(Path.Combine(gameDirectory, "INI", "LightConeMaps.ini"));
    }
}
