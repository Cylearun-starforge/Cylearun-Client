using Tomlyn;

namespace Cylearun.Core.Services;

public sealed class MatchRecordEntry
{
    public string Result { get; set; } = "已启动";
    public string MapName { get; set; } = string.Empty;
    public string FactionName { get; set; } = string.Empty;
    public string Mode { get; set; } = "标准对战";
    public string Duration { get; set; } = "--";
    public string TimestampIso { get; set; } = string.Empty;
}

public sealed class MatchHistoryDocument
{
    public List<MatchRecordEntry> Records { get; set; } = new();
}

public sealed class MatchHistoryService
{
    private const int MaxEntries = 100;
    private static readonly TomlModelOptions TomlOptions = new() { ConvertPropertyName = name => name };
    public string FilePath { get; }

    public MatchHistoryService(string? customPath = null) =>
        FilePath = customPath ?? SettingsService.ResolveDefaultUserDataPath("records.toml");

    public List<MatchRecordEntry> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<MatchRecordEntry>();
            var doc = Toml.ToModel<MatchHistoryDocument>(File.ReadAllText(FilePath), options: TomlOptions);
            return doc?.Records ?? new List<MatchRecordEntry>();
        }
        catch
        {
            return new List<MatchRecordEntry>();
        }
    }

    public void Add(MatchRecordEntry entry)
    {
        var records = Load();
        records.Insert(0, entry);
        if (records.Count > MaxEntries)
            records.RemoveRange(MaxEntries, records.Count - MaxEntries);

        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var output = Toml.FromModel(new MatchHistoryDocument { Records = records }, options: TomlOptions);
        File.WriteAllText(FilePath, output);
    }
}
