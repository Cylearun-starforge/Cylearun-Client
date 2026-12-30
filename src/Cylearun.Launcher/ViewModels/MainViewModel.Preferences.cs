using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Cylearun.Launcher.Infrastructure;

namespace Cylearun.Launcher.ViewModels;

[System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
public sealed class HotkeyRowViewModel : ObservableObject
{
    public HotkeyBindingItem Model { get; }

    public HotkeyRowViewModel(HotkeyBindingItem model)
    {
        Model = model;
    }

    public string IniName => Model.IniName;
    public string UIName => Model.UIName;
    public string Category => Model.Category;
    public string Description => Model.Description;
    public string CurrentDisplay => Model.CurrentHotkey.DisplayText;
    public string DefaultDisplay => Model.DefaultHotkey.DisplayText;
    public bool IsModified => Model.IsModifiedFromDefault;

    public void NotifyUpdated()
    {
        OnPropertyChanged(nameof(CurrentDisplay));
        OnPropertyChanged(nameof(IsModified));
    }
}

public sealed partial class MainViewModel
{
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private readonly RendererService _rendererService = new();
    private readonly KeyboardBindingsService _keyboardService = new();
    private YrGameLauncherService.ModProfileDefaults _modDefaults = YrGameLauncherService.ModProfileDefaults.Default;
    private KeyboardBindingsSession? _hotkeySession;
    private readonly List<HotkeyRowViewModel> _allHotkeyRows = new();
    private bool _settingsPreferencesInitialized;
    private string? _loadedSettingsGameDirectory;
    private bool _hotkeysDirty;
    private string _settingsSubTab = "General";
    private RendererOption? _selectedRendererOption;
    private string? _selectedHotkeyCategory;
    private string _hotkeySearchText = string.Empty;
    private HotkeyRowViewModel? _selectedHotkeyItem;
    private bool _isRecordingHotkey;
    private HotkeyChord _pendingConflictChord = HotkeyChord.None;
    private bool _canReplaceHotkeyConflict;
    private string _hotkeyConflictWarning = string.Empty;
    private string _mapEditorStatusHint = "尚未检测到地图编辑器配置。";
    private bool _isMapEditorAvailable;

    public RendererOsVersion? RendererOsOverride { get; set; }

    public sealed record Resolution(int Width, int Height)
    {
        public override string ToString() => $"{Width} × {Height}";
    }

    private Resolution[] CreateResolutions() => new Resolution[]
    {
        new(1920, 1080), new(2560, 1440), new(3840, 2160), new(1600, 900),
        new(1366, 768), new(1280, 720), new(GetSystemMetrics(0), GetSystemMetrics(1)), SelectedResolution
    }.Distinct().ToArray();

    public IReadOnlyList<Resolution> ResolutionPresets { get; }

    public Resolution SelectedResolution
    {
        get => new(Settings.ScreenWidth, Settings.ScreenHeight);
        set
        {
            if (value == null || value == SelectedResolution) return;
            Settings.ScreenWidth = value.Width;
            Settings.ScreenHeight = value.Height;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public IReadOnlyList<ChoiceOption<int>> DetailLevelOptions { get; } = new ChoiceOption<int>[]
    {
        new(0, "低 · 高帧率优先 (0)"),
        new(1, "中 · 均衡画质 (1)"),
        new(2, "高 · 完整特效 (2)")
    };

    public IReadOnlyList<ChoiceOption<int>> ScrollRateOptions { get; } = new ChoiceOption<int>[]
    {
        new(2, "慢速 (2)"), new(4, "适中 (4)"), new(5, "快速 (5)"), new(6, "极速 (6)")
    };

    public IReadOnlyList<ChoiceOption<int>> UiScaleOptions { get; } = new ChoiceOption<int>[]
    {
        new(100, "100% 标准"), new(115, "115% 适中放大"), new(130, "130% 大字清晰")
    };

    public string SettingsSubTab
    {
        get => _settingsSubTab;
        set
        {
            string normalized = string.Equals(value, "Hotkeys", StringComparison.OrdinalIgnoreCase)
                ? "Hotkeys"
                : "General";
            if (!SetProperty(ref _settingsSubTab, normalized)) return;
            if (normalized != "Hotkeys") CancelHotkeyRecording();
        }
    }

    public ObservableCollection<RendererOption> AvailableRenderers { get; } = new();

    /// <summary>
    /// Staged UI selection for the renderer dropdown. Settings.Renderer is committed only after
    /// SaveAndCloseSettings succeeds so a failed installation leaves the last working renderer intact.
    /// </summary>
    public RendererOption? SelectedRendererOption
    {
        get => _selectedRendererOption;
        set => SetProperty(ref _selectedRendererOption, value);
    }

    public int SelectedDetailLevel
    {
        get => Math.Clamp(Settings.DetailLevel ?? _modDefaults.DetailLevel, 0, 2);
        set
        {
            int clamped = Math.Clamp(value, 0, 2);
            if (Settings.DetailLevel.HasValue && Settings.DetailLevel.Value == clamped) return;
            Settings.DetailLevel = clamped;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool BorderlessWindowed
    {
        get => Settings.BorderlessWindowed;
        set
        {
            if (value == Settings.BorderlessWindowed) return;
            Settings.BorderlessWindowed = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool BackBufferInVram
    {
        get => Settings.BackBufferInVram;
        set
        {
            if (value == Settings.BackBufferInVram) return;
            Settings.BackBufferInVram = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public int MusicVolumePercent
    {
        get => Settings.MusicVolumePercent;
        set
        {
            if (value == Settings.MusicVolumePercent) return;
            Settings.MusicVolumePercent = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public int SoundVolumePercent
    {
        get => Settings.SoundVolumePercent;
        set
        {
            if (value == Settings.SoundVolumePercent) return;
            Settings.SoundVolumePercent = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public int VoiceVolumePercent
    {
        get => Math.Clamp(Settings.VoiceVolumePercent ?? _modDefaults.VoiceVolumePercent ?? Settings.SoundVolumePercent, 0, 100);
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            if (Settings.VoiceVolumePercent.HasValue && Settings.VoiceVolumePercent.Value == clamped) return;
            Settings.VoiceVolumePercent = clamped;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool InGameMusic
    {
        get => Settings.InGameMusic ?? _modDefaults.InGameMusic;
        set
        {
            if (Settings.InGameMusic.HasValue && Settings.InGameMusic.Value == value) return;
            Settings.InGameMusic = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool IsScoreRepeat
    {
        get => Settings.IsScoreRepeat ?? _modDefaults.IsScoreRepeat;
        set
        {
            if (Settings.IsScoreRepeat.HasValue && Settings.IsScoreRepeat.Value == value) return;
            Settings.IsScoreRepeat = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool IsScoreShuffle
    {
        get => Settings.IsScoreShuffle ?? _modDefaults.IsScoreShuffle;
        set
        {
            if (Settings.IsScoreShuffle.HasValue && Settings.IsScoreShuffle.Value == value) return;
            Settings.IsScoreShuffle = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public int SelectedScrollRate
    {
        get => Settings.ScrollRate;
        set
        {
            if (value == Settings.ScrollRate) return;
            Settings.ScrollRate = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool UnitActionLines
    {
        get => Settings.UnitActionLines;
        set
        {
            if (value == Settings.UnitActionLines) return;
            Settings.UnitActionLines = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool ToolTips
    {
        get => Settings.ToolTips ?? _modDefaults.ToolTips;
        set
        {
            if (Settings.ToolTips.HasValue && Settings.ToolTips.Value == value) return;
            Settings.ToolTips = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool SidebarCameoText
    {
        get => Settings.SidebarCameoText ?? _modDefaults.SidebarCameoText;
        set
        {
            if (Settings.SidebarCameoText.HasValue && Settings.SidebarCameoText.Value == value) return;
            Settings.SidebarCameoText = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public bool ShowDesignatorRange
    {
        get => Settings.ShowDesignatorRange ?? _modDefaults.ShowDesignatorRange;
        set
        {
            if (Settings.ShowDesignatorRange.HasValue && Settings.ShowDesignatorRange.Value == value) return;
            Settings.ShowDesignatorRange = value;
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public int SelectedUiScale
    {
        get => Settings.UiScalePercent;
        set
        {
            if (value == Settings.UiScalePercent) return;
            Settings.UiScalePercent = value;
            if (Application.Current != null)
                FontScaleService.ApplyScale(Application.Current.Resources, value);
            OnPropertyChanged();
            SaveSettings();
        }
    }

    public string MapEditorStatusHint
    {
        get => _mapEditorStatusHint;
        private set => SetProperty(ref _mapEditorStatusHint, value);
    }

    public bool IsMapEditorAvailable
    {
        get => _isMapEditorAvailable;
        private set => SetProperty(ref _isMapEditorAvailable, value);
    }

    // Hotkey bindings state
    public ObservableCollection<string> HotkeyCategories { get; } = new();
    public ObservableCollection<HotkeyRowViewModel> FilteredHotkeys { get; } = new();

    public string? SelectedHotkeyCategory
    {
        get => _selectedHotkeyCategory;
        set
        {
            if (!SetProperty(ref _selectedHotkeyCategory, value)) return;
            ApplyHotkeyFilter();
        }
    }

    public string HotkeySearchText
    {
        get => _hotkeySearchText;
        set
        {
            if (!SetProperty(ref _hotkeySearchText, value)) return;
            ApplyHotkeyFilter();
        }
    }

    public HotkeyRowViewModel? SelectedHotkeyItem
    {
        get => _selectedHotkeyItem;
        set
        {
            if (!SetProperty(ref _selectedHotkeyItem, value)) return;
            CancelHotkeyRecording();
            OnPropertyChanged(nameof(HasSelectedHotkey));
            OnPropertyChanged(nameof(HotkeyRecorderPrompt));
            RaiseHotkeyCommandsCanExecute();
        }
    }

    public bool HasSelectedHotkey => SelectedHotkeyItem != null;

    public bool IsRecordingHotkey
    {
        get => _isRecordingHotkey;
        private set
        {
            if (!SetProperty(ref _isRecordingHotkey, value)) return;
            OnPropertyChanged(nameof(RecordButtonLabel));
            OnPropertyChanged(nameof(HotkeyRecorderPrompt));
            RaiseHotkeyCommandsCanExecute();
        }
    }

    public string RecordButtonLabel => IsRecordingHotkey ? "取消录制" : "录制按键";

    public string HotkeyConflictWarning
    {
        get => _hotkeyConflictWarning;
        private set
        {
            if (!SetProperty(ref _hotkeyConflictWarning, value)) return;
            OnPropertyChanged(nameof(HasHotkeyConflict));
            OnPropertyChanged(nameof(CanConfirmHotkeyConflict));
            OnPropertyChanged(nameof(HotkeyRecorderPrompt));
            RaiseHotkeyCommandsCanExecute();
        }
    }

    public bool HasHotkeyConflict => !string.IsNullOrEmpty(HotkeyConflictWarning);

    public bool CanConfirmHotkeyConflict =>
        SelectedHotkeyItem != null && !_pendingConflictChord.IsEmpty && _canReplaceHotkeyConflict && HasHotkeyConflict;

    public string HotkeyRecorderPrompt =>
        HasHotkeyConflict ? $"待处理按键：{_pendingConflictChord.DisplayText}"
        : IsRecordingHotkey ? "正在监听键盘：请按下新快捷键（支持 Shift / Ctrl / Alt 组合）..."
        : SelectedHotkeyItem != null ? $"当前快捷键：{SelectedHotkeyItem.CurrentDisplay}  （默认：{SelectedHotkeyItem.DefaultDisplay}）"
        : "请在左侧列表中选择需要修改的战术指令";

    public ICommand? SelectSettingsTabCommand { get; private set; }
    public ICommand? SaveAndCloseSettingsCommand { get; private set; }
    public ICommand? LaunchMapEditorCommand { get; private set; }
    public ICommand? ToggleRecordHotkeyCommand { get; private set; }
    public ICommand? CancelRecordingHotkeyCommand { get; private set; }
    public ICommand? ConfirmConflictHotkeyCommand { get; private set; }
    public ICommand? ClearSelectedHotkeyCommand { get; private set; }
    public ICommand? ResetSelectedHotkeyCommand { get; private set; }
    public ICommand? ResetAllHotkeysCommand { get; private set; }
    public ICommand? SaveHotkeysCommand { get; private set; }

    private sealed class ImmediateCommand : ICommand
    {
        private readonly Action _execute;
        private readonly Func<bool>? _canExecute;

        public ImmediateCommand(Action execute, Func<bool>? canExecute = null)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => _canExecute == null || _canExecute();
        public void Execute(object? parameter) => _execute();
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    private ImmediateCommand? _toggleRecordCmd;
    private ImmediateCommand? _confirmConflictCmd;
    private ImmediateCommand? _clearHotkeyCmd;
    private ImmediateCommand? _resetSelectedCmd;

    private void RaiseHotkeyCommandsCanExecute()
    {
        _toggleRecordCmd?.RaiseCanExecuteChanged();
        _confirmConflictCmd?.RaiseCanExecuteChanged();
        _clearHotkeyCmd?.RaiseCanExecuteChanged();
        _resetSelectedCmd?.RaiseCanExecuteChanged();
        CommandManager.InvalidateRequerySuggested();
    }

    private void InitializeGameSettingsPreferences()
    {
        SelectSettingsTabCommand = new RelayCommand(p => SettingsSubTab = p?.ToString() ?? "General");
        SaveAndCloseSettingsCommand = new RelayCommand(SaveAndCloseSettings);
        LaunchMapEditorCommand = new RelayCommand(LaunchMapEditor);
        ToggleRecordHotkeyCommand = _toggleRecordCmd = new ImmediateCommand(ToggleRecordHotkey, () => SelectedHotkeyItem != null);
        CancelRecordingHotkeyCommand = new RelayCommand(CancelHotkeyRecording);
        ConfirmConflictHotkeyCommand = _confirmConflictCmd = new ImmediateCommand(ConfirmConflictHotkey, () => CanConfirmHotkeyConflict);
        ClearSelectedHotkeyCommand = _clearHotkeyCmd = new ImmediateCommand(ClearSelectedHotkey, () => SelectedHotkeyItem != null);
        ResetSelectedHotkeyCommand = _resetSelectedCmd = new ImmediateCommand(ResetSelectedHotkey,
            () => SelectedHotkeyItem is { IsModified: true });
        ResetAllHotkeysCommand = new RelayCommand(ResetAllHotkeys);
        SaveHotkeysCommand = new RelayCommand(SaveHotkeysNow);

        _settingsPreferencesInitialized = true;
        RefreshGameSettingsContext();
    }

    private void SyncGameSettingsDirectoryIfChanged()
    {
        if (!_settingsPreferencesInitialized) return;
        if (!string.Equals(_loadedSettingsGameDirectory, Settings.GameDirectory, StringComparison.OrdinalIgnoreCase))
            RefreshGameSettingsContext();
    }

    public void RefreshGameSettingsContext()
    {
        string gameDir = Settings.GameDirectory;
        _loadedSettingsGameDirectory = gameDir;
        _modDefaults = YrGameLauncherService.ReadModProfileDefaults(gameDir);

        RefreshRendererCatalog(gameDir);
        RefreshMapEditorState(gameDir);
        RefreshHotkeySession(gameDir);

        foreach (string prop in new[]
                 {
                     nameof(SelectedDetailLevel),
                     nameof(VoiceVolumePercent),
                     nameof(InGameMusic),
                     nameof(IsScoreRepeat),
                     nameof(IsScoreShuffle),
                     nameof(ToolTips),
                     nameof(SidebarCameoText),
                     nameof(ShowDesignatorRange)
                 })
        {
            OnPropertyChanged(prop);
        }
    }

    private void RefreshRendererCatalog(string gameDir)
    {
        AvailableRenderers.Clear();
        if (RendererService.HasRenderersIni(gameDir))
        {
            try
            {
                bool hasExplicitSetting = !string.IsNullOrWhiteSpace(Settings.Renderer) &&
                                          (!string.Equals(Settings.Renderer, "CNC-DDraw", StringComparison.Ordinal) ||
                                           string.IsNullOrWhiteSpace(_modDefaults.CompatibilityRenderer));
                string? preferred = hasExplicitSetting ? Settings.Renderer : null;
                var catalog = _rendererService.LoadCatalog(gameDir, preferred, RendererOsOverride);
                foreach (var opt in catalog.AllowedRenderers)
                    AvailableRenderers.Add(opt);

                _selectedRendererOption = catalog.SelectedRenderer;
                OnPropertyChanged(nameof(SelectedRendererOption));

                if (!File.Exists(_settingsService.SettingsFilePath) &&
                    _rendererService.TryReadWrapperWindowedState(gameDir, catalog.SelectedRenderer) is { } winState)
                {
                    Settings.WindowedMode = winState.WindowedMode;
                    Settings.BorderlessWindowed = winState.BorderlessWindowed;
                    OnPropertyChanged(nameof(WindowedMode));
                    OnPropertyChanged(nameof(BorderlessWindowed));
                }
                return;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                // Fall back to static options below if Renderers.ini is malformed or unsafe.
            }
        }

        var fallbacks = new[]
        {
            MakeFallbackRenderer("Default", "Default"),
            MakeFallbackRenderer("CNC-DDRAW", "CnC-DDRAW"),
            MakeFallbackRenderer("TS_DDRAW", "TS-DDraw OpenGL"),
            MakeFallbackRenderer("TS_DDRAW-GDI", "TS-DDraw GDI"),
            MakeFallbackRenderer("DDrawCompat", "DDrawCompat"),
            MakeFallbackRenderer("DxWnd", "DxWnd"),
            MakeFallbackRenderer("Reshade", "Reshade")
        };
        foreach (var opt in fallbacks) AvailableRenderers.Add(opt);
        _selectedRendererOption = fallbacks.FirstOrDefault(r =>
            r.InternalName.Equals(Settings.Renderer, StringComparison.OrdinalIgnoreCase)) ?? fallbacks[1];
        OnPropertyChanged(nameof(SelectedRendererOption));
    }

    private static RendererOption MakeFallbackRenderer(string id, string uiName) =>
        new(id, uiName, "", "", "", Array.Empty<string>(), "", "", "", false, false, true, true,
            Array.Empty<RendererOsVersion>());

    private void RefreshMapEditorState(string gameDir)
    {
        try
        {
            var inspection = new MapEditorLauncherService().Inspect(gameDir);
            IsMapEditorAvailable = inspection.IsConfigured && inspection.ExecutableExists;
            MapEditorStatusHint = inspection.StatusMessage;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            IsMapEditorAvailable = false;
            MapEditorStatusHint = ex.Message;
        }
    }

    private void RefreshHotkeySession(string gameDir)
    {
        CancelHotkeyRecording();
        _hotkeysDirty = false;
        try
        {
            _hotkeySession = !string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir)
                ? _keyboardService.Load(gameDir)
                : _keyboardService.CreatePreviewSession();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            _hotkeySession = _keyboardService.CreatePreviewSession();
            StatusMessage = ex.Message;
        }

        _allHotkeyRows.Clear();
        foreach (var item in _hotkeySession.Bindings)
            _allHotkeyRows.Add(new HotkeyRowViewModel(item));

        string? previousCategory = _selectedHotkeyCategory;
        HotkeyCategories.Clear();
        foreach (string cat in _hotkeySession.Categories)
            HotkeyCategories.Add(cat);

        _selectedHotkeyCategory = previousCategory != null && HotkeyCategories.Contains(previousCategory)
            ? previousCategory
            : HotkeyCategories.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedHotkeyCategory));
        ApplyHotkeyFilter();
    }

    private void ApplyHotkeyFilter()
    {
        string? prevIni = _selectedHotkeyItem?.IniName;
        string query = _hotkeySearchText.Trim();
        FilteredHotkeys.Clear();

        foreach (var row in _allHotkeyRows)
        {
            if (!string.IsNullOrEmpty(_selectedHotkeyCategory) &&
                !string.Equals(row.Category, _selectedHotkeyCategory, StringComparison.Ordinal))
            {
                continue;
            }

            if (query.Length > 0 &&
                !row.UIName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.IniName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !row.CurrentDisplay.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredHotkeys.Add(row);
        }

        SelectedHotkeyItem = FilteredHotkeys.FirstOrDefault(r => r.IniName == prevIni)
                             ?? FilteredHotkeys.FirstOrDefault();
    }

    private void ToggleRecordHotkey()
    {
        if (SelectedHotkeyItem == null) return;
        _pendingConflictChord = HotkeyChord.None;
        _canReplaceHotkeyConflict = false;
        HotkeyConflictWarning = string.Empty;
        IsRecordingHotkey = !IsRecordingHotkey;
    }

    public void CancelHotkeyRecording()
    {
        _pendingConflictChord = HotkeyChord.None;
        _canReplaceHotkeyConflict = false;
        HotkeyConflictWarning = string.Empty;
        IsRecordingHotkey = false;
    }

    public bool RecordHotkeyChord(HotkeyChord chord)
    {
        if (_hotkeySession == null || SelectedHotkeyItem == null || chord.IsEmpty)
            return false;

        var outcome = _hotkeySession.TryAssign(SelectedHotkeyItem.IniName, chord, replaceConflicts: false);
        if (outcome.Assigned)
        {
            _hotkeysDirty = true;
            _pendingConflictChord = HotkeyChord.None;
            _canReplaceHotkeyConflict = false;
            HotkeyConflictWarning = string.Empty;
            IsRecordingHotkey = false;
            NotifyAllHotkeyRowsUpdated();
            return true;
        }

        _pendingConflictChord = chord;
        _canReplaceHotkeyConflict = outcome.CanReplace;
        IsRecordingHotkey = false;
        HotkeyConflictWarning = outcome.WarningMessage;
        return false;
    }

    private void ConfirmConflictHotkey()
    {
        if (_hotkeySession == null || SelectedHotkeyItem == null || _pendingConflictChord.IsEmpty || !_canReplaceHotkeyConflict)
            return;

        var outcome = _hotkeySession.TryAssign(SelectedHotkeyItem.IniName, _pendingConflictChord, replaceConflicts: true);
        if (!outcome.Assigned)
        {
            _canReplaceHotkeyConflict = outcome.CanReplace;
            HotkeyConflictWarning = outcome.WarningMessage;
            return;
        }

        _hotkeysDirty = true;
        _pendingConflictChord = HotkeyChord.None;
        _canReplaceHotkeyConflict = false;
        HotkeyConflictWarning = string.Empty;
        IsRecordingHotkey = false;
        NotifyAllHotkeyRowsUpdated();
    }

    private void ClearSelectedHotkey()
    {
        if (_hotkeySession == null || SelectedHotkeyItem == null) return;
        CancelHotkeyRecording();
        _hotkeySession.Unbind(SelectedHotkeyItem.IniName);
        _hotkeysDirty = true;
        NotifyAllHotkeyRowsUpdated();
    }

    private void ResetSelectedHotkey()
    {
        if (_hotkeySession == null || SelectedHotkeyItem == null) return;
        CancelHotkeyRecording();
        _hotkeySession.ResetCommand(SelectedHotkeyItem.IniName);
        _hotkeysDirty = true;
        NotifyAllHotkeyRowsUpdated();
    }

    private void ResetAllHotkeys()
    {
        if (_hotkeySession == null) return;
        CancelHotkeyRecording();
        _hotkeySession.ResetAllToDefaults();
        _hotkeysDirty = true;
        NotifyAllHotkeyRowsUpdated();
        StatusMessage = "已恢复所有快捷键为默认值（点击保存后写入 KeyboardMD.ini）。";
    }

    private void NotifyAllHotkeyRowsUpdated()
    {
        foreach (var row in _allHotkeyRows)
            row.NotifyUpdated();
        OnPropertyChanged(nameof(HotkeyRecorderPrompt));
        RaiseHotkeyCommandsCanExecute();
    }

    private void SaveHotkeysNow()
    {
        if (_hotkeySession == null) return;
        try
        {
            if (_hotkeySession.HasBackingFile)
            {
                _hotkeySession.Save();
                _hotkeysDirty = false;
                StatusMessage = "快捷键已写入 KeyboardMD.ini。";
            }
            else
            {
                StatusMessage = "当前未关联游戏目录，快捷键仅在预览会话中更新。";
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            StatusMessage = $"保存 KeyboardMD.ini 失败：{ex.Message}";
        }
    }

    private void LaunchMapEditor()
    {
        try
        {
            var launched = new MapEditorLauncherService().Launch(Settings.GameDirectory);
            using (launched.Process)
            {
                RefreshMapEditorState(Settings.GameDirectory);
                StatusMessage = $"已更新 {launched.Inspection.RelativeFsIniPath} 并启动地图编辑器。";
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException
                                       or UnauthorizedAccessException or ArgumentException
                                       or System.ComponentModel.Win32Exception)
        {
            StatusMessage = ex.Message;
        }
    }

    public void SaveAndCloseSettings()
    {
        CancelHotkeyRecording();
        string previousRenderer = Settings.Renderer;
        string requestedRenderer = SelectedRendererOption?.InternalName ?? previousRenderer;

        Settings.DetailLevel = SelectedDetailLevel;
        Settings.VoiceVolumePercent = VoiceVolumePercent;
        Settings.InGameMusic = InGameMusic;
        Settings.IsScoreRepeat = IsScoreRepeat;
        Settings.IsScoreShuffle = IsScoreShuffle;
        Settings.ToolTips = ToolTips;
        Settings.SidebarCameoText = SidebarCameoText;
        Settings.ShowDesignatorRange = ShowDesignatorRange;

        if (!string.IsNullOrWhiteSpace(Settings.GameDirectory) && Directory.Exists(Settings.GameDirectory))
        {
            try
            {
                string committedRenderer = previousRenderer;
                if (Settings.SyncVideoSettingsToRa2MdIni)
                {
                    if (RendererService.HasRenderersIni(Settings.GameDirectory))
                    {
                        var applied = _rendererService.ApplyRenderer(
                            Settings.GameDirectory,
                            requestedRenderer,
                            Settings.WindowedMode,
                            Settings.BorderlessWindowed,
                            Settings.ScreenWidth,
                            Settings.ScreenHeight,
                            RendererOsOverride);
                        committedRenderer = applied.InternalName;
                    }
                    else
                    {
                        committedRenderer = requestedRenderer;
                    }

                    Settings.Renderer = committedRenderer;
                    YrGameLauncherService.UpdateGameSettings(Settings.GameDirectory, Settings, isCylearun: true);
                }
                else
                {
                    committedRenderer = requestedRenderer;
                }

                if (_hotkeysDirty && _hotkeySession is { HasBackingFile: true })
                {
                    _hotkeySession.Save();
                    _hotkeysDirty = false;
                }

                Settings.Renderer = committedRenderer;
                OnPropertyChanged(nameof(Renderer));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException
                                           or UnauthorizedAccessException or ArgumentException)
            {
                // Keep Settings.Renderer and settings.toml pointing to the last working renderer!
                Settings.Renderer = previousRenderer;
                StatusMessage = $"保存游戏配置失败：{ex.Message}";
                return;
            }
        }
        else
        {
            Settings.Renderer = requestedRenderer;
            OnPropertyChanged(nameof(Renderer));
        }

        SaveSettings();
        CloseAllOverlays();
    }
}
