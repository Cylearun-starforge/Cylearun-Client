using Cylearun.Core.Models;

namespace Cylearun.Core.Ini;

/// <summary>
/// Builds CnCNet / Ares / Phobos compatible spawn.ini files for Skirmish, Raid,
/// Multiplayer Rooms, Campaigns, and Savegame loads.
/// </summary>
public static class SpawnIniBuilder
{
    public const int MaxPlayers = 8;

    private static readonly string[] HouseAllyKeys =
    {
        "HouseAllyOne",
        "HouseAllyTwo",
        "HouseAllyThree",
        "HouseAllyFour",
        "HouseAllyFive",
        "HouseAllySix",
        "HouseAllySeven"
    };

    public static IniDocument BuildMatchIni(
        IReadOnlyList<PlayerSlot> slots,
        GameMatchOptions options,
        GameMapInfo? map,
        bool isSinglePlayer = true,
        int? randomSeed = null,
        string scenarioFileName = "spawnmap.ini",
        NetworkMatchSessionConfig? networkSession = null)
    {
        var activeSlots = slots
            .Where(s => s.State != SlotState.Empty)
            .Take(MaxPlayers)
            .ToList();

        if (activeSlots.Count == 0)
            throw new InvalidOperationException("至少需要一名玩家或 AI 才能生成启动配置。");

        var rng = randomSeed.HasValue ? new Random(randomSeed.Value) : new Random();
        var ini = new IniDocument();

        // Track used colors to avoid collisions when resolving random selections
        var usedColors = new HashSet<int>();
        foreach (var s in activeSlots)
        {
            if (s.ColorIndex >= 0 && s.ColorIndex < YrColorPalette.Colors.Count)
                usedColors.Add(s.ColorIndex);
        }

        int aiCount = activeSlots.Count(s => s.State == SlotState.Bot);
        var playableFactions = FactionCatalog.AllPlayable;

        // [Settings] global match options
        ini.SetValue("Settings", "Scenario", scenarioFileName);
        ini.SetValue("Settings", "GameSpeed", options.ToYrGameSpeed());
        ini.SetValue("Settings", "Firestorm", false);
        ini.SetValue("Settings", "CustomLoadScreen", string.Empty);
        ini.SetValue("Settings", "IsSinglePlayer", networkSession == null && isSinglePlayer);
        ini.SetValue("Settings", "SidebarHack", true, "True", "False");
        ini.SetValue("Settings", "BuildOffAlly", options.BuildOnAlly, "True", "False");
        ini.SetValue("Settings", "Crates", options.Crate, "True", "False");
        ini.SetValue("Settings", "ShortGame", options.FastGame, "True", "False");
        ini.SetValue("Settings", "MultiEngineer", options.MultiEngineer, "True", "False");
        ini.SetValue("Settings", "FogOfWar", options.WarFog, "True", "False");
        ini.SetValue("Settings", "MCVRedeploy", true, "True", "False");
        ini.SetValue("Settings", "Credits", options.Credits);
        ini.SetValue("Settings", "UnitCount", options.UnitCount);
        ini.SetValue("Settings", "AIPlayers", aiCount);
        ini.SetValue("Settings", "GameMode", options.GameMode);

        // Cylearun extended flags (harmlessly ignored by vanilla spawner if unsupported)
        ini.SetValue("Settings", "FreeRadar", options.FreeRadar, "True", "False");
        ini.SetValue("Settings", "AllyInGame", options.AllyInGame, "True", "False");
        ini.SetValue("Settings", "AutoRepair", options.AutoRepair, "True", "False");
        ini.SetValue("Settings", "HideLocation", options.HideLocation, "True", "False");
        ini.SetValue("Settings", "DayNight", options.DayNight, "True", "False");
        ini.SetValue("Settings", "BattleTime", options.BattleTime);
        ini.SetValue("Settings", "ExtremeWeather", options.ExtremeWeather, "True", "False");
        if (map != null && !string.IsNullOrWhiteSpace(map.DisplayName))
            ini.SetValue("Settings", "MapName", map.DisplayName);

        var teamMembers = new Dictionary<PlayerTeam, List<int>>
        {
            [PlayerTeam.A] = new(),
            [PlayerTeam.B] = new(),
            [PlayerTeam.C] = new(),
            [PlayerTeam.D] = new()
        };

        var humans = activeSlots.Where(s => s.State == SlotState.Human).ToList();
        if (networkSession != null)
        {
            int resolvedSeed = randomSeed ?? rng.Next();
            rng = new Random(resolvedSeed);
            var local = humans.FirstOrDefault(s => s.IsLocalPlayer)
                ?? humans.FirstOrDefault(s => string.Equals(s.DisplayName, networkSession.LocalPlayerName, StringComparison.OrdinalIgnoreCase))
                ?? humans.FirstOrDefault() ?? throw new InvalidOperationException("Network matches require a human player.");
            humans.Remove(local);
            humans.Insert(0, local);
            ini.SetValue("Settings", "PlayerCount", humans.Count);
            ini.SetValue("Settings", "Seed", resolvedSeed);
            ini.SetValue("Settings", "FrameSendRate", networkSession.FrameSendRate);
            ini.SetValue("Settings", "Protocol", networkSession.Protocol);
            ini.SetValue("Settings", "GameID", networkSession.GameId);
            ini.SetValue("Settings", "Host", networkSession.IsHost);
            ini.SetValue("Settings", "Port", networkSession.LocalPort);
            if (networkSession.MaxAhead > 0)
                ini.SetValue("Settings", "MaxAhead", networkSession.MaxAhead);
            if (!string.IsNullOrWhiteSpace(networkSession.TunnelIp) && networkSession.TunnelPort > 0)
            {
                ini.SetValue("Tunnel", "Ip", networkSession.TunnelIp);
                ini.SetValue("Tunnel", "Port", networkSession.TunnelPort);
            }
        }

        // Resolve in shared slot order before assigning color-ordered network houses.
        var resolved = new List<(PlayerSlot Slot, int Side, int Color, bool Observer)>();
        var assigned = new HashSet<int>();
        foreach (var slot in activeSlots)
        {
            var faction = FactionCatalog.GetById(slot.FactionId);
            bool isObserver = faction.Id.Equals("observer", StringComparison.OrdinalIgnoreCase);
            int resolvedSide = isObserver
                ? FactionCatalog.AllPlayable[0].SideIndex
                : (faction.SideIndex < 0
                    ? playableFactions[rng.Next(playableFactions.Count)].SideIndex
                    : faction.SideIndex);

            int resolvedColor = slot.ColorIndex;
            if (resolvedColor < 0 || resolvedColor >= YrColorPalette.Colors.Count ||
                (networkSession != null && assigned.Contains(resolvedColor)))
            {
                resolvedColor = Enumerable.Range(0, YrColorPalette.Colors.Count)
                    .FirstOrDefault(c => !usedColors.Contains(c));
                usedColors.Add(resolvedColor);
            }

            assigned.Add(resolvedColor);
            resolved.Add((slot, resolvedSide, resolvedColor, isObserver));
        }

        if (networkSession != null)
            resolved = resolved.OrderBy(x => x.Slot.State == SlotState.Human ? x.Color : int.MaxValue).ToList();

        int skirmishHumanIndex = 0;
        for (int playerIndex = 0; playerIndex < resolved.Count; playerIndex++)
        {
            var (slot, resolvedSide, resolvedColor, isObserver) = resolved[playerIndex];
            string multiTag = $"Multi{playerIndex + 1}";
            if (networkSession != null && isObserver)
                ini.SetValue("IsSpectator", multiTag, true);

            // Record fixed spawn location (0-based waypoint index for YR spawner)
            if (slot.SpawnLocation >= 1)
            {
                ini.SetValue("SpawnLocations", multiTag, slot.SpawnLocation - 1);
            }

            // Record team membership for alliance matrix
            if (slot.Team != PlayerTeam.None)
            {
                teamMembers[slot.Team].Add(playerIndex);
            }

            if (slot.State == SlotState.Human)
            {
                int humanIndex = networkSession == null ? skirmishHumanIndex++ : humans.IndexOf(slot);
                string section = humanIndex == 0 ? "Settings" : $"Other{humanIndex}";
                ini.SetValue(section, "Name", slot.DisplayName);
                ini.SetValue(section, "Side", resolvedSide);
                ini.SetValue(section, "Color", resolvedColor);
                if (isObserver || networkSession != null)
                    ini.SetValue(section, "IsSpectator", isObserver, "True", "False");
                if (networkSession != null && humanIndex > 0)
                {
                    ini.SetValue(section, "Ip", string.IsNullOrWhiteSpace(slot.RemoteIp) ? "0.0.0.0" : slot.RemoteIp);
                    ini.SetValue(section, "Port", slot.RemotePort);
                }
            }
            else if (slot.State == SlotState.Bot)
            {
                ini.SetValue("HouseCountries", multiTag, resolvedSide);
                ini.SetValue("HouseColors", multiTag, resolvedColor);
                ini.SetValue("HouseHandicaps", multiTag, (int)slot.Difficulty);
                if (!string.IsNullOrWhiteSpace(slot.BotStyle))
                    ini.SetValue("AIStyles", multiTag, slot.BotStyle);
            }
        }

        // Write bidirectional [Multi{i+1}_Alliances] for every team with >= 2 members
        foreach (var kv in teamMembers)
        {
            var members = kv.Value;
            if (members.Count < 2) continue;

            foreach (int selfIdx in members)
            {
                string allianceSection = $"Multi{selfIdx + 1}_Alliances";
                int allySlot = 0;
                foreach (int mateIdx in members)
                {
                    if (mateIdx == selfIdx) continue;
                    if (allySlot >= HouseAllyKeys.Length) break;
                    ini.SetValue(allianceSection, HouseAllyKeys[allySlot], mateIdx);
                    allySlot++;
                }
            }
        }

        return ini;
    }

