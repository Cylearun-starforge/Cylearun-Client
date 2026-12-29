using System.Net;
using System.Security;
using Cylearun.Core.Net.CnCNet;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    private readonly CnCNetNetworkProfile? _network;
    private readonly string? _networkError;
    private SecureString? _loginPassword;
    private CancellationTokenSource? _ircLoginAttempt;
    private bool _isIrcLoginOpen;
    private string _ircLoginError = "";
    public bool IsIrcLoginOpen { get => _isIrcLoginOpen; private set => SetProperty(ref _isIrcLoginOpen, value); }
    public string IrcLoginError { get => _ircLoginError; private set => SetProperty(ref _ircLoginError, value); }
    public string? IrcAccount => _network?.Account;
    public bool CanSubmitIrcLogin => !IsCnCNetConnecting;

    public string LobbyChannelLabel => _network == null ? "联机配置有误"
        : _network.UsesPublicIrc ? $"当前频道：虚幻官方大厅 {CurrentChannel}" : $"当前频道：自建大厅 {CurrentChannel}";

    public string ServerName => _network?.IrcHost is string host ? $"{host}:{_network.IrcPort}" : "CnCNet";
    public string CnCNetStatusText => _networkError ?? (IsCnCNetConnected
        ? $"已连接 · 在线 {OnlineChannelCount} 人 · 昵称 {ActiveIrcNick}" +
            (_cncnet.AuthenticatedAccount is string account ? $" · 账号 {account}" : "")
        : IsCnCNetConnecting ? $"正在连接 {ServerName}…"
        : string.IsNullOrEmpty(_disconnectReason) ? $"未连接 {ServerName}" : $"连接中断 · {_disconnectReason}");

    private CnCNetLobbyCoordinator CreateLobby()
    {
        if (_network == null) return new(new CnCNetIrcClient(Array.Empty<(string, int[])>()));
        if (_network.IsDefault) return new();
        var servers = new[] { (_network.IrcHost!, new[] { _network.IrcPort }) };
        return new(new CnCNetIrcClient(servers, useTls: _network.UseTls,
                credentials: IrcAccount == null ? null : GetIrcCredentials),
            new CnCNetTunnelService(profile: _network));
    }

    private NetworkCredential GetIrcCredentials()
    {
        // NetworkCredential copies the SecureString. Retire the input as soon as SASL requests it.
        using var password = Interlocked.Exchange(ref _loginPassword, null)
            ?? throw new InvalidOperationException("请重新输入密码。");
        return new NetworkCredential(IrcAccount, password);
    }

    internal void CancelIrcLogin()
    {
        if (IsIrcLoginOpen && !_cncnet.IsConnected) _ircLoginAttempt?.Cancel();
        IsIrcLoginOpen = false;
        IrcLoginError = "";
    }

    internal async Task SubmitIrcLoginAsync(SecureString password)
    {
        if (!IsIrcLoginOpen || IsCnCNetConnecting || IrcAccount == null) return;
        if (password.Length == 0) { IrcLoginError = "请输入密码。"; return; }
        IrcLoginError = "";
        _loginPassword = password;
        try { await ConnectCnCNetAsync(); }
        finally { Interlocked.CompareExchange(ref _loginPassword, null, password); }
    }

    private async Task ConnectCnCNetAsync()
    {
        if (IsCnCNetConnecting || _cncnet.IsConnected || SuppressAutoConnect) return;
        if (_network == null) { LobbyError = _networkError!; return; }
        if (IrcAccount != null && _loginPassword == null)
        {
            IsIrcLoginOpen = true;
            return;
        }
        using var attempt = IrcAccount == null ? null : CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _ircLoginAttempt = attempt;
        var ct = attempt?.Token ?? _lifetime.Token;
        IsCnCNetConnecting = true;
        LobbyError = "";
        UpdateStatus();
        _roomTimer.Start();
        try
        {
            await _cncnet.ConnectAsync(Username, CnCNetNickname, TunnelCache, includeOfficialYrChannels: false, ct: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (_ircLoginAttempt != attempt || ct.IsCancellationRequested) return;
            if (IrcAccount == null) _disconnectReason = ex.Message;
            else _disconnectReason = IrcLoginError = "登录失败。请检查服务器地址、TLS 证书、SASL 支持和账号密码。";
        }
        finally
        {
            // A previous connection's relay probes can finish during the next login.
            if (_ircLoginAttempt == attempt)
            {
                _ircLoginAttempt = null;
                IsCnCNetConnecting = false;
                UpdateStatus();
            }
        }
    }
}
