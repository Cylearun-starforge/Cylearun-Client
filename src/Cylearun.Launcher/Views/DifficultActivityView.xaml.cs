using System.Windows;
using System.Windows.Controls;
using Cylearun.Launcher.Infrastructure;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class DifficultActivityView : UserControl
{
    public DifficultActivityView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                RaidUserCard.CardCommand = new RelayCommand(() => vm.NavigateCommand.Execute("UserProfile"));
        };
    }

    private void OnToggleBriefClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsRaidBriefOpen = !vm.IsRaidBriefOpen;
    }
}
