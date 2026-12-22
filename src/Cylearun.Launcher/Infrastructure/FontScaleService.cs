using System.Windows;

namespace Cylearun.Launcher.Infrastructure;

public static class FontScaleService
{
    public static void ApplyScale(ResourceDictionary resources, int scalePercent)
    {
        var factor = Math.Clamp(scalePercent, 90, 140) / 100.0;
        resources["FontSizeXs"] = Math.Round(14.5 * factor, 1);
        resources["FontSizeSm"] = Math.Round(16.5 * factor, 1);
        resources["FontSizeControl"] = Math.Round(17.5 * factor, 1);
        resources["FontSizeButton"] = Math.Round(17.5 * factor, 1);
        resources["FontSizeBody"] = Math.Round(19.0 * factor, 1);
        resources["FontSizeSection"] = Math.Round(22.0 * factor, 1);
    }
}
