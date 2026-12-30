using Cylearun.Core.Models;

namespace Cylearun.Launcher.ViewModels;

internal static class LightConeOptions
{
    private static readonly GameOptionsCatalog DefaultCatalog = FactionCatalog.Load(null, lightCone: true);

    public static IReadOnlyList<YrColorPalette.ColorOption> Colors => YrColorPalette.LightConeColors;
    public static IReadOnlyList<FactionDefinition> Factions => DefaultCatalog.Sides;
    public static FactionDefinition GetById(string id) => DefaultCatalog.GetById(id);
}
