using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VerifyMSTest;

[assembly: SupportedOSPlatform("windows")]

namespace Cylearun.Visual.Tests;

[TestClass]
public class PlayerSlotRowTests : VerifyBase
{
    private static readonly string Output = Path.Combine(AppContext.BaseDirectory, "Actual");

    [ClassInitialize]
    public static void RenderSlots(TestContext context)
    {
        var configuration = typeof(PlayerSlotRowTests).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        string renderer = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../tools/Cylearun.Render/bin", configuration, "net6.0-windows/Cylearun.Render.exe"));
        var start = new ProcessStartInfo(renderer) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(Output);
        using var process = Process.Start(start)!;
        if (!process.WaitForExit(30000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("WPF rendering timed out.");
        }
        Assert.AreEqual(0, process.ExitCode, "WPF rendering failed.");
    }

    [DataTestMethod]
    [DataRow("Human")]
    [DataRow("Bot")]
    [DataRow("Empty")]
    public async Task LayoutMatchesDesign(string state)
    {
        var name = $"PlayerSlotRow.{state}";
        await VerifyFile(Path.Combine(Output, name + ".json"))
            .UseDirectory("Snapshots").UseFileName(name).DisableDiff();
        if (Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
            ImageSnapshot.Verify(TestContext, Path.Combine(Output, name + ".png"));
    }

    private record Box(double X, double Y, double Width, double Height);
    private record Layout(double Width, double Height, Dictionary<string, Box> Parts);

    private static Layout Read(string state, string suffix = "") =>
        JsonSerializer.Deserialize<Layout>(File.ReadAllText(Path.Combine(Output, $"PlayerSlotRow.{state}{suffix}.json")))!;

    [DataTestMethod]
    [DataRow("Human")]
    [DataRow("Bot")]
    [DataRow("Empty")]
    public void FramesKeepPsdOverhang(string state)
    {
        var design = Read(state);
        Assert.AreEqual(683, design.Width);
        Assert.AreEqual(121, design.Height);
        var avatar = design.Parts["Avatar"];
        foreach (var card in new[] { design.Parts["NameCard"], design.Parts["FactionCard"] })
        {
            // 自定义游戏.psd: avatar y=142..263, cards y=148..258, including glow.
            Assert.AreEqual(6, card.Y - avatar.Y);
            Assert.AreEqual(5, avatar.Y + avatar.Height - card.Y - card.Height);
        }
    }

    [DataTestMethod]
    [DataRow("Human")]
    [DataRow("Bot")]
    [DataRow("Empty")]
    public void PartsScaleUniformlyAndStayCentered(string state)
    {
        var design = Read(state);
        foreach (var width in new[] { 400, 540, 1024 })
            Check($".{width}", width, width * 121d / 683);
        Check(".host", 400, 200);

        void Check(string suffix, double width, double height)
        {
            var actual = Read(state, suffix);
            Assert.AreEqual(width, actual.Width, 0.001, suffix);
            Assert.AreEqual(height, actual.Height, 0.001, suffix);
            double scale = Math.Min(width / 683, height / 121);
            double left = (width - 683 * scale) / 2;
            double top = (height - 121 * scale) / 2;
            CollectionAssert.AreEquivalent(design.Parts.Keys.ToArray(), actual.Parts.Keys.ToArray(), suffix);
            foreach (var (id, box) in actual.Parts)
            {
                var normalized = new Box(Math.Round((box.X - left) / scale, 2), Math.Round((box.Y - top) / scale, 2),
                    Math.Round(box.Width / scale, 2), Math.Round(box.Height / scale, 2));
                Assert.AreEqual(design.Parts[id], normalized, $"{state}{suffix} {id}");
            }
        }
    }

    [TestMethod]
    public void RequiredResourcesLoad()
    {
        var failures = File.ReadAllLines(Path.Combine(Output, "ResourceFailures.txt"));
        Assert.AreEqual(0, failures.Length, string.Join(Environment.NewLine, failures));
    }

    [TestMethod]
    public void BotStyleReplacesDifficultyInTheSameBox()
    {
        var styled = Read("Bot", ".style");
        Assert.IsFalse(styled.Parts.ContainsKey("Difficulty"));
        Assert.AreEqual(Read("Bot").Parts["Difficulty"], styled.Parts["BotStyle"]);
    }
}
