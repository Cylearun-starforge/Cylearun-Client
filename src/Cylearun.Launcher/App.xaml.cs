using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cylearun.Core;
using Cylearun.Launcher.Infrastructure;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher;

public partial class App : Application
{
    private MainViewModel? _viewModel;

    protected override void OnExit(ExitEventArgs e)
    {
        _viewModel?.Shutdown();
        base.OnExit(e);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        EncodingInitializer.EnsureRegistered();
        FontService.RegisterCustomFonts();

        var vm = _viewModel = new MainViewModel();

        // Apply optional software rendering mode for legacy Win7 GPUs
        if (vm.Settings.UseSoftwareRendering)
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        }

        // Check for automated screenshot verification mode: --verify-screenshots <outDir>
        string? verifyDir = null;
        for (int i = 0; i < e.Args.Length - 1; i++)
        {
            if (e.Args[i].Equals("--verify-screenshots", StringComparison.OrdinalIgnoreCase))
            {
                verifyDir = e.Args[i + 1];
                break;
            }
        }

        base.OnStartup(e);

        vm.SuppressAutoConnect = (verifyDir != null);
        var window = new MainWindow { DataContext = vm };
        if (vm.Settings.StartFullscreen && verifyDir == null)
        {
            window.WindowState = WindowState.Maximized;
        }

        if (verifyDir != null)
        {
            RunScreenshotVerification(window, vm, verifyDir);
            return;
        }

        window.Show();
    }

    private void RunScreenshotVerification(MainWindow window, MainViewModel vm, string outputDir)
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            var stage = window.DesignStage;

            // Headless measure/arrange at full native 1920x1080 design resolution
            void RenderShot(string fileName)
            {
                stage.Measure(new Size(1920, 1080));
                stage.Arrange(new Rect(0, 0, 1920, 1080));
                stage.UpdateLayout();
                Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

                var rtb = new RenderTargetBitmap(1920, 1080, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(stage);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rtb));
                var outPath = Path.Combine(outputDir, fileName);
                using var fs = File.Create(outPath);
                encoder.Save(fs);
                Console.WriteLine($"RENDERED: {fileName}");
            }

            // Ensure window resources & visual tree are initialized
            window.Width = 1920;
            window.Height = 1080;
            window.Left = -4000;
            window.Top = -4000;
            window.ShowInTaskbar = false;
            window.Show();

            vm.CloseAllOverlays();
            vm.CurrentScreen = AppScreen.Home;
            RenderShot("01_home.png");

            vm.IsUserProfileOpen = true;
            RenderShot("02_user_profile.png");

            vm.CloseAllOverlays();
            vm.IsCollectionOpen = true;
            RenderShot("03_collection.png");

            vm.CloseAllOverlays();
            vm.CurrentScreen = AppScreen.Skirmish;
            RenderShot("04_skirmish.png");

            vm.EditingSlot = vm.SkirmishSlots[0];
            vm.IsSideSelectOpen = true;
            RenderShot("05_side_select.png");

            vm.CloseAllOverlays();
            vm.IsMapSelectOpen = true;
            RenderShot("06_map_select.png");

            vm.CloseAllOverlays();
            vm.IsSatelliteOpen = true;
            RenderShot("07_satellite.png");

            vm.CloseAllOverlays();
            vm.CurrentScreen = AppScreen.Campaign;
            vm.CampaignSubPage = CampaignSubPage.Hub;
            RenderShot("08_campaign_hub.png");

            vm.CampaignSubPage = CampaignSubPage.Expansion;
            RenderShot("09_campaign_expansion.png");

            vm.CloseAllOverlays();
            vm.CurrentScreen = AppScreen.DifficultActivity;
            vm.ActiveRaid = null;
            RenderShot("10_difficult_activity.png");

            vm.ActiveRaid = vm.RaidMissions[0];
            RenderShot("11_raid_room.png");

            vm.CloseAllOverlays();
            vm.ActiveRaid = null;
            vm.SeedPreviewLobbyForScreenshot();
            vm.CurrentScreen = AppScreen.MultiplayerLobby;
            RenderShot("12_multiplayer_lobby.png");

            vm.CloseAllOverlays();
            vm.CurrentScreen = AppScreen.ModHub;
            vm.IsPlayGroupMatrixOpen = false;
            RenderShot("13_mod_hub.png");

            vm.IsPlayGroupMatrixOpen = true;
            RenderShot("14_mod_playgroup.png");

            vm.CloseAllOverlays();
            vm.CurrentScreen = AppScreen.Home;
            vm.IsSettingsOpen = true;
            RenderShot("15_settings.png");

            vm.CloseAllOverlays();
            vm.CurrentScreen = AppScreen.MultiplayerLobby;
            vm.ShowPreviewRoomForScreenshot();
            RenderShot("16_multiplayer_room.png");

            window.Close();
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            Shutdown(1);
        }
    }
}
