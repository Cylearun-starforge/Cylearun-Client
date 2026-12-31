using System.Runtime.InteropServices;
using Cylearun.Core.Ini;

namespace Cylearun.Core.Services;

public enum RendererOsVersion
{
    UNKNOWN,
    WINXP,
    WINVISTA,
    WIN7,
    WIN810,
    UNIX
}

public sealed record RendererOption(
    string InternalName,
    string UIName,
    string DllName,
    string ConfigFileName,
    string ResConfigFileName,
    IReadOnlyList<string> AdditionalFiles,
    string WindowedModeSection,
    string WindowedModeKey,
    string BorderlessWindowedModeKey,
    bool IsBorderlessWindowedModeKeyReversed,
    bool Hidden,
    bool UseQres,
    bool SingleCoreAffinity,
    IReadOnlyList<RendererOsVersion> DisallowedOperatingSystems)
{
    public bool IsDummy => string.IsNullOrEmpty(DllName);
    public bool UsesCustomWindowedOption =>
        !string.IsNullOrEmpty(ConfigFileName) &&
        !string.IsNullOrEmpty(WindowedModeSection) &&
        !string.IsNullOrEmpty(WindowedModeKey);
    public bool UsesCustomBorderlessOption =>
        !string.IsNullOrEmpty(ConfigFileName) &&
        !string.IsNullOrEmpty(WindowedModeSection) &&
        !string.IsNullOrEmpty(BorderlessWindowedModeKey);
    internal bool UsesCustomWrapperWindowSettings =>
        UsesCustomWindowedOption || UsesCustomBorderlessOption;

    public bool IsAllowedForOs(RendererOsVersion os) => !DisallowedOperatingSystems.Contains(os);
    public override string ToString() => UIName;
}

public sealed record RendererCatalog(
    RendererOsVersion OperatingSystem,
    string DefaultRendererName,
    IReadOnlyList<RendererOption> AllowedRenderers,
    RendererOption SelectedRenderer);

public sealed class RendererService
{
    private readonly record struct FileBackup(bool Existed, byte[]? Bytes, FileAttributes Attributes);

