using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Cylearun.Core.Services;

// Test-only controller, published for the same RID as the client. No test hooks in the product.
var mode = args[0];
var root = Path.GetFullPath(args[1]);
var cache = Path.Combine(root, ".updates");
var pending = Path.Combine(cache, "install.pending");
var catalog = Path.Combine(cache, "catalog.signed");
var runner = Path.Combine(cache, "runner", "Cylearun.Updater.exe");
var updater = Path.Combine(root, "Cylearun.Updater.exe");
var launcher = Path.Combine(root, "Cylearun.Launcher.exe");
var runtime = Path.Combine(root, "coreclr.dll");
using var http = new HttpClient();
var service = ComponentUpdateService.ForDistribution(root, http) ?? throw new Exception("Missing pin");
var old = service.ReadInstalled().Launcher;
if (mode == "parent")
{
    using var session = service.OpenSession();
    var signed = service.ReadCached()!;
    var offer = signed.ForVersions(old, "").Single();
    var start = service.PrepareUpdater(offer, signed.Revision);
    Require(start.FileName == runner && start.ArgumentList[1] == Environment.ProcessId.ToString(), "Wrong shadow handoff");
    using var child = Process.Start(start)!;
    Console.WriteLine(child.Id);
    Console.ReadLine(); // Controller releases the launcher session by allowing this parent to exit.
    return;
}

Environment.SetEnvironmentVariable("CYLEARUN_DISABLE_LOCAL_LOG", "1");
Environment.SetEnvironmentVariable("CYLEARUN_GAME_DIR", null);
var sentinel = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
File.SetLastWriteTimeUtc(runtime, sentinel); // consecutive builds may contain byte-identical runtimes
var keep = new[] { "Game/version", "Game/ra2md.ini", "Game/Maps/Custom/试验.map", "Game/Saved Games/test.sav",
    "userdata/settings.toml", "userdata/records.toml", "userdata/test.sav" };
foreach (var name in keep)
{
    var path = Path.Combine(root, name);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, "# keep " + name);
}
var legacy = Directory.CreateDirectory(Path.Combine(root, "Updater")).FullName;
foreach (var culture in new[] { "zh-Hans", "en" }) Directory.CreateDirectory(Path.Combine(legacy, culture));
var products = new[] { "Cylearun.Updater.dll", "Cylearun.Updater.exe", "coreclr.dll" };
var personal = Path.Combine(legacy, "keep.txt");
if (mode == "install") File.WriteAllText(personal, "preserve user content");
foreach (var name in products)
    File.Copy(Path.Combine(root, name), Path.Combine(legacy, name));
