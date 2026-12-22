using Cylearun.Core.Models;

namespace Cylearun.Diagnostics;

public interface IDiagnosticsHost
{
    LauncherSettings Settings { get; }
    string CurrentStatusSummary { get; }
    bool OfficialYrChannelsEnabled { get; }
    bool ShowPolygonWireframes { get; set; }
    event Action<bool, string>? RawIrcTraffic;
    string GenerateCurrentSpawnIniPreview(out string commandLine);
    void ApplyGameDirectoryOverride(string path);
    string? AutoDetectGameDirectory();
    void UpdateLaunchProtocol(GameLaunchMethod method, string customExe, string customArgs);
    void LoadExternalSaveFile(string savePath);
    Task SetOfficialYrChannelsEnabledAsync(bool enabled);
    void InjectOfflineDemoRooms();
    void SaveSettings();
}
