using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cylearun.Core.Services;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    private sealed class UnavailableChannel : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("player@example.invalid: private data"));
    }

    private static void InspectEditionStartup(string output, RSA key, HttpClient http)
    {
        string root = Directory.CreateDirectory(Path.Combine(output, "EditionStartup")).FullName;
        var game = Directory.CreateDirectory(Path.Combine(root, "Game"));
        var external = Directory.CreateDirectory(Path.Combine(output, "ExternalLC"));
        File.WriteAllText(Path.Combine(game.FullName, "rulescy.ini"), "");
        File.WriteAllText(Path.Combine(external.FullName, "ruleslc.ini"), "");
        File.Copy(typeof(MainViewModel).Assembly.Location, Path.Combine(root, "Cylearun.Launcher.dll"), true);
        var settings = new SettingsService(Path.Combine(root, "settings.toml"), root);
        var updates = new ComponentUpdateService(root, new Uri("https://example.invalid/release"), key.ExportSubjectPublicKeyInfo(), http);
        var cache = Directory.CreateDirectory(Path.Combine(root, ".updates"));
        string current = updates.ReadInstalled().Launcher;
        string platform = Environment.Is64BitProcess ? "win-x64" : "win-x86";
        using var outputFile = new StreamWriter(Path.Combine(output, "EditionStartup.txt"));
        foreach (var channel in new[] { "player", "developer" })
        {
            string policy = $@"Channel='{channel}'
Revision=1
Platform='{platform}'
[Launcher]
Version='99.0.0'
From=['{current}']
Url='https://example.invalid/launcher.zip'
Bytes=121634816
Sha256='ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'
# CYFILE1 128 3 0 3 ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad cnVudGltZS5kbGw=";
            var signature = key.SignData(Encoding.UTF8.GetBytes(policy), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            File.WriteAllText(Path.Combine(cache.FullName, "catalog.signed"), Convert.ToBase64String(signature) + "\n" + policy);
            File.WriteAllText(settings.SettingsFilePath, $"GameDirectory = '{external.FullName}'");
            var vm = new MainViewModel(offline: true, updates: updates, settingsService: settings);
            try
            {
                outputFile.WriteLine($"{channel} {vm.LauncherUpdate?.Version ?? "none"} {Path.GetFileName(vm.Settings.GameDirectory)}");
                if (vm.LauncherUpdate != null) File.WriteAllText(Path.Combine(output, "IndexedOffer.txt"), vm.LauncherOffer);
            }
            finally { vm.Shutdown(); }
        }
    }

    private static void InspectMandatoryUpdate(string output)
    {
#if DEVELOPER
        InspectDeveloperUpdates(output);
#endif
        string root = Directory.CreateDirectory(Path.Combine(output, "SeparateInstallation")).FullName;
        string game = Directory.CreateDirectory(Path.Combine(root, "Game")).FullName;
        string cache = Directory.CreateDirectory(Path.Combine(root, ".updates")).FullName;
        File.WriteAllText(Path.Combine(game, "version"), "[DTA]\nVersion=v0.4.2.01.Develop");
        using var key = RSA.Create(2048);
        using var http = new HttpClient(new UnavailableChannel());
        const string gameVariable = "CYLEARUN_GAME_DIR";
        string? previousGame = Environment.GetEnvironmentVariable(gameVariable);
        try
        {
            Environment.SetEnvironmentVariable(gameVariable, null);
            InspectEditionStartup(output, key, http);
        }
        finally { Environment.SetEnvironmentVariable(gameVariable, previousGame); }
        var service = new ComponentUpdateService(root, new Uri("https://example.invalid/release"), key.ExportSubjectPublicKeyInfo(), http);
#if DEVELOPER
        File.Copy(typeof(MainViewModel).Assembly.Location, Path.Combine(root, "Cylearun.Launcher.dll"), true);
        string current = service.ReadInstalled().Launcher;
        const string component = "Launcher";
        string policy = $@"Channel='developer'
Revision=8
Platform='win-x64'
[Launcher]
Version='99.0.0'
From=['{current}']
Required=true
Url='{DeveloperReleases}download/v99.0.0/Developer-win-x64.zip'
Bytes=3
Sha256='ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'";
#else
        const string current = "v0.4.2.01.Develop";
        const string component = "Game";
        const string policy = @"Channel='player'
Revision=8
[Game]
Version='v0.4.2.05.D'
From=['v0.4.2.01.Develop']
Required=true
Url='https://example.invalid/content.zip'
Bytes=3
Sha256='ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'";
#endif
        var signature = key.SignData(Encoding.UTF8.GetBytes(policy), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        string supportDirectory = Directory.CreateDirectory(Path.Combine(output, "UpdateSupport", Guid.NewGuid().ToString("N"))).FullName;
        var log = new SupportLog(supportDirectory, new Version(0, 3, 0));
        var existing = new MainViewModel(offline: true, updates: service, support: log);
        try
        {
            existing.CheckUpdatesCommand.Execute(null);
            File.WriteAllText(Path.Combine(cache, "catalog.signed"), Convert.ToBase64String(signature) + "\n" + policy);
            existing.Settings.GameDirectory = game;
            existing.CampaignSubPage = CampaignSubPage.MainStory;
            existing.StartCampaignCommand.Execute(null);
            File.WriteAllText(Path.Combine(output, "SecondWindow.txt"), $"拦截 {existing.IsUpdateCenterOpen} {(existing.GameUpdate ?? existing.LauncherUpdate)?.Version}");
        }
        finally { existing.Shutdown(); }
        var vm = new MainViewModel(offline: true, updates: service);
        try
        {
            vm.Settings.GameDirectory = game;
            vm.CampaignSubPage = CampaignSubPage.MainStory;
            vm.StartCampaignCommand.Execute(null);
            var campaignBlocked = vm.IsUpdateCenterOpen;
            vm.IsUpdateCenterOpen = false;
            vm.StartSkirmishCommand.Execute(null);
            File.WriteAllLines(Path.Combine(output, "RequiredUpdate.txt"), new[]
            {
                $"战役打开更新 {campaignBlocked}", $"遭遇战打开更新 {vm.IsUpdateCenterOpen}",
                $"目标版本 {(vm.GameUpdate ?? vm.LauncherUpdate)?.Version}", $"预警 {vm.HasUpdateAvailable}"
            });
        }
        finally { vm.Shutdown(); }

        // Even an optional package leaves an unsafe mixed installation if interrupted mid-copy.
        string optional = policy.Replace("Required=true", "Required=false");
        var signed = key.SignData(Encoding.UTF8.GetBytes(optional), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        string recoveryRoot = Path.Combine(output, "InterruptedFixture");
        string recoveryCache = Directory.CreateDirectory(Path.Combine(recoveryRoot, ".updates")).FullName;
        string recoveryGame = Directory.CreateDirectory(Path.Combine(recoveryRoot, "Game")).FullName;
        File.WriteAllText(Path.Combine(recoveryGame, "version"), "[DTA]\nVersion=v0.4.2.01.Develop");
        File.WriteAllText(Path.Combine(recoveryCache, "catalog.signed"), Convert.ToBase64String(signed) + "\n" + optional);
#if DEVELOPER
        File.Copy(typeof(MainViewModel).Assembly.Location, Path.Combine(recoveryRoot, "Cylearun.Launcher.dll"), true);
#endif
        File.WriteAllText(Path.Combine(recoveryCache, component + ".zip"), "abc");
        var local = new ComponentUpdateService(recoveryRoot, new Uri("https://example.invalid/release"),
            key.ExportSubjectPublicKeyInfo(), http);
        foreach (bool valid in new[] { true, false })
        {
            File.WriteAllText(Path.Combine(recoveryCache, "install.pending"), valid
                ? $"{component}\n8\n{current}\nba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
                : "invalid");
            var recovery = new MainViewModel(offline: true, updates: local, support: log);
            try
            {
                bool open = recovery.IsUpdateCenterOpen;
                recovery.IsUpdateCenterOpen = false;
                recovery.Settings.GameDirectory = recoveryGame;
                recovery.StartCampaignCommand.Execute(null);
                var panel = new UpdateCenter { DataContext = recovery };
                Arrange(panel, new Size(1920, 1080));
                var buttons = VisibleParts(panel).OfType<Button>().ToList();
                var resume = buttons.FirstOrDefault(b => b.Content is "继续安装并重启");
                if (valid) File.WriteAllText(Path.Combine(output, "RecoveryHint.txt"), recovery.UpdateStatusText);
                string stem = valid ? "RecoveryAvailable" : "RecoveryBlocked";
                File.WriteAllLines(Path.Combine(output, stem + ".txt"), new[]
                {
                    $"启动提示 {open}", $"禁止开局 {recovery.IsUpdateCenterOpen}",
                    $"检查更新 {recovery.CheckUpdatesCommand.CanExecute(null)}",
                    $"可继续 {resume?.Command?.CanExecute(null) == true}",
                    $"提供下载 {buttons.Any(b => b.Content is "下载并重启")}",
                    $"有修复指引 {recovery.UpdateStatusText.Contains("完整安装包")}"
                });
                Capture(panel, Path.Combine(output, stem + ".png"));
            }
            finally { recovery.Shutdown(); }
        }
        File.WriteAllText(Path.Combine(output, "UpdateSupport.txt"), log.CaptureReport().Text);
    }

}
