using System.Text;
using System.Text.RegularExpressions;
using Cylearun.Core.Ini;

namespace Cylearun.Core.Services;

internal sealed class SkirmishLogs
{
    private readonly string _debugDirectory;
    private readonly SkirmishLog? _engine;
    private readonly SkirmishLog? _syringe;
    private readonly HashSet<string>? _previousCrashes;
    private readonly MatchStatistics _statistics;

    public SkirmishLogs(string gameDirectory, IniDocument spawn)
    {
        _statistics = new MatchStatistics(gameDirectory, spawn);
        _debugDirectory = Path.Combine(gameDirectory, "debug");
        _engine = SkirmishLog.Capture(Path.Combine(_debugDirectory, "debug.log"));
        _syringe = SkirmishLog.Capture(Path.Combine(gameDirectory, "syringe.log"));
        _previousCrashes = CrashReports();
    }

    public MatchConclusion ReadOutcome(int wrapperExitCode, TimeSpan duration)
    {
        string engine = _engine?.ReadNewText() ?? "";
        string syringe = _syringe?.ReadNewText() ?? "";
        var saw = LastNumber(engine, "SawCompletion=", out int result);
        if (saw is not (0 or 1)) saw = null;
        var frame = LastNumber(engine, "Processing EXIT event on frame ", out int exit);
        int disconnect = engine.LastIndexOf("Disconnect_Gracefully", StringComparison.Ordinal);
        int loopEnd = engine.LastIndexOf("Game loop finished.", StringComparison.Ordinal);
        bool cy = loopEnd >= 0 && engine.LastIndexOf("Closing log file on request 111", StringComparison.Ordinal) > loopEnd;
        bool lc = saw != null && frame != null && result < exit && exit < disconnect && disconnect < loopEnd;

        // Syringe prints "Exiting on success" even after a fatal child exception.
        var (fault, accessViolation) = ChildExit(syringe);
        bool shutdown = (cy || lc) && accessViolation;
        var report = _previousCrashes == null ? null : CrashReports()?.Except(_previousCrashes).MaxBy(path => path);
        if (wrapperExitCode != 0 || report != null || engine.Contains("Exception handler fired!") || (fault && !shutdown))
        {
            var snapshot = report == null ? null : SkirmishLog.Capture(report)?.Tail;
            return new(SkirmishOutcome.Crashed, duration, saw, frame, false, null,
                SummarizeCrash(snapshot) ?? SummarizeCrash(engine) ?? SummarizeCrash(syringe));
        }
        if (loopEnd < 0) return new(SkirmishOutcome.Unknown, duration, saw, frame, false, null);
        return new(SkirmishOutcome.Exited, duration, saw, frame, shutdown, saw == 0 ? "主动退出" : _statistics.Result());
    }

    private static (bool Fault, bool AccessViolation) ChildExit(string syringe)
    {
        const string marker = "SyringeDebugger::Run: Done with exit code ";
        int exit = syringe.LastIndexOf(marker, StringComparison.Ordinal);
        if (exit < 0) return (false, false);
        var code = syringe.AsSpan(exit + marker.Length);
        if (code.StartsWith("0 (0).", StringComparison.Ordinal)) return (false, false);
        if (syringe.LastIndexOf("WinMain: Exiting on success.", StringComparison.Ordinal) < exit)
            return (true, false);

        // LC may report 1 directly after the fatal exception. Earlier first-chance
        // exceptions are routinely handled, so only inspect the preceding line.
        if (code.StartsWith("1 (1).", StringComparison.Ordinal))
        {
            int line = syringe.LastIndexOf('\n', exit);
            if (line < 0) return (true, false);
            var previous = syringe.AsSpan(0, line).TrimEnd();
            return (true, previous[(previous.LastIndexOf('\n') + 1)..].Contains(
                "SyringeDebugger::HandleException: Exception (Code: 0xC0000005 at ", StringComparison.Ordinal));
        }
        return (true, code.StartsWith("C0000005 (3221225477).", StringComparison.Ordinal));
    }

    // Keep only the address and a module basename/offset, never a path or free-form log text.
    private static string? SummarizeCrash(string? tail)
    {
        if (string.IsNullOrEmpty(tail)) return null;
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        var address = Regex.Match(tail,
            @"\b(?:EIP\s*[:=]|(?:Exception|Code:)\s+(?:0x)?[0-9a-f]{8}\s+at|instruction at)\s*(?:0x)?([0-9a-f]{8})\b",
            options | RegexOptions.RightToLeft);
        if (!address.Success) return null;
        // Only an adjacent module can describe this instruction. Later stack frames are callers.
        var module = Regex.Match(tail[(address.Index + address.Length)..],
            @"\A[ \t]*(?:\r?\n[ \t]*)?(?:in |module[:=][ \t]*)?[\[(]?(?:[a-z]:[\\/][^\r\n]*[\\/])?" +
            @"([a-z0-9_.-]{1,64}\.(?:exe|dll|yrp)[ \t]{0,4}\+[ \t]{0,4}(?:0x)?[0-9a-f]{1,8}\b)", options);
        return "0x" + address.Groups[1].Value + (module.Success ? " " + module.Groups[1].Value : "");
    }

    private static int? LastNumber(string text, string marker, out int index)
    {
        index = text.LastIndexOf(marker, StringComparison.Ordinal);
        if (index < 0) return null;
        var tail = text.AsSpan(index + marker.Length);
        int length = 0;
        while (length < tail.Length && tail[length] is >= '0' and <= '9') length++;
        return int.TryParse(tail[..length], out int number) ? number : null;
    }

    private HashSet<string>? CrashReports()
    {
        try
        {
            return Directory.EnumerateDirectories(_debugDirectory, "snapshot-*")
                .Select(dir => Path.Combine(dir, "except.txt"))
                .Where(File.Exists)
                .ToHashSet();
        }
        catch (DirectoryNotFoundException)
        {
            return new HashSet<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

// Read only the final messages, even after a long AI match. Latin1 keeps byte
// offsets stable across the engine's mixed encodings and the markers are ASCII.
internal sealed record SkirmishLog(string FileName, long Length, string Tail)
{
    public static SkirmishLog? Capture(string path)
    {
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = file.Length;
            file.Position = Math.Max(0, length - 65536);
            using var reader = new StreamReader(file, Encoding.Latin1, detectEncodingFromByteOrderMarks: false);
            return new SkirmishLog(path, length, reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new SkirmishLog(path, 0, "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public string ReadNewText()
    {
        var current = Capture(FileName);
        if (current == null) return "";
        // Ares can rotate or overwrite the file. Discard an unchanged prefix
        // only when it still matches the same bytes in the previous log.
        long added = current.Length - Length;
        if (added < 0 || added >= current.Tail.Length) return current.Tail;
        int overlap = current.Tail.Length - (int)added;
        return Tail.EndsWith(current.Tail[..overlap], StringComparison.Ordinal)
            ? current.Tail[overlap..]
            : current.Tail;
    }
}
