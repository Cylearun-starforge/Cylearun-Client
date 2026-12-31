using System.Net;
using System.Net.Http.Headers;

namespace Cylearun.Core.Services;

public sealed partial class ComponentUpdateService
{
    private string PartsFolder(ComponentUpdate offer) =>
        GamePathGuard.ResolveSafeChildPath(_cache, "files-" + offer.Sha256, expectDirectory: true);

    private static string PartPath(string folder, UpdateFile file) =>
        GamePathGuard.ResolveSafeChildPath(folder, file.Offset.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".part");

    private static string ReadyPath(string folder) => GamePathGuard.ResolveSafeChildPath(folder, "ready");

    private FileStream LockParts() => new(GamePathGuard.ResolveSafeChildPath(_cache, "files.lock"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private void CleanupParts(ComponentUpdate offer, IReadOnlyList<UpdateFile> index)
    {
        try
        {
            var folder = PartsFolder(offer);
            if (!Directory.Exists(folder)) return;
            File.Delete(ReadyPath(folder));
            foreach (var file in index) File.Delete(PartPath(folder, file));
            Directory.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    private async Task<string> StageFilesAsync(ComponentUpdate offer, IReadOnlyList<UpdateFile> index,
        IProgress<int>? progress, IProgress<long>? plannedBytes, Action checkOffer, CancellationToken ct)
    {
        using var gate = LockParts();
        checkOffer();
        try
        {
            return await DownloadFilesAsync(offer, index, progress, plannedBytes, checkOffer, ct).ConfigureAwait(false);
        }
        catch
        {
            // A concurrent catalog refresh could not retire the old parts while we held the lock.
            try
            {
                if (ReadCached() is { } current &&
                    !offer.Sha256.Equals(current.Launcher?.Sha256, StringComparison.OrdinalIgnoreCase))
                    CleanupParts(offer, index);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private async Task<string> DownloadFilesAsync(ComponentUpdate offer, IReadOnlyList<UpdateFile> index,
        IProgress<int>? progress, IProgress<long>? plannedBytes, Action checkOffer, CancellationToken ct)
    {
        string folder = PartsFolder(offer);
        Directory.CreateDirectory(folder);
        string ready = ReadyPath(folder);
        File.Delete(ready);
        var pending = new List<(UpdateFile File, long Start)>();
        long remaining = 0, space = 0;
        foreach (var file in index)
        {
            ct.ThrowIfCancellationRequested();
            string target = ComponentInstaller.CheckedLauncherPath(InstallRoot, file.Path);
            if (file.Matches(target)) continue;
            space += file.Bytes + (File.Exists(target) ? new FileInfo(target).Length : 0);
            string path = PartPath(folder, file);
            var part = new FileInfo(path);
            long start = part.Exists ? part.Length : 0;
            if (start > file.CompressedBytes) { File.Delete(path); start = 0; }
            if (file.CompressedBytes == 0 && !File.Exists(path))
                using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            if (start == file.CompressedBytes)
            {
                try { file.Extract(path, Stream.Null); continue; }
                catch (InvalidDataException) when (start > 0) { File.Delete(path); start = 0; }
            }
            pending.Add((file, start));
            remaining += file.CompressedBytes - start;
        }

        plannedBytes?.Report(remaining);
        var drive = new DriveInfo(Path.GetPathRoot(InstallRoot)!);
        if (drive.DriveType == DriveType.Fixed && drive.AvailableFreeSpace < remaining + space)
            throw new InvalidDataException("磁盘空间不足，无法暂存并备份本次更新。");
        long received = 0;
        int previous = -1;
        void Report(int count)
        {
            lock (pending)
            {
                received += count;
                int percent = (int)Math.Min(99, received * 100 / Math.Max(1, remaining));
                if (percent != previous) progress?.Report(previous = percent);
            }
        }

        // Probe once before parallelizing. If a later request loses Range support, only one
        // worker consumes the full ZIP and the others stop scheduling transfers.
        Uri asset = offer.Url;
        int full = 0;
        async Task Download((UpdateFile File, long Start) item, bool first)
        {
            if (Volatile.Read(ref full) != 0) return;
            var (file, start) = item;
            string path = PartPath(folder, file);
            var range = new RangeHeaderValue(file.Offset + start, file.Offset + file.CompressedBytes - 1);
            using var response = await GetUpdateAsync(asset, ct, range).ConfigureAwait(false);
            if (Volatile.Read(ref full) != 0) return;
            if (response.StatusCode == HttpStatusCode.OK)
            {
                if (Interlocked.Exchange(ref full, 1) != 0) return;
                plannedBytes?.Report(offer.Bytes);
                await SavePackageAsync(offer, response, progress, checkOffer, ct).ConfigureAwait(false);
                return;
            }
            response.EnsureSuccessStatusCode();
            var actual = response.Content.Headers.ContentRange;
            if (response.StatusCode != HttpStatusCode.PartialContent || actual == null ||
                !actual.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                actual.From != file.Offset + start || actual.To != file.Offset + file.CompressedBytes - 1 ||
                actual.Length != offer.Bytes || response.Content.Headers.ContentEncoding.Count != 0)
                throw new InvalidDataException("服务器返回的文件范围与签名清单不符。");
            if (first && IsReleaseChannel && response.RequestMessage?.RequestUri is { } final &&
                AllowedRedirect(offer.Url, final)) asset = final;

            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var output = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None, 65536, true))
            {
                if (output.Length != start) throw new IOException("本机下载进度已改变。");
                var buffer = new byte[65536];
                int n;
                while ((n = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
                {
                    if (Volatile.Read(ref full) != 0) return;
                    if (n > file.CompressedBytes - output.Position)
                        throw new InvalidDataException("文件下载超过清单范围。");
                    await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    Report(n);
                }
                if (output.Position != file.CompressedBytes)
                    throw new EndOfStreamException("下载中断，重试时将继续。");
            }
            try { file.Extract(path, Stream.Null); }
            catch (InvalidDataException) { File.Delete(path); throw; }
        }

        if (pending.Count > 0)
        {
            await Download(pending[0], true).ConfigureAwait(false);
            using var slots = new SemaphoreSlim(4);
            await Task.WhenAll(pending.Skip(1).Select(async item =>
            {
                await slots.WaitAsync(ct).ConfigureAwait(false);
                try { await Download(item, false).ConfigureAwait(false); }
                finally { slots.Release(); }
            })).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        checkOffer();
        if (full != 0)
        {
            CleanupParts(offer, index);
            return PackagePath(offer.Component);
        }
        using (new FileStream(ready, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        progress?.Report(100);
        return ready;
    }
}
