using System.Text;

namespace Cylearun.Core.Ini;

public static class SpawnMapPreprocessor
{
    /// <summary>
    /// Promotes [MultiplayerDialogSettings] to the first section in a map file when present,
    /// avoiding a known YR engine quirk where late dialog sections are ignored during spawn.
    /// </summary>
    public static string PromoteMultiplayerDialogSettings(string mapContent)
    {
        if (string.IsNullOrEmpty(mapContent) ||
            mapContent.IndexOf("[MultiplayerDialogSettings]", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return mapContent;
        }

        var lines = mapContent.Replace("\r\n", "\n").Split('\n');
        int start = -1;
        int end = lines.Length;
        for (int i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (start < 0)
            {
                if (trimmed.Equals("[MultiplayerDialogSettings]", StringComparison.OrdinalIgnoreCase))
                    start = i;
            }
            else if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                end = i;
                break;
            }
        }

        if (start <= 0) return mapContent;

        var result = new StringBuilder(mapContent.Length + 4);
        for (int i = start; i < end; i++)
            result.AppendLine(lines[i]);
        if (end > start && lines[end - 1].Length > 0)
            result.AppendLine();

        for (int i = 0; i < lines.Length; i++)
        {
            if (i >= start && i < end) continue;
            result.AppendLine(lines[i]);
        }

        return result.ToString().TrimEnd() + Environment.NewLine;
    }

    public static void WriteSpawnMap(string sourcePath, string destinationPath, bool isMultiplayer)
    {
        if (!isMultiplayer)
        {
            File.Copy(sourcePath, destinationPath, overwrite: true);
            return;
        }

        var content = File.ReadAllText(sourcePath, Encoding.UTF8);
        var processed = PromoteMultiplayerDialogSettings(content);
        File.WriteAllText(destinationPath, processed, new UTF8Encoding(false));
    }

    internal sealed class MapCodeApplier
    {
        private const string GameModeIncludesSection = "GameModeIncludes";
        private static readonly string[] ObjectSections = { "Aircraft", "Infantry", "Units", "Structures", "Terrain" };
        private readonly record struct ObjectReplacement(string Section, string FromId, string ToId);
        private readonly List<ObjectReplacement> _replacements = new();

        private static string? ExtractGameModeInclude(IniDocument parsed, string? optionMode)
        {
            if (optionMode == null) return null;
            string? includeIni = null;
            if (parsed.GetSection(GameModeIncludesSection) is { } includes &&
                includes.TryGet(optionMode, out var candidate) &&
                !string.IsNullOrWhiteSpace(candidate))
            {
                includeIni = candidate;
            }
            parsed.RemoveSection(GameModeIncludesSection);
            return includeIni;
        }

        public static bool TraceDirectives(IniDocument parsed, string queriedSection, ref string? currentValue,
            string? optionMode, out string? includeIni)
        {
            includeIni = ExtractGameModeInclude(parsed, optionMode);
            bool remapped = false;
            foreach (var sectionName in ObjectSections)
            {
                string replaceSectionName = "ReplaceMap" + sectionName;
                if (parsed.GetSection(replaceSectionName) is not { } remapSection) continue;
                if (currentValue != null && sectionName.Equals(queriedSection, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var entry in remapSection.Entries)
                    {
                        if (TryRemapSingle(sectionName, currentValue, entry.Key, entry.Value, out var updated))
                        {
                            currentValue = updated;
                            remapped = true;
                        }
                    }
                }
                parsed.RemoveSection(replaceSectionName);
            }
            return remapped;
        }

        public void ApplySectionDirectives(IniDocument parsed, IniDocument overlay, string? optionMode, out string? includeIni)
        {
            includeIni = ExtractGameModeInclude(parsed, optionMode);

            foreach (var sectionName in ObjectSections)
            {
                string replaceSectionName = "ReplaceMap" + sectionName;
                if (parsed.GetSection(replaceSectionName) is not { } remapSection) continue;
                foreach (var entry in remapSection.Entries)
                {
                    if (entry.Key.Any(c => c > 127) || entry.Value.Any(c => c > 127))
                        throw new InvalidOperationException("规则文件含无法合并的非 ASCII 对象替换配置。");
                    _replacements.Add(new ObjectReplacement(sectionName, entry.Key, entry.Value));
                    if (overlay.GetSection(sectionName) is { } existing)
                    {
                        foreach (var kv in existing.Entries.ToArray())
                        {
                            if (TryRemapSingle(sectionName, kv.Value, entry.Key, entry.Value, out var updated))
                                existing.Set(kv.Key, updated);
                        }
                    }
                }
                parsed.RemoveSection(replaceSectionName);
            }
        }

