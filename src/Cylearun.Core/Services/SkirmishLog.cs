using System.Text;

namespace Cylearun.Core.Services;

internal sealed class SkirmishLogs
{
    private readonly string _debugDirectory;
    private readonly SkirmishLog? _engine;
    private readonly SkirmishLog? _syringe;
    private readonly HashSet<string>? _previousCrashes;

    public SkirmishLogs(string gameDirectory)
    {
        _debugDirectory = Path.Combine(gameDirectory, "debug");
        _engine = SkirmishLog.Capture(Path.Combine(_debugDirectory, "debug.log"));
        _syringe = SkirmishLog.Capture(Path.Combine(gameDirectory, "syringe.log"));
        _previousCrashes = CrashReports();
    }

    public SkirmishOutcome ReadOutcome()
    {
        // Syringe prints "Exiting on success" even after a fatal child exception.
        string engine = _engine?.ReadNewText() ?? "";
        string syringe = _syringe?.ReadNewText() ?? "";
        if (engine.Contains("Exception handler fired!") ||
            (_previousCrashes != null && CrashReports()?.Except(_previousCrashes).Any() == true))
            return SkirmishOutcome.Crashed;

        int loopEnd = engine.LastIndexOf("Game loop finished.", StringComparison.Ordinal);
        const string childExit = "SyringeDebugger::Run: Done with exit code ";
        int fault = syringe.LastIndexOf(childExit + "C000", StringComparison.Ordinal);
        if (fault < 0)
            return loopEnd >= 0 ? SkirmishOutcome.Exited : SkirmishOutcome.Unknown;

        // Only the observed shutdown sequence identifies the phase of the crash.
        bool closedAfterLoop = loopEnd >= 0 &&
            engine.LastIndexOf("Closing log file on request 111", StringComparison.Ordinal) > loopEnd;
        bool accessViolation = syringe.AsSpan(fault).StartsWith(childExit + "C0000005 (3221225477).", StringComparison.Ordinal);
        bool wrapperReturned = syringe.LastIndexOf("WinMain: Exiting on success.", StringComparison.Ordinal) > fault;
        return (closedAfterLoop || CompletedLightConeExit(engine, loopEnd)) && accessViolation && wrapperReturned
            ? SkirmishOutcome.CrashedDuringShutdown
            : SkirmishOutcome.Crashed;
    }

    // LC 0.9.01.06 can stop after resetting the message list, before the CY log-close marker.
    private static bool CompletedLightConeExit(string engine, int loopEnd)
    {
        if (loopEnd < 0) return false;
        int result = engine.LastIndexOf("SawCompletion=", StringComparison.Ordinal);
        int exit = engine.LastIndexOf("Processing EXIT event on frame ", StringComparison.Ordinal);
        int disconnect = engine.LastIndexOf("Disconnect_Gracefully", StringComparison.Ordinal);
        return result >= 0 && engine.AsSpan(result).StartsWith("SawCompletion=1", StringComparison.Ordinal)
            && result < exit && exit < disconnect && disconnect < loopEnd
            && engine.LastIndexOf("MessageListClass::Init(Width:", StringComparison.Ordinal) > loopEnd;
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
