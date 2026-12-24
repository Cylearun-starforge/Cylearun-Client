using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Cylearun.Core.Services;

public enum SupportEvent
{
    LauncherStarted,
    LauncherExited,
    LauncherCrashed,
    GameLaunchRequested,
    GameLaunchFailed,
    GameStarted,
    GameExited,
    GameCrashed,
    GameCrashedDuringShutdown,
    GameOutcomeUnknown,
    HistorySaveFailed,
    UpdateCheckFailed,
    UpdateDownloadFailed,
    UpdateCancelled,
    GameInstallStarted,
    LauncherInstallStarted,
    UpdateInterrupted,
    UpdateResumed,
    UpdateInstalled,
    UpdateInstallFailed,
    UpdateRestartFailed
}

/// <summary>Local support history. Never accept raw log messages or exception text.</summary>
public sealed class SupportLog
{
    private const int MaxFileBytes = 16 * 1024;
    private static readonly Type[] AllowedErrors =
    {
        typeof(FileNotFoundException), typeof(DirectoryNotFoundException), typeof(InvalidDataException),
        typeof(IOException), typeof(UnauthorizedAccessException), typeof(Win32Exception),
        typeof(ArgumentException), typeof(InvalidOperationException), typeof(NullReferenceException),
        typeof(IndexOutOfRangeException), typeof(FormatException), typeof(NotSupportedException),
        typeof(TypeInitializationException), typeof(OutOfMemoryException), typeof(Exception)
    };

