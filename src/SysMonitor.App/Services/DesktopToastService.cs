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
            _ => $"{alert.CurrentValue:0.0}"
        };

        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            var content = new NotificationContent
            {
                Title = $"SysMonitor Alert · {alert.ProcessName}",
                Message = $"{alert.ProcessName} (PID {alert.Pid}) has sustained {metricDesc} for {alert.SecondsOverLimit}s.",
                Type = NotificationType.Warning,
                LeftButtonContent = "Inspect process",
                LeftButtonAction = () =>
                {
                    Application.Current.MainWindow?.Activate();
                    _navigationService.NavigateToProcess(alert.Pid, alert.ProcessStartTimeUtc);
                },
                RightButtonContent = "Dismiss",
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

