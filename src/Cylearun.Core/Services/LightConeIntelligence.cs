using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

internal static class LightConeIntelligence
{
    internal const string Section = "CylearunIntel";

    private static bool ValidText(string text, int limit) =>
        text.Length <= limit && !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl);

    private static string ReadText(IniSection section, string key, int limit)
    {
        string text = section.Get(key);
        if (section.TryGet(key + "Parts", out string raw))
        {
            // At most 1,800 UTF-8 bytes, split at character boundaries into up to 18 lines.
            if (!int.TryParse(raw, out int count) || count is < 1 or > 18) return "";
            var joined = new StringBuilder();
            for (int i = 1; i <= count; i++)
            {
                string part = section.Get(key + i);
                // The delimiters keep spaces at the split from being trimmed by INI readers.
                if (part.Length is < 3 or > 110 || part[0] != '|' || part[^1] != '|') return "";
                joined.Append(part, 1, part.Length - 2);
            }
            text = joined.ToString();
        }
        return ValidText(text, limit) ? text : "";
    }

    internal static MapIntelligence Read(IniDocument map)
    {
        var section = map.GetSection(Section);
        if (section?.Get("Version") != "1") return new MapIntelligence();
        var result = new MapIntelligence
        {
            Author = ReadText(section, "Author", 48),
            Briefing = ReadText(section, "Briefing", 600)
        };

        int width = map.GetInt("Header", "Width"), height = map.GetInt("Header", "Height");
        int left = map.GetInt("Header", "StartX"), top = map.GetInt("Header", "StartY");
        if (width <= 0 || height <= 0) return result;
        for (int i = 1; i <= 24; i++)
        {
            if (!section.TryGet($"Point{i}", out string value) || value.Length > 64) continue;
            var fields = value.Split(',', 3);
            if (fields.Length != 3 || !ValidText(fields[2], 24) ||
                !int.TryParse(fields[0], out int x) || x is < 0 or > 512 ||
                !int.TryParse(fields[1], out int y) || y is < 0 or > 512)
                continue;
            // The FA2 script brush reports isometric cells. Header waypoints round the
            // two half-cell axes in opposite directions before cropping the preview.
            double u = (256 + Math.Floor((x - y) / 2.0) - left) / width;
            double v = (Math.Ceiling((x + y) / 2.0) - top) / height;
            if (u is >= 0 and <= 1 && v is >= 0 and <= 1)
                result.Landmarks.Add(new MapLandmark { Label = fields[2], X = u, Y = v });
        }
        return result;
    }
}
