using System.Security.Cryptography;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

/// <summary>One snapshot of the local, allowlisted match overlays. Never reads paths from a peer.</summary>
public sealed class MatchRuleFiles
{
    private const string Dialog = "MultiplayerDialogSettings";
    private readonly IniDocument overlay = new();
    private readonly SpawnMapPreprocessor.MapCodeApplier mapCode = new();
    private bool keepDialogOnlyIfPresent;
    public string Hash { get; private set; } = "";
    private MatchRuleFiles() { }

    public static MatchRuleFiles Load(string root, GameMapInfo map, GameMatchOptions options, bool network) =>
#if DEBUG || DEVELOPER
        Load(root, map, options, network, null);

    public static MatchRuleFiles Load(string root, GameMapInfo map, GameMatchOptions options, bool network,
        IReadOnlyList<string>? diagnosticOverlays)
#else
        LoadCore(root, map, options, network);

    private static MatchRuleFiles LoadCore(string root, GameMapInfo map, GameMatchOptions options, bool network)
#endif
    {
        var rules = new MatchRuleFiles();
        var ini = rules.overlay;
        const string folder = "INI/Game Options";
        var mode = GameModeCatalog.CatalogId(options.GameMode);
        if (!map.SupportsMode(mode)) throw new InvalidOperationException("该地图不支持当前模式，请重新选图。");
        void Require(string name) => rules.Merge(SafePath(root, Path.Combine(folder, name)), optionMode: mode, root: root);
        void Optional(string relative, string? optionMode = null, bool executeDirectives = true)
        {
            var path = SafePath(root, relative);
            if (File.Exists(path))
                rules.Merge(path, allowEmpty: true, optionMode: optionMode, root: root, executeDirectives: executeDirectives);
        }
        const string codes = "INI/Map Code";
        if (!string.IsNullOrWhiteSpace(map.ExtraIniName))
            Optional(Path.Combine(codes, map.ExtraIniName), executeDirectives: false);
        var definition = map.GetMode(mode);
        if (definition != null)
        {
            // The catalog's CustomIniPath extension takes precedence over XNA's MapCodeIniName.
            Optional(ResolveModeIniRelativePath(codes, definition));
        }
        Optional(Path.Combine(codes, "GlobalCode.ini"));
        if (network) Optional(Path.Combine(codes, "MultiplayerGlobalCode.ini"));
        // XNA only writes the basename in single-player. Keep the rest of the map byte-for-byte.
        if (!network && (map.IsIndexedBattleMap || !map.IsOfficial))
            ini.SetValue("Basic", "OriginalFilename",
                Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(Path.GetFileName(map.FilePath))));
        options = map.ApplyForcedOptions(options, network);
        if (options.AllyInGame)
        {
            ini.SetValue(Dialog, "AllyChangeAllowed", "yes");
            ini.SetValue(Dialog, "AlliesAllowed", "yes");
            Optional(Path.Combine(folder, map.IsLightCone ? "AlliesAllowed.ini" : "Allies Allowed.ini"), optionMode: mode);
        }
        else
        {
            rules.keepDialogOnlyIfPresent = definition?.ForcedOptions.ContainsKey("chkIngameAllying") != true && !ini.ContainsSection(Dialog);
            ini.SetValue(Dialog, "AllyChangeAllowed", "no");
            ini.SetValue(Dialog, "AlliesAllowed", "no");
        }
        foreach (var (relative, required) in EnumerateOptionFiles(map, options))
        {
            if (required) Require(relative);
            else Optional(Path.Combine(folder, relative), optionMode: mode);
        }
#if DEBUG || DEVELOPER
        if (diagnosticOverlays is { Count: > 0 })
        {
            foreach (string relative in diagnosticOverlays)
                rules.MergeDiagnosticOverlay(SafePath(root, relative), network);
        }
#endif
        var effectiveGameOptions = map.GameOptions ?? FactionCatalog.Load(root, map.IsLightCone);
        rules.Hash = rules.Fingerprint(definition, options, effectiveGameOptions);
        if (network && options.RuleHash.Length != 0 && !string.Equals(rules.Hash, options.RuleHash, StringComparison.Ordinal))
            throw new InvalidOperationException("本机规则文件与房间不一致，请核对游戏版本后重新准备。");
        return rules;
    }

    private static string ResolveModeIniRelativePath(string codesFolder, GameModeDefinition definition)
    {
        string file = string.IsNullOrWhiteSpace(definition.MapCodeIniName) ? definition.Id + ".ini" : definition.MapCodeIniName;
        return string.IsNullOrWhiteSpace(definition.CustomIniPath) ? $"{codesFolder}/{file}" : definition.CustomIniPath;
    }

    private static IEnumerable<(string RelativeToGameOptions, bool Required)> EnumerateOptionFiles(
        GameMapInfo map, GameMatchOptions effective)
    {
        if (!effective.NavalCombat) yield return ("NavalCombat.ini", true);
        if (effective.BrutalAi) yield return ("BrutalAI.ini", true);
        if (effective.HideLocation) yield return ("NoSpawnPreview.ini", true);
        if (effective.FreeRadar) yield return ("Free Radar.ini", true);
        if (effective.AutoRepair) yield return ("Auto Repair.ini", true);
        if (effective.MultiEngineer && !map.IsLightCone) yield return ("Multi Engineers.ini", false);
        if (effective.BattleTime != "10:00")
        {
            var name = effective.BattleTime switch
            {
                "06:00" => "Dawn.ini", "12:00" => "Mid day.ini",
                "18:00" => "Dusk.ini", "00:00" => "Night.ini",
                _ => throw new InvalidOperationException("不支持该战场时间。")
            };
            yield return (Path.Combine("Time Light", name), true);
        }
        else yield return (Path.Combine("Time Light", "Default.ini"), false);
    }

