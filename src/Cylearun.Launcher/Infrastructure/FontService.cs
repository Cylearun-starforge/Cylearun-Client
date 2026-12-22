using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Cylearun.Launcher.Infrastructure;

public static class FontService
{
    public static void RegisterCustomFonts()
    {
        var fontsDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
        var res = Application.Current.Resources;

        // Always establish safe fallbacks first (Win7/8/10/11 guaranteed)
        FontFamily titleZh = new("Microsoft YaHei UI, SimHei, Microsoft YaHei");
        FontFamily bodyZh = new("Microsoft YaHei UI, SimSun, Microsoft YaHei");
        FontFamily displayZh = new("Microsoft YaHei UI, SimHei, Microsoft YaHei");
        FontFamily enMarske = new("Bahnschrift, Consolas, Segoe UI");
        FontFamily enAgency = new("Segoe UI, Arial");

        if (Directory.Exists(fontsDir))
        {
            try
            {
                var baseUri = new Uri(fontsDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
                var families = Fonts.GetFontFamilies(baseUri);
                foreach (var fam in families)
                {
                    var name = fam.Source;
                    var displayNames = string.Join(" ", fam.FamilyNames.Values);

                    if (name.Contains("综艺") || displayNames.Contains("综艺"))
                        titleZh = new FontFamily(baseUri, "./#汉仪综艺体简, Microsoft YaHei UI, SimHei");
                    else if (name.Contains("细等线") || displayNames.Contains("细等线"))
                        bodyZh = new FontFamily(baseUri, "./#汉仪细等线简, Microsoft YaHei UI, SimSun");
                    else if (name.Contains("FZQiShiTiS", StringComparison.OrdinalIgnoreCase) || displayNames.Contains("气势体"))
                        displayZh = new FontFamily(baseUri, "./#FZQiShiTiS, Microsoft YaHei UI, SimHei");
                    else if (name.Contains("Marske", StringComparison.OrdinalIgnoreCase) || displayNames.Contains("Marske", StringComparison.OrdinalIgnoreCase))
                        enMarske = new FontFamily(baseUri, "./#Marske, Consolas, Segoe UI");
                    else if (name.Contains("BureauAgency", StringComparison.OrdinalIgnoreCase) || displayNames.Contains("BureauAgency", StringComparison.OrdinalIgnoreCase))
                        enAgency = new FontFamily(baseUri, "./#BureauAgency, Segoe UI, Arial");
                }
            }
            catch
            {
                // Keep system fallbacks safely
            }
        }

        res["FontTitleZh"] = titleZh;
        res["FontBodyZh"] = bodyZh;
        res["FontDisplayZh"] = displayZh;
        res["FontEnMarske"] = enMarske;
        res["FontEnAgency"] = enAgency;
    }
}
