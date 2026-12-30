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

    public static MatchRuleFiles Load(string root, GameMapInfo map, GameMatchOptions options, bool network)
    {
        var rules = new MatchRuleFiles();
        var ini = rules.overlay;
        const string folder = "INI/Game Options";
        var mode = GameModeCatalog.CatalogId(options.GameMode);
        if (!map.SupportsMode(mode)) throw new InvalidOperationException("该地图不支持当前模式，请重新选图。");
        void Require(string name) => rules.Merge(SafePath(root, Path.Combine(folder, name)), optionMode: mode, root: root);
        void Optional(string relative, string? optionMode = null)
        {
            var path = SafePath(root, relative);
            if (File.Exists(path)) rules.Merge(path, allowEmpty: true, optionMode: optionMode, root: root);
        }
        const string codes = "INI/Map Code";
        if (!string.IsNullOrWhiteSpace(map.ExtraIniName))
            Optional(Path.Combine(codes, map.ExtraIniName));
        var definition = map.GetMode(mode);
        if (definition != null)
        {
            // The catalog's CustomIniPath extension takes precedence over XNA's MapCodeIniName.
            string file = string.IsNullOrWhiteSpace(definition.MapCodeIniName) ? definition.Id + ".ini" : definition.MapCodeIniName;
            Optional(string.IsNullOrWhiteSpace(definition.CustomIniPath) ? $"{codes}/{file}" : definition.CustomIniPath);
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
        if (!options.NavalCombat)
            Require("NavalCombat.ini");
        if (options.BrutalAi) Require("BrutalAI.ini");
        if (options.HideLocation) Require("NoSpawnPreview.ini");
        if (options.FreeRadar) Require("Free Radar.ini");
        if (options.AutoRepair) Require("Auto Repair.ini");
        if (options.MultiEngineer && !map.IsLightCone) Optional(Path.Combine(folder, "Multi Engineers.ini"), optionMode: mode);
        if (options.BattleTime != "10:00")
        {
            var name = options.BattleTime switch
            {
                "06:00" => "Dawn.ini", "12:00" => "Mid day.ini",
                "18:00" => "Dusk.ini", "00:00" => "Night.ini",
                _ => throw new InvalidOperationException("不支持该战场时间。")
            };
            Require(Path.Combine("Time Light", name));
        }
        else Optional(Path.Combine(folder, "Time Light", "Default.ini"), optionMode: mode);
        rules.Hash = rules.Fingerprint(definition, options);
        if (network && options.RuleHash.Length != 0 && !string.Equals(rules.Hash, options.RuleHash, StringComparison.Ordinal))
            throw new InvalidOperationException("本机规则文件与房间不一致，请核对游戏版本后重新准备。");
        return rules;
    }

    private static string SafePath(string root, string relative)
    {
        // Walk from the game root so that INI and Map Code themselves cannot redirect reads.
        var parts = relative.Split('/', '\\');
        if (!relative.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ||
            parts.Any(p => p.Length == 0 || p.EndsWith('.') || p.EndsWith(' ') || p.Contains(':') ||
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

    private string Fingerprint(GameModeDefinition? definition, GameMatchOptions options)
    {
        // Keep the original digest for maps without local restrictions. Use length-prefixed
        // fields for the extra launch inputs, excluding UIName, paths and section names.
        using var bytes = new MemoryStream();
        bytes.Write(Encoding.UTF8.GetBytes(overlay.Serialize()));
        mapCode.WriteFingerprint(bytes, definition);
        if (definition != null && (definition.ForceNoTeams || definition.ForcedSpawnIniOptions.Count > 0 ||
            definition.ForcedOptions.Count > 0))
        {
            using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
            writer.Write("\0ModeRules");
            writer.Write(definition.ForceNoTeams);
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
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray())).ToLowerInvariant();
    }

    private void Merge(string path, bool allowEmpty = false, string? optionMode = null, string? root = null)
    {
        if (!File.Exists(path))
            throw new InvalidOperationException($"游戏缺少规则文件 {Path.GetFileName(path)}，请检查整合包或更换规则。");
        if (new FileInfo(path).Length > 1024 * 1024)
            throw new InvalidOperationException("规则文件过大，请检查游戏版本。");
        var parsed = IniDocument.LoadFile(path);
        if (!allowEmpty && parsed.Sections.Count == 0)
            throw new InvalidOperationException($"规则文件 {Path.GetFileName(path)} 没有有效内容。");
        mapCode.ApplySectionDirectives(parsed, overlay, optionMode, out var includeIni);
        if (parsed.Serialize().Any(c => c > 127))
            throw new InvalidOperationException($"规则文件 {Path.GetFileName(path)} 含无法合并的非 ASCII 配置。");
        foreach (var section in parsed.Sections)
            foreach (var entry in section.Entries)
                overlay.SetValue(section.Name, entry.Key, entry.Value);
        if (!string.IsNullOrWhiteSpace(includeIni) && root != null)
        {
            var includePath = SafePath(root, includeIni);
            if (File.Exists(includePath)) Merge(includePath, allowEmpty: true);
        }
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
