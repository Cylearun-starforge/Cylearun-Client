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

        InspectLightConeSurvivalAndGameOptions(output);
    }

    private static void InspectLightConeSurvivalAndGameOptions(string output)
    {
        var game = Directory.CreateDirectory(Path.Combine(output, "LightConeSurvivalFixture")).FullName;
        File.WriteAllText(Path.Combine(game, "ruleslc.ini"), "[General]");
        Directory.CreateDirectory(Path.Combine(game, "Resources"));
        Directory.CreateDirectory(Path.Combine(game, "INI", "Map Code"));
        Directory.CreateDirectory(Path.Combine(game, "INI", "Game Options"));
        Directory.CreateDirectory(Path.Combine(game, "Maps", "Battle"));
        Directory.CreateDirectory(Path.Combine(game, "Maps", "Survival"));

        File.WriteAllText(Path.Combine(game, "Resources", "GameOptions.ini"), @"[General]
Sides=盟军,回声,苏联,俄罗斯,军团,教会
InternalSideIndices=0,1,2,3,4,5,6
SpectatorInternalSideIndex=0
[RandomSelectors]
随机北方=2,3
[MPColors]
深红=130,10,0,0
褐色=100,70,30,1
红色=180,0,0,2
橙色=255,150,40,3
黄色=255,210,30,4
草绿=180,220,20,5");
        File.WriteAllText(Path.Combine(game, "INI", "Map Code", "Survival.ini"), "; Survival");
        File.WriteAllText(Path.Combine(game, "INI", "Game Options", "NavalCombat.ini"), "[GAYARD]\nTechLevel=11");
        File.WriteAllText(Path.Combine(game, "INI", "LightConeMaps.ini"), @"[MultiMaps]
1=Maps\Battle\围困之都
1001=Maps\Survival\SURVIVAL
[DisableNavalForcedOptions]
chkNavalCombat=false
[Survival]
UIName=绝境逢生
CustomIniPath=INI\Map Code\Survival.ini
CoopDifficultyLevel=0
HumanPlayersOnly=true
[Maps\Battle\围困之都]
GameModes=标准对决-传统
[Maps\Survival\SURVIVAL]
GameModes=Survival
MinPlayers=1
MaxPlayers=4
Description=[4] 坚守-军事封锁
IsCoopMission=true
EnemyHouse0=0,11,4
EnemyHouse1=0,11,5
EnemyHouse2=0,11,6
DisallowedPlayerSides=0
DisallowedPlayerColors=5
ForcedOptions=DisableNavalForcedOptions");
        const string fourStarts = "[Header]\nNumberStartingPoints=4\nWaypoint1=15,25\nWaypoint2=35,45\nWaypoint3=55,65\nWaypoint4=75,85";
        File.WriteAllText(Path.Combine(game, "Maps", "Battle", "围困之都.map"), "[Basic]\nMultiplayerOnly=1\n" + fourStarts);
        File.WriteAllText(Path.Combine(game, "Maps", "Survival", "SURVIVAL.map"), fourStarts);

        var saved = new SettingsService(Path.Combine(output, "survival-fixture.toml"), game);
        var vm = new MainViewModel(offline: true, settingsService: saved);
        try
        {
            vm.Settings.GameDirectory = game;
            vm.RefreshMaps();
            var host = vm.SkirmishSlots[0];
            // Cycle from allied through all sides + Random + 随机北方
            var initialCycle = Enumerable.Range(0, 8).Select(_ =>
            {
                host.CycleFactionCommand.Execute(null);
                return host.FactionNameZh;
            }).ToArray();
            // Restore host to allied (disallowed in SURVIVAL) and color 5 (disallowed in SURVIVAL)
            host.SetFaction("allied");
            host.ColorIndex = 5;

            vm.ChooseMode("Survival");
            vm.ConfirmMapSelectionCommand.Execute(null);

            // Try to add a bot via command and via empty slot avatar click
            vm.AddSkirmishSlotCommand.Execute(null);
            if (vm.SkirmishSlots.Count > 1)
                vm.SkirmishSlots[1].CycleStateCommand.Execute(null);

            // Try to select disallowed allied side and observer
            host.OpenSideSelectCommand.Execute(null);
            bool observerAllowed = vm.CommitObserverSideCommand.CanExecute(null);
            vm.PreviewFaction = vm.BygoneFactions.First(f => f.Id == "allied");
            vm.CommitSideCommand.Execute(null);

            var spawn = Cylearun.Core.Ini.SpawnIniBuilder.BuildSkirmishIni(
                vm.SkirmishSlots.Select(s => s.Model).ToList(), vm.MatchOptions, vm.SelectedMap, randomSeed: 42);

            File.WriteAllLines(Path.Combine(output, "LightConeSurvival.txt"), new[]
            {
                string.Join(",", initialCycle),
                $"{vm.SelectedMap?.Id},{vm.CurrentModeTitle},{vm.CanAddSkirmishSlot},{vm.SkirmishSlots.Count(s => s.IsBot)}",
                $"{host.Model.FactionId},{host.ColorIndex},{host.ColorOptions.Count},{observerAllowed},{vm.AllowTeams},{host.TeamLabel}",
                $"{spawn.GetValue("Settings", "UIGameMode")},{spawn.GetValue("Settings", "MapID")},{spawn.GetValue("Settings", "PlayerCount")},{spawn.GetValue("Settings", "AIPlayers")},{spawn.GetValue("SpawnLocations", "Multi4")}"
            });
        }
        finally { vm.Shutdown(); }
    }
}
