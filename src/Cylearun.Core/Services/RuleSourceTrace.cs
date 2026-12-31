#if DEBUG || DEVELOPER
namespace Cylearun.Core.Services;

public enum RuleLayerKind
{
    Map,
    Mode,
    GlobalCode,
    MultiplayerGlobalCode,
    Options,
    DebugOverlay
}

public sealed record RuleLayerEntry(
    RuleLayerKind Kind,
    string Source,
    string? ValueBefore,
    string? ValueAfter,
    bool DefinesKey,
    bool FileMissing = false,
    bool Skipped = false,
    string? RejectionReason = null)
{
    public bool Rejected => !string.IsNullOrEmpty(RejectionReason);
    public bool Changed => !string.Equals(ValueBefore, ValueAfter, StringComparison.Ordinal);
}

public sealed record RuleSourceTrace(
    string Section,
    string Key,
    string? FinalValue,
    IReadOnlyList<RuleLayerEntry> Layers,
    string ModeId = "",
    string ModeUiName = "",
    string EngineGameMode = "",
    IReadOnlyDictionary<string, string>? LockedOptions = null);
#endif
