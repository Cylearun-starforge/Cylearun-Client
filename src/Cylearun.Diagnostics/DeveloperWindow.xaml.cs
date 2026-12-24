using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Cylearun.Diagnostics;

public partial class DiagnosticsWindow : Window
{
    private readonly IDiagnosticsHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(600) };

    public DiagnosticsWindow(IDiagnosticsHost host)
    {
        _host = host;
        InitializeComponent();
        Wireframe.IsChecked = host.ShowPolygonWireframes;
        RefreshPreview();
        _timer.Tick += (_, _) => RefreshPreview();
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void ToggleWireframe(object sender, RoutedEventArgs e) =>
        _host.ShowPolygonWireframes = Wireframe.IsChecked == true;

    private void RefreshPreview()
    {
        try
        {
            string text = _host.GenerateCurrentSpawnIniPreview(out var command);
            CommandLine.Text = string.IsNullOrEmpty(command) ? "暂无启动命令" : command;
            if (Preview.Text != text) Preview.Text = text;
        }
        catch (Exception ex)
        {
            CommandLine.Text = "无法生成预览";
            Preview.Text = ex.Message;
        }
    }

    private void Copy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(Preview.Text);
            Status.Text = "已将预览复制到剪贴板。";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Status.Text = "剪贴板正忙，请稍后重试。";
        }
    }

    private void Export(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            FileName = "spawn-preview.txt", Filter = "文本文件 (*.txt)|*.txt",
            DefaultExt = ".txt", Title = "将预览导出为新文本文件", OverwritePrompt = false
        };
        string preview = Preview.Text;
        if (dialog.ShowDialog(this) != true) return;
        if (!string.Equals(Path.GetExtension(dialog.FileName), ".txt", StringComparison.OrdinalIgnoreCase))
        {
            Status.Text = "请选择扩展名为 .txt 的新文件。";
            return;
        }
        try
        {
            using var file = new FileStream(dialog.FileName, FileMode.CreateNew, FileAccess.Write);
            using var writer = new StreamWriter(file);
            writer.Write(preview);
            Status.Text = "已导出预览。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.Text = "无法创建文件，请选择可写目录和未使用的文件名。";
        }
    }
}
