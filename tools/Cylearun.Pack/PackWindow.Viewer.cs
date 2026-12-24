using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cylearun.Core.Services;
using Microsoft.Win32;

namespace Cylearun.Pack;

public partial class PackWindow
{
    private sealed record PackEntry(string RelativePath, byte[] Bytes)
    {
        public string Size => FormatSize(Bytes.Length);
    }

    private readonly SemaphoreSlim _decodeSlot = new(1);
    private const string PickPicture = "在左侧选择一张 PNG、JPG 或 BMP 图片。";

    private sealed class PackViewException : Exception
    {
        public PackViewException(string message) : base(message) { }
    }

    private string? _packPath;
    private bool Viewing => Viewer.Visibility == Visibility.Visible;

    private void SwitchMode(object sender, RoutedEventArgs e) => ShowViewer(!Viewing);

    private void ShowViewer(bool show)
    {
        Workspace.Visibility = PackingStatus.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        Viewer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = show ? "查看资源包" : "资源打包工具";
        ViewPack.Content = show ? "返回打包" : "查看资源包";
        Phrase.Clear();
        Repeat.Clear();
        OpenPhrase.Clear();
        _packPath = null;
        PackName.Text = "或拖入本机的 .cypak 文件";
        PackSize.Text = "";
        PackName.ToolTip = null;
        Unlock.IsEnabled = false;
        EntrySearch.Clear();
        EntrySearchBar.Visibility = Visibility.Collapsed;
        NoMatch.Visibility = Visibility.Collapsed;
        Entries.ItemsSource = null;
        PreviewHint.Text = PickPicture;
        EntryCount.Text = "包内清单";
        EntryTotal.Text = "";
        NoEntries.Visibility = Visibility.Visible;
        ViewMessage("请选择可信来源的资源包。工具只在内存中查看内容，不保存口令。");
    }

