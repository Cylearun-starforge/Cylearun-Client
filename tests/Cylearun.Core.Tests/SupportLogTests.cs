using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class SupportLogTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"CY 故障日志 {Guid.NewGuid():N}");
    private string LogDirectory => Path.Combine(_root, "Logs");
    private string Report => Path.Combine(_root, "导出.txt");
    private SupportLog OpenLog() => new(LogDirectory, new Version(0, 3, 0));

    [TestInitialize]
    public void CreateRoot() => Directory.CreateDirectory(_root);

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    [DoNotParallelize]
    public void ForCurrentUser_RespectsDisabledLocalLogging()
    {
        const string name = "CYLEARUN_DISABLE_LOCAL_LOG";
        string? original = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, "1");
            Assert.IsNull(SupportLog.ForCurrentUser(new Version(0, 3, 0)));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, original);
        }
    }

    [TestMethod]
    public void CaptureReport_ExportsOnlyTheReviewedLinesEvenAfterTheLogsChange()
    {
        const string first = "2026-12-23T10:21:30.000Z 0.3.0 LauncherStarted";
        const string last = "2026-12-23T10:21:31.000Z 0.3.0 GameLaunchFailed IOException 0x80131620";
        Directory.CreateDirectory(LogDirectory);
        File.WriteAllLines(Path.Combine(LogDirectory, "previous.log"), new[] { first, "password=abc" });
        File.WriteAllLines(Path.Combine(LogDirectory, "current.log"), new[] { last });

        SupportReport preview = OpenLog().CaptureReport();
        Assert.AreEqual(2, preview.LineCount);
        string expected = first + Environment.NewLine + last + Environment.NewLine;
        Assert.AreEqual(expected, preview.Text);

        OpenLog().Record(SupportEvent.LauncherExited);
        File.Delete(Path.Combine(LogDirectory, "previous.log"));
        Assert.IsTrue(preview.TryExport(Report));
        CollectionAssert.AreEqual(System.Text.Encoding.UTF8.GetBytes(expected), File.ReadAllBytes(Report));
    }

    [TestMethod]
    public void CaptureReport_KeepsTheReadableFileWhenTheOtherOneIsBusy()
    {
        const string first = "2026-12-23T10:21:30.000Z 0.3.0 LauncherStarted";
        const string second = "2026-12-23T10:21:31.000Z 0.3.0 GameLaunchFailed";
        Directory.CreateDirectory(LogDirectory);
        string previous = Path.Combine(LogDirectory, "previous.log");
        string current = Path.Combine(LogDirectory, "current.log");
        File.WriteAllLines(previous, new[] { first });
        File.WriteAllLines(current, new[] { second });
        using (File.Open(previous, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.AreEqual(second + Environment.NewLine, OpenLog().CaptureReport().Text);
        using (File.Open(current, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.AreEqual(first + Environment.NewLine, OpenLog().CaptureReport().Text);
    }

    [TestMethod]
    public void Record_ConcurrentLaunchersCanShareTheSameLogsAcrossRotation()
    {
        var launchers = Enumerable.Range(0, 4).Select(_ => OpenLog()).ToArray();
        Parallel.ForEach(launchers, log =>
        {
            for (int i = 0; i < 100; i++) log.Record(SupportEvent.LauncherStarted);
        });
        var restarted = OpenLog();
        restarted.Record(SupportEvent.LauncherCrashed);
        var report = restarted.CaptureReport();
        Assert.AreEqual(401, report.LineCount);
        StringAssert.EndsWith(report.Text, " LauncherCrashed" + Environment.NewLine);
        foreach (string file in new[] { "current.log", "previous.log" })
            Assert.IsTrue(new FileInfo(Path.Combine(LogDirectory, file)).Length <= 16384);
    }

    [TestMethod]
    public void CaptureReport_KeepsNewestCompleteLinesWithin32KiBEvenWhenNormalizingLineEndings()
    {
        const string row = "2026-12-23T10:21:30.000Z 0.3.0.1234 GameLaunchFailed FileNotFoundException 0x80070002 Launcher!0600002A+00000010";
        const string newest = "2026-12-23T10:21:31.000Z 0.3.0.1234 GameLaunchFailed FileNotFoundException 0x80070002 Launcher!0600002A+00000010";
        // 145 rows of 112 ASCII bytes and 144 LF separators fill each 16 KiB file.
        Directory.CreateDirectory(LogDirectory);
        File.WriteAllText(Path.Combine(LogDirectory, "previous.log"), string.Join('\n', Enumerable.Repeat(row, 145)));
        File.WriteAllText(Path.Combine(LogDirectory, "current.log"), string.Join('\n', Enumerable.Repeat(row, 144).Append(newest)));

        var report = OpenLog().CaptureReport();
        Assert.AreEqual(OperatingSystem.IsWindows() ? 287 : 289, report.LineCount);
        StringAssert.StartsWith(report.Text, row + Environment.NewLine);
        StringAssert.EndsWith(report.Text, newest + Environment.NewLine);
        Assert.IsTrue(report.TryExport(Report));
        Assert.IsTrue(new FileInfo(Report).Length <= 32768);
    }

    [TestMethod]
    public void UpdateEvents_ReportOnlyKnownNamesAndCodes()
    {
        var log = OpenLog();
        var failure = new IOException(@"https://example.org/update?token=123 C:\Users\Amy password=secret");
        log.Record(SupportEvent.UpdateCheckFailed, failure);
        log.Record(SupportEvent.UpdateDownloadFailed, failure);
        log.Record(SupportEvent.UpdateCancelled);
        log.Record(SupportEvent.GameInstallStarted);
        log.Record(SupportEvent.LauncherInstallStarted);
        log.Record(SupportEvent.UpdateInterrupted);
        log.Record(SupportEvent.UpdateResumed);
        log.Record(SupportEvent.UpdateInstalled);
        log.Record(SupportEvent.UpdateInstallFailed, failure);
        log.Record(SupportEvent.UpdateRestartFailed, failure);
        log.Record((SupportEvent)int.MaxValue, failure);

        var lines = log.CaptureReport().Text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        CollectionAssert.AreEqual(new[]
        {
            "UpdateCheckFailed IOException 0x80131620", "UpdateDownloadFailed IOException 0x80131620",
            "UpdateCancelled", "GameInstallStarted", "LauncherInstallStarted", "UpdateInterrupted",
            "UpdateResumed", "UpdateInstalled", "UpdateInstallFailed IOException 0x80131620",
            "UpdateRestartFailed IOException 0x80131620"
        }, lines.Select(line => line.Split(' ', 3)[2]).ToArray());
    }

    [TestMethod]
    public void CaptureReport_AcceptsOnlyNumericUpdaterFrames()
    {
        const string failure = "2026-12-23T10:21:31.000Z 0.3.0 UpdateRestartFailed Win32Exception 0x80004005 ";
        Directory.CreateDirectory(LogDirectory);
        File.WriteAllLines(Path.Combine(LogDirectory, "current.log"), new[]
        {
            failure + "Updater!0600002A+00000010",
            failure + "Updater!0600002A+00000010 https://example.com",
            failure + "Updater!PASSWORD+00000010",
            failure + "Amy!0600002A+00000010"
        });

        Assert.AreEqual(failure + "Updater!0600002A+00000010" + Environment.NewLine, OpenLog().CaptureReport().Text);
    }

    [TestMethod]
    public void Export_AfterRestartIncludesFailureCodeButNoUserText()
    {
        var failure = new FileNotFoundException("昵称=Amy\n聊天=hello 密码=123", @"C:\Users\Amy\map.ini");
        failure.Data["details"] = "PASS secret";
        OpenLog().Record(SupportEvent.GameLaunchFailed, failure);

        Assert.IsTrue(OpenLog().TryExport(Report));
        StringAssert.Matches(File.ReadAllText(Report), new(
            @"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z 0\.3\.0 GameLaunchFailed FileNotFoundException 0x80070002\r?\n\z"));
    }

    [TestMethod]
    public void Export_PreservesTimelineAndDistinguishesGameOutcomesFromLauncherFailures()
    {
        var log = OpenLog();
        log.Record(SupportEvent.LauncherStarted);
        log.Record(SupportEvent.GameLaunchRequested);
        log.Record(SupportEvent.GameStarted);
        log.RecordOutcome(SkirmishOutcome.Crashed);
        log.RecordOutcome(SkirmishOutcome.CrashedDuringShutdown);
        log.RecordOutcome(SkirmishOutcome.Unknown);
        log.RecordOutcome(SkirmishOutcome.Exited);
        log.Record(SupportEvent.HistorySaveFailed, new UnauthorizedAccessException("private"));
        log.Record(SupportEvent.LauncherExited);

        Assert.IsTrue(log.TryExport(Report));
        CollectionAssert.AreEqual(new[]
        {
            "LauncherStarted", "GameLaunchRequested", "GameStarted", "GameCrashed",
            "GameCrashedDuringShutdown", "GameOutcomeUnknown", "GameExited",
            "HistorySaveFailed UnauthorizedAccessException 0x80070005", "LauncherExited"
        }, File.ReadAllLines(Report).Select(line => line.Split(' ', 3)[2]).ToArray());
    }

    [TestMethod]
    public void Crash_ReportedByTwoHandlersPromptsOnceAcrossRestarts()
    {
        var log = OpenLog();
        log.RecordOutcome(SkirmishOutcome.Crashed);
        Assert.IsFalse(OpenLog().TryConsumeCrashNotice());

        var error = new InvalidOperationException("secret");
        log.Record(SupportEvent.LauncherCrashed, error);
        log.Record(SupportEvent.LauncherCrashed, error);
        var restarted = OpenLog();
        restarted.Record(SupportEvent.LauncherStarted);
        Assert.IsTrue(restarted.TryConsumeCrashNotice());
        Assert.IsFalse(OpenLog().TryConsumeCrashNotice());
        Assert.IsTrue(restarted.TryExport(Report));
        var crashes = File.ReadAllLines(Report).Where(line => line.Contains("LauncherCrashed")).ToArray();
        Assert.AreEqual(1, crashes.Length);
        StringAssert.EndsWith(crashes.Single(), "LauncherCrashed InvalidOperationException 0x80131509");
    }

    [TestMethod]
    public void Crash_WhenTheCurrentLogIsDamagedStillOffersGuidanceOnRestart()
    {
        Directory.CreateDirectory(LogDirectory);
        string current = Path.Combine(LogDirectory, "current.log");
        File.WriteAllText(current, "2026-12-23T10:");
        OpenLog().Record(SupportEvent.LauncherCrashed);
        Assert.AreEqual("2026-12-23T10:", File.ReadAllText(current));
        var restarted = OpenLog();
        Assert.IsTrue(restarted.TryConsumeCrashNotice());
        Assert.IsFalse(restarted.TryConsumeCrashNotice());
        Assert.AreEqual(0, restarted.CaptureReport().LineCount);
    }

    [TestMethod]
    public void NonEmptyCrashMarker_IsNeitherConsumedNorReplaced()
    {
        Directory.CreateDirectory(LogDirectory);
        string marker = Path.Combine(LogDirectory, "crash.pending");
        File.WriteAllText(marker, "player notes");
        Assert.IsFalse(OpenLog().TryConsumeCrashNotice());
        OpenLog().Record(SupportEvent.LauncherCrashed);
        Assert.AreEqual("player notes", File.ReadAllText(marker));
        Assert.AreEqual(1, OpenLog().CaptureReport().LineCount);
    }

    [TestMethod]
    public void LinkedDirectory_CannotRedirectRecordingCaptureRemindersOrExports()
    {
        string other = Directory.CreateDirectory(Path.Combine(_root, "Other")).FullName;
        var independent = new SupportLog(other, new Version(0, 3, 0));
        independent.Record(SupportEvent.LauncherCrashed);
        if (OperatingSystem.IsWindows())
        {
            using var command = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", "/d /c mklink /J Logs Other")
                { WorkingDirectory = _root, UseShellExecute = false, CreateNoWindow = true })!;
            command.WaitForExit();
            Assert.AreEqual(0, command.ExitCode);
        }
        else Directory.CreateSymbolicLink(LogDirectory, other);

        try
        {
            var log = OpenLog();
            log.Record(SupportEvent.LauncherStarted);
            Assert.AreEqual(1, independent.CaptureReport().LineCount);
            Assert.IsFalse(log.TryConsumeCrashNotice());
            Assert.IsTrue(independent.TryConsumeCrashNotice());
            var preview = log.CaptureReport();
            Assert.AreEqual("", preview.Text);
            Assert.AreEqual(0, preview.LineCount);
            Assert.IsFalse(preview.TryExport(Report));
            Assert.IsFalse(independent.TryExport(Path.Combine(LogDirectory, "export.txt")));
            Assert.IsFalse(File.Exists(Path.Combine(other, "export.txt")));
        }
        finally { Directory.Delete(LogDirectory); }
    }

    [TestMethod]
    public void LinkedFiles_CannotSupplyRecordsOrReminders()
    {
        Directory.CreateDirectory(LogDirectory);
        var other = Directory.CreateDirectory(Path.Combine(_root, "Other")).FullName;
        var independent = new SupportLog(other, new Version(0, 3, 0));
        independent.Record(SupportEvent.LauncherCrashed);
        void Link(string name, string target)
        {
            if (OperatingSystem.IsWindows())
            {
                // Hard links require no Windows symlink privilege.
                using var command = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "cmd.exe", $@"/d /c mklink /H {name} ..\Other\{target}")
                    { WorkingDirectory = LogDirectory, UseShellExecute = false, CreateNoWindow = true })!;
                command.WaitForExit();
                Assert.AreEqual(0, command.ExitCode);
            }
            else File.CreateSymbolicLink(Path.Combine(LogDirectory, name), Path.Combine(other, target));
        }
        Link("current.log", "current.log");
        Link("previous.log", "current.log");
        Link("crash.pending", "crash.pending");

        var log = OpenLog();
        log.Record(SupportEvent.LauncherStarted);
        Assert.AreEqual(1, File.ReadAllLines(Path.Combine(other, "current.log")).Length);
        Assert.AreEqual(0, log.CaptureReport().LineCount);
        Assert.IsFalse(log.TryConsumeCrashNotice());
        Assert.IsTrue(File.Exists(Path.Combine(LogDirectory, "crash.pending")));
    }

    [TestMethod]
    public void Record_DoesNotAppendToOrRotateOverUnrelatedFiles()
    {
        Directory.CreateDirectory(LogDirectory);
        string current = Path.Combine(LogDirectory, "current.log");
        string previous = Path.Combine(LogDirectory, "previous.log");
        File.WriteAllText(current, "player notes");
        OpenLog().Record(SupportEvent.LauncherStarted);
        Assert.AreEqual("player notes", File.ReadAllText(current));

        File.WriteAllText(previous, "another document");
        const string row = "2026-12-23T10:21:30.000Z 0.3.0 GameExited\n";
        File.WriteAllText(current, string.Concat(Enumerable.Repeat(row, 390)));
        OpenLog().Record(SupportEvent.LauncherExited);
        Assert.AreEqual("another document", File.ReadAllText(previous));
    }

    [TestMethod]
    public void Record_PreservesAnExistingCompleteLineWithoutAFinalNewline()
    {
        Directory.CreateDirectory(LogDirectory);
        const string first = "2026-12-23T10:21:30.000Z 0.3.0 LauncherStarted";
        File.WriteAllText(Path.Combine(LogDirectory, "current.log"), first);
        OpenLog().Record(SupportEvent.LauncherExited);

        var report = OpenLog().CaptureReport();
        Assert.AreEqual(2, report.LineCount);
        StringAssert.StartsWith(report.Text, first + Environment.NewLine);
        StringAssert.EndsWith(report.Text, " 0.3.0 LauncherExited" + Environment.NewLine);
    }

    [TestMethod]
    public void UnavailableStorage_DoesNotInterruptTheLauncherOrClaimSuccess()
    {
        File.WriteAllText(LogDirectory, "occupied");
        var log = OpenLog();
        log.Record(SupportEvent.LauncherStarted);
        log.Record(SupportEvent.LauncherCrashed, new Exception());
        Assert.IsFalse(log.TryConsumeCrashNotice());
        Assert.IsFalse(log.TryExport(Report));
        Assert.IsFalse(File.Exists(Report));
        Assert.AreEqual("occupied", File.ReadAllText(LogDirectory));
    }

    [TestMethod]
    public void Export_RejectsUntrustedRowsAndNeverIncludesOtherFiles()
    {
        var log = OpenLog();
        log.Record(SupportEvent.GameLaunchFailed, new SecretException("chat"));
        File.WriteAllText(Path.Combine(LogDirectory, "game.log"), "password");
        File.AppendAllLines(Path.Combine(LogDirectory, "current.log"), new[]
        {
            "nick=Secret",
            "2026-12-23T10:21:30.000Z 0.3.0 LauncherStarted PASS abc",
            "2026-12-23T10:21:30.000Z 0.3.0 GameLaunchFailed SecretException 0x80131500",
            "2026-12-23T10:21:30.000Z 0.3.0 GameLaunchFailed Exception 0xPASSWORD",
            "2026-12-23T10:21:30.000Z 0.3.0 PlayerJoined",
            "2026-12-23T10:21:30.000Z Amy LauncherStarted",
            "nickname 0.3.0 LauncherStarted"
        });

        Assert.IsTrue(log.TryExport(Report));
        StringAssert.EndsWith(File.ReadAllLines(Report).Single(), "GameLaunchFailed Exception 0x80131500");
    }

    private sealed class SecretException : Exception
    {
        public SecretException(string message) : base(message) { }
    }

    [TestMethod]
    public void Rotation_KeepsTheRecentHistoryInOrderAndCapsExportAt32KiB()
    {
        var log = OpenLog();
        log.Record(SupportEvent.LauncherStarted);
        for (int i = 0; i < 400; i++) log.Record(SupportEvent.GameLaunchRequested);
        log.Record(SupportEvent.HistorySaveFailed);
        string firstReport = Path.Combine(_root, "first.txt");
        Assert.IsTrue(OpenLog().TryExport(firstReport));
        Assert.AreEqual(402, File.ReadAllLines(firstReport).Length);

        for (int i = 0; i < 400; i++) log.Record(SupportEvent.GameStarted);
        log.Record(SupportEvent.LauncherCrashed);
        Assert.IsTrue(OpenLog().TryExport(Report));
        Assert.IsTrue(new FileInfo(Report).Length <= 32768);
        var rows = File.ReadAllLines(Report);
        Assert.IsFalse(rows.Any(row => row.EndsWith("LauncherStarted")));
        Assert.IsTrue(rows.Any(row => row.EndsWith("HistorySaveFailed")));
        StringAssert.EndsWith(rows.Last(), "LauncherCrashed");
    }

    [TestMethod]
    public void Crash_IdentifiesClientCodeWithoutSerializingTheStackTrace()
    {
        var error = Assert.ThrowsException<InvalidOperationException>(() =>
            Ini.SpawnIniBuilder.BuildSkirmishIni(Array.Empty<Models.PlayerSlot>(), new Models.GameMatchOptions(), null));
        var log = OpenLog();
        log.Record(SupportEvent.LauncherCrashed, error);
        Assert.IsTrue(log.TryExport(Report));
        StringAssert.Matches(File.ReadAllLines(Report).Single(), new(
            @" LauncherCrashed InvalidOperationException 0x80131509 Core!06[0-9A-F]{6}\+[0-9A-F]{8}\z"));
    }

    [TestMethod]
    public async Task Export_OnWindowsTheFinalNameAppearsInOneRename()
    {
        if (!OperatingSystem.IsWindows()) return;
        var log = OpenLog();
        log.Record(SupportEvent.GameLaunchFailed);
        var published = new TaskCompletionSource<WatcherChangeTypes>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new FileSystemWatcher(_root, Path.GetFileName(Report));
        watcher.Created += (_, e) => published.TrySetResult(e.ChangeType);
        watcher.Renamed += (_, e) => published.TrySetResult(e.ChangeType);
        watcher.EnableRaisingEvents = true;

        Assert.IsTrue(log.TryExport(Report));
        Assert.AreEqual(WatcherChangeTypes.Renamed, await published.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        StringAssert.EndsWith(File.ReadAllLines(Report).Single(), "GameLaunchFailed");
        CollectionAssert.AreEqual(new[] { Report }, Directory.GetFiles(_root));
    }

    [TestMethod]
    public void Export_NeverOverwritesAnExistingPlayerFile()
    {
        var log = OpenLog();
        log.Record(SupportEvent.LauncherStarted);
        File.WriteAllText(Report, "my notes");
        Assert.IsFalse(log.TryExport(Report));
        Assert.AreEqual("my notes", File.ReadAllText(Report));
        CollectionAssert.AreEqual(new[] { Report }, Directory.GetFiles(_root));
    }

    [TestMethod]
    public void UnwritableCrashMarker_StillKeepsExactlyOneFatalRecord()
    {
        var log = OpenLog();
        Directory.CreateDirectory(Path.Combine(LogDirectory, "crash.pending"));
        var error = new Exception("secret");
        log.Record(SupportEvent.LauncherCrashed, error);
        log.Record(SupportEvent.LauncherCrashed, error);
        Assert.IsTrue(OpenLog().TryExport(Report));
        Assert.AreEqual(1, File.ReadAllLines(Report).Length);
    }
}
