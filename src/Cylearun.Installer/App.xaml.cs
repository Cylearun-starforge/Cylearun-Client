using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;

namespace Cylearun.Installer;

public partial class App : Application
{
    internal const string PayloadResourceName = "Cylearun.Installer.payload.zip";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase)))
        {
            RunSilentInstall(e.Args);
            return;
        }

        var win = new MainWindow();
        win.Show();
    }

    private void RunSilentInstall(string[] args)
    {
        try
        {
            string targetDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "CylearunLauncher");
            bool createShortcuts = !args.Any(a => a.Equals("--no-shortcuts", StringComparison.OrdinalIgnoreCase));
            bool launchAfter = !args.Any(a => a.Equals("--no-launch", StringComparison.OrdinalIgnoreCase));

            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals("--install-dir", StringComparison.OrdinalIgnoreCase))
                    targetDir = args[i + 1];
            }

            ExtractPayload(targetDir, null);
            var exePath = Path.Combine(targetDir, "Cylearun.Launcher.exe");
            WriteUninstallerScript(targetDir);

            if (createShortcuts && File.Exists(exePath))
            {
                ShortcutHelper.CreateShortcut(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Cylearun 启动器.lnk"),
                    exePath, targetDir, "Cylearun 红色警戒2 尤里的复仇 启动器");
            }

            if (launchAfter && File.Exists(exePath))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = targetDir,
                    UseShellExecute = true
                });
            }

            Console.WriteLine($"SILENT_INSTALL_OK: {targetDir}");
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            Shutdown(1);
        }
    }

    internal static void ExtractPayload(string targetDir, Action<int, string>? onProgress)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);
        if (stream == null)
            throw new InvalidOperationException("安装包内未找到嵌入式 payload.zip，请通过 scripts/build_release.ps1 构建发布包。");

        Directory.CreateDirectory(targetDir);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        int total = archive.Entries.Count;
        int done = 0;

        foreach (var entry in archive.Entries)
        {
            done++;
            var destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
            if (!destPath.StartsWith(Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            var parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            entry.ExtractToFile(destPath, overwrite: true);
            if (done % 5 == 0 || done == total)
            {
                int pct = total > 0 ? (int)(done * 100.0 / total) : 100;
                onProgress?.Invoke(pct, entry.Name);
            }
        }
    }

    internal static void WriteUninstallerScript(string targetDir)
    {
        var cmd = "@echo off\r\n" +
                  "echo 正在卸载 Cylearun 启动器...\r\n" +
                  "del /f /q \"%USERPROFILE%\\Desktop\\Cylearun 启动器.lnk\" 2>nul\r\n" +
                  "del /f /q \"%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\\Cylearun 启动器.lnk\" 2>nul\r\n" +
                  "cd /d \"%TEMP%\"\r\n" +
                  $"rmdir /s /q \"{targetDir}\"\r\n" +
                  "echo 卸载完成。\r\n" +
                  "pause\r\n";
        File.WriteAllText(Path.Combine(targetDir, "Uninstall.cmd"), cmd, System.Text.Encoding.Default);
    }
}
