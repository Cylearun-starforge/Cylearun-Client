using System.Text.RegularExpressions;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public enum MatchKind { Skirmish, Multiplayer, Raid, Campaign, Save }

/// <summary>Allowlisted launch metadata. No passwords, endpoints, file paths or raw room packets.</summary>
public sealed record MatchDiagnostics(bool LightCone, MatchKind Kind, string Map, string MapId, string Mode,
    IReadOnlyList<string> Players, string Room = "", string Tunnel = "", int Protocol = 0, int PingMs = -1)
{
    internal const string VersionPattern = @"(?:-|[vV]?[0-9][0-9A-Za-z.+_-]{0,63})";

    public static MatchDiagnostics ForMultiplayer(bool lightCone, MultiplayerRoomInfo room, NetworkMatchSessionConfig launch) =>
        new(lightCone, MatchKind.Multiplayer, room.MapName, launch.OfficialMapId, GameModeCatalog.CatalogId(room.GameMode),
            launch.PlayerNames, room.ChannelName, launch.TunnelName, launch.TunnelVersion, launch.TunnelPingMs);

    internal string Fields(SupportRedactor redactor, string version)
    {
        string Text(string value) => redactor.Quote(value, 256);
        if (!Regex.IsMatch(version, @"\A" + VersionPattern + @"\z")) version = "-";
        var fields = $" engine={(LightCone ? "LC" : "CY")} engineVersion={version} match={Kind.ToString().ToLowerInvariant()}" +
            $" map={Text(Map)} mapId={Text(MapId)} mode={Text(Mode)} players={Text(string.Join(',', Players))}";
        if (Kind == MatchKind.Multiplayer)
            fields += $" room={Text(Room)} tunnel={Text(Tunnel)}" +
                FormattableString.Invariant($" protocol={(Protocol is 2 or 3 ? $"V{Protocol}" : "-")} pingMs={PingMs}");
        return fields;
    }
}

/// <summary>Explicit per-attempt handle, retained across asynchronous settlement and return to the lobby.</summary>
public sealed class SupportMatch
{
    private const string Text = SupportRedactor.Quoted;
    private const string Crash = @"0x[0-9A-Fa-f]{8}(?: [A-Za-z0-9_.-]{1,64}\.(?i:exe|dll|yrp) {0,4}\+ {0,4}(?:0[xX])?[0-9A-Fa-f]{1,8})?";
    internal const string Pattern = @"(?: session=(?<id>[1-9][0-9]{0,16})(?:" +
        @" engine=(?<engine>LC|CY) engineVersion=(?<engineVersion>" + MatchDiagnostics.VersionPattern +
        ") match=(?<kind>skirmish|multiplayer|raid|campaign|save)" +
        " map=" + Text + " mapId=" + Text + " mode=" + Text + " players=" + Text +
        "(?: room=" + Text + " tunnel=" + Text + @" protocol=(?:V[23]|-) pingMs=-?[0-9]+)?" +
        @"| mapSha1=(?:[a-fA-F0-9]{8}|-) ruleHash=(?:[a-fA-F0-9]{8}|-)" +
        @"| exitFrame=(?:[0-9]+|-) durationMs=[0-9]+ SawCompletion=[01-] silentC0000005=[01] result=" + Text +
        "(?: crash=\"" + Crash + "\")?| return=(?:restored|left|failed))?)?";

    private readonly SupportLog _log;
    private readonly string _session;

    internal SupportMatch(SupportLog log, long id)
    {
        _log = log;
        _session = FormattableString.Invariant($" session={id}");
    }

    private static string Prefix(string hash) => hash.Length >= 8 && hash.All(Uri.IsHexDigit) ? hash[..8] : "-";

    public void Started(string mapSha1 = "", string ruleHash = "") => _log.RecordMatch(SupportEvent.GameStarted,
        _session + $" mapSha1={Prefix(mapSha1)} ruleHash={Prefix(ruleHash)}");

    public void LaunchFailed(Exception? error = null) => _log.RecordMatch(SupportEvent.GameLaunchFailed, _session, error);
    public void HistorySaveFailed(Exception error) => _log.RecordMatch(SupportEvent.HistorySaveFailed, _session, error);

    public void Conclude(MatchConclusion conclusion)
    {
        var frame = conclusion.ExitFrame is >= 0 ? conclusion.ExitFrame.ToString() : "-";
        var completion = conclusion.SawCompletion is 0 or 1 ? conclusion.SawCompletion.ToString() : "-";
        var fields = FormattableString.Invariant($" exitFrame={frame} durationMs={Math.Max(0, (long)conclusion.Duration.TotalMilliseconds)} SawCompletion={completion} silentC0000005={(conclusion.SilentShutdownFault ? 1 : 0)}") +
            $" result={_log.Redactor.Quote(conclusion.MatchResult ?? "-", 32)}";
        if (conclusion.Outcome == SkirmishOutcome.Crashed && conclusion.CrashSummary?.Replace('\t', ' ') is { } crash &&
            Regex.IsMatch(crash, @"\A" + Crash + @"\z"))
            fields += $" crash=\"{crash}\"";
        _log.RecordMatch(SupportLog.OutcomeEvent(conclusion.Outcome), _session + fields);
    }

    public void ReturnToRoom(bool restored, Exception? error = null) => _log.RecordMatch(SupportEvent.RoomReturn,
        _session + " return=" + (error != null ? "failed" : restored ? "restored" : "left"), error);
}
