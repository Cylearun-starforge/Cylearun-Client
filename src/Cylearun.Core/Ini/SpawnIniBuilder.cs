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

    public static IniDocument BuildSkirmishIni(
        IReadOnlyList<PlayerSlot> slots,
        GameMatchOptions options,
        GameMapInfo? map,
        int? randomSeed = null)
    {
        if (map == null)
            throw new InvalidOperationException("请先选择遭遇战地图。");
        // Multi1 is always the local player, followed by AI houses in seat order.
        var active = slots.Where(s => s.State != SlotState.Empty)
            .OrderByDescending(s => s.State == SlotState.Human).ToList();
        if (active.Count(s => s.State == SlotState.Human) != 1)
            throw new InvalidOperationException("遭遇战需要一名本地玩家。");
        if (active.Any(s => FactionCatalog.GetById(s.FactionId) == FactionCatalog.Observer))
            throw new InvalidOperationException("传统遭遇战暂不支持观察者，请选择参战阵营。");
        var player = active[0];
        // Cylearun ClientDefinitions.ini limits the player name to 14 characters.
        if (player.DisplayName.Length > 14 || player.DisplayName.Any(char.IsControl) || player.DisplayName.Contains(';'))
            throw new InvalidOperationException("请将昵称限制在 14 个字符内，不要包含分号或换行。");
        if (!active.Any(s => s.State == SlotState.Bot && (s.Team == PlayerTeam.None || s.Team != player.Team)))
            throw new InvalidOperationException("请至少添加一名与玩家敌对的电脑。");

        var available = map.SpawnPoints.Select(p => p.Index).Where(i => i is >= 1 and <= MaxPlayers).ToHashSet();
        int capacity = Math.Min(map.MaxPlayers, available.Count);
        if (active.Count < map.MinPlayers || active.Count > capacity)
            throw new InvalidOperationException($"地图需要 {map.MinPlayers} 至 {capacity} 名参战者，请调整席位。");
        foreach (var slot in active)
        {
            if (slot.SpawnLocation != 0 && !available.Remove(slot.SpawnLocation))
                throw new InvalidOperationException("出生点重复或不可用，请重新选择。");
        }

        int seed = randomSeed ?? Random.Shared.Next();
        var ini = new IniDocument();
        ini.SetValue("Settings", "Scenario", "spawnmap.ini");
        WriteTraditionalOptions(ini, options, map);
        ini.SetValue("Settings", "PlayerCount", 1);
        ini.SetValue("Settings", "Seed", seed);
        WriteMatchOptions(ini, options);
        WritePlayers(ini, active, new Random(seed), null, map.IsLightCone, traditionalSkirmish: true);
        return ini;
    }

    private static void WriteTraditionalOptions(IniDocument ini, GameMatchOptions options, GameMapInfo? map)
    {
        ini.SetValue("Settings", "UIGameMode", "标准对决-传统");
        if (map != null) ini.SetValue("Settings", "UIMapName", map.DisplayName);
        ini.SetValue("Settings", "GameMode", 1);
        ini.SetValue("Settings", "AlliesAllowed", options.AllyInGame, "True", "False");
        // The legacy launcher writes the speed list index. Zero means uncapped.
        ini.SetValue("Settings", "GameSpeed", options.Fps switch { > 60 => 0, 60 => 1, _ => 2 });
    }

    private static void WriteMatchOptions(IniDocument ini, GameMatchOptions options)
    {
        ini.SetValue("Settings", "BuildOffAlly", options.BuildOnAlly, "True", "False");
        ini.SetValue("Settings", "Crates", options.Crate, "True", "False");
        ini.SetValue("Settings", "ShortGame", options.FastGame, "True", "False");
        ini.SetValue("Settings", "MCVRedeploy", true, "True", "False");
        ini.SetValue("Settings", "Credits", options.Credits);
        ini.SetValue("Settings", "UnitCount", options.UnitCount);
    }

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
        bool lightCone = map?.IsLightCone == true;

        // [Settings] global match options
        ini.SetValue("Settings", "Scenario", scenarioFileName);
        if (networkSession != null && options.GameMode is GameMatchOptions.TraditionalMode or "标准对战(传统)" or "标准对决-传统")
            WriteTraditionalOptions(ini, options, map);
        else if (networkSession != null && lightCone)
            throw new InvalidOperationException("光锥开发版联机仅支持标准对战[传统]，请更换房间。");
        else
        {
            ini.SetValue("Settings", "GameSpeed", options.ToYrGameSpeed());
            ini.SetValue("Settings", "GameMode", options.GameMode);
        }
        ini.SetValue("Settings", "Firestorm", false);
        ini.SetValue("Settings", "CustomLoadScreen", string.Empty);
        ini.SetValue("Settings", "IsSinglePlayer", networkSession == null && isSinglePlayer);
        if (!lightCone) ini.SetValue("Settings", "SidebarHack", true, "True", "False");
        WriteMatchOptions(ini, options);
        ini.SetValue("Settings", "MultiEngineer", options.MultiEngineer, "True", "False");
        ini.SetValue("Settings", "FogOfWar", options.WarFog, "True", "False");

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

        if (networkSession != null)
        {
            int resolvedSeed = randomSeed ?? rng.Next();
            rng = new Random(resolvedSeed);
            ini.SetValue("Settings", "Seed", resolvedSeed);
        }
        WritePlayers(ini, activeSlots, rng, networkSession, lightCone, traditionalSkirmish: false);
        return ini;
    }

    private static void WritePlayers(
        IniDocument ini, List<PlayerSlot> activeSlots, Random rng,
        NetworkMatchSessionConfig? networkSession, bool lightCone, bool traditionalSkirmish)
    {
        ini.SetValue("Settings", "AIPlayers", activeSlots.Count(s => s.State == SlotState.Bot));
        var playableFactions = lightCone ? FactionCatalog.BygoneFactions : FactionCatalog.AllPlayable;
        var usedColors = activeSlots.Select(s => s.ColorIndex).ToHashSet();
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
            var local = humans.FirstOrDefault(s => s.IsLocalPlayer)
                ?? humans.FirstOrDefault(s => string.Equals(s.DisplayName, networkSession.LocalPlayerName, StringComparison.OrdinalIgnoreCase))
                ?? humans.FirstOrDefault() ?? throw new InvalidOperationException("Network matches require a human player.");
            humans.Remove(local);
            humans.Insert(0, local);
            ini.SetValue("Settings", "PlayerCount", humans.Count);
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
            int resolvedSide = faction.SideIndex < 0
                ? playableFactions[rng.Next(playableFactions.Count)].SideIndex
                : faction.SideIndex;
            // LC's [Countries] starts with Americans at zero. CY starts at one.
            if (lightCone)
            {
                resolvedSide = isObserver ? 0 : resolvedSide - 1;
                if (resolvedSide < 0 || resolvedSide >= playableFactions.Count)
                    throw new InvalidOperationException("光锥开发版不支持所选阵营，请确认各方游戏版本并重新选择阵营。");
            }

            int resolvedColor = slot.ColorIndex;
            if (resolvedColor < 0 || resolvedColor >= YrColorPalette.Colors.Count ||
                ((traditionalSkirmish || networkSession != null) && assigned.Contains(resolvedColor)))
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

        // The IRC nickname limit is one character longer than ClientDefinitions.ini.
        // Allocate engine aliases in shared house order, never in local/remote order.
        var reservedNames = humans.Select(h => h.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int nextAlias = 1;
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
                // The bundled spawner drops a non-ASCII local name, leaving zero players
                // when the scenario loads. Preserve the profile and localized map titles.
                string name = slot.DisplayName;
                if (traditionalSkirmish && name.Any(c => c > 127)) name = "Commander";
                if (networkSession != null && (name.Length > 14 || name.Any(c => c > 127)))
                {
                    do { name = $"LCPlayer{nextAlias++}"; } while (!reservedNames.Add(name));
                }
                ini.SetValue(section, "Name", name);
                ini.SetValue(section, "Side", resolvedSide);
                ini.SetValue(section, "Color", resolvedColor);
                if (traditionalSkirmish || isObserver || networkSession != null)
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
                if (!traditionalSkirmish && !string.IsNullOrWhiteSpace(slot.BotStyle))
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
