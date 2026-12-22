namespace Cylearun.Core.Models;

public sealed class RaidMissionDefinition
{
    public string Id { get; init; } = string.Empty;
    public string TitleZh { get; init; } = string.Empty;
    public string TitleEn { get; init; } = string.Empty;
    public string LogoAsset { get; init; } = string.Empty;
    public string TextAsset { get; init; } = string.Empty;
    public string AccentHex { get; init; } = "#86C8D9";
    public string ModeLabel { get; init; } = "突袭[正常]";
    public string MapId { get; init; } = "围困之都";
    public int RecommendedPlayers { get; init; } = 4;
    public int MaxPlayers { get; init; } = 6;
    public string Briefing { get; init; } = string.Empty;
    public IReadOnlyList<string> Objectives { get; init; } = Array.Empty<string>();
}

public static class RaidMissionCatalog
{
    public static readonly IReadOnlyList<RaidMissionDefinition> All = new[]
    {
        new RaidMissionDefinition
        {
            Id = "old_haunt",
            TitleZh = "突袭 故地",
            TitleEn = "Raid Old Haunt",
            LogoAsset = "DifficultActivity/raid/old_haunt_logo.png",
            TextAsset = "DifficultActivity/raid/old_haunt.png",
            AccentHex = "#95B8C4",
            ModeLabel = "突袭[正常]",
            MapId = "围困之都",
            RecommendedPlayers = 3,
            MaxPlayers = 6,
            Briefing = "旧纪元防线遗址出现未知能量信标。小队需在敌军增援抵达前抢占三处能源节点，并在撤离阶段守卫核心数据中继器。",
            Objectives = new[]
            {
                "摧毁外围 3 座警戒干扰塔",
                "保护工程师小队完成遗迹核心解译",
                "在最后 5 分钟联合反击敌方首领编队"
            }
        },
        new RaidMissionDefinition
        {
            Id = "sun_temple",
            TitleZh = "突袭 太阳神殿",
            TitleEn = "Raid Sun Temple",
            LogoAsset = "DifficultActivity/raid/sum_temple_logo.png",
            TextAsset = "DifficultActivity/raid/sum_temple.png",
            AccentHex = "#A3B88C",
            ModeLabel = "突袭[困难]",
            MapId = "埃及之旅",
            RecommendedPlayers = 4,
            MaxPlayers = 6,
            Briefing = "暗夜教会与未知机械集群围绕古老的太阳神殿展开混战。利用沙漠峡谷地形协同推进，瓦解敌方聚能核心。",
            Objectives = new[]
            {
                "控制神殿东西两侧补给油井",
                "切断敌方超能传导矩阵供电",
                "击破太阳神殿守护者核心"
            }
        },
        new RaidMissionDefinition
        {
            Id = "storm",
            TitleZh = "突袭 风暴将至",
            TitleEn = "Raid Storm",
            LogoAsset = "DifficultActivity/raid/storm-logo.png",
            TextAsset = "DifficultActivity/raid/storm.png",
            AccentHex = "#39BEF1",
            ModeLabel = "突袭[炼狱]",
            MapId = "冰天雪地",
            RecommendedPlayers = 6,
            MaxPlayers = 6,
            Briefing = "高强度极端天气正在覆盖整个极地战区，敌方天启与轨道打击群随时可能介入。最高难度 6 人协同突袭行动。",
            Objectives = new[]
            {
                "在暴风雪中维持联合指挥中心电力稳定",
                "协同压制 4 座远程战略火炮阵地",
                "清除极地裂隙终极旗舰"
            }
        }
    };
}
