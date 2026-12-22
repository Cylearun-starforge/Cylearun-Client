using System.IO;
using System.Windows;
using System.Windows.Threading;
using Cylearun.Core.Models;
using Forms = System.Windows.Forms;

namespace Cylearun.Diagnostics;

public partial class DiagnosticsWindow : Window
{
    private readonly IDiagnosticsHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(600) };

    public DiagnosticsWindow(IDiagnosticsHost host)
    {
        _host = host;
        InitializeComponent();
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
        host.RawIrcTraffic += Traffic;
        _timer.Tick += (_, _) =>
        {
            Official.IsChecked = host.OfficialYrChannelsEnabled;
            if (SpawnTab.IsSelected) Run(RefreshPreview);
        };
        _timer.Start();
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

    private void RefreshPreview()
    {
        var text = _host.GenerateCurrentSpawnIniPreview(out var command);
        CommandLine.Text = command;
        if (Preview.Text != text) Preview.Text = text;
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        using var dialog = new Forms.FolderBrowserDialog { SelectedPath = GamePath.Text };
        if (dialog.ShowDialog() == Forms.DialogResult.OK) GamePath.Text = dialog.SelectedPath;
    }

    private void Detect(object sender, RoutedEventArgs e)
    {
        if (_host.AutoDetectGameDirectory() is string path) GamePath.Text = path;
        else Status.Text = "未检测到游戏目录";
    }

    private void Apply(object sender, RoutedEventArgs e) => Run(() =>
    {
        _host.ApplyGameDirectoryOverride(GamePath.Text.Trim());
        _host.UpdateLaunchProtocol((GameLaunchMethod)Method.SelectedItem, Exe.Text, Args.Text);
        _host.Settings.SyncVideoSettingsToRa2MdIni = Sync.IsChecked == true;
        _host.SaveSettings();
        Status.Text = _host.CurrentStatusSummary;
    });

    private void Copy(object sender, RoutedEventArgs e) => Run(() =>
    {
        RefreshPreview();
        Clipboard.SetText(Preview.Text);
    });

    private void Export(object sender, RoutedEventArgs e) => Run(() =>
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "spawn.ini", Filter = "INI|*.ini" };
        if (dialog.ShowDialog(this) == true) File.WriteAllText(dialog.FileName, Preview.Text);
    });

    private void LoadSave(object sender, RoutedEventArgs e) => Run(() =>
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "游戏存档|*.sav" };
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
