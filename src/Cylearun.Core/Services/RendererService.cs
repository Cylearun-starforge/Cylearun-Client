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
        !string.IsNullOrEmpty(WindowedModeSection) && !string.IsNullOrEmpty(WindowedModeKey);
    public bool UsesCustomBorderlessOption =>
        !string.IsNullOrEmpty(WindowedModeSection) && !string.IsNullOrEmpty(BorderlessWindowedModeKey);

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
        string modSettingsPath = ResolveModSettingsPath(gameDirectory);
        var modDoc = File.Exists(modSettingsPath) ? IniDocument.LoadFile(modSettingsPath) : new IniDocument();
        var applied = ApplyRendererToFiles(
            gameDirectory,
            requestedRenderer,
            previousRendererName: modDoc.GetValue("Compatibility", "Renderer"),
            windowedMode,
            borderlessWindowed,
            screenWidth,
            screenHeight,
            osOverride);

        WriteModRendererAndWindowFlags(
            modDoc,
            applied.InternalName,
            windowedMode,
            borderlessWindowed,
            applied.UsesCustomWindowedOption,
            applied.UsesCustomBorderlessOption);
        modDoc.SaveFile(modSettingsPath);
        return applied;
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
        if (!renderer.UsesCustomWindowedOption)
            return;

        wrapperDoc.SetValue(renderer.WindowedModeSection, renderer.WindowedModeKey, windowedMode, "true", "false");
        if (!string.IsNullOrEmpty(renderer.BorderlessWindowedModeKey))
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

    internal RendererOption ApplyRendererToFiles(
        string gameDirectory,
        string? requestedRenderer,
        string? previousRendererName,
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

        RendererOption? previous = null;
        if (!string.IsNullOrWhiteSpace(previousRendererName) &&
            !SameRendererKey(previousRendererName!, selected.InternalName))
        {
            previous = FindMatchingRenderer(listed, previousRendererName)
                       ?? TryParseNamedSection(doc, previousRendererName!.Trim());
        }

        // Validate ALL declared paths and reparse points in BOTH previous and selected sections before touching disk.
        if (previous != null)
            ValidateRendererPaths(cleanRoot, resourcesRoot, previous);
        ValidateRendererPaths(cleanRoot, resourcesRoot, selected);

        // Verify required source files for the target renderer exist before cleaning previous files.
        string? sourceDll = string.IsNullOrEmpty(selected.DllName)
            ? null
            : RequireExistingResource(resourcesRoot, selected.DllName);
        var sourceAdditionals = selected.AdditionalFiles
            .Select(f => (TargetName: Path.GetFileName(f), SourcePath: RequireExistingResource(resourcesRoot, f)))
            .ToList();

        string? selectedTargetCfg = string.IsNullOrEmpty(selected.ConfigFileName)
            ? null
            : Path.GetFileName(selected.ConfigFileName);

        // 1. Safely remove stale files declared ONLY by the previous renderer section,
        // preserving any shared target ConfigFileName (e.g. ddraw.ini across Reshade -> CNC-DDRAW or TS_DDRAW -> TS_DDRAW-GDI).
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

        // 2. Copy DLLName -> ddraw.dll and AdditionalFiles -> game root (overwrite).
        if (sourceDll != null)
            GamePathGuard.SafeCopyFile(sourceDll, cleanRoot, "ddraw.dll", overwrite: true);

        foreach (var (targetName, srcPath) in sourceAdditionals)
            GamePathGuard.SafeCopyFile(srcPath, cleanRoot, targetName, overwrite: true);

        // 3. ConfigFileName copy-if-missing, then honour WindowedModeSection/Key and BorderlessWindowedModeKey(+Reversed).
        if (selectedTargetCfg != null)
        {
            string targetCfgFull = GamePathGuard.ResolveSafeChildPath(cleanRoot, selectedTargetCfg, singleFileNameOnly: true);

            if (!File.Exists(targetCfgFull) && !string.IsNullOrEmpty(selected.ResConfigFileName))
            {
                string srcCfg = GamePathGuard.ResolveExistingResourceFile(resourcesRoot, selected.ResConfigFileName);
                if (File.Exists(srcCfg))
                    GamePathGuard.SafeCopyFile(srcCfg, cleanRoot, selectedTargetCfg, overwrite: false);
            }

            if (selected.UsesCustomWindowedOption)
            {
                var wrapperDoc = File.Exists(targetCfgFull) ? IniDocument.LoadFile(targetCfgFull) : new IniDocument();
                WriteWrapperWindowSettings(wrapperDoc, selected, windowedMode, borderlessWindowed, screenWidth, screenHeight);
                wrapperDoc.SaveFile(targetCfgFull);
            }
        }

        return selected;
    }

    public (bool WindowedMode, bool BorderlessWindowed)? TryReadWrapperWindowedState(string gameDirectory, RendererOption renderer)
    {
        if (!renderer.UsesCustomWindowedOption || string.IsNullOrEmpty(renderer.ConfigFileName))
            return null;

        string cleanRoot = GamePathGuard.EnsureCleanDirectoryAncestry(gameDirectory);
        string cfgName = Path.GetFileName(renderer.ConfigFileName);
        string cfgFull = GamePathGuard.ResolveSafeChildPath(cleanRoot, cfgName, singleFileNameOnly: true);
        if (!File.Exists(cfgFull))
            return null;

        var doc = IniDocument.LoadFile(cfgFull);
        bool windowed = doc.GetBool(renderer.WindowedModeSection, renderer.WindowedModeKey, false);
        bool borderless;
        if (!string.IsNullOrEmpty(renderer.BorderlessWindowedModeKey))
        {
            bool raw = doc.GetBool(renderer.WindowedModeSection, renderer.BorderlessWindowedModeKey,
                defaultValue: renderer.IsBorderlessWindowedModeKeyReversed);
            borderless = renderer.IsBorderlessWindowedModeKeyReversed ? !raw : raw;
        }
        else
        {
            string modPath = ResolveModSettingsPath(cleanRoot);
            borderless = File.Exists(modPath) && IniDocument.LoadFile(modPath).GetBool("Video", "NoWindowFrame", false);
        }
        return (windowed, borderless);
    }

    internal static string ResolveModSettingsPath(string gameDirectory)
    {
        string cleanRoot = GamePathGuard.EnsureCleanDirectoryAncestry(gameDirectory);
        string clientDefsPath = Path.Combine(cleanRoot, "Resources", "ClientDefinitions.ini");
        if (File.Exists(clientDefsPath))
        {
            string defsFull = GamePathGuard.ResolveSafeChildPath(cleanRoot, "Resources/ClientDefinitions.ini");
            var defs = IniDocument.LoadFile(defsFull);
            string configured = defs.GetValue("Settings", "SettingsFile").Trim();
            if (!string.IsNullOrEmpty(configured))
                return GamePathGuard.ResolveSafeChildPath(cleanRoot, configured, singleFileNameOnly: true);
        }

        string fallback = SettingsService.IsLightCone(cleanRoot) ? "RA2LC.ini" : "RA2CY.ini";
        return GamePathGuard.ResolveSafeChildPath(cleanRoot, fallback, singleFileNameOnly: true);
    }

    private static string RequireExistingResource(string resourcesRoot, string relativePath)
    {
        string resolved = GamePathGuard.ResolveExistingResourceFile(resourcesRoot, relativePath);
        if (!File.Exists(resolved))
            throw new FileNotFoundException($"缺少渲染器资源文件：{relativePath}", resolved);
        return resolved;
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
