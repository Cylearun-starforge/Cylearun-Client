using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Visual.Tests;

internal static class ImageSnapshot
{
    // Small color/antialiasing differences are normal across Windows builds.
    private const int ChannelTolerance = 12;
    private const double MaxChangedFraction = 0.001;

    public static void Verify(TestContext context, string actualPath)
    {
        string expectedPath = Path.Combine(AppContext.BaseDirectory, "Snapshots",
            Path.GetFileNameWithoutExtension(actualPath) + ".approved.png");
        string diffPath = Path.ChangeExtension(actualPath, ".diff.png");
        File.Delete(diffPath);
        if (!File.Exists(expectedPath))
        {
            context.AddResultFile(actualPath);
            Assert.Fail($"Missing reviewed snapshot. Check {actualPath} against the PSD before accepting it.");
        }

        using var expected = new Bitmap(expectedPath);
        using var actual = new Bitmap(actualPath);
        using var diff = new Bitmap(Math.Max(actual.Width, expected.Width), Math.Max(actual.Height, expected.Height));
        int changed = 0;
        for (int y = 0; y < diff.Height; y++)
        for (int x = 0; x < diff.Width; x++)
        {
            if (x >= actual.Width || y >= actual.Height || x >= expected.Width || y >= expected.Height ||
                Different(expected.GetPixel(x, y), actual.GetPixel(x, y)))
            {
                diff.SetPixel(x, y, Color.Magenta);
                changed++;
            }
            else
            {
                var pixel = actual.GetPixel(x, y);
                diff.SetPixel(x, y, Color.FromArgb(pixel.A / 3, pixel));
            }
        }
        double fraction = (double)changed / (diff.Width * diff.Height);
        if (expected.Size == actual.Size && fraction <= MaxChangedFraction) return;

        diff.Save(diffPath, ImageFormat.Png);
        context.AddResultFile(expectedPath);
        context.AddResultFile(actualPath);
        context.AddResultFile(diffPath);
        Assert.Fail($"Expected {expected.Size}, got {actual.Size}. {changed} pixels differ ({fraction:P2}). " +
                    $"Actual: {actualPath}  Diff: {diffPath}");
    }

    private static bool Different(Color a, Color b)
    {
        // Compare visible (premultiplied) colors so transparent RGB noise is ignored.
        return Math.Abs(a.A - b.A) > ChannelTolerance ||
               Math.Abs(a.R * a.A - b.R * b.A) > ChannelTolerance * 255 ||
               Math.Abs(a.G * a.A - b.G * b.A) > ChannelTolerance * 255 ||
               Math.Abs(a.B * a.A - b.B * b.A) > ChannelTolerance * 255;
    }
}
