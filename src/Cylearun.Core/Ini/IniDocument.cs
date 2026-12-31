using System.Text;

namespace Cylearun.Core.Ini;

public sealed class IniSection
{
    private readonly List<KeyValuePair<string, string>> _entries = new();
    private readonly Dictionary<string, int> _indexByKey = new(StringComparer.OrdinalIgnoreCase);

    public string Name { get; }
    public IReadOnlyList<KeyValuePair<string, string>> Entries => _entries;

    public IniSection(string name)
    {
        Name = name;
    }

    public void Set(string key, string value)
    {
        key = key.Trim();
        if (_indexByKey.TryGetValue(key, out int idx))
        {
            _entries[idx] = new KeyValuePair<string, string>(_entries[idx].Key, value);
        }
        else
        {
            _indexByKey[key] = _entries.Count;
            _entries.Add(new KeyValuePair<string, string>(key, value));
        }
    }

    public bool TryGet(string key, out string value)
    {
        if (_indexByKey.TryGetValue(key.Trim(), out int idx))
        {
            value = _entries[idx].Value;
            return true;
        }
        value = string.Empty;
        return false;
    }

    public string Get(string key, string defaultValue = "") =>
        TryGet(key, out var val) ? val : defaultValue;

    public bool ContainsKey(string key) => _indexByKey.ContainsKey(key.Trim());

    public void Remove(string key)
    {
        if (!_indexByKey.TryGetValue(key.Trim(), out int idx)) return;
        _entries.RemoveAt(idx);
        _indexByKey.Clear();
        for (int i = 0; i < _entries.Count; i++)
            _indexByKey[_entries[i].Key] = i;
    }
}

/// <summary>
/// Order-preserving, case-insensitive INI document parser/serializer tailored for
/// Command &amp; Conquer: Red Alert 2 / Yuri's Revenge .ini and .map files.
/// </summary>
public sealed class IniDocument
{
    // Launch-only context. Never serialize the room digest or client-side map choices into spawn.ini.
    internal Models.GameMatchOptions? MatchRules { get; set; }
    internal bool IsNetworkMatch { get; set; }
    private readonly List<IniSection> _sections = new();
    private readonly Dictionary<string, IniSection> _sectionLookup = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<IniSection> Sections => _sections;

    public IniSection GetOrAddSection(string name)
    {
        name = name.Trim();
        if (_sectionLookup.TryGetValue(name, out var existing))
            return existing;

        var section = new IniSection(name);
        _sectionLookup[name] = section;
        _sections.Add(section);
        return section;
    }

    public IniSection? GetSection(string name) =>
        _sectionLookup.TryGetValue(name.Trim(), out var sec) ? sec : null;

    public bool ContainsSection(string name) => _sectionLookup.ContainsKey(name.Trim());

    internal bool RemoveSection(string name)
    {
        if (!_sectionLookup.Remove(name.Trim(), out var existing)) return false;
        _sections.Remove(existing);
        return true;
    }

    public void SetValue(string section, string key, string value) =>
        GetOrAddSection(section).Set(key, value);

    public void SetValue(string section, string key, int value) =>
        SetValue(section, key, value.ToString());

    public void SetValue(string section, string key, bool value, string trueText = "Yes", string falseText = "No") =>
        SetValue(section, key, value ? trueText : falseText);

    public string GetValue(string section, string key, string defaultValue = "") =>
        GetSection(section)?.Get(key, defaultValue) ?? defaultValue;

    public int GetInt(string section, string key, int defaultValue = 0)
    {
        var raw = GetValue(section, key);
        return int.TryParse(raw, out int v) ? v : defaultValue;
    }

    public bool GetBool(string section, string key, bool defaultValue = false)
    {
        var raw = GetValue(section, key).Trim();
        if (raw.Length == 0) return defaultValue;
        return raw.Equals("yes", StringComparison.OrdinalIgnoreCase)
               || raw.Equals("true", StringComparison.OrdinalIgnoreCase)
               || raw == "1";
    }

    public static IniDocument Parse(string content, IEnumerable<string>? onlySections = null)
    {
        var doc = new IniDocument();
        HashSet<string>? filter = onlySections != null
            ? new HashSet<string>(onlySections, StringComparer.OrdinalIgnoreCase)
            : null;

        IniSection? current = null;
        bool acceptCurrent = filter == null;

        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) != null)
        {
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0) continue;

            if (line[0] == '[')
            {
                int closeIdx = line.IndexOf(']');
                if (closeIdx > 1)
                {
                    var secName = line.Substring(1, closeIdx - 1).Trim();
                    acceptCurrent = filter == null || filter.Contains(secName);
                    current = acceptCurrent ? doc.GetOrAddSection(secName) : null;
                    continue;
                }
            }

            if (!acceptCurrent || current == null) continue;

            int eqIdx = line.IndexOf('=');
            if (eqIdx <= 0) continue;

            var key = line.Substring(0, eqIdx).Trim();
            var val = line.Substring(eqIdx + 1).Trim();
            if (key.Length > 0)
                current.Set(key, val);
        }

        return doc;
    }

    public static IniDocument LoadFile(string path, IEnumerable<string>? onlySections = null)
    {
        var text = EncodingInitializer.ReadTextAutoEncoding(path);
        return Parse(text, onlySections);
    }

    public string Serialize()
    {
        var sb = new StringBuilder();
        foreach (var section in _sections)
        {
            if (section.Entries.Count == 0) continue;
            sb.Append('[').Append(section.Name).Append("]\r\n");
            foreach (var kv in section.Entries)
            {
                sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
            }
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    public void SaveFile(string path, Encoding? encoding = null)
    {
        EncodingInitializer.EnsureRegistered();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // YR / CnCNet spawner reads ANSI/UTF-8 without BOM cleanly; prefer UTF-8 (no BOM) or caller encoding
        var enc = encoding ?? new UTF8Encoding(false);
        File.WriteAllText(path, Serialize(), enc);
    }

    private static string StripComment(string line)
    {
        int semiIdx = line.IndexOf(';');
        return semiIdx >= 0 ? line.Substring(0, semiIdx) : line;
    }
}
