using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Microsoft.Win32;

namespace Cylearun.Diagnostics;

public partial class DiagnosticsWindow : Window
{
    private readonly IDiagnosticsHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private byte[] _lastSpawnMapBytes = Array.Empty<byte>();
    private string _lastSpawnMapSummary = "";
    private bool _previewValid;

    public DiagnosticsWindow(IDiagnosticsHost host)
    {
        _host = host;
        InitializeComponent();
#if DEVELOPER
        Title = "MOD 开发者版 · F12 调试工作台";
        Banner.Text = "CYLEARUN  /  MOD DEVELOPER WORKBENCH (F12)";
#endif
        var settings = host.Settings;
        GamePath.Text = settings.GameDirectory;
        Method.ItemsSource = Enum.GetValues<GameLaunchMethod>();
        Method.SelectedItem = settings.LaunchMethod;
        Exe.Text = settings.CustomExecutable;
        Args.Text = settings.CustomArguments;
        Sync.IsChecked = settings.SyncVideoSettingsToRa2MdIni;
        Official.IsChecked = host.OfficialYrChannelsEnabled;
        Wireframe.IsChecked = host.ShowPolygonWireframes;
        Status.Text = host.CurrentStatusSummary;

        Run(RebuildOverlayCheckboxes);
        Run(RebuildScenarioRows);
        RefreshPreview();
        Run(ExecuteRuleQuery);

        host.RawIrcTraffic += Traffic;
        _timer.Tick += (_, _) =>
        {
            Official.IsChecked = host.OfficialYrChannelsEnabled;
            if (SpawnTab.IsSelected) RefreshPreview();
        };
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            host.RawIrcTraffic -= Traffic;
        };
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    public void RefreshPreview()
    {
        try
        {
            if (PreviewSpawnMapRadio?.IsChecked == true)
            {
                var text = _host.GenerateCurrentSpawnMapPreview(out var raw, out var summary);
                _lastSpawnMapBytes = raw;
                _previewValid = raw.Length > 0;
                if (summary != _lastSpawnMapSummary || Preview.Text != text)
                {
                    _lastSpawnMapSummary = summary;
                    CommandLine.Text = summary;
                    Preview.Text = text;
                }
            }
            else
            {
                _lastSpawnMapBytes = Array.Empty<byte>();
                _lastSpawnMapSummary = "";
                var spawnText = _host.GenerateCurrentSpawnIniPreview(out var command);
                _previewValid = !string.IsNullOrEmpty(command) && !string.IsNullOrWhiteSpace(spawnText);
                CommandLine.Text = string.IsNullOrEmpty(command) ? "暂无启动命令" : command;
                if (Preview.Text != spawnText) Preview.Text = spawnText;
            }
        }
        catch (Exception ex)
        {
            _lastSpawnMapBytes = Array.Empty<byte>();
            _lastSpawnMapSummary = "";
            _previewValid = false;
            CommandLine.Text = "无法生成预览";
            Preview.Text = ex.Message;
            Status.Text = ex.Message;
        }
        finally
        {
            if (CopyButton != null) CopyButton.IsEnabled = _previewValid;
            if (ExportButton != null) ExportButton.IsEnabled = _previewValid;
        }
    }