    public static IniDocument BuildCampaignIni(
        CampaignDefinition campaign,
        CampaignDifficulty difficulty,
        string playerName)
    {
        var ini = new IniDocument();
        ini.SetValue("Settings", "Name", string.IsNullOrWhiteSpace(playerName) ? "指挥官" : playerName);
        ini.SetValue("Settings", "Scenario", campaign.ScenarioFile);
        ini.SetValue("Settings", "CampaignID", campaign.CampaignId);
        ini.SetValue("Settings", "IsSinglePlayer", true);
        ini.SetValue("Settings", "Difficulty", (int)difficulty);
        ini.SetValue("Settings", "SidebarHack", true, "True", "False");
        ini.SetValue("Settings", "Firestorm", false);
        ini.SetValue("Settings", "CustomLoadScreen", string.Empty);
        ini.SetValue("Settings", "LoadSaveGame", false);
        return ini;
    }

    public static IniDocument BuildLoadSaveIni(string saveFileName, string playerName)
    {
        var ini = new IniDocument();
        ini.SetValue("Settings", "Name", string.IsNullOrWhiteSpace(playerName) ? "指挥官" : playerName);
        ini.SetValue("Settings", "IsSinglePlayer", true);
        ini.SetValue("Settings", "LoadSaveGame", true);
        ini.SetValue("Settings", "SaveGameName", Path.GetFileName(saveFileName));
        ini.SetValue("Settings", "Firestorm", false);
        return ini;
    }
}
