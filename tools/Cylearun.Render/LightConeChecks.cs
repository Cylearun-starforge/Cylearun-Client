using System.IO;
using System.Linq;
using System.Windows.Controls;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectLightConeFactions(string output)
    {
        var game = Directory.CreateDirectory(Path.Combine(output, "LightConeFixture")).FullName;
        File.WriteAllText(Path.Combine(game, "ruleslc.ini"), "[General]");
        Directory.CreateDirectory(Path.Combine(game, "INI"));
        Directory.CreateDirectory(Path.Combine(game, "Maps", "Battle"));
        File.Copy(Path.Combine(System.AppContext.BaseDirectory, "Assets", "DefaultMaps", "围困之都.png"),
            Path.Combine(game, "Maps", "Battle", "围困之都.png"), overwrite: true);
        File.WriteAllText(Path.Combine(game, "INI", "LightConeMaps.ini"),
            "[MultiMaps]\n1=Maps\\Battle\\围困之都\n[Maps\\Battle\\围困之都]\nGameModes=标准对决-传统");
        File.WriteAllText(Path.Combine(game, "Maps", "Battle", "围困之都.map"),
            "[Basic]\nMultiplayerOnly=1\n[Header]\nNumberStartingPoints=4\nWaypoint1=15,25\nWaypoint2=35,45\nWaypoint3=55,65\nWaypoint4=75,85");
        var saved = new SettingsService(Path.Combine(output, "rules-fixture.toml"), game);
        var vm = new MainViewModel(offline: true, settingsService: saved);
        try
        {
            vm.Settings.GameDirectory = game;
            vm.OptGameMode = "极速经济[高矿]";
            vm.QuickMatchMode = new("极速经济[高矿]", "极速经济[高矿]");
            vm.RefreshMaps();
            File.WriteAllText(Path.Combine(output, "LightConeDefaults.txt"),
                $"{vm.OptFps},{vm.OptCredits},{vm.OptHideLocation}");
            File.WriteAllLines(Path.Combine(output, "LightConeModes.txt"), new[]
            {
                string.Join(",", vm.GameModeOptions), vm.OptGameMode,
                string.Join(",", vm.QuickMatchModeOptions.Select(m => m.Value)), vm.QuickMatchMode.Value
            });
            vm.CampaignSubPage = CampaignSubPage.Archives;
            File.WriteAllText(Path.Combine(output, "LightConeCampaign.txt"), vm.ArchiveSummary);
            vm.CampaignSubPage = CampaignSubPage.Hub;
            var host = vm.SkirmishSlots[0];
            var skirmish = new SkirmishView { DataContext = vm };
            Arrange(skirmish);
            File.WriteAllLines(Path.Combine(output, "TerrainCover.txt"),
                VisibleParts(skirmish).OfType<TextBlock>().Select(t => t.Text));
            if (System.Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
                Capture(skirmish, Path.Combine(output, "LightConeRules.png"));
            var checks = VisibleParts(skirmish).OfType<CheckBox>().Where(c => c.IsEnabled).ToArray();
            foreach (var box in checks)
                if (box.Content is "多位工程师" or "超级武器" or "基地车重新部署")
                    box.IsChecked = !box.IsChecked;
            File.WriteAllLines(Path.Combine(output, "LocalRules.txt"), new[]
            {
                $"{vm.MatchOptions.MultiEngineer},{vm.MatchOptions.Superweapons},{vm.MatchOptions.McvRedeploy}",
                string.Join(",", vm.UnitOptions)
            });
            vm.OptUnitCount = 7;
            vm.OptBattleTime = "18:00";
            vm.SaveRulesCommand.Execute(null);
            var reloaded = new MainViewModel(offline: true, settingsService: saved);
            try
            {
                reloaded.LoadRulesCommand.Execute(null);
                var restored = reloaded.MatchOptions;
                File.WriteAllText(Path.Combine(output, "RestoredRules.txt"),
                    $"{restored.UnitCount},{restored.BattleTime},{restored.Superweapons},{restored.McvRedeploy},{restored.MultiEngineer}");
            }
            finally { reloaded.Shutdown(); }
            host.OpenSideSelectCommand.Execute(null);
            var selector = new FactionSelector { DataContext = vm };
            Arrange(selector);
            File.WriteAllLines(Path.Combine(output, "LightConeSelector.txt"),
                VisibleParts(selector).OfType<TextBlock>().Select(t => t.Text));
            if (System.Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
                Capture(selector, Path.Combine(output, "LightConeSelector.png"));
            File.WriteAllLines(Path.Combine(output, "LightConeFactions.txt"), new[]
            {
                host.Model.FactionId, vm.PreviewFaction.Id,
                string.Join(",", vm.BygoneFactions.Concat(vm.FutureFactions).Select(f => f.NameZh))
            });
            vm.CommitRandomSideCommand.Execute(null);
            host.OpenSideSelectCommand.Execute(null);
            File.WriteAllText(Path.Combine(output, "LightConeRandom.txt"),
                string.Join(" ", vm.PreviewFaction.Traits.Select(t => t.Description)));
            vm.CommitSideCommand.Execute(null);
            vm.AddSkirmishSlotCommand.Execute(null);
            vm.OpenRaidCommand.Execute(vm.RaidMissions[0]);
            File.WriteAllLines(Path.Combine(output, "LightConeCycles.txt"), new[]
            {
                vm.RaidSlots[0].Model.FactionId, Cycle(host), Cycle(vm.SkirmishSlots.Last()), Cycle(vm.RaidSlots[1])
            });

            string Cycle(PlayerSlotViewModel slot) => string.Join(",", Enumerable.Range(0, 7).Select(_ =>
            {
                slot.CycleFactionCommand.Execute(null);
                return slot.FactionNameZh;
            }));
            vm.CloseRaidRoomCommand.Execute(null);
            host.OpenSideSelectCommand.Execute(null);
            vm.PreviewFaction = FactionCatalog.GetById("fue");
            vm.CommitSideCommand.Execute(null);
            string stale = host.Model.FactionId;
            string local = TryObserve(host);

            vm.SeedPreviewLobbyForScreenshot();
            vm.ShowPreviewRoomForScreenshot();
            var player = vm.RoomSlots[0];
            player.ColorIndex = 13;
            File.WriteAllLines(Path.Combine(output, "LightConeColors.txt"), new[]
            {
                string.Join(",", host.ColorOptions.Select(c => c.Name)), host.ColorHex, player.ColorHex
            });
            File.WriteAllLines(Path.Combine(output, "LightConeChoices.txt"), new[]
            {
                stale, local, Cycle(vm.RoomSlots[1]), TryObserve(player), TryObserve(vm.RoomSlots[2])
            });

            string TryObserve(PlayerSlotViewModel slot)
            {
                slot.OpenSideSelectCommand.Execute(null);
                var observerView = new FactionSelector { DataContext = vm };
                Arrange(observerView);
                bool enabled = VisibleParts(observerView).OfType<Button>()
                    .Single(b => b.Command == vm.CommitObserverSideCommand).IsEnabled;
                vm.CommitObserverSideCommand.Execute(null);
                return $"{enabled},{slot.Model.FactionId}";
            }
        }
        finally { vm.Shutdown(); }
    }
}
