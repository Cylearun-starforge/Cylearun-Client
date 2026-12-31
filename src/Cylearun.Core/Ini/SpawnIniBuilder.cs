using Cylearun.Core.Models;
using Cylearun.Core.Services;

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
        options = map.ApplyForcedOptions(options, network: false);
        var modeDef = map.GetMode(options.GameMode);
        if (modeDef?.MultiplayerOnly == true)
            throw new InvalidOperationException("当前模式或地图仅支持联机对战。");
        if (modeDef?.HumanPlayersOnly == true && active.Any(s => s.State == SlotState.Bot))
            throw new InvalidOperationException("当前模式或地图仅允许人类玩家参战，请移除电脑席位。");
        ApplyTeamRules(active, modeDef);
        var player = active[0];
        // Cylearun ClientDefinitions.ini limits the player name to 14 characters.
        if (player.DisplayName.Length > 14 || player.DisplayName.Any(char.IsControl) || player.DisplayName.Contains(';'))
            throw new InvalidOperationException("请将昵称限制在 14 个字符内，不要包含分号或换行。");

        List<PlayerSlot> combatants;
        if (modeDef?.IsCoop == true)
        {
            if (active.Any(IsObserver))
                throw new InvalidOperationException("合作任务不支持观察者模式。");
            combatants = active;
        }
        else if (!IsObserver(player) && map.MinPlayers <= 1 && active.Count == 1)
        {
            combatants = active;
        }
        else
        {
            combatants = RequireOpponents(active, IsObserver(player)
                ? "观战需要至少两名互相敌对的电脑。"
                : "请至少添加一名与玩家敌对的电脑。");
        }

        var available = map.SpawnPoints.Select(p => p.Index).Where(i => i is >= 1 and <= MaxPlayers).ToHashSet();
        int capacity = Math.Min(map.MaxPlayers, available.Count);
        if (combatants.Count < map.MinPlayers || combatants.Count > capacity)
            throw new InvalidOperationException($"地图需要 {map.MinPlayers} 至 {capacity} 名参战者，请调整席位。");
        foreach (var slot in combatants)
        {
            if (slot.SpawnLocation != 0 && !available.Remove(slot.SpawnLocation))
                throw new InvalidOperationException("出生点重复或不可用，请重新选择。");
        }

        int seed = randomSeed ?? Random.Shared.Next();
        var rng = new Random(seed);
        var ini = new IniDocument();
        ini.SetValue("Settings", "Scenario", "spawnmap.ini");
        WriteModeOptions(ini, options, map);
        ini.SetValue("Settings", "PlayerCount", 1);
        ini.SetValue("Settings", "Seed", seed);
        WriteMatchOptions(ini, options);
        WritePlayers(ini, active, rng, null, map, modeDef, traditionalSkirmish: true);
        WriteForcedSettings(ini, modeDef);
        ApplyMapSpawnOverrides(ini, modeDef, active);
        ini.SetValue("Settings", "WriteStatistics", true, "True", "False");
        return ini;
    }

    private static bool IsObserver(PlayerSlot slot) =>
        FactionCatalog.Observer.Id.Equals(slot.FactionId, StringComparison.OrdinalIgnoreCase);

    private static List<PlayerSlot> RequireOpponents(List<PlayerSlot> seats, string message)
    {
        if (seats.Any(s => s.State == SlotState.Bot && IsObserver(s)))
            throw new InvalidOperationException("电脑不能选择观察者。");
        var combatants = seats.Where(s => !IsObserver(s)).ToList();
        if (combatants.Count < 2 || (combatants[0].Team != PlayerTeam.None &&
            combatants.All(s => s.Team == combatants[0].Team)))
            throw new InvalidOperationException(message);
        return combatants;
    }

    private static void ApplyTeamRules(List<PlayerSlot> seats, GameModeDefinition? definition)
    {
        if (definition?.IsCoop == true)
        {
            for (int i = 0; i < seats.Count; i++)
            {
                seats[i] = seats[i].Copy();
                seats[i].Team = PlayerTeam.A;
            }
            return;
        }
        if (definition?.ForceNoTeams != true) return;
        for (int i = 0; i < seats.Count; i++)
        {
            seats[i] = seats[i].Copy();
            seats[i].Team = PlayerTeam.None;
        }
    }

    private static void ApplyMapSpawnOverrides(IniDocument ini, GameModeDefinition? definition, IReadOnlyList<PlayerSlot> activeSlots)
    {
        if (definition == null) return;
        if (definition.ForcedCredits >= 0) ini.SetValue("Settings", "Credits", definition.ForcedCredits);
        if (definition.ForcedUnitCount >= 0) ini.SetValue("Settings", "UnitCount", definition.ForcedUnitCount);
        int playerHouseCount = activeSlots.Count;
        int extraCoop = definition.IsCoop ? definition.AllyHouses.Count + definition.EnemyHouses.Count : 0;
        if (definition.IsCoop)
        {
            int userBotCount = activeSlots.Count(s => s.State == SlotState.Bot);
            ini.SetValue("Settings", "AIPlayers", userBotCount + extraCoop);
        }
        int neutralIdx = playerHouseCount + extraCoop + 1;
        int specialIdx = playerHouseCount + extraCoop + 2;
        if (definition.NeutralHouseColor >= 0) ini.SetValue("HouseColors", $"Multi{neutralIdx}", definition.NeutralHouseColor);
        if (definition.SpecialHouseColor >= 0) ini.SetValue("HouseColors", $"Multi{specialIdx}", definition.SpecialHouseColor);
        if (definition.Bases.HasValue) ini.SetValue("Settings", "Bases", definition.Bases.Value, "True", "False");
    }

    private static void WriteForcedSettings(IniDocument ini, GameModeDefinition? definition)
    {
        if (definition == null) return;
        foreach (var (key, value) in definition.ForcedSpawnIniOptions)
            ini.SetValue("Settings", key, value);
    }

    private static void WriteModeOptions(IniDocument ini, GameMatchOptions options, GameMapInfo? map, bool network = false)
    {
        var mode = GameModeCatalog.CatalogId(options.GameMode);
        if (map != null && (map.IsIndexedBattleMap || !map.IsOfficial) && !map.SupportsMode(mode))
            throw new InvalidOperationException("当前地图不支持所选游戏模式，请选择传统模式或其他可用模式。");
        ini.MatchRules = options.Copy();
        ini.IsNetworkMatch = network;
        var label = map?.GetMode(mode)?.UIName;
        ini.SetValue("Settings", "UIGameMode", string.IsNullOrWhiteSpace(label) ? mode : label);
        if (map != null) WriteMapIdentity(ini, map);
        // Preserve the position of GameMode in existing launch files.
        if (map?.GetMode(mode)?.ForcedSpawnIniOptions.TryGetValue("GameMode", out var engineMode) == true)
            ini.SetValue("Settings", "GameMode", engineMode);
        ini.SetValue("Settings", "AlliesAllowed", options.AllyInGame, "True", "False");
        // SkirmishLobby and LC MultiplayerGameLobby have different first two speed entries.
        ini.SetValue("Settings", "GameSpeed", options.Fps switch
        {
            60 when network && map?.IsLightCone == true => 0,
            > 60 => 0, 60 or 45 => 1, 20 => 3, 15 => 4, 12 => 5, 10 => 6, _ => 2
        });
    }

    internal static void WriteMapIdentity(IniDocument ini, GameMapInfo map)
    {
        if (map.IsIndexedBattleMap)
        {
            string mapId = string.IsNullOrEmpty(map.CatalogKey)
                ? @"Maps\Battle\" + Path.GetFileNameWithoutExtension(map.FilePath)
                : map.CatalogKey;
            ini.SetValue("Settings", "MapID", mapId);
        }
        ini.SetValue("Settings", "UIMapName", string.IsNullOrWhiteSpace(map.CatalogDescription)
            ? map.DisplayName : map.CatalogDescription);
    }

    private static void WriteMatchOptions(IniDocument ini, GameMatchOptions options)
    {
        ini.SetValue("Settings", "BuildOffAlly", options.BuildOnAlly, "True", "False");
        ini.SetValue("Settings", "Crates", options.Crate, "True", "False");
        ini.SetValue("Settings", "ShortGame", options.FastGame, "True", "False");
        ini.SetValue("Settings", "MCVRedeploy", options.McvRedeploy, "True", "False");
        ini.SetValue("Settings", "Superweapons", options.Superweapons, "True", "False");
        ini.SetValue("Settings", "MultiEngineer", options.MultiEngineer, "True", "False");
        ini.SetValue("Settings", "TechLevel", options.TechLevel);
        ini.SetValue("Settings", "FogOfWar", false);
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
            .ToList();

        if (activeSlots.Count == 0)
            throw new InvalidOperationException("至少需要一名玩家或 AI 才能生成启动配置。");

        var rng = randomSeed.HasValue ? new Random(randomSeed.Value) : new Random();
        var ini = new IniDocument();
        bool lightCone = map?.IsLightCone == true;

        // [Settings] global match options
        var modeDef = map?.GetMode(options.GameMode);
        if (networkSession == null && modeDef?.MultiplayerOnly == true)
            throw new InvalidOperationException("当前模式或地图仅支持联机对战。");
        if (modeDef?.HumanPlayersOnly == true && activeSlots.Any(s => s.State == SlotState.Bot))
            throw new InvalidOperationException("当前模式或地图仅允许人类玩家参战，请移除电脑席位。");
        if (modeDef?.IsCoop == true && activeSlots.Any(IsObserver))
            throw new InvalidOperationException("合作任务不支持观察者模式。");

        ini.SetValue("Settings", "Scenario", scenarioFileName);
        if (networkSession != null && GameModeCatalog.IsValidId(options.GameMode))
        {
            if (map != null) options = map.ApplyForcedOptions(options, network: true);
            ApplyTeamRules(activeSlots, modeDef);
            WriteModeOptions(ini, options, map, network: true);
        }
        else if (networkSession != null && lightCone)
            throw new InvalidOperationException("当前光锥版本不支持此模式，请选择传统模式或其他可用模式。");
        else
        {
            ApplyTeamRules(activeSlots, modeDef);
            ini.SetValue("Settings", "GameSpeed", options.ToYrGameSpeed());
            ini.SetValue("Settings", "GameMode", options.GameMode);
        }
        ini.SetValue("Settings", "Firestorm", false);
        ini.SetValue("Settings", "CustomLoadScreen", string.Empty);
        ini.SetValue("Settings", "IsSinglePlayer", networkSession == null && isSinglePlayer);
        if (!lightCone) ini.SetValue("Settings", "SidebarHack", true, "True", "False");
        WriteMatchOptions(ini, options);
        if (ini.MatchRules == null) ini.SetValue("Settings", "FogOfWar", options.WarFog, "True", "False");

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
            if (activeSlots.Any(IsObserver))
                RequireOpponents(activeSlots, "观战需要至少两名互相敌对的参战者（含电脑）。");
            int resolvedSeed = randomSeed ?? rng.Next();
            rng = new Random(resolvedSeed);
            ini.SetValue("Settings", "Seed", resolvedSeed);
        }
        WritePlayers(ini, activeSlots, rng, networkSession, map, modeDef, traditionalSkirmish: false);
        if (networkSession != null)
        {
            WriteForcedSettings(ini, modeDef);
            ApplyMapSpawnOverrides(ini, modeDef, activeSlots);
        }
        else if (modeDef?.IsCoop == true)
        {
            ApplyMapSpawnOverrides(ini, modeDef, activeSlots);
        }
        ini.SetValue("Settings", "WriteStatistics", true, "True", "False");
        return ini;
    }

    private static void WritePlayers(
        IniDocument ini, List<PlayerSlot> activeSlots, Random rng,
        NetworkMatchSessionConfig? networkSession, GameMapInfo? map, GameModeDefinition? modeDef, bool traditionalSkirmish)
    {
        bool isCoop = modeDef?.IsCoop == true;
        int coopHouseCount = isCoop ? modeDef!.AllyHouses.Count + modeDef.EnemyHouses.Count : 0;
        if (activeSlots.Count + coopHouseCount > MaxPlayers)
            throw new InvalidOperationException($"参战者、合作阵营与观察者合计不能超过 {MaxPlayers} 个席位。");
        bool lightCone = map?.IsLightCone == true;
        var gameOptions = map?.GameOptions ?? FactionCatalog.Load(null, lightCone);
        var playableFactions = gameOptions.Sides;
        var fullPalette = gameOptions.Colors;
        var disallowedColorIndices = new HashSet<int>();
        if (modeDef != null)
        {
            foreach (int cPos in modeDef.DisallowedPlayerColors)
                if (cPos >= 0 && cPos < fullPalette.Count)
                    disallowedColorIndices.Add(fullPalette[cPos].Index);
        }
        var palette = fullPalette.Where(c => !disallowedColorIndices.Contains(c.Index)).ToList();
        if (palette.Count == 0)
            throw new InvalidOperationException("当前模式或地图没有可用颜色。");
        var validColors = palette.Select(c => c.Index).ToHashSet();
        if ((traditionalSkirmish || networkSession != null) && validColors.Count < activeSlots.Count)
            throw new InvalidOperationException("当前模式或地图的可用颜色数量不足，无法为所有席位分配不重复的颜色。");

        int userBotCount = activeSlots.Count(s => s.State == SlotState.Bot);
        ini.SetValue("Settings", "AIPlayers", userBotCount + coopHouseCount);
        var usedColors = activeSlots.Select(s => s.ColorIndex).Where(validColors.Contains).ToHashSet();
        var teamMembers = new Dictionary<PlayerTeam, List<int>>
        {
            [PlayerTeam.A] = new(),
            [PlayerTeam.B] = new(),
            [PlayerTeam.C] = new(),
            [PlayerTeam.D] = new()
        };

        var humans = activeSlots.Where(s => s.State == SlotState.Human).ToList();
        if (isCoop && humans.Count >= 2)
            ini.SetValue("Settings", "AutoSurrender", false, "True", "False");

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
            bool isObserver = IsObserver(slot);
            if (!isObserver && !string.IsNullOrWhiteSpace(slot.FactionId) &&
                !gameOptions.SupportsSide(slot.FactionId) &&
                FactionCatalog.AllPlayable.Any(f => f.Id.Equals(slot.FactionId, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("当前游戏版本不支持所选阵营，请确认各方游戏版本并重新选择阵营。");
            }

            var disallowedSides = new bool[playableFactions.Count];
            if (modeDef != null)
            {
                var sideRules = slot.State == SlotState.Human
                    ? modeDef.DisallowedHumanPlayerSides
                    : modeDef.DisallowedComputerPlayerSides;
                foreach (int sIdx in sideRules)
                    if (sIdx >= 0 && sIdx < disallowedSides.Length)
                        disallowedSides[sIdx] = true;
            }
            int allowedSideCount = disallowedSides.Count(d => !d);
            if (!isObserver && allowedSideCount == 0)
                throw new InvalidOperationException("当前模式或地图没有可用阵营。");

            var faction = gameOptions.GetById(slot.FactionId);
            int resolvedSide;
            if (isObserver)
            {
                // XNA draws a side even for spectators before applying SpectatorInternalSideIndex.
                int drawn = 0;
                if (allowedSideCount > 0)
                {
                    do drawn = rng.Next(playableFactions.Count);
                    while (disallowedSides[drawn]);
                }
                resolvedSide = gameOptions.SpectatorInternalSideIndex ?? playableFactions[drawn].SideIndex;
            }
            else if (allowedSideCount == 1)
            {
                int sole = Array.IndexOf(disallowedSides, false);
                resolvedSide = playableFactions[sole].SideIndex;
            }
            else if (faction.RandomSideIndices.Count > 0)
            {
                int disabledInSelector = faction.RandomSideIndices.Count(i => disallowedSides[i]);
                int pick;
                if (disabledInSelector >= faction.RandomSideIndices.Count - 1)
                {
                    do pick = rng.Next(playableFactions.Count);
                    while (disallowedSides[pick]);
                }
                else
                {
                    do pick = faction.RandomSideIndices[rng.Next(faction.RandomSideIndices.Count)];
                    while (disallowedSides[pick]);
                }
                resolvedSide = playableFactions[pick].SideIndex;
            }
            else if (faction.SideIndex < 0 || (faction.CatalogIndex >= 0 && disallowedSides[faction.CatalogIndex]))
            {
                int pick;
                do pick = rng.Next(playableFactions.Count);
                while (disallowedSides[pick]);
                resolvedSide = playableFactions[pick].SideIndex;
            }
            else
            {
                resolvedSide = faction.SideIndex;
            }

            int resolvedColor = slot.ColorIndex;
            if (!validColors.Contains(resolvedColor) ||
                ((traditionalSkirmish || networkSession != null) && assigned.Contains(resolvedColor)))
            {
                var free = palette.FirstOrDefault(c => !usedColors.Contains(c.Index))
                    ?? palette.FirstOrDefault(c => !assigned.Contains(c.Index));
                if (free == null)
                    throw new InvalidOperationException("当前模式或地图的可用颜色数量不足，无法为所有席位分配不重复的颜色。");
                resolvedColor = free.Index;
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
            if (isObserver)
            {
                // XNA PlayerHouseInfo.RandomizeStart reserves waypoint 90 for spectators.
                ini.SetValue("IsSpectator", multiTag, true, "True", "False");
                ini.SetValue("SpawnLocations", multiTag, 90);
            }
            else if (slot.SpawnLocation != 0)
            {
                if (slot.SpawnLocation is < 1 or > MaxPlayers)
                    throw new InvalidOperationException("出生点无效，请重新选择。");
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

        var coopEnemyIndices = new List<int>();
        if (isCoop && modeDef != null)
        {
            int nextMultiId = resolved.Count + 1;
            void WriteCoopHouse(CoopHouseInfo house, List<int> team)
            {
                string multiTag = $"Multi{nextMultiId}";
                int side = house.Side == -1 ? rng.Next(0, playableFactions.Count) : house.Side;
                ini.SetValue("HouseHandicaps", multiTag, modeDef.CoopDifficultyLevel);
                ini.SetValue("HouseCountries", multiTag, side);
                ini.SetValue("HouseColors", multiTag, house.Color);
                ini.SetValue("SpawnLocations", multiTag, house.StartingLocation);
                team.Add(nextMultiId - 1);
                nextMultiId++;
            }

            foreach (var ally in modeDef.AllyHouses)
                WriteCoopHouse(ally, teamMembers[PlayerTeam.A]);
            foreach (var enemy in modeDef.EnemyHouses)
                WriteCoopHouse(enemy, coopEnemyIndices);
        }

        // Write bidirectional [Multi{i+1}_Alliances] for every team with >= 2 members
        foreach (var members in teamMembers.Values.Append(coopEnemyIndices))
        {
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
