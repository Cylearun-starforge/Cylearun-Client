using Cylearun.Core.Models;
using Cylearun.Core.Services;
using MessagePack;

namespace Cylearun.Core.Net.CnCNet;

// R2 appends these rules to the original single-packet CYMP/LCMP snapshot.
// The map and mode are carried once, in the enclosing room state.
[MessagePackObject]
public sealed class RoomRules
{
    [Key(0)] public int Credits { get; set; }
    [Key(1)] public int UnitCount { get; set; }
    [Key(2)] public int Fps { get; set; }
    [Key(3)] public string BattleTime { get; set; } = "";
    [Key(4)] public int Flags { get; set; }
    [Key(5)] public int TechLevel { get; set; }
    [Key(6)] public byte[] RuleHash { get; set; } = Array.Empty<byte>();

    internal static void Validate(GameMatchOptions options, GameModeDefinition? mode = null, bool allowPendingDirectLock = false)
    {
        int directCredits = -1;
        bool hasDirectCredits = mode != null && mode.TryGetDirectCreditsLock(out directCredits, out _);
        bool creditsAllowed = allowPendingDirectLock
            ? options.Credits >= 0
            : hasDirectCredits && options.RuleHash is { Length: 64 }
                ? options.Credits == directCredits
                : (hasDirectCredits && options.Credits == directCredits) ||
                  (options.Credits is >= 10000 and <= 50000 &&
                   (options.RuleHash is not { Length: 64 } || GameMatchOptions.CreditCandidates.Contains(options.Credits)));

        int directUnits = -1;
        bool hasDirectUnits = mode != null && mode.TryGetDirectUnitCountLock(out directUnits, out _);
        bool unitsAllowed = allowPendingDirectLock
            ? options.UnitCount >= 0
            : hasDirectUnits && options.RuleHash is { Length: 64 }
                ? options.UnitCount == directUnits
                : (hasDirectUnits && options.UnitCount == directUnits) ||
                  GameMatchOptions.UnitCountCandidates.Contains(options.UnitCount);

        if (!GameModeCatalog.IsValidId(options.GameMode) ||
            !creditsAllowed ||
            !unitsAllowed ||
            options.Fps is not (10 or 12 or 15 or 20 or 30 or 45 or 60 or 120) ||
            options.TechLevel is < 1 or > 10 ||
            !GameMatchOptions.BattleTimeCandidates.Any(t => t.Key == options.BattleTime) ||
            options.RuleHash is not { Length: 0 or 64 } ||
            options.RuleHash.Any(c => !Uri.IsHexDigit(c) || char.IsUpper(c)))
            throw new InvalidOperationException("房间模式、规则选项或校验信息无效，请重新同步。");
    }

    internal static RoomRules From(GameMatchOptions o) => new()
    {
        Credits = o.Credits, UnitCount = o.UnitCount, Fps = o.Fps, BattleTime = o.BattleTime,
        TechLevel = o.TechLevel, RuleHash = Convert.FromHexString(o.RuleHash),
        Flags = (o.Crate ? 1 : 0) | (o.FastGame ? 2 : 0) | (o.FreeRadar ? 4 : 0) |
            (o.AllyInGame ? 8 : 0) | (o.BuildOnAlly ? 16 : 0) | (o.AutoRepair ? 32 : 0) |
            (o.MultiEngineer ? 64 : 0) | (o.WarFog ? 128 : 0) | (o.HideLocation ? 256 : 0) |
            (o.DayNight ? 512 : 0) | (o.ExtremeWeather ? 1024 : 0) | (o.McvRedeploy ? 2048 : 0) |
            (o.Superweapons ? 4096 : 0) | (o.NavalCombat ? 8192 : 0) | (o.BrutalAi ? 16384 : 0)
    };

    internal GameMatchOptions ToMatchOptions(string mode) => new()
    {
        GameMode = mode, Credits = Credits, UnitCount = UnitCount, Fps = Fps, BattleTime = BattleTime,
        TechLevel = TechLevel, RuleHash = Convert.ToHexString(RuleHash).ToLowerInvariant(),
        Crate = (Flags & 1) != 0, FastGame = (Flags & 2) != 0, FreeRadar = (Flags & 4) != 0,
        AllyInGame = (Flags & 8) != 0, BuildOnAlly = (Flags & 16) != 0, AutoRepair = (Flags & 32) != 0,
        MultiEngineer = (Flags & 64) != 0, WarFog = (Flags & 128) != 0, HideLocation = (Flags & 256) != 0,
        DayNight = (Flags & 512) != 0, ExtremeWeather = (Flags & 1024) != 0, McvRedeploy = (Flags & 2048) != 0,
        Superweapons = (Flags & 4096) != 0, NavalCombat = (Flags & 8192) != 0, BrutalAi = (Flags & 16384) != 0
    };
}