    private void PreviewModeChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        RefreshPreview();
    }

    private void Browse(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (FolderPicker.Pick(this, GamePath.Text) is string path)
            GamePath.Text = path;
    });

    private void Detect(object sender, RoutedEventArgs e)
    {
        if (_host.AutoDetectGameDirectory() is string path) GamePath.Text = path;
        else Status.Text = "未检测到游戏目录";
    }

    private void Apply(object sender, RoutedEventArgs e) => Run(() =>
    {
        _host.ApplyGameDirectoryOverride(GamePath.Text.Trim());
        if (Method.SelectedItem is GameLaunchMethod method)
            _host.UpdateLaunchProtocol(method, Exe.Text, Args.Text);
        _host.Settings.SyncVideoSettingsToRa2MdIni = Sync.IsChecked == true;
        _host.SaveSettings();
        RebuildOverlayCheckboxes();
        RebuildScenarioRows();
        RefreshPreview();
        ExecuteRuleQuery();
        Status.Text = _host.CurrentStatusSummary;
    });

    public void RebuildOverlayCheckboxes()
    {
        if (OverlayList == null) return;
        string filter = OverlayFilter?.Text.Trim() ?? "";
        OverlayList.Children.Clear();
        foreach (var entry in _host.AvailableRuleOverlays)
        {
            if (filter.Length > 0 &&
                !entry.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !entry.RelativePath.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;

            var checkbox = new CheckBox
            {
                Content = entry.IsCustom ? $"[自定义] {entry.DisplayName}" : entry.DisplayName,
                Tag = entry.RelativePath,
                ToolTip = entry.RelativePath,
                IsChecked = _host.IsDiagnosticOverlayActive(entry.RelativePath),
                Foreground = Brushes.AliceBlue,
                Margin = new Thickness(0, 3, 0, 3)
            };
            checkbox.Checked += ToggleOverlayCheckbox;
            checkbox.Unchecked += ToggleOverlayCheckbox;
            OverlayList.Children.Add(checkbox);
        }
        UpdateOverlaySummary();
    }

    private void ToggleOverlayCheckbox(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (sender is not CheckBox { Tag: string relativePath } cb) return;
        _host.SetDiagnosticOverlay(relativePath, cb.IsChecked == true);
        UpdateOverlaySummary();
        if (SpawnTab.IsSelected) RefreshPreview();
    });

    private void UpdateOverlaySummary()
    {
        int active = _host.ActiveDiagnosticOverlays.Count;
        int total = _host.AvailableRuleOverlays.Count;
        OverlaySummary.Text = active == 0
            ? $"共发现 {total} 份可用规则 INI。未勾选任何调试叠加层（按标准规则启动）。"
            : $"已勾选 {active} / {total} 项调试叠加层（单机直接生效；R2 联机将直接键值计入 RuleHash，含 [#include] 的叠加层在联机时将被拒绝）。";
    }

    private void FilterOverlays(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) Run(RebuildOverlayCheckboxes);
    }

    private void RefreshOverlays(object sender, RoutedEventArgs e) => Run(() =>
    {
        _host.RefreshRuleOverlays();
        RebuildOverlayCheckboxes();
        if (SpawnTab.IsSelected) RefreshPreview();
    });

    private void AddCustomOverlay(object sender, RoutedEventArgs e) => Run(() =>
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择游戏根目录内的 INI 规则文件",
            Filter = "INI 规则文件 (*.ini)|*.ini",
            InitialDirectory = Directory.Exists(_host.Settings.GameDirectory) ? _host.Settings.GameDirectory : ""
        };
        if (dialog.ShowDialog(this) != true) return;
        var added = _host.AddCustomDiagnosticOverlay(dialog.FileName);
        RebuildOverlayCheckboxes();
        Status.Text = $"已挂载规则文件：{added.RelativePath}";
    });

    private void ClearOverlays(object sender, RoutedEventArgs e) => Run(() =>
    {
        _host.ClearDiagnosticOverlays();
        RebuildOverlayCheckboxes();
        Status.Text = "已清空所有调试规则叠加。";
    });

    public void RebuildScenarioRows()
    {
        if (ScenarioList == null) return;
        string filter = ScenarioFilter?.Text.Trim() ?? "";
        var all = _host.AvailableTestScenarios;
        ScenarioList.Children.Clear();
        foreach (var entry in all)
        {
            if (filter.Length > 0 &&
                !entry.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !entry.RelativePath.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !entry.CategoryBadge.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !entry.ModeOrGroup.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;

            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var launchBtn = new Button
            {
                Content = "一键启动",
                Tag = entry.Key,
                IsEnabled = entry.Available,
                Padding = new Thickness(12, 3, 12, 3)
            };
            launchBtn.Click += LaunchScenarioClick;
            DockPanel.SetDock(launchBtn, Dock.Right);

            var selectBtn = new Button
            {
                Content = "定位预览",
                Tag = entry.Key,
                Padding = new Thickness(12, 3, 12, 3)
            };
            selectBtn.Click += SelectScenarioClick;
            DockPanel.SetDock(selectBtn, Dock.Right);

            string unavailable = entry.Available ? "" : $" [不可用: {entry.UnavailableReason}]";
            var label = new TextBlock
            {
                Text = $"[{entry.CategoryBadge}] {entry.Title}  ({entry.RelativePath} · {entry.ModeOrGroup}){unavailable}",
                ToolTip = entry.RelativePath,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Foreground = entry.Available ? Brushes.AliceBlue : Brushes.Salmon,
                Margin = new Thickness(0, 0, 8, 0)
            };

            row.Children.Add(launchBtn);
            row.Children.Add(selectBtn);
            row.Children.Add(label);
            ScenarioList.Children.Add(row);
        }

        int testCount = all.Count(e => e.Kind == DiagnosticScenarioKind.TestMap);
        int survivalCount = all.Count(e => e.Kind == DiagnosticScenarioKind.SurvivalMap);
        int missionCount = all.Count(e => e.Kind == DiagnosticScenarioKind.TextTestMission);
        ScenarioSummary.Text = all.Count == 0
            ? @"当前游戏目录未发现 Maps\Test\*、Maps\Survival\* 或 BattleLC.ini Text_Test 测试关卡。"
            : $@"共发现 {all.Count} 项测试场景（Maps\Test: {testCount} · Maps\Survival: {survivalCount} · Text_Test: {missionCount}）。可一键定位预览或直接启动。";
    }

    private void FilterScenarios(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) Run(RebuildScenarioRows);
    }

    private void RefreshScenarios(object sender, RoutedEventArgs e) => Run(() =>
    {
        _host.RefreshTestScenarios();
        RebuildScenarioRows();
    });

    private void SelectScenarioClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (sender is not Button { Tag: string key }) return;
        _host.SelectTestScenario(key);
        RefreshPreview();
        ExecuteRuleQuery();
        Status.Text = $"已定位到测试场景：{key}";
    });

    private async void LaunchScenarioClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key } btn) return;
        btn.IsEnabled = false;
        Exception? failure = null;
        try
        {
            try
            {
                await _host.LaunchTestScenarioAsync(key);
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            void FinishUi()
            {
                RefreshPreview();
                Run(ExecuteRuleQuery);
                Status.Text = failure != null ? failure.Message : $"已启动测试场景：{key}";
            }

            if (Dispatcher.CheckAccess()) FinishUi();
            else await Dispatcher.InvokeAsync(FinishUi);
        }
        finally
        {
            void RestoreButton()
            {
                var current = _host.AvailableTestScenarios.FirstOrDefault(
                    s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
                btn.IsEnabled = current?.Available ?? true;
            }

            if (Dispatcher.CheckAccess()) RestoreButton();
            else await Dispatcher.InvokeAsync(RestoreButton);
        }
    }

    private void RunRuleQuery(object sender, RoutedEventArgs e) => Run(ExecuteRuleQuery);

    public void ExecuteRuleQuery()
    {
        if (QueryLayersPanel == null) return;
        var trace = _host.QueryCurrentRuleSource(QuerySection.Text, QueryKey.Text);
        string finalVal = trace.FinalValue ?? "<未定义>";
        string locks = trace.LockedOptions is { Count: > 0 }
            ? "  ·  锁定: " + string.Join(", ", trace.LockedOptions.Select(kv => $"{kv.Key}={kv.Value}"))
            : "";
        QuerySummary.Text = $"[{trace.Section}] {trace.Key} = {finalVal}   |   模式 ID: {trace.ModeId}  ·  名称: {trace.ModeUiName}  ·  引擎 GameMode: {trace.EngineGameMode}{locks}";

        QueryLayersPanel.Children.Clear();
        foreach (var layer in trace.Layers)
        {
            string kindLabel = layer.Kind switch
            {
                RuleLayerKind.Map => "原图 Map",
                RuleLayerKind.Mode => "模式 Mode",
                RuleLayerKind.GlobalCode => "全局 GlobalCode",
                RuleLayerKind.MultiplayerGlobalCode => "联机 MultiplayerGlobalCode",
                RuleLayerKind.Options => "选项 Options",
                RuleLayerKind.DebugOverlay => "调试叠加 DebugOverlay",
                _ => layer.Kind.ToString()
            };
            string badge = layer.Rejected ? $" [已拒绝: {layer.RejectionReason}]" :
                layer.FileMissing ? " [缺文件]" : layer.Skipped ? " [跳过]" : layer.DefinesKey ? " [写入]" : "";
            string before = layer.ValueBefore ?? "<未定义>";
            string after = layer.ValueAfter ?? "<未定义>";
            var row = new TextBlock
            {
                FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                FontSize = 14,
                Margin = new Thickness(0, 3, 0, 3),
                Foreground = (layer.FileMissing || layer.Rejected) ? Brushes.Salmon :
                             layer.DefinesKey ? Brushes.Khaki : Brushes.LightSteelBlue,
                Text = $"{kindLabel,-26} | {layer.Source}{badge} | {before} -> {after}"
            };
            QueryLayersPanel.Children.Add(row);
        }
    }

    private void Copy(object sender, RoutedEventArgs e) => Run(() =>
    {
        RefreshPreview();
        if (!_previewValid) return;
        Clipboard.SetText(Preview.Text);
        Status.Text = "已将当前预览复制到剪贴板。";
    });

    private void Export(object sender, RoutedEventArgs e) => Run(() =>
    {
        RefreshPreview();
        if (!_previewValid)
        {
            Status.Text = "当前预览无效，无法导出。";
            return;
        }
        bool isMap = PreviewSpawnMapRadio.IsChecked == true;
        byte[] mapSnapshot = _lastSpawnMapBytes;
        string textSnapshot = Preview.Text;
        var dialog = new SaveFileDialog
        {
            FileName = isMap ? "spawnmap.ini" : "spawn.ini",
            Filter = "INI 配置文件 (*.ini)|*.ini|文本文件 (*.txt)|*.txt"
        };
        if (dialog.ShowDialog(this) != true) return;
        if (isMap) File.WriteAllBytes(dialog.FileName, mapSnapshot);
        else File.WriteAllText(dialog.FileName, textSnapshot);
        Status.Text = $"已导出 {Path.GetFileName(dialog.FileName)}。";
    });

    private void LoadSave(object sender, RoutedEventArgs e) => Run(() =>
    {
        var dialog = new OpenFileDialog { Filter = "游戏存档 (*.sav)|*.sav" };
        if (dialog.ShowDialog(this) == true) _host.LoadExternalSaveFile(dialog.FileName);
    });

    private async void ToggleOfficial(object sender, RoutedEventArgs e)
    {
        Official.IsEnabled = false;
        try { await _host.SetOfficialYrChannelsEnabledAsync(Official.IsChecked == true); }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { Official.IsEnabled = true; }
    }

    private void Demo(object sender, RoutedEventArgs e) => Run(_host.InjectOfflineDemoRooms);

    private void ToggleWireframe(object sender, RoutedEventArgs e) =>
        _host.ShowPolygonWireframes = Wireframe.IsChecked == true;

    private void Traffic(bool outbound, string line) => Dispatcher.InvokeAsync(() =>
    {
        if (Log.Text.Length > 100000) Log.Text = Log.Text[^50000..];
        Log.AppendText((outbound ? "OUT  " : "IN   ") + line + Environment.NewLine);
        Log.ScrollToEnd();
    });
}
