using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Input;
using Cylearun.Core.Services;
using Cylearun.Launcher.Infrastructure;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    private static readonly HttpClient UpdateHttp = new(new HttpClientHandler { AllowAutoRedirect = false });
    private ComponentUpdateService? _updates;
    private IDisposable? _updateSession;
    private CancellationTokenSource? _transfer;
    private long _revision;
    private bool _indexedLauncher;
    private bool _updateCenterOpen;
    private bool _updateUnavailable;
    private ComponentUpdate? _pendingInstall;
    private static string UpdateHelper => Path.Combine(AppContext.BaseDirectory, "Cylearun.Updater.exe");
    private string _updateStatus = "";
    private int _downloadPercent;

    public bool IsUpdateCenterOpen
    {
        get => _updateCenterOpen;
        set
        {
#if DEVELOPER
            if (!value && _automaticUpdate) _transfer?.Cancel();
#endif
            SetProperty(ref _updateCenterOpen, value);
        }
    }
    public string UpdateStatusText { get => _updateStatus; private set => SetProperty(ref _updateStatus, value); }
    public int DownloadPercent { get => _downloadPercent; private set => SetProperty(ref _downloadPercent, value); }
    public bool IsUpdating => _transfer != null;
    public bool CanDownloadUpdates => _updateSession != null && !_updateUnavailable;
    public bool CanResumeUpdate => _pendingInstall != null;
    public ComponentUpdate? LauncherUpdate { get; private set; }
    public ComponentUpdate? GameUpdate { get; private set; }
    public bool MandatoryUpdate => GameUpdate?.Required == true || LauncherUpdate?.Required == true;
    public string InstalledLauncherVersion { get; private set; } = "";
    public string InstalledGameVersion { get; private set; } = "";
    public string UpdateInstructions =>
#if DEVELOPER
        _updates?.IsDeveloperChannel == true
            ? "MOD 开发者版通过 GitHub Releases 仅更新启动器，保留游戏本体和个人设置。启动时若有新版，将在首页空闲时自动下载。点击「取消」可推迟安装。" :
#endif
        "游戏本体和启动器可以分别更新。安装前请先退出游戏并离开联机房间。";
    public string LauncherOffer => DescribeUpdate(UpdateComponent.Launcher, LauncherUpdate);
    public string GameOffer => DescribeUpdate(UpdateComponent.Game, GameUpdate);

    public ICommand OpenUpdateCenterCommand { get; private set; } = null!;
    public ICommand CloseUpdateCenterCommand { get; private set; } = null!;
    public ICommand CheckUpdatesCommand { get; private set; } = null!;
    public ICommand InstallUpdateCommand { get; private set; } = null!;
    public ICommand CancelUpdateCommand { get; private set; } = null!;
    public ICommand ResumeUpdateCommand { get; private set; } = null!;

    private string DescribeUpdate(UpdateComponent component, ComponentUpdate? offer) =>
#if DEVELOPER
        component == UpdateComponent.Game && _updates?.IsDeveloperChannel == true ? "游戏本体由 MOD 开发者单独维护" :
