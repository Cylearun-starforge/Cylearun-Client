using System.Text.Json;
using Cylearun.Core.Models;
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

    public SettingsService(string? customPath = null)
    {
        SettingsFilePath = customPath ?? ResolveDefaultSettingsPath("settings.toml");
        var dir = Path.GetDirectoryName(SettingsFilePath) ?? AppContext.BaseDirectory;
        LegacyJsonPath = Path.Combine(dir, "settings.json");
    }

    private static string ResolveDefaultSettingsPath(string fileName)
    {
        try
        {
            var portableDir = Path.Combine(AppContext.BaseDirectory, "userdata");
            Directory.CreateDirectory(portableDir);
            var probe = Path.Combine(portableDir, ".write_test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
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
                    loaded.ModDirectories ??= new Dictionary<string, string>();
                    if (string.IsNullOrWhiteSpace(loaded.GameDirectory) || !Directory.Exists(loaded.GameDirectory))
                    {
                        var detectedBundled = AutoDetectGameDirectory(activeModId: loaded.ActiveModId);
                        if (!string.IsNullOrEmpty(detectedBundled))
                            loaded.GameDirectory = detectedBundled;
                    }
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
                    migrated.ModDirectories ??= new Dictionary<string, string>();
                    if (string.IsNullOrWhiteSpace(migrated.GameDirectory) || !Directory.Exists(migrated.GameDirectory))
                    {
                        var detectedBundled = AutoDetectGameDirectory(activeModId: migrated.ActiveModId);
                        if (!string.IsNullOrEmpty(detectedBundled))
                            migrated.GameDirectory = detectedBundled;
                    }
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
        var detected = AutoDetectGameDirectory(activeModId: defaults.ActiveModId);
        if (!string.IsNullOrEmpty(detected))
            defaults.GameDirectory = detected;
        return defaults;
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

    public static string? AutoDetectGameDirectory(string? baseDirectory = null, string? activeModId = null)
    {
        var root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        var candidates = new List<string>();
        var envDir = Environment.GetEnvironmentVariable("CYLEARUN_GAME_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
            candidates.Add(envDir);

        if (!string.IsNullOrWhiteSpace(activeModId))
        {
            candidates.Add(Path.Combine(root, "Mods", activeModId));
            candidates.Add(Path.GetFullPath(Path.Combine(root, "..", "Mods", activeModId)));
        }

        candidates.AddRange(new[]
        {
            Path.Combine(root, "Game"),
            root,
            Path.GetFullPath(Path.Combine(root, "..", "Game")),
            Path.GetFullPath(Path.Combine(root, "..")),
            @"C:\Games\Cylearun",
            @"D:\Games\Cylearun",
            @"C:\RA2YR",
            @"D:\RA2YR",
            @"C:\Games\RA2YR",
            @"D:\Games\RA2YR",
            @"C:\Westwood\RA2",
            @"D:\Westwood\RA2"
        });

        foreach (var dir in candidates)
        {
            if (!Directory.Exists(dir)) continue;
            if (File.Exists(Path.Combine(dir, "gamemd.exe"))
                || File.Exists(Path.Combine(dir, "gamemd-spawn.exe"))
                || File.Exists(Path.Combine(dir, "Syringe.exe")))
            {
                return dir;
            }
        }

        return null;
    }
}
