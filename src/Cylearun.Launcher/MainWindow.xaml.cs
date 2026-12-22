using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.Settings.StartFullscreen)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void OnWindowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (WindowState != WindowState.Normal ||
            e.ChangedButton != MouseButton.Left ||
            e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        if (IsInteractiveElement(e.OriginalSource as DependencyObject))
            return;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // Ignore race if left mouse button was released before DragMove started.
        }
    }

    private static bool IsInteractiveElement(DependencyObject? source)
    {
        var current = source;
        while (current != null && current is not Window)
        {
            if (current is ButtonBase or
                TextBoxBase or
                PasswordBox or
                ComboBox or
                ComboBoxItem or
                ListBoxItem or
                ScrollBar or
                Thumb or
                Slider or
                MenuItem)
            {
                return true;
            }

            current = current is Visual or Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F12 &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (DataContext is MainViewModel vm)
                vm.ToggleDebugMode();
            e.Handled = true;
            return;
        }

        bool isAltEnter = (e.Key == Key.System && e.SystemKey == Key.Return) ||
                          ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt && e.Key == Key.Return);

        if (e.Key == Key.F11 || isAltEnter)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
    }

    public void ToggleFullscreen()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }
}