#endif
        _pendingInstall?.Component == component ? $"安装中断   ·   目标版本 {_pendingInstall.Version}" :
        _updateUnavailable ? "暂停检查更新" : offer == null ? "暂无可用更新" :
        $"{(offer.Required ? "需要更新" : "可选更新")}   {offer.Version}   ·   " +
        (component == UpdateComponent.Launcher && _indexedLauncher ? "按需下载，完整包 " : "") +
        $"{offer.Bytes / 1048576d:0.##} MB";

    private void InitializeUpdates(ComponentUpdateService? service, bool offline)
    {
        OpenUpdateCenterCommand = new RelayCommand(() => IsUpdateCenterOpen = true);
        CloseUpdateCenterCommand = new RelayCommand(() => IsUpdateCenterOpen = false);
        CancelUpdateCommand = new RelayCommand(() => _transfer?.Cancel(), () => IsUpdating);
        CheckUpdatesCommand = new RelayCommand(() => _ = CheckUpdatesAsync(), () => CanDownloadUpdates && !IsUpdating);
        ResumeUpdateCommand = new RelayCommand(() => _ = ResumeUpdateAsync(),
            () => CanResumeUpdate && !IsUpdating && !IsInMultiplayerRoom && !_skirmishRunning);
        InstallUpdateCommand = new RelayCommand(p => { if (p is ComponentUpdate offer) _ = InstallUpdateAsync(offer); },
            p => p is ComponentUpdate && CanDownloadUpdates && !IsUpdating && !IsInMultiplayerRoom && !_skirmishRunning);

        var versions = service?.ReadInstalled() ?? InstalledVersions.Read(AppContext.BaseDirectory);
        InstalledLauncherVersion = versions.Launcher.Length == 0 ? "未识别版本" : versions.Launcher;
        InstalledGameVersion = versions.Game.Length == 0 ? "未识别版本" : versions.Game;
        try
        {
            _updates = service ?? (offline ? null : ComponentUpdateService.ForDistribution(AppContext.BaseDirectory, UpdateHttp));
            if (_updates == null)
            {
                if (ComponentUpdateService.HasInstallRecord(AppContext.BaseDirectory))
                {
                    ShowInterruptedInstall(null);
                    return;
                }
                UpdateStatusText = "此版本未配置签名更新源。可通过主界面的发行通知查看新版本。";
                return;
            }
            _updates.CleanupIdleUpdater();
            _updateSession = _updates.OpenSession();
            if (_updates.ReadPendingInstall() is { } pending)
            {
                ShowInterruptedInstall(pending);
                return;
            }
        }
        catch (Exception e) when (UpdateError(e))
        {
            if (_updateSession != null)
            {
                ShowInterruptedInstall(null);
                return;
            }
            _updateUnavailable = true;
            LocalSupport?.Record(SupportEvent.UpdateCheckFailed, e);
            UpdateStatusText = "更新程序正在运行或无法打开更新目录。请检查安装目录权限，稍后重启客户端。";
            return;
        }

        RefreshUpdatePolicy();
#if DEVELOPER
        if (!offline && _updates.IsDeveloperChannel)
        {
            _ = _dispatcher.InvokeAsync(CheckDeveloperUpdatesAtStartupAsync, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return;
        }
#endif
        if (!offline) _ = CheckUpdatesAsync();
    }

    private void ShowInterruptedInstall(ComponentUpdate? pending)
    {
        LocalSupport?.Record(SupportEvent.UpdateInterrupted);
        _pendingInstall = pending;
        _updateUnavailable = true;
        IsUpdateCenterOpen = true;
        UpdateStatusText = pending == null
            ? "上次更新未完成，无法确认本机更新文件。请保留安装目录和备份，使用完整安装包修复后再启动。"
            : "上次更新中断，暂时无法开始游戏。可继续安装本机更新包，或退出启动器后双击客户端根目录中的 Cylearun.Updater.exe。";
    }

    private async Task ResumeUpdateAsync()
    {
        if (_pendingInstall == null || !ResumeUpdateCommand.CanExecute(null)) return;
        var transfer = BeginTransfer(TimeSpan.FromMinutes(30));
        try { await StartUpdaterAsync(_pendingInstall, null, transfer.Token); }
        catch (OperationCanceledException) { UpdateStatusText = "已取消本次恢复。可稍后继续安装。"; }
        catch (Exception e) when (UpdateError(e))
        {
            LocalSupport?.Record(SupportEvent.UpdateInstallFailed, e);
            UpdateStatusText = "无法打开更新程序。请退出启动器，双击客户端根目录中的 Cylearun.Updater.exe，或使用完整安装包修复。";
        }
        finally { EndTransfer(); }
    }

    private async Task StartUpdaterAsync(ComponentUpdate offer, long? revision, CancellationToken token)
    {
        UpdateStatusText = "正在核对本机更新包并准备重启…";
        var start = await Task.Run(() => _updates!.PrepareUpdater(offer, revision), token);
        bool started = false;
        try
        {
#if DEVELOPER
            // Check idle state and window focus after the potentially slow runtime copy.
            if (_automaticUpdate && !await PrepareDeveloperRestartAsync(token)) return;
#endif
            token.ThrowIfCancellationRequested();
            if (IsInMultiplayerRoom || _skirmishRunning)
            {
                UpdateStatusText = "请离开房间并退出对局后重试。";
                return;
            }
            using var worker = Process.Start(start) ?? throw new IOException();
            started = true;
            Application.Current.Shutdown();
        }
        finally
        {
            if (!started) await Task.Run(() => _updates!.CleanupIdleUpdater(cancelled: true));
        }
    }

    private void RefreshUpdatePolicy()
    {
        if (!CanDownloadUpdates) return;
        try
        {
            var cached = _updates!.ReadCached();
            if (cached != null && cached.Revision > _revision) ShowCatalog(cached);
        }
        catch (Exception e) when (UpdateError(e)) { UpdateStatusText = "本地更新清单无效，请重新检查。"; }
    }

    private static bool UpdateError(Exception e) => e is IOException or UnauthorizedAccessException or
        InvalidDataException or HttpRequestException or CryptographicException or FormatException or
        ArgumentException or System.ComponentModel.Win32Exception;

    private void ShowCatalog(UpdateCatalog catalog)
    {
        _revision = catalog.Revision;
        _indexedLauncher = catalog.HasLauncherFileIndex;
        var versions = _updates!.ReadInstalled();
        var offers = catalog.ForVersions(versions.Launcher, versions.Game);
        LauncherUpdate = offers.SingleOrDefault(x => x.Component == UpdateComponent.Launcher);
        GameUpdate = offers.SingleOrDefault(x => x.Component == UpdateComponent.Game);
        foreach (string property in new[] { nameof(LauncherUpdate), nameof(GameUpdate), nameof(MandatoryUpdate),
                     nameof(HasUpdateAvailable), nameof(UpdateBadgeText), nameof(GameOffer), nameof(LauncherOffer) })
            OnPropertyChanged(property);
        UpdateStatusText = MandatoryUpdate ? "开始游戏前，请先安装标记为「需要更新」的项目。" :
            offers.Count > 0 ? "可选更新可以稍后安装。" : "未发现适用于本机版本的更新。";
    }

    private CancellationTokenSource BeginTransfer(TimeSpan timeout)
    {
        _transfer = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _transfer.CancelAfter(timeout);
        DownloadPercent = 0;
        OnPropertyChanged(nameof(IsUpdating));
        CommandManager.InvalidateRequerySuggested();
        return _transfer;
    }

    private void EndTransfer()
    {
        _transfer?.Dispose();
        _transfer = null;
        OnPropertyChanged(nameof(IsUpdating));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task<bool> CheckUpdatesAsync()
    {
        if (_updates == null || !CanDownloadUpdates || IsUpdating) return false;
        var pending = BeginTransfer(TimeSpan.FromSeconds(6));
        UpdateStatusText = "正在检查版本…";
        try
        {
            ShowCatalog(await _updates.CheckAsync(pending.Token));
            return !pending.IsCancellationRequested;
        }
        catch (Exception e) when (UpdateError(e) || e is OperationCanceledException)
        {
            if (!_lifetime.IsCancellationRequested)
                LocalSupport?.Record(e is OperationCanceledException ? SupportEvent.UpdateCancelled : SupportEvent.UpdateCheckFailed, e);
            UpdateStatusText = "检查未完成，请稍后重试。" + (_revision > 0 ? "当前显示上次验证的结果。" : "");
            return false;
        }
        finally { EndTransfer(); }
    }

    private async Task InstallUpdateAsync(ComponentUpdate offer, bool automatic = false)
    {
        if (_updates == null || !InstallUpdateCommand.CanExecute(offer) ||
            (offer != GameUpdate && offer != LauncherUpdate)) return;
        if (!automatic && !File.Exists(UpdateHelper))
        {
            LocalSupport?.Record(SupportEvent.UpdateInstallFailed);
            UpdateStatusText = "缺少更新程序，请使用完整安装包修复。";
            return;
        }
        var pending = BeginTransfer(TimeSpan.FromMinutes(30));
        bool downloaded = false;
        UpdateStatusText = automatic ? "正在下载启动器。校验通过后将倒计时重启，点击「取消」可保留当前版本。"
            : "正在下载，校验完成后会自动关闭并重启客户端。";
        try
        {
            bool indexed = offer.Component == UpdateComponent.Launcher && _indexedLauncher;
            if (indexed) UpdateStatusText = "正在核对本机文件和上次下载进度…";
            var plan = new Progress<long>(bytes =>
            {
                if (!indexed || downloaded || _transfer != pending) return;
                string size = bytes < 1048576 ? $"{bytes / 1024d:0.##} KB" : $"{bytes / 1048576d:0.##} MB";
                UpdateStatusText = bytes == 0 ? "文件已就绪，正在核验…" :
                    bytes == offer.Bytes ? $"服务器返回完整包，需下载 {size}。取消后需重新下载完整包。" :
                    $"本次需下载 {size}。校验后将重启启动器，可点击「取消」稍后继续。";
            });
            await _updates.StageAsync(offer, new Progress<int>(value => DownloadPercent = value), pending.Token, plan);
            downloaded = true;
            pending.Token.ThrowIfCancellationRequested();
            await StartUpdaterAsync(offer, _revision, pending.Token);
        }
        catch (OperationCanceledException)
        {
            if (!_lifetime.IsCancellationRequested) LocalSupport?.Record(SupportEvent.UpdateCancelled);
            UpdateStatusText = "下载已取消或超时，原版本已保留。";
        }
        catch (Exception e) when (UpdateError(e))
        {
            LocalSupport?.Record(downloaded ? SupportEvent.UpdateInstallFailed : SupportEvent.UpdateDownloadFailed, e);
            UpdateStatusText = e is InvalidDataException ? e.Message : "更新未完成，请检查网络、磁盘空间和目录权限后重试。";
        }
        finally { EndTransfer(); }
    }

    private bool CanPlayCurrentVersion()
    {
        // Another instance can receive a new policy after this window was opened.
        RefreshUpdatePolicy();
        if (!MandatoryUpdate && !IsUpdating && !_updateUnavailable) return true;
        IsUpdateCenterOpen = true;
        return false;
    }
}