    // Local files may have been edited. Recheck the closed set of fields before sharing.
    private static readonly Regex SafeLine = new(
        @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3}Z " +
        @"[0-9]{1,10}(?:\.[0-9]{1,10}){1,3} " +
        $"(?:{string.Join('|', Enum.GetNames<SupportEvent>())})" +
        $"(?: (?:{string.Join('|', AllowedErrors.Select(type => type.Name))})" +
        @" 0x[0-9A-F]{8}(?: (?:Core|Launcher|Updater)![0-9A-F]{8}\+[0-9A-F]{8})?)?\z",
        RegexOptions.Compiled);

    private readonly string _directory;
    private readonly Version _version;
    private bool _crashRecorded;
    private string Current => Path.Combine(_directory, "current.log");
    private string Previous => Path.Combine(_directory, "previous.log");
    private string Pending => Path.Combine(_directory, "crash.pending");

    public SupportLog(string directory, Version version)
    {
        _directory = directory;
        _version = version;
    }

    public static SupportLog? ForCurrentUser(Version version)
    {
        SupportLog? log = null;
        TryIO(() =>
        {
            if (Environment.GetEnvironmentVariable("CYLEARUN_DISABLE_LOCAL_LOG") == "1") return;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (Path.IsPathFullyQualified(local))
                log = new SupportLog(Path.Combine(local, "CylearunLauncher", "Logs"), version);
        });
        return log;
    }

    // Multiple launchers, the updater and the standalone reader share one pair of files.
    // Keep validation, rotation and append together, but never wait indefinitely on a crash path.
    private bool WithLogLock(Action action) => TryIO(() =>
    {
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_directory)).ToUpperInvariant();
        var key = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder));
        using var gate = new Mutex(false, "Cylearun.Support." + Convert.ToHexString(key));
        try
        {
            if (!gate.WaitOne(500)) return;
        }
        catch (AbandonedMutexException) { /* The previous process exited. Revalidate all files below. */ }
        try { action(); }
        finally { gate.ReleaseMutex(); }
    });

    public void Record(SupportEvent kind, Exception? error = null) => WithLogLock(() =>
    {
        // The same fatal exception can reach both WPF and the AppDomain.
        if (!Enum.IsDefined(kind) || kind == SupportEvent.LauncherCrashed && _crashRecorded) return;
        string line = FormattableString.Invariant($"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} {_version} {kind}");
        if (error != null)
        {
            var category = AllowedErrors.First(type => type.IsInstanceOfType(error));
            line += $" {category.Name} 0x{error.HResult:X8}{ClientLocation(error)}";
        }
        if (!IsDirectDirectory(_directory)) return;
        Directory.CreateDirectory(_directory);
        if (kind == SupportEvent.LauncherCrashed)
        {
            // A busy or damaged file must not prevent the next launch from offering guidance.
            _crashRecorded = true;
            TryIO(() => File.Open(Pending, FileMode.CreateNew, FileAccess.Write, FileShare.None).Dispose());
        }
        line += Environment.NewLine;
        var file = new FileInfo(Current);
        if (!CanModifyLog(file, out var separator)) return;
        // Every field is ASCII, including the date and version.
        if (file.Exists && file.Length + separator.Length + line.Length > MaxFileBytes)
        {
            if (!CanModifyLog(new FileInfo(Previous), out _)) return;
            File.Move(Current, Previous, overwrite: true);
            separator = "";
        }
        File.AppendAllText(Current, separator + line);
    });

    private static bool CanModifyLog(FileInfo file, out string separator)
    {
        // A same-named document may have unrelated content. Leave it intact, including at rotation.
        separator = "";
        if (!file.Exists) return !Directory.Exists(file.FullName);
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > MaxFileBytes) return false;
        using var stream = file.OpenRead();
        if (!IsSingleFile(stream)) return false;
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        while (reader.ReadLine() is { } row)
            if (!SafeLine.IsMatch(row)) return false;
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n') separator = Environment.NewLine;
        }
        return true;
    }

    private static string ClientLocation(Exception error)
    {
        // Resolve against the matching build offline. Never request source paths or line text.
        try
        {
            foreach (var frame in new StackTrace(error, false).GetFrames())
            {
                var method = frame.GetMethod();
                if (method == null) continue;
                var component = method.Module.Assembly.GetName().Name switch
                {
                    "Cylearun.Core" => "Core",
                    "Cylearun.Launcher" => "Launcher",
                    "Cylearun.Updater" => "Updater",
                    _ => null
                };
                if (component != null)
                    return $" {component}!{method.MetadataToken:X8}+{frame.GetILOffset():X8}";
            }
        }
        catch (Exception)
        {
            // A frame may not have metadata. Keep the failure code even then.
        }
        return "";
    }

    public bool TryConsumeCrashNotice()
    {
        bool consumed = false;
        return WithLogLock(() =>
        {
            if (!IsDirectDirectory(_directory) || !File.Exists(Pending) ||
                File.GetAttributes(Pending).HasFlag(FileAttributes.ReparsePoint)) return;
            using var marker = File.Open(Pending, FileMode.Open, FileAccess.Read, FileShare.Delete);
            if (!IsSingleFile(marker) || marker.Length != 0) return;
            File.Delete(Pending);
            consumed = true;
        }) && consumed;
    }

    public void RecordOutcome(SkirmishOutcome outcome) => Record(outcome switch
    {
        SkirmishOutcome.Exited => SupportEvent.GameExited,
        SkirmishOutcome.Crashed => SupportEvent.GameCrashed,
        SkirmishOutcome.CrashedDuringShutdown => SupportEvent.GameCrashedDuringShutdown,
        _ => SupportEvent.GameOutcomeUnknown
    });

    public SupportReport CaptureReport()
    {
        SupportReport report = SupportReport.Empty;
        WithLogLock(() =>
        {
            if (!IsDirectDirectory(_directory)) return;
            var rows = new List<string>();
            TryIO(() => rows.AddRange(ReadSafeLines(Previous)));
            TryIO(() => rows.AddRange(ReadSafeLines(Current)));
            if (rows.Count > 0) report = new SupportReport(rows.ToArray(), 2 * MaxFileBytes);
        });
        return report;
    }

    public bool TryExport(string destination) => CaptureReport().TryExport(destination);

    private static IEnumerable<string> ReadSafeLines(string path)
    {
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) yield break;
        using var file = File.OpenRead(path);
        if (!IsSingleFile(file) || file.Length > MaxFileBytes) yield break;
        using var reader = new StreamReader(file);
        while (reader.ReadLine() is { } row)
            if (SafeLine.IsMatch(row)) yield return row;
    }

    // NTFS hard links look like regular files. A write through one would change another document.
    private static bool IsSingleFile(FileStream file) => !OperatingSystem.IsWindows() ||
        (GetFileInformationByHandle(file.SafeFileHandle, out var info) && info.NumberOfLinks == 1);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint VolumeSerial, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    internal static bool IsDirectDirectory(string path)
    {
        // Inspect parents first, before looking up a child through a junction.
        var parents = new Stack<DirectoryInfo>();
        for (DirectoryInfo? directory = new(path); directory != null; directory = directory.Parent)
            parents.Push(directory);
        return parents.All(directory => !directory.Exists || !directory.Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    internal static bool TryIO(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException or
                                   ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