    private void ChoosePack(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择本机上的资源包",
            Filter = "Cylearun 资源包 (*.cypak)|*.cypak",
            RestoreDirectory = true,
            DereferenceLinks = false
        };
        try
        {
            if (dialog.ShowDialog(this) == true) SelectPack(dialog.FileName);
        }
        catch (Exception ex) { ViewError(ex); }
    }

    private void SelectPack(string path)
    {
        ShowViewer(true);
        try
        {
            using var file = OpenLocalFile(path);
            _packPath = path;
            PackName.Text = $"{Path.GetFileName(path)}  ·  {FormatSize(file.BaseStream.Length)}";
            PackName.ToolTip = path;
            Unlock.IsEnabled = true;
            ViewMessage("请输入打包时使用的口令，然后点“打开”。");
            OpenPhrase.Focus();
        }
        catch (Exception ex) { ViewError(ex); }
    }

    private static BinaryReader OpenLocalFile(string path)
    {
        string full = Path.GetFullPath(path);
        if (!Path.GetExtension(full).Equals(".cypak", StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(full).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new PackViewException("请选择本机硬盘或移动磁盘上的 .cypak 文件。");

        string current = Path.GetPathRoot(full)!;
        foreach (string part in full[current.Length..].Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new PackViewException("请选择本机的原始文件，避免链接或联接目录。");
        }

        // Leave room above the 64 MiB asset limit for the file index and container.
        var reader = new BinaryReader(File.OpenRead(full));
        try
        {
            if (reader.BaseStream.Length > AssetPackService.MaxPackageBytes)
                throw new PackViewException("资源包文件超过 80 MiB，无法查看。请分成多个小包。");
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private async void OpenPack(object sender, RoutedEventArgs e)
    {
        if (_packPath == null || !Workspace.IsEnabled) return;
        string path = _packPath;
        string phrase = OpenPhrase.Password;
        OpenPhrase.Clear();
        if (string.IsNullOrWhiteSpace(phrase))
        {
            ViewMessage("请输入打包口令，不能只用空格。", error: true);
            OpenPhrase.Focus();
            return;
        }

        SetBusy(true);
        ViewMessage("正在读取资源包…");
        try
        {
            var (archive, length) = await Task.Run(() =>
            {
                using var file = OpenLocalFile(path);
                byte[] data = file.ReadBytes((int)file.BaseStream.Length);
                return (AssetPackService.OpenForPreview(data, phrase), data.Length);
            });
            var files = archive.EntryNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .Select(name =>
                {
                    if (!archive.TryGetEntry(name, out var bytes) || bytes == null)
                        throw new PackViewException("资源包内缺少文件，请重新获取完整的 .cypak 文件。");
                    return new PackEntry(name, bytes);
                }).ToList();
            long total = files.Sum(file => file.Bytes.LongLength);
            Entries.ItemsSource = files;
            PackName.Text = Path.GetFileName(path);
            PackSize.Text = $"资源包大小  {FormatSize(length)} （{length:N0} 字节）";
            EntryCount.Text = $"{files.Count} 个文件";
            EntryTotal.Text = $"原始大小 {FormatSize(total)}";
            NoEntries.Visibility = Visibility.Collapsed;
            EntrySearchBar.Visibility = Visibility.Visible;
            Unlock.IsEnabled = false;
            ViewMessage("已打开。请选择文件核对路径和内容，或点“选择资源包”查看另一个包。");
        }
        catch (Exception ex) { ViewError(ex); }
        finally
        {
            SetBusy(false);
            if (Unlock.IsEnabled) OpenPhrase.Focus();
        }
    }

    private void FilterEntries(object sender, TextChangedEventArgs e)
    {
        if (Entries.ItemsSource is not IReadOnlyCollection<PackEntry> files) return;
        string query = EntrySearch.Text.Trim().Replace('\\', '/');
        bool active = query.Length > 0;
        Entries.Items.Filter = active
            ? item => ((PackEntry)item).RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase)
            : null;
        ClearSearch.IsEnabled = EntrySearch.Text.Length > 0;
        EntryCount.Text = active ? $"找到 {Entries.Items.Count} / {files.Count}" : $"{files.Count} 个文件";
        NoMatch.Visibility = Entries.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetEntrySearch(object sender, RoutedEventArgs e)
    {
        EntrySearch.Clear();
        EntrySearch.Focus();
    }

    private void ViewerKeyDown(object sender, KeyEventArgs e)
    {
        if (!Viewer.IsEnabled || EntrySearchBar.Visibility != Visibility.Visible) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            EntrySearch.Focus();
            EntrySearch.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ClearSearch.IsEnabled)
        {
            ResetEntrySearch(sender, e);
            e.Handled = true;
        }
    }

    private async void PreviewEntry(object sender, SelectionChangedEventArgs e)
    {
        Picture.Source = null;
        PictureName.Text = Dimensions.Text = "";
        PreviewHint.Text = PickPicture;
        if (Entries.SelectedItem is not PackEntry item) return;
        PictureName.Text = item.RelativePath;
        string extension = Path.GetExtension(item.RelativePath).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
        {
            PreviewHint.Text = "此文件只显示路径和大小。";
            return;
        }
        if (item.Bytes.Length > 8 * 1024 * 1024)
        {
            PreviewHint.Text = "图片超过 8 MiB，仅显示路径和大小。";
            return;
        }
        PreviewHint.Text = "正在读取图片…";
        await _decodeSlot.WaitAsync();
        try
        {
            if (!ReferenceEquals(Entries.SelectedItem, item)) return;
            var (source, width, height) = await Task.Run(() => DecodePreview(item.Bytes, extension));
            if (!ReferenceEquals(Entries.SelectedItem, item)) return;
            Dimensions.Text = $"{width} × {height} 像素";
            Picture.Source = source;
            PreviewHint.Text = "";
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(Entries.SelectedItem, item))
                PreviewHint.Text = ex switch
                {
                    PackViewException => ex.Message,
                    OutOfMemoryException => "内存不足，暂时无法预览。",
                    _ => "无法预览图片。请检查原图格式和内容。"
                };
        }
        finally { _decodeSlot.Release(); }
    }

    private static (BitmapSource Image, int Width, int Height) DecodePreview(byte[] data, string extension)
    {
        using var stream = new MemoryStream(data, writable: false);
        const BitmapCreateOptions options = BitmapCreateOptions.IgnoreColorProfile;
        const BitmapCacheOption cache = BitmapCacheOption.None;
        BitmapDecoder decoder = extension switch
        {
            ".png" when data.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                => new PngBitmapDecoder(stream, options, cache),
            ".jpg" or ".jpeg" when data.AsSpan().StartsWith(new byte[] { 0xff, 0xd8, 0xff })
                => new JpegBitmapDecoder(stream, options, cache),
            ".bmp" when data.AsSpan().StartsWith(new byte[] { 0x42, 0x4d })
                => new BmpBitmapDecoder(stream, options, cache),
            _ => throw new PackViewException("无法预览图片。请确认图片格式与扩展名一致。")
        };
        // CacheOption.None leaves pixels undecoded until we have checked dimensions.
        BitmapSource frame = decoder.Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width > 8192 || height > 8192 || (long)width * height > 16_777_216)
            throw new PackViewException("图片尺寸过大，仅显示路径和大小。");
        double scale = 1280d / Math.Max(width, height);
        if (scale < 1)
            frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        var pixels = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        int stride = pixels.PixelWidth * 4;
        var buffer = new byte[stride * pixels.PixelHeight];
        pixels.CopyPixels(buffer, stride, 0);
        var picture = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, 96, 96,
            PixelFormats.Pbgra32, null, buffer, stride);
        picture.Freeze();
        return (picture, width, height);
    }

    private void ViewError(Exception ex)
    {
        ViewMessage(ex switch
        {
            CryptographicException => "口令不正确或资源包已损坏。请核对口令和文件后重试。",
            InvalidDataException invalid => invalid.Message,
            PackViewException => ex.Message,
            UnauthorizedAccessException => "无权读取资源包，请检查文件权限。",
            IOException => "无法读取资源包，请检查文件位置及占用情况。",
            OutOfMemoryException => "内存不足。请关闭其他程序，或查看较小的资源包。",
            _ => "资源包格式不支持或文件已损坏。请选择完整的 .cypak 文件。"
        }, error: true);
    }

    private void ViewMessage(string message, bool error = false)
    {
        ViewStatus.Text = message;
        ViewStatus.Foreground = error ? Brushes.Firebrick : (Brush)FindResource("Accent");
    }
}
