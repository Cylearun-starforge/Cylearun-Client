using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Cylearun.Installer;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        InstallPathBox.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "CylearunLauncher");
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择 Cylearun 启动器安装目录",
            UseDescriptionForTitle = true,
            SelectedPath = InstallPathBox.Text
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            InstallPathBox.Text = dialog.SelectedPath;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        var targetDir = InstallPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            System.Windows.MessageBox.Show("请选择有效的安装目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        InstallBtn.IsEnabled = false;
        CancelBtn.IsEnabled = false;
        StatusText.Text = "正在解压并部署客户端文件...";

        bool desktopLnk = DesktopShortcutCheck.IsChecked == true;
        bool startMenuLnk = StartMenuShortcutCheck.IsChecked == true;
        bool launchAfter = LaunchAfterCheck.IsChecked == true;

        try
        {
            await Task.Run(() =>
            {
                App.ExtractPayload(targetDir, (pct, file) =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        InstallProgress.Value = pct;
                        StatusText.Text = $"正在安装 ({pct}%): {file}";
                    });
                });
                App.WriteUninstallerScript(targetDir);
            });

            var exePath = Path.Combine(targetDir, "Cylearun.Launcher.exe");
            if (File.Exists(exePath))
            {
                if (desktopLnk)
                {
                    ShortcutHelper.CreateShortcut(
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Cylearun 启动器.lnk"),
                        exePath, targetDir, "Cylearun 红色警戒2 尤里的复仇 启动器");
                }
                if (startMenuLnk)
                {
                    ShortcutHelper.CreateShortcut(
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "Cylearun 启动器.lnk"),
                        exePath, targetDir, "Cylearun 红色警戒2 尤里的复仇 启动器");
                }
            }

            InstallProgress.Value = 100;
            StatusText.Text = "安装完成！";

            if (launchAfter && File.Exists(exePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = targetDir,
                    UseShellExecute = true
                });
            }
            else
            {
                System.Windows.MessageBox.Show($"Cylearun 启动器已成功安装至：\n{targetDir}", "安装完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            Close();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"安装失败：\n{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            InstallBtn.IsEnabled = true;
            CancelBtn.IsEnabled = true;
            StatusText.Text = "安装失败，请检查目录权限或磁盘空间。";
        }
    }
}
