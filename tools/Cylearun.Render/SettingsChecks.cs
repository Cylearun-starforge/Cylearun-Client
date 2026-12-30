using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Cylearun.Core.Ini;
using Cylearun.Core.Services;
using Cylearun.Launcher.Controls;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectGameSettings(string output)
    {
        const string gameEnvVar = "CYLEARUN_GAME_DIR";
        string? prevEnv = Environment.GetEnvironmentVariable(gameEnvVar);
        Environment.SetEnvironmentVariable(gameEnvVar, null);

        string installRoot = Directory.CreateDirectory(Path.Combine(output, "SettingsFixture", Guid.NewGuid().ToString("N"))).FullName;
        string gameRoot = Directory.CreateDirectory(Path.Combine(installRoot, "Game")).FullName;
        SeedLightConeSettingsFixture(gameRoot);

        var settingsService = new SettingsService(Path.Combine(installRoot, "settings.toml"), installRoot);
        MainViewModel? vm = null;
        try
        {
            string? launchedEditorExe = null;
            string? fsIniTsExeAtLaunch = null;
            string? fsIniYrExeAtLaunch = null;

            vm = new MainViewModel(offline: true, settingsService: settingsService)
            {
                RendererOsOverride = RendererOsVersion.WIN810,
                MapEditorProcessStarter = psi =>
                {
                    launchedEditorExe = psi.FileName;
                    var faDoc = IniDocument.LoadFile(Path.Combine(gameRoot, "Map Editor", "FinalAlert.ini"));
                    fsIniTsExeAtLaunch = faDoc.GetValue("TS", "Exe");
                    fsIniYrExeAtLaunch = faDoc.GetValue("YR", "Exe");
                }
            };

            vm.NavigateCommand.Execute("Settings");

            var view = new GameSettingsView { DataContext = vm };
            MeasureSettingsView(view, Path.Combine(output, "GameSettings.General"));

            // Render composite 1920x1080 screenshot (Home stage + Settings modal) for visual review
            var stage = BuildCompositeSettingsStage(vm);
            Arrange(stage, new Size(1920, 1080));
            Capture(stage, Path.Combine(output, "GameSettings.General.png"));

            var rendererCombo = FindById<ComboBox>(view, "RendererCombo");
            string initialRenderer = (rendererCombo.SelectedItem as RendererOption)?.InternalName ?? "";
            string[] allowedRenderers = rendererCombo.Items.Cast<RendererOption>().Select(r => r.InternalName).ToArray();

            // 1. Exercise General settings controls directly through the arranged WPF controls (verifying XAML TwoWay bindings)
            rendererCombo.SelectedItem = rendererCombo.Items.Cast<RendererOption>().Single(r => r.InternalName == "DxWnd");
            SetCheckState(view, "WindowedModeCheck", true);
            SetCheckState(view, "BorderlessWindowedCheck", true);
            FindById<ComboBox>(view, "DetailLevelCombo").SelectedValue = 1;
            FindById<Slider>(view, "MusicVolumeSlider").Value = 40;
            FindById<Slider>(view, "SoundVolumeSlider").Value = 75;
            FindById<Slider>(view, "VoiceVolumeSlider").Value = 30;

            ToggleSettingsCheck(view, "ShowDesignatorRangeCheck"); // True -> False
            ToggleSettingsCheck(view, "ToolTipsCheck");            // True -> False
            ToggleSettingsCheck(view, "SidebarCameoTextCheck");    // True -> False
            ToggleSettingsCheck(view, "InGameMusicCheck");         // True -> False
            ToggleSettingsCheck(view, "ScoreRepeatCheck");         // False -> True
            ToggleSettingsCheck(view, "ScoreShuffleCheck");        // True -> False

            // 2. Invoke Map Editor button via UI automation
            InvokeSettingsButton(view, "LaunchMapEditorButton");

            // 3. Switch to Hotkeys tab and measure arranged layout
            InvokeSettingsButton(view, "SettingsTabHotkeys");
            MeasureSettingsView(view, Path.Combine(output, "GameSettings.Hotkeys"));

            Arrange(stage, new Size(1920, 1080));
            Capture(stage, Path.Combine(output, "GameSettings.Hotkeys.png"));

            var categoryList = FindById<ListBox>(view, "HotkeyCategoryList");
            string[] categories = categoryList.Items.Cast<string>().ToArray();
            categoryList.SelectedItem = "单位操控";
            Arrange(view, new Size(1920, 1080));

            var itemsList = FindById<ListBox>(view, "HotkeyItemsList");
            var deployRow = itemsList.Items.Cast<HotkeyRowViewModel>().Single(r => r.IniName == "DeployObject");
            var stopRow = itemsList.Items.Cast<HotkeyRowViewModel>().Single(r => r.IniName == "StopObject");
            itemsList.SelectedItem = deployRow;
            Arrange(view, new Size(1920, 1080));

            // Start recording and fire real WPF PreviewKeyDown for conflicting Key.S (83 = StopObject)
            using var keySource = new HwndSource(new HwndSourceParameters("SettingsKeyTest") { Width = 1, Height = 1 });
            InvokeSettingsButton(view, "RecordHotkeyButton");
            var conflictKeyArgs = new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.S)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            };
            view.RaiseEvent(conflictKeyArgs);
            bool immediateConflictAssigned = deployRow.Model.CurrentHotkey.EncodedValue == 83;
            Arrange(view, new Size(1920, 1080));

            var conflictBanner = VisibleParts(view)
                .FirstOrDefault(el => AutomationProperties.GetAutomationId(el) == "HotkeyConflictBanner");
            bool conflictBannerVisible = conflictBanner != null;
            string renderedConflictText = conflictBanner == null
                ? ""
                : string.Join(" ", VisibleParts(conflictBanner).OfType<TextBlock>().Select(t => t.Text));

            // Confirm replacing conflict via UI button and read rendered row TextBlocks
            InvokeSettingsButton(view, "ConfirmConflictHotkeyButton");
            string renderedListAfterConflict = string.Join("|", VisibleParts(itemsList).OfType<TextBlock>().Select(t => t.Text));
            bool deployRenderedAsS = deployRow.CurrentDisplay == "S" && renderedListAfterConflict.Contains("|S|");
            bool stopRenderedUnbound = stopRow.CurrentDisplay == "未绑定" && renderedListAfterConflict.Contains("未绑定");

            // Reset all to defaults, then bind DeployObject to non-conflicting 'J' (74)
            InvokeSettingsButton(view, "ResetAllHotkeysButton");
            string deployAfterReset = deployRow.CurrentDisplay;
            string stopAfterReset = stopRow.CurrentDisplay;

            itemsList.SelectedItem = deployRow;
            Arrange(view, new Size(1920, 1080));
            InvokeSettingsButton(view, "RecordHotkeyButton");
            var cleanKeyArgs = new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.J)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            };
            view.RaiseEvent(cleanKeyArgs);
            bool cleanAssigned = cleanKeyArgs.Handled && deployRow.Model.CurrentHotkey.EncodedValue == 74;

            // 4. Save and close via UI button -> writes RA2LC.ini, swaps Reshade -> DxWnd files, writes KeyboardMD.ini
            InvokeSettingsButton(view, "SaveAndCloseSettingsButton");

            var ra2Lc = IniDocument.LoadFile(Path.Combine(gameRoot, "RA2LC.ini"));
            var dxwndIni = IniDocument.LoadFile(Path.Combine(gameRoot, "dxwnd.ini"));
            var keyboardIni = IniDocument.LoadFile(Path.Combine(gameRoot, "KeyboardMD.ini"));

            var report = new[]
            {
                $"InitialRenderer={initialRenderer}",
                $"AllowedRenderers={string.Join(",", allowedRenderers)}",
                $"SavedRenderer={ra2Lc.GetValue("Compatibility", "Renderer")}",
                $"DdrawDll={File.ReadAllText(Path.Combine(gameRoot, "ddraw.dll"))}",
                $"DxwndDllExists={File.Exists(Path.Combine(gameRoot, "dxwnd.dll"))}",
                $"StaleReshadeRemoved={!File.Exists(Path.Combine(gameRoot, "d3d9.dll")) && !File.Exists(Path.Combine(gameRoot, "DefaultPreset.ini")) && !File.Exists(Path.Combine(gameRoot, "reshade.ini")) && !File.Exists(Path.Combine(gameRoot, "ddraw.ini"))}",
                $"DxwndWindow={dxwndIni.GetValue("DxWnd", "RunInWindow")},{dxwndIni.GetValue("DxWnd", "NoWindowFrame")}",
                $"Ra2LcWindow={ra2Lc.GetValue("Video", "Video.Windowed")},{ra2Lc.GetValue("Video", "NoWindowFrame")}",
                $"PhobosAndOptions={ra2Lc.GetValue("Phobos", "ShowDesignatorRange")},{ra2Lc.GetValue("Options", "ToolTips")},{ra2Lc.GetValue("Options", "SidebarCameoText")},{ra2Lc.GetValue("Options", "DetailLevel")}",
                $"Audio={ra2Lc.GetValue("Audio", "ScoreVolume")},{ra2Lc.GetValue("Audio", "SoundVolume")},{ra2Lc.GetValue("Audio", "VoiceVolume")},{ra2Lc.GetValue("Audio", "InGameMusic")},{ra2Lc.GetValue("Audio", "IsScoreRepeat")},{ra2Lc.GetValue("Audio", "IsScoreShuffle")}",
                $"MapEditor={Path.GetFileName(launchedEditorExe)},{fsIniTsExeAtLaunch == gameRoot + Path.DirectorySeparatorChar},{fsIniYrExeAtLaunch == gameRoot + Path.DirectorySeparatorChar}",
                $"HotkeyCategories={string.Join(",", categories)}",
                $"ConflictFlow={immediateConflictAssigned},{conflictBannerVisible},{renderedConflictText.Contains("停止行动")},{deployRenderedAsS},{stopRenderedUnbound}",
                $"ResetAndRebind={deployAfterReset},{stopAfterReset},{cleanAssigned},{keyboardIni.GetValue("Hotkey", "DeployObject")},{keyboardIni.GetValue("Hotkey", "CustomUnknownSkill")}",
                $"Closed={!vm.IsSettingsOpen}"
            };
            File.WriteAllLines(Path.Combine(output, "GameSettingsWorkflow.txt"), report);

            string? screenshotExportDir = Environment.GetEnvironmentVariable("CYLEARUN_SETTINGS_SCREENSHOT_DIR");
            if (!string.IsNullOrWhiteSpace(screenshotExportDir))
            {
                Directory.CreateDirectory(screenshotExportDir);
                File.Copy(Path.Combine(output, "GameSettings.General.png"),
                    Path.Combine(screenshotExportDir, "game-settings-general.png"), overwrite: true);
                File.Copy(Path.Combine(output, "GameSettings.Hotkeys.png"),
                    Path.Combine(screenshotExportDir, "game-settings-hotkeys.png"), overwrite: true);
            }
        }
        finally
        {
            vm?.Shutdown();
            Environment.SetEnvironmentVariable(gameEnvVar, prevEnv);
        }
    }

    private static Grid BuildCompositeSettingsStage(MainViewModel vm)
    {
        var grid = new Grid { Width = 1920, Height = 1080, Background = Brushes.Black, DataContext = vm };
        grid.Children.Add(new ParallaxStage
        {
            BackLayerPath = "Home/background/background_subface.png",
            MidLayerPath = "Home/background/background_ground.png",
            TopLayerPath = "Basic/background_top.png",
            IsHitTestVisible = false
        });
        grid.Children.Add(new HomeView { IsHitTestVisible = false });
        grid.Children.Add(new GlobalOverlays());
        return grid;
    }

    private static void MeasureSettingsView(GameSettingsView view, string pathWithoutExtension)
    {
        var host = new Size(1920, 1080);
        Arrange(view, host);

        var parts = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var part in VisibleParts(view))
        {
            string id = AutomationProperties.GetAutomationId(part);
            if (string.IsNullOrEmpty(id)) continue;
            var box = part.TransformToAncestor(view).TransformBounds(new Rect(part.RenderSize));
            parts[id] = new
            {
                X = Math.Round(box.X, 3),
                Y = Math.Round(box.Y, 3),
                Width = Math.Round(box.Width, 3),
                Height = Math.Round(box.Height, 3)
            };
        }

        var layout = new { Width = view.ActualWidth, Height = view.ActualHeight, Parts = parts };
        File.WriteAllText(pathWithoutExtension + ".json",
            JsonSerializer.Serialize(layout, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void InvokeSettingsButton(FrameworkElement root, string automationId)
    {
        var button = VisibleParts(root).OfType<Button>()
            .Single(b => AutomationProperties.GetAutomationId(b) == automationId);
        ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        root.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Arrange(root, new Size(1920, 1080));
    }

    private static T FindById<T>(FrameworkElement root, string automationId) where T : FrameworkElement =>
        VisibleParts(root).OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == automationId);

    private static void SetCheckState(FrameworkElement root, string automationId, bool desired)
    {
        var check = FindById<CheckBox>(root, automationId);
        if (check.IsChecked != desired)
        {
            ((IToggleProvider)new CheckBoxAutomationPeer(check)).Toggle();
            root.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Arrange(root, new Size(1920, 1080));
        }
    }

    private static void ToggleSettingsCheck(FrameworkElement root, string automationId)
    {
        var check = VisibleParts(root).OfType<CheckBox>()
            .Single(c => AutomationProperties.GetAutomationId(c) == automationId);
        ((IToggleProvider)new CheckBoxAutomationPeer(check)).Toggle();
        root.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Arrange(root, new Size(1920, 1080));
    }

    private static void SeedLightConeSettingsFixture(string gameRoot)
    {
        File.WriteAllText(Path.Combine(gameRoot, "ruleslc.ini"), "[General]");
        string res = Directory.CreateDirectory(Path.Combine(gameRoot, "Resources")).FullName;
        string dllDir = Directory.CreateDirectory(Path.Combine(res, "Compatibility", "DLL")).FullName;
        string cfgDir = Directory.CreateDirectory(Path.Combine(res, "Compatibility", "Configs")).FullName;
        string editorDir = Directory.CreateDirectory(Path.Combine(gameRoot, "Map Editor")).FullName;

        File.WriteAllText(Path.Combine(res, "ClientDefinitions.ini"),
            "[Settings]\r\nSettingsFile=RA2LC.ini\r\nKeyboardINI=KeyboardMD.ini\r\nMapEditorExePath=Map Editor/RunFA2Ext.bat\r\nFSIniPath=Map Editor/FinalAlert.ini\r\n");

        File.WriteAllText(Path.Combine(editorDir, "RunFA2Ext.bat"), "@echo off\r\n");

        File.WriteAllText(Path.Combine(res, "Renderers.ini"),
            "[Renderers]\r\n0=Default\r\n1=CNC-DDRAW\r\n2=TS_DDRAW\r\n3=TS_DDRAW-GDI\r\n4=DDrawCompat\r\n5=DxWnd\r\n6=Software\r\n7=Reshade\r\n\r\n" +
            "[DefaultRenderer]\r\nWIN7=Default\r\nWIN810=CNC-DDRAW\r\n\r\n" +
            "[Default]\r\nUIName=Default\r\n\r\n" +
            "[CNC-DDRAW]\r\nUIName=CnC-DDRAW\r\nDLLName=Compatibility\\DLL\\cnc-ddraw.dll\r\nConfigFileName=ddraw.ini\r\nResConfigFileName=Compatibility\\Configs\\cnc-ddraw.ini\r\nWindowedModeSection=ddraw\r\nWindowedModeKey=windowed\r\nBorderlessWindowedModeKey=border\r\nIsBorderlessWindowedModeKeyReversed=yes\r\n\r\n" +
            "[TS_DDRAW]\r\nUIName=TS-DDraw OpenGL\r\nDLLName=Compatibility\\DLL\\ts-ddraw.dll\r\nConfigFileName=ddraw.ini\r\nResConfigFileName=Compatibility\\Configs\\ddraw-opengl.ini\r\n\r\n" +
            "[TS_DDRAW-GDI]\r\nUIName=TS-DDraw GDI\r\nDLLName=Compatibility\\DLL\\ts-ddraw.dll\r\nConfigFileName=ddraw.ini\r\nResConfigFileName=Compatibility\\Configs\\ddraw-gdi.ini\r\n\r\n" +
            "[DDrawCompat]\r\nUIName=DDrawCompat\r\nDLLName=Compatibility\\DLL\\ddraw_ddcompat.dll\r\nDisallowedOperatingSystems=WINXP,UNIX\r\n\r\n" +
            "[DxWnd]\r\nUIName=DxWnd\r\nDLLName=Compatibility\\DLL\\ddraw_dxwnd.dll\r\nConfigFileName=dxwnd.ini\r\nResConfigFileName=Compatibility\\Configs\\dxwnd.ini\r\nAdditionalFiles=Compatibility\\DLL\\dxwnd.dll\r\nWindowedModeSection=DxWnd\r\nWindowedModeKey=RunInWindow\r\nBorderlessWindowedModeKey=NoWindowFrame\r\n\r\n" +
            "[Software]\r\nUIName=Software\r\nDLLName=Compatibility\\DLL\\ddraw_nohw.dll\r\nDisallowedOperatingSystems=WINVISTA,WIN7,WIN810\r\n\r\n" +
            "[Reshade]\r\nUIName=Reshade\r\nDLLName=Compatibility\\DLL\\ddraw.dll\r\nAdditionalFiles=d3d9.dll,DefaultPreset.ini,reshade.ini\r\nConfigFileName=ddraw.ini\r\nResConfigFileName=reshade.ini\r\nWindowedModeSection=ddraw\r\nWindowedModeKey=windowed\r\nBorderlessWindowedModeKey=border\r\nIsBorderlessWindowedModeKeyReversed=true\r\n");

        File.WriteAllText(Path.Combine(dllDir, "cnc-ddraw.dll"), "DLL:cnc");
        File.WriteAllText(Path.Combine(dllDir, "ts-ddraw.dll"), "DLL:ts");
        File.WriteAllText(Path.Combine(dllDir, "ddraw_ddcompat.dll"), "DLL:compat");
        File.WriteAllText(Path.Combine(dllDir, "ddraw_dxwnd.dll"), "DLL:dxwnd");
        File.WriteAllText(Path.Combine(dllDir, "dxwnd.dll"), "ADD:dxwnd");
        File.WriteAllText(Path.Combine(dllDir, "ddraw_nohw.dll"), "DLL:soft");
        File.WriteAllText(Path.Combine(dllDir, "ddraw.dll"), "DLL:reshade");
        File.WriteAllText(Path.Combine(res, "d3d9.dll"), "ADD:d3d9");
        File.WriteAllText(Path.Combine(res, "DefaultPreset.ini"), "ADD:preset");
        File.WriteAllText(Path.Combine(res, "ReShade.ini"), "[GENERAL]\r\nTutorialProgress=4\r\n");
        File.WriteAllText(Path.Combine(cfgDir, "cnc-ddraw.ini"), "[ddraw]\r\nwindowed=false\r\nborder=true\r\n");
        File.WriteAllText(Path.Combine(cfgDir, "ddraw-opengl.ini"), "[ddraw]\r\nRenderer=opengl\r\n");
        File.WriteAllText(Path.Combine(cfgDir, "ddraw-gdi.ini"), "[ddraw]\r\nRenderer=gdi\r\n");
        File.WriteAllText(Path.Combine(cfgDir, "dxwnd.ini"), "[DxWnd]\r\nRunInWindow=False\r\nNoWindowFrame=False\r\n");

        // Pre-installed Reshade files in game root + RA2LC.ini + KeyboardMD.ini with custom unknown key
        File.WriteAllText(Path.Combine(gameRoot, "ddraw.dll"), "DLL:reshade");
        File.WriteAllText(Path.Combine(gameRoot, "d3d9.dll"), "ADD:d3d9");
        File.WriteAllText(Path.Combine(gameRoot, "DefaultPreset.ini"), "ADD:preset");
        File.WriteAllText(Path.Combine(gameRoot, "reshade.ini"), "[GENERAL]\r\n");
        File.WriteAllText(Path.Combine(gameRoot, "ddraw.ini"), "[ddraw]\r\nwindowed=true\r\nborder=true\r\n");

        File.WriteAllText(Path.Combine(gameRoot, "RA2LC.ini"),
            "[Options]\r\nDetailLevel=2\r\nSidebarCameoText=yes\r\nToolTips=True\r\n\r\n" +
            "[Compatibility]\r\nRenderer=Reshade\r\n\r\n" +
            "[Audio]\r\nScoreVolume=0.70\r\nSoundVolume=0.80\r\nVoiceVolume=0.65\r\nInGameMusic=yes\r\nIsScoreRepeat=no\r\nIsScoreShuffle=True\r\n\r\n" +
            "[Phobos]\r\nShowDesignatorRange=True\r\n");

        File.WriteAllText(Path.Combine(gameRoot, "KeyboardMD.ini"),
            "[Hotkey]\r\nDeployObject=68\r\nStopObject=83\r\nCustomUnknownSkill=99\r\n");
    }
}
