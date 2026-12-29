using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class MultiplayerLobbyView : UserControl
{
    public MultiplayerLobbyView()
    {
        InitializeComponent();
    }

    private async void SubmitIrcLogin(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.IsCnCNetConnecting) return;
        using var password = IrcPassword.SecurePassword;
        IrcPassword.Clear();
        var login = vm.SubmitIrcLoginAsync(password);
        if (vm.IsCnCNetConnecting) IrcCancel.Focus();
        await login;
        if (vm.IsIrcLoginOpen) IrcPassword.Focus();
    }

    private void CancelIrcLogin(object sender, RoutedEventArgs e)
    {
        IrcPassword.Clear();
        if (DataContext is MainViewModel vm) vm.CancelIrcLogin();
    }

    private void IrcPasswordVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var input = (PasswordBox)sender;
        if (input.IsVisible) input.Focus();
        else input.Clear();
    }

    private void OnIrcLoginKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && IrcPassword.IsKeyboardFocusWithin) SubmitIrcLogin(sender, e);
        else if (e.Key == Key.Escape) CancelIrcLogin(sender, e);
        else return;
        e.Handled = true;
    }

    private void ToggleRules(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.ShowRoomRules = !vm.ShowRoomRules;
    }

    private void OnRoomMapClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { IsRoomHost: true } vm) return;
        vm.ResetMapFilter();
        vm.IsMapSelectOpen = true;
    }

    private void OnRoomIntelligenceClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel { SelectedMap: not null } vm) vm.IsSatelliteOpen = true;
    }

    private void OnToggleFriendsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.IsRecordsDrawerOpen = false;
            vm.IsFriendsDrawerOpen = !vm.IsFriendsDrawerOpen;
        }
    }

    private void OnToggleRecordsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.IsFriendsDrawerOpen = false;
            vm.IsRecordsDrawerOpen = !vm.IsRecordsDrawerOpen;
        }
    }

    private void OnRoomDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && DataContext is MainViewModel vm &&
            e.OriginalSource is DependencyObject target &&
            ItemsControl.ContainerFromElement((ListBox)sender, target) is ListBoxItem)
            vm.JoinSelectedRoomCommand.Execute(null);
    }

    private void OnChatKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not MainViewModel vm) return;
        e.Handled = true;
        var command = ((TextBox)sender).Tag as string == "Room" ? vm.SendRoomChatCommand : vm.SendLobbyChatCommand;
        if (command.CanExecute(null)) command.Execute(null);
    }

    private void OnChatScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange > 0 && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - e.ExtentHeightChange - 1
            && e.OriginalSource is ScrollViewer viewer)
            viewer.ScrollToEnd();
    }

    private void OnCloseCreateRoomClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsCreateRoomOpen = false;
    }
}
