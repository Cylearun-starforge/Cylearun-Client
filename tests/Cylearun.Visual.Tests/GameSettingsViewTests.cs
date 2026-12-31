using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Visual.Tests.VisualTestRun;

namespace Cylearun.Visual.Tests;

[TestClass]
public class GameSettingsViewTests
{
    private sealed record Box(double X, double Y, double Width, double Height)
    {
        public double Right => X + Width;
        public double Bottom => Y + Height;
    }

    private sealed record SettingsLayout(double Width, double Height, Dictionary<string, Box> Parts);

    private static SettingsLayout ReadLayout(string tab) =>
        JsonSerializer.Deserialize<SettingsLayout>(
            File.ReadAllText(Path.Combine(Output, $"GameSettings.{tab}.json")))!;

    [TestMethod]
    public void GeneralAndHotkeyTabs_StayCenteredWithin1920x1080WithoutOverlappingCards()
    {
        var general = ReadLayout("General");
        Assert.AreEqual(1920, general.Width, 0.01);
        Assert.AreEqual(1080, general.Height, 0.01);

        var frame = general.Parts["SettingsModalFrame"];
        Assert.AreEqual(1520, frame.Width, 0.5);
        Assert.AreEqual(940, frame.Height, 0.5);
        Assert.AreEqual((1920 - frame.Width) / 2, frame.X, 0.5);
        Assert.AreEqual((1080 - frame.Height) / 2, frame.Y, 0.5);

        string[] generalRequired =
        {
            "DisplaySettingsCard", "GameplayPhobosCard", "AudioSettingsCard", "LauncherAndToolsCard",
            "RendererCombo", "DetailLevelCombo", "ShowDesignatorRangeCheck", "ToolTipsCheck",
            "SidebarCameoTextCheck", "VoiceVolumeSlider", "InGameMusicCheck", "ScoreRepeatCheck",
            "ScoreShuffleCheck", "LaunchMapEditorButton", "SaveAndCloseSettingsButton"
        };
        foreach (string id in generalRequired)
        {
            Assert.IsTrue(general.Parts.TryGetValue(id, out var box), $"Missing visible part: {id}");
            Assert.IsTrue(box!.Width > 10 && box.Height > 10, $"Zero/tiny bounds for {id}: {box}");
            Assert.IsTrue(box.X >= frame.X && box.Right <= frame.Right + 1, $"{id} overflows modal horizontally: {box}");
            Assert.IsTrue(box.Y >= frame.Y && box.Bottom <= frame.Bottom + 1, $"{id} overflows modal vertically: {box}");
        }

        Assert.IsTrue(general.Parts["DisplaySettingsCard"].Right <= general.Parts["AudioSettingsCard"].X + 1);
        Assert.IsTrue(general.Parts["DisplaySettingsCard"].Bottom <= general.Parts["GameplayPhobosCard"].Y + 1);
        Assert.IsTrue(general.Parts["AudioSettingsCard"].Bottom <= general.Parts["LauncherAndToolsCard"].Y + 1);

        var hotkeys = ReadLayout("Hotkeys");
        var hkFrame = hotkeys.Parts["SettingsModalFrame"];
        foreach (string id in new[] { "HotkeyCategoryList", "HotkeyItemsList", "HotkeyDetailCard", "RecordHotkeyButton", "ResetAllHotkeysButton" })
        {
            Assert.IsTrue(hotkeys.Parts.TryGetValue(id, out var box), $"Missing visible hotkey part: {id}");
            Assert.IsTrue(box!.Width > 10 && box.Height > 10, $"Zero/tiny bounds for {id}: {box}");
            Assert.IsTrue(box.X >= hkFrame.X && box.Right <= hkFrame.Right + 1, $"{id} overflows modal horizontally");
            Assert.IsTrue(box.Y >= hkFrame.Y && box.Bottom <= hkFrame.Bottom + 1, $"{id} overflows modal vertically");
        }
        Assert.IsTrue(hotkeys.Parts["HotkeyItemsList"].Right <= hotkeys.Parts["HotkeyDetailCard"].X + 1);
    }

    [TestMethod]
    public void SettingsWorkflow_HandlesRejectedProfiles_SwitchesRenderers_ExecutesRealBatchEditor_AndProtectsUnknownHotkeys()
    {
        var map = File.ReadAllLines(Path.Combine(Output, "GameSettingsWorkflow.txt"))
            .Select(line => line.Split('=', 2))
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);

        Assert.AreEqual("True,True,True", map["RejectedProfile"]);
        Assert.AreEqual("True,True,True", map["FailedSaveRollback"]);
        Assert.AreEqual("Reshade", map["InitialRenderer"]);
        Assert.AreEqual("Default,CNC-DDRAW,TS_DDRAW,TS_DDRAW-GDI,DDrawCompat,DxWnd,Reshade", map["AllowedRenderers"]);
        Assert.AreEqual("DxWnd", map["SavedRenderer"]);
        Assert.AreEqual("DLL:dxwnd", map["DdrawDll"]);
        Assert.AreEqual("True", map["DxwndDllExists"]);
        Assert.AreEqual("True", map["StaleReshadeRemoved"]);
        Assert.AreEqual("true,true", map["DxwndWindow"]);
        Assert.AreEqual("no,no", map["Ra2LcWindow"]);
        Assert.AreEqual("False,False,no,1", map["PhobosAndOptions"]);
        Assert.AreEqual("0.40,0.75,0.30,no,yes,False", map["Audio"]);
        Assert.AreEqual("True,True,True", map["MapEditor"]);
        Assert.AreEqual("界面与视角,单位操控,目标选定,编队管理,战术嘲讽,辅助与调试", map["HotkeyCategories"]);
        Assert.AreEqual("True,True", map["UnknownKeyProtected"]);
        Assert.AreEqual("False,True,True,True,True", map["ConflictFlow"]);
        Assert.AreEqual("D,S,True,123,99", map["ResetAndRebind"]);
        Assert.AreEqual("True", map["Closed"]);
    }
}
