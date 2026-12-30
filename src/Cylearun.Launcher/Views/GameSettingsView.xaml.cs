using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Cylearun.Core.Services;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class GameSettingsView : UserControl
{
    private static readonly HashSet<Key> ModifierOnlyKeys = new()
    {
        Key.LeftShift, Key.RightShift,
        Key.LeftCtrl, Key.RightCtrl,
        Key.LeftAlt, Key.RightAlt,
        Key.LWin, Key.RWin,
        Key.System
    };

    public GameSettingsView()
    {
        InitializeComponent();
    }

    private void OnExportSupportLog(object sender, RoutedEventArgs e) => SupportNotice.ShowReport(this);

    private void OnRecordButtonClick(object sender, RoutedEventArgs e) => RecorderSurface.Focus();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel { IsRecordingHotkey: true } vm)
            return;

        Key actualKey = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key
        };

        e.Handled = true;
        if (actualKey == Key.None || ModifierOnlyKeys.Contains(actualKey))
            return;

        int vk = KeyInterop.VirtualKeyFromKey(actualKey);
        if (vk <= 0)
            return;

        var mods = ToHotkeyModifiers(Keyboard.Modifiers);
        vm.RecordHotkeyChord(new HotkeyChord(vk, mods));
    }

    public static HotkeyModifiers ToHotkeyModifiers(ModifierKeys wpfModifiers)
    {
        var result = HotkeyModifiers.None;
        if ((wpfModifiers & ModifierKeys.Shift) != 0) result |= HotkeyModifiers.Shift;
        if ((wpfModifiers & ModifierKeys.Control) != 0) result |= HotkeyModifiers.Ctrl;
        if ((wpfModifiers & ModifierKeys.Alt) != 0) result |= HotkeyModifiers.Alt;
        return result;
    }
}
