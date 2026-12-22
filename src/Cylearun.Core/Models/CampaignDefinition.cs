namespace Cylearun.Core.Models;

public enum CampaignCategory
{
    MainStory,
    ExpansionDlc,
    Archive,
    FanMission,
    Conquer
}

public enum CampaignDifficulty
{
    Easy = 0,
    Normal = 1,
    Hard = 2
}

public sealed class CampaignDefinition
{
    public string Id { get; init; } = string.Empty;
    public string TitleZh { get; init; } = string.Empty;
    public string TitleEn { get; init; } = string.Empty;
    public string Quote { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string ScenarioFile { get; init; } = string.Empty;
    public int CampaignId { get; init; } = 1;
    public CampaignCategory Category { get; init; }
    public string CoverAsset { get; init; } = string.Empty;
    public string Author { get; init; } = "Cylearun Studio";
    public string VersionTag { get; init; } = "v0.5.1d";
}

public static class CampaignCatalog
{
    public static readonly CampaignDefinition MainStory = new()
    {
        Id = "cy_story",
        TitleZh = "《虚幻》剧情战役",
        TitleEn = "CAMPAIGN",
        Quote = "“我记得，那场政客作秀的、令人发笑的‘审判’，并没有为犯下罪恶的人带来惩罚，只为我们的世界，带来了新的梦魇……”",
        Description = "全新编排的《虚幻》主线剧情战役。跨越旧世代危机与新纪元冲突，体验原创过场简报、动态战术目标与多阵营协同推进。",
        ScenarioFile = "CY01M01.MAP",
        CampaignId = 100,
        Category = CampaignCategory.MainStory,
        CoverAsset = "Extracted/Campaign/briefing_bg.png"
    };

    public static readonly IReadOnlyList<CampaignDefinition> ExpansionDlcs = new[]
    {
        new CampaignDefinition
        {
            Id = "dlc_ra2",
            TitleZh = "红色警戒2",
            TitleEn = "DLC  Red Alert 2",
            Quote = "“上一场世界大战我们得到了什么？”\n—— 本·卡维利",
            Description = "经典的《红色警戒2》战役重制版，更加具有挑战性和趣味性；全新的虚幻风格单位科技，体验不一样的旧日记忆。",
            ScenarioFile = "ALL01T.MAP",
            CampaignId = 1,
            Category = CampaignCategory.ExpansionDlc,
            CoverAsset = "Extracted/Campaign/dlc_ra2.png"
        },
        new CampaignDefinition
        {
            Id = "dlc_yr",
            TitleZh = "尤里的复仇",
            TitleEn = "DLC  Yuri's Revenge",
            Quote = "“时间本身，将成为我们最后的防线。”",
            Description = "重返时空裂隙之战，在心灵支配仪笼罩全球之前改写历史。支持新版 AI 战术逻辑与宽屏高分辨率过场。",
            ScenarioFile = "ALL01UMD.MAP",
            CampaignId = 2,
            Category = CampaignCategory.ExpansionDlc,
            CoverAsset = "Extracted/Campaign/dlc_yr.png"
        },
        new CampaignDefinition
        {
            Id = "dlc_bear",
            TitleZh = "巨熊怒吼",
            TitleEn = "DLC  Dire bear roar",
            Quote = "“铁幕升起之时，极北的寒风将吹遍整片大陆。”",
            Description = "聚焦东欧与极地战区的原创资料片战役，涵盖重装装甲集团冲锋、后勤补给线争夺与严寒天气战术机制。",
            ScenarioFile = "SOV01CY.MAP",
            CampaignId = 3,
            Category = CampaignCategory.ExpansionDlc,
            CoverAsset = "Extracted/Campaign/dlc_bear.png"
        },
        new CampaignDefinition
        {
            Id = "dlc_nbomb",
            TitleZh = "核弹幸存者",
            TitleEn = "DLC  N-bomb survivor",
            Quote = "“当蘑菇云散去，真正的生存战争才刚刚开始。”",
            Description = "后核战废土背景下的高难度生存与资源夺取关卡。指挥有限的残存编队在辐射地带突破封锁并重建指挥中心。",
            ScenarioFile = "NB01CY.MAP",
            CampaignId = 4,
            Category = CampaignCategory.ExpansionDlc,
            CoverAsset = "Extracted/Campaign/dlc_nbomb.png"
        }
    };

    public static readonly IReadOnlyList<CampaignDefinition> ArchiveMissions = new[]
    {
        new CampaignDefinition
        {
            Id = "arc_01",
            TitleZh = "序章：余烬黎明",
            TitleEn = "ACT I - ASHES OF DAWN",
            Description = "在边境监控站被神秘电子脉冲瘫痪前，稳住防线并掩护撤离车队进入安全区。",
            ScenarioFile = "CY01M01.MAP",
            CampaignId = 101,
            Category = CampaignCategory.Archive,
            CoverAsset = "Extracted/Campaign/custom_campaign_bg.png"
        },
        new CampaignDefinition
        {
            Id = "arc_02",
            TitleZh = "第一章：冰原裂痕",
            TitleEn = "ACT I - ARCTIC RIFT",
            Description = "深入北极冰川科研设施，夺回被回声组织劫持的原型能源核心。",
            ScenarioFile = "CY01M02.MAP",
            CampaignId = 102,
            Category = CampaignCategory.Archive,
            CoverAsset = "Extracted/Campaign/briefing_bg.png"
        },
        new CampaignDefinition
        {
            Id = "arc_03",
            TitleZh = "第二章：钢铁潮汐",
            TitleEn = "ACT II - STEEL TIDE",
            Description = "联合共和国与盟军残部，在海峡大桥防线阻击主力装甲集群。",
            ScenarioFile = "CY02M01.MAP",
            CampaignId = 103,
            Category = CampaignCategory.Archive,
            CoverAsset = "Extracted/Campaign/dlc_bear.png"
        },
        new CampaignDefinition
        {
            Id = "arc_04",
            TitleZh = "第三章：穹顶坠落",
            TitleEn = "ACT III - SKY FALL",
            Description = "在限定时间内摧毁三座轨道干扰塔，为近地舰队打开最终登陆窗口。",
            ScenarioFile = "CY03M01.MAP",
            CampaignId = 104,
            Category = CampaignCategory.Archive,
            CoverAsset = "Extracted/Campaign/dlc_yr.png"
        }
    };

    public static readonly IReadOnlyList<CampaignDefinition> FanMissions = new[]
    {
        new CampaignDefinition
        {
            Id = "fan_01",
            TitleZh = "社区精选：黎明协议",
            TitleEn = "FAN MISSION - DAWN PROTOCOL",
            Author = "Starforge Community",
            VersionTag = "v1.2",
            Description = "由玩家社区制作的高口碑多线防守任务，内置动态波次提示与隐藏支线目标。",
            ScenarioFile = "FAN_DAWN.MAP",
            CampaignId = 201,
            Category = CampaignCategory.FanMission,
            CoverAsset = "Extracted/Campaign/custom_campaign_bg.png"
        },
        new CampaignDefinition
        {
            Id = "fan_02",
            TitleZh = "社区精选：孤城夜行",
            TitleEn = "FAN MISSION - NIGHT SIEGE",
            Author = "RedAlert Workshop",
            VersionTag = "v2.0",
            Description = "潜行渗透与小队战术相结合的都市夜战地图，适合热爱微操的指挥官。",
            ScenarioFile = "FAN_NIGHT.MAP",
            CampaignId = 202,
            Category = CampaignCategory.FanMission,
            CoverAsset = "Extracted/Campaign/briefing_bg.png"
        }
    };
}
