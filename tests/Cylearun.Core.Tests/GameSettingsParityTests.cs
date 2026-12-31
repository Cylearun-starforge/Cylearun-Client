using System.Diagnostics;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class GameSettingsParityTests
{
    private string _tempRoot = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        // Intentionally include spaces in the root path to verify batch/editor & INI path handling under spaces.
        _tempRoot = Path.Combine(Path.GetTempPath(), $"Cy Game Settings {Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (!Directory.Exists(_tempRoot)) return;
        foreach (var fsi in new DirectoryInfo(_tempRoot).GetFileSystemInfos("*", SearchOption.AllDirectories))
        {
            if ((fsi.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (fsi is DirectoryInfo di) di.Delete(false);
                else fsi.Delete();
                continue;
            }
            if ((fsi.Attributes & FileAttributes.ReadOnly) != 0)
                fsi.Attributes &= ~FileAttributes.ReadOnly;
        }
        Directory.Delete(_tempRoot, recursive: true);
    }

    [TestMethod]
    public void RendererCatalog_FiltersRenderersByOperatingSystem_UsingLightConeRenderersIni()
    {
        SeedRenderersFixture(_tempRoot);
        var svc = new RendererService();

        var win10 = svc.LoadCatalog(_tempRoot, osOverride: RendererOsVersion.WIN810);
        Assert.AreEqual("CNC-DDRAW", win10.DefaultRendererName);
        Assert.AreEqual("CNC-DDRAW", win10.SelectedRenderer.InternalName);
        CollectionAssert.AreEqual(
            new[] { "Default", "CNC-DDRAW", "TS_DDRAW", "TS_DDRAW-GDI", "DxWnd", "DDrawCompat", "Reshade" },
            win10.AllowedRenderers.Select(r => r.InternalName).ToArray());

        var win7 = svc.LoadCatalog(_tempRoot, osOverride: RendererOsVersion.WIN7);
        Assert.AreEqual("Default", win7.DefaultRendererName);
        CollectionAssert.DoesNotContain(win7.AllowedRenderers.Select(r => r.InternalName).ToArray(), "Software");
        CollectionAssert.Contains(win7.AllowedRenderers.Select(r => r.InternalName).ToArray(), "DDrawCompat");

        var winXp = svc.LoadCatalog(_tempRoot, osOverride: RendererOsVersion.WINXP);
        Assert.AreEqual("Default", winXp.DefaultRendererName);
        CollectionAssert.Contains(winXp.AllowedRenderers.Select(r => r.InternalName).ToArray(), "Software");
        CollectionAssert.DoesNotContain(winXp.AllowedRenderers.Select(r => r.InternalName).ToArray(), "DDrawCompat");
    }

    [TestMethod]
    public void RendererSave_PreservesSharedConfigAcrossSwitches_CleansOnlyStaleFiles_AndOrdinaryLaunchNeverOverwritesPresets()
    {
        SeedRenderersFixture(_tempRoot);
        File.WriteAllText(Path.Combine(_tempRoot, "ruleslc.ini"), "[General]");
        File.WriteAllText(Path.Combine(_tempRoot, "keep_me.txt"), "user-note");
        File.WriteAllText(Path.Combine(_tempRoot, "aqrit.cfg"), "keep-unrelated-section-file");

        // 1. Explicit Save of Reshade installs DLL + AdditionalFiles + ddraw.ini copy-if-missing
        var settings = new LauncherSettings
        {
            GameDirectory = _tempRoot,
            Renderer = "Reshade",
            ScreenWidth = 1600,
            ScreenHeight = 900,
            WindowedMode = true,
            BorderlessWindowed = false
        };
        YrGameLauncherService.SaveGameSettings(_tempRoot, settings, RendererOsVersion.WIN810);

        Assert.AreEqual("DLL:reshade-ddraw", File.ReadAllText(Path.Combine(_tempRoot, "ddraw.dll")));
        Assert.AreEqual("ADD:d3d9", File.ReadAllText(Path.Combine(_tempRoot, "d3d9.dll")));
        Assert.AreEqual("ADD:preset", File.ReadAllText(Path.Combine(_tempRoot, "DefaultPreset.ini")));
        Assert.AreEqual("[GENERAL]\r\nTutorialProgress=4\r\n", File.ReadAllText(Path.Combine(_tempRoot, "reshade.ini")));

        var reshadeDdrawIni = IniDocument.LoadFile(Path.Combine(_tempRoot, "ddraw.ini"));
        Assert.AreEqual("4", reshadeDdrawIni.GetValue("GENERAL", "TutorialProgress"));
        Assert.AreEqual("true", reshadeDdrawIni.GetValue("ddraw", "windowed"));
        Assert.AreEqual("true", reshadeDdrawIni.GetValue("ddraw", "border"));
        Assert.AreEqual("1600", reshadeDdrawIni.GetValue("ddraw", "width"));
        Assert.AreEqual("900", reshadeDdrawIni.GetValue("ddraw", "height"));

        var ra2Lc = IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2LC.ini"));
        Assert.AreEqual("Reshade", ra2Lc.GetValue("Compatibility", "Renderer"));
        Assert.AreEqual("no", ra2Lc.GetValue("Video", "Video.Windowed"));
        Assert.AreEqual("no", ra2Lc.GetValue("Video", "NoWindowFrame"));

        // Player modifies DefaultPreset.ini, reshade.ini, and ddraw.ini; ordinary launch sync (UpdateGameSettings)
        // must NEVER overwrite DefaultPreset.ini / reshade.ini, even if Resources DLLs are absent!
        File.WriteAllText(Path.Combine(_tempRoot, "DefaultPreset.ini"), "PLAYER-CUSTOM-PRESET");
        File.WriteAllText(Path.Combine(_tempRoot, "reshade.ini"), "PLAYER-CUSTOM-RESHADE");
        reshadeDdrawIni.SetValue("ddraw", "shader", "crt.glsl");
        reshadeDdrawIni.SaveFile(Path.Combine(_tempRoot, "ddraw.ini"));
        settings.BorderlessWindowed = true;
        YrGameLauncherService.UpdateGameSettings(_tempRoot, settings, isCylearun: true);

        Assert.AreEqual("PLAYER-CUSTOM-PRESET", File.ReadAllText(Path.Combine(_tempRoot, "DefaultPreset.ini")));
        Assert.AreEqual("PLAYER-CUSTOM-RESHADE", File.ReadAllText(Path.Combine(_tempRoot, "reshade.ini")));
        Assert.AreEqual("false", IniDocument.LoadFile(Path.Combine(_tempRoot, "ddraw.ini")).GetValue("ddraw", "border"));

        // 2. Switch Reshade -> CNC-DDRAW (BOTH declare ConfigFileName=ddraw.ini!):
        // removes Reshade's stale AdditionalFiles (d3d9.dll, DefaultPreset.ini, reshade.ini) while PRESERVING shared ddraw.ini!
        settings.Renderer = "CNC-DDRAW";
        YrGameLauncherService.SaveGameSettings(_tempRoot, settings, RendererOsVersion.WIN810);

        Assert.AreEqual("DLL:cnc-ddraw", File.ReadAllText(Path.Combine(_tempRoot, "ddraw.dll")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "d3d9.dll")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "DefaultPreset.ini")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "reshade.ini")));
        var sharedDdrawAfterCnc = IniDocument.LoadFile(Path.Combine(_tempRoot, "ddraw.ini"));
        Assert.AreEqual("crt.glsl", sharedDdrawAfterCnc.GetValue("ddraw", "shader"));

        // 3. Switch TS_DDRAW <-> TS_DDRAW-GDI (both use ddraw.ini + identical DLL):
        // preserves user's shader=crt.glsl while transferring [ddraw] Renderer=opengl <-> gdi in both directions!
        settings.Renderer = "TS_DDRAW";
        YrGameLauncherService.SaveGameSettings(_tempRoot, settings, RendererOsVersion.WIN810);
        var afterTsOpenGl = IniDocument.LoadFile(Path.Combine(_tempRoot, "ddraw.ini"));
        Assert.AreEqual("crt.glsl", afterTsOpenGl.GetValue("ddraw", "shader"));
        Assert.AreEqual("opengl", afterTsOpenGl.GetValue("ddraw", "Renderer"));

        settings.Renderer = "TS_DDRAW-GDI";
        YrGameLauncherService.SaveGameSettings(_tempRoot, settings, RendererOsVersion.WIN810);
        var afterTsGdi = IniDocument.LoadFile(Path.Combine(_tempRoot, "ddraw.ini"));
        Assert.AreEqual("crt.glsl", afterTsGdi.GetValue("ddraw", "shader"));
        Assert.AreEqual("gdi", afterTsGdi.GetValue("ddraw", "Renderer"));

        settings.Renderer = "TS_DDRAW";
        YrGameLauncherService.SaveGameSettings(_tempRoot, settings, RendererOsVersion.WIN810);
        var backToOpenGl = IniDocument.LoadFile(Path.Combine(_tempRoot, "ddraw.ini"));
        Assert.AreEqual("crt.glsl", backToOpenGl.GetValue("ddraw", "shader"));
        Assert.AreEqual("opengl", backToOpenGl.GetValue("ddraw", "Renderer"));

        // 4. Switch TS_DDRAW-GDI -> DxWnd (ConfigFileName changes ddraw.ini -> dxwnd.ini):
        // now ddraw.ini IS stale and removed, while keep_me.txt and aqrit.cfg survive!
        settings.Renderer = "DxWnd";
        settings.WindowedMode = true;
        settings.BorderlessWindowed = true;
        YrGameLauncherService.SaveGameSettings(_tempRoot, settings, RendererOsVersion.WIN810);

        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "ddraw.ini")));
        Assert.AreEqual("user-note", File.ReadAllText(Path.Combine(_tempRoot, "keep_me.txt")));
        Assert.AreEqual("keep-unrelated-section-file", File.ReadAllText(Path.Combine(_tempRoot, "aqrit.cfg")));
        Assert.AreEqual("DLL:dxwnd-wrapper", File.ReadAllText(Path.Combine(_tempRoot, "ddraw.dll")));
        Assert.AreEqual("ADD:dxwnd-core", File.ReadAllText(Path.Combine(_tempRoot, "dxwnd.dll")));
        var dxwndIni = IniDocument.LoadFile(Path.Combine(_tempRoot, "dxwnd.ini"));
        Assert.AreEqual("Yes", dxwndIni.GetValue("DxWnd", "ClipCursor"));
        Assert.AreEqual("true", dxwndIni.GetValue("DxWnd", "RunInWindow"));
        Assert.AreEqual("true", dxwndIni.GetValue("DxWnd", "NoWindowFrame"));

        // 5. Switch DxWnd -> Default cleans DxWnd's ddraw.dll, dxwnd.dll, dxwnd.ini and writes Video.Windowed=yes to RA2LC.ini
        settings.Renderer = "Default";
        YrGameLauncherService.SaveGameSettings(_tempRoot, settings, RendererOsVersion.WIN810);

        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "ddraw.dll")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "dxwnd.dll")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "dxwnd.ini")));
        ra2Lc = IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2LC.ini"));
        Assert.AreEqual("Default", ra2Lc.GetValue("Compatibility", "Renderer"));
        Assert.AreEqual("yes", ra2Lc.GetValue("Video", "Video.Windowed"));
        Assert.AreEqual("yes", ra2Lc.GetValue("Video", "NoWindowFrame"));
    }

    [DataTestMethod]
    [DataRow("..\\outside.dll", "ddraw.ini", "")]
    [DataRow("Compatibility\\DLL\\cnc-ddraw.dll", "..\\outside.ini", "")]
    [DataRow("Compatibility\\DLL\\cnc-ddraw.dll", "ddraw.ini", "..\\outside.txt")]
    public void RendererSave_RejectsPathsEscapingGameRootOrResources_InTargetOrPreviousRenderer(
        string evilDll, string evilConfig, string evilAdditional)
    {
        string parentCanary = Path.Combine(Path.GetDirectoryName(_tempRoot)!, $"canary_{Guid.NewGuid():N}.txt");
        File.WriteAllText(parentCanary, "untouched");
        try
        {
            SeedRenderersFixture(_tempRoot);
            string renderersPath = Path.Combine(_tempRoot, "Resources", "Renderers.ini");
            File.AppendAllText(renderersPath,
                $"\r\n[Evil]\r\nUIName=Evil\r\nDLLName={evilDll}\r\nConfigFileName={evilConfig}\r\nAdditionalFiles={evilAdditional}\r\n");

            var svc = new RendererService();
            Assert.ThrowsException<InvalidDataException>(() =>
                svc.ApplyRenderer(_tempRoot, "Evil", true, false, 1280, 720, RendererOsVersion.WIN810));

            File.WriteAllText(Path.Combine(_tempRoot, "ruleslc.ini"), "[General]");
            File.WriteAllText(Path.Combine(_tempRoot, "RA2LC.ini"), "[Compatibility]\r\nRenderer=Evil\r\n");
            Assert.ThrowsException<InvalidDataException>(() =>
                svc.ApplyRenderer(_tempRoot, "Default", true, false, 1280, 720, RendererOsVersion.WIN810));

            Assert.AreEqual("untouched", File.ReadAllText(parentCanary));
        }
        finally
        {
            if (File.Exists(parentCanary)) File.Delete(parentCanary);
        }
    }

    [TestMethod]
    public void RendererSave_RejectsReparsePointsInsideResourcesOrGameRoot()
    {
        SeedRenderersFixture(_tempRoot);
        string externalDir = Path.Combine(Path.GetTempPath(), $"CyExternalTarget_{Guid.NewGuid():N}");
        Directory.CreateDirectory(externalDir);
        File.WriteAllText(Path.Combine(externalDir, "secret.dll"), "OUTSIDE");
        try
        {
            string junctionInResources = Path.Combine(_tempRoot, "Resources", "LinkedDir");
            CreateJunction(junctionInResources, externalDir);
            File.AppendAllText(Path.Combine(_tempRoot, "Resources", "Renderers.ini"),
                "\r\n[LinkedRenderer]\r\nUIName=Linked\r\nDLLName=LinkedDir\\secret.dll\r\n");

            var svc = new RendererService();
            Assert.ThrowsException<InvalidDataException>(() =>
                svc.ApplyRenderer(_tempRoot, "LinkedRenderer", false, false, 1280, 720, RendererOsVersion.WIN810));
            Assert.AreEqual("OUTSIDE", File.ReadAllText(Path.Combine(externalDir, "secret.dll")));
        }
        finally
        {
            if (Directory.Exists(externalDir)) Directory.Delete(externalDir, true);
        }
    }

    [DataTestMethod]
    [DataRow(true, "RA2LC.ini")]
    [DataRow(false, "RA2CY.ini")]
    public void UpdateGameSettings_WritesPhobosOptionsDetailSeparateVoiceAndMusicSettings_ToLcAndCyProfiles(
        bool lightCone, string expectedFileName)
    {
        File.WriteAllText(Path.Combine(_tempRoot, lightCone ? "ruleslc.ini" : "rulescy.ini"), "[General]");
        string iniPath = Path.Combine(_tempRoot, expectedFileName);
        File.WriteAllText(iniPath, "[Channels]\r\nLC=True\r\n[Phobos]\r\nToolTipBlur=true\r\n");

        var settings = new LauncherSettings
        {
            GameDirectory = _tempRoot,
            ScreenWidth = 1920,
            ScreenHeight = 1080,
            MusicVolumePercent = 45,
            SoundVolumePercent = 80,
            VoiceVolumePercent = 25,
            InGameMusic = false,
            IsScoreRepeat = true,
            IsScoreShuffle = false,
            DetailLevel = 1,
            ToolTips = false,
            SidebarCameoText = false,
            ShowDesignatorRange = true,
            ScrollRate = 5,
            UnitActionLines = false
        };

        YrGameLauncherService.UpdateGameSettings(_tempRoot, settings, isCylearun: true);

        var doc = IniDocument.LoadFile(iniPath);
        Assert.AreEqual("True", doc.GetValue("Channels", "LC"));
        Assert.AreEqual("true", doc.GetValue("Phobos", "ToolTipBlur"));
        Assert.AreEqual("True", doc.GetValue("Phobos", "ShowDesignatorRange"));
        Assert.AreEqual("False", doc.GetValue("Options", "ToolTips"));
        Assert.AreEqual("no", doc.GetValue("Options", "SidebarCameoText"));
        Assert.AreEqual("1", doc.GetValue("Options", "DetailLevel"));
        Assert.AreEqual("5", doc.GetValue("Options", "ScrollRate"));
        Assert.AreEqual("no", doc.GetValue("Options", "UnitActionLines"));
        Assert.AreEqual("0.45", doc.GetValue("Audio", "ScoreVolume"));
        Assert.AreEqual("0.80", doc.GetValue("Audio", "SoundVolume"));
        Assert.AreEqual("0.25", doc.GetValue("Audio", "VoiceVolume"));
        Assert.AreEqual("no", doc.GetValue("Audio", "InGameMusic"));
        Assert.AreEqual("yes", doc.GetValue("Audio", "IsScoreRepeat"));
        Assert.AreEqual("False", doc.GetValue("Audio", "IsScoreShuffle"));

        var settingsSvc = new SettingsService(Path.Combine(_tempRoot, "settings.toml"), _tempRoot);
        settingsSvc.Save(settings);
        var reloaded = settingsSvc.Load();
        Assert.AreEqual(25, reloaded.VoiceVolumePercent);
        Assert.AreEqual(false, reloaded.InGameMusic);
        Assert.AreEqual(true, reloaded.IsScoreRepeat);
        Assert.AreEqual(false, reloaded.IsScoreShuffle);
        Assert.AreEqual(1, reloaded.DetailLevel);
        Assert.AreEqual(false, reloaded.ToolTips);
        Assert.AreEqual(false, reloaded.SidebarCameoText);
        Assert.AreEqual(true, reloaded.ShowDesignatorRange);
    }

    [TestMethod]
    public void KeyboardBindings_DecodesGoldenHotkeys_ProtectsUnknownKeysFromDuplicateOrResetClobber_AndPreservesSparseProfiles()
    {
        File.WriteAllText(Path.Combine(_tempRoot, "KeyboardMD.ini"),
            "[Hotkey]\r\n" +
            "CenterView=12\r\n" +
            "Options=27\r\n" +
            "DeployObject=68\r\n" +
            "StopObject=83\r\n" +
            "ScreenCapture=339\r\n" +
            "SetView1=624\r\n" +
            "TeamCenter_1=1073\r\n" +
            "Display Damage Numbers=100\r\n" +
            "CustomOrbitalStrike=74\r\n" +
            "CustomGuardOverride=71\r\n\r\n" +
            "[CustomModSection]\r\n" +
            "PreserveMe=42\r\n");

        var svc = new KeyboardBindingsService();
        var session = svc.Load(_tempRoot);

        Assert.IsTrue(session.Categories.Count >= 4);
        Assert.AreEqual("NumPad5 (NumLock off)", HotkeyChord.FromEncoded(12).DisplayText);
        Assert.AreEqual("Esc", HotkeyChord.FromEncoded(27).DisplayText);
        Assert.AreEqual("SHIFT+S", HotkeyChord.FromEncoded(339).DisplayText);
        Assert.AreEqual("CTRL+F1", HotkeyChord.FromEncoded(624).DisplayText);
        Assert.AreEqual("ALT+1", HotkeyChord.FromEncoded(1073).DisplayText);
        Assert.AreEqual("F12", HotkeyChord.FromEncoded(123).DisplayText);
        Assert.AreEqual(624, new HotkeyChord(112, HotkeyModifiers.Ctrl).EncodedValue);

        var deploy = session.Bindings.Single(b => b.IniName == "DeployObject");
        var stop = session.Bindings.Single(b => b.IniName == "StopObject");
        var guard = session.Bindings.Single(b => b.IniName == "GuardObject");
        Assert.AreEqual(68, deploy.CurrentHotkey.EncodedValue);
        Assert.AreEqual(83, stop.CurrentHotkey.EncodedValue);
        // GuardObject's default is 71 ('G'), which is reserved by unknown key CustomGuardOverride=71 -> must stay unbound (0)!
        Assert.AreEqual(0, guard.CurrentHotkey.EncodedValue);

        // 1. Recording 'S' (83) onto DeployObject warns about replaceable conflict with StopObject
        var conflictAttempt = session.TryAssign("DeployObject", new HotkeyChord(83), replaceConflicts: false);
        Assert.IsFalse(conflictAttempt.Assigned);
        Assert.IsTrue(conflictAttempt.CanReplace);
        Assert.AreEqual("StopObject", conflictAttempt.Conflicts.Single().IniName);
        StringAssert.Contains(conflictAttempt.WarningMessage, stop.UIName);

        // 2. Recording 'J' (74) collides with unknown key CustomOrbitalStrike=74 -> refused even when replaceConflicts=true!
        var unknownAttempt = session.TryAssign("DeployObject", new HotkeyChord(74), replaceConflicts: false);
        Assert.IsFalse(unknownAttempt.Assigned);
        Assert.IsFalse(unknownAttempt.CanReplace);
        Assert.IsFalse(session.TryAssign("DeployObject", new HotkeyChord(74), replaceConflicts: true).Assigned);
        Assert.AreEqual(68, deploy.CurrentHotkey.EncodedValue);

        // 3. Confirming replaceable conflict assigns 'S' (83) to DeployObject and unbinds StopObject (0)
        var confirmed = session.TryAssign("DeployObject", new HotkeyChord(83), replaceConflicts: true);
        Assert.IsTrue(confirmed.Assigned);
        Assert.AreEqual(83, deploy.CurrentHotkey.EncodedValue);
        Assert.AreEqual(0, stop.CurrentHotkey.EncodedValue);

        session.Save();
        var savedDoc = IniDocument.LoadFile(Path.Combine(_tempRoot, "KeyboardMD.ini"));
        Assert.AreEqual("83", savedDoc.GetValue("Hotkey", "DeployObject"));
        Assert.AreEqual("0", savedDoc.GetValue("Hotkey", "StopObject"));
        Assert.AreEqual("74", savedDoc.GetValue("Hotkey", "CustomOrbitalStrike"));
        Assert.AreEqual("71", savedDoc.GetValue("Hotkey", "CustomGuardOverride"));
        Assert.AreEqual("42", savedDoc.GetValue("CustomModSection", "PreserveMe"));

        // 4. ResetAllToDefaults and ResetCommand respect unknown key reservations (71 stays reserved by CustomGuardOverride!)
        session.ResetAllToDefaults();
        session.ResetCommand("GuardObject");
        Assert.AreEqual(68, deploy.CurrentHotkey.EncodedValue);
        Assert.AreEqual(83, stop.CurrentHotkey.EncodedValue);
        Assert.AreEqual(0, guard.CurrentHotkey.EncodedValue);

        // 5. Two-pass loading preserves sparse explicit bindings (e.g. DeployObject=81 'Q' and StopObject=68 'D')
        // instead of letting earlier catalog items (StructureTab default 81, DeployObject default 68) steal them!
        string sparseRoot = Directory.CreateDirectory(Path.Combine(_tempRoot, "SparseProfile")).FullName;
        File.WriteAllText(Path.Combine(sparseRoot, "KeyboardMD.ini"), "[Hotkey]\r\nDeployObject=81\r\nStopObject=68\r\n");
        var sparseSession = svc.Load(sparseRoot);
        Assert.AreEqual(81, sparseSession.Bindings.Single(b => b.IniName == "DeployObject").CurrentHotkey.EncodedValue);
        Assert.AreEqual(68, sparseSession.Bindings.Single(b => b.IniName == "StopObject").CurrentHotkey.EncodedValue);
        Assert.AreEqual(0, sparseSession.Bindings.Single(b => b.IniName == "StructureTab").CurrentHotkey.EncodedValue);
        sparseSession.Save();
        var sparseSaved = IniDocument.LoadFile(Path.Combine(sparseRoot, "KeyboardMD.ini"));
        Assert.AreEqual("81", sparseSaved.GetValue("Hotkey", "DeployObject"));
        Assert.AreEqual("68", sparseSaved.GetValue("Hotkey", "StopObject"));
        Assert.AreEqual("0", sparseSaved.GetValue("Hotkey", "StructureTab"));

        // 6. Save() re-validates the path against original root (blocks post-load junction swap!)
        string customKbRoot = Directory.CreateDirectory(Path.Combine(_tempRoot, "PostLoadSwap")).FullName;
        Directory.CreateDirectory(Path.Combine(customKbRoot, "Resources"));
        Directory.CreateDirectory(Path.Combine(customKbRoot, "Sub"));
        File.WriteAllText(Path.Combine(customKbRoot, "Resources", "ClientDefinitions.ini"),
            "[Settings]\r\nKeyboardINI=Sub/KeyboardMD.ini\r\n");
        var swapSession = svc.Load(customKbRoot);
        Directory.Delete(Path.Combine(customKbRoot, "Sub"), true);
        string outsideDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"CyKbOut_{Guid.NewGuid():N}")).FullName;
        try
        {
            CreateJunction(Path.Combine(customKbRoot, "Sub"), outsideDir);
            Assert.ThrowsException<InvalidDataException>(() => swapSession.Save());
            Assert.IsFalse(File.Exists(Path.Combine(outsideDir, "KeyboardMD.ini")));
        }
        finally
        {
            if (Directory.Exists(outsideDir)) Directory.Delete(outsideDir, true);
        }
    }

    [TestMethod]
    public void MapEditorLauncher_WritesAnsiFsIniFirst_AndExecutesRealBatchScriptInPathWithSpaces()
    {
        Directory.CreateDirectory(Path.Combine(_tempRoot, "Resources"));
        File.WriteAllText(Path.Combine(_tempRoot, "Resources", "ClientDefinitions.ini"),
            "[Settings]\r\nMapEditorExePath=Map Editor/RunFA2Ext.bat\r\nFSIniPath=Map Editor/FinalAlert.ini\r\n");

        string editorDir = Path.Combine(_tempRoot, "Map Editor");
        Directory.CreateDirectory(editorDir);
        string batPath = Path.Combine(editorDir, "RunFA2Ext.bat");
        string observedPath = Path.Combine(editorDir, "observed_finalalert.ini");
        File.WriteAllText(batPath, "@echo off\r\ncopy /Y \"FinalAlert.ini\" \"observed_finalalert.ini\" >nul\r\n", Encoding.ASCII);

        EncodingInitializer.EnsureRegistered();
        Encoding ansi = Encoding.GetEncoding(0);
        string fsIniPath = Path.Combine(editorDir, "FinalAlert.ini");
        // Include high-byte ANSI characters (or custom setting) to verify symmetric ANSI read/write
        byte[] highByteSample = new byte[] { (byte)'[', (byte)'F', (byte)'i', (byte)'n', (byte)'a', (byte)'l', (byte)'A', (byte)'l', (byte)'e', (byte)'r', (byte)'t', (byte)']', (byte)'\r', (byte)'\n', (byte)'N', (byte)'o', (byte)'t', (byte)'e', (byte)'=', 0xC4, 0xE3, (byte)'\r', (byte)'\n' };
        string expectedNote = ansi.GetString(new byte[] { 0xC4, 0xE3 });
        File.WriteAllBytes(fsIniPath, highByteSample);

        string expectedInstallDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_tempRoot)) + Path.DirectorySeparatorChar;
        var launcher = new MapEditorLauncherService();

        var info = launcher.Inspect(_tempRoot);
        Assert.IsTrue(info.IsConfigured);
        Assert.IsTrue(info.ExecutableExists);

        var launched = launcher.Launch(_tempRoot);
        using (launched.Process)
        {
            Assert.IsTrue(launched.Process.WaitForExit(10000), "Map editor batch script timed out.");
            Assert.AreEqual(0, launched.Process.ExitCode);
        }

        // Verify the real batch process observed FinalAlert.ini ALREADY populated at launch time!
        Assert.IsTrue(File.Exists(observedPath), "Batch script did not observe FinalAlert.ini in WorkingDirectory.");
        var observedDoc = IniDocument.Parse(File.ReadAllText(observedPath, ansi));
        Assert.AreEqual(expectedInstallDir, observedDoc.GetValue("TS", "Exe"));
        Assert.AreEqual(expectedInstallDir, observedDoc.GetValue("YR", "Exe"));
        Assert.AreEqual(expectedNote, observedDoc.GetValue("FinalAlert", "Note"));
        Assert.AreEqual("yes", observedDoc.GetValue("FinalSun", "FileSearchLikeTS"));
    }

    [TestMethod]
    public void MapEditorAndKeyboardServices_RejectEscapingPathsAndReparsePoints()
    {
        Directory.CreateDirectory(Path.Combine(_tempRoot, "Resources"));
        File.WriteAllText(Path.Combine(_tempRoot, "Resources", "ClientDefinitions.ini"),
            "[Settings]\r\nMapEditorExePath=..\\evil.bat\r\nFSIniPath=Map Editor/FinalAlert.ini\r\n");
        Assert.ThrowsException<InvalidDataException>(() => new MapEditorLauncherService().Launch(_tempRoot));

        File.WriteAllText(Path.Combine(_tempRoot, "Resources", "ClientDefinitions.ini"),
            "[Settings]\r\nMapEditorExePath=Map Editor/RunFA2Ext.bat\r\nFSIniPath=..\\outside_fa.ini\r\nKeyboardINI=..\\outside_kb.ini\r\n");
        Assert.ThrowsException<InvalidDataException>(() => new MapEditorLauncherService().WriteInstallPathToFsIni(_tempRoot));
        Assert.ThrowsException<InvalidDataException>(() => new KeyboardBindingsService().Load(_tempRoot));

        File.WriteAllText(Path.Combine(_tempRoot, "Resources", "ClientDefinitions.ini"),
            "[Settings]\r\nMapEditorExePath=Map Editor/RunFA2Ext.bat\r\nFSIniPath=Map Editor/FinalAlert.ini\r\n");
        string externalEditor = Path.Combine(Path.GetTempPath(), $"CyExtEditor_{Guid.NewGuid():N}");
        Directory.CreateDirectory(externalEditor);
        File.WriteAllText(Path.Combine(externalEditor, "RunFA2Ext.bat"), "@echo off");
        try
        {
            CreateJunction(Path.Combine(_tempRoot, "Map Editor"), externalEditor);
            Assert.ThrowsException<InvalidDataException>(() => new MapEditorLauncherService().Launch(_tempRoot));
            Assert.IsFalse(File.Exists(Path.Combine(externalEditor, "FinalAlert.ini")));
        }
        finally
        {
            if (Directory.Exists(externalEditor)) Directory.Delete(externalEditor, true);
        }
    }

    [TestMethod]
    public void RendererAndHotkeys_HandleReadOnlyDdrawSubfolderConfigLockedIniAndSingleCommandReset()
    {
        SeedRenderersFixture(_tempRoot);
        File.WriteAllText(Path.Combine(_tempRoot, "ruleslc.ini"), "[General]");

        string existingDdraw = Path.Combine(_tempRoot, "ddraw.dll");
        File.WriteAllText(existingDdraw, "legacy-readonly");
        File.SetAttributes(existingDdraw, FileAttributes.ReadOnly);

        var rendererSvc = new RendererService();
        var applied = rendererSvc.ApplyRenderer(_tempRoot, "DDWrapper", false, false, 1280, 720, RendererOsVersion.WIN810);
        Assert.AreEqual("DDWrapper", applied.InternalName);
        Assert.AreEqual("DLL:ddwrapper", File.ReadAllText(existingDdraw));
        Assert.AreEqual("RealDDrawPath=system\r\n", File.ReadAllText(Path.Combine(_tempRoot, "aqrit.cfg")));

        rendererSvc.ApplyRenderer(_tempRoot, "Default", false, false, 1280, 720, RendererOsVersion.WIN810);
        Assert.IsFalse(File.Exists(existingDdraw));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "aqrit.cfg")));

        var session = new KeyboardBindingsService().Load(_tempRoot);
        session.TryAssign("GuardObject", new HotkeyChord(68), replaceConflicts: true);
        Assert.AreEqual(0, session.Bindings.Single(b => b.IniName == "DeployObject").CurrentHotkey.EncodedValue);
        Assert.AreEqual(68, session.Bindings.Single(b => b.IniName == "GuardObject").CurrentHotkey.EncodedValue);

        session.ResetCommand("DeployObject");
        Assert.AreEqual(68, session.Bindings.Single(b => b.IniName == "DeployObject").CurrentHotkey.EncodedValue);
        Assert.AreEqual(0, session.Bindings.Single(b => b.IniName == "GuardObject").CurrentHotkey.EncodedValue);

        string ra2LcPath = Path.Combine(_tempRoot, "RA2LC.ini");
        using var exclusiveLock = new FileStream(ra2LcPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var fallbackDefaults = YrGameLauncherService.ReadModProfileDefaults(_tempRoot);
        Assert.AreEqual(2, fallbackDefaults.DetailLevel);
        Assert.IsTrue(fallbackDefaults.ShowDesignatorRange);
    }

    [TestMethod]
    public void RendererSave_StagesSourcesAndRollsBackExistingFiles_OnLockedDllReadOnlyProfileOrMissingConfigTemplate()
    {
        SeedRenderersFixture(_tempRoot);
        File.WriteAllText(Path.Combine(_tempRoot, "ruleslc.ini"), "[General]");

        var svc = new RendererService();
        svc.ApplyRenderer(_tempRoot, "Reshade", true, false, 1280, 720, RendererOsVersion.WIN810);
        File.WriteAllText(Path.Combine(_tempRoot, "DefaultPreset.ini"), "PLAYER-PRESET");

        // 1. Target DxWnd source DLL locked FileShare.None -> fails BEFORE deleting Reshade files!
        string dxwndSrcDll = Path.Combine(_tempRoot, "Resources", "Compatibility", "DLL", "ddraw_dxwnd.dll");
        using (var lockedSource = new FileStream(dxwndSrcDll, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsException<IOException>(() =>
                svc.ApplyRenderer(_tempRoot, "DxWnd", true, false, 1280, 720, RendererOsVersion.WIN810));
        }
        Assert.AreEqual("DLL:reshade-ddraw", File.ReadAllText(Path.Combine(_tempRoot, "ddraw.dll")));
        Assert.AreEqual("PLAYER-PRESET", File.ReadAllText(Path.Combine(_tempRoot, "DefaultPreset.ini")));
        Assert.IsTrue(File.Exists(Path.Combine(_tempRoot, "d3d9.dll")));
        Assert.IsTrue(File.Exists(Path.Combine(_tempRoot, "ddraw.ini")));
        Assert.AreEqual("Reshade", IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2LC.ini")).GetValue("Compatibility", "Renderer"));

        // 2. Read-only pre-existing target dxwnd.ini -> fails MID-TRANSACTION at line 240 AFTER deleting Reshade files
        // and copying DxWnd's ddraw.dll + dxwnd.dll, exercising full RestoreBackups rollback!
        string preExistingDxwndIni = Path.Combine(_tempRoot, "dxwnd.ini");
        File.WriteAllText(preExistingDxwndIni, "[DxWnd]\r\nRunInWindow=False\r\n");
        File.SetAttributes(preExistingDxwndIni, FileAttributes.ReadOnly);
        try
        {
            Assert.ThrowsException<UnauthorizedAccessException>(() =>
                svc.ApplyRenderer(_tempRoot, "DxWnd", true, false, 1280, 720, RendererOsVersion.WIN810));

            Assert.AreEqual("DLL:reshade-ddraw", File.ReadAllText(Path.Combine(_tempRoot, "ddraw.dll")));
            Assert.AreEqual("PLAYER-PRESET", File.ReadAllText(Path.Combine(_tempRoot, "DefaultPreset.ini")));
            Assert.IsTrue(File.Exists(Path.Combine(_tempRoot, "d3d9.dll")));
            Assert.IsTrue(File.Exists(Path.Combine(_tempRoot, "reshade.ini")));
            Assert.IsTrue(File.Exists(Path.Combine(_tempRoot, "ddraw.ini")));
            Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "dxwnd.dll")));
            Assert.AreEqual("[DxWnd]\r\nRunInWindow=False\r\n", File.ReadAllText(preExistingDxwndIni));
            Assert.IsTrue((File.GetAttributes(preExistingDxwndIni) & FileAttributes.ReadOnly) != 0);
            Assert.AreEqual("Reshade", IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2LC.ini")).GetValue("Compatibility", "Renderer"));
        }
        finally
        {
            File.SetAttributes(preExistingDxwndIni, FileAttributes.Normal);
            File.Delete(preExistingDxwndIni);
        }

        // 3. Read-only RA2LC.ini -> also fails cleanly without partial DxWnd install!
        string ra2LcPath = Path.Combine(_tempRoot, "RA2LC.ini");
        File.SetAttributes(ra2LcPath, FileAttributes.ReadOnly);
        try
        {
            Assert.ThrowsException<UnauthorizedAccessException>(() =>
                svc.ApplyRenderer(_tempRoot, "DxWnd", true, false, 1280, 720, RendererOsVersion.WIN810));
        }
        finally
        {
            File.SetAttributes(ra2LcPath, FileAttributes.Normal);
        }
        Assert.AreEqual("DLL:reshade-ddraw", File.ReadAllText(Path.Combine(_tempRoot, "ddraw.dll")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "dxwnd.dll")));
        Assert.AreEqual("Reshade", IniDocument.LoadFile(ra2LcPath).GetValue("Compatibility", "Renderer"));

        // 4. Missing ConfigFileName template when destination ddraw.ini is absent -> fails instead of silently skipping config!
        svc.ApplyRenderer(_tempRoot, "Default", false, false, 1280, 720, RendererOsVersion.WIN810);
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "ddraw.ini")));
        File.Delete(Path.Combine(_tempRoot, "Resources", "Compatibility", "Configs", "ddraw-gdi.ini"));
        Assert.ThrowsException<FileNotFoundException>(() =>
            svc.ApplyRenderer(_tempRoot, "TS_DDRAW-GDI", false, false, 1280, 720, RendererOsVersion.WIN810));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "ddraw.dll")));
    }

    [TestMethod]
    public void ModProfileFilenameIsAuthoritative_AndLaunchPreflightProtectsExistingSpawnAndProfileFiles()
    {
        // Stale ClientDefinitions.ini SettingsFile=ra2md.ini in CY must NOT divert writes away from RA2CY.ini!
        Directory.CreateDirectory(Path.Combine(_tempRoot, "Resources"));
        File.WriteAllText(Path.Combine(_tempRoot, "rulescy.ini"), "[General]");
        File.WriteAllText(Path.Combine(_tempRoot, "Resources", "ClientDefinitions.ini"), "[Settings]\r\nSettingsFile=ra2md.ini\r\n");
        File.WriteAllText(Path.Combine(_tempRoot, "ra2md.ini"), "VANILLA-UNTOUCHED");

        var settings = new LauncherSettings { GameDirectory = _tempRoot, ScreenWidth = 1366, ScreenHeight = 768 };
        YrGameLauncherService.UpdateGameSettings(_tempRoot, settings, isCylearun: true);
        Assert.AreEqual("VANILLA-UNTOUCHED", File.ReadAllText(Path.Combine(_tempRoot, "ra2md.ini")));
        Assert.AreEqual("1366", IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2CY.ini")).GetValue("Video", "ScreenWidth"));

        // Directory named RA2LC.ini in an LC root must return safe defaults from ReadModProfileDefaults (never throw on startup!)
        string dirCollisionRoot = Directory.CreateDirectory(Path.Combine(_tempRoot, "DirCollisionLC")).FullName;
        File.WriteAllText(Path.Combine(dirCollisionRoot, "ruleslc.ini"), "[General]");
        Directory.CreateDirectory(Path.Combine(dirCollisionRoot, "RA2LC.ini"));
        var safeDefaults = YrGameLauncherService.ReadModProfileDefaults(dirCollisionRoot);
        Assert.AreEqual(2, safeDefaults.DetailLevel);

        // Exercise actual LaunchSkirmish AND Launch (ExecuteLaunch) with invalid wrapper (ddraw.ini directory):
        // must fail BEFORE overwriting existing spawn.ini, spawnmap.ini, or RA2CY.ini!
        SeedMinimalPlayableCyRoot(_tempRoot);
        string mapPath = Path.Combine(_tempRoot, "Maps", "arena.map");
        Directory.CreateDirectory(Path.GetDirectoryName(mapPath)!);
        File.WriteAllText(mapPath, "[Basic]\r\nName=Arena\r\n[Map]\r\nSize=0,0,50,50\r\n[Waypoints]\r\n0=12012\r\n1=14014\r\n");
        var parsedMap = new MapCatalogService().TryParseMapFile(mapPath)!;

        string ra2CyBefore = File.ReadAllText(Path.Combine(_tempRoot, "RA2CY.ini"));
        File.WriteAllText(Path.Combine(_tempRoot, "spawn.ini"), "ORIGINAL-SPAWN");
        File.WriteAllText(Path.Combine(_tempRoot, "spawnmap.ini"), "ORIGINAL-MAP");
        Directory.CreateDirectory(Path.Combine(_tempRoot, "ddraw.ini"));
        settings.ScreenWidth = 1920;

        var launcher = new YrGameLauncherService();
        var spawnDoc = IniDocument.Parse("[Settings]\r\nScenario=spawnmap.ini\r\nAlliesAllowed=True\r\n");
        Assert.ThrowsException<InvalidOperationException>(() =>
            launcher.LaunchSkirmish(spawnDoc, settings, parsedMap));
        Assert.AreEqual(ra2CyBefore, File.ReadAllText(Path.Combine(_tempRoot, "RA2CY.ini")));
        Assert.AreEqual("ORIGINAL-SPAWN", File.ReadAllText(Path.Combine(_tempRoot, "spawn.ini")));
        Assert.AreEqual("ORIGINAL-MAP", File.ReadAllText(Path.Combine(_tempRoot, "spawnmap.ini")));

        Assert.ThrowsException<InvalidOperationException>(() =>
            launcher.Launch(spawnDoc, settings, sourceMapPath: mapPath));
        Assert.AreEqual(ra2CyBefore, File.ReadAllText(Path.Combine(_tempRoot, "RA2CY.ini")));
        Assert.AreEqual("ORIGINAL-SPAWN", File.ReadAllText(Path.Combine(_tempRoot, "spawn.ini")));
        Assert.AreEqual("ORIGINAL-MAP", File.ReadAllText(Path.Combine(_tempRoot, "spawnmap.ini")));
    }

    [TestMethod]
    public void RendererWithBorderlessKeyAndEmptyWindowedModeKey_ReadsAndWritesWrapperAndModProfileIndependently()
    {
        SeedRenderersFixture(_tempRoot);
        File.WriteAllText(Path.Combine(_tempRoot, "ruleslc.ini"), "[General]");
        File.AppendAllText(Path.Combine(_tempRoot, "Resources", "Renderers.ini"),
            "\r\n[BorderlessOnly]\r\n" +
            "UIName=BorderlessOnly\r\n" +
            "DLLName=Compatibility\\DLL\\cnc-ddraw.dll\r\n" +
            "ConfigFileName=ddraw.ini\r\n" +
            "ResConfigFileName=Compatibility\\Configs\\cnc-ddraw.ini\r\n" +
            "WindowedModeSection=ddraw\r\n" +
            "WindowedModeKey=\r\n" +
            "BorderlessWindowedModeKey=border\r\n" +
            "IsBorderlessWindowedModeKeyReversed=yes\r\n");

        var settings = new LauncherSettings
        {
            GameDirectory = _tempRoot,
            Renderer = "BorderlessOnly",
            WindowedMode = true,
            BorderlessWindowed = true,
            ScreenWidth = 1440,
            ScreenHeight = 900
        };
        var applied = YrGameLauncherService.SaveGameSettings(_tempRoot, settings, RendererOsVersion.WIN810);
        Assert.IsNotNull(applied);
        Assert.IsFalse(applied.UsesCustomWindowedOption);
        Assert.IsTrue(applied.UsesCustomBorderlessOption);

        var ra2Lc = IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2LC.ini"));
        Assert.AreEqual("yes", ra2Lc.GetValue("Video", "Video.Windowed"));
        Assert.AreEqual("no", ra2Lc.GetValue("Video", "NoWindowFrame"));

        var wrapper = IniDocument.LoadFile(Path.Combine(_tempRoot, "ddraw.ini"));
        Assert.AreEqual("false", wrapper.GetValue("ddraw", "border"));
        Assert.AreEqual("false", wrapper.GetValue("ddraw", "windowed"));
        Assert.AreEqual("1440", wrapper.GetValue("ddraw", "width"));
        Assert.AreEqual("900", wrapper.GetValue("ddraw", "height"));
        Assert.IsFalse(wrapper.GetSection("ddraw")!.ContainsKey(""));

        var svc = new RendererService();
        var readBack = svc.TryReadWrapperWindowedState(_tempRoot, applied);
        Assert.AreEqual((true, true), readBack);

        settings.WindowedMode = false;
        settings.BorderlessWindowed = false;
        YrGameLauncherService.UpdateGameSettings(_tempRoot, settings, isCylearun: true);

        ra2Lc = IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2LC.ini"));
        Assert.AreEqual("no", ra2Lc.GetValue("Video", "Video.Windowed"));
        Assert.AreEqual("no", ra2Lc.GetValue("Video", "NoWindowFrame"));
        wrapper = IniDocument.LoadFile(Path.Combine(_tempRoot, "ddraw.ini"));
        Assert.AreEqual("true", wrapper.GetValue("ddraw", "border"));
        Assert.AreEqual((false, false), svc.TryReadWrapperWindowedState(_tempRoot, applied));

        // When a renderer declares WindowedModeSection + BorderlessWindowedModeKey without ConfigFileName,
        // no wrapper config file exists, so mod profile Video.Windowed and NoWindowFrame must be preserved.
        File.AppendAllText(Path.Combine(_tempRoot, "Resources", "Renderers.ini"),
            "\r\n[NoConfigBorderless]\r\n" +
            "UIName=NoConfigBorderless\r\n" +
            "DLLName=Compatibility\\DLL\\ddraw_ddcompat.dll\r\n" +
            "WindowedModeSection=ddraw\r\n" +
            "BorderlessWindowedModeKey=border\r\n");
        settings.Renderer = "NoConfigBorderless";
        settings.WindowedMode = true;
        settings.BorderlessWindowed = true;
        var noCfgApplied = YrGameLauncherService.SaveGameSettings(_tempRoot, settings, RendererOsVersion.WIN810);
        Assert.IsNotNull(noCfgApplied);
        Assert.IsFalse(noCfgApplied.UsesCustomWindowedOption);
        Assert.IsFalse(noCfgApplied.UsesCustomBorderlessOption);
        ra2Lc = IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2LC.ini"));
        Assert.AreEqual("yes", ra2Lc.GetValue("Video", "Video.Windowed"));
        Assert.AreEqual("yes", ra2Lc.GetValue("Video", "NoWindowFrame"));

        YrGameLauncherService.UpdateGameSettings(_tempRoot, settings, isCylearun: true);
        ra2Lc = IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2LC.ini"));
        Assert.AreEqual("yes", ra2Lc.GetValue("Video", "Video.Windowed"));
        Assert.AreEqual("yes", ra2Lc.GetValue("Video", "NoWindowFrame"));
    }

    private static void SeedMinimalPlayableCyRoot(string root)
    {
        string[] requiredFiles =
        {
            "Syringe.exe", "gamemd.exe", "BINKW32.dll", "Blowfish.dll", "language.mix", "langmd.mix",
            "ra2.mix", "ra2md.mix", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll",
            "Ladder.dll", "rulescy.ini", "artcy.ini"
        };
        foreach (string f in requiredFiles)
        {
            string p = Path.Combine(root, f);
            if (!File.Exists(p)) File.WriteAllText(p, "stub");
        }
        string binDir = Directory.CreateDirectory(Path.Combine(root, "Bin")).FullName;
        File.WriteAllText(Path.Combine(binDir, "CyData01.mix"), "stub");
    }

    private static void SeedRenderersFixture(string gameRoot)
    {
        string res = Path.Combine(gameRoot, "Resources");
        string dllDir = Path.Combine(res, "Compatibility", "DLL");
        string cfgDir = Path.Combine(res, "Compatibility", "Configs");
        Directory.CreateDirectory(dllDir);
        Directory.CreateDirectory(cfgDir);

        File.WriteAllText(Path.Combine(res, "Renderers.ini"),
            "[Renderers]\r\n" +
            "0=Default\r\n" +
            "1=CNC-DDRAW\r\n" +
            "2=TS_DDRAW\r\n" +
            "3=TS_DDRAW-GDI\r\n" +
            "4=DxWnd\r\n" +
            "5=DDrawCompat\r\n" +
            "6=Software\r\n" +
            "7=Reshade\r\n\r\n" +
            "[DefaultRenderer]\r\n" +
            "UNKNOWN=Default\r\n" +
            "WINXP=Default\r\n" +
            "WINVISTA=Default\r\n" +
            "WIN7=Default\r\n" +
            "WIN810=CNC-DDRAW\r\n" +
            "UNIX=Default\r\n\r\n" +
            "[Default]\r\n" +
            "UIName=Default\r\n\r\n" +
            "[CNC-DDRAW]\r\n" +
            "UIName=CnC-DDRAW\r\n" +
            "DLLName=Compatibility\\DLL\\cnc-ddraw.dll\r\n" +
            "ConfigFileName=ddraw.ini\r\n" +
            "ResConfigFileName=Compatibility\\Configs\\cnc-ddraw.ini\r\n" +
            "WindowedModeSection=ddraw\r\n" +
            "WindowedModeKey=windowed\r\n" +
            "BorderlessWindowedModeKey=border\r\n" +
            "IsBorderlessWindowedModeKeyReversed=yes\r\n" +
            "UseQres=false\r\n\r\n" +
            "[TS_DDRAW]\r\n" +
            "UIName=TS-DDraw OpenGL\r\n" +
            "DLLName=Compatibility\\DLL\\ts-ddraw.dll\r\n" +
            "ConfigFileName=ddraw.ini\r\n" +
            "ResConfigFileName=Compatibility\\Configs\\ddraw-opengl.ini\r\n\r\n" +
            "[TS_DDRAW-GDI]\r\n" +
            "UIName=TS-DDraw GDI\r\n" +
            "DLLName=Compatibility\\DLL\\ts-ddraw.dll\r\n" +
            "ConfigFileName=ddraw.ini\r\n" +
            "ResConfigFileName=Compatibility\\Configs\\ddraw-gdi.ini\r\n\r\n" +
            "[DDWrapper]\r\n" +
            "UIName=DDWrapper\r\n" +
            "DLLName=Compatibility\\DLL\\ddwrapper.dll\r\n" +
            "ConfigFileName=Compatibility\\Configs\\aqrit.cfg\r\n\r\n" +
            "[DxWnd]\r\n" +
            "UIName=DxWnd\r\n" +
            "DLLName=Compatibility\\DLL\\ddraw_dxwnd.dll\r\n" +
            "ConfigFileName=dxwnd.ini\r\n" +
            "ResConfigFileName=Compatibility\\Configs\\dxwnd.ini\r\n" +
            "AdditionalFiles=Compatibility\\DLL\\dxwnd.dll\r\n" +
            "WindowedModeSection=DxWnd\r\n" +
            "WindowedModeKey=RunInWindow\r\n" +
            "BorderlessWindowedModeKey=NoWindowFrame\r\n\r\n" +
            "[DDrawCompat]\r\n" +
            "UIName=DDrawCompat\r\n" +
            "DLLName=Compatibility\\DLL\\ddraw_ddcompat.dll\r\n" +
            "DisallowedOperatingSystems=WINXP,UNIX\r\n\r\n" +
            "[Software]\r\n" +
            "UIName=Software\r\n" +
            "DLLName=Compatibility\\DLL\\ddraw_nohw.dll\r\n" +
            "DisallowedOperatingSystems=WINVISTA,WIN7,WIN810\r\n\r\n" +
            "[Reshade]\r\n" +
            "UIName=Reshade\r\n" +
            "DLLName=Compatibility\\DLL\\ddraw.dll\r\n" +
            "AdditionalFiles=d3d9.dll,DefaultPreset.ini,reshade.ini\r\n" +
            "ConfigFileName=ddraw.ini\r\n" +
            "ResConfigFileName=reshade.ini\r\n" +
            "WindowedModeSection=ddraw\r\n" +
            "WindowedModeKey=windowed\r\n" +
            "BorderlessWindowedModeKey=border\r\n" +
            "IsBorderlessWindowedModeKeyReversed=true\r\n");

        File.WriteAllText(Path.Combine(dllDir, "cnc-ddraw.dll"), "DLL:cnc-ddraw");
        File.WriteAllText(Path.Combine(dllDir, "ts-ddraw.dll"), "DLL:ts-ddraw");
        File.WriteAllText(Path.Combine(dllDir, "ddwrapper.dll"), "DLL:ddwrapper");
        File.WriteAllText(Path.Combine(dllDir, "ddraw_dxwnd.dll"), "DLL:dxwnd-wrapper");
        File.WriteAllText(Path.Combine(dllDir, "dxwnd.dll"), "ADD:dxwnd-core");
        File.WriteAllText(Path.Combine(dllDir, "ddraw_ddcompat.dll"), "DLL:ddcompat");
        File.WriteAllText(Path.Combine(dllDir, "ddraw_nohw.dll"), "DLL:software");
        File.WriteAllText(Path.Combine(dllDir, "ddraw.dll"), "DLL:reshade-ddraw");

        File.WriteAllText(Path.Combine(res, "d3d9.dll"), "ADD:d3d9");
        File.WriteAllText(Path.Combine(res, "DefaultPreset.ini"), "ADD:preset");
        File.WriteAllText(Path.Combine(res, "ReShade.ini"), "[GENERAL]\r\nTutorialProgress=4\r\n");

        File.WriteAllText(Path.Combine(cfgDir, "cnc-ddraw.ini"), "[ddraw]\r\nrenderer=auto\r\nwindowed=false\r\nborder=true\r\n");
        File.WriteAllText(Path.Combine(cfgDir, "ddraw-opengl.ini"), "[ddraw]\r\nRenderer=opengl\r\n");
        File.WriteAllText(Path.Combine(cfgDir, "ddraw-gdi.ini"), "[ddraw]\r\nRenderer=gdi\r\n");
        File.WriteAllText(Path.Combine(cfgDir, "aqrit.cfg"), "RealDDrawPath=system\r\n");
        File.WriteAllText(Path.Combine(cfgDir, "dxwnd.ini"), "[DxWnd]\r\nClipCursor=Yes\r\nRunInWindow=True\r\nNoWindowFrame=False\r\n");
    }

    private static void CreateJunction(string linkPath, string targetPath)
    {
        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        string err = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.AreEqual(0, proc.ExitCode, $"mklink /J failed: {err}");
    }
}