Directory.CreateDirectory(cache);
var bytes = File.ReadAllBytes(args[2] + ".signed");
File.WriteAllBytes(catalog, bytes.Append((byte)32).ToArray());
try { service.ReadCached(); throw new Exception("Accepted modified catalog"); }
catch (InvalidDataException) { }
File.WriteAllBytes(catalog, bytes);
var update = service.ReadCached()!.ForVersions(old, "").Single();
var zip = service.PackagePath(update.Component);
File.Copy(args[2] + ".zip", zip);
// A previous interrupted step keeps its backup. No new staging directory may appear yet.
var backups = Directory.EnumerateDirectories(root, ".update-*").ToHashSet();
using var parent = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) {
    ArgumentList = { "parent", root }, RedirectStandardInput = true, RedirectStandardOutput = true
})!;
try
{
    var pid = await parent.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(45));
    using var shadow = WaitForProgram(runner, int.Parse(pid!));
    Require(shadow.WaitForInputIdle(15000), "Shadow not ready");
    Require(!shadow.WaitForExit(1500) && !parent.HasExited && !File.Exists(pending) &&
        service.ReadInstalled().Launcher == old && backups.SetEquals(Directory.EnumerateDirectories(root, ".update-*")),
        "Installer changed files before parent exit");
    Console.WriteLine($"{mode}: {old} -> {update.Version}, runner {shadow.Id} waited for parent {parent.Id}");
    parent.StandardInput.Close();
    Require(parent.WaitForExit(10000) && parent.ExitCode == 0, "Parent failed");
    byte[]? interrupted = null;
    if (mode == "interrupt")
    {
        // Stop after at least one real replacement, before the version marker is committed.
        Until(() => File.Exists(pending) && File.GetLastWriteTimeUtc(runtime) != sentinel, "No partial install", timeoutSeconds: 90);
        shadow.Kill();
        Require(shadow.WaitForExit(10000) && service.ReadInstalled().Launcher == old &&
            service.ReadPendingInstall() == update, "No recoverable interruption");
        interrupted = File.ReadAllBytes(pending);
        File.Delete(runner); // recovery must stage a new shadow executable
        using var manual = Process.Start(new ProcessStartInfo(updater) { WorkingDirectory = root })!;
        Until(() => { manual.Refresh(); return manual.MainWindowTitle == "继续上次更新"; }, "No recovery dialog");
        // Exercise the Yes button of this trial's own recovery dialog, without global keystrokes.
        var yes = GetDlgItem(manual.MainWindowHandle, 6);
        Require(yes != IntPtr.Zero && PostMessage(yes, 0x00F5, IntPtr.Zero, IntPtr.Zero), "Cannot confirm recovery");
        Require(manual.WaitForExit(20000) && manual.ExitCode == 0, "Manual recovery failed");
        using var resumed = WaitForProgram(runner);
        Console.WriteLine($"Root updater {manual.Id} restarted recovery in runner {resumed.Id}");
        CheckInstall(resumed);
    }
    else CheckInstall(shadow);
    using var restarted = WaitForProgram(launcher);
    StopTrial(restarted);
    Require(service.ReadInstalled().Launcher == update.Version, "Wrong installed version");
    Require(!File.Exists(pending) && !File.Exists(zip), "Leftover update state");
    if (interrupted != null)
    {
        Require(!Directory.Exists(legacy), "Legacy updater still present");
        // Recovery after the version commit can only verify existing files and clear the cache.
        var marker = Path.Combine(root, "Cylearun.Launcher.dll");
        File.SetLastWriteTimeUtc(marker, sentinel);
        File.Copy(args[2] + ".zip", zip);
        File.WriteAllBytes(pending, interrupted);
        service.ResumeInterruptedInstall(update);
        Require(File.GetLastWriteTimeUtc(marker) == sentinel && service.ReadInstalled().Launcher == update.Version &&
            !File.Exists(pending) && !File.Exists(zip), "Committed recovery rewrote launcher or left pending files");
        Console.WriteLine($"Committed {update.Version} verified without replacing launcher");
    }
    else
    {
        Require(File.ReadAllText(personal) == "preserve user content", "Lost personal legacy file");
        foreach (var name in products) Require(!File.Exists(Path.Combine(legacy, name)), "Legacy file left: " + name);
    }
    foreach (var name in keep)
        Require(File.ReadAllText(Path.Combine(root, name)) == "# keep " + name, "Modified " + name);
    Require(File.GetLastWriteTimeUtc(runtime) != sentinel, "Shared runtime was not replaced");
    foreach (var target in Directory.EnumerateFiles(args[3], "*", SearchOption.AllDirectories))
    {
        string name = Path.GetRelativePath(args[3], target);
        Require(Digest(target).SequenceEqual(Digest(Path.Combine(root, name))), "Mismatch: " + name);
    }
    Console.WriteLine($"Verified {update.Version} full payload, runtime, protected files and legacy cleanup");
}
finally
{
    StopTrial(parent);
    foreach (string program in new[] { runner, updater, launcher })
        if (FindProgram(program) is { } owned) StopTrial(owned);
}

static byte[] Digest(string path)
{
    using var stream = File.OpenRead(path);
    using var hash = SHA256.Create();
    return hash.ComputeHash(stream);
}
static void Require(bool ok, string message) { if (!ok) throw new Exception(message); }
static void Until(Func<bool> predicate, string failure, int timeoutSeconds = 30)
{
    var watch = Stopwatch.StartNew();
    while (!predicate())
    {
        if (watch.Elapsed.TotalSeconds > timeoutSeconds) throw new TimeoutException(failure);
        Thread.Sleep(5);
    }
}
static void CheckInstall(Process process)
{
    _ = process.Handle; // retain the exit code of a runner created by a different process
    Require(process.WaitForExit(60000) && process.ExitCode == 0, "Shadow install failed");
}
static void StopTrial(Process process)
{
    if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
}
static Process? FindProgram(string path, int? pid = null)
{
    foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
    {
        try { if ((pid == null || process.Id == pid) && process.MainModule?.FileName == path) return process; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process.Dispose();
    }
    return null;
}
static Process WaitForProgram(string path, int? pid = null)
{
    Process? process = null;
    Until(() => (process = FindProgram(path, pid)) != null, "Did not start " + path);
    return process!;
}
[DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr dialog, int id);
[DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
