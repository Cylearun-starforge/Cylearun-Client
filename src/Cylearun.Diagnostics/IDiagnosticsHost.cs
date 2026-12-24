#if !DEVELOPER
using Cylearun.Core.Models;
#endif

namespace Cylearun.Diagnostics;

public interface IDiagnosticsHost
{
    bool ShowPolygonWireframes { get; set; }
    string GenerateCurrentSpawnIniPreview(out string commandLine);
#if !DEVELOPER
    LauncherSettings Settings { get; }
    string CurrentStatusSummary { get; }
    bool OfficialYrChannelsEnabled { get; }
    event Action<bool, string>? RawIrcTraffic;
    void ApplyGameDirectoryOverride(string path);
    string? AutoDetectGameDirectory();
    void UpdateLaunchProtocol(GameLaunchMethod method, string customExe, string customArgs);
    void LoadExternalSaveFile(string savePath);
    Task SetOfficialYrChannelsEnabledAsync(bool enabled);
    void InjectOfflineDemoRooms();
    void SaveSettings();
#endif
}
