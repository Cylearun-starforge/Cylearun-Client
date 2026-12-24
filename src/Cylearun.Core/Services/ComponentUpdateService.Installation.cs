using System.Text;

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

    public void InstallCached(UpdateComponent component, long revision)
    {
        using var session = OpenSession(installing: true);
        EnsureNoPendingInstall();
        var catalog = ReadCached();
        var versions = ReadInstalled();
        var offer = catalog?.ForVersions(versions.Launcher, versions.Game).SingleOrDefault(o => o.Component == component);
        if (offer == null || catalog?.Revision != revision)
            throw new InvalidDataException("更新清单或本机版本已变更，请重新检查更新。");
        var record = new InstallRecord(offer, revision,
            component == UpdateComponent.Game ? versions.Game : versions.Launcher);
        var file = CachedPackage(offer);
        ComponentInstaller.Apply(InstallRoot, component, file.FullName, offer.Sha256, offer.Version, verifyOnly: false,
            beforeInstall: () => WritePending(record),
            afterRollback: () => ClearPending(record));
        FinishInstall(file, record);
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
        if (pending != null) CachedPackage(pending.Offer);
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
        var file = CachedPackage(offer);
        ComponentInstaller.Apply(InstallRoot, offer.Component, file.FullName, offer.Sha256, offer.Version,
            verifyOnly: pending.Committed, beforeInstall: () => RequirePending(pending));
        FinishInstall(file, pending);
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
