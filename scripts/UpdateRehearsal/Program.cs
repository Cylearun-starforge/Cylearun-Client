using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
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
var server = new TrialRelease();
using var http = new HttpClient(server);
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
// Child processes have no access to the trial server. Keep any HTTP(S) requests on loopback.
Environment.SetEnvironmentVariable("HTTPS_PROXY", "http://127.0.0.1:1");
Environment.SetEnvironmentVariable("HTTP_PROXY", "http://127.0.0.1:1");
Environment.SetEnvironmentVariable("NO_PROXY", null);
var sentinel = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
File.SetLastWriteTimeUtc(runtime, sentinel); // consecutive builds may contain byte-identical runtimes
File.SetLastWriteTimeUtc(launcher, sentinel); // apphost version always changes before the launcher DLL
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
if (mode != "interrupt") File.WriteAllText(personal, "preserve user content");
foreach (var name in products)
    File.Copy(Path.Combine(root, name), Path.Combine(legacy, name));
Directory.CreateDirectory(cache);
var bytes = File.ReadAllBytes(args[2] + ".signed");
File.WriteAllBytes(catalog, bytes.Append((byte)32).ToArray());
try { service.ReadCached(); throw new Exception("Accepted modified catalog"); }
catch (InvalidDataException) { }
server.Catalog = bytes;
var update = (await service.CheckAsync()).ForVersions(old, "").Single();
Require(service.ReadCached()!.ForVersions(old, "").Single() == update, "Did not cache signed offer");
var zip = service.PackagePath(update.Component);
var archive = args[2] + ".zip";
var full = new FileInfo(archive).Length;
Require(update.Bytes == full, "Wrong signed ZIP size");
server.Archive = archive;
server.Url = update.Url;
server.ExpectRanges = args[4] == "indexed";
server.IgnoreRange = mode == "fallback";
var incremental = server.ExpectRanges && !server.IgnoreRange;
var reuseRuntime = incremental && Digest(runtime).SequenceEqual(Digest(Path.Combine(args[3], "coreclr.dll")));
long expected = incremental ? ChangedPayloadBytes(root, args[3], archive) : full;
if (mode == "interrupt" && incremental)
{
    server.Truncate = true;
    try { await service.StageAsync(update); throw new Exception("Accepted incomplete range"); }
    catch (EndOfStreamException) { }
    Require(server.Sent > 0 && server.Sent < expected && !File.Exists(zip) && !File.Exists(pending) &&
        File.GetLastWriteTimeUtc(launcher) == sentinel && service.ReadInstalled().Launcher == old,
        "Interrupted download changed installation or published an incomplete package");
    service = ComponentUpdateService.ForDistribution(root, http)!;
    Require(service.ReadCached()!.ForVersions(old, "").Single() == update, "Lost signed offer after interruption");
}
var staged = await service.StageAsync(update);
Require(server.ResumeAt == null && server.Sent == expected && expected > 0 && (!incremental || expected < full),
    $"Expected {expected} payload bytes, received {server.Sent} of {full}");
