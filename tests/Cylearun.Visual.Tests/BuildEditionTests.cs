using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Visual.Tests;

[TestClass]
public class BuildEditionTests
{
#if DEVELOPER
    [TestMethod]
    public void ModBuildKeepsTheProfileButIgnoresProgrammerLaunchOverrides()
    {
        CollectionAssert.AreEqual(new[] { "ModUser", "Syringe.exe", "\"gamemd.exe\" -SPAWN" },
            File.ReadAllLines(Path.Combine(VisualTestRun.Output, "ModStartup.txt")));
    }

    [TestMethod]
    public void ModDiagnosticsOfferOnlyReadOnlySpawnInspectionAndHitOutlines()
    {
        CollectionAssert.AreEqual(new[]
        {
            "MOD 开发者版 · 对局诊断", "只读预览 True", "热区轮廓 True", "复制预览,导出文本",
            "GenerateCurrentSpawnIniPreview,get_ShowPolygonWireframes,set_ShowPolygonWireframes"
        }, File.ReadAllLines(Path.Combine(VisualTestRun.Output, "ModDiagnostics.txt")));
    }
#endif

    [TestMethod]
    public void PlayerBuildOmitsDiagnosticsAndDeveloperBuildIsLabeledWithNoDebugSymbols()
    {
        var configuration = typeof(BuildEditionTests).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/Cylearun.Launcher/bin", configuration, "net6.0-windows"));
        var module = Path.Combine(folder, "Cylearun.Diagnostics.dll");
        Assert.AreEqual(configuration is "Developer" or "Debug", File.Exists(module), configuration);
        if (configuration != "Debug")
        {
            foreach (var path in Directory.GetFiles(folder, "Cylearun.*.dll"))
            {
                using var stream = File.OpenRead(path);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata) continue;
                var metadata = pe.GetMetadataReader();
                Assert.IsFalse(metadata.AssemblyReferences.Any(handle =>
                    metadata.GetString(metadata.GetAssemblyReference(handle).Name) == "System.Windows.Forms"), path);
            }
        }
        if (configuration != "Developer") return;
        string launcher = Path.Combine(folder, "Cylearun.Launcher.dll");
        StringAssert.Contains(FileVersionInfo.GetVersionInfo(launcher).ProductName, "MOD 开发者版");
        CollectionAssert.AreEqual(Array.Empty<string>(), Directory.GetFiles(folder, "Cylearun.*.pdb"));
    }
}
