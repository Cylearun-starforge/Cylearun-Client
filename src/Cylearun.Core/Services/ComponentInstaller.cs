using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using Cylearun.Core.Ini;

namespace Cylearun.Core.Services;

public static class ComponentInstaller
{
    private const long MaxFileBytes = 8L * 1024 * 1024 * 1024;
    private const long MaxExpandedBytes = 32L * 1024 * 1024 * 1024;
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Updater", ".updates", "userdata", "Saved Games", "SaveGames", "saves", "logs", "debug",
        "settings.toml", "settings.json", "records.toml", "RA2CY.ini", "RA2LC.ini", "ra2md.ini", "ra2.ini", "ddraw.ini",
        "keyboard.ini", "KeyboardMD.ini", "spawn.ini", "spawnmap.ini", "except.txt"
    };

    private static readonly string[] ProtectedSuffixes = { ".sav", ".intel.toml", ".log", ".dmp" };

    private static readonly HashSet<string> GameFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "version", "INI", "Maps", "gamemd.exe", "gamemd-spawn.exe", "Syringe.exe", "ddraw.dll",
        "BINKW32.dll", "Blowfish.dll", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll", "Ladder.dll"
    };

    private static readonly string[] ClientPrograms = { "Cylearun.Launcher", "Cylearun.Updater", "Cylearun.Support" };

    private static readonly HashSet<string> LauncherFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Assets", "runtimes", "zh-Hans", "en"
    };

    private static readonly HashSet<string> LauncherExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".exe", ".json", ".config", ".dat", ".txt", ".pdb", ".xml", ".cypak", ".cybin"
    };

    // Version and dependency validation needs the entire release, even when only a few files change.
    private sealed record StagedUpdate(Dictionary<string, string> Files, Dictionary<string, string> Changes);

    public static void Apply(string installRoot, UpdateComponent component, string packagePath,
        string expectedSha256, string targetVersion) =>
        Apply(installRoot, component, packagePath, expectedSha256, targetVersion, verifyOnly: false);

    internal static void Apply(string installRoot, UpdateComponent component, string packagePath,
        string expectedSha256, string targetVersion, bool verifyOnly,
        Action? beforeInstall = null, Action? afterRollback = null)
    {
        using var package = File.OpenRead(packagePath);
        using var sha = SHA256.Create();
        string digest = Convert.ToHexString(sha.ComputeHash(package));
        if (!digest.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新包 SHA-256 校验失败。若上次安装中断，请保留备份并使用完整安装包修复。否则请重新下载。");

        package.Position = 0;
        ApplyStaged(installRoot, component, targetVersion, verifyOnly, beforeInstall, afterRollback, (root, work) =>
        {
            try
            {
                using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
                var files = Stage(zip, root, work, component, verifyOnly);
                return new StagedUpdate(files, files);
            }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"更新包 ZIP 校验失败。{error.Message}", error);
            }
        });
    }

    internal static void ApplyFiles(string installRoot, IReadOnlyList<UpdateFile> index,
        Func<UpdateFile, string> partPath, string targetVersion, bool verifyOnly,
        Action beforeInstall, Action? afterRollback = null)
    {
        ApplyStaged(installRoot, UpdateComponent.Launcher, targetVersion, verifyOnly, beforeInstall, afterRollback, (root, work) =>
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var changes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in index)
            {
                // Rebuild the plan under the install lock. A previous attempt may have already
                // replaced part of the release, and an unchanged file may no longer match.
                string target = CheckedLauncherPath(root, entry.Path);
                if (entry.Matches(target))
                {
                    files.Add(entry.Path, target);
                    continue;
                }
                if (verifyOnly)
                    throw new InvalidDataException($"已更新的文件缺失或内容有变化：{entry.Path}。请使用完整安装包修复。");
                CheckDestination(root, entry.Path, directory: false);
                string staged = Path.Combine(work, changes.Count.ToString());
                using var output = File.Open(staged, FileMode.CreateNew, FileAccess.Write);
                entry.Extract(partPath(entry), output);
                changes.Add(entry.Path, staged);
                files.Add(entry.Path, staged);
            }
            return new StagedUpdate(files, changes);
        });
    }

    private static void ApplyStaged(string installRoot, UpdateComponent component, string targetVersion,
        bool verifyOnly, Action? beforeInstall, Action? afterRollback, Func<string, string, StagedUpdate> stage)
    {
        installRoot = Path.GetFullPath(installRoot);
        string root = component switch
        {
            UpdateComponent.Launcher => installRoot,
            UpdateComponent.Game => Path.Combine(installRoot, "Game"),
            _ => throw new InvalidDataException("未知的更新组件。")
        };
        if (!Directory.Exists(root)) throw new InvalidDataException("未找到组件安装目录。");
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("安装目录不能是链接或联接点。");

        string work = Path.Combine(installRoot, $".update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        bool keepBackup = false;
        try
        {
            var update = stage(root, work);
            ValidateVersion(component, update.Files, targetVersion);
            if (verifyOnly)
            {
                // Indexed files were checked against their signed hashes during staging.
                // For a full ZIP, compare the installation with every extracted file.
                using var sha = SHA256.Create();
                foreach (var file in update.Changes)
                {
                    string target = CheckDestination(root, file.Key, directory: false, verifyOnly: true);
                    if (!File.Exists(target))
                        throw new InvalidDataException("已更新的文件缺失，请使用完整安装包修复。");
                    using var installed = File.OpenRead(target);
                    using var staged = File.OpenRead(file.Value);
                    if (installed.Length != staged.Length ||
                        !sha.ComputeHash(installed).AsSpan().SequenceEqual(sha.ComputeHash(staged)))
                        throw new InvalidDataException("已更新的文件内容有变化，已保留现有文件。请使用完整安装包修复。");
                }
                return;
            }
            beforeInstall?.Invoke();
            try { Install(root, work, update, component, targetVersion, ref keepBackup); }
            catch (InvalidDataException) when (!keepBackup)
            {
                // A failed recovery rolls back to the interrupted state, which still needs its record.
                afterRollback?.Invoke();
                throw;
            }
            if (component == UpdateComponent.Launcher) RemoveLegacyUpdater(root, update.Files.Keys);
        }
        finally
        {
            // Cleanup must not turn a committed update into a reported failure.
            if (!keepBackup)
                try { Directory.Delete(work, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void RemoveLegacyUpdater(string root, IEnumerable<string> installed)
    {
        string legacy = Path.Combine(root, "Updater");
        try
        {
            if (File.GetAttributes(legacy).HasFlag(FileAttributes.ReparsePoint)) return;
            string dll = CheckDestination(legacy, "Cylearun.Updater.dll", directory: false);
            if (System.Reflection.AssemblyName.GetAssemblyName(dll).Name != "Cylearun.Updater") return;

            // Only remove known updater products. Unknown files, saves and links may coexist here.
            var products = ComponentUpdateService.UpdaterFiles(Path.Combine(root, "Cylearun.Updater.deps.json"));
            foreach (string path in installed)
            {
                bool satellite = (path.StartsWith("zh-Hans/", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("en/", StringComparison.OrdinalIgnoreCase)) &&
                    path.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase);
                if (satellite || products.Contains(path)) File.Delete(CheckDestination(legacy, path, directory: false));
            }
            foreach (string dir in new[] { "zh-Hans", "en" })
                if (Directory.Exists(Path.Combine(legacy, dir))) Directory.Delete(CheckDestination(legacy, dir, directory: true));
            Directory.Delete(legacy);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or BadImageFormatException) { }
    }

    private static void Install(string root, string work, StagedUpdate update,
        UpdateComponent component, string targetVersion, ref bool keepBackup)
    {
        var changes = new Stack<(string Path, string? Backup)>(update.Changes.Count);
        var created = new Stack<string>();
        string backupRoot = Path.Combine(work, "backup");
        string path = "";
        try
        {
            // Install new dependencies before the recovery program can reference them, even
            // if the publisher put its manifest first. Publish the version marker last.
            static int CommitOrder(string file) => file.ToUpperInvariant() switch
            {
                "CYLEARUN.CORE.DLL" => 1,
                "CYLEARUN.UPDATER.DEPS.JSON" or "CYLEARUN.UPDATER.RUNTIMECONFIG.JSON" => 2,
                "CYLEARUN.UPDATER.DLL" => 3,
                "CYLEARUN.UPDATER.EXE" => 4,
                "VERSION" or "CYLEARUN.LAUNCHER.DLL" => 5,
                _ => 0
            };
            foreach (var file in update.Changes.OrderBy(f => CommitOrder(f.Key)))
            {
                path = file.Key;
                string target = CheckDestination(root, path, directory: false);
                for (int i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
                {
                    string folder = Path.Combine(root, path[..i]);
                    if (Directory.Exists(folder)) continue;
                    Directory.CreateDirectory(folder);
                    created.Push(folder);
                }
                if (File.Exists(target))
                {
                    string backup = Path.Combine(backupRoot, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    // Keep a valid target (especially the version marker) until the same-volume rename.
                    File.Copy(target, backup);
                    File.Move(file.Value, target, overwrite: true);
                    changes.Push((path, backup));
                }
                else
                {
                    File.Move(file.Value, target);
                    changes.Push((path, null));
                }
            }
            // Keep the backups until the installed binaries and version marker have been read back.
            var installed = update.Files.Keys.ToDictionary(key => key, key => Path.Combine(root, key), StringComparer.OrdinalIgnoreCase);
            ValidateVersion(component, installed, targetVersion);
        }
        catch (Exception error)
        {
            keepBackup = true;
            bool restored = true;
            foreach (var change in changes)
            {
                try
                {
                    string target = CheckDestination(root, change.Path, directory: false);
                    if (change.Backup == null) File.Delete(target);
                    else File.Move(change.Backup, target, overwrite: true);
                }
                catch (Exception) { restored = false; }
            }
            foreach (string folder in created)
                try { Directory.Delete(folder); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (!restored)
                throw new InvalidDataException($"更新 {path} 失败，部分文件未能还原。请保留备份目录：{work}", error);
            keepBackup = false;
            throw new InvalidDataException($"更新 {path} 失败，已撤销本次更改。请检查文件占用和写入权限。", error);
        }
    }

    private static void ValidatePath(string path, bool directory, UpdateComponent component)
    {
        string[] parts = path.Split('/');
        if (path.Length > 240 || path.Contains('\\') || parts.Length > 32 || parts.Any(InvalidName))
            throw new InvalidDataException($"更新包路径无效：{path}");
        CheckComponent(parts, directory, component);
    }

    private static void CheckFileParents(IEnumerable<string> paths, Func<string, bool> isFile)
    {
        foreach (string path in paths)
            for (int i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
                if (isFile(path[..i]))
                    throw new InvalidDataException($"更新包中的文件和目录重名：{path}");
    }

    internal static void ValidateLauncherPaths(IEnumerable<string> paths)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            ValidatePath(path, directory: false, UpdateComponent.Launcher);
            if (!files.Add(path)) throw new InvalidDataException($"更新包路径重复：{path}");
        }
        CheckFileParents(files, files.Contains);
    }

    internal static string CheckedLauncherPath(string root, string relative)
    {
        ValidatePath(relative, directory: false, UpdateComponent.Launcher);
        // A matching file is never replaced, so read-only files are allowed at this point.
        return CheckDestination(root, relative, directory: false, verifyOnly: true);
    }

    private static string CheckDestination(string root, string path, bool directory, bool verifyOnly = false)
    {
        string current = root;
        string[] parts = path.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            current = Path.Combine(current, parts[i]);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { break; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"更新目标包含链接或联接点：{path}");
            bool expectFolder = directory || i < parts.Length - 1;
            if (expectFolder != ((attributes & FileAttributes.Directory) != 0) ||
                (!verifyOnly && !expectFolder && (attributes & FileAttributes.ReadOnly) != 0))
                throw new InvalidDataException($"更新目标与现有文件或目录冲突：{path}");
        }
        return Path.Combine(root, path);
    }

    private static void ValidateVersion(UpdateComponent component, Dictionary<string, string> files, string target)
    {
        if (string.IsNullOrWhiteSpace(target)) throw new InvalidDataException("缺少目标版本。");
        if (component == UpdateComponent.Launcher)
        {
            if (!files.TryGetValue("Cylearun.Core.dll", out string? core))
                throw new InvalidDataException("客户端更新包缺少核心程序集。");
            foreach (string name in ClientPrograms)
            foreach (string suffix in new[] { ".exe", ".dll", ".deps.json", ".runtimeconfig.json" })
                if (!files.ContainsKey(name + suffix)) throw new InvalidDataException($"更新包缺少 {name + suffix}。");
            ValidateLauncher(files, core, ProductVersion(target));
            foreach (string dependency in ComponentUpdateService.UpdaterFiles(files["Cylearun.Updater.deps.json"]))
                if (!files.ContainsKey(dependency)) throw new InvalidDataException($"客户端更新包缺少运行时文件 {dependency}。");
            return;
        }
        if (!files.TryGetValue("version", out string? marker) ||
            IniDocument.LoadFile(marker).GetValue("DTA", "Version") != target)
            throw new InvalidDataException("游戏更新包缺少 version 文件或其 [DTA] Version 与目标版本不符。");
    }

    private static string ProductVersion(string? version) =>
        (version ?? "").Split('+')[0].TrimStart('v', 'V');

    // Read metadata only. Never load executable code from a staged package.
    private static void ValidateLauncher(Dictionary<string, string> files, string core, string version)
    {
        try
        {
            static MetadataReader Metadata(PEReader image, string name)
            {
                if (!image.HasMetadata) throw new BadImageFormatException();
                var metadata = image.GetMetadataReader();
                if (!metadata.IsAssembly || metadata.GetString(metadata.GetAssemblyDefinition().Name) != name)
                    throw new BadImageFormatException();
                return metadata;
            }
            using var image = new PEReader(File.OpenRead(core));
            var reader = Metadata(image, "Cylearun.Core");
            if (version.Length == 0 || version != ProductVersion(FileVersionInfo.GetVersionInfo(core).ProductVersion))
                throw new InvalidDataException("核心程序集与目标版本不符。");
            var platform = Environment.Is64BitProcess ? Machine.Amd64 : Machine.I386;
            foreach (string name in ClientPrograms)
            {
                string exe = files[name + ".exe"];
                using var host = new PEReader(File.OpenRead(exe));
                if (host.PEHeaders.CoffHeader.Machine != platform || host.HasMetadata ||
                    host.PEHeaders.CoffHeader.Characteristics.HasFlag(Characteristics.Dll) ||
                    host.PEHeaders.PEHeader?.Subsystem != Subsystem.WindowsGui ||
                    new FileInfo(exe).Length > 16 * 1024 * 1024 ||
                    File.ReadAllBytes(exe).AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(name + ".dll\0")) < 0)
                    throw new InvalidDataException($"{name} 主程序的类型或位数不匹配。");

                string dll = files[name + ".dll"];
                using var assembly = new PEReader(File.OpenRead(dll));
                var app = Metadata(assembly, name);
                if (assembly.PEHeaders.CoffHeader.Machine != platform || assembly.PEHeaders.CorHeader?.EntryPointTokenOrRelativeVirtualAddress == 0)
                    throw new InvalidDataException($"{name} 程序集位数或入口不匹配。");
                var reference = app.AssemblyReferences.Select(h => app.GetAssemblyReference(h))
                    .Single(r => app.GetString(r.Name) == "Cylearun.Core");
                if (reference.Version != reader.GetAssemblyDefinition().Version ||
                    ProductVersion(FileVersionInfo.GetVersionInfo(dll).ProductVersion) != version ||
                    ProductVersion(FileVersionInfo.GetVersionInfo(exe).ProductVersion) != version)
                    throw new InvalidDataException($"{name} 与核心程序集的版本不匹配。");
            }

            const string channel = "Cylearun.UpdateChannel";
            using var expected = typeof(ComponentInstaller).Assembly.GetManifestResourceStream(channel);
            if (expected == null) throw new InvalidDataException("更新程序未配置发布源。");
            var handle = reader.ManifestResources.SingleOrDefault(h => reader.GetString(reader.GetManifestResource(h).Name) == channel);
            if (handle.IsNil) throw new InvalidDataException("启动器缺少签名更新源。");
            var resource = reader.GetManifestResource(handle);
            if (!resource.Implementation.IsNil || resource.Offset > int.MaxValue)
                throw new BadImageFormatException();
            var resources = image.PEHeaders.CorHeader!.ResourcesDirectory;
            var block = image.GetSectionData(resources.RelativeVirtualAddress);
            var data = block.GetReader((int)resource.Offset, checked(4 + (int)expected.Length));
            using var pin = new MemoryStream();
            expected.CopyTo(pin);
            if (data.ReadInt32() != pin.Length || !data.ReadBytes((int)pin.Length).AsSpan().SequenceEqual(pin.ToArray()))
                throw new InvalidDataException("启动器更新源已更换，请使用完整安装包。");
        }
        catch (Exception error) when (error is BadImageFormatException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            throw new InvalidDataException("客户端更新包中的主程序或程序集格式错误。", error);
        }
    }

    // Validate the Windows spelling even when a release is built or tested on another OS.
    private static bool InvalidName(string part)
    {
        if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
            part.Any(c => c < ' ' || "<>:\"|?*~".Contains(c))) return true;

        string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$" ||
            (stem.Length == 4 && stem[..3] is "LPT" or "COM" && "0123456789¹²³".Contains(stem[3]));
    }

    private static void CheckComponent(string[] parts, bool directory, UpdateComponent component)
    {
        const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
        string root = parts[0];
#if DEVELOPER
        if (component == UpdateComponent.Launcher && !directory && parts.Length == 1 &&
            root.Equals("Cylearun.Diagnostics.dll", ignoreCase)) return;
#endif
        if (root.Equals("Game", ignoreCase) ||
            (root.Equals("Maps", ignoreCase) && parts.Length > 1 && parts[1].Equals("Custom", ignoreCase)) ||
            parts.Any(part => ProtectedNames.Contains(part) || part.StartsWith("Cylearun.Diagnostics.", ignoreCase) ||
                              ProtectedSuffixes.Any(suffix => part.EndsWith(suffix, ignoreCase))) ||
            (component == UpdateComponent.Launcher && (GameFiles.Contains(root) ||
                (directory || parts.Length > 1 ? !LauncherFolders.Contains(root) :
                    !LauncherExtensions.Contains(Path.GetExtension(root))))) ||
            (component == UpdateComponent.Game && (root.StartsWith("Cylearun.Core.", ignoreCase) ||
                ClientPrograms.Any(name => root.StartsWith(name + ".", ignoreCase)))))
            throw new InvalidDataException($"更新包包含受保护的路径：{string.Join('/', parts)}");
    }

    // .NET 6 may stop inflating at the declared length without checking the ZIP checksum.
    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) == 0 ? 0 : 0xedb88320u);
            table[i] = value;
        }
        return table;
    }

    private static Dictionary<string, string> Stage(ZipArchive zip, string root, string work,
        UpdateComponent component, bool verifyOnly)
    {
        if (zip.Entries.Count > 100_000) throw new InvalidDataException("更新包内的文件过多。");
        long available = MaxExpandedBytes;
        var buffer = new byte[128 * 1024];
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            string path = entry.FullName.Replace('\\', '/');
            bool directory = path.EndsWith('/');
            var attributes = (FileAttributes)entry.ExternalAttributes;
            int unixType = (entry.ExternalAttributes >> 16) & 0xf000;
            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                (!directory && (attributes & FileAttributes.Directory) != 0) ||
                (directory && entry.Length != 0) ||
                (unixType != 0 && unixType != (directory ? 0x4000 : 0x8000)))
                throw new InvalidDataException($"更新包包含链接或特殊文件：{path}");
            if (directory) path = path[..^1];
            ValidatePath(path, directory, component);
            CheckDestination(root, path, directory, verifyOnly);
            if (!paths.Add(path)) throw new InvalidDataException($"更新包路径重复：{path}");
            if (directory) continue;
            if (entry.Length < 0 || entry.Length > MaxFileBytes || entry.Length > available ||
                (path.Equals("version", StringComparison.OrdinalIgnoreCase) && entry.Length > 1024 * 1024))
                throw new InvalidDataException($"更新包解压大小超限：{path}");
            available -= entry.Length;
            string staged = Path.Combine(work, files.Count.ToString());
            files.Add(path, staged);
            using var input = entry.Open();
            using var output = File.Open(staged, FileMode.CreateNew, FileAccess.Write);
            long left = entry.Length;
            uint crc = uint.MaxValue;
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                left -= count;
                if (left < 0) throw new InvalidDataException($"更新包中的文件大小与声明不符：{path}");
                for (int i = 0; i < count; i++)
                    crc = (crc >> 8) ^ CrcTable[(crc ^ buffer[i]) & 0xff];
                output.Write(buffer, 0, count);
            }
            if (left != 0 || ~crc != entry.Crc32)
                throw new InvalidDataException($"更新包中的文件不完整：{path}");
        }
        CheckFileParents(paths, files.ContainsKey);
        return files;
    }
}
