namespace Cylearun.Core.Services;

public sealed record SupportMatchSummary(string LauncherVersion, string Channel, string Engine,
    string EngineVersion, MatchKind Kind);

/// <summary>The exact, filtered text reviewed by the player, independent of further log writes.</summary>
public sealed class SupportReport
{
    internal static SupportReport Empty { get; } = new(Array.Empty<string>(), 0);

    internal SupportReport(string[] rows, int maxBytes)
    {
        // Normalizing LF or adding a final newline can grow the output.
        int first = rows.Length;
        while (first > 0)
        {
            int length = System.Text.Encoding.UTF8.GetByteCount(rows[first - 1]) + Environment.NewLine.Length;
            if (length > maxBytes) break;
            maxBytes -= length;
            first--;
        }
        LineCount = rows.Length - first;
        Text = LineCount == 0 ? "" : string.Join(Environment.NewLine, rows, first, LineCount) + Environment.NewLine;
    }

    public string Text { get; }
    public int LineCount { get; }

    // Rotation can leave a session's outcome without its launch in the captured text.
    public SupportMatchSummary? FindMatch(string sessionId) => Text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
        .Select(row => SupportLog.ParseLaunch(row, sessionId)).FirstOrDefault(match => match != null);

    public bool TryExport(string destination)
    {
        if (LineCount == 0) return false;
        bool written = false;
        return SupportLog.TryIO(() =>
        {
            var target = Path.GetFullPath(destination);
            var directory = Path.GetDirectoryName(target);
            if (directory == null || !SupportLog.IsDirectDirectory(directory)) return;
            if (File.Exists(target) || Directory.Exists(target)) return;

            // Publish only a complete report, even if a write or the final flush fails.
            var temporary = Path.Combine(directory, Path.GetRandomFileName());
            bool created = false;
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    using var writer = new StreamWriter(file);
                    writer.Write(Text);
                    writer.Flush();
                    file.Flush(flushToDisk: true);
                }
                File.Move(temporary, target, overwrite: false);
                written = true;
            }
            finally
            {
                if (created && !written) File.Delete(temporary);
            }
        }) && written;
    }
}
