using System.Windows;
using Notification.Core;
using Notification.Wpf;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.App.Services;

/// <summary>
/// Unpackaged-safe WPF desktop toast service using Notification.Wpf with interactive Inspect/Dismiss actions.
/// </summary>
public sealed class DesktopToastService : IToastNotificationService
{
    private readonly INavigationService _navigationService;
    private readonly Lazy<NotificationManager?> _manager = new(() =>
        Application.Current is not null ? new NotificationManager(Application.Current.Dispatcher) : null);

    public DesktopToastService(INavigationService navigationService)
    {
        _navigationService = navigationService;
    }

    public void ShowResourceAlert(ActiveAlert alert)
    {
        if (Application.Current?.Dispatcher is null)
            return;

        string metricDesc = alert.RuleId switch
        {
            AlertRuleId.Cpu => $"{alert.CurrentValue:0.0}% CPU (limit {alert.ThresholdValue:0}%)",
            AlertRuleId.Memory => $"{alert.CurrentValue:0.0} GB RAM (limit {alert.ThresholdValue:0.#} GB)",
            AlertRuleId.Disk => $"{alert.CurrentValue:0.0} MB/s Disk (limit {alert.ThresholdValue:0} MB/s)",
            AlertRuleId.NetworkDownload => $"{alert.CurrentValue:0.0} Mbps Download (limit {alert.ThresholdValue:0} Mbps)",
            AlertRuleId.NetworkUpload => $"{alert.CurrentValue:0.0} Mbps Upload (limit {alert.ThresholdValue:0} Mbps)",
            _ => $"{alert.CurrentValue:0.0}"
        };

        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            bool isNet = alert.RuleId is AlertRuleId.NetworkDownload or AlertRuleId.NetworkUpload;
            var content = new NotificationContent
            {
                Title = $"SysMonitor Alert · {alert.ProcessName}",
                Message = isNet
                    ? $"{alert.ProcessName} sustained {metricDesc} for {alert.SecondsOverLimit}s."
                    : $"{alert.ProcessName} (PID {alert.Pid}) has sustained {metricDesc} for {alert.SecondsOverLimit}s.",
                Type = NotificationType.Warning,
                LeftButtonContent = isNet ? "Open Network" : "Inspect process",
                LeftButtonAction = () =>
                {
                    Application.Current.MainWindow?.Activate();
                    if (isNet)
                        _navigationService.Navigate(AppRoute.Network);
                    else
                        _navigationService.NavigateToProcess(alert.Pid, alert.ProcessStartTimeUtc);
                },
                RightButtonContent = "Dismiss",
                CloseOnClick = true
            };

            _manager.Value?.Show(content, expirationTime: TimeSpan.FromSeconds(8));
        });
    }

    public void ShowNetworkConnectivityNotice(NetworkConnectivityChangedEventArgs change)
    {
        if (Application.Current?.Dispatcher is null)
            return;

        bool connected = change.NewState == AdapterConnectivityState.Connected;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            var content = new NotificationContent
            {
                Title = connected ? "Network Connected" : "Network Disconnected",
                Message = $"{change.AdapterName} transitioned from {change.PreviousState} to {change.NewState}.",
                Type = connected ? NotificationType.Information : NotificationType.Warning,
                LeftButtonContent = "Open Network",
                LeftButtonAction = () =>
                {
                    Application.Current.MainWindow?.Activate();
                    _navigationService.Navigate(AppRoute.Network);
                },
                CloseOnClick = true
            };

            _manager.Value?.Show(content, expirationTime: TimeSpan.FromSeconds(6));
        });
    }

    public void ShowBatteryAlert(BatteryAlertEventArgs alert)
    {
        if (Application.Current?.Dispatcher is null)
            return;

        string title = alert.Kind switch
        {
            BatteryAlertKind.Critical => $"Battery Critical · {alert.ChargePercent}%",
            BatteryAlertKind.Low => $"Battery Low · {alert.ChargePercent}%",
            BatteryAlertKind.Full => $"Battery Charged · {alert.ChargePercent}%",
            _ => "Battery Status"
        };

        NotificationType kind = alert.Kind switch
        {
            BatteryAlertKind.Critical => NotificationType.Error,
            BatteryAlertKind.Low => NotificationType.Warning,
            _ => NotificationType.Success
        };

        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            var content = new NotificationContent
            {
                Title = title,
                Message = alert.Message,
                Type = kind,
                LeftButtonContent = "Open Battery",
                LeftButtonAction = () =>
                {
                    Application.Current.MainWindow?.Activate();
                    _navigationService.Navigate(AppRoute.Battery);
                },
                CloseOnClick = true
            };

            _manager.Value?.Show(content, expirationTime: TimeSpan.FromSeconds(8));
        });
    }

    public void ShowTestNotification()
    {
        if (Application.Current?.Dispatcher is null)
            return;

        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            var content = new NotificationContent
            {
                Title = "SysMonitor · Test Notification",
                Message = "Resource threshold notifications are active. Alerts notify only and never terminate processes automatically.",
                Type = NotificationType.Information,
                CloseOnClick = true
            };

            _manager.Value?.Show(content, expirationTime: TimeSpan.FromSeconds(5));
        });
    }
}

