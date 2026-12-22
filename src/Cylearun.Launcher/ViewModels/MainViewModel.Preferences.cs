using System.Runtime.InteropServices;
using System.Windows;
using Cylearun.Core.Models;
using Cylearun.Launcher.Infrastructure;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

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

    public IReadOnlyList<ChoiceOption<int>> ScrollRateOptions { get; } = new ChoiceOption<int>[]
    {
        new(2, "慢速 (2)"), new(4, "适中 (4)"), new(5, "快速 (5)"), new(6, "极速 (6)")
    };

    public IReadOnlyList<ChoiceOption<int>> UiScaleOptions { get; } = new ChoiceOption<int>[]
    {
        new(100, "100% 标准"), new(115, "115% 适中放大"), new(130, "130% 大字清晰")
    };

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

    public int SelectedUiScale
    {
        get => Settings.UiScalePercent;
        set
        {
            if (value == Settings.UiScalePercent) return;
            Settings.UiScalePercent = value;
            FontScaleService.ApplyScale(Application.Current.Resources, value);
            OnPropertyChanged();
            SaveSettings();
        }
    }
}
