using Cylearun.Core.Ini;

namespace Cylearun.Core.Services;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4
}

public readonly record struct HotkeyChord(int VirtualKey, HotkeyModifiers Modifiers = HotkeyModifiers.None)
{
    public static readonly HotkeyChord None = new(0, HotkeyModifiers.None);
    public bool IsEmpty => VirtualKey <= 0;
    public int EncodedValue => IsEmpty ? 0 : (((int)Modifiers & 0x07) << 8) | (VirtualKey & 0xFF);

    public static HotkeyChord FromEncoded(int encoded) =>
        encoded <= 0 ? None : new(encoded & 0xFF, (HotkeyModifiers)((encoded >> 8) & 0x07));

    public string DisplayText
    {
        get
        {
            if (IsEmpty) return "未绑定";
            var parts = new List<string>(4);
            if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("SHIFT");
            if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("CTRL");
            if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("ALT");
            parts.Add(FormatVirtualKey(VirtualKey & 0xFF));
            return string.Join("+", parts);
        }
    }

    public override string ToString() => DisplayText;

    private static string FormatVirtualKey(int vk)
    {
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x60 and <= 0x69) return $"NumPad{vk - 0x60}";
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x6F}";

        return vk switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0C => "NumPad5 (NumLock off)",
            0x0D => "Enter",
            0x10 => "Shift",
            0x11 => "Ctrl",
            0x12 => "Alt",
            0x13 => "Pause",
            0x14 => "CapsLock",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2C => "PrintScreen",
            0x2D => "Insert",
            0x2E => "Delete",
            0x6A => "NumPad *",
            0x6B => "NumPad +",
            0x6D => "NumPad -",
            0x6E => "NumPad .",
            0x6F => "NumPad /",
            0x90 => "NumLock",
            0x91 => "ScrollLock",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => $"Key({vk})"
        };
    }
}

public sealed class HotkeyBindingItem
{
    public string IniName { get; init; } = string.Empty;
    public string UIName { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public HotkeyChord DefaultHotkey { get; init; }
    public HotkeyChord CurrentHotkey { get; set; }
    public bool IsModifiedFromDefault => CurrentHotkey != DefaultHotkey;
}

public sealed record HotkeyConflict(string IniName, string UIName, HotkeyChord Chord, bool IsUnknownKey = false);

public sealed record HotkeyAssignOutcome(
    bool Assigned,
    string WarningMessage,
    IReadOnlyList<HotkeyConflict> Conflicts,
    bool CanReplace = false);

public sealed class KeyboardBindingsSession
{
    private readonly string _gameRoot;
    private readonly string _relativeKeyboardIniPath;
    private readonly string _hotkeySectionName;
    private readonly Dictionary<string, int> _unknownKeys;

    public string KeyboardIniPath { get; }
    public bool HasBackingFile => !string.IsNullOrWhiteSpace(_gameRoot);
    public IReadOnlyList<string> Categories { get; }
    public IReadOnlyList<HotkeyBindingItem> Bindings { get; }

    internal KeyboardBindingsSession(
        string gameRoot,
        string relativeKeyboardIniPath,
        string keyboardIniPath,
        string hotkeySectionName,
        IReadOnlyList<string> categories,
        IReadOnlyList<HotkeyBindingItem> bindings,
        Dictionary<string, int> unknownKeys)
    {
        _gameRoot = gameRoot;
        _relativeKeyboardIniPath = relativeKeyboardIniPath;
        KeyboardIniPath = keyboardIniPath;
        _hotkeySectionName = hotkeySectionName;
        Categories = categories;
        Bindings = bindings;
        _unknownKeys = unknownKeys;
    }

