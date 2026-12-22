using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Cylearun.Launcher.Controls;

public partial class UserProfileCard : UserControl
{
    public static readonly DependencyProperty UsernameProperty =
        DependencyProperty.Register(nameof(Username), typeof(string), typeof(UserProfileCard),
            new PropertyMetadata("用户名test", (d, e) => ((UserProfileCard)d).UpdateTexts()));

    public static readonly DependencyProperty ClanProperty =
        DependencyProperty.Register(nameof(Clan), typeof(string), typeof(UserProfileCard),
            new PropertyMetadata("<无战队>", (d, e) => ((UserProfileCard)d).UpdateTexts()));

    public static readonly DependencyProperty PlayerTitleProperty =
        DependencyProperty.Register(nameof(PlayerTitle), typeof(string), typeof(UserProfileCard),
            new PropertyMetadata("<称号测试>", (d, e) => ((UserProfileCard)d).UpdateTexts()));

    public static readonly DependencyProperty ShowLogoutProperty =
        DependencyProperty.Register(nameof(ShowLogout), typeof(bool), typeof(UserProfileCard),
            new PropertyMetadata(true, (d, e) => ((UserProfileCard)d).LogoutBtn.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));

    public static readonly DependencyProperty CardCommandProperty =
        DependencyProperty.Register(nameof(CardCommand), typeof(ICommand), typeof(UserProfileCard), new PropertyMetadata(null));

    public static readonly DependencyProperty LogoutCommandProperty =
        DependencyProperty.Register(nameof(LogoutCommand), typeof(ICommand), typeof(UserProfileCard), new PropertyMetadata(null));

    public string Username { get => (string)GetValue(UsernameProperty); set => SetValue(UsernameProperty, value); }
    public string Clan { get => (string)GetValue(ClanProperty); set => SetValue(ClanProperty, value); }
    public string PlayerTitle { get => (string)GetValue(PlayerTitleProperty); set => SetValue(PlayerTitleProperty, value); }
    public bool ShowLogout { get => (bool)GetValue(ShowLogoutProperty); set => SetValue(ShowLogoutProperty, value); }
    public ICommand? CardCommand { get => (ICommand?)GetValue(CardCommandProperty); set => SetValue(CardCommandProperty, value); }
    public ICommand? LogoutCommand { get => (ICommand?)GetValue(LogoutCommandProperty); set => SetValue(LogoutCommandProperty, value); }

    public UserProfileCard()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateTexts();
    }

    private void UpdateTexts()
    {
        if (CardButton.Template?.FindName("UsernameText", CardButton) is TextBlock u)
            u.Text = Username;
        if (CardButton.Template?.FindName("ClanText", CardButton) is TextBlock c)
            c.Text = Clan;
        if (CardButton.Template?.FindName("TitleText", CardButton) is TextBlock t)
            t.Text = PlayerTitle;
    }

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        if (CardCommand?.CanExecute(null) == true)
            CardCommand.Execute(null);
    }

    private void OnLogoutClick(object sender, RoutedEventArgs e)
    {
        if (LogoutCommand?.CanExecute(null) == true)
            LogoutCommand.Execute(null);
    }
}
