using System.Windows;
using System.Windows.Controls;
using Cylearun.Launcher.Infrastructure;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                HomeUserCard.CardCommand = new RelayCommand(() => vm.NavigateCommand.Execute("UserProfile"));
                HomeUserCard.LogoutCommand = new RelayCommand(() => vm.StatusMessage = "当前为离线指挥官档案，可直接点击卡片修改名称。");
            }
        };
    }

    private void OnNewsCardClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsNewsModalOpen = true;
    }
}
