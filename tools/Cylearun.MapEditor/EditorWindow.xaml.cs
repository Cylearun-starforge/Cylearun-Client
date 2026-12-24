using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.Win32;

namespace Cylearun.MapEditor;

public partial class EditorWindow : Window
{
    private readonly MapCatalogService _catalog = new();
    private GameMapInfo? _map;
    private MapIntelligenceEdit? _edit;
    private MapIntelligence _intel = new();
    private bool _loading;
    private bool _dirty;
    private bool _moving;

    public EditorWindow()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
    }

    private void ChooseMap(object sender, ExecutedRoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "选择要标注的地图",
            Filter = "红警地图 (*.map)|*.map",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) == true) OpenMap(picker.FileName);
    }

    private void ExportLightConeScript(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog
        {
            Title = "保存到光锥地编 2.11.0 的 Scripts 文件夹",
            FileName = "【虚幻】战场情报.lua",
            DefaultExt = ".lua",
            Filter = "光锥地编脚本 (*.lua)|*.lua",
            OverwritePrompt = false
        };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (!Path.GetExtension(picker.FileName).Equals(".lua", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(picker.FileName))
                throw new InvalidDataException("请选择一个新的 .lua 文件名。已有文件不会被覆盖。");
            using var script = typeof(EditorWindow).Assembly.GetManifestResourceStream("Cylearun.MapEditor.LightCone.lua")
                ?? throw new InvalidDataException("未找到内置地编脚本，请检查编辑器版本。");
            using (var output = new FileStream(picker.FileName, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                script.CopyTo(output);
            MessageBox.Show(this,
                $"已导出到 {picker.FileName}\n\n将脚本放在地编的 Scripts 文件夹里，重启地编后打开地图。按 Ctrl+Alt+S，选中脚本并勾选“执行文件”。点“执行”编辑文字，点“脚本刷”标注位置。\n\n地编保存后会改变地图内容。联机前请将新版地图发给所有玩家。",
                "光锥地编脚本已导出", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            MessageBox.Show(this, ex.Message, "未能导出脚本", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string? DroppedPath(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths &&
        Path.GetExtension(paths[0]).Equals(".map", StringComparison.OrdinalIgnoreCase)
            ? paths[0] : null;

    private void DragOverMap(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DroppedPath(e) == null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void DropMap(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (DroppedPath(e) is string path) OpenMap(path);
        else Status.Text = "请一次拖入一张 .map 地图。";
    }

    internal void OpenMap(string path)
    {
        try
        {
            var source = new FileInfo(path);
            if (!source.Exists || !source.Extension.Equals(".map", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择存在的 .map 地图文件。");
            if (source.Length == 0 || source.Length > 16 * 1024 * 1024)
                throw new InvalidDataException("请选择非空、大小不超过 16 MB 的地图。");

            if (!ConfirmPendingChanges()) return;
            // The catalog tolerates an unreadable sidecar. The editor must surface it before editing.
            var map = _catalog.TryParseMapFile(source.FullName)
                ?? throw new InvalidDataException("无法读取地图，请确认它是有效的红警地图。");
            var edit = MapIntelligenceFile.BeginEdit(map);
            var sidecar = MapIntelligenceFile.ForMap(source.FullName);
            _loading = true;
            _map = map;
            _edit = edit;
            _intel = edit.Data;
            Author.Text = _intel.Author;
            Briefing.Text = _intel.Briefing;
            Form.IsEnabled = true;
            MapName.Text = map.DisplayName;
            MapName.ToolTip = source.FullName;
            MapStats.Text = $"{map.Theater}   /   {map.SizeLabel}   /   {map.SpawnPoints.Count} 个出生点";
            CustomWarning.Text = $"{map.CustomSkirmishWarning}这张地图不会出现在「非官方地图」中，仍可保存情报。";
            CustomWarning.Visibility = map.CustomSkirmishWarning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            OutputFile.Text = Path.GetFileName(sidecar);
            OutputFile.ToolTip = sidecar;
            ShowPreview(map.Preview);
            RebuildList(-1);
            SetDirty(false);
            Status.Text = File.Exists(sidecar) ? "已读取同名情报文件，它优先于地图内的情报。" : "保存后将生成同名情报文件，优先于地图内的情报。";
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            MessageBox.Show(this, ex.Message, "打开地图失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _loading = false; }
    }

    private static bool IsFileError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private void ShowPreview(MapPreview? preview)
    {
        SetMoving(false);
        PinList.IsEnabled = preview != null;
        if (preview == null)
        {
            PreviewImage.Source = null;
            EmptyTitle.Text = "没有可用的内嵌预览";
            EmptyHint.Text = "仍可修改作者和战术说明。已有标记会保留。";
            MapSurface.Visibility = Visibility.Collapsed;
            EmptyPanel.Visibility = Visibility.Visible;
            MapHint.Text = "未启用地图标记编辑。";
            return;
        }

        PreviewImage.Source = BitmapSource.Create(preview.Width, preview.Height, 96, 96,
            PixelFormats.Rgb24, null, preview.Rgb, preview.Width * 3);
        EmptyPanel.Visibility = Visibility.Collapsed;
        MapSurface.Visibility = Visibility.Visible;
        FitPreview();
    }

    private void FitPreview(object sender, SizeChangedEventArgs e) => FitPreview();

    private void FitPreview()
    {
        if (_map?.Preview is not { } image) return;
        var scale = Math.Min(Viewport.ActualWidth / image.Width, Viewport.ActualHeight / image.Height);
        MapSurface.Width = image.Width * scale;
        MapSurface.Height = image.Height * scale;
        DrawMarkers();
    }

    private void DrawMarkers()
    {
        Markers.Children.Clear();
        if (_map?.Preview == null) return;
        foreach (var start in _map.SpawnPoints)
            DrawPoint(start.NormX, start.NormY, start.Index, null);
        for (int i = 0; i < _intel.Landmarks.Count; i++)
        {
            var pin = _intel.Landmarks[i];
            DrawPoint(pin.X, pin.Y, i + 1, pin.Label);
        }
    }

    private void DrawPoint(double x, double y, int number, string? label)
    {
        var selected = label != null && PinList.SelectedIndex == number - 1;
        var dot = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14),
            Background = label == null ? Brushes.Turquoise : Brushes.Orange,
            BorderBrush = selected ? Brushes.White : Brushes.Black,
            BorderThickness = new Thickness(selected ? 3 : 1.5),
            IsHitTestVisible = label != null,
            Child = new TextBlock
            {
                Text = number.ToString(), Foreground = Brushes.Black, FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        if (label != null)
        {
            dot.Cursor = Cursors.Hand;
            dot.ToolTip = label;
            dot.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                PinList.SelectedIndex = number - 1;
                EditSelectedName();
            };
            if (selected)
            {
                Panel.SetZIndex(dot, 2);
                ShowPointName(x * MapSurface.Width, y * MapSurface.Height, label);
            }
        }
        Canvas.SetLeft(dot, x * MapSurface.Width - 14);
        Canvas.SetTop(dot, y * MapSurface.Height - 14);
        Markers.Children.Add(dot);
    }

    private void ShowPointName(double x, double y, string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        var caption = new Border
        {
            Background = Brushes.Black, CornerRadius = new CornerRadius(4), Padding = new Thickness(9, 4, 9, 4),
            Opacity = .9, IsHitTestVisible = false, MaxWidth = Math.Min(MapSurface.Width, 260),
            Child = new TextBlock { Text = label, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis }
        };
        caption.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = caption.DesiredSize;
        Canvas.SetLeft(caption, Math.Clamp(x - size.Width / 2, 0, Math.Max(0, MapSurface.Width - size.Width)));
        Canvas.SetTop(caption, y >= size.Height + 19 ? y - size.Height - 19 : y + 19);
        Panel.SetZIndex(caption, 1);
        Markers.Children.Add(caption);
    }

    private void AddLandmark(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1) MarkAt(e.GetPosition(MapSurface));
    }

    private void MarkAt(Point p)
    {
        if (_map?.Preview == null || MapSurface.Width <= 0 || MapSurface.Height <= 0 ||
            p.X < 0 || p.Y < 0 || p.X > MapSurface.Width || p.Y > MapSurface.Height) return;
        if (_moving && _edit != null && PinList.SelectedIndex >= 0)
        {
            int index = PinList.SelectedIndex;
            _edit.Move(index, p.X / MapSurface.Width, p.Y / MapSurface.Height);
            SetMoving(false);
            RebuildList(index);
            SetDirty(true);
            return;
        }
        if (_intel.Landmarks.Count >= 24)
        {
            Status.Text = "已达到 24 个标记的上限。删除旧标记后可继续添加。";
            return;
        }
        _intel.Landmarks.Add(new MapLandmark
        {
            Label = $"标记 {_intel.Landmarks.Count + 1}",
            X = p.X / MapSurface.Width,
            Y = p.Y / MapSurface.Height
        });
        RebuildList(_intel.Landmarks.Count - 1);
        SetDirty(true);
        EditSelectedName();
    }

    private void EditSelectedName()
    {
        PinList.ScrollIntoView(PinList.SelectedItem);
        PinName.Focus();
        PinName.SelectAll();
    }

    private void RebuildList(int selected)
    {
        PinList.Items.Clear();
        for (int i = 0; i < _intel.Landmarks.Count; i++)
            PinList.Items.Add(new ListBoxItem { Content = _intel.Landmarks[i].Label, Tag = (i + 1).ToString() });
        PinList.SelectedIndex = selected;
        PinCount.Text = $"{_intel.Landmarks.Count} / 24";
        RecoverPin.Visibility = _edit?.CanRestore == true ? Visibility.Visible : Visibility.Collapsed;
        PinHelp.Text = _map?.Preview == null ? "地图无预览，无法添加标记。" : "点击地图添加第一个标记。";
        PinHelp.Visibility = PinList.HasItems ? Visibility.Collapsed : Visibility.Visible;
        DrawMarkers();
    }

    private void SelectLandmark(object sender, SelectionChangedEventArgs e)
    {
        SetMoving(false);
        var pin = PinList.SelectedIndex >= 0 ? _intel.Landmarks[PinList.SelectedIndex] : null;
        SelectedPin.IsEnabled = pin != null && _map?.Preview != null;
        PinName.Text = pin?.Label ?? "";
        PinLocation.Text = pin == null ? "" : $"X {pin.X:P1}    Y {pin.Y:P1}";
        DrawMarkers();
    }

    private void RenameLandmark(object sender, TextChangedEventArgs e)
    {
        int index = PinList.SelectedIndex;
        if (_loading || _map?.Preview == null || index < 0 || _intel.Landmarks[index].Label == PinName.Text) return;
        _intel.Landmarks[index].Label = PinName.Text;
        ((ListBoxItem)PinList.Items[index]).Content = PinName.Text;
        DrawMarkers();
        SetDirty(true);
    }

    private void SetMoving(bool moving)
    {
        _moving = moving;
        MovePin.Content = moving ? "取消" : "移动";
        if (_map?.Preview != null)
            MapHint.Text = moving ? "点击新位置，按 Esc 取消移动。" : "点图添加，选中标记可改名、移动或删除。";
    }

    private void MoveLandmark(object sender, RoutedEventArgs e)
    {
        if (_map?.Preview != null && PinList.SelectedIndex >= 0) SetMoving(!_moving);
    }

    private void CancelMove(object sender, KeyEventArgs e)
    {
        if (!_moving || e.Key != Key.Escape) return;
        SetMoving(false);
        e.Handled = true;
    }

    private void RestoreLandmark(object sender, RoutedEventArgs e)
    {
        if (_edit?.CanRestore != true || _map?.Preview == null) return;
        RebuildList(_edit.RestoreRemoved());
        PinList.ScrollIntoView(PinList.SelectedItem);
        SetDirty(true);
    }

    private void RemoveLandmark(object sender, RoutedEventArgs e)
    {
        int index = PinList.SelectedIndex;
        if (index < 0 || _map?.Preview == null || _edit == null) return;
        _edit.Remove(index);
        RebuildList(Math.Min(index, _intel.Landmarks.Count - 1));
        SetDirty(true);
    }

    private void DetailsChanged(object sender, TextChangedEventArgs e)
    {
        BriefCount.Text = $"{Briefing.Text.Length} / 600";
        if (!_loading && _map != null) SetDirty(true);
    }

    private void SetDirty(bool dirty)
    {
        _dirty = dirty;
        SaveState.Text = dirty ? "有未保存的更改" : "";
        Title = $"{(dirty ? "*" : "")}{_map?.Id} · 虚幻战场情报编辑器";
        if (dirty) Status.Text = "按 Ctrl+S 保存情报，原地图保持不变。";
        CommandManager.InvalidateRequerySuggested();
    }

    private void CanSave(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _map != null && _dirty;
    private void SaveIntel(object sender, ExecutedRoutedEventArgs e) => SaveIntel();

    private void CanSaveCopy(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _edit != null;

    private void SaveCopy(object sender, ExecutedRoutedEventArgs e)
    {
        if (_map == null) return;
        var picker = new SaveFileDialog
        {
            Title = "另存战场情报副本",
            Filter = "战场情报 (*.intel.toml)|*.intel.toml",
            DefaultExt = ".intel.toml",
            FileName = Path.GetFileNameWithoutExtension(_map.FilePath) + "-副本.intel.toml",
            OverwritePrompt = false
        };
        if (picker.ShowDialog(this) == true) SaveIntel(picker.FileName);
    }

    private bool SaveIntel(string? copyPath = null)
    {
        if (_map == null || _edit == null) return false;
        var path = MapIntelligenceFile.ForMap(_map.FilePath);
        int invalid = _intel.Landmarks.FindIndex(pin => string.IsNullOrWhiteSpace(pin.Label));
        if (invalid >= 0)
        {
            PinList.SelectedIndex = invalid;
            EditSelectedName();
            Status.Text = $"请为第 {invalid + 1} 个标记填写名称。";
            return false;
        }
        if (copyPath == null && File.Exists(path) && MessageBox.Show(this,
            $"是否覆盖已有的情报文件？\n\n{path}\n\n文件中的注释和其他自定义字段不会保留。原地图不受影响。",
            "确认覆盖情报", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return false;
        try
        {
            _intel.Author = Author.Text;
            _intel.Briefing = Briefing.Text;
            if (copyPath != null)
            {
                _edit.SaveCopy(copyPath);
                Status.Text = $"已另存「{Path.GetFileName(copyPath)}」，原情报文件未更改。";
                return true;
            }
            _edit.Save();
            SetDirty(false);
            Status.Text = $"已保存到 {path}";
            return true;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            MessageBox.Show(this, ex.Message, "未能保存情报", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private bool ConfirmPendingChanges()
    {
        if (!_dirty) return true;
        var result = MessageBox.Show(this, $"是否保存「{_map?.DisplayName}」的战场情报？\n选择“否”将放弃未保存的更改。",
            "有未保存的更改", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        return result == MessageBoxResult.No || (result == MessageBoxResult.Yes && SaveIntel());
    }

    private void OnClosing(object? sender, CancelEventArgs e) => e.Cancel = !ConfirmPendingChanges();
}
