using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text;
using System.Reflection;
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
    UpdateRestartFailed,
    RoomReturn
}

/// <summary>Local support history shared by the client, updater and offline viewer.</summary>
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
    private const string Timestamp = @"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3}Z";
    private const string Number = "(?:0|[1-9][0-9]*)";
    private const string Pre = "(?:" + Number + "|[0-9]*[A-Za-z-][A-Za-z0-9-]*)";
    private const string SemVer = Number + @"\." + Number + @"\." + Number +
        "(?:-" + Pre + @"(?:\." + Pre + @")*)?(?:\+[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?";
    private static readonly string Events = string.Join('|', Enum.GetNames<SupportEvent>());
    private static readonly string Errors = string.Join('|', AllowedErrors.Select(type => type.Name));
    private static readonly Regex LegacyLine = new(
        @"\A" + Timestamp + @" [0-9]{1,10}(?:\.[0-9]{1,10}){1,3} " +
        $"(?:{Events})(?: (?:{Errors})" +
        @" 0x[0-9A-F]{8}(?: (?:Core|Launcher|Updater)![0-9A-F]{8}\+[0-9A-F]{8})?)?\z");

    // Keep timestamp, version and event in the same columns as the original format.
    private static readonly Regex StructuredLine = new(
        @"\A" + Timestamp + " (?<version>" + SemVer + $") (?<event>{Events}) v=2 channel=(?<channel>player|developer|debug)" +
        SupportMatch.Pattern +
        $"(?: error=(?:{Errors})" + @" hresult=0x[0-9A-F]{8}(?: location=(?:Core|Launcher|Updater|Support)![0-9A-F]{8}\+[0-9A-F]{8})? message=" + SupportRedactor.Quoted + @")?\z",
        RegexOptions.Compiled);

#if DEBUG
    private const string BuildChannel = "debug";
#elif DEVELOPER
    private const string BuildChannel = "developer";
#else
    private const string BuildChannel = "player";
