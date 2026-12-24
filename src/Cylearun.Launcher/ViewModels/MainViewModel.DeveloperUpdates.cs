#if DEVELOPER
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    private bool _automaticUpdate;

    public async Task CheckDeveloperUpdatesAtStartupAsync()
    {
        // Cached policy still applies offline, but only a fresh check may initiate an unattended update.
        if (_lifetime.IsCancellationRequested || _updates?.IsDeveloperChannel != true ||
            !await CheckUpdatesAsync() || LauncherUpdate is not { } offer ||
            IsUpdateCenterOpen || !DeveloperHomeIdle() || !InstallUpdateCommand.CanExecute(offer)) return;
        _automaticUpdate = true;
        IsUpdateCenterOpen = true;
        try { await InstallUpdateAsync(offer, automatic: true); }
        finally { _automaticUpdate = false; }
    }

    private bool DeveloperHomeIdle()
    {
        if (_lifetime.IsCancellationRequested || CurrentScreen != AppScreen.Home ||
            IsInMultiplayerRoom || _cncnet.ActiveRoom != null || IsCnCNetConnecting || _cncnet.IsConnected ||
            IsSettingsOpen || IsUserProfileOpen || IsCollectionOpen || IsLoadSaveOpen ||
            IsConquerOpen || IsNewsModalOpen || IsSideSelectOpen || IsMapSelectOpen || IsModeSelectOpen ||
            IsSatelliteOpen || IsRaidRoomOpen || IsRaidBriefOpen || IsFriendsDrawerOpen || IsRecordsDrawerOpen ||
            IsCreateRoomOpen || IsPasswordModalOpen ||
            Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox { IsEditable: true })
            return false;
        var app = Application.Current;
        if (app == null || app.Windows.OfType<Window>().Any(w => w.IsVisible && w != app.MainWindow))
            return false;
        try { return !IsLocalGameRunning(); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private async Task<bool> PrepareDeveloperRestartAsync(CancellationToken ct)
    {
        for (int seconds = 5; seconds >= 0; seconds--)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsUpdateCenterOpen || !DeveloperHomeIdle())
            {
                UpdateStatusText = "已验证启动器更新。当前正在使用客户端，请在空闲时手动安装。";
                return false;
            }
            if (seconds == 0) break;
            UpdateStatusText = $"更新包校验通过。{seconds} 秒后将自动重启启动器，点击「取消」可稍后安装。";
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }

        // Never shut down a background instance or act on a superseded catalog.
        if (Application.Current.MainWindow is not MainWindow { IsActive: true, IsVisible: true, IsEnabled: true } window ||
            window.DataContext != this || !OnlyLauncherInstance())
        {
            UpdateStatusText = "已暂停自动重启。请关闭其他启动器窗口后手动安装。";
            return false;
        }
        if (!File.Exists(UpdateHelper))
            throw new InvalidDataException("缺少更新程序，请使用完整安装包修复。");
        var installed = _updates!.ReadInstalled();
        var cached = _updates.ReadCached();
        if (cached == null || cached.Revision != _revision || LauncherUpdate == null ||
            !cached.ForVersions(installed.Launcher, installed.Game).Contains(LauncherUpdate))
            throw new InvalidDataException("更新清单或本机版本已改变，请重新检查。");
        ct.ThrowIfCancellationRequested();
        return true;
    }

    private static bool OnlyLauncherInstance()
    {
        try
        {
            var clients = Process.GetProcessesByName("Cylearun.Launcher");
            try { return clients.Length == 1 && clients[0].Id == Environment.ProcessId; }
            finally { foreach (var client in clients) client.Dispose(); }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
#endif