        public void WriteFingerprint(Stream bytes, Services.GameModeDefinition? definition = null,
            Models.GameOptionsCatalog? gameOptions = null)
        {
            if (_replacements.Count > 0)
            {
                using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
                writer.Write("\0ReplaceMap");
                writer.Write(_replacements.Count);
                foreach (var item in _replacements)
                {
                    writer.Write(item.Section.ToUpperInvariant());
                    writer.Write(item.FromId);
                    writer.Write(item.ToId);
                }
            }

            if (definition is { HasCoopOrSeatRestrictions: true })
            {
                using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
                writer.Write("\0CoopRules");
                writer.Write(definition.IsCoop);
                writer.Write(definition.CoopDifficultyLevel);
                writer.Write(definition.HumanPlayersOnly);
                writer.Write(definition.MultiplayerOnly);
                writer.Write(definition.ForcedCredits);
                writer.Write(definition.ForcedUnitCount);
                writer.Write(definition.NeutralHouseColor);
                writer.Write(definition.SpecialHouseColor);
                writer.Write(definition.Bases.HasValue ? (definition.Bases.Value ? (byte)2 : (byte)1) : (byte)0);
                writer.Write(definition.AllyHouses.Count);
                foreach (var h in definition.AllyHouses) { writer.Write(h.Side); writer.Write(h.Color); writer.Write(h.StartingLocation); }
                writer.Write(definition.EnemyHouses.Count);
                foreach (var h in definition.EnemyHouses) { writer.Write(h.Side); writer.Write(h.Color); writer.Write(h.StartingLocation); }
                writer.Write(definition.DisallowedHumanPlayerSides.Count);
                foreach (int s in definition.DisallowedHumanPlayerSides.OrderBy(x => x)) writer.Write(s);
                writer.Write(definition.DisallowedComputerPlayerSides.Count);
                foreach (int s in definition.DisallowedComputerPlayerSides.OrderBy(x => x)) writer.Write(s);
                writer.Write(definition.DisallowedPlayerColors.Count);
                foreach (int c in definition.DisallowedPlayerColors.OrderBy(x => x)) writer.Write(c);
            }

            if (gameOptions != null && !gameOptions.HasDefaultEngineMapping())
            {
                using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
                writer.Write("\0GameOptions");
                writer.Write(gameOptions.Sides.Count);
                foreach (var side in gameOptions.Sides)
                {
                    writer.Write(side.Id.ToUpperInvariant());
                    writer.Write(side.SideIndex);
                }
                writer.Write(gameOptions.SpectatorInternalSideIndex.HasValue);
                writer.Write(gameOptions.SpectatorInternalSideIndex.GetValueOrDefault(-1));
                writer.Write(gameOptions.RandomSelectors.Count);
                foreach (var selector in gameOptions.RandomSelectors)
                {
                    writer.Write(selector.Id);
                    writer.Write(selector.RandomSideIndices.Count);
                    foreach (int idx in selector.RandomSideIndices) writer.Write(idx);
                }
                writer.Write(gameOptions.Colors.Count);
                foreach (var color in gameOptions.Colors) writer.Write(color.Index);
            }
        }

        public byte[] ApplyObjectReplacements(byte[] source)
        {
            if (_replacements.Count == 0 || source.Length == 0) return source;

            int offset = source.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
            var text = Encoding.Latin1.GetString(source, offset, source.Length - offset);
            var output = new StringBuilder(text.Length);
            bool anyModified = false;
            string? activeObjectSection = null;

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
                    var sec = trimmed[1..close].Trim().ToString();
                    activeObjectSection = ObjectSections.FirstOrDefault(s =>
                        s.Equals(sec, StringComparison.OrdinalIgnoreCase) &&
                        _replacements.Any(r => r.Section.Equals(s, StringComparison.OrdinalIgnoreCase)));
                    output.Append(line);
                    continue;
                }

                if (activeObjectSection != null && !trimmed.StartsWith(";"))
                {
                    var withoutComment = line;
                    int semi = withoutComment.IndexOf(';');
                    if (semi >= 0) withoutComment = withoutComment[..semi];
                    int eq = withoutComment.IndexOf('=');
                    if (eq > 0)
                    {
                        string key = withoutComment[..eq].Trim().ToString();
                        string val = withoutComment[(eq + 1)..].Trim().ToString();
                        string current = val;
                        bool lineChanged = false;
                        foreach (var rule in _replacements)
                        {
                            if (!rule.Section.Equals(activeObjectSection, StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (TryRemapSingle(activeObjectSection, current, rule.FromId, rule.ToId, out var next))
                            {
                                current = next;
                                lineChanged = true;
                            }
                        }
                        if (lineChanged)
                        {
                            anyModified = true;
                            string newline = line.EndsWith("\r\n") ? "\r\n" : (line.EndsWith("\n") ? "\n" : "");
                            output.Append(key).Append('=').Append(current).Append(newline);
                            continue;
                        }
                    }
                }

                output.Append(line);
            }

            if (!anyModified) return source;
            if (offset == 0) return Encoding.Latin1.GetBytes(output.ToString());
            var body = Encoding.Latin1.GetBytes(output.ToString());
            var withBom = new byte[offset + body.Length];
            Buffer.BlockCopy(source, 0, withBom, 0, offset);
            Buffer.BlockCopy(body, 0, withBom, offset, body.Length);
            return withBom;
        }

        private static bool TryRemapSingle(string sectionName, string rawValue, string fromId, string toId, out string rewritten)
        {
            if (string.IsNullOrEmpty(fromId))
            {
                rewritten = rawValue;
                return false;
            }

            if (sectionName.Equals("Terrain", StringComparison.OrdinalIgnoreCase))
            {
                if (rawValue != fromId)
                {
                    rewritten = rawValue;
                    return false;
                }
                rewritten = toId;
                return true;
            }

            var parts = rawValue.Split(',');
            if (parts.Length < 2 || parts[1] != fromId)
            {
                rewritten = rawValue;
                return false;
            }
            rewritten = string.IsNullOrEmpty(toId)
                ? string.Empty
                : rawValue.Replace(fromId, toId, StringComparison.Ordinal);
            return true;
        }
    }
}
