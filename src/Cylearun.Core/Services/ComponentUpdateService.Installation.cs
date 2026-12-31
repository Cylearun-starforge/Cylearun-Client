using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cylearun.Core.Services;

public sealed partial class ComponentUpdateService
{
    private sealed record InstallRecord(ComponentUpdate Offer, long Revision, string Source, bool Committed = false);

    private string PendingPath => Path.Combine(_cache, "install.pending");
    private string InstallRoot => Path.GetDirectoryName(_cache)!;

    public static bool HasInstallRecord(string installRoot)
    {
        string cache = Path.Combine(installRoot, ".updates");
        try
        {
            if (File.GetAttributes(cache).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("更新目录不能是链接。");
            _ = File.GetAttributes(Path.Combine(cache, "install.pending"));
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private void EnsureNoPendingInstall()
    {
        if (ReadPendingInstall() != null)
            throw new InvalidDataException("请先继续上次中断的更新。");
    }

    private string LocalVersion(UpdateComponent component)
    {
        var installed = ReadInstalled();
        return component == UpdateComponent.Game ? installed.Game : installed.Launcher;
    }

    private InstallRecord NewInstall(UpdateComponent component, long revision)
    {
        EnsureNoPendingInstall();
        var catalog = ReadCached();
        var versions = ReadInstalled();
        var offer = catalog?.ForVersions(versions.Launcher, versions.Game).SingleOrDefault(o => o.Component == component);
        if (offer == null || catalog?.Revision != revision)
            throw new InvalidDataException("更新清单或本机版本已变更，请重新检查更新。");
        return new InstallRecord(offer, revision,
            component == UpdateComponent.Game ? versions.Game : versions.Launcher);
    }

    // A null revision resumes only the pending signed offer. The child rechecks the cache under
    // the exclusive install session after this process has exited and released its runtime.
    public ProcessStartInfo PrepareUpdater(ComponentUpdate expected, long? revision = null)
    {
        using var session = OpenSession();
        var record = revision.HasValue ? NewInstall(expected.Component, revision.Value) : ReadPending();
        if (record?.Offer != expected) throw new InvalidDataException("待安装的更新已变更，请重新检查。");
        if (StagedFiles(expected) is { } index)
        {
            var folder = PartsFolder(expected);
            foreach (var file in index)
                if (!file.Matches(ComponentInstaller.CheckedLauncherPath(InstallRoot, file.Path)))
                    file.Extract(PartPath(folder, file), Stream.Null);
        }
        else
        {
            using var package = CachedPackage(expected).OpenRead();
            using var sha = SHA256.Create();
            if (!Convert.ToHexString(sha.ComputeHash(package)).Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("本机更新包 SHA-256 校验失败，请保留备份。");
        }

        using var gate = LockRunner();
        string runner = IdleRunner();
        // A partially installed client may be missing a new dependency. Keep the previous
        // recovery copy intact until a complete replacement is ready on the same volume.
        string next = Path.Combine(_cache, Path.GetRandomFileName());
        string previous = Path.Combine(_cache, Path.GetRandomFileName());
        Directory.CreateDirectory(next);
        try
        {
            CopyUpdater(next);
            bool replace = Directory.Exists(runner);
            if (replace) Directory.Move(runner, previous);
            try { Directory.Move(next, runner); }
            catch
            {
                if (replace) Directory.Move(previous, runner);
                throw;
            }
            if (replace) Directory.Delete(previous, recursive: true);
        }
        finally { if (Directory.Exists(next)) Directory.Delete(next, recursive: true); }
        return new ProcessStartInfo(Path.Combine(runner, "Cylearun.Updater.exe"))
        {
            UseShellExecute = false, WorkingDirectory = runner,
            ArgumentList = { revision.HasValue ? "--install" : "--resume", Environment.ProcessId.ToString(),
                expected.Component.ToString(), revision?.ToString() ?? expected.Sha256 }
        };
    }

    private FileStream LockRunner() => new(Path.Combine(_cache, "runner.lock"), FileMode.OpenOrCreate, FileAccess.Read, FileShare.None);

    private string IdleRunner()
    {
        string runner = Path.Combine(_cache, "runner");
        if (!Directory.Exists(runner)) return runner;
        if (File.GetAttributes(runner).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("更新程序临时目录不能是链接或联接点。");
        string exe = Path.Combine(runner, "Cylearun.Updater.exe");
        if (File.Exists(exe))
        {
            if (File.GetAttributes(exe).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("更新程序不能是链接。");
            // Windows refuses write access to a running apphost, even while it waits for its parent.
            using var idle = File.Open(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        return runner;
    }

    public void CleanupIdleUpdater(bool cancelled = false)
    {
        try
        {
            // Startup requires an otherwise unused installation. A cancelling launcher
            // already holds its shared session and owns the copy it just prepared.
            using var session = OpenSession(installing: !cancelled);
            if (HasInstallRecord(InstallRoot)) return;
            using var gate = LockRunner();
            string runner = IdleRunner();
            if (Directory.Exists(runner)) Directory.Delete(runner, recursive: true);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { }
    }

    private void CopyUpdater(string runner)
    {
        void Copy(string name)
        {
            string source = Path.Combine(InstallRoot, name);
            if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("更新程序文件不能是链接。");
            File.Copy(source, Path.Combine(runner, name));
        }

        // Published self-contained runtime and native assets are flattened into the client root.
        // Read the copied manifest so the runtime sees exactly the dependencies selected here.
        const string manifest = "Cylearun.Updater.deps.json";
        Copy(manifest);
        foreach (string file in UpdaterFiles(Path.Combine(runner, manifest)))
            if (file != manifest) Copy(file);
    }

    internal static HashSet<string> UpdaterFiles(string manifest)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Cylearun.Updater.dll", "Cylearun.Core.dll", "Cylearun.Updater.runtimeconfig.json",
            "Cylearun.Updater.deps.json", "Cylearun.Updater.exe"
        };
        try
        {
            using var input = File.OpenRead(manifest);
            using var deps = JsonDocument.Parse(input);
            var root = deps.RootElement;
            string target = root.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
            foreach (var library in root.GetProperty("targets").GetProperty(target).EnumerateObject())
            foreach (var section in library.Value.EnumerateObject())
            {
                if (section.Name is not ("runtime" or "native")) continue;
                foreach (var asset in section.Value.EnumerateObject())
                {
                    string name = Path.GetFileName(asset.Name);
                    if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        Path.GetExtension(name) is not (".dll" or ".exe"))
                        throw new InvalidDataException("更新程序依赖文件名无效。");
                    files.Add(name);
                }
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException("更新程序依赖清单无效。请使用完整安装包修复。", error);
        }
        return files;
    }

    public void InstallCached(UpdateComponent component, long revision)
    {
        using var session = OpenSession(installing: true);
        var record = NewInstall(component, revision);
        ApplyCached(record, () => WritePending(record), () => ClearPending(record));
    }

    private void WritePending(InstallRecord record)
    {
        var (offer, revision, source, _) = record;
        var catalog = ReadCached();
        if (catalog == null || catalog.Revision != revision ||
            !catalog.ForVersions(source, source).Contains(offer) || LocalVersion(offer.Component) != source)
            throw new InvalidDataException("安装期间本机版本或清单已变更，请重新检查。");
        string temporary = Path.Combine(_cache, Path.GetRandomFileName());
        bool created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(Encoding.UTF8.GetBytes($"{offer.Component}\n{revision}\n{source}\n{offer.Sha256}"));
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, PendingPath);
            created = false;
        }
        finally { if (created) File.Delete(temporary); }
    }

    // No paths or payloads from the interrupted process are trusted. Only a release from the
    // original signed catalog can be applied, using its original version constraints.
    public ComponentUpdate? ReadPendingInstall()
    {
        var pending = ReadPending();
        if (pending != null && StagedFiles(pending.Offer) == null) CachedPackage(pending.Offer);
        return pending?.Offer;
    }

    private InstallRecord? ReadPending()
    {
        CheckCacheDirectory();
        FileAttributes attributes;
        try { attributes = File.GetAttributes(PendingPath); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        const string invalid = "上次更新记录与本机版本或签名清单不符。请保留安装目录，使用完整安装包修复。";
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException(invalid);
        using var input = File.OpenRead(PendingPath);
        if (input.Length is 0 or > 512) throw new InvalidDataException(invalid);
        using var reader = new StreamReader(input, Encoding.UTF8);
        var fields = reader.ReadToEnd().Split('\n');
        if (fields.Length != 4 || fields[0] is not ("Game" or "Launcher") ||
            !long.TryParse(fields[1], out long revision)) throw new InvalidDataException(invalid);
        var component = Enum.Parse<UpdateComponent>(fields[0]);
        var catalog = ReadCached();
        var offer = catalog?.ForVersions(fields[2], fields[2]).SingleOrDefault(o => o.Component == component);
        if (offer == null || catalog?.Revision != revision || offer.Sha256 != fields[3])
            throw new InvalidDataException(invalid);
        string current = LocalVersion(component);
        if (current != fields[2] && current != offer.Version) throw new InvalidDataException(invalid);
        return new InstallRecord(offer, revision, fields[2], current == offer.Version);
    }

    private void RequirePending(InstallRecord expected)
    {
        if (ReadPending() != expected)
            throw new InvalidDataException("本机版本或待恢复的更新记录有变化。请保留备份，重新核对安装目录。");
    }

    public void ResumeInterruptedInstall(ComponentUpdate? expected = null)
    {
        using var session = OpenSession(installing: true);
        var pending = ReadPending() ?? throw new InvalidDataException("未找到中断的更新。");
        var offer = pending.Offer;
        if (expected != null && expected != offer)
            throw new InvalidDataException("待恢复的更新已变更，请重新打开更新程序。");
        ApplyCached(pending, () => RequirePending(pending), null);
    }

    // Old clients can stage a full ZIP even when the signed catalog also carries an index.
    // The marker selects a transport only. Every installation re-verifies all signed content.
    private IReadOnlyList<UpdateFile>? StagedFiles(ComponentUpdate offer)
    {
        if (offer.Component != UpdateComponent.Launcher) return null;
        var catalog = ReadCached();
        if (catalog == null || !catalog.Includes(offer)) throw new InvalidDataException("更新清单已改变。");
        if (catalog.Files.Count == 0) return null;
        var folder = PartsFolder(offer);
        return Directory.Exists(folder) && File.Exists(ReadyPath(folder)) ? catalog.Files : null;
    }

    private void ApplyCached(InstallRecord record, Action beforeInstall, Action? afterRollback)
    {
        var offer = record.Offer;
        if (StagedFiles(offer) is { } index)
        {
            string folder = PartsFolder(offer);
            ComponentInstaller.ApplyFiles(InstallRoot, index, file => PartPath(folder, file), offer.Version,
                record.Committed, beforeInstall, afterRollback);
            ClearPending(record with { Committed = true });
            CleanupParts(offer, index);
            return;
        }
        var package = CachedPackage(offer);
        ComponentInstaller.Apply(InstallRoot, offer.Component, package.FullName, offer.Sha256, offer.Version,
            record.Committed, beforeInstall, afterRollback);
        FinishInstall(package, record);
    }

    private FileInfo CachedPackage(ComponentUpdate offer)
    {
        var file = new FileInfo(PackagePath(offer.Component));
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length != offer.Bytes)
            throw new InvalidDataException("本机更新包不可用。请保留安装目录，使用完整安装包修复。");
        return file;
    }

    private void ClearPending(InstallRecord record)
    {
        RequirePending(record);
        File.Delete(PendingPath);
    }

    private void FinishInstall(FileInfo file, InstallRecord record)
    {
        ClearPending(record with { Committed = true });
        try { file.Delete(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
