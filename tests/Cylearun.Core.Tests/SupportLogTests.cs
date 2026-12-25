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
    public void Match_ReadsEachInstalledGameVersionAndRejectsFreeText()
    {
        var game = Directory.CreateDirectory(Path.Combine(_root, "External Engine")).FullName;
        var log = OpenLog();
        log.GameDirectory = game;
        var match = new MatchDiagnostics(true, MatchKind.Raid, "冰原", "ice", "传统", new[] { "Nova" });
        foreach (var version in new[] { "v0.4.2.01.Develop", "v0.4.2.05.D", @"C:\Users\Alice\password=example" })
        {
            File.WriteAllText(Path.Combine(game, "version"), "[DTA]\nVersion=" + version + "\n[FileVersions]\nVersion=bad");
            log.BeginMatch(match);
        }
        var rows = File.ReadAllLines(Path.Combine(LogDirectory, "current.log"));
        Assert.AreEqual(3, rows.Length);
        StringAssert.Contains(rows[0], "engine=LC engineVersion=v0.4.2.01.Develop match=raid");
        StringAssert.Contains(rows[1], "engine=LC engineVersion=v0.4.2.05.D match=raid");
        StringAssert.Contains(rows[2], "engine=LC engineVersion=- match=raid");
        Assert.IsFalse(rows[2].Contains("Alice") || rows[2].Contains("example"));
        Assert.AreEqual(3, OpenLog().CaptureReport().LineCount);
    }

    [TestMethod]
    public void Record_PreservesDuplicateKeyErrorButStripsRoomKeyParameters()
    {
        const string message = "An item with the same key has already been added. Key: Map";
        var log = OpenLog();
        log.Record(SupportEvent.GameLaunchFailed, new ArgumentException(message));
        log.Record(SupportEvent.GameLaunchFailed, new ArgumentException("连接失败 --roomKey example"));
        var preview = log.CaptureReport();
        StringAssert.Contains(preview.Text, message);
        Assert.IsFalse(preview.Text.Contains("example"));
    }

    [DataTestMethod]
    [DataRow("customPassword=example")]
    [DataRow("MODE #room +ntkl example 8")]
    public void Record_FiltersRoomKeysOnDiskAndEditedExportWithoutHidingDictionaryErrors(string credentials)
    {
        const string message = "The given key 'Map' was not present in the dictionary.";
        var log = OpenLog();
        log.Record(SupportEvent.GameLaunchFailed, new IOException("连接失败 " + credentials));
        log.Record(SupportEvent.GameLaunchFailed, new IOException(message));
        var file = Path.Combine(LogDirectory, "current.log");
        var rows = File.ReadAllLines(file);
        Assert.IsFalse(rows[0].Contains("example"), rows[0]);
        StringAssert.Contains(rows[1], message);
        File.WriteAllText(file, rows[1].Replace(message, "连接失败 " + credentials));
        var report = log.CaptureReport();
        Assert.IsTrue(report.TryExport(Report));
        StringAssert.EndsWith(report.Text, "message=\"连接失败 \"" + Environment.NewLine);
        Assert.IsFalse(File.ReadAllText(Report).Contains("example"));
    }

    [TestMethod]
    public void Rotation_ArchivesTheLastWholeRowsOfAnOversizedDamagedLogAndResumes()
    {
        Directory.CreateDirectory(LogDirectory);
        const string legacy = "2026-12-23T10:21:30.000Z 0.3.0 GameExited";
        var current = Path.Combine(LogDirectory, "current.log");
        var previous = Path.Combine(LogDirectory, "previous.log");
        File.WriteAllText(previous, new string('x', 32768));
        File.WriteAllText(current, new string('错', 6000) + "\n" + legacy);
        var log = OpenLog();
        log.Record(SupportEvent.LauncherStarted);
        log.Record(SupportEvent.LauncherExited);
        Assert.AreEqual(legacy, File.ReadAllText(previous));
        Assert.AreEqual(2, File.ReadAllLines(current).Length);
        Assert.AreEqual(3, log.CaptureReport().LineCount);
    }

    [TestMethod]
    public void Rotation_PreservesWholeUnicodeMessagesAndNormalizesCrashModuleSpacing()
    {
        var log = OpenLog();
        for (int n = 0; n < 4; n++)
            log.Record(SupportEvent.UpdateCheckFailed, new IOException($"第{n}次 \"重试\" " + new string('错', 4000)));
        var session = log.BeginMatch(new MatchDiagnostics(false, MatchKind.Skirmish, "雪地", "snow", "混战", new[] { "玩家" }));
        Assert.IsNotNull(session);
        session.Conclude(new MatchConclusion(SkirmishOutcome.Crashed, TimeSpan.FromSeconds(34), null, 97, false, null,
            "0x006847A2 Syringe.exe\t+\t0x2847A2"));
        var preview = log.CaptureReport();
        Assert.AreEqual(4, preview.LineCount);
        StringAssert.Contains(preview.Text, "第3次 \"\"重试\"\" " + new string('错', 4000));
        StringAssert.Contains(preview.Text, "crash=\"0x006847A2 Syringe.exe + 0x2847A2\"");
        foreach (var name in new[] { "current.log", "previous.log" })
            Assert.IsTrue(new FileInfo(Path.Combine(LogDirectory, name)).Length <= 16384);
        Assert.IsTrue(preview.TryExport(Report));
        Assert.IsTrue(new FileInfo(Report).Length <= 32768);
        Assert.AreEqual(preview.Text, File.ReadAllText(Report));
    }

    [DataTestMethod]
    [DataRow("NewRoomPassword=private&secret;tail")]
    [DataRow("\"JoinRoomPassword\":\"private secret\"")]
    [DataRow("RoomPassword=private&secret;tail")]
    [DataRow("JOIN #room private&secret;tail")]
    [DataRow("https://private:secret@example.invalid/room")]
    [DataRow("Authorization: Bearer private&secret;tail")]
    public void Record_StripsLaunchCredentialsEvenWithPunctuation(string detail)
    {
        var log = OpenLog();
        log.Record(SupportEvent.GameLaunchFailed, new IOException("连接失败 " + detail));
        var row = File.ReadAllLines(Path.Combine(LogDirectory, "current.log")).Single();
        StringAssert.Contains(row, "连接失败");
        foreach (string token in new[] { "private", "secret", "tail", "Password", "Bearer" })
            Assert.IsFalse(row.Contains(token), row);
        Assert.AreEqual(row + Environment.NewLine, log.CaptureReport().Text);
    }

    [TestMethod]
    public void Match_InvalidEngineValuesKeepTheOutcomeAndDoNotTriggerRotation()
    {
        var log = OpenLog();
        var match = log.BeginMatch(new MatchDiagnostics(true, MatchKind.Raid, "突袭", "raid", "传统", new[] { "指挥官" }));
        Assert.IsNotNull(match);
        match.Conclude(new MatchConclusion(SkirmishOutcome.Crashed, TimeSpan.FromSeconds(7), SawCompletion: 42,
            ExitFrame: -1, SilentShutdownFault: false, MatchResult: null, CrashSummary: "password=hidden"));
        match.ReturnToRoom(true);
        Assert.IsFalse(File.Exists(Path.Combine(LogDirectory, "previous.log")));
        var report = log.CaptureReport();
        Assert.AreEqual(3, report.LineCount);
        StringAssert.Contains(report.Text, "exitFrame=- durationMs=7000 SawCompletion=-");
        Assert.IsFalse(report.Text.Contains("hidden"));
    }

    [TestMethod]
    public void ReportFindsLaunchMetadataOnlyForRetainedSessions()
    {
        Directory.CreateDirectory(LogDirectory);
        File.WriteAllLines(Path.Combine(LogDirectory, "current.log"), new[]
        {
            "2026-12-23T10:21:30.000Z 0.5.0-dev.1 GameLaunchRequested v=2 channel=developer session=13 " +
                "engine=LC engineVersion=v0.4.2.01.Develop match=raid map=\"雪原\" mapId=\"snow\" mode=\"传统\" players=\"Alice\"",
            "2026-12-23T10:21:31.000Z 0.5.0 GameLaunchFailed v=2 channel=player session=1"
        });
        var report = OpenLog().CaptureReport();
        Assert.IsNull(report.FindMatch("1")); // The older launch was rotated out.
        var summary = report.FindMatch("13");
        Assert.IsNotNull(summary);
        Assert.AreEqual("0.5.0-dev.1", summary.LauncherVersion);
        Assert.AreEqual("developer", summary.Channel);
        Assert.AreEqual("LC", summary.Engine);
        Assert.AreEqual("v0.4.2.01.Develop", summary.EngineVersion);
        Assert.AreEqual(MatchKind.Raid, summary.Kind);
    }

    [TestMethod]
    public void Match_CorrelatesConcurrentLaunchersAndDistinguishesShutdownFromCrash()
    {
        var log = OpenLog();
        var room = log.BeginMatch(new MatchDiagnostics(true, MatchKind.Multiplayer, "围困之都", "zz", "传统",
            new[] { "Alice", "Bob" }, "#room42", "上海一号", 3, 37));
        var local = OpenLog().BeginMatch(new MatchDiagnostics(false, MatchKind.Skirmish, "雪原", "snow", "混战",
            new[] { "玩家甲" }));
        Assert.IsNotNull(room);
        Assert.IsNotNull(local);
        room.Started("0123456789abcdef0123456789abcdef01234567", new string('a', 64));
        room.Conclude(new MatchConclusion(SkirmishOutcome.Exited, TimeSpan.FromMilliseconds(12345), 1,
            336, true, "胜利", "0xDEADBEEF"));
        room.ReturnToRoom(true);
        local.Conclude(new MatchConclusion(SkirmishOutcome.Crashed, TimeSpan.FromSeconds(8), null,
            null, false, null, "0x006847A2 gamemd.exe+0x2847A2"));
        var rows = OpenLog().CaptureReport().Text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual(6, rows.Length);
        long Session(string row) => long.Parse(row.Split(" session=")[1].Split(' ')[0]);
        Assert.IsTrue(Session(rows[1]) > Session(rows[0]));
        foreach (int i in new[] { 2, 3, 4 }) Assert.AreEqual(Session(rows[0]), Session(rows[i]));
        Assert.AreEqual(Session(rows[1]), Session(rows[5]));
        StringAssert.Contains(rows[0], "engine=LC engineVersion=- match=multiplayer");
        StringAssert.Contains(rows[0], "map=\"围困之都\" mapId=\"zz\" mode=\"传统\" players=\"Alice,Bob\"");
        StringAssert.Contains(rows[0], "room=\"#room42\" tunnel=\"上海一号\" protocol=V3 pingMs=37");
        StringAssert.Contains(rows[1], "engine=CY engineVersion=- match=skirmish");
        StringAssert.EndsWith(rows[2], "mapSha1=01234567 ruleHash=aaaaaaaa");
        StringAssert.Contains(rows[3], " GameExited ");
        StringAssert.EndsWith(rows[3], "exitFrame=336 durationMs=12345 SawCompletion=1 silentC0000005=1 result=\"胜利\"");
        StringAssert.EndsWith(rows[4], "return=restored");
        StringAssert.Contains(rows[5], " GameCrashed ");
        StringAssert.EndsWith(rows[5], "crash=\"0x006847A2 gamemd.exe+0x2847A2\"");
    }

    [TestMethod]
    public void Record_RedactsFreeTextBeforeDiskAndAgainWhenCapturingAnEditedLog()
    {
        var log = new SupportLog(LogDirectory, "0.5.0-dev.1", "debug") { GameDirectory = @"C:\Users\Alice\Light Cone" };
        var error = new IOException("打开 c:/USERS/alice/Light Cone/Maps/test.map 失败\r\n" +
            @"D:\Users\Bob Smith\设置.ini --RoomPassword ""hidden word"" &token=key123");
        log.Record(SupportEvent.GameLaunchFailed, error);
        string current = Path.Combine(LogDirectory, "current.log");
        string row = File.ReadAllLines(current).Single();
        StringAssert.Contains(row, @"message=""打开 <GAME>/Maps/test.map 失败 <USER>\设置.ini");
        foreach (string value in new[] { "alice", "Bob", "hidden", "word", "key123", "RoomPassword", "token=" })
            Assert.IsFalse(row.Contains(value, StringComparison.OrdinalIgnoreCase), row);
        File.WriteAllText(current, row.Replace("<GAME>", @"C:\Users\Alice\Light Cone")
            .Replace("<USER>", "E:/users/Other").Replace("设置.ini", @"设置.ini 密码=不可见 PASS doNotShare"));
        var preview = log.CaptureReport();
        StringAssert.Contains(preview.Text, @"<GAME>/Maps/test.map 失败 <USER>\设置.ini");
        foreach (string value in new[] { "Alice", "Other", "不可见", "doNotShare" })
            Assert.IsFalse(preview.Text.Contains(value), preview.Text);
        Assert.IsTrue(preview.TryExport(Report));
        Assert.AreEqual(preview.Text, File.ReadAllText(Report));
    }

    [TestMethod]
    public void Record_ArchivesLegacyRowsAndKeepsSemVerAndChannelAcrossRestart()
    {
        Directory.CreateDirectory(LogDirectory);
        const string legacy = "2026-12-23T10:21:30.000Z 0.3.0 GameExited";
        File.WriteAllText(Path.Combine(LogDirectory, "current.log"), legacy);
        new SupportLog(LogDirectory, "0.5.0-dev.10+build.02", "developer").Record(SupportEvent.LauncherStarted);
        new SupportLog(LogDirectory, "0.5.0", "player").Record(SupportEvent.LauncherExited);
        Assert.AreEqual(legacy, File.ReadAllText(Path.Combine(LogDirectory, "previous.log")));
        var lines = OpenLog().CaptureReport().Text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual(3, lines.Length);
        Assert.AreEqual(legacy, lines[0]);
        StringAssert.EndsWith(lines[1], " 0.5.0-dev.10+build.02 LauncherStarted v=2 channel=developer");
        StringAssert.EndsWith(lines[2], " 0.5.0 LauncherExited v=2 channel=player");
    }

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
            for (int i = 0; i < 75; i++) log.Record(SupportEvent.LauncherStarted);
        });
        var restarted = OpenLog();
        restarted.Record(SupportEvent.LauncherCrashed);
        var report = restarted.CaptureReport();
        Assert.AreEqual(301, report.LineCount);
        StringAssert.Contains(report.Text, " LauncherCrashed v=2 channel=");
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
    public void UpdateEvents_ReportOnlyKnownNamesAndStripCredentials()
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
            "UpdateCheckFailed", "UpdateDownloadFailed",
            "UpdateCancelled", "GameInstallStarted", "LauncherInstallStarted", "UpdateInterrupted",
            "UpdateResumed", "UpdateInstalled", "UpdateInstallFailed",
            "UpdateRestartFailed"
        }, lines.Select(line => line.Split(' ')[2]).ToArray());
        foreach (var row in lines.Where(line => line.Contains("Failed")))
        {
            StringAssert.Contains(row, "error=IOException hresult=0x80131620");
            Assert.IsFalse(row.Contains("secret") || row.Contains("token=123") || row.Contains("Amy"), row);
        }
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
    public void Export_AfterRestartIncludesSingleLineMessageAndCodeWithoutExceptionData()
    {
        var failure = new FileNotFoundException("昵称=Amy\n聊天=hello 密码=123", @"C:\Users\Amy\map.ini");
        failure.Data["details"] = "PASS secret";
        OpenLog().Record(SupportEvent.GameLaunchFailed, failure);

        Assert.IsTrue(OpenLog().TryExport(Report));
        StringAssert.Matches(File.ReadAllText(Report), new(
            @"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z 0\.3\.0 GameLaunchFailed v=2 channel=\w+ error=FileNotFoundException hresult=0x80070002 message=""昵称=Amy 聊天=hello ""\r?\n\z"));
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
            "HistorySaveFailed", "LauncherExited"
        }, File.ReadAllLines(Report).Select(line => line.Split(' ')[2]).ToArray());
        StringAssert.Contains(File.ReadAllText(Report), "error=UnauthorizedAccessException hresult=0x80070005");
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
        StringAssert.Contains(crashes.Single(), "error=InvalidOperationException hresult=0x80131509");
    }

    [TestMethod]
    public void Crash_WhenTheCurrentLogIsDamagedStillOffersGuidanceOnRestart()
    {
        Directory.CreateDirectory(LogDirectory);
        string current = Path.Combine(LogDirectory, "current.log");
        File.WriteAllText(current, "2026-12-23T10:");
        OpenLog().Record(SupportEvent.LauncherCrashed);
        Assert.AreEqual("2026-12-23T10:", File.ReadAllText(Path.Combine(LogDirectory, "previous.log")));
        StringAssert.Contains(File.ReadAllText(current), "LauncherCrashed");
        var restarted = OpenLog();
        Assert.IsTrue(restarted.TryConsumeCrashNotice());
        Assert.IsFalse(restarted.TryConsumeCrashNotice());
        Assert.AreEqual(1, restarted.CaptureReport().LineCount);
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
    public void Record_ArchivesUnrecognizedRowsAndContinuesAcrossRotations()
    {
        Directory.CreateDirectory(LogDirectory);
        string current = Path.Combine(LogDirectory, "current.log");
        string previous = Path.Combine(LogDirectory, "previous.log");
        foreach (var text in new[] { "unexpected data", "more invalid data" })
        {
            File.WriteAllText(current, text);
            OpenLog().Record(SupportEvent.LauncherStarted);
            Assert.AreEqual(text, File.ReadAllText(previous));
            StringAssert.Contains(File.ReadAllText(current), "LauncherStarted");
            Assert.AreEqual(1, OpenLog().CaptureReport().LineCount);
        }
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
        StringAssert.Contains(report.Text, " 0.3.0 LauncherExited v=2");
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
        StringAssert.Contains(File.ReadAllLines(Report).Single(), "error=Exception hresult=0x80131500");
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
        for (int i = 0; i < 280; i++) log.Record(SupportEvent.GameLaunchRequested);
        log.Record(SupportEvent.HistorySaveFailed);
        string firstReport = Path.Combine(_root, "first.txt");
        Assert.IsTrue(OpenLog().TryExport(firstReport));
        Assert.AreEqual(282, File.ReadAllLines(firstReport).Length);

        for (int i = 0; i < 280; i++) log.Record(SupportEvent.GameStarted);
        log.Record(SupportEvent.LauncherCrashed);
        Assert.IsTrue(OpenLog().TryExport(Report));
        Assert.IsTrue(new FileInfo(Report).Length <= 32768);
        var rows = File.ReadAllLines(Report);
        Assert.IsFalse(rows.Any(row => row.Contains(" LauncherStarted ")));
        Assert.IsTrue(rows.Any(row => row.Contains(" HistorySaveFailed ")));
        StringAssert.Contains(rows.Last(), " LauncherCrashed ");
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
            @" LauncherCrashed v=2 channel=\w+ error=InvalidOperationException hresult=0x80131509 location=Core!06[0-9A-F]{6}\+[0-9A-F]{8} message="));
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
        StringAssert.Contains(File.ReadAllLines(Report).Single(), " GameLaunchFailed v=2 ");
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
