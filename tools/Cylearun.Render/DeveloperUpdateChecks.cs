#if DEVELOPER
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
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
    private const string DeveloperReleases = "https://github.com/Cylearun-starforge/Cylearun-Client/releases/";

    private sealed class DeveloperChannel : HttpMessageHandler
    {
        public byte[] SignedCatalog { get; set; } = Array.Empty<byte>();
        public Action? OnPackage { get; set; }
        public int Downloads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            bool package = request.RequestUri!.AbsolutePath.EndsWith(".zip");
            if (package)
            {
                Downloads++;
                OnPackage?.Invoke();
                token.ThrowIfCancellationRequested();
            }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(package ? Encoding.ASCII.GetBytes("abc") : SignedCatalog)
            });
        }
    }

    private static void InspectDeveloperUpdates(string output)
    {
        var root = Directory.CreateDirectory(Path.Combine(output, "GitHub-" + Guid.NewGuid().ToString("N"))).FullName;
        File.Copy(typeof(MainViewModel).Assembly.Location, Path.Combine(root, "Cylearun.Launcher.dll"));
        var current = InstalledVersions.Read(root).Launcher;
        using var key = RSA.Create(2048);
        var channel = new DeveloperChannel();
        using var http = new HttpClient(channel);
        var service = new ComponentUpdateService(root, new Uri(DeveloperReleases + "download/v0.0.0-developer-channel/Developer-win-x64.signed"),
            key.ExportSubjectPublicKeyInfo(), http);
        string policy = $@"Channel='developer'
Revision=2
Platform='win-x64'
[Launcher]
Version='99.0.0'
From=['{current}']
Url='{DeveloperReleases}download/v99.0.0/Developer-win-x64.zip'
Bytes=3
Sha256='ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'";
        var signature = key.SignData(Encoding.UTF8.GetBytes(policy), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        channel.SignedCatalog = Encoding.UTF8.GetBytes(Convert.ToBase64String(signature) + "\n" + policy);
        var vm = new MainViewModel(offline: true, updates: service, hasGameProcess: () => false);
        try
        {
            bool visible = false;
            channel.OnPackage = () =>
            {
                var panel = new UpdateCenter { DataContext = vm };
                Arrange(panel, new Size(1920, 1080));
                File.WriteAllLines(Path.Combine(output, "DeveloperPolicy.txt"),
                    VisibleParts(panel).OfType<TextBlock>().Select(t => t.Text));
                var cancel = VisibleParts(panel).OfType<Button>().SingleOrDefault(b => b.Content is "取消");
                visible = vm.IsUpdateCenterOpen && cancel?.IsEnabled == true;
                cancel?.Command?.Execute(null);
            };
            CheckAtStartup(vm);
            File.WriteAllText(Path.Combine(output, "DeveloperCancel.txt"),
                $"{channel.Downloads},{visible},{vm.IsUpdating},{File.Exists(service.PackagePath(UpdateComponent.Launcher))}");
        }
        finally { vm.Shutdown(); }

        channel.OnPackage = null;
        File.WriteAllLines(Path.Combine(output, "DeveloperBusy.txt"), new[]
        {
            Observe(v => v.IsSettingsOpen = true),
            Observe(v => v.CurrentScreen = AppScreen.Skirmish),
            Observe(v => { v.SeedPreviewLobbyForScreenshot(); v.ShowPreviewRoomForScreenshot(); }),
            Observe(v => v.IsUserProfileOpen = true),
            Observe(v => v.IsCreateRoomOpen = true),
            Observe(v => v.IsMapSelectOpen = true)
        });
        File.WriteAllText(Path.Combine(output, "DeveloperInGame.txt"), Observe(_ => { }, gameRunning: true));
        channel.SignedCatalog[^1] ^= 1;
        File.WriteAllText(Path.Combine(output, "DeveloperStale.txt"), Observe(_ => { }));
        channel.SignedCatalog[^1] ^= 1;
        foreach (string file in new[] { "Cylearun.Updater.exe", "Cylearun.Updater.dll", "Cylearun.Core.dll",
            "Cylearun.Updater.runtimeconfig.json" }) File.WriteAllText(Path.Combine(root, file), "test");
        File.WriteAllText(Path.Combine(root, "Cylearun.Updater.deps.json"),
            @"{""runtimeTarget"":{""name"":""test""},""targets"":{""test"":{}}}");
        File.WriteAllLines(Path.Combine(output, "DeveloperRestart.txt"), new[]
        {
            AfterDownload(_ => { }),
            AfterDownload(v => v.IsSettingsOpen = true),
            AfterDownload(v => v.CurrentScreen = AppScreen.Campaign),
            AfterDownload(v => { v.SeedPreviewLobbyForScreenshot(); v.ShowPreviewRoomForScreenshot(); })
        });

        string AfterDownload(Action<MainViewModel> duringDownload)
        {
            var client = new MainViewModel(offline: true, updates: service, hasGameProcess: () => false);
            try
            {
                bool countdown = false;
                channel.OnPackage = () => duringDownload(client);
                client.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName != nameof(client.UpdateStatusText) || !client.UpdateStatusText.Contains("5 秒后")) return;
                    countdown = true;
                    File.WriteAllText(Path.Combine(output, "DeveloperShadow.txt"),
                        File.Exists(Path.Combine(root, ".updates", "runner", "Cylearun.Updater.exe")).ToString());
                    client.CloseUpdateCenterCommand.Execute(null);
                };
                CheckAtStartup(client);
                if (countdown) File.AppendAllText(Path.Combine(output, "DeveloperShadow.txt"),
                    "," + Directory.Exists(Path.Combine(root, ".updates", "runner")));
                return $"{countdown},{client.IsUpdateCenterOpen},{client.IsUpdating},{client.UpdateStatusText.Contains("取消")}";
            }
            finally { client.Shutdown(); }
        }

        string Observe(Action<MainViewModel> before, bool gameRunning = false)
        {
            int previous = channel.Downloads;
            var client = new MainViewModel(offline: true, updates: service, hasGameProcess: () => gameRunning);
            try
            {
                before(client);
                CheckAtStartup(client);
                return $"{channel.Downloads - previous},{client.IsUpdateCenterOpen},{client.LauncherUpdate?.Version}";
            }
            finally { client.Shutdown(); }
        }
    }

    private static void CheckAtStartup(MainViewModel vm)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var task = dispatcher.InvokeAsync(vm.CheckDeveloperUpdatesAtStartupAsync).Task.Unwrap();
        _ = task.ContinueWith(_ => dispatcher.InvokeAsync(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }
}
#endif