Require(File.Exists(staged) && File.Exists(zip) != incremental, "Wrong staging result");
Console.WriteLine($"{mode} {old} -> {update.Version}: {server.Sent:N0} compressed bytes / {full:N0} ZIP ({(double)server.Sent / full:P2})");
http.Dispose(); // installation and both recovery paths must work with no network
// A previous interrupted step keeps its backup. No new staging directory may appear yet.
var backups = Directory.EnumerateDirectories(root, ".update-*").ToHashSet();
using var parent = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) {
    ArgumentList = { "parent", root }, RedirectStandardInput = true, RedirectStandardOutput = true
})!;
try
{
    var pid = await parent.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(45));
    using var shadow = WaitForProgram(runner, int.Parse(pid!));
    try { _ = shadow.WaitForInputIdle(15000); } catch (InvalidOperationException) { }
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
        Until(() =>
        {
            if (shadow.HasExited) throw new Exception($"Shadow exited early ({shadow.ExitCode}) before partial install");
            return File.Exists(pending) && File.GetLastWriteTimeUtc(launcher) != sentinel;
        }, "No partial install", timeoutSeconds: 90, pollMs: 0);
        shadow.Kill();
        Require(shadow.WaitForExit(10000) && service.ReadInstalled().Launcher == old &&
            service.ReadPendingInstall() == update, "No recoverable interruption");
        interrupted = File.ReadAllBytes(pending);
        File.Delete(runner); // recovery must stage a new shadow executable
        using var manual = Process.Start(new ProcessStartInfo(updater) { WorkingDirectory = root })!;
        IntPtr dialog = IntPtr.Zero, yes = IntPtr.Zero;
        Until(() =>
        {
            if (manual.HasExited) throw new Exception($"Manual updater exited early ({manual.ExitCode})");
            (dialog, yes) = FindRecoveryDialog(manual.Id);
            return dialog != IntPtr.Zero && yes != IntPtr.Zero;
        }, "No recovery dialog");
        // Confirm via WM_COMMAND(IDYES=6) directly so unfocused headless CI dialogs in Session 0 always respond.
        Require(Win32.PostMessage(dialog, 0x0111, (IntPtr)6, yes), "Cannot confirm recovery");
        Require(manual.WaitForExit(20000) && manual.ExitCode == 0, "Manual recovery failed");
        using var resumed = WaitForProgram(runner);
        Console.WriteLine($"Root updater {manual.Id} restarted recovery in runner {resumed.Id}");
        CheckInstall(resumed);
    }
    else CheckInstall(shadow);
    using var restarted = WaitForProgram(launcher);
    StopTrial(restarted);
    Require(service.ReadInstalled().Launcher == update.Version, "Wrong installed version");
    Require(!File.Exists(pending) && !File.Exists(staged) && !File.Exists(zip), "Leftover update state");
    if (interrupted != null)
    {
        Require(!Directory.Exists(legacy), "Legacy updater still present");
        // Recovery after the version commit can only verify existing files and clear the cache.
        var marker = Path.Combine(root, "Cylearun.Launcher.dll");
        File.SetLastWriteTimeUtc(marker, sentinel);
        if (incremental) staged = await service.StageAsync(update); // all target files match, no HTTP
        else File.Copy(archive, zip);
        File.WriteAllBytes(pending, interrupted);
        service.ResumeInterruptedInstall(update);
        Require(File.GetLastWriteTimeUtc(marker) == sentinel && service.ReadInstalled().Launcher == update.Version &&
            !File.Exists(pending) && !File.Exists(staged) && !File.Exists(zip),
            "Committed recovery rewrote launcher or left pending files");
        Console.WriteLine($"Committed {update.Version} verified without replacing launcher");
    }
    else
    {
        Require(File.ReadAllText(personal) == "preserve user content", "Lost personal legacy file");
        foreach (var name in products) Require(!File.Exists(Path.Combine(legacy, name)), "Legacy file left: " + name);
    }
    foreach (var name in keep)
        Require(File.ReadAllText(Path.Combine(root, name)) == "# keep " + name, "Modified " + name);
    Require((File.GetLastWriteTimeUtc(runtime) == sentinel) == reuseRuntime, "Unexpected shared runtime replacement");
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

