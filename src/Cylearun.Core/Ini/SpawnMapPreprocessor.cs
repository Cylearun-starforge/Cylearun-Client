using System.Text;

namespace Cylearun.Core.Ini;

public static class SpawnMapPreprocessor
{
    /// <summary>
    /// Promotes [MultiplayerDialogSettings] to the first section in a map file when present,
    /// avoiding a known YR engine quirk where late dialog sections are ignored during spawn.
    /// </summary>
    public static string PromoteMultiplayerDialogSettings(string mapContent)
    {
        if (string.IsNullOrEmpty(mapContent) ||
            mapContent.IndexOf("[MultiplayerDialogSettings]", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return mapContent;
        }

        var lines = mapContent.Replace("\r\n", "\n").Split('\n');
        int start = -1;
        int end = lines.Length;
        for (int i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (start < 0)
            {
                if (trimmed.Equals("[MultiplayerDialogSettings]", StringComparison.OrdinalIgnoreCase))
                    start = i;
            }
            else if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                end = i;
                break;
            }
        }

        if (start <= 0) return mapContent;

        var result = new StringBuilder(mapContent.Length + 4);
        for (int i = start; i < end; i++)
            result.AppendLine(lines[i]);
        if (end > start && lines[end - 1].Length > 0)
            result.AppendLine();

        for (int i = 0; i < lines.Length; i++)
        {
            if (i >= start && i < end) continue;
            result.AppendLine(lines[i]);
        }

        return result.ToString().TrimEnd() + Environment.NewLine;
    }

    public static void WriteSpawnMap(string sourcePath, string destinationPath, bool isMultiplayer)
    {
        if (!isMultiplayer)
        {
            File.Copy(sourcePath, destinationPath, overwrite: true);
            return;
        }

        var content = File.ReadAllText(sourcePath, Encoding.UTF8);
        var processed = PromoteMultiplayerDialogSettings(content);
        File.WriteAllText(destinationPath, processed, new UTF8Encoding(false));
    }
}