    public static RendererOsVersion DetectOperatingSystem()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 2)) return RendererOsVersion.WIN810;
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 1)) return RendererOsVersion.WIN7;
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 0)) return RendererOsVersion.WINVISTA;
            if (OperatingSystem.IsWindowsVersionAtLeast(5, 0)) return RendererOsVersion.WINXP;
            return RendererOsVersion.UNKNOWN;
        }

        return RendererOsVersion.UNIX;
    }

    public static bool HasRenderersIni(string? gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
            return false;
        return File.Exists(Path.Combine(gameDirectory, "Resources", "Renderers.ini"));
    }

    public RendererCatalog LoadCatalog(string gameDirectory, string? preferredRenderer = null,
        RendererOsVersion? osOverride = null)
    {
        var os = osOverride ?? DetectOperatingSystem();
        var (doc, listed) = ReadRenderersIni(gameDirectory);

        string defaultName = doc.GetValue("DefaultRenderer", os.ToString(), "Default").Trim();
        if (string.IsNullOrEmpty(defaultName))
            defaultName = "Default";

        var allowed = listed
            .Where(r => !r.Hidden && r.IsAllowedForOs(os))
            .ToList();

        string? candidateName = !string.IsNullOrWhiteSpace(preferredRenderer)
            ? preferredRenderer!.Trim()
            : ReadSavedCompatibilityRenderer(gameDirectory);

        RendererOption? selected = FindMatchingRenderer(allowed, candidateName);
        if (selected == null && !string.IsNullOrWhiteSpace(candidateName))
        {
            // Like upstream DisplayOptionsPanel.LoadRenderer, retain a valid hidden renderer if explicitly configured.
            var hiddenMatch = FindMatchingRenderer(listed, candidateName) ?? TryParseNamedSection(doc, candidateName!);
            if (hiddenMatch != null && hiddenMatch.IsAllowedForOs(os))
            {
                allowed.Add(hiddenMatch);
                selected = hiddenMatch;
            }
        }

        selected ??= FindMatchingRenderer(allowed, defaultName)
                     ?? allowed.FirstOrDefault()
                     ?? new RendererOption("Default", "Default", "", "", "", Array.Empty<string>(),
                         "", "", "", false, false, true, true, Array.Empty<RendererOsVersion>());

        if (!allowed.Contains(selected))
            allowed.Insert(0, selected);

        return new RendererCatalog(os, defaultName, allowed, selected);
    }

    public RendererOption ApplyRenderer(
        string gameDirectory,
        string? requestedRenderer,
        bool windowedMode,
        bool borderlessWindowed,
        int screenWidth,
        int screenHeight,
        RendererOsVersion? osOverride = null)
    {
        string cleanRoot = GamePathGuard.EnsureCleanDirectoryAncestry(gameDirectory);
        string resourcesRoot = GamePathGuard.ResolveSafeChildPath(cleanRoot, "Resources", expectDirectory: true);
        if (!Directory.Exists(resourcesRoot))
            throw new DirectoryNotFoundException($"未找到 Resources 目录：{resourcesRoot}");

        string modSettingsPath = ResolveModSettingsPath(cleanRoot);
        EnsureWritableTargetIfPresent(modSettingsPath);
        var modDoc = File.Exists(modSettingsPath) ? IniDocument.LoadFile(modSettingsPath) : new IniDocument();
        string previousRendererName = modDoc.GetValue("Compatibility", "Renderer");

        var os = osOverride ?? DetectOperatingSystem();
        var (doc, listed) = ReadRenderersIni(cleanRoot);
        string defaultName = doc.GetValue("DefaultRenderer", os.ToString(), "Default").Trim();

        RendererOption? selected = null;
        if (!string.IsNullOrWhiteSpace(requestedRenderer))
        {
            selected = FindMatchingRenderer(listed, requestedRenderer)
                       ?? TryParseNamedSection(doc, requestedRenderer!.Trim());
            if (selected != null && !selected.IsAllowedForOs(os))
                selected = null;
        }

        selected ??= FindMatchingRenderer(listed.Where(r => r.IsAllowedForOs(os)), defaultName)
                     ?? listed.FirstOrDefault(r => r.IsAllowedForOs(os))
                     ?? throw new InvalidDataException("Renderers.ini 中没有适用于当前操作系统的渲染器。");

        bool isSwitchingRenderer = !string.IsNullOrWhiteSpace(previousRendererName) &&
                                   !SameRendererKey(previousRendererName, selected.InternalName);
        RendererOption? previous = isSwitchingRenderer
            ? FindMatchingRenderer(listed, previousRendererName) ?? TryParseNamedSection(doc, previousRendererName.Trim())
            : null;

        // 1. Validate ALL declared paths and reparse points in BOTH previous and selected sections before touching disk.
        if (previous != null)
            ValidateRendererPaths(cleanRoot, resourcesRoot, previous);
        ValidateRendererPaths(cleanRoot, resourcesRoot, selected);

        string? selectedTargetCfg = string.IsNullOrEmpty(selected.ConfigFileName)
            ? null
            : Path.GetFileName(selected.ConfigFileName);
        string? targetCfgFull = selectedTargetCfg == null
            ? null
            : GamePathGuard.ResolveSafeChildPath(cleanRoot, selectedTargetCfg, singleFileNameOnly: true);
        bool targetCfgExisted = targetCfgFull != null && File.Exists(targetCfgFull);

        // 2. Stage ALL required source bytes into memory BEFORE touching any existing file in game root.
        // If any DLL, AdditionalFile, or required ConfigFileName template is missing or locked (FileShare.None),
        // this fails cleanly with zero changes to game root.
        byte[]? stagedDllBytes = string.IsNullOrEmpty(selected.DllName)
            ? null
            : ReadRequiredResourceBytes(resourcesRoot, selected.DllName);
        var stagedAdditionals = selected.AdditionalFiles
            .Select(f => (TargetName: Path.GetFileName(f), Bytes: ReadRequiredResourceBytes(resourcesRoot, f)))
            .ToList();

        byte[]? stagedNewConfigBytes = null;
        string? backendRendererSelector = null;
        if (selectedTargetCfg != null)
        {
            if (!targetCfgExisted)
            {
                if (string.IsNullOrEmpty(selected.ResConfigFileName))
                    throw new FileNotFoundException($"渲染器 {selected.InternalName} 缺少默认配置文件定义。");
                stagedNewConfigBytes = ReadRequiredResourceBytes(resourcesRoot, selected.ResConfigFileName);
            }
            else if (isSwitchingRenderer && !string.IsNullOrEmpty(selected.ResConfigFileName))
            {
                string templatePath = GamePathGuard.ResolveExistingResourceFile(resourcesRoot, selected.ResConfigFileName);
                if (File.Exists(templatePath))
                {
                    var templateDoc = ParseIniFromBytes(ReadFileBytesStrict(templatePath));
                    if (templateDoc.GetSection("ddraw") is { } ddrawSec && ddrawSec.TryGet("Renderer", out string backend))
                        backendRendererSelector = backend;
                }
            }
        }

        // 3. Snapshot pre-transaction backups of every file in game root that may be touched,
        // enabling full byte-for-byte rollback if any write or final profile save fails.
        var affectedTargets = CollectAffectedRootPaths(cleanRoot, modSettingsPath, previous, selected, selectedTargetCfg);
        var backups = SnapshotBackups(affectedTargets);

        try
        {
            if (previous != null)
            {
                if (!string.IsNullOrEmpty(previous.DllName))
                    GamePathGuard.SafeDeleteFileIfExists(cleanRoot, "ddraw.dll");

                if (!string.IsNullOrEmpty(previous.ConfigFileName))
                {
                    string prevCfgName = Path.GetFileName(previous.ConfigFileName);
                    if (!string.Equals(prevCfgName, selectedTargetCfg, StringComparison.OrdinalIgnoreCase))
                        GamePathGuard.SafeDeleteFileIfExists(cleanRoot, prevCfgName);
                }

                foreach (string prevAdd in previous.AdditionalFiles)
                {
                    string prevAddName = Path.GetFileName(prevAdd);
                    if (!string.Equals(prevAddName, selectedTargetCfg, StringComparison.OrdinalIgnoreCase))
                        GamePathGuard.SafeDeleteFileIfExists(cleanRoot, prevAddName);
                }
            }

            if (stagedDllBytes != null)
                WriteRootFileBytes(cleanRoot, "ddraw.dll", stagedDllBytes);

            foreach (var (targetName, bytes) in stagedAdditionals)
                WriteRootFileBytes(cleanRoot, targetName, bytes);

            if (selectedTargetCfg != null && targetCfgFull != null)
            {
                if (!targetCfgExisted && stagedNewConfigBytes != null)
                    WriteRootFileBytes(cleanRoot, selectedTargetCfg, stagedNewConfigBytes);

                if (selected.UsesCustomWrapperWindowSettings || backendRendererSelector != null)
                {
                    EnsureWritableTargetIfPresent(targetCfgFull);
                    var wrapperDoc = File.Exists(targetCfgFull) ? IniDocument.LoadFile(targetCfgFull) : new IniDocument();
                    if (backendRendererSelector != null)
                        wrapperDoc.SetValue("ddraw", "Renderer", backendRendererSelector);
                    if (selected.UsesCustomWrapperWindowSettings)
                        WriteWrapperWindowSettings(wrapperDoc, selected, windowedMode, borderlessWindowed, screenWidth, screenHeight);
                    wrapperDoc.SaveFile(targetCfgFull);
                }
            }

            WriteModRendererAndWindowFlags(
                modDoc,
                selected.InternalName,
                windowedMode,
                borderlessWindowed,
                selected.UsesCustomWindowedOption,
                selected.UsesCustomBorderlessOption);
            modDoc.SaveFile(modSettingsPath);
            return selected;
        }
        catch
        {
            RestoreBackups(backups);
            throw;
        }
    }

    internal RendererOption? TryResolveActiveRendererForSync(string gameDirectory, string? modIniRenderer, string? settingsRenderer)
    {
        if (!HasRenderersIni(gameDirectory))
            return null;

        try
        {
            var (doc, listed) = ReadRenderersIni(gameDirectory);
            string? query = !string.IsNullOrWhiteSpace(modIniRenderer) ? modIniRenderer : settingsRenderer;
            if (!string.IsNullOrWhiteSpace(query))
            {
                var matched = FindMatchingRenderer(listed, query) ?? TryParseNamedSection(doc, query!.Trim());
                if (matched != null) return matched;
            }

            string defaultName = doc.GetValue("DefaultRenderer", DetectOperatingSystem().ToString(), "Default").Trim();
            return FindMatchingRenderer(listed, defaultName) ?? listed.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    internal static void WriteModRendererAndWindowFlags(
        IniDocument modDoc,
        string? rendererName,
        bool windowedMode,
        bool borderlessWindowed,
        bool usesCustomWindowed,
        bool usesCustomBorderless)
    {
        if (!string.IsNullOrWhiteSpace(rendererName))
            modDoc.SetValue("Compatibility", "Renderer", rendererName!.Trim());
        modDoc.SetValue("Video", "Video.Windowed", windowedMode && !usesCustomWindowed, "yes", "no");
        modDoc.SetValue("Video", "NoWindowFrame", borderlessWindowed && !usesCustomBorderless, "yes", "no");
    }

    internal static void WriteWrapperWindowSettings(
        IniDocument wrapperDoc,
        RendererOption renderer,
        bool windowedMode,
        bool borderlessWindowed,
        int screenWidth,
        int screenHeight)
    {
        if (!renderer.UsesCustomWrapperWindowSettings)
            return;

        if (renderer.UsesCustomWindowedOption)
            wrapperDoc.SetValue(renderer.WindowedModeSection, renderer.WindowedModeKey, windowedMode, "true", "false");

        if (renderer.UsesCustomBorderlessOption)
        {
            bool borderlessVal = renderer.IsBorderlessWindowedModeKeyReversed
                ? !borderlessWindowed
                : borderlessWindowed;
            wrapperDoc.SetValue(renderer.WindowedModeSection, renderer.BorderlessWindowedModeKey, borderlessVal, "true", "false");
        }

        if (renderer.WindowedModeSection.Equals("ddraw", StringComparison.OrdinalIgnoreCase))
        {
            wrapperDoc.SetValue("ddraw", "width", screenWidth);
            wrapperDoc.SetValue("ddraw", "height", screenHeight);
        }
    }

    public (bool WindowedMode, bool BorderlessWindowed)? TryReadWrapperWindowedState(string gameDirectory, RendererOption renderer)
    {
        if (!renderer.UsesCustomWrapperWindowSettings || string.IsNullOrEmpty(renderer.ConfigFileName))
            return null;

        string cleanRoot = GamePathGuard.EnsureCleanDirectoryAncestry(gameDirectory);
        string cfgName = Path.GetFileName(renderer.ConfigFileName);
        string cfgFull = GamePathGuard.ResolveSafeChildPath(cleanRoot, cfgName, singleFileNameOnly: true);
        if (!File.Exists(cfgFull))
            return null;

        var doc = IniDocument.LoadFile(cfgFull);
        string? modPath = null;
        bool ReadModFlag(string key)
        {
            modPath ??= ResolveModSettingsPath(cleanRoot);
            return File.Exists(modPath) && IniDocument.LoadFile(modPath).GetBool("Video", key, false);
        }

        bool windowed = renderer.UsesCustomWindowedOption
            ? doc.GetBool(renderer.WindowedModeSection, renderer.WindowedModeKey, false)
            : ReadModFlag("Video.Windowed");
        bool borderless;
        if (renderer.UsesCustomBorderlessOption)
        {
            bool raw = doc.GetBool(renderer.WindowedModeSection, renderer.BorderlessWindowedModeKey,
                defaultValue: renderer.IsBorderlessWindowedModeKeyReversed);
            borderless = renderer.IsBorderlessWindowedModeKeyReversed ? !raw : raw;
        }
        else
        {
            borderless = ReadModFlag("NoWindowFrame");
        }
        return (windowed, borderless);
    }

    // ADR 0004 & #141: detected LC/CY profile filename (RA2LC.ini / RA2CY.ini) is always authoritative.
    internal static string ResolveModSettingsPath(string gameDirectory)
    {
        string cleanRoot = GamePathGuard.EnsureCleanDirectoryAncestry(gameDirectory);
        string profileName = SettingsService.IsLightCone(cleanRoot) ? "RA2LC.ini" : "RA2CY.ini";
        return GamePathGuard.ResolveSafeChildPath(cleanRoot, profileName, singleFileNameOnly: true);
    }

    internal static void EnsureWritableTargetIfPresent(string fullPath)
    {
        if (GamePathGuard.TryGetAttributes(fullPath, out var attrs) && (attrs & FileAttributes.ReadOnly) != 0)
            throw new UnauthorizedAccessException($"目标配置文件为只读，无法写入：{fullPath}");
    }

    private static byte[] ReadRequiredResourceBytes(string resourcesRoot, string relativePath)
    {
        string resolved = GamePathGuard.ResolveExistingResourceFile(resourcesRoot, relativePath);
        if (!File.Exists(resolved))
            throw new FileNotFoundException($"缺少渲染器资源文件：{relativePath}", resolved);
        return ReadFileBytesStrict(resolved);
    }

    private static byte[] ReadFileBytesStrict(string fullPath)
    {
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = new byte[stream.Length];
        int offset = 0;
        while (offset < bytes.Length)
        {
            int read = stream.Read(bytes, offset, bytes.Length - offset);
            if (read == 0) break;
            offset += read;
        }
        return offset == bytes.Length ? bytes : bytes[..offset];
    }

    private static IniDocument ParseIniFromBytes(byte[] bytes)
    {
        EncodingInitializer.EnsureRegistered();
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return IniDocument.Parse(System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        try
        {
            return IniDocument.Parse(new System.Text.UTF8Encoding(false, true).GetString(bytes));
        }
        catch (System.Text.DecoderFallbackException)
        {
            return IniDocument.Parse(EncodingInitializer.GbkEncoding.GetString(bytes));
        }
    }

    private static void WriteRootFileBytes(string cleanRoot, string singleFileName, byte[] bytes)
    {
        string target = GamePathGuard.ResolveSafeChildPath(cleanRoot, singleFileName, singleFileNameOnly: true);
        if (GamePathGuard.TryGetAttributes(target, out var attrs) && (attrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(target, attrs & ~FileAttributes.ReadOnly);
        File.WriteAllBytes(target, bytes);
    }

    private static HashSet<string> CollectAffectedRootPaths(
        string cleanRoot,
        string modSettingsPath,
        RendererOption? previous,
        RendererOption selected,
        string? selectedTargetCfg)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { modSettingsPath };
        void AddRootName(string? name)
        {
            if (!string.IsNullOrEmpty(name))
                paths.Add(GamePathGuard.ResolveSafeChildPath(cleanRoot, name, singleFileNameOnly: true));
        }

        if ((previous != null && !string.IsNullOrEmpty(previous.DllName)) || !string.IsNullOrEmpty(selected.DllName))
            AddRootName("ddraw.dll");

        if (previous != null)
        {
            if (!string.IsNullOrEmpty(previous.ConfigFileName))
                AddRootName(Path.GetFileName(previous.ConfigFileName));
            foreach (string f in previous.AdditionalFiles)
                AddRootName(Path.GetFileName(f));
        }

        AddRootName(selectedTargetCfg);
        foreach (string f in selected.AdditionalFiles)
            AddRootName(Path.GetFileName(f));

        return paths;
    }

    private static Dictionary<string, FileBackup> SnapshotBackups(IEnumerable<string> fullPaths)
    {
        var backups = new Dictionary<string, FileBackup>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in fullPaths)
        {
            if (GamePathGuard.TryGetAttributes(path, out var attrs))
                backups[path] = new FileBackup(true, ReadFileBytesStrict(path), attrs);
            else
                backups[path] = new FileBackup(false, null, default);
        }
        return backups;
    }

    private static void RestoreBackups(Dictionary<string, FileBackup> backups)
    {
        foreach (var (path, backup) in backups)
        {
            try
            {
                if (GamePathGuard.TryGetAttributes(path, out var curAttrs) && (curAttrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, curAttrs & ~FileAttributes.ReadOnly);

                if (!backup.Existed)
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                else if (backup.Bytes != null)
                {
                    File.WriteAllBytes(path, backup.Bytes);
                    File.SetAttributes(path, backup.Attributes);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static void ValidateRendererPaths(string gameRoot, string resourcesRoot, RendererOption option)
    {
        if (!string.IsNullOrEmpty(option.DllName))
        {
            GamePathGuard.ResolveSafeChildPath(resourcesRoot, option.DllName);
            GamePathGuard.ResolveSafeChildPath(gameRoot, "ddraw.dll", singleFileNameOnly: true);
        }

        if (!string.IsNullOrEmpty(option.ConfigFileName))
        {
            if (option.ConfigFileName.Contains('/') || option.ConfigFileName.Contains('\\'))
                GamePathGuard.ResolveSafeChildPath(resourcesRoot, option.ConfigFileName);
            else
                GamePathGuard.ResolveSafeChildPath(gameRoot, option.ConfigFileName, singleFileNameOnly: true);

            string targetCfgName = Path.GetFileName(option.ConfigFileName);
            GamePathGuard.ResolveSafeChildPath(gameRoot, targetCfgName, singleFileNameOnly: true);
        }

        if (!string.IsNullOrEmpty(option.ResConfigFileName))
            GamePathGuard.ResolveSafeChildPath(resourcesRoot, option.ResConfigFileName);

        foreach (string add in option.AdditionalFiles)
        {
            GamePathGuard.ResolveSafeChildPath(resourcesRoot, add);
            string targetAddName = Path.GetFileName(add);
            GamePathGuard.ResolveSafeChildPath(gameRoot, targetAddName, singleFileNameOnly: true);
        }
    }

    private static (IniDocument Document, List<RendererOption> Listed) ReadRenderersIni(string gameDirectory)
    {
        string cleanRoot = GamePathGuard.EnsureCleanDirectoryAncestry(gameDirectory);
        string renderersIniPath = GamePathGuard.ResolveSafeChildPath(cleanRoot, "Resources/Renderers.ini");
        if (!File.Exists(renderersIniPath))
            throw new FileNotFoundException("未找到 Resources\\Renderers.ini。", renderersIniPath);

        var doc = IniDocument.LoadFile(renderersIniPath);
        var section = doc.GetSection("Renderers")
                      ?? throw new InvalidDataException("Renderers.ini 缺少 [Renderers] 段。");

        var listed = new List<RendererOption>();
        foreach (var entry in section.Entries)
        {
            string internalName = entry.Value.Trim();
            if (internalName.Length == 0) continue;
            listed.Add(ParseRendererSection(internalName, doc.GetSection(internalName)));
        }

        return (doc, listed);
    }

    private static RendererOption? TryParseNamedSection(IniDocument doc, string name)
    {
        if (name.Equals("Renderers", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("DefaultRenderer", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var sec = doc.GetSection(name);
        if (sec == null)
        {
            string alt = name.Contains('_') ? name.Replace('_', '-') : name.Replace('-', '_');
            sec = doc.GetSection(alt);
        }

        return sec == null ? null : ParseRendererSection(sec.Name, sec);
    }

    private static RendererOption ParseRendererSection(string internalName, IniSection? section)
    {
        if (section == null)
        {
            return new RendererOption(
                internalName, internalName, "", "", "", Array.Empty<string>(),
                "", "", "", false, false, true, true, Array.Empty<RendererOsVersion>());
        }

        string uiName = section.Get("UIName", internalName).Trim();
        if (uiName.Length == 0) uiName = internalName;

        bool isDxWnd = ParseBool(section.Get("IsDxWnd"), false);
        string winSection = isDxWnd ? "DxWnd" : "";
        string winKey = isDxWnd ? "RunInWindow" : "";
        string borderlessKey = isDxWnd ? "NoWindowFrame" : "";

        if (section.ContainsKey("WindowedModeSection")) winSection = section.Get("WindowedModeSection").Trim();
        if (section.ContainsKey("WindowedModeKey")) winKey = section.Get("WindowedModeKey").Trim();
        if (section.ContainsKey("BorderlessWindowedModeKey")) borderlessKey = section.Get("BorderlessWindowedModeKey").Trim();

        if (!string.IsNullOrEmpty(borderlessKey) && string.IsNullOrEmpty(winSection))
            throw new InvalidDataException($"渲染器 {internalName} 定义了 BorderlessWindowedModeKey 但缺少 WindowedModeSection。");

        bool reversed = ParseBool(section.Get("IsBorderlessWindowedModeKeyReversed"), false);
        bool hidden = ParseBool(section.Get("Hidden"), false);
        bool useQres = ParseBool(section.Get("UseQres"), true);
        bool singleCore = ParseBool(section.Get("SingleCoreAffinity"), true);

        string dllName = section.Get("DLLName").Trim();
        string cfgName = section.Get("ConfigFileName").Trim();
        string resCfgName = section.ContainsKey("ResConfigFileName") && !string.IsNullOrWhiteSpace(section.Get("ResConfigFileName"))
            ? section.Get("ResConfigFileName").Trim()
            : cfgName;

        var additional = section.Get("AdditionalFiles")
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToArray();

        var disallowed = new List<RendererOsVersion>();
        foreach (string rawOs in section.Get("DisallowedOperatingSystems").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Enum.TryParse<RendererOsVersion>(rawOs.Trim(), ignoreCase: true, out var parsed))
                disallowed.Add(parsed);
        }

        return new RendererOption(
            internalName,
            uiName,
            dllName,
            cfgName,
            resCfgName,
            additional,
            winSection,
            winKey,
            borderlessKey,
            reversed,
            hidden,
            useQres,
            singleCore,
            disallowed);
    }

    private static string? ReadSavedCompatibilityRenderer(string gameDirectory)
    {
        string modPath = ResolveModSettingsPath(gameDirectory);
        if (!File.Exists(modPath)) return null;
        string val = IniDocument.LoadFile(modPath).GetValue("Compatibility", "Renderer").Trim();
        return val.Length == 0 ? null : val;
    }

    private static RendererOption? FindMatchingRenderer(IEnumerable<RendererOption> options, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        string trimmed = query.Trim();
        var list = options as IReadOnlyList<RendererOption> ?? options.ToList();
        return list.FirstOrDefault(r => SameRendererKey(r.InternalName, trimmed))
               ?? list.FirstOrDefault(r => r.UIName.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    private static bool SameRendererKey(string a, string b) =>
        a.Equals(b, StringComparison.OrdinalIgnoreCase) ||
        a.Replace('_', '-').Equals(b.Replace('_', '-'), StringComparison.OrdinalIgnoreCase);

    private static bool ParseBool(string raw, bool defaultValue)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length == 0) return defaultValue;
        return trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) ||
               trimmed == "1";
    }
}
