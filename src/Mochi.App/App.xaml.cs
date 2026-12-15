using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mochi.App.Services;
using Mochi.App.ViewModels;
using Mochi.App.Views;
using Mochi.Core.Interfaces;
using Mochi.Core.Services;
using Mochi.Infrastructure.Bash;
using Mochi.Infrastructure.Processes;
using Mochi.Infrastructure.Storage;
using Mochi.Infrastructure.Telemetry;
using Mochi.Infrastructure.Tracking;
using Mochi.Infrastructure.Utilities;

namespace Mochi.App;

public partial class App : Application
{
    private readonly IHost _host;

    public App()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash("DispatcherUnhandledException", args.Exception);
            args.Handled = true;
            MessageBox.Show(
                $"Mochi encountered an unexpected error:\n{args.Exception.Message}",
                "Mochi Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogCrash("AppDomainUnhandledException", ex);
        };

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) =>
            {
                // Storage (SQLite + Dapper)
                services.AddSingleton(new SqliteConnectionFactory());
                services.AddSingleton<SqliteSchemaInitializer>();
                services.AddSingleton<IAppMetadataService, WindowsAppMetadataService>();
                services.AddSingleton<IAlertRepository, SqliteAlertRepository>();
                services.AddSingleton<ISettingsRepository, SqliteSettingsRepository>();
                services.AddSingleton<IUsageRepository, SqliteUsageRepository>();
                services.AddSingleton<INetworkRepository, SqliteNetworkRepository>();
                services.AddSingleton<IBatteryRepository, SqliteBatteryRepository>();
                services.AddSingleton<ITimelineRepository, SqliteTimelineRepository>();
                services.AddSingleton<IHistoryRecorderService, HistoryBufferedWriter>();
                services.AddSingleton<IHistoryRetentionService, HistoryRetentionService>();
                services.AddSingleton<IDashboardLayoutService, DashboardLayoutService>();
                services.AddSingleton<IResourceInsightsService, SqliteResourceInsightsService>();

                // Telemetry, Processes, GPU, Utilities, Alerts & Bash Reporting
                services.AddSingleton<IProcessService, WindowsProcessService>();
                services.AddSingleton<IProcessMetadataService, WindowsProcessMetadataService>();
                services.AddSingleton<IToastNotificationService, DesktopToastService>();
                services.AddSingleton<IAlertEngine, AlertEvaluationEngine>();
                services.AddSingleton<ISystemMetricsProvider, WindowsSystemMetricsProvider>();
                services.AddSingleton<INetworkMonitorService, WindowsNetworkMonitorService>();
                services.AddSingleton<IBatteryMonitorService, WindowsBatteryMonitorService>();
                services.AddHostedService<HistoryEventBridgeService>();
                services.AddSingleton<IGpuMonitorService, WindowsGpuMonitorService>();
                services.AddSingleton<IStartupManagerService, WindowsStartupManagerService>();
                services.AddSingleton<ITempCleanerService, WindowsTempCleanerService>();
                services.AddSingleton<IStorageAnalyzerService, WindowsStorageAnalyzerService>();
                services.AddSingleton<IThermalSensorService, WindowsThermalSensorService>();
                services.AddSingleton<IBashReportService, BashReportService>();

                services.AddSingleton<WindowsUsageTrackerService>();
                services.AddSingleton<IUsageTrackerService>(sp => sp.GetRequiredService<WindowsUsageTrackerService>());
                services.AddHostedService(sp => sp.GetRequiredService<WindowsUsageTrackerService>());

                services.AddSingleton<TelemetryCoordinator>();
                services.AddSingleton<ITelemetryCoordinator>(sp => sp.GetRequiredService<TelemetryCoordinator>());
                services.AddHostedService(sp => sp.GetRequiredService<TelemetryCoordinator>());

                // UI Navigation, Theme, Icons, Mini Monitor, Tray & ViewModels
                services.AddSingleton<INavigationService, NavigationService>();
                services.AddSingleton<IThemeService, AppThemeService>();
                services.AddSingleton<IProcessIconProvider, ProcessIconCache>();
                services.AddSingleton<IMiniMonitorController, MiniMonitorController>();
                services.AddSingleton<ITrayMonitorService, TrayMonitorService>();
                services.AddSingleton<MainWindowViewModel>();
                services.AddSingleton<DashboardViewModel>();
                services.AddSingleton<FeaturesViewModel>();
                services.AddSingleton<ProcessesViewModel>();
                services.AddSingleton<PerformanceViewModel>();
                services.AddSingleton<NetworkViewModel>();
                services.AddSingleton<TimelineViewModel>();
                services.AddSingleton<UsageViewModel>();
                services.AddSingleton<AlertsViewModel>();
                services.AddSingleton<BatteryViewModel>();
                services.AddSingleton<GpuViewModel>();
                services.AddSingleton<ReportViewModel>();
                services.AddSingleton<UtilitiesViewModel>();
                services.AddSingleton<StorageAnalyzerViewModel>();
                services.AddSingleton<SettingsViewModel>();
                services.AddSingleton<MiniMonitorViewModel>();
                services.AddSingleton<TrayPopupViewModel>();

                // Views & Shell
                services.AddSingleton<DashboardView>();
                services.AddSingleton<FeaturesView>();
                services.AddSingleton<ProcessesView>();
                services.AddSingleton<PerformanceView>();
                services.AddSingleton<NetworkView>();
                services.AddSingleton<StoragePageView>();
                services.AddSingleton<TimelineView>();
                services.AddSingleton<UsageView>();
                services.AddSingleton<AlertsView>();
                services.AddSingleton<BatteryView>();
                services.AddSingleton<GpuView>();
                services.AddSingleton<CleanupView>();
                services.AddSingleton<StartupView>();
                services.AddSingleton<ReportView>();
                services.AddSingleton<SettingsView>();
                services.AddSingleton<UtilitiesView>();
                services.AddSingleton<MainWindow>();
            })
            .Build();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        await _host.StartAsync();

        var themeService = _host.Services.GetRequiredService<IThemeService>();
        await themeService.InitializeAsync();

        var mainWindow = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (MainWindow is MainWindow mw)
            mw.AllowExit();

        base.OnSessionEnding(e);
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (MainWindow is MainWindow mw)
            mw.AllowExit();

        await _host.StopAsync(TimeSpan.FromSeconds(2));
        _host.Dispose();

        base.OnExit(e);
    }

    private static void LogCrash(string source, Exception ex)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Mochi",
                "logs");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "crash.log");
            File.AppendAllText(file, $"[{DateTime.UtcNow:O}] {source}: {ex}\n\n");
        }
        catch
        {
            // Ignore logging errors during fatal handler.
        }
    }
}
