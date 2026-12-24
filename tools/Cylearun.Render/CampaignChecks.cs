using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectCampaignIndex(string output)
    {
        var vm = new MainViewModel(offline: true);
        try
        {
            string root = Directory.CreateDirectory(Path.Combine(output, "CampaignFixture")).FullName;
            Directory.CreateDirectory(Path.Combine(root, "INI"));
            Directory.CreateDirectory(Path.Combine(root, "Maps"));
            File.WriteAllText(Path.Combine(root, "INI", "BattleCY.ini"), @"[Battles]
YR=YRALL
11=ALLMD01
CY0=CYSTART
CS1=ST00
CS2=ST01
[YRALL]
Description=尤里的复仇
Side=2
[ALLMD01]
Description=光阴似箭
Side=2
Scenario=Maps\ALLMD01.MAP
[CYSTART]
Description=序章
Side=1
[ST00]
Description=序幕-开拓者
Side=1
Scenario=Maps\StartMission.map
[ST01]
Description=序章第一关-费城审判
Side=1
Scenario=Maps\ST01.MAP");
            var first = Path.Combine(root, "Maps", "StartMission.map");
            File.WriteAllText(first, "[Basic]\nMultiplayerOnly=0");
            File.WriteAllText(Path.Combine(root, "Maps", "ALLMD01.MAP"), "[Basic]\nMultiplayerOnly=0");
            vm.Settings.GameDirectory = root;
            vm.CurrentScreen = AppScreen.Campaign;
            var view = new CampaignView { DataContext = vm };
            Arrange(view, new Size(1920, 1080));
            vm.CampaignSubPage = CampaignSubPage.MainStory;
            bool story = vm.StartCampaignCommand.CanExecute(vm.MainStoryCampaign);
            vm.CampaignSubPage = CampaignSubPage.Expansion;
            vm.SelectedDlc = vm.ExpansionDlcs[0];
            bool ra = vm.StartCampaignCommand.CanExecute(vm.SelectedDlc);
            vm.SelectedDlc = vm.ExpansionDlcs[1];
            bool yr = vm.StartCampaignCommand.CanExecute(vm.SelectedDlc);
            vm.CampaignSubPage = CampaignSubPage.Archives;
            Arrange(view, new Size(1920, 1080));
            var list = VisibleParts(view).OfType<ListBox>().FirstOrDefault(b => b.Name == "MissionList");
            var title = VisibleParts(view).OfType<TextBlock>().FirstOrDefault(t => t.Text == "序幕-开拓者" && t.FontSize >= 30)?.Text;
            var start = VisibleParts(view).OfType<Button>().Single(b => b.Content is "启动该关卡");
            view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            bool selected = start.IsEnabled && vm.StartCampaignCommand.CanExecute(start.CommandParameter);
#if DEBUG || DEVELOPER
            vm.SelectedCampaignDifficulty = Cylearun.Core.Models.CampaignDifficulty.Hard;
            string preview;
            try { preview = vm.GenerateCurrentSpawnIniPreview(out _); }
            catch (System.Exception e) { preview = e.GetType().Name; }
            File.WriteAllText(Path.Combine(output, "CampaignDryRun.txt"), preview);
            string save = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Saved Games")).FullName, "West.SAV");
            File.WriteAllText(save, "test");
            vm.IsLoadSaveOpen = true;
            File.WriteAllText(Path.Combine(output, "SaveDryRun.txt"), vm.GenerateCurrentSpawnIniPreview(out _));
            File.Delete(save);
            var staleSave = vm.GenerateCurrentSpawnIniPreview(out string staleCommand);
            vm.SelectedSaveGame = null;
            var emptySave = vm.GenerateCurrentSpawnIniPreview(out string emptyCommand);
            File.WriteAllLines(Path.Combine(output, "InvalidSaveDryRun.txt"),
                new[] { staleSave, staleCommand, emptySave, emptyCommand });
            vm.IsLoadSaveOpen = false;
#endif
            if (list?.Items.Count == 3) list.SelectedIndex = 1;
            view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            bool missing = start.IsEnabled || vm.StartCampaignCommand.CanExecute(null);
            vm.Settings.GameDirectory = Path.Combine(root, "NoMissions");
            vm.RefreshMaps();
            bool stale = vm.ArchiveMissions.Count != 0;
            vm.Settings.GameDirectory = root;
            File.Delete(first);
            vm.CampaignSubPage = CampaignSubPage.MainStory;
            File.WriteAllLines(Path.Combine(output, "InstalledMissions.txt"), new[]
            {
                $"主线 {story}", $"红色警戒2 {ra}", $"尤里的复仇 {yr}", $"档案 {list?.Items.Count}",
                $"初选 {title}", $"可开始 {selected}", $"缺文件可开始 {missing}",
                $"旧目录残留 {stale}", $"移除后可开始 {vm.StartCampaignCommand.CanExecute(vm.MainStoryCampaign)}"
            });
        }
        finally { vm.Shutdown(); }
    }
}
