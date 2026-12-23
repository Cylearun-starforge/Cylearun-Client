using System.IO;
using System.Windows;
using System.Windows.Input;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    private bool _skirmishRunning;
    private bool _previewMapsOnly;
    public IReadOnlyList<ChoiceOption<int>> SkirmishSpeeds { get; } = new ChoiceOption<int>[]
    {
        new(30, "正常 (30 FPS)"), new(60, "快速 (60 FPS)"), new(120, "不限速")
    };

    private LaunchResult PrepareSkirmish(bool preview)
    {
        if (!preview && (_previewMapsOnly || SelectedMap == null))
            throw new InvalidOperationException("未找到可用的遭遇战地图，请检查《虚幻》整合包。");

        var ini = SpawnIniBuilder.BuildSkirmishIni(SkirmishSlots.Select(s => s.Model).ToList(),
            MatchOptions, SelectedMap, randomSeed: preview ? 42 : null);
        return _launcherService.LaunchSkirmish(ini, Settings, SelectedMap?.FilePath, dryRunOnly: preview);
    }

    private async Task PlaySkirmishAsync()
    {
        if (_skirmishRunning) return;
        _skirmishRunning = true;
        var window = Application.Current.MainWindow;
        try
        {
            var started = DateTimeOffset.Now;
            var launch = PrepareSkirmish(preview: false);
            if (!launch.Launched || launch.Completion == null)
            {
                StatusMessage = "游戏未能启动，请检查《虚幻》整合包。";
                return;
            }
            if (Settings.CloseAfterLaunch)
            {
                Application.Current.Shutdown();
                return;
            }

            window.Hide();
            var outcome = await launch.Completion;
            if (outcome != SkirmishOutcome.Exited)
            {
                StatusMessage = outcome switch
                {
                    SkirmishOutcome.CrashedDuringShutdown => "对局结束后，游戏在退出时发生异常。本局未计入作战记录。",
                    SkirmishOutcome.Crashed => "游戏异常退出。已保留本局设置，可以重新开始。",
                    _ => "游戏已退出，未能确认本局结果。"
                };
                return;
            }
            StatusMessage = "已返回遭遇战，可以再次开始。";
            try
            {
                _history.Add(new MatchRecordEntry
                {
                    MapName = SelectedMap!.DisplayName, Mode = "标准对决-传统",
                    FactionName = LocalFaction(SkirmishSlots), Result = "已退出",
                    TimestampIso = started.ToString("O")
                });
                RefreshRecords();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusMessage = "已返回遭遇战，作战记录保存失败。";
            }
        }
        catch (InvalidOperationException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (FileNotFoundException)
        {
            StatusMessage = "游戏文件或所选地图缺失，请检查《虚幻》整合包。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            StatusMessage = "启动失败，请检查游戏文件是否完整、可写且未被占用。";
        }
        finally
        {
            _skirmishRunning = false;
            if (!window.IsVisible && !window.Dispatcher.HasShutdownStarted)
            {
                window.Show();
                window.Activate();
            }
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
