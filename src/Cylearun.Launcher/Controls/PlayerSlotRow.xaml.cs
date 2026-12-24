using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Cylearun.Launcher.Controls;

public partial class PlayerSlotRow : UserControl
{
    public PlayerSlotRow()
    {
        InitializeComponent();
    }

    private void OnBadgePressed(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnAvatarClick(object sender, RoutedEventArgs e)
    {
        // The standard ContextMenu service already handles right-click and Shift+F10.
        if (sender is not Button { IsEnabled: true, ContextMenu: { } menu } avatar) return;
        menu.PlacementTarget = avatar;
        menu.IsOpen = true;
    }
}
