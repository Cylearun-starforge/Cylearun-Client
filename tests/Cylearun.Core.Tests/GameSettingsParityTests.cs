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
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CyGameSettings_{Guid.NewGuid():N}");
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
    public void RendererSave_CopiesDllAdditionalFilesAndConfigIfMissing_HonorsCustomWindowedAndReversedBorderless_AndCleansOnlyPreviousRendererFiles()
    {
        SeedRenderersFixture(_tempRoot);
        File.WriteAllText(Path.Combine(_tempRoot, "ruleslc.ini"), "[General]");
        // Unrelated file in game root, plus aqrit.cfg from an uninvolved renderer section, must survive switching.
        File.WriteAllText(Path.Combine(_tempRoot, "keep_me.txt"), "user-note");
        File.WriteAllText(Path.Combine(_tempRoot, "aqrit.cfg"), "keep-unrelated-section-file");

        // 1. Save Reshade (WindowedModeSection=ddraw, WindowedModeKey=windowed, BorderlessWindowedModeKey=border, Reversed=true)
        var settings = new LauncherSettings
        {
            GameDirectory = _tempRoot,
            Renderer = "Reshade",
            ScreenWidth = 1600,
            ScreenHeight = 900,
            WindowedMode = true,
            BorderlessWindowed = false
        };
        YrGameLauncherService.UpdateGameSettings(_tempRoot, settings, isCylearun: true);

        Assert.AreEqual("DLL:reshade-ddraw", File.ReadAllText(Path.Combine(_tempRoot, "ddraw.dll")));
        Assert.AreEqual("ADD:d3d9", File.ReadAllText(Path.Combine(_tempRoot, "d3d9.dll")));
        Assert.AreEqual("ADD:preset", File.ReadAllText(Path.Combine(_tempRoot, "DefaultPreset.ini")));
        Assert.AreEqual("[GENERAL]\r\nTutorialProgress=4\r\n", File.ReadAllText(Path.Combine(_tempRoot, "reshade.ini")));

        var reshadeDdrawIni = IniDocument.LoadFile(Path.Combine(_tempRoot, "ddraw.ini"));
        Assert.AreEqual("4", reshadeDdrawIni.GetValue("GENERAL", "TutorialProgress"));
        Assert.AreEqual("true", reshadeDdrawIni.GetValue("ddraw", "windowed"));
        Assert.AreEqual("true", reshadeDdrawIni.GetValue("ddraw", "border")); // Reversed: Borderless=false -> border=true
        Assert.AreEqual("1600", reshadeDdrawIni.GetValue("ddraw", "width"));
        Assert.AreEqual("900", reshadeDdrawIni.GetValue("ddraw", "height"));

        var ra2Lc = IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2LC.ini"));
        Assert.AreEqual("Reshade", ra2Lc.GetValue("Compatibility", "Renderer"));
        Assert.AreEqual("no", ra2Lc.GetValue("Video", "Video.Windowed"));
        Assert.AreEqual("no", ra2Lc.GetValue("Video", "NoWindowFrame"));

        // User customizes ddraw.ini while staying on Reshade -> copy-if-missing must preserve user's custom key!
        reshadeDdrawIni.SetValue("ddraw", "shader", "crt.glsl");
        reshadeDdrawIni.SaveFile(Path.Combine(_tempRoot, "ddraw.ini"));
        settings.BorderlessWindowed = true;
        YrGameLauncherService.UpdateGameSettings(_tempRoot, settings, isCylearun: true);

        var preserved = IniDocument.LoadFile(Path.Combine(_tempRoot, "ddraw.ini"));
        Assert.AreEqual("crt.glsl", preserved.GetValue("ddraw", "shader"));
        Assert.AreEqual("false", preserved.GetValue("ddraw", "border")); // Reversed: Borderless=true -> border=false

        // 2. Switch from Reshade to DxWnd (non-reversed NoWindowFrame) -> cleans Reshade's declared files ONLY!
        settings.Renderer = "DxWnd";
        settings.WindowedMode = true;
        settings.BorderlessWindowed = true;
        YrGameLauncherService.UpdateGameSettings(_tempRoot, settings, isCylearun: true);

        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "d3d9.dll")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "DefaultPreset.ini")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "reshade.ini")));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "ddraw.ini")));
        Assert.AreEqual("user-note", File.ReadAllText(Path.Combine(_tempRoot, "keep_me.txt")));
        Assert.AreEqual("keep-unrelated-section-file", File.ReadAllText(Path.Combine(_tempRoot, "aqrit.cfg")));

        Assert.AreEqual("DLL:dxwnd-wrapper", File.ReadAllText(Path.Combine(_tempRoot, "ddraw.dll")));
        Assert.AreEqual("ADD:dxwnd-core", File.ReadAllText(Path.Combine(_tempRoot, "dxwnd.dll")));
        var dxwndIni = IniDocument.LoadFile(Path.Combine(_tempRoot, "dxwnd.ini"));
        Assert.AreEqual("Yes", dxwndIni.GetValue("DxWnd", "ClipCursor"));
        Assert.AreEqual("true", dxwndIni.GetValue("DxWnd", "RunInWindow"));
        Assert.AreEqual("true", dxwndIni.GetValue("DxWnd", "NoWindowFrame")); // Non-reversed: Borderless=true -> NoWindowFrame=true
        Assert.AreEqual("DxWnd", IniDocument.LoadFile(Path.Combine(_tempRoot, "RA2LC.ini")).GetValue("Compatibility", "Renderer"));

        // 3. Switch from DxWnd to Default (no custom windowed option) -> cleans DxWnd's ddraw.dll, dxwnd.dll, dxwnd.ini, writes Video.Windowed=yes to RA2LC.ini
        settings.Renderer = "Default";
        YrGameLauncherService.UpdateGameSettings(_tempRoot, settings, isCylearun: true);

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

            // Also test when Evil was recorded as previous [Compatibility] Renderer in RA2LC.ini!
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

        // Verify TOML settings round-trip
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
    public void KeyboardBindings_DecodesGoldenLightConeHotkeys_DetectsConflicts_ResetsDefaults_AndPreservesUnknownKeys()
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
            "CustomOrbitalStrike=74\r\n\r\n" +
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
        Assert.AreEqual(624, new HotkeyChord(112, HotkeyModifiers.Ctrl).EncodedValue);

        var deploy = session.Bindings.Single(b => b.IniName == "DeployObject");
        var stop = session.Bindings.Single(b => b.IniName == "StopObject");
        Assert.AreEqual(68, deploy.CurrentHotkey.EncodedValue);
        Assert.AreEqual(83, stop.CurrentHotkey.EncodedValue);

        // 1. Recording 'S' (83) onto DeployObject warns about conflict with StopObject and does NOT clobber yet
        var conflictAttempt = session.TryAssign("DeployObject", new HotkeyChord(83), replaceConflicts: false);
        Assert.IsFalse(conflictAttempt.Assigned);
        Assert.AreEqual(1, conflictAttempt.Conflicts.Count);
        Assert.AreEqual("StopObject", conflictAttempt.Conflicts[0].IniName);
        StringAssert.Contains(conflictAttempt.WarningMessage, stop.UIName);
        Assert.AreEqual(68, deploy.CurrentHotkey.EncodedValue);
        Assert.AreEqual(83, stop.CurrentHotkey.EncodedValue);

        // Also detects conflict against unknown key CustomOrbitalStrike=74 ('J')
        var unknownConflict = session.TryAssign("DeployObject", new HotkeyChord(74), replaceConflicts: false);
        Assert.IsFalse(unknownConflict.Assigned);
        Assert.IsTrue(unknownConflict.Conflicts.Any(c => c.IniName == "CustomOrbitalStrike" && c.IsUnknownKey));

        // 2. Confirming conflict replacement assigns 'S' (83) to DeployObject and unbinds StopObject (0)
        var confirmed = session.TryAssign("DeployObject", new HotkeyChord(83), replaceConflicts: true);
        Assert.IsTrue(confirmed.Assigned);
        Assert.AreEqual(83, deploy.CurrentHotkey.EncodedValue);
        Assert.AreEqual(0, stop.CurrentHotkey.EncodedValue);

        // 3. Save writes KeyboardMD.ini while preserving unknown keys and sections
        session.Save();
        var savedDoc = IniDocument.LoadFile(Path.Combine(_tempRoot, "KeyboardMD.ini"));
        Assert.AreEqual("83", savedDoc.GetValue("Hotkey", "DeployObject"));
        Assert.AreEqual("0", savedDoc.GetValue("Hotkey", "StopObject"));
        Assert.AreEqual("100", savedDoc.GetValue("Hotkey", "Display Damage Numbers"));
        Assert.AreEqual("74", savedDoc.GetValue("Hotkey", "CustomOrbitalStrike"));
        Assert.AreEqual("42", savedDoc.GetValue("CustomModSection", "PreserveMe"));

        // 4. Reset all to defaults restores DeployObject=68 and StopObject=83 while still preserving CustomOrbitalStrike=74
        session.ResetAllToDefaults();
        session.Save();
        var resetDoc = IniDocument.LoadFile(Path.Combine(_tempRoot, "KeyboardMD.ini"));
        Assert.AreEqual("68", resetDoc.GetValue("Hotkey", "DeployObject"));
        Assert.AreEqual("83", resetDoc.GetValue("Hotkey", "StopObject"));
        Assert.AreEqual("74", resetDoc.GetValue("Hotkey", "CustomOrbitalStrike"));
        Assert.AreEqual("42", resetDoc.GetValue("CustomModSection", "PreserveMe"));
    }

    [TestMethod]
    public void MapEditorLauncher_WritesInstallPathIntoFsIniFirst_ThenStartsConfiguredMapEditor()
    {
        Directory.CreateDirectory(Path.Combine(_tempRoot, "Resources"));
        File.WriteAllText(Path.Combine(_tempRoot, "Resources", "ClientDefinitions.ini"),
            "[Settings]\r\nMapEditorExePath=Map Editor/RunFA2Ext.bat\r\nFSIniPath=Map Editor/FinalAlert.ini\r\n");

        string editorDir = Path.Combine(_tempRoot, "Map Editor");
        Directory.CreateDirectory(editorDir);
        string batPath = Path.Combine(editorDir, "RunFA2Ext.bat");
        File.WriteAllText(batPath, "@echo off\r\n");
        string fsIniPath = Path.Combine(editorDir, "FinalAlert.ini");
        File.WriteAllText(fsIniPath, "[FinalAlert]\r\nCustomSetting=KeepMe\r\n", Encoding.ASCII);

        string expectedInstallDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_tempRoot)) + Path.DirectorySeparatorChar;
        ProcessStartInfo? capturedStart = null;
        string? tsExeAtLaunchMoment = null;
        string? yrExeAtLaunchMoment = null;

        var launcher = new MapEditorLauncherService(psi =>
        {
            capturedStart = psi;
            // Verify FinalAlert.ini was ALREADY written BEFORE the process started!
            var iniAtLaunch = IniDocument.LoadFile(fsIniPath);
            tsExeAtLaunchMoment = iniAtLaunch.GetValue("TS", "Exe");
            yrExeAtLaunchMoment = iniAtLaunch.GetValue("YR", "Exe");
        });

        var info = launcher.Inspect(_tempRoot);
        Assert.IsTrue(info.IsConfigured);
        Assert.IsTrue(info.ExecutableExists);

        launcher.Launch(_tempRoot);

        Assert.IsNotNull(capturedStart);
        Assert.AreEqual(Path.GetFullPath(batPath), capturedStart!.FileName);
        Assert.AreEqual(Path.GetFullPath(editorDir), capturedStart.WorkingDirectory);
        Assert.AreEqual(expectedInstallDir, tsExeAtLaunchMoment);
        Assert.AreEqual(expectedInstallDir, yrExeAtLaunchMoment);

        var finalDoc = IniDocument.LoadFile(fsIniPath);
        Assert.AreEqual("KeepMe", finalDoc.GetValue("FinalAlert", "CustomSetting"));
        Assert.AreEqual("yes", finalDoc.GetValue("FinalSun", "FileSearchLikeTS"));
    }

    [TestMethod]
    public void MapEditorLauncher_RejectsEscapingClientDefinitionsPaths()
    {
        Directory.CreateDirectory(Path.Combine(_tempRoot, "Resources"));
        File.WriteAllText(Path.Combine(_tempRoot, "Resources", "ClientDefinitions.ini"),
            "[Settings]\r\nMapEditorExePath=..\\evil.bat\r\nFSIniPath=Map Editor/FinalAlert.ini\r\n");

        var launcher = new MapEditorLauncherService(_ => Assert.Fail("Should never launch escaping path"));
        Assert.ThrowsException<InvalidDataException>(() => launcher.Launch(_tempRoot));
    }

    [TestMethod]
    public void MapEditorAndKeyboardServices_RejectEscapingFsIniKeyboardIniAndReparsePoints()
    {
        Directory.CreateDirectory(Path.Combine(_tempRoot, "Resources"));
        File.WriteAllText(Path.Combine(_tempRoot, "Resources", "ClientDefinitions.ini"),
            "[Settings]\r\nMapEditorExePath=Map Editor/RunFA2Ext.bat\r\nFSIniPath=..\\outside_fa.ini\r\nKeyboardINI=..\\outside_kb.ini\r\n");

        Assert.ThrowsException<InvalidDataException>(() => new MapEditorLauncherService().WriteInstallPathToFsIni(_tempRoot));
        Assert.ThrowsException<InvalidDataException>(() => new KeyboardBindingsService().Load(_tempRoot));

        // Now test valid ClientDefinitions.ini where "Map Editor" directory itself is an NTFS junction escaping game root
        File.WriteAllText(Path.Combine(_tempRoot, "Resources", "ClientDefinitions.ini"),
            "[Settings]\r\nMapEditorExePath=Map Editor/RunFA2Ext.bat\r\nFSIniPath=Map Editor/FinalAlert.ini\r\n");
        string externalEditor = Path.Combine(Path.GetTempPath(), $"CyExtEditor_{Guid.NewGuid():N}");
        Directory.CreateDirectory(externalEditor);
        File.WriteAllText(Path.Combine(externalEditor, "RunFA2Ext.bat"), "@echo off");
        try
        {
            CreateJunction(Path.Combine(_tempRoot, "Map Editor"), externalEditor);
            Assert.ThrowsException<InvalidDataException>(() =>
                new MapEditorLauncherService(_ => Assert.Fail("Must not launch via junction")).Launch(_tempRoot));
            Assert.IsFalse(File.Exists(Path.Combine(externalEditor, "FinalAlert.ini")));
        }
        finally
        {
            if (Directory.Exists(externalEditor)) Directory.Delete(externalEditor, true);
        }
    }

    [TestMethod]
    public void RendererAndHotkeys_HandleReadOnlyDdrawSubfolderConfigAndSingleCommandReset()
    {
        SeedRenderersFixture(_tempRoot);
        File.WriteAllText(Path.Combine(_tempRoot, "ruleslc.ini"), "[General]");

        // Pre-existing read-only ddraw.dll (as left behind by legacy XNA hardlink behavior)
        string existingDdraw = Path.Combine(_tempRoot, "ddraw.dll");
        File.WriteAllText(existingDdraw, "legacy-readonly");
        File.SetAttributes(existingDdraw, FileAttributes.ReadOnly);

        var rendererSvc = new RendererService();
        var applied = rendererSvc.ApplyRenderer(_tempRoot, "DDWrapper", false, false, 1280, 720, RendererOsVersion.WIN810);
        Assert.AreEqual("DDWrapper", applied.InternalName);
        Assert.AreEqual("DLL:ddwrapper", File.ReadAllText(existingDdraw));
        Assert.AreEqual("RealDDrawPath=system\r\n", File.ReadAllText(Path.Combine(_tempRoot, "aqrit.cfg")));

        // Switch away from DDWrapper -> cleans aqrit.cfg and ddraw.dll
        rendererSvc.ApplyRenderer(_tempRoot, "Default", false, false, 1280, 720, RendererOsVersion.WIN810);
        Assert.IsFalse(File.Exists(existingDdraw));
        Assert.IsFalse(File.Exists(Path.Combine(_tempRoot, "aqrit.cfg")));

        // Single-command hotkey reset unbinds a squatter occupying its default key
        var session = new KeyboardBindingsService().Load(_tempRoot);
        session.TryAssign("GuardObject", new HotkeyChord(68), replaceConflicts: true); // 'D' (DeployObject's default)
        Assert.AreEqual(0, session.Bindings.Single(b => b.IniName == "DeployObject").CurrentHotkey.EncodedValue);
        Assert.AreEqual(68, session.Bindings.Single(b => b.IniName == "GuardObject").CurrentHotkey.EncodedValue);

        session.ResetCommand("DeployObject");
        Assert.AreEqual(68, session.Bindings.Single(b => b.IniName == "DeployObject").CurrentHotkey.EncodedValue);
        Assert.AreEqual(0, session.Bindings.Single(b => b.IniName == "GuardObject").CurrentHotkey.EncodedValue);

        // Exclusively locked RA2LC.ini never throws when hydrating UI defaults
        string ra2LcPath = Path.Combine(_tempRoot, "RA2LC.ini");
        using var exclusiveLock = new FileStream(ra2LcPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var fallbackDefaults = YrGameLauncherService.ReadModProfileDefaults(_tempRoot);
        Assert.AreEqual(2, fallbackDefaults.DetailLevel);
        Assert.IsTrue(fallbackDefaults.ShowDesignatorRange);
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