#if DEBUG || DEVELOPER
    public static RuleSourceTrace QuerySource(string root, GameMapInfo? map, GameMatchOptions options, bool network,
        string section, string key, IReadOnlyList<string>? diagnosticOverlays = null)
    {
        section = (section ?? "").Trim();
        key = (key ?? "").Trim();
        var layers = new List<RuleLayerEntry>();
        string? current = null;
        bool hasDialogSection = false;

        string mapLabel = !string.IsNullOrWhiteSpace(map?.FilePath) ? map.FilePath : (map?.DisplayName ?? "(未选择地图)");
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root) && !string.IsNullOrWhiteSpace(map?.FilePath))
        {
            try
            {
                string relMap = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(map.FilePath));
                if (!Path.IsPathRooted(relMap) && !relMap.StartsWith("..", StringComparison.Ordinal))
                    mapLabel = relMap.Replace('/', '\\');
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { }
        }

        if (map == null || string.IsNullOrWhiteSpace(map.FilePath))
        {
            layers.Add(new RuleLayerEntry(RuleLayerKind.Map, mapLabel, null, null, DefinesKey: false, Skipped: true));
        }
        else if (!File.Exists(map.FilePath))
        {
            layers.Add(new RuleLayerEntry(RuleLayerKind.Map, mapLabel, null, null, DefinesKey: false, FileMissing: true));
        }
        else
        {
            var mapDoc = section.Length == 0
                ? new IniDocument()
                : IniDocument.LoadFile(map.FilePath, new[] { section, Dialog });
            hasDialogSection |= mapDoc.ContainsSection(Dialog);
            bool defines = section.Length > 0 && key.Length > 0 &&
                           mapDoc.GetSection(section) is { } sec && sec.TryGet(key, out _);
            string? after = defines ? mapDoc.GetValue(section, key) : null;
            layers.Add(new RuleLayerEntry(RuleLayerKind.Map, mapLabel, null, after, defines));
            current = after;
        }

        var activeMap = map ?? new GameMapInfo();
        string modeId = GameModeCatalog.CatalogId(options.GameMode);
        var definition = activeMap.GetMode(modeId);
        const string codes = @"INI\Map Code";
        const string folder = @"INI\Game Options";

        void InspectIniLayer(RuleLayerKind kind, string relativePath, bool executeDirectives = true)
        {
            string normalized = relativePath.Replace('/', '\\');
            string fullPath;
            try { fullPath = SafePath(root, relativePath); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                layers.Add(new RuleLayerEntry(kind, normalized, current, current, DefinesKey: false, FileMissing: true));
                return;
            }

            if (!File.Exists(fullPath))
            {
                layers.Add(new RuleLayerEntry(kind, normalized, current, current, DefinesKey: false, FileMissing: true));
                return;
            }

            var parsed = IniDocument.LoadFile(fullPath);
            if (kind == RuleLayerKind.DebugOverlay && network && HasIncludeDirective(parsed))
            {
                layers.Add(new RuleLayerEntry(kind, normalized, current, current,
                    DefinesKey: false, RejectionReason: "联机房间拒绝 [#include]"));
                return;
            }
            string? before = current;
            bool remapped = executeDirectives &&
                SpawnMapPreprocessor.MapCodeApplier.TraceDirectives(parsed, section, ref current, optionMode: null, out _);
            hasDialogSection |= parsed.ContainsSection(Dialog);
            bool defines = section.Length > 0 && key.Length > 0 &&
                           parsed.GetSection(section) is { } sec && sec.TryGet(key, out _);
            if (defines) current = parsed.GetValue(section, key);
            layers.Add(new RuleLayerEntry(kind, normalized, before, current, remapped || defines));
        }

        if (!string.IsNullOrWhiteSpace(activeMap.ExtraIniName))
            InspectIniLayer(RuleLayerKind.Map, Path.Combine(codes, activeMap.ExtraIniName), executeDirectives: false);

        if (definition != null)
            InspectIniLayer(RuleLayerKind.Mode, ResolveModeIniRelativePath(codes, definition));
        else
            layers.Add(new RuleLayerEntry(RuleLayerKind.Mode, $"{modeId} (无独立模式 INI)", current, current, DefinesKey: false, Skipped: true));

        InspectIniLayer(RuleLayerKind.GlobalCode, Path.Combine(codes, "GlobalCode.ini"));

        string mpGlobalRel = Path.Combine(codes, "MultiplayerGlobalCode.ini");
        if (network)
            InspectIniLayer(RuleLayerKind.MultiplayerGlobalCode, mpGlobalRel);
        else
            layers.Add(new RuleLayerEntry(RuleLayerKind.MultiplayerGlobalCode, mpGlobalRel + " (单机跳过)", current, current, DefinesKey: false, Skipped: true));

        var optionEntries = new List<RuleLayerEntry>();
        string? optionsStart = current;

        void ApplyInlineOption(string label, string optSection, string optKey, string optValue)
        {
            if (!section.Equals(optSection, StringComparison.OrdinalIgnoreCase) ||
                !key.Equals(optKey, StringComparison.OrdinalIgnoreCase))
                return;
            string? before = current;
            current = optValue;
            optionEntries.Add(new RuleLayerEntry(RuleLayerKind.Options, label, before, current, DefinesKey: true));
        }

        void ApplyOptionFile(string relativePath, bool reportMissing, string? optionMode)
        {
            string normalized = relativePath.Replace('/', '\\');
            string fullPath;
            try { fullPath = SafePath(root, relativePath); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                if (reportMissing)
                    optionEntries.Add(new RuleLayerEntry(RuleLayerKind.Options, normalized, current, current, DefinesKey: false, FileMissing: true));
                return;
            }

            if (!File.Exists(fullPath))
            {
                if (reportMissing)
                    optionEntries.Add(new RuleLayerEntry(RuleLayerKind.Options, normalized, current, current, DefinesKey: false, FileMissing: true));
                return;
            }

            var parsed = IniDocument.LoadFile(fullPath);
            string? before = current;
            bool remapped = SpawnMapPreprocessor.MapCodeApplier.TraceDirectives(parsed, section, ref current, optionMode, out var includeIni);
            hasDialogSection |= parsed.ContainsSection(Dialog);
            bool defines = section.Length > 0 && key.Length > 0 &&
                           parsed.GetSection(section) is { } sec && sec.TryGet(key, out _);
            if (defines) current = parsed.GetValue(section, key);
            if (remapped || defines)
                optionEntries.Add(new RuleLayerEntry(RuleLayerKind.Options, normalized, before, current, DefinesKey: true));
            if (!string.IsNullOrWhiteSpace(includeIni))
                ApplyOptionFile(includeIni, reportMissing: true, optionMode: null);
        }

        if (!network && (activeMap.IsIndexedBattleMap || !activeMap.IsOfficial) && !string.IsNullOrWhiteSpace(activeMap.FilePath))
        {
            string originalName = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(Path.GetFileName(activeMap.FilePath)));
            ApplyInlineOption("单机地图名 (Basic.OriginalFilename)", "Basic", "OriginalFilename", originalName);
        }

        var effective = activeMap.ApplyForcedOptions(options, network);
        if (effective.AllyInGame)
        {
            hasDialogSection = true;
            ApplyInlineOption("游戏内结盟 (AllyInGame=true)", Dialog, "AllyChangeAllowed", "yes");
            ApplyInlineOption("游戏内结盟 (AllyInGame=true)", Dialog, "AlliesAllowed", "yes");
            ApplyOptionFile(Path.Combine(folder, activeMap.IsLightCone ? "AlliesAllowed.ini" : "Allies Allowed.ini"), reportMissing: false, optionMode: modeId);
        }
        else
        {
            bool keepOnlyIfPresent = definition?.ForcedOptions.ContainsKey("chkIngameAllying") != true && !hasDialogSection;
            bool laterAddsDialog = false;
            if (keepOnlyIfPresent)
            {
                foreach (var (relOpt, _) in EnumerateOptionFiles(activeMap, effective))
                {
                    try
                    {
                        string p = SafePath(root, Path.Combine(folder, relOpt));
                        if (!File.Exists(p)) continue;
                        var doc = IniDocument.LoadFile(p);
                        string? unused = null;
                        SpawnMapPreprocessor.MapCodeApplier.TraceDirectives(doc, "", ref unused, modeId, out var inc);
                        if (doc.ContainsSection(Dialog)) { laterAddsDialog = true; break; }
                        if (!string.IsNullOrWhiteSpace(inc))
                        {
                            string incPath = SafePath(root, inc);
                            if (File.Exists(incPath) && IniDocument.LoadFile(incPath).ContainsSection(Dialog))
                            {
                                laterAddsDialog = true;
                                break;
                            }
                        }
                    }
                    catch { }
                }
            }
            if (keepOnlyIfPresent && !laterAddsDialog && diagnosticOverlays is { Count: > 0 })
            {
                foreach (string rel in diagnosticOverlays)
                {
                    try
                    {
                        string p = SafePath(root, rel);
                        if (File.Exists(p) && IniDocument.LoadFile(p).ContainsSection(Dialog)) { laterAddsDialog = true; break; }
                    }
                    catch { }
                }
            }
            if (!keepOnlyIfPresent || laterAddsDialog)
            {
                ApplyInlineOption("禁止结盟 (AllyInGame=false)", Dialog, "AllyChangeAllowed", "no");
                ApplyInlineOption("禁止结盟 (AllyInGame=false)", Dialog, "AlliesAllowed", "no");
            }
        }

        foreach (var (relative, required) in EnumerateOptionFiles(activeMap, effective))
            ApplyOptionFile(Path.Combine(folder, relative), required, optionMode: modeId);

        if (optionEntries.Count == 0)
            layers.Add(new RuleLayerEntry(RuleLayerKind.Options, "对局规则选项", optionsStart, current, DefinesKey: false));
        else
            layers.AddRange(optionEntries);

        if (diagnosticOverlays is { Count: > 0 })
        {
            foreach (string rel in diagnosticOverlays)
                InspectIniLayer(RuleLayerKind.DebugOverlay, rel, executeDirectives: false);
        }
        else
        {
            layers.Add(new RuleLayerEntry(RuleLayerKind.DebugOverlay, "(未勾选调试叠加)", current, current, DefinesKey: false, Skipped: true));
        }

        string uiName = !string.IsNullOrWhiteSpace(definition?.UIName) ? definition.UIName : GameModeCatalog.DisplayName(modeId);
        // SpawnIniBuilder omits [Settings] GameMode unless ForcedSpawnIniOptions explicitly defines it.
        string engineMode = definition != null && definition.ForcedSpawnIniOptions.TryGetValue("GameMode", out var gm)
            ? gm
            : "(省略)";

        var locks = DescribeLockedOptions(root, activeMap, modeId, definition);
        return new RuleSourceTrace(section, key, current, layers, modeId, uiName, engineMode, locks);
    }

    private static IReadOnlyDictionary<string, string> DescribeLockedOptions(
        string root, GameMapInfo map, string modeId, GameModeDefinition? definition)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var mapForcedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string mapLookupKey = !string.IsNullOrWhiteSpace(map.CatalogKey) ? map.CatalogKey : map.Id;
        if (!string.IsNullOrWhiteSpace(root) && !string.IsNullOrWhiteSpace(mapLookupKey))
        {
            try
            {
                string catalogPath = Path.Combine(root, "INI",
                    SettingsService.IsLightCone(root) ? "LightConeMaps.ini" : "CylearunMaps.ini");
                if (File.Exists(catalogPath))
                {
                    var catalog = IniDocument.LoadFile(catalogPath);
                    var mapSec = catalog.GetSection(mapLookupKey) ?? catalog.GetSection(mapLookupKey.Replace('\\', '/'));
                    foreach (string secName in (mapSec?.Get("ForcedOptions") ?? "")
                                 .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (catalog.GetSection(secName) is { } sec)
                            foreach (var entry in sec.Entries)
                                mapForcedKeys.Add(entry.Key);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }

        if (definition != null)
        {
            if (definition.ForceNoTeams)
                result["ForceNoTeams"] = $"模式 {modeId} 锁定 (禁止预编队)";
            foreach (var (optKey, optVal) in definition.ForcedOptions)
            {
                result[optKey] = mapForcedKeys.Contains(optKey)
                    ? $"地图 {map.DisplayName} 锁定 ({optVal})"
                    : $"模式 {modeId} 锁定 ({optVal})";
            }
        }
        if (map.DisableNavalCombat)
            result["chkNavalCombat"] = $"地图 {map.DisplayName} 锁定 (DisableNavalCombat)";
        return result;
    }

    private static bool HasIncludeDirective(IniDocument parsed) =>
        parsed.Sections.Any(s => s.Name.TrimStart('+').Equals("#include", StringComparison.OrdinalIgnoreCase));

    private void MergeDiagnosticOverlay(string path, bool network)
    {
        var parsed = ParseRuleIni(path, allowEmpty: true);
        if (network && HasIncludeDirective(parsed))
            throw new InvalidOperationException($"联机房间不支持挂载含 [#include] 的调试规则文件 {Path.GetFileName(path)}。");
        if (parsed.Sections.Count == 0) return;
        if (keepDialogOnlyIfPresent && parsed.ContainsSection(Dialog))
            keepDialogOnlyIfPresent = false;
        CopySections(path, parsed);
    }
#endif

    internal static string SafePath(string root, string relative)
    {
        // Walk from the game root so that INI and Map Code themselves cannot redirect reads.
        var parts = relative.Split('/', '\\');
        if (!relative.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ||
            parts.Any(p => p.Length == 0 || p is "." or ".." || p.EndsWith('.') || p.EndsWith(' ') || p.Contains(':') ||
                p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidOperationException("模式 INI 路径越界。");
        string current = Path.GetFullPath(root);
        foreach (string part in parts)
        {
            current = Path.Combine(current, part);
            if ((Directory.Exists(current) || File.Exists(current)) &&
                File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("模式 INI 路径越界。");
        }
        return current;
    }

    private string Fingerprint(GameModeDefinition? definition, GameMatchOptions options, GameOptionsCatalog gameOptions)
    {
        // Keep the original digest for maps without local restrictions. Use length-prefixed
        // fields for the extra launch inputs, excluding UIName, paths and section names.
        using var bytes = new MemoryStream();
        bytes.Write(Encoding.UTF8.GetBytes(overlay.Serialize()));
        mapCode.WriteFingerprint(bytes, definition, gameOptions);
        bool hasModeRules = definition != null && (definition.ForceNoTeams || definition.ForcedSpawnIniOptions.Count > 0 ||
            definition.ForcedOptions.Count > 0);
        if (hasModeRules)
        {
            using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
            writer.Write("\0ModeRules");
            writer.Write(definition!.ForceNoTeams);
            writer.Write(keepDialogOnlyIfPresent);
            writer.Write(definition.ForcedSpawnIniOptions.Count);
            foreach (var entry in definition.ForcedSpawnIniOptions.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                writer.Write(entry.Key.ToUpperInvariant());
                writer.Write(entry.Value);
            }
            // Compare resolved values too. The same forced dropdown index can refer to
            // different choices in two game installs. Never include RuleHash itself.
            var effective = Net.CnCNet.RoomRules.From(options with { RuleHash = "" });
            writer.Write(effective.Flags);
            writer.Write(effective.Credits);
            writer.Write(effective.UnitCount);
            writer.Write(effective.Fps);
            writer.Write(effective.BattleTime);
            writer.Write(effective.TechLevel);
        }
        else if (!options.AllyInGame && !keepDialogOnlyIfPresent)
        {
            bytes.Write(Encoding.UTF8.GetBytes("\0DialogOverlay"));
        }
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant();
    }

    private static IniDocument ParseRuleIni(string path, bool allowEmpty)
    {
        if (!File.Exists(path))
            throw new InvalidOperationException($"游戏缺少规则文件 {Path.GetFileName(path)}，请检查整合包或更换规则。");
        if (new FileInfo(path).Length > 1024 * 1024)
            throw new InvalidOperationException("规则文件过大，请检查游戏版本。");
        var parsed = IniDocument.LoadFile(path);
        if (!allowEmpty && parsed.Sections.Count == 0)
            throw new InvalidOperationException($"规则文件 {Path.GetFileName(path)} 没有有效内容。");
        return parsed;
    }

    private void Merge(string path, bool allowEmpty = false, string? optionMode = null, string? root = null,
        bool executeDirectives = true)
    {
        var parsed = ParseRuleIni(path, allowEmpty);
        string? includeIni = null;
        if (executeDirectives)
            mapCode.ApplySectionDirectives(parsed, overlay, optionMode, out includeIni);
        if (keepDialogOnlyIfPresent && parsed.ContainsSection(Dialog))
            keepDialogOnlyIfPresent = false;
        CopySections(path, parsed);
        if (!string.IsNullOrWhiteSpace(includeIni) && root != null)
        {
            var includePath = SafePath(root, includeIni);
            if (File.Exists(includePath)) Merge(includePath, allowEmpty: true);
        }
    }

    private void CopySections(string path, IniDocument parsed)
    {
        if (parsed.Serialize().Any(c => c > 127))
            throw new InvalidOperationException($"规则文件 {Path.GetFileName(path)} 含无法合并的非 ASCII 配置。");
        foreach (var section in parsed.Sections)
            foreach (var entry in section.Entries)
                overlay.SetValue(section.Name, entry.Key, entry.Value);
    }

    // Use a one-to-one byte representation. Round-tripping a whole map through an INI
    // parser would lose repeated keys, unknown encodings and map editor metadata.
    public byte[] Apply(byte[] source)
    {
        source = mapCode.ApplyObjectReplacements(source);
        int offset = source.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var text = Encoding.Latin1.GetString(source, offset, source.Length - offset);
        var first = new StringBuilder();
        var rest = new StringBuilder(text.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var target = rest;
        IniSection? replace = null;

        void AppendSection(IniSection section)
        {
            if (!seen.Add(section.Name)) return;
            var output = section.Name.Equals(Dialog, StringComparison.OrdinalIgnoreCase) ? first : rest;
            if (output.Length != 0 && output[^1] != '\n') output.Append("\r\n");
            output.Append('[').Append(section.Name).Append("]\r\n");
            foreach (var entry in section.Entries)
                output.Append(entry.Key).Append('=').Append(entry.Value).Append("\r\n");
        }

        int cursor = 0;
        while (cursor < text.Length)
        {
            int start = cursor;
            int end = text.IndexOf('\n', start);
            cursor = end < 0 ? text.Length : end + 1;
            var line = text.AsSpan(start, cursor - start);
            var trimmed = line.Trim();
            int close = trimmed.StartsWith("[") ? trimmed.IndexOf(']') : -1;
            if (close > 1)
            {
                var name = trimmed[1..close].Trim().ToString();
                replace = overlay.GetSection(name);
                target = name.Equals(Dialog, StringComparison.OrdinalIgnoreCase) ? first : rest;
                if (replace != null && !seen.Contains(name))
                {
                    AppendSection(replace);
                    continue;
                }
            }
            else if (replace != null)
            {
                int eq = trimmed.IndexOf('=');
                if (eq > 0 && replace.ContainsKey(trimmed[..eq].Trim().ToString())) continue;
            }
            target.Append(line);
        }
        foreach (var section in overlay.Sections)
            if (!keepDialogOnlyIfPresent || !section.Name.Equals(Dialog, StringComparison.OrdinalIgnoreCase))
                AppendSection(section);
        if (seen.Count == 0) return source;
        if (first.Length != 0) first.Append("\r\n");
        return Encoding.Latin1.GetBytes(first.Append(rest).ToString());
    }
}