#endif
    private readonly string _directory;
    private readonly string _version;
    private readonly string _channel;
    private SupportRedactor _redactor = new();
    internal SupportRedactor Redactor => _redactor;
    private string? _gameDirectory;
    public string? GameDirectory
    {
        set
        {
            _gameDirectory = value;
            _redactor = new SupportRedactor(value);
        }
    }
    private bool _crashRecorded;
    private string Current => Path.Combine(_directory, "current.log");
    private string Previous => Path.Combine(_directory, "previous.log");
    private string Pending => Path.Combine(_directory, "crash.pending");

    public SupportLog(string directory, Version version)
        : this(directory, NumericVersion(version), BuildChannel) { }

    private static string NumericVersion(Version version) =>
        $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}" +
        (version.Revision > 0 ? $"+{version.Revision}" : "");

    public SupportLog(string directory, string version, string channel)
    {
        if (!Regex.IsMatch(version, @"\A" + SemVer + @"\z")) throw new ArgumentException(nameof(version));
        if (channel is not ("player" or "developer" or "debug")) throw new ArgumentException(nameof(channel));
        _channel = channel;
        _directory = directory;
        _version = version;
    }

    public static SupportLog? ForCurrentUser(Version version) => ForCurrentUser(NumericVersion(version), BuildChannel);

    public static SupportLog? ForCurrentUser(Assembly client)
    {
        var version = client.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return ForCurrentUser(version ?? NumericVersion(client.GetName().Version ?? new Version()), BuildChannel);
    }

    public static SupportLog? ForCurrentUser(string version, string channel)
    {
        SupportLog? log = null;
        TryIO(() =>
        {
            if (Environment.GetEnvironmentVariable("CYLEARUN_DISABLE_LOCAL_LOG") == "1") return;
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (Path.IsPathFullyQualified(local))
                log = new SupportLog(Path.Combine(local, "CylearunLauncher", "Logs"), version, channel)
                    { GameDirectory = SettingsService.AutoDetectGameDirectory() };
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

    public void Record(SupportEvent kind, Exception? error = null) => RecordMatch(kind, "", error);

    internal void RecordMatch(SupportEvent kind, string fields, Exception? error = null) =>
        WithLogLock(() => Append(kind, fields, error));

    public SupportMatch? BeginMatch(MatchDiagnostics match)
    {
        var directory = _gameDirectory;
        string version = "-";
        if (!string.IsNullOrWhiteSpace(directory)) TryIO(() => version = InstalledVersions.ReadGame(directory));
        SupportMatch? session = null;
        WithLogLock(() =>
        {
            if (!IsDirectDirectory(_directory)) return;
            // Allocate and publish under the directory mutex so concurrent clients cannot reuse an ID.
            long id = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var file in new[] { Previous, Current })
                TryIO(() =>
                {
                    foreach (var row in ReadSafeLines(file))
                        if (long.TryParse(StructuredLine.Match(row).Groups["id"].Value, out long prior))
                            id = Math.Max(id, prior + 1);
                });
            session = new SupportMatch(this, id);
            Append(SupportEvent.GameLaunchRequested, $" session={id}" + match.Fields(_redactor, version), null);
        });
        return session;
    }

    private void Append(SupportEvent kind, string fields, Exception? error)
    {
        // The same fatal exception can reach both WPF and the AppDomain.
        if (!Enum.IsDefined(kind) || kind == SupportEvent.LauncherCrashed && _crashRecorded) return;
        string line = FormattableString.Invariant($"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} {_version} {kind} v=2 channel={_channel}{fields}");
        if (error != null)
        {
            var category = AllowedErrors.First(type => type.IsInstanceOfType(error));
            string message;
            try { message = error.Message; }
            catch (Exception) { message = ""; }
            line += $" error={category.Name} hresult=0x{error.HResult:X8}{ClientLocation(error)} message={_redactor.Quote(message)}";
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
        if (Encoding.UTF8.GetByteCount(line) > MaxFileBytes) return;
        var file = new FileInfo(Current);
        if (!InspectLog(file, out var separator, out bool rotate)) return;
        if (rotate || file.Exists && file.Length + separator.Length + Encoding.UTF8.GetByteCount(line) > MaxFileBytes)
        {
            if (!InspectLog(new FileInfo(Previous), out _, out _)) return;
            File.Move(Current, Previous, overwrite: true);
            separator = "";
        }
        File.AppendAllText(Current, separator + line);
        TryIO(TrimOversizedArchive);
    }

    // An interrupted upgrade or a foreign file may exceed the log budget. Keep only whole
    // rows from its tail. Never read an unbounded file or trim through another file's link.
    private void TrimOversizedArchive()
    {
        var archive = new FileInfo(Previous);
        if (!archive.Exists || archive.Attributes.HasFlag(FileAttributes.ReparsePoint) || archive.Length <= MaxFileBytes) return;
        using var stream = archive.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (!IsSingleFile(stream) || stream.Length <= MaxFileBytes) return;
        stream.Seek(-MaxFileBytes - 1, SeekOrigin.End);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var tail = reader.ReadBytes(MaxFileBytes + 1);
        int boundary = Array.IndexOf(tail, (byte)'\n');
        stream.Position = 0;
        if (boundary >= 0) stream.Write(tail.AsSpan(boundary + 1));
        stream.SetLength(stream.Position);
    }

    private static bool InspectLog(FileInfo file, out string separator, out bool rotate)
    {
        rotate = false;
        separator = "";
        if (!file.Exists) return !Directory.Exists(file.FullName);
        if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        using var stream = file.OpenRead();
        if (!IsSingleFile(stream)) return false;
        if (stream.Length > MaxFileBytes)
        {
            rotate = true;
            return true;
        }
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        while (reader.ReadLine() is { } row)
            if (!StructuredLine.IsMatch(row)) rotate = true;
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
                    "Cylearun.Support" => "Support",
                    _ => null
                };
                if (component != null)
                    return $" location={component}!{method.MetadataToken:X8}+{frame.GetILOffset():X8}";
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

    public void RecordOutcome(SkirmishOutcome outcome) => Record(OutcomeEvent(outcome));

    internal static SupportEvent OutcomeEvent(SkirmishOutcome outcome) => outcome switch
    {
        SkirmishOutcome.Exited => SupportEvent.GameExited,
        SkirmishOutcome.Crashed => SupportEvent.GameCrashed,
        SkirmishOutcome.CrashedDuringShutdown => SupportEvent.GameCrashedDuringShutdown,
        _ => SupportEvent.GameOutcomeUnknown
    };

    internal static SupportMatchSummary? ParseLaunch(string row, string sessionId)
    {
        var fields = StructuredLine.Match(row).Groups;
        if (fields["event"].Value != nameof(SupportEvent.GameLaunchRequested) || fields["id"].Value != sessionId ||
            !Enum.TryParse<MatchKind>(fields["kind"].Value, true, out var kind)) return null;
        return new(fields["version"].Value, fields["channel"].Value, fields["engine"].Value,
            fields["engineVersion"].Value, kind);
    }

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

    private IEnumerable<string> ReadSafeLines(string path)
    {
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) yield break;
        using var file = File.OpenRead(path);
        if (!IsSingleFile(file) || file.Length > MaxFileBytes) yield break;
        using var reader = new StreamReader(file);
        while (reader.ReadLine() is { } row)
            if (LegacyLine.IsMatch(row)) yield return row;
            else if (StructuredLine.IsMatch(row)) yield return _redactor.Recheck(row);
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
