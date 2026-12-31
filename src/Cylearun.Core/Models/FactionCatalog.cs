using Cylearun.Core.Ini;
using Cylearun.Core.Services;

namespace Cylearun.Core.Models;

public enum FactionEra
{
    Special,
    Bygone,
    Future
}

public sealed class FactionTrait
{
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string IconKey { get; init; } = "default";
}

public sealed class FactionDefinition
{
    public string Id { get; init; } = string.Empty;
    public string NameZh { get; init; } = string.Empty;
    public string NameEn { get; init; } = string.Empty;
    public int SideIndex { get; init; }
    public FactionEra Era { get; init; }
    public string AccentHex { get; init; } = "#39BEF1";
    public string PortraitAsset { get; init; } = string.Empty;
    public string CardAsset { get; init; } = string.Empty;
    public string Lore { get; init; } = string.Empty;
    public IReadOnlyList<FactionTrait> Traits { get; init; } = Array.Empty<FactionTrait>();
    public IReadOnlyList<int> RandomSideIndices { get; init; } = Array.Empty<int>();
    public int CatalogIndex { get; init; } = -1;
}

public sealed class GameOptionsCatalog
{
    public bool IsLightCone { get; init; }
    public IReadOnlyList<FactionDefinition> Sides { get; init; } = Array.Empty<FactionDefinition>();
    public IReadOnlyList<FactionDefinition> BygoneFactions { get; init; } = Array.Empty<FactionDefinition>();
    public IReadOnlyList<FactionDefinition> FutureFactions { get; init; } = Array.Empty<FactionDefinition>();
    public IReadOnlyList<FactionDefinition> RandomSelectors { get; init; } = Array.Empty<FactionDefinition>();
    public IReadOnlyList<YrColorPalette.ColorOption> Colors { get; init; } = YrColorPalette.Colors;
    public FactionDefinition Random { get; init; } = FactionCatalog.Random;
    public FactionDefinition Observer { get; init; } = FactionCatalog.Observer;
    public int? SpectatorInternalSideIndex { get; init; }

    public IReadOnlyList<YrColorPalette.ColorOption> GetAllowedColors(GameModeDefinition? mode)
    {
        if (mode == null || mode.DisallowedPlayerColors.Count == 0)
            return Colors;

        var disallowedIndices = new HashSet<int>();
        foreach (int pos in mode.DisallowedPlayerColors)
        {
            if (pos >= 0 && pos < Colors.Count)
                disallowedIndices.Add(Colors[pos].Index);
        }

        if (disallowedIndices.Count == 0)
            return Colors;

        return Colors.Where(c => !disallowedIndices.Contains(c.Index)).ToArray();
    }

    public int[] GetAllowedColorIndices(GameModeDefinition? mode) =>
        GetAllowedColors(mode).Select(c => c.Index).Distinct().ToArray();

