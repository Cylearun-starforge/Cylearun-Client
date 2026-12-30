using Cylearun.Core.Models;
using Cylearun.Core.Services;

namespace Cylearun.Diagnostics;

public interface IDiagnosticsHost
{
    LauncherSettings Settings { get; }
    string CurrentStatusSummary { get; }
    bool ShowPolygonWireframes { get; set; }
    bool OfficialYrChannelsEnabled { get; }
    event Action<bool, string>? RawIrcTraffic;

    string GenerateCurrentSpawnIniPreview(out string commandLine);
    string GenerateCurrentSpawnMapPreview(out byte[] rawBytes, out string summary);

    void ApplyGameDirectoryOverride(string path);
    string? AutoDetectGameDirectory();
    void UpdateLaunchProtocol(GameLaunchMethod method, string customExe, string customArgs);
    void LoadExternalSaveFile(string savePath);
    Task SetOfficialYrChannelsEnabledAsync(bool enabled);
    void InjectOfflineDemoRooms();
    void SaveSettings();

    IReadOnlyList<RuleOverlayEntry> AvailableRuleOverlays { get; }
    IReadOnlyList<string> ActiveDiagnosticOverlays { get; }
    IReadOnlyList<RuleOverlayEntry> RefreshRuleOverlays();
    bool IsDiagnosticOverlayActive(string relativePath);
    void SetDiagnosticOverlay(string relativePath, bool enabled);
    RuleOverlayEntry AddCustomDiagnosticOverlay(string filePath);
    void ClearDiagnosticOverlays();
    RuleSourceTrace QueryCurrentRuleSource(string section, string key);
}
