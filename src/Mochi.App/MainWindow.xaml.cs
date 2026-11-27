using System.ComponentModel;
using System.Windows;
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