// Measure against the independently published trees and the ZIP central directory, not the signed index.
static long ChangedPayloadBytes(string root, string target, string archive)
{
    using var zip = ZipFile.OpenRead(archive);
    long bytes = 0;
    foreach (string file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
    {
        string name = Path.GetRelativePath(target, file);
        string installed = Path.Combine(root, name);
        if (File.Exists(installed) && Digest(installed).SequenceEqual(Digest(file))) continue;
        bytes += zip.GetEntry(name.Replace('\\', '/'))?.CompressedLength
            ?? throw new InvalidDataException("Missing ZIP entry: " + name);
    }
    return bytes;
}
static byte[] Digest(string path)
{
    using var stream = File.OpenRead(path);
    using var hash = SHA256.Create();
    return hash.ComputeHash(stream);
}
static void Require(bool ok, string message) { if (!ok) throw new Exception(message); }
static void Until(Func<bool> predicate, string failure, int timeoutSeconds = 30, int pollMs = 5)
{
    var watch = Stopwatch.StartNew();
    while (!predicate())
    {
        if (watch.Elapsed.TotalSeconds > timeoutSeconds) throw new TimeoutException(failure);
        Thread.Sleep(pollMs);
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
static (IntPtr Dialog, IntPtr YesButton) FindRecoveryDialog(int processId)
{
    IntPtr foundDialog = IntPtr.Zero, foundYes = IntPtr.Zero;
    Win32.EnumWindows((hwnd, _) =>
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint ownerPid);
        if (ownerPid != (uint)processId) return true;
        var yes = Win32.GetDlgItem(hwnd, 6);
        if (yes == IntPtr.Zero) return true;
        var buffer = new char[64];
        int len = Win32.GetWindowText(hwnd, buffer, buffer.Length);
        if (new string(buffer, 0, Math.Max(0, len)) != "继续上次更新") return true;
        foundDialog = hwnd;
        foundYes = yes;
        return false;
    }, IntPtr.Zero);
    return (foundDialog, foundYes);
}

// No public downloads. The pinned channel and its redirected package are served from trial artifacts.
internal sealed class TrialRelease : HttpMessageHandler
{
    private static readonly Uri Blob = new("https://release-assets.githubusercontent.com/trial.zip");
    public byte[] Catalog { get; set; } = Array.Empty<byte>();
    public string Archive { get; set; } = "";
    public Uri? Url { get; set; }
    public bool ExpectRanges { get; set; }
    public bool IgnoreRange { get; set; }
    public bool Truncate { get; set; }
    public (long From, long To)? ResumeAt { get; private set; }
    private long _sent;
    public long Sent => Interlocked.Read(ref _sent);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var uri = request.RequestUri!;
        if (request.Method != HttpMethod.Get) throw new Exception("Expected GET");
        if (uri.Host == "github.com" && uri.AbsolutePath.EndsWith(".signed", StringComparison.Ordinal))
            return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Catalog) });
        if ((request.Headers.Range != null) != ExpectRanges)
            throw new Exception($"Unexpected Range header for {uri}: {request.Headers.Range}");
        if (uri == Url)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = Blob } });
        if (uri != Blob) throw new Exception("Unexpected download URL");
        if (request.Headers.Range == null || IgnoreRange)
        {
            var file = File.OpenRead(Archive);
            Interlocked.Add(ref _sent, file.Length);
            return Task.FromResult(new HttpResponseMessage { Content = new StreamContent(file) });
        }
        using var input = File.OpenRead(Archive);
        if (request.Headers.Range.Unit != "bytes" ||
            request.Headers.Range.Ranges.Single() is not { From: long from, To: long to } || to >= input.Length)
            throw new Exception("Expected a bounded byte range");
        long length = to - from + 1;
        long count = length;
        if (Truncate)
        {
            Truncate = false;
            count = length / 2;
            ResumeAt = (from + count, to);
        }
        else if (ResumeAt is { } resume)
        {
            if ((from, to) != resume) throw new Exception($"Expected resume at {resume}, received {from}-{to}");
            Console.WriteLine($"Resumed exactly at bytes={from}-{to} after {Sent} bytes");
            ResumeAt = null;
        }
        input.Position = from;
        using var reader = new BinaryReader(input);
        var data = reader.ReadBytes(checked((int)count));
        Interlocked.Add(ref _sent, data.Length);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            RequestMessage = request,
            Content = new ByteArrayContent(data)
            {
                Headers = { ContentLength = length, ContentRange = new ContentRangeHeaderValue(from, to, input.Length) }
            }
        });
    }
}

internal static class Win32
{
    internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);
    [DllImport("user32.dll")] internal static extern IntPtr GetDlgItem(IntPtr dialog, int id);
    [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
