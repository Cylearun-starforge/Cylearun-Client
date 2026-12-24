using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Cylearun.Diagnostics;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher;

public partial class App
{
    partial void AttachDiagnostics(MainWindow window, MainViewModel vm)
    {
        DiagnosticsWindow? panel = null;
        void Open()
        {
            if (panel == null)
            {
                panel = new DiagnosticsWindow(vm) { Owner = window };
                panel.Closed += (_, _) => panel = null;
                panel.Show();
            }
            else
            {
                panel.WindowState = WindowState.Normal;
                panel.Activate();
            }
        }

        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.F12) return;
            e.Handled = true;
            Open();
        };
        var logo = window.HomeViewControl.BrandLogoImage;
        logo.IsHitTestVisible = true;
        logo.Cursor = Cursors.Hand;
        logo.MouseLeftButtonDown += (_, e) => { e.Handled = true; Open(); };
        var button = new Button
        {
#if DEVELOPER
            Content = "MOD 开发者版  ·  F12", HorizontalAlignment = HorizontalAlignment.Center,
            ToolTip = "打开对局诊断，查看 spawn.ini 预览和按钮命中轮廓",
#else
            Content = "DIAGNOSTICS · F12", HorizontalAlignment = HorizontalAlignment.Right,
#endif
            Foreground = Brushes.Orange, BorderBrush = Brushes.Orange,
            BorderThickness = new Thickness(1), Background = Brushes.Black, FontSize = 15,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12), Padding = new Thickness(10, 4, 10, 4)
        };
#if DEVELOPER
        window.Title = "Cylearun · MOD 开发者版";
#endif
        button.Click += (_, _) => Open();
        Panel.SetZIndex(button, 1000);
        window.DesignStage.Children.Add(button);
    }
}
