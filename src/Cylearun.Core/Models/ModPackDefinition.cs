namespace Cylearun.Core.Models;

public sealed class ModPackDefinition
{
    public string Id { get; init; } = string.Empty;
    public string NameZh { get; init; } = string.Empty;
    public string NameEn { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string BannerAsset { get; init; } = string.Empty;
    public string AccentHex { get; init; } = "#39BEF1";
    public string Description { get; init; } = string.Empty;
    public string InstallDirectory { get; set; } = string.Empty;
    public bool IsDefaultActive { get; init; }

    public bool IsInstalled =>
        !string.IsNullOrWhiteSpace(InstallDirectory)
        && Directory.Exists(InstallDirectory)
        && (File.Exists(Path.Combine(InstallDirectory, "gamemd.exe"))
            || File.Exists(Path.Combine(InstallDirectory, "gamemd-spawn.exe"))
            || File.Exists(Path.Combine(InstallDirectory, "Syringe.exe")));

    public string StatusLabel => IsInstalled ? "已安装" : "未配置目录";
}

public static class ModPackCatalog
{
    public static List<ModPackDefinition> CreateDefaultList() => new()
    {
        new ModPackDefinition
        {
            Id = "cylearun",
            NameZh = "虚幻",
            NameEn = "CYLEARUN",
            Version = "Cylearun v0.5.1d",
            BannerAsset = "Extracted/ModHub/mod_cylearun_bg.png",
            AccentHex = "#39BEF1",
            Description = "《虚幻》主线资料片，涵盖旧世代与新世代共 11 个特色阵营与全新科幻 HUD。",
            IsDefaultActive = true
        },
        new ModPackDefinition
        {
            Id = "starry",
            NameZh = "星辰之光",
            NameEn = "Extreme Starry",
            Version = "Extreme Starry v0.5.2",
            BannerAsset = "Extracted/ModHub/mod_starry_bg.png",
            AccentHex = "#5A9BFF",
            Description = "星际能源与高能粒子风格的扩展模组，强化空天与轨道支援体系。"
        },
        new ModPackDefinition
        {
            Id = "wlgc",
            NameZh = "丧命时刻",
            NameEn = "WAR LOCATION GLOBAL CRISIS",
            Version = "WLGC reforged 1.000",
            BannerAsset = "Extracted/ModHub/mod_wlgc_bg.png",
            AccentHex = "#E84545",
            Description = "全球危机题材现代战争模组，硬核火力对抗与写实武器设定。"
        },
        new ModPackDefinition
        {
            Id = "fw",
            NameZh = "FAREWELL 1984",
            NameEn = "FAREWELL 1984",
            Version = "dev-preview",
            BannerAsset = "Extracted/ModHub/mod_fw_bg.png",
            AccentHex = "#A0A8B8",
            Description = "冷战末期架空历史题材实验模组，强调情报战与非对称部署。"
        },
        new ModPackDefinition
        {
            Id = "fa",
            NameZh = "幻想奇遇",
            NameEn = "Fantasy ADVENTURE",
            Version = "Fantasy Adventure 0.3b.09",
            BannerAsset = "Extracted/ModHub/mod_fa_bg.png",
            AccentHex = "#5EE86F",
            Description = "极具想象力的多元阵营融合模组，带来丰富的娱乐机制与单位组合。"
        },
        new ModPackDefinition
        {
            Id = "axle",
            NameZh = "世界轴承",
            NameEn = "WORLD AXLETREE",
            Version = "PB1.31",
            BannerAsset = "Extracted/ModHub/mod_axle_bg.png",
            AccentHex = "#7DD3E8",
            Description = "工业重工美学的宏大战略模组，注重阵线推进与协同作战。"
        },
        new ModPackDefinition
        {
            Id = "mlp",
            NameZh = "小马爱",
            NameEn = "MLP AI",
            Version = "2022.08.30.01",
            BannerAsset = "Extracted/ModHub/mod_mlp_bg.png",
            AccentHex = "#FF9CEE",
            Description = "强化型 AI 对战扩展模组，提供更具挑战性的电脑战术与阵营平衡。"
        },
        new ModPackDefinition
        {
            Id = "ra15",
            NameZh = "红色警戒1.5",
            NameEn = "Red Alert 1.5",
            Version = "v1.42",
            BannerAsset = "Extracted/ModHub/mod_ra15_bg.png",
            AccentHex = "#F0AD4E",
            Description = "致敬红警 1 与红警 2 过渡时代的复古平衡模组。"
        }
    };
}
