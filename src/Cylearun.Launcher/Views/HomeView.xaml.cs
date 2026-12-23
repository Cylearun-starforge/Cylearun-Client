using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Cylearun.Launcher.Infrastructure;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class HomeView : UserControl
{
    private const double SlideWidth = 992.0;
    private readonly DispatcherTimer _autoSlideTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _isMarqueeHovered;
    private MainViewModel? _vm;

    public HomeView()
    {
        InitializeComponent();
        _autoSlideTimer.Tick += (_, _) =>
        {
            if (_vm == null || _isMarqueeHovered || _vm.CurrentScreen != AppScreen.Home || _vm.IsNewsModalOpen)
                return;
            _vm.NextNewsCommand.Execute(null);
        };

        Loaded += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                if (_vm != null) _vm.PropertyChanged -= OnViewModelPropertyChanged;
                _vm = vm;
                _vm.PropertyChanged += OnViewModelPropertyChanged;

                HomeUserCard.CardCommand = new RelayCommand(() => vm.NavigateCommand.Execute("UserProfile"));
                HomeUserCard.LogoutCommand = new RelayCommand(() => vm.StatusMessage = "当前为本地指挥官档案模式，通行证系统即将开放。");
                AnimateSlideTo(vm.CurrentNewsIndex, instant: true);
                _autoSlideTimer.Start();
            }
        };

        Unloaded += (_, _) =>
        {
            _autoSlideTimer.Stop();
            if (_vm != null)
            {
                _vm.PropertyChanged -= OnViewModelPropertyChanged;
                _vm = null;
            }
        };
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CurrentNewsIndex) && _vm != null)
            AnimateSlideTo(_vm.CurrentNewsIndex, instant: false);
    }

    private void AnimateSlideTo(int index, bool instant)
    {
        double targetX = -Math.Max(0, index) * SlideWidth;
        if (instant)
        {
            MarqueeSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            MarqueeSlideTransform.X = targetX;
            return;
        }

        var anim = new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(450))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        MarqueeSlideTransform.BeginAnimation(TranslateTransform.XProperty, anim);
    }

    internal void SetSlideOffsetForVerification(double offsetX)
    {
        MarqueeSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        MarqueeSlideTransform.X = offsetX;
    }

    private void OnMarqueeMouseEnter(object sender, MouseEventArgs e) => _isMarqueeHovered = true;
    private void OnMarqueeMouseLeave(object sender, MouseEventArgs e) => _isMarqueeHovered = false;

    private void OnNewsCardClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsNewsModalOpen = true;
    }
}
