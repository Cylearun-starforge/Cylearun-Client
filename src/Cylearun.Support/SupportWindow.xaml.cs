using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using Cylearun.Core.Services;
using Microsoft.Win32;

namespace Cylearun.Support;

public partial class SupportWindow : Window
{
    private readonly SupportReport? _report;
    public bool Exported { get; private set; }

    public SupportWindow(SupportReport? report)
    {
        InitializeComponent();
        _report = report;
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        CountLabel.Text = $"{report?.LineCount ?? 0} 条记录   ·   日志时间为 UTC";
        if (report == null || report.LineCount == 0)
        {
            IncidentLabel.Visibility = Visibility.Collapsed;
            Incident.Text = "暂无可导出的日志";
            EmptyHint.Visibility = Visibility.Visible;
            SaveReport.IsEnabled = false;
            Status.Text = "可以先记录故障时间、操作步骤和屏幕上的提示。无需提供配置文件或游戏目录。";
            return;
        }

        ReportText.Text = report.Text;
        ReportText.Loaded += (_, _) => ReportText.ScrollToEnd();
        ShowLatestIncident(report.Text);
    }

    private void ShowLatestIncident(string text)
    {
        foreach (string row in text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            var fields = row.TrimEnd('\r').Split(' ', 7);
            if (fields.Length < 3 || !Enum.TryParse<SupportEvent>(fields[2], out var kind)) continue;
            string? title = kind switch
            {
                SupportEvent.LauncherCrashed => "启动器异常退出",
                SupportEvent.GameLaunchFailed => "游戏启动失败",
                SupportEvent.GameCrashed => "游戏异常退出",
                SupportEvent.GameCrashedDuringShutdown => "游戏在退出时发生异常",
                SupportEvent.RoomReturn when fields.Length == 7 && fields[6].StartsWith("return=failed ", StringComparison.Ordinal)
                    => "联机对局结束后回房失败",
                SupportEvent.HistorySaveFailed => "作战记录保存失败",
                SupportEvent.UpdateCheckFailed => "更新检查失败",
                SupportEvent.UpdateDownloadFailed => "更新包下载失败",
                SupportEvent.UpdateInstallFailed => "更新安装失败",
                SupportEvent.UpdateInterrupted => "更新安装中断",
                SupportEvent.UpdateRestartFailed => "更新后启动器未能重新打开",
                _ => null
            };
            if (title == null) continue;
            Incident.Text = title;
            if (fields.Length == 7 && fields[5].StartsWith("session=", StringComparison.Ordinal))
                ShowMatch(text, fields[5][8..]);
            if (DateTimeOffset.TryParseExact(fields[0], "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var when))
                IncidentTime.Text = $"本机时间  {when.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
            return;
        }
        IncidentLabel.Visibility = Visibility.Collapsed;
        Incident.Text = "现有日志中未记录到异常";
    }

    private void ShowMatch(string text, string id)
    {
        // A rotation can leave the outcome in the report after its launch metadata has expired.
        MatchInfo.Text = $"对局 {id}";
        MatchInfo.Visibility = Visibility.Visible;
        var start = Regex.Match(text, @"(?m)^\S+ (\S+) GameLaunchRequested v=2 channel=(\w+) session=" + id +
            @" engine=(LC|CY) engineVersion=([0-9.]+) match=(\w+) ");
        if (!start.Success) return;
        var mode = start.Groups[5].Value switch
        {
            "multiplayer" => "联机房间",
            "skirmish" => "单机遭遇战",
            "raid" => "突袭演练",
            "campaign" => "战役",
            _ => "载入存档"
        };
        var edition = start.Groups[2].Value switch { "developer" => "开发者版", "debug" => "调试版", _ => "玩家版" };
        MatchInfo.Text += $"   ·   {mode}   ·   {start.Groups[3]} {start.Groups[4]}   ·   {edition} {start.Groups[1]}";
    }

    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (_report == null || _report.LineCount == 0) return;
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "保存故障日志（仅保存在本机）",
                FileName = $"Cylearun-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                Filter = "文本文件 (*.txt)|*.txt",
                DefaultExt = ".txt",
                RestoreDirectory = true,
                OverwritePrompt = false
            };
            if (dialog.ShowDialog(this) != true) return;
            if (_report.TryExport(dialog.FileName))
            {
                Exported = true;
                Status.Text = "已保存。请自行决定是否将文件、故障时间和操作步骤发给程序员。";
                return;
            }
            Status.Text = File.Exists(dialog.FileName) || Directory.Exists(dialog.FileName)
                ? "已有同名文件或文件夹，请换个文件名再保存。"
                : "未能保存日志，请选择有写入权限的本机文件夹。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                   ArgumentException or System.ComponentModel.Win32Exception or
                                   System.Runtime.InteropServices.COMException)
        {
            Status.Text = "无法打开保存窗口，请稍后再试。";
        }
    }
}
