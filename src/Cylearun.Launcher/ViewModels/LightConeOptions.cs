using Cylearun.Core.Models;

namespace Cylearun.Launcher.ViewModels;

internal static class LightConeOptions
{
    // Resources/GameOptions.ini [MPColors], indexed by the IDs in room snapshots and spawn.ini.
    public static readonly IReadOnlyList<YrColorPalette.ColorOption> Colors = new YrColorPalette.ColorOption[]
    {
        new(0, "深红", "#820A00"), new(1, "褐色", "#64461E"),
        new(2, "红色", "#B40000"), new(3, "橙色", "#FF9628"),
        new(4, "黄色", "#FFD21E"), new(5, "草绿", "#B4DC14"),
        new(6, "绿色", "#14B414"), new(7, "灰绿", "#5F7D50"),
        new(8, "天蓝", "#00FFFF"), new(9, "蓝色", "#0A46C3"),
        new(10, "深蓝", "#001E96"), new(11, "紫色", "#641EA0"),
        new(12, "深紫", "#3C1964"), new(13, "粉色", "#E696E6")
    };

    // GameOptions.ini lists these six playable countries in engine order. Keep the room protocol IDs.
    public static readonly IReadOnlyList<FactionDefinition> Factions = FactionCatalog.BygoneFactions
        .OrderBy(f => f.SideIndex).Select(ForLightCone).ToArray();
    private static readonly FactionDefinition Random = ForLightCone(FactionCatalog.Random);

    public static FactionDefinition GetById(string id)
    {
        if (string.Equals(id, "random", StringComparison.OrdinalIgnoreCase)) return Random;
        return Factions.FirstOrDefault(f => f.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? FactionCatalog.GetById(id);
    }

    private static FactionDefinition ForLightCone(FactionDefinition f) => new()
    {
        Id = f.Id,
        SideIndex = f.SideIndex < 0 ? f.SideIndex : f.SideIndex - 1,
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
        Traits = f == FactionCatalog.Random
            ? new[] { new FactionTrait { Name = "随机部署", Description = "开局时从光锥的六个阵营中随机选择一个。", IconKey = "random" } }
            : f.Traits
    };
}
