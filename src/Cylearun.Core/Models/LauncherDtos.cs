namespace Cylearun.Core.Models;

public sealed class MultiplayerRoomInfo
{
    internal MultiplayerRoomInfo Copy()
    {
        var copy = (MultiplayerRoomInfo)MemberwiseClone();
        copy.PlayerNames = PlayerNames.ToArray();
        return copy;
    }

    public string RoomId { get; set; } = string.Empty;
    public string RoomName { get; set; } = string.Empty;
    public string HostName { get; set; } = string.Empty;
    public string MapName { get; set; } = string.Empty;
    public string GameMode { get; set; } = "标准对战(传统)";
    public int CurrentPlayers { get; set; } = 1;
    public int MaxPlayers { get; set; } = 8;
    public bool IsLocked { get; set; }
    public bool HasPassword { get; set; }
    public int PingMs { get; set; } = -1;
    public string ChannelName { get; set; } = string.Empty;
    public string GameVersion { get; set; } = string.Empty;
    public string TunnelAddress { get; set; } = string.Empty;
    public string TunnelName { get; set; } = string.Empty;
    public string MapSha1 { get; set; } = string.Empty;
    public IReadOnlyList<string> PlayerNames { get; set; } = Array.Empty<string>();
    public bool IsDynamicTunnel { get; set; }
    public bool IsOfficialYrChannel { get; set; } = true;
    public bool IsLoadedGame { get; set; }
    public bool IsLadder { get; set; }
    public int SkillLevel { get; set; }
    public int Difficulty { get; set; } = -1;
    public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;
    public string PingDisplay => PingMs > 0 ? $"{PingMs}ms" : "--";
    public string PlayersSummary => $"{CurrentPlayers}/{MaxPlayers}";
}

public sealed class SaveGameInfo
{
    public string FileName { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public string DisplayTitle { get; init; } = string.Empty;
    public DateTime LastModified { get; init; }
    public long FileSizeBytes { get; init; }

    public string TimeLabel => LastModified.ToString("yyyy-MM-dd HH:mm");
    public string SizeLabel => FileSizeBytes >= 1024 * 1024
        ? $"{FileSizeBytes / (1024.0 * 1024.0):F1} MB"
        : $"{Math.Max(1, FileSizeBytes / 1024)} KB";
}

public enum GameLaunchMethod
{
    Auto = 0,
    Syringe = 1,
    SpawnerExe = 2,
    DirectGamemd = 3,
    Custom = 4
}

public sealed class LauncherSettings
{
    public string GameDirectory { get; set; } = string.Empty;
    public GameLaunchMethod LaunchMethod { get; set; } = GameLaunchMethod.Auto;
    public string CustomExecutable { get; set; } = "Syringe.exe";
    public string CustomArguments { get; set; } = "\"gamemd.exe\" -SPAWN";

    public string CnCNetNickname { get; set; } = string.Empty;
    public string Username { get; set; } = "指挥官";
    public string Clan { get; set; } = "<无战队>";
    public string Title { get; set; } = "<先锋>";
    public List<string> Watchlist { get; set; } = new();
    public List<string> FavoriteMaps { get; set; } = new();
    public GameMatchOptions? LightConeRules { get; set; }
    public GameMatchOptions? CylearunRules { get; set; }

    public List<string> NewsFeedUrls { get; set; } = new()
    {
        "https://raw.githubusercontent.com/Cylearun-starforge/Cylearun-Client/main/docs/feed/news.toml"
    };

    public List<string> UpdateFeedUrls { get; set; } = new()
    {
        "https://api.github.com/repos/Cylearun-starforge/Cylearun-Client/releases/latest"
    };

    // Video settings synced to ra2md.ini [Video]
    public bool SyncVideoSettingsToRa2MdIni { get; set; } = true;
    public int ScreenWidth { get; set; } = 1920;
    public int ScreenHeight { get; set; } = 1080;
    public bool BorderlessWindowed { get; set; } = true;
    public bool BackBufferInVram { get; set; } = true;
    public int MusicVolumePercent { get; set; } = 70;
    public int SoundVolumePercent { get; set; } = 80;
    public int ScrollRate { get; set; } = 4;
    public bool UnitActionLines { get; set; } = true;
    public int UiScalePercent { get; set; } = 115;
    public bool WindowedMode { get; set; }
    public bool StretchMovies { get; set; } = true;
    public string Renderer { get; set; } = "CNC-DDraw";

    // LC / CY extended game settings synced to RA2LC.ini / RA2CY.ini
    public int? VoiceVolumePercent { get; set; }
    public bool? InGameMusic { get; set; }
    public bool? IsScoreRepeat { get; set; }
    public bool? IsScoreShuffle { get; set; }
    public int? DetailLevel { get; set; }
    public bool? ToolTips { get; set; }
    public bool? SidebarCameoText { get; set; }
    public bool? ShowDesignatorRange { get; set; }

    // Launcher UI & Win7 compatibility
    public bool UseSoftwareRendering { get; set; }
    public bool StartFullscreen { get; set; }
    public bool CloseAfterLaunch { get; set; }
    public bool EnableParallax { get; set; } = true;
}

public sealed class NetworkMatchSessionConfig
{
    // Local-only identity of the Ready click captured with the launch snapshot.
    public Services.RoomLaunchReadiness? GuestReady { get; internal init; }
    // Local launch diagnostics. The live room may already contain the next roster.
    public IReadOnlyList<string> PlayerNames { get; internal init; } = Array.Empty<string>();
    public string TunnelName { get; internal init; } = "";
    public int TunnelVersion { get; internal init; }
    public int TunnelPingMs { get; internal init; } = -1;
    public string OfficialMapId { get; internal init; } = "-";
    public string LocalPlayerName { get; init; } = string.Empty;
    public string TunnelIp { get; init; } = string.Empty;
    public int TunnelPort { get; init; }
    public int LocalPort { get; init; }
    public int GameId { get; init; }
    public bool IsHost { get; init; }
    public int FrameSendRate { get; init; } = 4;
    public int MaxAhead { get; init; }
    public int Protocol { get; init; } = 2;
}
