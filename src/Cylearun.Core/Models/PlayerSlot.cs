namespace Cylearun.Core.Models;

public enum RoomReadyBlocker : byte
{
    None = 0,
    MissingMap = 1,
    MapMismatch = 2,
    RuleMismatch = 3,
    TunnelUnavailable = 4
}

public enum SlotState
{
    Human,
    Bot,
    Empty
}

public enum BotDifficulty
{
    Hard = 0,   // CnCNet Handicap: 0 = Brutal/Hard (冷酷)
    Medium = 1, // 1 = Medium (中等)
    Easy = 2    // 2 = Easy (简单)
}

public enum PlayerTeam
{
    None = 0,
    A = 1,
    B = 2,
    C = 3,
    D = 4
}

public static class YrColorPalette
{
    public sealed record ColorOption(int Index, string Name, string Hex);

    public static readonly IReadOnlyList<ColorOption> Colors = new ColorOption[]
    {
        // Cylearun Resources/GameOptions.ini [MPColors], indexed by engine color ID.
        new(0, "白色", "#EEEEEE"),
        new(1, "深红", "#AF0028"),
        new(2, "红色", "#D20000"),
        new(3, "橘色", "#FF9B00"),
        new(4, "黄色", "#E6C814"),
        new(5, "蓝色", "#0050FF"),
        new(6, "天蓝", "#00FFFF"),
        new(7, "深蓝", "#000082"),
        new(8, "绿色", "#14B400"),
        new(9, "深绿", "#006400"),
        new(10, "紫色", "#9B00FF"),
        new(11, "深紫", "#3C0082"),
        new(12, "粉色", "#DC4BDC"),
        new(13, "褐色", "#783C00")
    };

    public static readonly IReadOnlyList<ColorOption> LightConeColors = new ColorOption[]
    {
        // LightCone Resources/GameOptions.ini [MPColors], indexed by engine color ID.
        new(0, "深红", "#820A00"),
        new(1, "褐色", "#64461E"),
        new(2, "红色", "#B40000"),
        new(3, "橙色", "#FF9628"),
        new(4, "黄色", "#FFD21E"),
        new(5, "草绿", "#B4DC14"),
        new(6, "绿色", "#14B414"),
        new(7, "灰绿", "#5F7D50"),
        new(8, "天蓝", "#00FFFF"),
        new(9, "蓝色", "#0A46C3"),
        new(10, "深蓝", "#001E96"),
        new(11, "紫色", "#641EA0"),
        new(12, "深紫", "#3C1964"),
        new(13, "粉色", "#E696E6")
    };

    public static IReadOnlyList<ColorOption> Load(string gameDirectory) =>
        FactionCatalog.Load(gameDirectory).Colors;

    internal static IReadOnlyList<ColorOption> ParseColors(Ini.IniDocument? gameOptions, bool lightCone)
    {
        if (gameOptions?.GetSection("MPColors") is { } section)
        {
            var parsed = new List<ColorOption>();
            foreach (var entry in section.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Key)) continue;
                var parts = entry.Value.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length < 4 ||
                    !int.TryParse(parts[0], out int r) ||
                    !int.TryParse(parts[1], out int g) ||
                    !int.TryParse(parts[2], out int b) ||
                    !int.TryParse(parts[3], out int colorIndex))
                    continue;
                r = Math.Clamp(r, 0, 255);
                g = Math.Clamp(g, 0, 255);
                b = Math.Clamp(b, 0, 255);
                parsed.Add(new ColorOption(colorIndex, entry.Key.Trim(), $"#{r:X2}{g:X2}{b:X2}"));
            }
            if (parsed.Count > 0) return parsed;
        }
        return lightCone ? LightConeColors : Colors;
    }

    public static ColorOption Get(int index)
    {
        var found = Colors.FirstOrDefault(c => c.Index == index);
        return found ?? Colors[0];
    }
}

public static class BotCombatStyles
{
    public static readonly IReadOnlyList<string> All = new[]
    {
        "随机战斗风格",
        "闪电突袭",
        "重装推进",
        "科技压制",
        "铁壁防御"
    };
}

public sealed class PlayerSlot
{
    internal PlayerSlot Copy() => (PlayerSlot)MemberwiseClone();

    public SlotState State { get; set; } = SlotState.Empty;
    public string Username { get; set; } = "空位";
    public string Clan { get; set; } = "<无战队>";
    public string Title { get; set; } = "<称号测试>";
    public BotDifficulty Difficulty { get; set; } = BotDifficulty.Hard;
    public string BotStyle { get; set; } = "随机战斗风格";
    public string FactionId { get; set; } = "random";
    public int ColorIndex { get; set; } = 0;
    public int SpawnLocation { get; set; } = 0; // 0 = Random, 1..8 = fixed waypoint
    public PlayerTeam Team { get; set; } = PlayerTeam.None;
    public bool IsLocalPlayer { get; set; }
    public bool IsReady { get; set; }
    public RoomReadyBlocker ReadyBlocker { get; set; }
    public string RemoteIp { get; set; } = "0.0.0.0";
    public int RemotePort { get; set; }
    public uint V3TunnelPlayerId { get; set; }
    public bool IsHost { get; set; }
    public int PingMs { get; set; } = 12;

    public string DisplayName => State switch
    {
        SlotState.Human => string.IsNullOrWhiteSpace(Username) ? "指挥官" : Username,
        SlotState.Bot => Difficulty switch
        {
            BotDifficulty.Easy => "简单的电脑",
            BotDifficulty.Medium => "中等的电脑",
            _ => "冷酷的电脑"
        },
        _ => "空位"
    };

    public string ColorHex => YrColorPalette.Get(ColorIndex).Hex;

    public string TeamLetter => Team switch
    {
        PlayerTeam.A => "A",
        PlayerTeam.B => "B",
        PlayerTeam.C => "C",
        PlayerTeam.D => "D",
        _ => string.Empty
    };
}
