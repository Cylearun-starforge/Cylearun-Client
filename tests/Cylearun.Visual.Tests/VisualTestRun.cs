using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: SupportedOSPlatform("windows")]

namespace Cylearun.Visual.Tests;

[TestClass]
public class VisualTestRun
{
    internal static readonly string Output = Path.Combine(AppContext.BaseDirectory, "Actual");

    [AssemblyInitialize]
    public static void RenderComponents(TestContext context)
    {
        var configuration = typeof(VisualTestRun).Assembly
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
}
