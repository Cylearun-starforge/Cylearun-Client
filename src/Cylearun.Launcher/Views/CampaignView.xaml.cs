using System.Windows.Controls;
using Cylearun.Launcher.Infrastructure;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class CampaignView : UserControl
{
    public CampaignView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                CampaignUserCard.CardCommand = new RelayCommand(() => vm.NavigateCommand.Execute("UserProfile"));
        };
    }
}
