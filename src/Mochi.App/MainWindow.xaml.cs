using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Mochi.App.Services;
using Mochi.App.ViewModels;
using Wpf.Ui.Controls;

namespace Mochi.App;

public partial class MainWindow : FluentWindow
{
    private readonly ITrayMonitorService _trayService;
    private readonly IMiniMonitorController _miniMonitorController;
    private readonly UtilitiesViewModel _utilitiesViewModel;
    private bool _allowClose;

    public MainWindow(
        MainWindowViewModel viewModel,
        ITrayMonitorService trayService,
        IMiniMonitorController miniMonitorController,
        UtilitiesViewModel utilitiesViewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        _trayService = trayService;
        _miniMonitorController = miniMonitorController;
        _utilitiesViewModel = utilitiesViewModel;

        Loaded += OnWindowLoaded;
    }

    public void AllowExit()
    {
        _allowClose = true;
        _trayService.Dispose();
        _miniMonitorController.Dispose();
    }

    private void OnSidebarHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
            return;

        // Avoid starting window drag if the user clicked the collapse button.
        if (System.Windows.Media.VisualTreeHelper.HitTest(this, e.GetPosition(this))?.VisualHit is DependencyObject hit)
        {
            var curr = hit;
            while (curr is not null)
            {
                if (curr is System.Windows.Controls.Primitives.ButtonBase)
                    return;
                curr = System.Windows.Media.VisualTreeHelper.GetParent(curr);
            }
        }

        DragMove();
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        await _trayService.InitializeAsync(this);
        await _miniMonitorController.InitializeAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose && _utilitiesViewModel.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        AllowExit();
        base.OnClosing(e);
    }
}