    internal FactionDefinition? FindSideOrSelector(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return Sides.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? RandomSelectors.FirstOrDefault(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? Sides.FirstOrDefault(s => s.NameZh.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? RandomSelectors.FirstOrDefault(s => s.NameZh.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    public FactionDefinition GetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Equals("random", StringComparison.OrdinalIgnoreCase))
            return Random;
        if (id.Equals("observer", StringComparison.OrdinalIgnoreCase))
            return Observer;
        return FindSideOrSelector(id) ?? FactionCatalog.GetById(id);
    }

    public bool SupportsSide(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) ||
            id.Equals("random", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("observer", StringComparison.OrdinalIgnoreCase))
            return true;
        return FindSideOrSelector(id) != null;
    }

    public bool TryResolveChoice(
        string? id,
        IReadOnlyCollection<int>? disallowedSideIndices,
        bool allowObserver,
        bool requireMultipleForRandom,
        out FactionDefinition? resolved)
    {
        resolved = null;
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (id.Equals("observer", StringComparison.OrdinalIgnoreCase))
        {
            if (!allowObserver) return false;
            resolved = Observer;
            return true;
        }
        int bannedCount = disallowedSideIndices == null ? 0 : Sides.Count(s => disallowedSideIndices.Contains(s.CatalogIndex));
        int allowedCount = Sides.Count - bannedCount;
        if (allowedCount <= 0) return false;
        if (id.Equals("random", StringComparison.OrdinalIgnoreCase))
        {
            if (requireMultipleForRandom && allowedCount <= 1) return false;
            resolved = Random;
            return true;
        }
        var found = FindSideOrSelector(id);
        if (found == null) return false;
        if (found.RandomSideIndices.Count > 0)
        {
            int disabled = disallowedSideIndices == null ? 0 : found.RandomSideIndices.Count(disallowedSideIndices.Contains);
            if (disabled >= found.RandomSideIndices.Count - 1) return false;
        }
        else if (disallowedSideIndices != null && disallowedSideIndices.Contains(found.CatalogIndex))
        {
            return false;
        }
        resolved = found;
        return true;
    }

    internal bool TryEncodeOrdinal(string factionId, out int ordinal)
    {
        var found = FindSideOrSelector(factionId);
        if (found != null)
        {
            if (found.CatalogIndex >= 0 && found.CatalogIndex < Sides.Count)
            {
                ordinal = found.CatalogIndex;
                return true;
            }
            for (int i = 0; i < RandomSelectors.Count; i++)
            {
                if (RandomSelectors[i].Id.Equals(found.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ordinal = -(i + 1);
                    return true;
                }
            }
        }
        ordinal = 0;
        return false;
    }

    internal string DecodeOrdinal(int ordinal)
    {
        if (ordinal >= 0)
            return ordinal < Sides.Count ? Sides[ordinal].Id : "random";
        int selIdx = -ordinal - 1;
        return selIdx >= 0 && selIdx < RandomSelectors.Count ? RandomSelectors[selIdx].Id : "random";
    }

    internal bool HasDefaultEngineMapping()
    {
        var baseline = FactionCatalog.Load((IniDocument?)null, IsLightCone);
        if (RandomSelectors.Count != 0) return false;
        if (SpectatorInternalSideIndex != baseline.SpectatorInternalSideIndex) return false;
        if (Sides.Count != baseline.Sides.Count) return false;
        for (int i = 0; i < Sides.Count; i++)
        {
            if (!Sides[i].Id.Equals(baseline.Sides[i].Id, StringComparison.OrdinalIgnoreCase) ||
                Sides[i].SideIndex != baseline.Sides[i].SideIndex)
                return false;
        }
        if (Colors.Count != baseline.Colors.Count) return false;
        for (int i = 0; i < Colors.Count; i++)
        {
            if (Colors[i].Index != baseline.Colors[i].Index)
                return false;
        }
        return true;
    }
}

public static class FactionCatalog
{
    // SideIndex follows Cylearun GameOptions.ini [General], independently of the card order.
    public static readonly FactionDefinition Random = new()
    {
        Id = "random",
        NameZh = "随机",
        NameEn = "RANDOM",
        SideIndex = -1,
        Era = FactionEra.Special,
        AccentHex = "#86C8D9",
        PortraitAsset = "Game/side_random.png",
        CardAsset = "Game/side_random.png",
        Lore = "由指挥中心战术随机数生成器决定所属阵营。在战局开始前隐藏具体科技路线，为遭遇战与联机对抗带来更高的战术不确定性。",
        Traits = new[]
        {
            new FactionTrait { Name = "未知部署", Description = "开局随机指派旧世代或新世代中的任一可玩阵营。", IconKey = "random" },
            new FactionTrait { Name = "全系适配", Description = "根据随机结果继承对应阵营的全部科技树、英雄单位与超级武器。", IconKey = "tech" }
        }
    };

    public static readonly FactionDefinition Observer = new()
    {
        Id = "observer",
        NameZh = "观察者",
        NameEn = "OBSERVER",
        SideIndex = 14,
        Era = FactionEra.Special,
        AccentHex = "#A0B8C8",
        PortraitAsset = "Game/side_random.png",
        CardAsset = "Game/side_random.png",
        Lore = "以轨道卫星视角进入战区，不部署任何基地或战斗单位，享有全图无迷雾视野，适用于赛事解说、录像复盘与战术观察。",
        Traits = new[]
        {
            new FactionTrait { Name = "全域雷达", Description = "全程开放全图战争迷雾与所有玩家经济/部队状态。", IconKey = "radar" },
            new FactionTrait { Name = "中立观战", Description = "不计入胜负判定，不影响双方结盟结构。", IconKey = "eye" }
        }
    };

    public static readonly IReadOnlyList<FactionDefinition> BygoneFactions = new[]
    {
        new FactionDefinition
        {
            Id = "allied",
            NameZh = "盟军",
            NameEn = "ALLIED FORCES",
            SideIndex = 1,
            Era = FactionEra.Bygone,
            AccentHex = "#39BEF1",
            PortraitAsset = "Game/sides/allied.png",
            CardAsset = "Game/side_allied.png",
            Lore = "依托超时空传送与光棱折射科技建立的跨大西洋防务同盟。擅长高机动精准打击、空中优势压制与信息战协同，在开阔地形具备极强的战场统治力。",
            Traits = new[]
            {
                new FactionTrait { Name = "光棱网络", Description = "光棱塔之间可形成能量折射链，显著提高阵地防御纵深。", IconKey = "prism" },
                new FactionTrait { Name = "超时空机动", Description = "超时空军团与传送器可绕过防线，直接打击敌方经济命脉。", IconKey = "chrono" },
                new FactionTrait { Name = "空军优势", Description = "入侵者战机与黑鹰战机具备高速突击与精确拆迁能力。", IconKey = "air" },
                new FactionTrait { Name = "卫星通讯", Description = "间谍卫星快速解锁全图实时视野与敌军动向监测。", IconKey = "sat" },
                new FactionTrait { Name = "幻影伪装", Description = "幻影坦克可伪装为环境树木，在森林伏击中发挥奇效。", IconKey = "mirage" },
                new FactionTrait { Name = "冷冻支援", Description = "特种工程与机动维修车可维持前线装甲集群持续作战。", IconKey = "repair" },
                new FactionTrait { Name = "情报渗透", Description = "伪装间谍可窃取资金、断电或提升己方兵营/重工新兵等级。", IconKey = "spy" },
                new FactionTrait { Name = "闪电风暴", Description = "天气控制器召唤高能风暴，摧毁大范围电力与集群单位。", IconKey = "storm" }
            }
        },
        new FactionDefinition
        {
            Id = "soviet",
            NameZh = "苏联",
            NameEn = "SOVIET UNION",
            SideIndex = 3,
            Era = FactionEra.Bygone,
            AccentHex = "#E8563A",
            PortraitAsset = "Game/sides/soviet.png",
            CardAsset = "Game/side_random.png",
            Lore = "崇尚钢铁洪流与高压电磁工程的重装阵营。拥有厚重装甲的天启坦克、威力惊人的磁暴线圈以及基洛夫空艇，正面推进如山岳般难以阻挡。",
            Traits = new[]
            {
                new FactionTrait { Name = "重装铁甲", Description = "犀牛坦克与天启坦克在正面装甲对抗中拥有极高性价比。", IconKey = "armor" },
                new FactionTrait { Name = "磁暴科技", Description = "磁暴步兵可为磁暴线圈充能，大幅提升电弧威力与射程。", IconKey = "tesla" },
                new FactionTrait { Name = "工业扩容", Description = "工业工厂建成后降低所有装甲与舰船单位造价。", IconKey = "factory" },
                new FactionTrait { Name = "基洛夫打击", Description = "重型装甲飞艇具备毁灭性的高爆地毯式轰炸能力。", IconKey = "airship" },
                new FactionTrait { Name = "铁幕防护", Description = "短时间内使集群装甲单位免疫一切常规武器伤害。", IconKey = "iron" },
                new FactionTrait { Name = "核能威慑", Description = "核弹发射井与核电系统兼顾高额电力供应与战略震慑。", IconKey = "nuke" },
                new FactionTrait { Name = "武装采矿", Description = "武装采矿车配备防步兵机枪，有效抵御前期骚扰。", IconKey = "miner" },
                new FactionTrait { Name = "辐射清场", Description = "辐射工兵可展开放射性污染区，快速瓦解轻甲与步兵推进。", IconKey = "rad" }
            }
        },
        new FactionDefinition
        {
            Id = "yuri",
            NameZh = "尤里",
            NameEn = "YURI",
            SideIndex = 5,
            Era = FactionEra.Bygone,
            AccentHex = "#B366FF",
            PortraitAsset = "Game/sides/yuri.png",
            CardAsset = "Game/side_random.png",
            Lore = "由心灵控制大师尤里创建的隐秘科技集团。不依赖传统重火炮，而是通过精神支配、基因突变与浮空飞碟打乱对手阵型，在混乱中瓦解敌方防线。",
            Traits = new[]
            {
                new FactionTrait { Name = "心灵支配", Description = "尤里复制人与精神控制车可夺取敌军精锐单位倒戈作战。", IconKey = "psi" },
                new FactionTrait { Name = "奴隶矿场", Description = "机动矿场自带奴隶采集与自卫火力，扩展分矿极其灵活。", IconKey = "slave" },
                new FactionTrait { Name = "基因工程", Description = "狂兽人与基因突变器擅长在步兵密集战区制造剧烈混乱。", IconKey = "bio" },
                new FactionTrait { Name = "镭射幽浮", Description = "可吸取敌方资金、切断电力供应并压制近距离防空单位。", IconKey = "ufo" },
                new FactionTrait { Name = "生化回收", Description = "部队回收站可将多余或俘获单位转化为大量资金返还。", IconKey = "recycle" },
                new FactionTrait { Name = "克隆阵列", Description = "复制中心使每名训练步兵自动额外生成一名副本。", IconKey = "clone" },
                new FactionTrait { Name = "磁电牵引", Description = "磁电坦克可在远距离将敌方装甲抛射至空中或拉出阵型。", IconKey = "magnet" },
                new FactionTrait { Name = "心灵支配仪", Description = "终极超级武器可永久控制目标区域内敌军并造成震荡。", IconKey = "dominator" }
            }
        },
        new FactionDefinition
        {
            Id = "echo",
            NameZh = "回声组织",
            NameEn = "ECHO",
            SideIndex = 2,
            Era = FactionEra.Bygone,
            AccentHex = "#5A9BD5",
            PortraitAsset = "Game/sides/echo.png",
            CardAsset = "Game/side_random.png",
            Lore = "游走于各国情报网阴影中的后冷战特种联合体。强调隐蔽渗透、声波谐振武器与非对称电子战，善于利用地形盲区瓦解重型集群。",
            Traits = new[]
            {
                new FactionTrait { Name = "声波谐振", Description = "定向声波武器无视部分常规装甲，对建筑与步兵杀伤显著。", IconKey = "wave" },
                new FactionTrait { Name = "光学潜行", Description = "前沿侦察与突击单元具备短时隐身及低雷达特征。", IconKey = "stealth" },
                new FactionTrait { Name = "电子干扰", Description = "可短暂瘫痪敌方雷达视野并降低周边火控精度。", IconKey = "jam" },
                new FactionTrait { Name = "模块化空降", Description = "快速响应运输机可将战术小队直接投送至侧翼。", IconKey = "drop" },
                new FactionTrait { Name = "低成本侦察", Description = "情报网络建成速度极快，前期即可掌握地图矿区动态。", IconKey = "intel" },
                new FactionTrait { Name = "渗透爆破", Description = "精英工兵与特战队员擅长破坏核心电厂与科技中心。", IconKey = "sabotage" }
            }
        },
        new FactionDefinition
        {
            Id = "russian",
            NameZh = "俄罗斯联邦",
            NameEn = "RUSSIAN FEDERATION",
            SideIndex = 4,
            Era = FactionEra.Bygone,
            AccentHex = "#F07A3E",
            PortraitAsset = "Game/sides/russian.png",
            CardAsset = "Game/side_random.png",
            Lore = "继承红军装甲遗产并融合现代火炮数字火控的革新派力量。拥有超远射程的重炮群、温压弹打击与强化的极地寒区作战适应性。",
            Traits = new[]
            {
                new FactionTrait { Name = "远程火炮", Description = "数字化火箭炮集群提供大范围持续火力覆盖。", IconKey = "arty" },
                new FactionTrait { Name = "磁暴强化", Description = "改进型磁暴坦克兼顾防空与反重甲多用途输出。", IconKey = "tesla" },
                new FactionTrait { Name = "温压轰炸", Description = "温压战斗弹药对掩体步兵和轻型建筑造成额外焚烧伤害。", IconKey = "fire" },
                new FactionTrait { Name = "严冬韧性", Description = "重型履带底盘在恶劣天气与复杂地形下保持高机动。", IconKey = "snow" },
                new FactionTrait { Name = "防空伞网", Description = "自行高炮与防空导弹车协同构筑严密对空火力圈。", IconKey = "aa" },
                new FactionTrait { Name = "后勤补给", Description = "战场补给站加快受损装甲部队维修及弹药恢复速度。", IconKey = "supply" }
            }
        },
        new FactionDefinition
        {
            Id = "isaiah",
            NameZh = "暗夜教会",
            NameEn = "ISAIAH",
            SideIndex = 6,
            Era = FactionEra.Bygone,
            AccentHex = "#9B6CFF",
            PortraitAsset = "Game/sides/isaiah.png",
            CardAsset = "Game/side_random.png",
            Lore = "隐匿于旧世界废墟中的神秘宗教科技派系。擅长利用夜幕、异端粒子与狂热步兵人海战术，通过牺牲与转化机制在持久战中越战越强。",
            Traits = new[]
            {
                new FactionTrait { Name = "暗影庇护", Description = "夜间与风暴天气下部分单位攻击力与隐蔽性提升。", IconKey = "moon" },
                new FactionTrait { Name = "狂热冲锋", Description = "核心信徒部队在低生命值时仍保持高射速与士气。", IconKey = "zeal" },
                new FactionTrait { Name = "粒子裂变", Description = "异端高能炮塔对中重型装甲造成持续腐蚀伤害。", IconKey = "void" },
                new FactionTrait { Name = "祭坛回收", Description = "可通过献祭受损部队快速积累战术支援能量。", IconKey = "altar" },
                new FactionTrait { Name = "心灵震爆", Description = "干扰敌方指挥链，使局部敌人陷入短暂混乱。", IconKey = "psi" },
                new FactionTrait { Name = "隐秘渗透", Description = "渗透者可悄无声息接近敌方矿车与高价值建筑。", IconKey = "stealth" }
            }
        }
    };

    public static readonly IReadOnlyList<FactionDefinition> FutureFactions = new[]
    {
        new FactionDefinition
        {
            Id = "fue",
            NameZh = "地球联合理事会",
            NameEn = "F.U.E",
            SideIndex = 7,
            Era = FactionEra.Future,
            AccentHex = "#00C8FF",
            PortraitAsset = "Game/sides/fue.png",
            CardAsset = "Game/side_fue.png",
            Lore = "新纪元秩序的守护者，集结全球轨道工业与量子能源技术。装备模块化护盾机甲、轨道空投仓与精确制导离子炮，是《虚幻》纪元最均衡的全能科技阵营。",
            Traits = new[]
            {
                new FactionTrait { Name = "能量偏导盾", Description = "主力装甲与指挥中心装备可自动充能的偏导能量护盾。", IconKey = "shield" },
                new FactionTrait { Name = "轨道空投", Description = "可将特战编队直接自近地轨道投放至任意已侦察区域。", IconKey = "orbit" },
                new FactionTrait { Name = "离子光束", Description = "精确聚能离子炮对大型建筑与泰坦级机甲造成巨额穿透伤害。", IconKey = "ion" },
                new FactionTrait { Name = "量子矿业", Description = "高效率矿脉提纯技术提供稳定的中后期经济爆发力。", IconKey = "economy" },
                new FactionTrait { Name = "复合机甲", Description = "双足/悬浮机甲兼备地形跨越能力与模块武器切换。", IconKey = "mech" },
                new FactionTrait { Name = "天基支援", Description = "通过轨道卫星群呼叫精准打击与大范围战术照明。", IconKey = "sat" }
            }
        },
        new FactionDefinition
        {
            Id = "ranger",
            NameZh = "游骑兵",
            NameEn = "RANGER",
            SideIndex = 8,
            Era = FactionEra.Future,
            AccentHex = "#FFAE24",
            PortraitAsset = "Game/sides/ranger.png",
            CardAsset = "Game/side_random.png",
            Lore = "荒原与边境星港的游击装甲集团。舍弃笨重防御设施，转而追求极致机动、多线骚扰与高爆发伏击火力，在游走中拖垮强敌。",
            Traits = new[]
            {
                new FactionTrait { Name = "高速突击", Description = "全系轻中型战车移动速度优异，适合多线闪电战。", IconKey = "speed" },
                new FactionTrait { Name = "伏击专家", Description = "停驻隐蔽状态下的首次齐射获得显著暴击加成。", IconKey = "ambush" },
                new FactionTrait { Name = "机动维修", Description = "随队工程车可在高速转场途中自动修补轻度损伤。", IconKey = "repair" },
                new FactionTrait { Name = "火箭风暴", Description = "多管火箭发射车倾泻弹幕，快速清扫集群目标。", IconKey = "rocket" },
                new FactionTrait { Name = "野外补给", Description = "可在前线部署临时前哨站迅速补充矿区与视野。", IconKey = "outpost" },
                new FactionTrait { Name = "精准猎杀", Description = "反装甲狙击步兵对敌方指挥官与特种车辆威胁极大。", IconKey = "sniper" }
            }
        },
        new FactionDefinition
        {
            Id = "pioneer",
            NameZh = "先驱者",
            NameEn = "PIONEER",
            SideIndex = 9,
            Era = FactionEra.Future,
            AccentHex = "#C25EFF",
            PortraitAsset = "Game/sides/pioneer.png",
            CardAsset = "Game/side_random.png",
            Lore = "掌握高维折叠引擎与未知星际遗物的科研共同体。以极光跃迁、能量矩阵与无人机蜂群为核心战法，科技成型后可重塑战场空间。",
            Traits = new[]
            {
                new FactionTrait { Name = "空间跃迁", Description = "核心重甲单位可进行短距离相位闪烁以规避致命火力。", IconKey = "warp" },
                new FactionTrait { Name = "无人机蜂群", Description = "母舰与工厂可不断补充自爆及护卫无人机协同推进。", IconKey = "drone" },
                new FactionTrait { Name = "能量矩阵", Description = "建筑彼此相连时触发共享护盾与产能加速效果。", IconKey = "matrix" },
                new FactionTrait { Name = "相位干扰", Description = "可令小范围内敌方武器短暂失谐，为己方争取输出窗口。", IconKey = "jam" },
                new FactionTrait { Name = "高能激光", Description = "聚焦高能射线随持续照射时间不断递增伤害。", IconKey = "laser" },
                new FactionTrait { Name = "遗物科技", Description = "终极科技解锁超大型浮空核心战舰主导战局。", IconKey = "titan" }
            }
        },
        new FactionDefinition
        {
            Id = "republic",
            NameZh = "共和国",
            NameEn = "REPUBLIC",
            SideIndex = 10,
            Era = FactionEra.Future,
            AccentHex = "#FF4B36",
            PortraitAsset = "Game/sides/republic.png",
            CardAsset = "Game/side_random.png",
            Lore = "赤色新纪元工业共同体，将全民总动员与重型核聚变动力装甲结合。拥有压倒性的工业量产速度与超重型地面堡垒，擅长大纵深协同决战。",
            Traits = new[]
            {
                new FactionTrait { Name = "工业洪流", Description = "多条流水线可快速暴兵，形成铺天盖地的钢铁集群。", IconKey = "factory" },
                new FactionTrait { Name = "聚变重甲", Description = "高出力聚变炉为重型火炮与复合装甲提供充沛动力。", IconKey = "nuke" },
                new FactionTrait { Name = "移动要塞", Description = "超重型旗舰坦克兼具防空、反甲与前线建造光环。", IconKey = "armor" },
                new FactionTrait { Name = "人民防空", Description = "步兵编队携带高密度便携防空火力，极难被空袭瓦解。", IconKey = "aa" },
                new FactionTrait { Name = "轨道炮阵", Description = "电磁导轨炮具备极高弹速与强悍的穿甲破坏力。", IconKey = "rail" },
                new FactionTrait { Name = "钢铁纪律", Description = "主力部队靠近旗帜或指挥车时提升射速与恢复力。", IconKey = "banner" }
            }
        },
        new FactionDefinition
        {
            Id = "gemoor",
            NameZh = "虫群",
            NameEn = "GEMOOR",
            SideIndex = 11,
            Era = FactionEra.Future,
            AccentHex = "#6CE33D",
            PortraitAsset = "Game/sides/gemoor.png",
            CardAsset = "Game/side_random.png",
            Lore = "由外星硅基—碳基融合生态演化而来的高智商生物集群。无需传统电力设施，依托菌毯网络扩张、高速生物增殖与强酸蚀刻淹没敌方防线。",
            Traits = new[]
            {
                new FactionTrait { Name = "菌毯扩张", Description = "核心巢穴自动蔓延生物组织，为己方单位提供加速与回血。", IconKey = "creep" },
                new FactionTrait { Name = "极速孵化", Description = "兵种可并行快速孵化，在资源充足时瞬间铺开浪潮。", IconKey = "swarm" },
                new FactionTrait { Name = "无电力依赖", Description = "生物架构免除电厂脆弱点，大幅提升抗偷袭韧性。", IconKey = "bio" },
                new FactionTrait { Name = "酸液蚀刻", Description = "生物喷吐攻击持续融解敌方高护甲坦克与防御工事。", IconKey = "acid" },
                new FactionTrait { Name = "地下潜行", Description = "特化钻地单位可绕过城墙与防线直接突袭敌军后方。", IconKey = "burrow" },
                new FactionTrait { Name = "吞噬进化", Description = "消灭敌军后回收生物质，不断强化高级巨兽单位。", IconKey = "evolve" }
            }
        }
    };

    public static IReadOnlyList<FactionDefinition> AllPlayable =>
        BygoneFactions.Concat(FutureFactions).ToArray();

    public static IReadOnlyList<FactionDefinition> All =>
        new[] { Random, Observer }.Concat(AllPlayable).ToArray();

    public static FactionDefinition GetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return Random;
        var found = All.FirstOrDefault(f => f.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        return found ?? Random;
    }

    private static readonly Dictionary<string, string> KnownSideAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["allied"] = "allied", ["盟军"] = "allied", ["allies"] = "allied", ["americans"] = "allied",
        ["echo"] = "echo", ["回声"] = "echo", ["回声组织"] = "echo",
        ["soviet"] = "soviet", ["苏联"] = "soviet", ["soviets"] = "soviet", ["russians"] = "soviet",
        ["russian"] = "russian", ["俄罗斯"] = "russian", ["俄罗斯联邦"] = "russian", ["federation"] = "russian",
        ["yuri"] = "yuri", ["尤里"] = "yuri", ["军团"] = "yuri", ["yuricountry"] = "yuri",
        ["isaiah"] = "isaiah", ["暗夜教会"] = "isaiah", ["教会"] = "isaiah", ["暗夜先知"] = "isaiah",
        ["fue"] = "fue", ["f.u.e"] = "fue", ["地球联合理事会"] = "fue", ["地联"] = "fue", ["unitedstates"] = "fue",
        ["ranger"] = "ranger", ["游骑兵"] = "ranger",
        ["pioneer"] = "pioneer", ["先驱者"] = "pioneer",
        ["republic"] = "republic", ["共和国"] = "republic", ["chinese"] = "republic",
        ["gemoor"] = "gemoor", ["虫群"] = "gemoor"
    };

    public static GameOptionsCatalog Load(string? gameDirectory) =>
        Load(gameDirectory, lightConeOverride: null);

    public static GameOptionsCatalog Load(string? gameDirectory, bool? lightConeOverride)
    {
        bool lightCone = lightConeOverride ?? (!string.IsNullOrWhiteSpace(gameDirectory) && SettingsService.IsLightCone(gameDirectory));
        IniDocument? ini = null;
        if (!string.IsNullOrWhiteSpace(gameDirectory))
        {
            var path = Path.Combine(gameDirectory, "Resources", "GameOptions.ini");
            if (File.Exists(path))
            {
                try { ini = IniDocument.LoadFile(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { ini = null; }
            }
        }
        return Load(ini, lightCone);
    }

    public static GameOptionsCatalog Load(IniDocument? gameOptions, bool lightCone)
    {
        var colors = YrColorPalette.ParseColors(gameOptions, lightCone);
        var rawSides = gameOptions?.GetValue("General", "Sides") ?? string.Empty;
        var sideNames = rawSides.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        bool hasCustomSides = sideNames.Length > 0;

        int[]? internalIndices = null;
        var rawInternal = gameOptions?.GetValue("General", "InternalSideIndices") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(rawInternal))
        {
            var parts = rawInternal.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var parsedIndices = new int[parts.Length];
            bool ok = parts.Length > 0;
            for (int i = 0; i < parts.Length && ok; i++)
                ok = int.TryParse(parts[i], out parsedIndices[i]);
            if (ok) internalIndices = parsedIndices;
        }

        int? spectatorIndex = null;
        var rawSpectator = gameOptions?.GetValue("General", "SpectatorInternalSideIndex") ?? string.Empty;
        if (int.TryParse(rawSpectator.Trim(), out int parsedSpectator))
            spectatorIndex = parsedSpectator;
        else if (!hasCustomSides)
            spectatorIndex = lightCone ? 0 : Observer.SideIndex;

        static string AllocateUniqueId(HashSet<string> used, string candidate)
        {
            if (used.Add(candidate)) return candidate;
            for (int n = 2; ; n++)
            {
                string next = $"{candidate}#{n}";
                if (used.Add(next)) return next;
            }
        }

        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "random", "observer" };
        var sides = new List<FactionDefinition>();
        if (hasCustomSides)
        {
            for (int i = 0; i < sideNames.Length; i++)
            {
                string name = sideNames[i];
                int sideIndex = internalIndices != null && i < internalIndices.Length ? internalIndices[i] : i;
                bool hasReservedPrefix = name.StartsWith("selector:", StringComparison.OrdinalIgnoreCase) ||
                                         name.StartsWith("side:", StringComparison.OrdinalIgnoreCase) ||
                                         name.StartsWith("@ord:", StringComparison.OrdinalIgnoreCase);
                FactionDefinition? template = !hasReservedPrefix && KnownSideAliases.TryGetValue(name, out var knownId)
                    ? AllPlayable.FirstOrDefault(f => f.Id.Equals(knownId, StringComparison.OrdinalIgnoreCase))
                    : null;
                string id = template != null && usedIds.Add(template.Id)
                    ? template.Id
                    : (!hasReservedPrefix && usedIds.Add(name) ? name : AllocateUniqueId(usedIds, $"side:{i}"));
                sides.Add(new FactionDefinition
                {
                    Id = id,
                    NameZh = name,
                    NameEn = template?.NameEn ?? name.ToUpperInvariant(),
                    SideIndex = sideIndex,
                    CatalogIndex = i,
                    Era = lightCone ? FactionEra.Bygone : (template?.Era ?? FactionEra.Bygone),
                    AccentHex = template?.AccentHex ?? "#39BEF1",
                    PortraitAsset = template?.PortraitAsset ?? "Game/side_random.png",
                    CardAsset = template?.CardAsset ?? "Game/side_random.png",
                    Lore = template?.Lore ?? $"{name} 参战阵营。",
                    Traits = template?.Traits ?? Array.Empty<FactionTrait>()
                });
            }
        }
        else if (lightCone)
        {
            var ordered = BygoneFactions.OrderBy(f => f.SideIndex).ToArray();
            for (int i = 0; i < ordered.Length; i++)
            {
                var f = ordered[i];
                int sideIndex = internalIndices != null && i < internalIndices.Length ? internalIndices[i] : f.SideIndex - 1;
                sides.Add(new FactionDefinition
                {
                    Id = f.Id,
                    SideIndex = sideIndex,
                    CatalogIndex = i,
                    NameZh = f.Id switch
                    {
                        "echo" => "回声", "russian" => "俄罗斯", "yuri" => "军团", "isaiah" => "教会",
                        _ => f.NameZh
                    },
                    NameEn = f.NameEn,
                    Era = f.Era,
                    AccentHex = f.AccentHex,
                    PortraitAsset = f.PortraitAsset,
                    CardAsset = f.CardAsset,
                    Lore = f.Lore,
                    Traits = f.Traits
                });
            }
        }
        else
        {
            var ordered = AllPlayable.OrderBy(f => f.SideIndex).ToArray();
            for (int i = 0; i < ordered.Length; i++)
            {
                var f = ordered[i];
                int sideIndex = internalIndices != null && i < internalIndices.Length ? internalIndices[i] : f.SideIndex;
                sides.Add(new FactionDefinition
                {
                    Id = f.Id,
                    SideIndex = sideIndex,
                    CatalogIndex = i,
                    NameZh = f.NameZh,
                    NameEn = f.NameEn,
                    Era = f.Era,
                    AccentHex = f.AccentHex,
                    PortraitAsset = f.PortraitAsset,
                    CardAsset = f.CardAsset,
                    Lore = f.Lore,
                    Traits = f.Traits
                });
            }
        }

        var randomSelectors = new List<FactionDefinition>();
        if (gameOptions?.GetSection("RandomSelectors") is { } selectorSection && sides.Count > 0)
        {
            foreach (var entry in selectorSection.Entries)
            {
                var selectorName = entry.Key.Trim();
                if (selectorName.Length == 0) continue;
                var tokens = entry.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                var valid = new List<int>();
                bool formatOk = tokens.Length > 0;
                foreach (var token in tokens)
                {
                    if (!int.TryParse(token, out int idx))
                    {
                        formatOk = false;
                        break;
                    }
                    if (idx >= 0 && idx < sides.Count)
                        valid.Add(idx);
                }
                if (!formatOk || valid.Count <= 1) continue;
                string selectorId = AllocateUniqueId(usedIds, "selector:" + selectorName);
                randomSelectors.Add(new FactionDefinition
                {
                    Id = selectorId,
                    NameZh = selectorName,
                    NameEn = "RANDOM",
                    SideIndex = -1,
                    Era = FactionEra.Special,
                    AccentHex = Random.AccentHex,
                    PortraitAsset = Random.PortraitAsset,
                    CardAsset = Random.CardAsset,
                    Lore = $"开局时从 {string.Join("、", valid.Distinct().Select(i => sides[i].NameZh))} 中随机指派阵营。",
                    Traits = Random.Traits,
                    RandomSideIndices = valid
                });
            }
        }

        var randomDef = lightCone
            ? new FactionDefinition
            {
                Id = Random.Id,
                NameZh = Random.NameZh,
                NameEn = Random.NameEn,
                SideIndex = -1,
                Era = FactionEra.Special,
                AccentHex = Random.AccentHex,
                PortraitAsset = Random.PortraitAsset,
                CardAsset = Random.CardAsset,
                Lore = Random.Lore,
                Traits = new[] { new FactionTrait { Name = "随机部署", Description = "开局时从光锥的六个阵营中随机选择一个。", IconKey = "random" } }
            }
            : Random;

        var observerDef = spectatorIndex.HasValue && spectatorIndex.Value != Observer.SideIndex
            ? new FactionDefinition
            {
                Id = Observer.Id,
                NameZh = Observer.NameZh,
                NameEn = Observer.NameEn,
                SideIndex = spectatorIndex.Value,
                Era = FactionEra.Special,
                AccentHex = Observer.AccentHex,
                PortraitAsset = Observer.PortraitAsset,
                CardAsset = Observer.CardAsset,
                Lore = Observer.Lore,
                Traits = Observer.Traits
            }
            : Observer;

        IReadOnlyList<FactionDefinition> bygoneUi;
        IReadOnlyList<FactionDefinition> futureUi;
        if (lightCone)
        {
            bygoneUi = sides;
            futureUi = Array.Empty<FactionDefinition>();
        }
        else if (!hasCustomSides)
        {
            bygoneUi = BygoneFactions.Select(b => sides.First(s => s.Id == b.Id)).ToArray();
            futureUi = FutureFactions.Select(f => sides.First(s => s.Id == f.Id)).ToArray();
        }
        else
        {
            bygoneUi = sides.Where(s => s.Era != FactionEra.Future).ToArray();
            futureUi = sides.Where(s => s.Era == FactionEra.Future).ToArray();
        }

        return new GameOptionsCatalog
        {
            IsLightCone = lightCone,
            Sides = sides,
            BygoneFactions = bygoneUi,
            FutureFactions = futureUi,
            RandomSelectors = randomSelectors,
            Colors = colors,
            Random = randomDef,
            Observer = observerDef,
            SpectatorInternalSideIndex = spectatorIndex
        };
    }
}