    public IReadOnlyList<HotkeyConflict> FindConflicts(string targetIniName, HotkeyChord chord)
    {
        if (chord.IsEmpty)
            return Array.Empty<HotkeyConflict>();

        var conflicts = new List<HotkeyConflict>();
        foreach (var item in Bindings)
        {
            if (item.IniName.Equals(targetIniName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (item.CurrentHotkey == chord)
                conflicts.Add(new HotkeyConflict(item.IniName, item.UIName, chord, IsUnknownKey: false));
        }

        foreach (var kv in _unknownKeys)
        {
            if (kv.Key.Equals(targetIniName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (HotkeyChord.FromEncoded(kv.Value) == chord)
                conflicts.Add(new HotkeyConflict(kv.Key, $"扩展热键 ({kv.Key})", chord, IsUnknownKey: true));
        }

        return conflicts;
    }

    public HotkeyAssignOutcome TryAssign(string targetIniName, HotkeyChord chord, bool replaceConflicts = false)
    {
        var target = GetTarget(targetIniName);
        if (chord.IsEmpty)
        {
            target.CurrentHotkey = HotkeyChord.None;
            return new HotkeyAssignOutcome(true, string.Empty, Array.Empty<HotkeyConflict>());
        }

        var conflicts = FindConflicts(targetIniName, chord);
        var unknownConflicts = conflicts.Where(c => c.IsUnknownKey).ToList();
        if (unknownConflicts.Count > 0)
        {
            string reservedNames = string.Join("、", unknownConflicts.Select(c => c.IniName));
            string reservedWarning = $"按键不可用：「{chord.DisplayText}」已被未知扩展热键（{reservedNames}）占用，为保护原有扩展配置无法覆盖，请改用其他按键。";
            return new HotkeyAssignOutcome(false, reservedWarning, conflicts, CanReplace: false);
        }

        if (conflicts.Count > 0 && !replaceConflicts)
        {
            string names = string.Join("、", conflicts.Select(c => c.UIName));
            string warning = $"按键冲突：「{chord.DisplayText}」当前已分配给「{names}」，确认替换将解除原命令绑定。";
            return new HotkeyAssignOutcome(false, warning, conflicts, CanReplace: true);
        }

        if (conflicts.Count > 0)
        {
            foreach (var conflict in conflicts)
            {
                var other = Bindings.FirstOrDefault(b => b.IniName.Equals(conflict.IniName, StringComparison.OrdinalIgnoreCase));
                if (other != null) other.CurrentHotkey = HotkeyChord.None;
            }
        }

        target.CurrentHotkey = chord;
        return new HotkeyAssignOutcome(true, string.Empty, conflicts, CanReplace: false);
    }

    public void Unbind(string targetIniName) => GetTarget(targetIniName).CurrentHotkey = HotkeyChord.None;

    public void ResetCommand(string targetIniName)
    {
        var target = GetTarget(targetIniName);
        if (!target.DefaultHotkey.IsEmpty && IsReservedByUnknownKey(target.DefaultHotkey))
        {
            target.CurrentHotkey = HotkeyChord.None;
            return;
        }

        target.CurrentHotkey = target.DefaultHotkey;
        if (!target.DefaultHotkey.IsEmpty)
        {
            foreach (var other in Bindings)
            {
                if (!ReferenceEquals(other, target) && other.CurrentHotkey == target.DefaultHotkey)
                    other.CurrentHotkey = HotkeyChord.None;
            }
        }
    }

    public void ResetAllToDefaults()
    {
        foreach (var item in Bindings)
        {
            item.CurrentHotkey = !item.DefaultHotkey.IsEmpty && IsReservedByUnknownKey(item.DefaultHotkey)
                ? HotkeyChord.None
                : item.DefaultHotkey;
        }
    }

    public string ValidateSaveTarget()
    {
        string target = GamePathGuard.ResolveSafeChildPath(_gameRoot, _relativeKeyboardIniPath);
        RendererService.EnsureWritableTargetIfPresent(target);
        return target;
    }

    public void Save()
    {
        if (!HasBackingFile)
            return;

        // Re-validate root ancestry and relative target path on every save to block post-load symlink/junction swaps.
        string verifiedPath = ValidateSaveTarget();
        var doc = File.Exists(verifiedPath) ? IniDocument.LoadFile(verifiedPath) : new IniDocument();
        var section = doc.GetOrAddSection(_hotkeySectionName);

        foreach (var item in Bindings)
        {
            if (item.CurrentHotkey.IsEmpty && item.DefaultHotkey.IsEmpty && !section.ContainsKey(item.IniName))
                continue;
            section.Set(item.IniName, item.CurrentHotkey.EncodedValue.ToString());
        }

        doc.SaveFile(verifiedPath);
    }

    private bool IsReservedByUnknownKey(HotkeyChord chord) =>
        !chord.IsEmpty && _unknownKeys.Values.Any(v => HotkeyChord.FromEncoded(v) == chord);

    private HotkeyBindingItem GetTarget(string iniName) =>
        Bindings.FirstOrDefault(b => b.IniName.Equals(iniName, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"未找到快捷键项：{iniName}");
}

public sealed class KeyboardBindingsService
{
    private sealed record CommandSpec(string IniName, string UIName, string Category, string Description, int DefaultEncoded);

    public KeyboardBindingsSession CreatePreviewSession()
    {
        var bindings = BuiltInCatalog.Select(spec =>
        {
            var chord = HotkeyChord.FromEncoded(spec.DefaultEncoded);
            return new HotkeyBindingItem
            {
                IniName = spec.IniName,
                UIName = spec.UIName,
                Category = spec.Category,
                Description = spec.Description,
                DefaultHotkey = chord,
                CurrentHotkey = chord
            };
        }).ToList();

        var categories = bindings.Select(b => b.Category).Distinct(StringComparer.Ordinal).ToArray();
        return new KeyboardBindingsSession(string.Empty, string.Empty, string.Empty, "Hotkey", categories, bindings,
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
    }

    public KeyboardBindingsSession Load(string gameDirectory)
    {
        string cleanRoot = GamePathGuard.EnsureCleanDirectoryAncestry(gameDirectory);
        var (keyboardFileName, hotkeySectionName) = ReadKeyboardIniConfig(cleanRoot);
        string keyboardIniPath = GamePathGuard.ResolveSafeChildPath(cleanRoot, keyboardFileName);

        var specs = LoadCommandCatalog(cleanRoot);
        var doc = File.Exists(keyboardIniPath) ? IniDocument.LoadFile(keyboardIniPath) : new IniDocument();
        var hotkeySection = doc.GetSection(hotkeySectionName);

        var assigned = new HashSet<HotkeyChord>();
        var knownSet = new HashSet<string>(specs.Select(s => s.IniName), StringComparer.OrdinalIgnoreCase);
        var unknownKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (hotkeySection != null)
        {
            foreach (var kv in hotkeySection.Entries)
            {
                if (!knownSet.Contains(kv.Key) && int.TryParse(kv.Value.Trim(), out int encoded) && encoded > 0)
                {
                    unknownKeys[kv.Key] = encoded;
                    assigned.Add(HotkeyChord.FromEncoded(encoded));
                }
            }
        }

        // Two-pass load matching upstream HotkeyConfigurationWindow:
        // Pass 1 reserves all explicit INI assignments so an earlier command's default cannot clobber a later explicit key.
        var bindings = new List<HotkeyBindingItem>(specs.Count);
        var hasExplicitEntry = new bool[specs.Count];
        for (int i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            var defaultChord = HotkeyChord.FromEncoded(spec.DefaultEncoded);
            HotkeyChord current = HotkeyChord.None;

            if (hotkeySection != null && hotkeySection.TryGet(spec.IniName, out string rawVal) &&
                int.TryParse(rawVal.Trim(), out int parsedVal))
            {
                hasExplicitEntry[i] = true;
                var candidate = HotkeyChord.FromEncoded(parsedVal);
                current = !candidate.IsEmpty && !assigned.Add(candidate) ? HotkeyChord.None : candidate;
            }

            bindings.Add(new HotkeyBindingItem
            {
                IniName = spec.IniName,
                UIName = spec.UIName,
                Category = spec.Category,
                Description = spec.Description,
                DefaultHotkey = defaultChord,
                CurrentHotkey = current
            });
        }

        // Pass 2 assigns non-conflicting defaults only for commands omitted from KeyboardMD.ini.
        for (int i = 0; i < specs.Count; i++)
        {
            if (hasExplicitEntry[i]) continue;
            var def = bindings[i].DefaultHotkey;
            if (!def.IsEmpty && assigned.Add(def))
                bindings[i].CurrentHotkey = def;
        }

        var categories = bindings.Select(b => b.Category).Distinct(StringComparer.Ordinal).ToArray();
        return new KeyboardBindingsSession(cleanRoot, keyboardFileName, keyboardIniPath, hotkeySectionName,
            categories, bindings, unknownKeys);
    }

    private static (string FileName, string SectionName) ReadKeyboardIniConfig(string cleanRoot)
    {
        string defsRel = "Resources/ClientDefinitions.ini";
        string defsCandidate = Path.Combine(cleanRoot, "Resources", "ClientDefinitions.ini");
        if (!File.Exists(defsCandidate))
            return ("KeyboardMD.ini", "Hotkey");

        string defsFull = GamePathGuard.ResolveSafeChildPath(cleanRoot, defsRel);
        var defs = IniDocument.LoadFile(defsFull);
        string file = defs.GetValue("Settings", "KeyboardINI", "KeyboardMD.ini").Trim();
        if (string.IsNullOrEmpty(file)) file = "KeyboardMD.ini";
        string section = defs.GetValue("Settings", "KeyboardHotkeySection", "Hotkey").Trim();
        if (string.IsNullOrEmpty(section)) section = "Hotkey";
        return (file, section);
    }

    private static IReadOnlyList<CommandSpec> LoadCommandCatalog(string cleanRoot)
    {
        string customCommandsCandidate = Path.Combine(cleanRoot, "Resources", "KeyboardCommands.ini");
        if (File.Exists(customCommandsCandidate))
        {
            string full = GamePathGuard.ResolveSafeChildPath(cleanRoot, "Resources/KeyboardCommands.ini");
            var doc = IniDocument.LoadFile(full);
            var parsed = new List<CommandSpec>();
            foreach (var sec in doc.Sections)
            {
                string uiName = BuiltInTranslations.TryGetValue(sec.Name, out var zh)
                    ? zh.UIName
                    : sec.Get("UIName", sec.Name);
                string rawCat = sec.Get("Category", "其他");
                string cat = TranslateCategory(rawCat);
                string desc = BuiltInTranslations.TryGetValue(sec.Name, out var zhDesc)
                    ? zhDesc.Description
                    : sec.Get("Description", uiName);
                int defKey = int.TryParse(sec.Get("DefaultKey", "0"), out int k) ? k : 0;
                parsed.Add(new CommandSpec(sec.Name, uiName, cat, desc, defKey));
            }

            if (parsed.Count > 0)
                return parsed;
        }

        return BuiltInCatalog;
    }

    private static string TranslateCategory(string category) => category.Trim() switch
    {
        "Interface" => "界面与视角",
        "Control" => "单位操控",
        "Selection" => "目标选定",
        "Team" => "编队管理",
        "Taunts" => "战术嘲讽",
        "Debug" or "Phobos" => "辅助与调试",
        var other => other
    };

    private static readonly IReadOnlyList<CommandSpec> BuiltInCatalog = BuildDefaultCatalog();

    private static readonly Dictionary<string, (string UIName, string Description)> BuiltInTranslations =
        BuiltInCatalog.ToDictionary(c => c.IniName, c => (c.UIName, c.Description), StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<CommandSpec> BuildDefaultCatalog()
    {
        var list = new List<CommandSpec>
        {
            // 1. 界面与视角
            new("Options", "游戏菜单", "界面与视角", "打开局内选项与暂停菜单。", 27),
            new("StructureTab", "主建筑栏", "界面与视角", "切换到侧边栏基础建筑页签。", 81),
            new("DefenseTab", "防御支援栏", "界面与视角", "切换到侧边栏防御与超级武器页签。", 87),
            new("InfantryTab", "步兵制造栏", "界面与视角", "切换到侧边栏步兵生产页签。", 69),
            new("UnitTab", "载具机甲栏", "界面与视角", "切换到侧边栏装甲、战机与舰艇页签。", 82),
            new("ToggleRepair", "维修模式", "界面与视角", "切换建筑维修扳手光标。", 75),
            new("ToggleSell", "变卖模式", "界面与视角", "切换己方建筑变卖光标。", 76),
            new("TogglePower", "断电模式", "界面与视角", "切换单体建筑供电开关（Phobos/Ares）。", 97),
            new("PlanningMode", "路径点规划", "界面与视角", "按住或切换连续路径点规划模式。", 90),
            new("CenterBase", "镜头回主基地", "界面与视角", "将镜头定位到己方建造场或基地中心。", 72),
            new("CenterView", "聚焦所选部队", "界面与视角", "将战场镜头居中到当前选中的单位。", 12),
            new("CenterOnRadarEvent", "跳转雷达事件", "界面与视角", "将镜头跳转到最近一次雷达警报位置。", 32),
            new("Follow", "镜头跟随", "界面与视角", "令镜头持续跟随当前选中的目标移动。", 70),
            new("PlaceBeacon", "放置战术信标", "界面与视角", "在战场上放置联机队友可见的信标提示。", 66),
            new("Delete", "删除战术信标", "界面与视角", "移除选中的战场战术信标。", 110),
            new("PageUser", "局内私聊/寻呼", "界面与视角", "向指定联机玩家发送局内消息。", 85),
            new("SidebarUp", "侧边栏上滚", "界面与视角", "向上滚动侧边栏建造图标列表。", 104),
            new("SidebarDown", "侧边栏下滚", "界面与视角", "向下滚动侧边栏建造图标列表。", 98),
            new("ScreenCapture", "战场截图", "界面与视角", "截取当前游戏画面并保存到游戏根目录。", 339),
            new("View1", "跳转镜头书签 1", "界面与视角", "跳转到已保存的 1 号战场视角书签。", 112),
            new("View2", "跳转镜头书签 2", "界面与视角", "跳转到已保存的 2 号战场视角书签。", 113),
            new("View3", "跳转镜头书签 3", "界面与视角", "跳转到已保存的 3 号战场视角书签。", 114),
            new("View4", "跳转镜头书签 4", "界面与视角", "跳转到已保存的 4 号战场视角书签。", 115),
            new("SetView1", "记录镜头书签 1", "界面与视角", "将当前视野位置记录为 1 号视角书签。", 624),
            new("SetView2", "记录镜头书签 2", "界面与视角", "将当前视野位置记录为 2 号视角书签。", 625),
            new("SetView3", "记录镜头书签 3", "界面与视角", "将当前视野位置记录为 3 号视角书签。", 626),
            new("SetView4", "记录镜头书签 4", "界面与视角", "将当前视野位置记录为 4 号视角书签。", 627),

            // 2. 单位操控
            new("DeployObject", "部署 / 展开", "单位操控", "令基地车或可部署单位执行展开/变形指令。", 68),
            new("StopObject", "停止行动", "单位操控", "立即中止所选单位的移动与攻击指令。", 83),
            new("GuardObject", "警戒巡守", "单位操控", "令所选单位警戒周边区域并自动迎击敌军。", 71),
            new("ScatterObject", "紧急散开", "单位操控", "令所选单位向四周分散规避范围伤害。", 88),
            new("ToggleAlliance", "结盟 / 解盟", "单位操控", "与选中目标所属阵营建立或解除同盟关系。", 65),
            new("AllToCheer", "步兵欢呼", "单位操控", "令己方步兵单位播放欢呼动作。", 67),

            // 3. 目标选定
            new("TypeSelect", "全选同类单位", "目标选定", "选中屏幕或全图同类型的己方作战单位。", 84),
            new("CombatantSelect", "全选作战部队", "目标选定", "选中屏幕内的所有主力战斗单位。", 80),
            new("VeterancyNav", "按星级筛选单位", "目标选定", "在选中部队中按老兵/精英等级循环筛选。", 89),
            new("HealthNav", "按生命值筛选单位", "目标选定", "在选中部队中按当前生命值比例筛选。", 0),
            new("NextObject", "切换下一个单位", "目标选定", "依次切换到下一个己方单位。", 78),
            new("PreviousObject", "切换上一个单位", "目标选定", "依次切换到上一个己方单位。", 77)
        };

        // 4. 编队管理 (1..10)
        for (int i = 1; i <= 10; i++)
        {
            int digitVk = i == 10 ? 48 : 48 + i;
            list.Add(new CommandSpec($"TeamSelect_{i}", $"选定编队 {i % 10}", "编队管理", $"选中 {i % 10} 号战术编队。", digitVk));
        }
        for (int i = 1; i <= 10; i++)
        {
            int digitVk = i == 10 ? 48 : 48 + i;
            list.Add(new CommandSpec($"TeamCreate_{i}", $"创建编队 {i % 10}", "编队管理", $"将当前所选单位设为 {i % 10} 号编队。", (2 << 8) | digitVk));
        }
        for (int i = 1; i <= 10; i++)
        {
            int digitVk = i == 10 ? 48 : 48 + i;
            list.Add(new CommandSpec($"TeamAddSelect_{i}", $"加选编队 {i % 10}", "编队管理", $"将 {i % 10} 号编队并入当前选择。", (1 << 8) | digitVk));
        }
        for (int i = 1; i <= 10; i++)
        {
            int digitVk = i == 10 ? 48 : 48 + i;
            list.Add(new CommandSpec($"TeamCenter_{i}", $"居中编队 {i % 10}", "编队管理", $"将战场镜头定位到 {i % 10} 号编队。", (4 << 8) | digitVk));
        }

        // 5. 战术嘲讽 (1..8)
        for (int i = 1; i <= 8; i++)
        {
            list.Add(new CommandSpec($"Taunt_{i}", $"嘲讽语音 {i}", "战术嘲讽", $"播放第 {i} 条阵营嘲讽语音。", 115 + i));
        }

        // 6. 辅助与调试 (LC / Phobos / Ares)
        list.Add(new CommandSpec("Display Damage Numbers", "显示伤害数字", "辅助与调试", "切换光锥/Phobos 实时伤害跳字显示。", 100));
        list.Add(new CommandSpec("FPSCounter", "显示帧率计数", "辅助与调试", "在局内叠加显示实时帧率计数器。", 101));
        list.Add(new CommandSpec("Dump ObjectInfo", "导出选中对象信息", "辅助与调试", "将当前鼠标悬停或选中对象状态写入调试日志。", 103));
        list.Add(new CommandSpec("DumpTypes", "导出规则类型表", "辅助与调试", "将当前已加载的规则类型清单输出至调试日志。", 105));

        return list;
    }
}
