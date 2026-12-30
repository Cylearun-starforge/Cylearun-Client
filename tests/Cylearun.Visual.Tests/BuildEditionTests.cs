using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Visual.Tests;

[TestClass]
public class BuildEditionTests
{
#if DEBUG || DEVELOPER
    [TestMethod]
    public void DiagnosticsAndDeveloperBuildsPreserveLaunchProtocolOverrides()
    {
        CollectionAssert.AreEqual(new[] { "ModUser", "DebugOnly.exe", "-dev" },
            File.ReadAllLines(Path.Combine(VisualTestRun.Output, "ModStartup.txt")));
    }

    [TestMethod]
    public void DiagnosticsWorkbenchOffersInteractiveControlsRuleOverlaysAndSourceQuery()
    {
        CollectionAssert.AreEqual(new[]
        {
            "Tabs 路径与协议,规则叠加,规则来源查询,Spawn / 地图与存档,联机与 IRC 监控,多边形热区",
            "Overlays ConYard Start.ini,DebugMode.ini,NoSpawnPreview.ini",
            @"CustomAdded INI\Custom\ExtraLight.ini",
            "SpawnIni [Settings] True",
            "SpawnMap StartInMultiplayer.WithConst=yes Ambient=0.200000",
            "RuleHashChanged True",
            "RuleSource 1.000000->0.650000->0.200000",
            "Wireframe True"
        }, File.ReadAllLines(Path.Combine(VisualTestRun.Output, "ModDiagnostics.txt")));
    }
#endif

    [TestMethod]
    public void PlayerBuildOmitsDiagnosticsAndAllBuildsOmitWindowsForms()
    {
        var configuration = typeof(BuildEditionTests).Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/Cylearun.Launcher/bin", configuration, "net6.0-windows"));
        var module = Path.Combine(folder, "Cylearun.Diagnostics.dll");
        bool hasDiagnostics = configuration is "Developer" or "Debug";
        Assert.AreEqual(hasDiagnostics, File.Exists(module), configuration);

        foreach (var path in Directory.GetFiles(folder, "Cylearun.*.dll"))
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) continue;
            var metadata = pe.GetMetadataReader();
            Assert.IsFalse(metadata.AssemblyReferences.Any(handle =>
                metadata.GetString(metadata.GetAssemblyReference(handle).Name) == "System.Windows.Forms"), path);
            if (!hasDiagnostics)
            {
                Assert.IsFalse(metadata.AssemblyReferences.Any(handle =>
                    metadata.GetString(metadata.GetAssemblyReference(handle).Name) == "Cylearun.Diagnostics"), path);
            }
        }

        if (hasDiagnostics)
        {
            using var diagStream = File.OpenRead(module);
            using var diagPe = new PEReader(diagStream);
            var diagMeta = diagPe.GetMetadataReader();
            Assert.IsFalse(diagMeta.TypeDefinitions.Any(handle =>
                diagMeta.GetString(diagMeta.GetTypeDefinition(handle).Name) == "DeveloperWindow"));
        }

        if (configuration != "Developer") return;
        string launcher = Path.Combine(folder, "Cylearun.Launcher.dll");
        StringAssert.Contains(FileVersionInfo.GetVersionInfo(launcher).ProductName, "MOD 开发者版");
        CollectionAssert.AreEqual(Array.Empty<string>(), Directory.GetFiles(folder, "Cylearun.*.pdb"));
    }
}
