using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using Cylearun.Core.Services;
using Microsoft.Win32;

namespace Cylearun.Pack;

public partial class PackWindow : Window
{
    private AssetPackPreview? _preview;
    private string? _destination;
    private string? _source;
    private bool _writing;
    private bool _retryPhrase;

    public PackWindow() : this(null) { }

    public PackWindow(string? initialPackage)
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        if (initialPackage != null) SelectPack(initialPackage);
    }

    private async void SelectSource(object sender, RoutedEventArgs e)
    {
        try
        {
            if (FolderPicker.Pick(this) is string path) await Scan(path);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void DragFiles(object sender, DragEventArgs e)
    {
        e.Effects = Workspace.IsEnabled && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void DropFiles(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!Workspace.IsEnabled) return;
        try
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths)
            {
                if (Viewing || Path.GetExtension(paths[0]).Equals(".cypak", StringComparison.OrdinalIgnoreCase))
                    SelectPack(paths[0]);
                else
                    await Scan(paths[0]);
            }
            else if (Viewing)
                ViewMessage("一次只能拖入一个 .cypak 文件。", error: true);
            else
                Notify("一次只能拖入一个 Assets 文件夹。", error: true);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private async void RefreshSource(object sender, RoutedEventArgs e)
    {
        if (_source != null) await Scan(_source);
    }

    private async Task Scan(string path)
    {
        _source = path;
        _preview = null;
        ClearOutput();
        SourceTitle.Text = "正在扫描…";
        SourcePath.Text = path;
        SourcePath.ToolTip = path;
        Rescan.Visibility = Visibility.Visible;
        Files.ItemsSource = null;
        Count.Text = "0 个文件";
        Total.Text = "0 B / 64 MiB";
        Capacity.Value = 0;
        Empty.Visibility = Visibility.Collapsed;
        SetBusy(true);
        Notify("正在检查文件路径、内容和总大小…");
        try
        {
            _preview = await Task.Run(() => AssetPackService.Inspect(path));
            Files.ItemsSource = _preview.Files.Select(file => new { file.RelativePath, Size = FormatSize(file.Length) }).ToList();
            Count.Text = $"{_preview.Files.Count} 个文件";
            Total.Text = $"{FormatSize(_preview.TotalBytes)} / 64 MiB";
            Capacity.Value = _preview.TotalBytes;
            SourceTitle.Text = "Assets";
            SourcePath.Text = DisplayPath(_preview.Root);
            SaveAs.IsEnabled = true;
            Notify("资源检查通过。请核对清单，再选择保存位置。");
        }
        catch (Exception ex)
        {
            Empty.Visibility = Visibility.Visible;
            SourceTitle.Text = "请检查文件夹";
            ReportError(ex);
        }
        finally { SetBusy(false); }
    }

    private void SelectOutput(object sender, RoutedEventArgs e)
    {
        if (_preview == null) return;
        try
        {
            string parent = Path.GetDirectoryName(_preview.Root)!;
            var dialog = new SaveFileDialog
            {
                Title = "将资源包保存在 Assets 以外",
                Filter = "Cylearun 资源包 (*.cypak)|*.cypak",
                DefaultExt = ".cypak",
                FileName = "资源包.cypak",
                InitialDirectory = parent,
                OverwritePrompt = false,
                RestoreDirectory = true
            };
            if (dialog.ShowDialog(this) != true) return;
            _retryPhrase = false;
            _destination = AssetPackService.ValidateDestination(_preview, dialog.FileName);
            OutputPath.Text = Path.GetFileName(_destination);
            OutputPath.ToolTip = _destination;
            CreateButton.IsEnabled = true;
            ShowFolder.Visibility = Visibility.Collapsed;
            Notify($"保存到 {DisplayPath(_destination)}");
            Phrase.Focus();
        }
        catch (Exception ex)
        {
            ClearOutput();
            ReportError(ex);
        }
    }

    private void EditPhrase(object sender, RoutedEventArgs e)
    {
        if (!_retryPhrase) return;
        _retryPhrase = false;
        if (_destination != null) Notify($"保存到 {DisplayPath(_destination)}");
    }

    private async void CreatePack(object sender, RoutedEventArgs e)
    {
        if (_preview == null || _destination == null || _writing) return;
        string passphrase = Phrase.Password;
        string confirmation = Repeat.Password;
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            _retryPhrase = true;
            Notify("请输入口令，不能只用空格。", error: true);
            Phrase.Focus();
            return;
        }
        if (confirmation != passphrase)
        {
            Repeat.Clear();
            _retryPhrase = true;
            Notify("两次输入的口令不同，请再输入一次。", error: true);
            Repeat.Focus();
            return;
        }

        _writing = true;
        SetBusy(true);
        Phrase.Clear();
        Repeat.Clear();
        Notify("正在重新检查素材、生成资源包并逐项验证…");
        try
        {
            var preview = _preview;
            string target = _destination;
            long size = await Task.Run(() => AssetPackService.Create(preview, target, passphrase, confirmation));
            Notify($"已验证全部 {preview.Files.Count} 个文件。{FormatSize(size)}  ·  {DisplayPath(target)}");
            ShowFolder.Visibility = Visibility.Visible;
            CreateButton.IsEnabled = false;
        }
        catch (Exception ex) { ReportError(ex); }
        finally
        {
            _writing = false;
            SetBusy(false);
        }
    }

    private void OpenOutput(object sender, RoutedEventArgs e)
    {
        if (_destination == null) return;
        try
        {
            Process.Start(new ProcessStartInfo(Path.GetDirectoryName(_destination)!) { UseShellExecute = true });
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void ClearOutput()
    {
        _destination = null;
        _retryPhrase = false;
        OutputPath.Text = "选择 .cypak 文件名";
        OutputPath.ToolTip = null;
        Phrase.Clear();
        Repeat.Clear();
        CreateButton.IsEnabled = false;
        SaveAs.IsEnabled = _preview != null;
        ShowFolder.Visibility = Visibility.Collapsed;
    }

    private void SetBusy(bool busy)
    {
        Workspace.IsEnabled = !busy;
        Viewer.IsEnabled = !busy;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Notify(string message, bool error = false)
    {
        Status.Text = message;
        Status.Foreground = error ? Brushes.Firebrick : (Brush)FindResource("Accent");
        StatusLight.Fill = Status.Foreground;
        if (UIElementAutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void ReportError(Exception error)
    {
        Notify(error switch
        {
            InvalidDataException invalid => invalid.Message,
            UnauthorizedAccessException => "无权读写所选路径。请换一个可访问的文件夹。",
            DirectoryNotFoundException or FileNotFoundException => "找不到文件或文件夹，请重新选择并扫描。",
            IOException => "文件无法读写。请检查同名文件、文件占用或磁盘剩余空间。",
            OutOfMemoryException => "内存不足。请分成多个较小的资源包。",
            _ => "操作未完成。请检查文件和保存位置后重试。"
        }, error: true);
    }

    private static string DisplayPath(string path)
    {
        var parent = Directory.GetParent(path);
        return path.Length > 34 && parent?.Parent != null
            ? Path.Combine("…", parent.Name, Path.GetFileName(path))
            : path;
    }

    private static string FormatSize(long size) => size switch
    {
        >= 1048576 => $"{size / 1048576d:0.##} MiB",
        >= 1024 => $"{size / 1024d:0.#} KiB",
        _ => $"{size} B"
    };

    private void CheckClosing(object? sender, CancelEventArgs e)
    {
        if (!_writing) return;
        e.Cancel = true;
        Notify("正在写入并验证资源包，请稍候再退出。");
    }

    private void Exit(object sender, RoutedEventArgs e) => Close();
}
