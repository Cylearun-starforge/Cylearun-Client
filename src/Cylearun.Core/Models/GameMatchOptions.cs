namespace Cylearun.Core.Models;

public sealed record ChoiceOption<T>(T Key, string Value)
{
    public override string ToString() => Value;
}

public sealed record GameMatchOptions
{
    internal GameMatchOptions Copy() => (GameMatchOptions)MemberwiseClone();

    // Only published rule inputs participate in a room snapshot.
    public string RuleHash { get; set; } = "";
    public bool McvRedeploy { get; set; } = true;
    public bool Superweapons { get; set; }
    public bool NavalCombat { get; set; } = true;
    public bool BrutalAi { get; set; }
    public int TechLevel { get; set; } = 10;
    public bool Crate { get; set; }
    public bool FastGame { get; set; } = true;
    public bool FreeRadar { get; set; }
    public bool AllyInGame { get; set; } = true;
    public bool BuildOnAlly { get; set; } = true;
    public bool AutoRepair { get; set; }
    public bool MultiEngineer { get; set; }
    public bool WarFog { get; set; }
    public bool HideLocation { get; set; }
    public bool DayNight { get; set; }
    public bool ExtremeWeather { get; set; }

    // Dropdown selectors matching 自定义游戏.psd
    public int Credits { get; set; } = 10000;
    public int UnitCount { get; set; } = 0;
    public int Fps { get; set; } = 60; // 60=快(0), 45=较快(1), 30=正常(2)
    public string BattleTime { get; set; } = "10:00";
    public const string TraditionalMode = "标准对战[传统]";
    public string GameMode { get; set; } = TraditionalMode;

    public int ToYrGameSpeed() => Fps switch
    {
        >= 60 => 0,
        >= 45 => 1,
        _ => 2
    };

    public static readonly IReadOnlyList<int> CreditCandidates =
        new[] { 10000, 15000, 20000, 25000, 30000, 35000, 40000, 45000, 50000 };

    public static readonly IReadOnlyList<int> UnitCountCandidates =
        Enumerable.Range(0, 11).ToArray();

    public static readonly IReadOnlyList<ChoiceOption<int>> FpsCandidates = new[]
    {
        new ChoiceOption<int>(30, "正常 (30 FPS)"),
        new ChoiceOption<int>(45, "较快 (45 FPS)"),
        new ChoiceOption<int>(60, "快 (60 FPS)")
    };

    public static readonly IReadOnlyList<ChoiceOption<string>> BattleTimeCandidates = new[]
    {
        new ChoiceOption<string>("10:00", "地图默认"),
        new ChoiceOption<string>("06:00", "黎明 (06:00)"),
        new ChoiceOption<string>("12:00", "正午 (12:00)"),
        new ChoiceOption<string>("18:00", "黄昏 (18:00)"),
        new ChoiceOption<string>("00:00", "午夜 (00:00)")
    };
}
