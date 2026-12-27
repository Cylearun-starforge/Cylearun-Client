namespace Cylearun.Core.Services;

public sealed record MatchConclusion(SkirmishOutcome Outcome, TimeSpan Duration, int? SawCompletion,
    int? ExitFrame, bool SilentShutdownFault, string? MatchResult, string? CrashSummary = null)
{
    public MatchRecordEntry? ToRecord(string mapName, string mode, string faction, DateTimeOffset started)
    {
        if (Outcome != SkirmishOutcome.Exited || MatchResult == null) return null;
        return new MatchRecordEntry
        {
            MapName = mapName, Mode = mode, FactionName = faction, Result = MatchResult,
            Duration = Duration.TotalHours < 1 ? Duration.ToString(@"mm\:ss") :
                FormattableString.Invariant($"{(int)Duration.TotalHours:00}:{Duration.Minutes:00}:{Duration.Seconds:00}"),
            TimestampIso = started.ToString("O")
        };
    }
}
