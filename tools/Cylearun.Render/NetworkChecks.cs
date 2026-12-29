using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Cylearun.Core.Services;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectNetworkProfiles(string output)
    {
        using var result = File.CreateText(Path.Combine(output, "NetworkProfiles.txt"));
        foreach (var name in new[] { "public", "private", "invalid", "publicWithRelay" })
        {
            var dir = Directory.CreateDirectory(Path.Combine(output, "NetworkFixture", name)).FullName;
            var settings = new SettingsService(Path.Combine(dir, "settings.toml"), dir);
            if (name != "public")
                File.WriteAllText(Path.Combine(dir, "cncnet.toml"), name switch
                {
                    "private" => "irc = \"ircs://localhost:6697\"\naccount = \"Alice\"\ntunnel = \"127.0.0.1:50001\"",
                    "publicWithRelay" => "irc = \"irc://irc.cncnet.org:6667\"\ntunnel = \"127.0.0.1:50001\"",
                    _ => "password = \"invalid-configuration-marker\""
                });
            var vm = new MainViewModel(offline: true, settingsService: settings);
            try
            {
                var view = new MultiplayerLobbyView { DataContext = vm };
                Arrange(view);
                var label = VisibleParts(view).OfType<TextBlock>().FirstOrDefault(t => t.Text.Contains("#cylearun"));
                result.WriteLine($"{name} {label?.Text} {vm.CnCNetStatusText}");
                if (name == "private")
                {
                    vm.SuppressAutoConnect = false;
                    vm.NavigateCommand.Execute("MultiplayerLobby");
                    Arrange(view);
                    if (Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
                        Capture(view, Path.Combine(output, "IrcLogin.png"));
                    using var login = File.CreateText(Path.Combine(output, "IrcLogin.txt"));
                    var box = VisibleParts(view).OfType<PasswordBox>().SingleOrDefault();
                    if (box == null) { login.WriteLine("missing password prompt"); continue; }
                    var labels = VisibleParts(view).OfType<TextBlock>().Select(t => t.Text).ToArray();
                    login.WriteLine($"{labels.Contains("Alice")} {labels.Contains("localhost:6697")} {vm.IsCnCNetConnecting}");
                    void Click(string title)
                    {
                        VisibleParts(view).OfType<Button>().Single(b => b.Content as string == title)
                            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Arrange(view);
                    }
                    Click("登录大厅");
                    login.WriteLine($"{vm.IsCnCNetConnecting} {VisibleParts(view).OfType<TextBlock>().Any(t => t.Text.Contains("请输入密码"))}");
                    box.Password = "test-only-do-not-save";
                    Click("暂不登录");
                    login.WriteLine($"{box.Password.Length} {VisibleParts(view).OfType<PasswordBox>().Count()}");
                    vm.RefreshRoomsCommand.Execute(null);
                    Arrange(view);
                    vm.CnCNetNickname = "Tester";
                    login.WriteLine($"{VisibleParts(view).OfType<PasswordBox>().Count()} " +
                        File.ReadAllText(settings.SettingsFilePath).Contains("test-only-do-not-save"));
                }
            }
            finally { vm.Shutdown(); }
        }

        using var events = File.CreateText(Path.Combine(output, "NetworkConnection.txt"));
        using var cancel = File.CreateText(Path.Combine(output, "IrcCancel.txt"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            try { await InspectConfiguredLoopbackAsync(output, events, timeout.Token); }
            catch (Exception ex) { events.WriteLine(ex.GetType().Name); }
            try { await InspectLoginCancellationAsync(output, cancel, timeout.Token); }
            catch (Exception ex) { cancel.WriteLine(ex.GetType().Name); }
            finally { frame.Continue = false; }
        });
        Dispatcher.PushFrame(frame);
    }

    private static async Task InspectLoginCancellationAsync(string output, TextWriter result, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(Path.Combine(output, "NetworkFixture", "cancel")).FullName;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        File.WriteAllText(Path.Combine(dir, "cncnet.toml"),
            $"irc = 'ircs://{listener.LocalEndpoint}'\naccount = 'Alice'\ntunnel = '{relay.Client.LocalEndPoint}'");
        var vm = new MainViewModel(offline: true, settingsService: new SettingsService(Path.Combine(dir, "settings.toml"), dir))
            { SuppressAutoConnect = false };
        try
        {
            var view = new MultiplayerLobbyView { DataContext = vm };
            vm.NavigateCommand.Execute("MultiplayerLobby");
            Arrange(view);
            var box = VisibleParts(view).OfType<PasswordBox>().Single();
            var submit = VisibleParts(view).OfType<Button>().Single(b => b.Content as string == "登录大厅");
            var cancel = VisibleParts(view).OfType<Button>().Single(b => b.Content as string == "暂不登录");
            box.Password = "cancel-this-login";
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var peer = await listener.AcceptTcpClientAsync(ct);
            var bytes = new byte[4096];
            // Leave TLS pending after ClientHello. The user should be able to stop it without waiting for a timeout.
            if (await peer.GetStream().ReadAsync(bytes, ct) == 0 || bytes[0] != 0x16) return;
            Arrange(view);
            result.WriteLine($"{vm.IsCnCNetConnecting} {box.IsEnabled} {submit.IsEnabled} {cancel.IsEnabled}");
            if (!cancel.IsEnabled) return;
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try { while (await peer.GetStream().ReadAsync(bytes, ct) > 0) { } }
            catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
            while (vm.IsCnCNetConnecting) await Task.Delay(5, ct);
            result.WriteLine($"{vm.IsIrcLoginOpen} {vm.IsCnCNetConnected} {vm.IrcLoginError.Length} {vm.LobbyError.Length}");
            vm.RefreshRoomsCommand.Execute(null);
            Arrange(view);
            result.WriteLine($"{vm.IsIrcLoginOpen} {box.Password.Length} {submit.IsEnabled}");
        }
        finally { vm.Shutdown(); listener.Stop(); }
    }

    private static async Task InspectConfiguredLoopbackAsync(string output, TextWriter events, CancellationToken ct)
    {
        var dir = Directory.CreateDirectory(Path.Combine(output, "NetworkFixture", "loopback")).FullName;
        var settings = new SettingsService(Path.Combine(dir, "settings.toml"), dir);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        File.WriteAllText(Path.Combine(dir, "cncnet.toml"),
            $"irc = 'irc://{listener.LocalEndpoint}'\ntunnel = '{relay.Client.LocalEndPoint}'");
        var vm = new MainViewModel(offline: true, settingsService: settings)
            { CnCNetNickname = "LocalPlayer", SuppressAutoConnect = false };
        try
        {
            vm.NavigateCommand.Execute("MultiplayerLobby");
            var probe = await relay.ReceiveAsync(ct);
            using var peer = await listener.AcceptTcpClientAsync(ct);
            using var input = new StreamReader(peer.GetStream());
            using var reply = new StreamWriter(peer.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };
            await input.ReadLineAsync().WaitAsync(ct); // USER
            events.WriteLine(await input.ReadLineAsync().WaitAsync(ct));
            await reply.WriteLineAsync(":irc.test 001 LocalPlayer :Welcome");
            events.WriteLine(await input.ReadLineAsync().WaitAsync(ct));
            events.WriteLine(await input.ReadLineAsync().WaitAsync(ct));
            // The lobby must be usable before we return a single relay ping.
            while (!vm.IsCnCNetConnected) await Task.Delay(5, ct);
            events.WriteLine($"{vm.ActiveIrcNick} {vm.IsCnCNetConnecting} {vm.AvailableTunnels.Count}");
            await relay.SendAsync(probe.Buffer.AsMemory(0, 12), probe.RemoteEndPoint, ct);
            await reply.WriteLineAsync("@time=now :LocalPlayer!u@h NICK :Pilot");
            while (vm.SelectedTunnel == null || vm.ActiveIrcNick != "Pilot") await Task.Delay(5, ct);
            events.WriteLine($"{vm.ActiveIrcNick} {vm.SelectedTunnel.Version} " +
                $"{vm.SelectedTunnel.EndpointKey == relay.Client.LocalEndPoint!.ToString()} {vm.SelectedTunnel.PingMs > 0}");
        }
        finally { vm.Shutdown(); listener.Stop(); }
    }
}
