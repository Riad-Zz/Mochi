using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SysMonitor.App.ViewModels;
using SysMonitor.Core.Interfaces;
using Wpf.Ui.Controls;
using Wpf.Ui.Tray.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace SysMonitor.App;

public partial class MainWindow : FluentWindow
{
    private readonly ITelemetryCoordinator _telemetry;
    private readonly UtilitiesViewModel _utilitiesViewModel;
    private NotifyIcon? _trayIcon;
    private bool _allowClose;

    public MainWindow(
        MainWindowViewModel viewModel,
        ITelemetryCoordinator telemetry,
        UtilitiesViewModel utilitiesViewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        _telemetry = telemetry;
        _utilitiesViewModel = utilitiesViewModel;

        Loaded += OnWindowLoaded;
    }

    public void AllowExit()
    {
        _allowClose = true;
        _trayIcon?.Unregister();
        _trayIcon?.Dispose();
        _trayIcon = null;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_trayIcon is not null)
            return;

        var openItem = new MenuItem { Header = "Open SysMonitor" };
        openItem.Click += (_, _) => RestoreFromTray();

        var pauseItem = new MenuItem { Header = "Pause / Resume Monitoring" };
        pauseItem.Click += (_, _) => _telemetry.SetPaused(!_telemetry.IsPaused);

        var exitItem = new MenuItem { Header = "Exit SysMonitor" };
        exitItem.Click += (_, _) =>
        {
            AllowExit();
            Application.Current.Shutdown();
        };

        var menu = new ContextMenu();
        menu.Items.Add(openItem);
        menu.Items.Add(pauseItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            TooltipText = "SysMonitor — System Monitoring Active",
            FocusOnLeftClick = true,
            MenuOnRightClick = true,
            Icon = CreateTrayIconBitmap(),
            Menu = menu
        };
        _trayIcon.LeftDoubleClick += (NotifyIcon _, RoutedEventArgs _) => RestoreFromTray();
        _trayIcon.Register();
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

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private static BitmapSource CreateTrayIconBitmap()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromRgb(0x0B, 0x0C, 0x0E)),
                null,
                new Rect(0, 0, 32, 32),
                7,
                7);

            dc.DrawEllipse(
                null,
                new Pen(new SolidColorBrush(Color.FromRgb(0xF9, 0x73, 0x16)), 4.5),
                new Point(16, 16),
                9,
                9);
        }

        var rtb = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}
