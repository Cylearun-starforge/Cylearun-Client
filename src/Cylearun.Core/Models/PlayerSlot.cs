namespace Cylearun.Core.Models;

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
        new(0, "耀金", "#E6C82E"),
        new(1, "赤红", "#E03C3C"),
        new(2, "天蓝", "#2E78E6"),
        new(3, "翠绿", "#2EC866"),
        new(4, "烈橙", "#F08C24"),
        new(5, "青色", "#00B8D4"),
        new(6, "紫罗兰", "#9C42E6"),
        new(7, "樱粉", "#F06292")
    };

    public static ColorOption Get(int index)
    {
        if (index < 0 || index >= Colors.Count) return Colors[0];
        return Colors[index];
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
