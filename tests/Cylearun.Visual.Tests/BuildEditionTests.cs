using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Resources;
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
            "Tabs 路径与协议,规则叠加,规则来源查询,测试图与测试关,Spawn / 地图与存档,联机与 IRC 监控,多边形热区",
            "Overlays ConYard Start.ini,DebugMode.ini,NoSpawnPreview.ini",
            @"CustomAdded INI\Custom\ExtraLight.ini",
            "SpawnIni [Settings] True",
            "SpawnMap StartInMultiplayer.WithConst=yes Ambient=0.200000 ExportGuard=True",
            "CampaignMapPreviewGuard True",
            "TestScenarios Listed=True Launched=True",
            "CyExternalSaveAndPalette CySave=True EmptyPalette=True",
            "PreviewFallbackGuard UnindexedLaunch=True PreviewRefused=True",
            "RuleHashChanged True",
            "RuleSourceUI True",
            "LockedOpenSafe True",
            "F12Bubbling True",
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
            // Verify compiled WPF BAML contains the unified DiagnosticsWindow and omits deleted DeveloperWindow.
            var bamlNames = ReadEmbeddedResourceKeys(module, "Cylearun.Diagnostics.g.resources");
            CollectionAssert.Contains(bamlNames, "diagnosticswindow.baml");
            CollectionAssert.DoesNotContain(bamlNames, "developerwindow.baml");
        }

        using (var coreStream = File.OpenRead(Path.Combine(folder, "Cylearun.Core.dll")))
        using (var corePe = new PEReader(coreStream))
        {
            var coreMeta = corePe.GetMetadataReader();
            Assert.AreEqual(hasDiagnostics, coreMeta.TypeDefinitions.Any(handle =>
                coreMeta.GetString(coreMeta.GetTypeDefinition(handle).Name) is
                    "RuleOverlayCatalog" or "RuleOverlayEntry" or "RuleSourceTrace" or "RuleLayerEntry" or "RuleLayerKind"));
            Assert.AreEqual(hasDiagnostics, coreMeta.MethodDefinitions.Any(handle =>
                coreMeta.GetString(coreMeta.GetMethodDefinition(handle).Name) is "QuerySource" or "LoadUnindexedDiagnosticMaps"));
            var matchRuleType = coreMeta.TypeDefinitions.Select(coreMeta.GetTypeDefinition)
                .Single(t => coreMeta.GetString(t.Name) == "MatchRuleFiles");
            int loadOverloads = matchRuleType.GetMethods().Select(coreMeta.GetMethodDefinition)
                .Count(m => coreMeta.GetString(m.Name) == "Load");
            Assert.AreEqual(hasDiagnostics ? 2 : 1, loadOverloads);
            if (!hasDiagnostics)
                Assert.IsFalse(CoreAssemblyCallsCustomLaunchGetters(corePe, coreMeta));
        }

        if (configuration != "Developer") return;
        string launcher = Path.Combine(folder, "Cylearun.Launcher.dll");
        StringAssert.Contains(FileVersionInfo.GetVersionInfo(launcher).ProductName, "MOD 开发者版");
        CollectionAssert.AreEqual(Array.Empty<string>(), Directory.GetFiles(folder, "Cylearun.*.pdb"));
    }

    private static List<string> ReadEmbeddedResourceKeys(string assemblyPath, string resourceStreamName)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var resource = metadata.ManifestResources.Select(metadata.GetManifestResource)
            .Single(r => metadata.GetString(r.Name) == resourceStreamName);
        int rva = pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress + (int)resource.Offset;
        var section = pe.GetSectionData(rva);
        int length = BitConverter.ToInt32(section.GetContent(0, 4).ToArray(), 0);
        using var mem = new MemoryStream(section.GetContent(4, length).ToArray());
        using var reader = new ResourceReader(mem);
        var keys = new List<string>();
        foreach (DictionaryEntry entry in reader)
            keys.Add(entry.Key.ToString()!);
        return keys;
    }

    private static bool CoreAssemblyCallsCustomLaunchGetters(PEReader pe, MetadataReader meta)
    {
        var oneByte = new System.Reflection.Emit.OpCode[256];
        var twoByte = new System.Reflection.Emit.OpCode[256];
        foreach (var field in typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not System.Reflection.Emit.OpCode op) continue;
            ushort v = unchecked((ushort)op.Value);
            if (v < 0x100) oneByte[v] = op;
            else if ((v & 0xFF00) == 0xFE00) twoByte[v & 0xFF] = op;
        }

        var customGetterTokens = new HashSet<int>();
        var settingsType = meta.TypeDefinitions.Select(meta.GetTypeDefinition)
            .Single(t => meta.GetString(t.Name) == "LauncherSettings");
        foreach (var mh in settingsType.GetMethods())
        {
            string mName = meta.GetString(meta.GetMethodDefinition(mh).Name);
            if (mName is "get_CustomExecutable" or "get_CustomArguments")
                customGetterTokens.Add(System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(mh));
        }

        foreach (var th in meta.TypeDefinitions)
        {
            var td = meta.GetTypeDefinition(th);
            if (meta.GetString(td.Name) == "LauncherSettings") continue;
            foreach (var mh in td.GetMethods())
            {
                var md = meta.GetMethodDefinition(mh);
                if (md.RelativeVirtualAddress == 0) continue;
                var il = pe.GetMethodBody(md.RelativeVirtualAddress).GetILBytes();
                if (il == null) continue;
                int pos = 0;
                while (pos < il.Length)
                {
                    var op = il[pos] == 0xFE ? twoByte[il[++pos]] : oneByte[il[pos]];
                    pos++;
                    switch (op.OperandType)
                    {
                        case System.Reflection.Emit.OperandType.InlineNone: break;
                        case System.Reflection.Emit.OperandType.ShortInlineBrTarget:
                        case System.Reflection.Emit.OperandType.ShortInlineI:
                        case System.Reflection.Emit.OperandType.ShortInlineVar: pos += 1; break;
                        case System.Reflection.Emit.OperandType.InlineVar: pos += 2; break;
                        case System.Reflection.Emit.OperandType.InlineI8:
                        case System.Reflection.Emit.OperandType.InlineR: pos += 8; break;
                        case System.Reflection.Emit.OperandType.InlineSwitch:
                            pos += 4 + 4 * BitConverter.ToInt32(il, pos);
                            break;
                        case System.Reflection.Emit.OperandType.InlineMethod:
                            int token = BitConverter.ToInt32(il, pos);
                            pos += 4;
                            if (customGetterTokens.Contains(token)) return true;
                            break;
                        default: pos += 4; break;
                    }
                }
            }
        }
        return false;
    }
}
