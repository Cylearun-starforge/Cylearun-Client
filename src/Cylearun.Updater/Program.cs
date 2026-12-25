using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Cylearun.Core.Services;

namespace Cylearun.Updater;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        int parentId = 0;
        long revision = 0;
        bool manual = args.Length == 0;
        if (!manual && (args.Length != 4 || args[0] is not ("--install" or "--resume") ||
            !int.TryParse(args[1], out parentId) || parentId <= 0 || args[2] is not ("Launcher" or "Game") ||
            (args[0] == "--install" && !long.TryParse(args[3], out revision))))
        {
            MessageBox.Show("请从《虚幻》启动器的游戏设置中检查更新。", "虚幻更新程序");
            return 1;
        }
        var support = SupportLog.ForCurrentUser(typeof(Program).Assembly.GetName().Version ?? new Version(0, 0));
        using var http = new HttpClient();
        ComponentUpdateService updates;
        ComponentUpdate? pending = null;
        string root;
        try
        {
            root = InstallationRoot(manual);
            updates = ComponentUpdateService.ForDistribution(root, http)
                ?? throw new InvalidDataException("该版本尚未配置更新源。请使用完整安装包修复。");
            if (manual || args[0] == "--resume")
            {
                pending = updates.ReadPendingInstall();
                if (pending == null && manual)
                {
                    MessageBox.Show("没有中断的更新。请从启动器的游戏设置中检查更新。", "虚幻更新程序");
                    return 0;
                }
                if (pending == null || !manual && (pending.Component.ToString() != args[2] || pending.Sha256 != args[3]))
                    throw new InvalidDataException("待恢复的更新已变更，请重新打开更新程序。");
                if (manual)
                {
                    string name = pending.Component == UpdateComponent.Game ? "游戏本体" : "启动器";
                    if (MessageBox.Show(
                        $"上次更新中断。是否使用本机更新包继续安装{name} {pending.Version}？\n\n请先退出游戏和启动器。安装完成后将重新打开启动器。",
                        "继续上次更新", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                        != MessageBoxResult.Yes) return 0;
                    using var child = Process.Start(updates.PrepareUpdater(pending)) ?? throw new IOException();
                    return 0;
                }
            }
        }
        catch (Exception error)
        {
            support?.Record(SupportEvent.UpdateInstallFailed, error);
            MessageBox.Show(error is InvalidDataException ? error.Message :
                "无法核对更新记录。请保留安装目录和备份，使用完整安装包修复。", "虚幻更新程序");
            return 1;
        }
        var component = pending?.Component ?? Enum.Parse<UpdateComponent>(args[2]);
        var app = new Application();
        bool installing = true;
        var status = new TextBlock { Text = "正在核对文件。安装完成后将重新打开启动器。", FontSize = 16,
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightBlue };
        var progress = new ProgressBar { Height = 5, Margin = new Thickness(0, 22, 0, 16), IsIndeterminate = true };
        var heading = new TextBlock { Text = component == UpdateComponent.Game ? "正在更新游戏本体" : "正在更新启动器",
            Foreground = Brushes.White, FontSize = 25, FontWeight = FontWeights.Bold };
        var window = new Window
        {
            Title = "虚幻更新程序", Width = 520, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = new SolidColorBrush(Color.FromRgb(7, 28, 46)),
            Content = new StackPanel { Margin = new Thickness(30), Children = { heading, progress, status } }
        };
        window.Closing += (_, e) => e.Cancel = installing;
        window.Loaded += async (_, _) =>
        {
            try
            {
                await Task.Run(() => Install(updates, parentId, component, revision, pending, support));
                support?.Record(SupportEvent.UpdateInstalled);
                installing = false;
                Process.Start(new ProcessStartInfo(Path.Combine(root, "Cylearun.Launcher.exe"))
                    { WorkingDirectory = root, UseShellExecute = false });
                app.Shutdown(0);
            }
            catch (Exception e)
            {
                support?.Record(installing ? SupportEvent.UpdateInstallFailed : SupportEvent.UpdateRestartFailed, e);
                heading.Text = installing ? "更新未完成" : "更新已安装，请手动打开启动器";
                progress.IsIndeterminate = false;
                status.Text = e is InvalidDataException ? e.Message :
                    "请确认已退出所有游戏和启动器，检查磁盘空间及目录权限后重试。";
                installing = false;
                app.Exit += (_, exit) => exit.ApplicationExitCode = 1;
            }
        };
        return app.Run(window);
    }

    private static string InstallationRoot(bool manual)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        bool shadow = directory.Name.Equals("runner", StringComparison.OrdinalIgnoreCase) &&
            directory.Parent?.Name.Equals(".updates", StringComparison.OrdinalIgnoreCase) == true;
        if (manual == shadow || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("请从启动器安装更新，或双击客户端根目录中的 Cylearun.Updater.exe 恢复更新。");
        // Derive the install root from the shadow location, never from a caller-provided path.
        return manual ? directory.FullName : directory.Parent!.Parent!.FullName;
    }

    private static void Install(ComponentUpdateService updates, int parentId, UpdateComponent component,
        long revision, ComponentUpdate? pending, SupportLog? support)
    {
        try
        {
            using var parent = Process.GetProcessById(parentId);
            if (!parent.WaitForExit(30000)) throw new InvalidDataException("原程序尚未退出，请稍后重试。");
        }
        catch (ArgumentException) { /* Parent already exited. */ }

        foreach (var name in new[] { "gamemd", "gamemd-spawn", "Syringe" })
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var process in processes) process.Dispose();
            if (processes.Length != 0) throw new InvalidDataException("检测到游戏进程，请退出游戏后再更新。");
        }
        support?.Record(component == UpdateComponent.Game ? SupportEvent.GameInstallStarted : SupportEvent.LauncherInstallStarted);
        if (pending != null)
        {
            support?.Record(SupportEvent.UpdateResumed);
            updates.ResumeInterruptedInstall(pending);
        }
        else updates.InstallCached(component, revision);
    }
}
