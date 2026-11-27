using System.Windows;
using System.Windows.Controls;
using Mochi.App.ViewModels;
using Mochi.Core.Models;

namespace Mochi.App.Views;

/// <summary>
/// Selects the matching telemetry card DataTemplate for a DashboardCardSlotViewModel.
/// </summary>
public sealed class DashboardCardTemplateSelector : DataTemplateSelector
{
    public DataTemplate? UtilizationGraphTemplate { get; set; }
    public DataTemplate? TopProcessesTemplate { get; set; }
    public DataTemplate? CpuCardTemplate { get; set; }
    public DataTemplate? RamCardTemplate { get; set; }
    public DataTemplate? DiskCardTemplate { get; set; }
    public DataTemplate? NetworkCardTemplate { get; set; }
    public DataTemplate? BatteryCardTemplate { get; set; }
    public DataTemplate? StorageDrivesTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        if (item is not DashboardCardSlotViewModel slot)
            return base.SelectTemplate(item, container);

        return slot.CardId switch
        {
            DashboardCardIds.UtilizationGraph => UtilizationGraphTemplate,
            DashboardCardIds.TopProcesses => TopProcessesTemplate,
            DashboardCardIds.CpuCard => CpuCardTemplate,
            DashboardCardIds.RamCard => RamCardTemplate,
            DashboardCardIds.DiskCard => DiskCardTemplate,
            DashboardCardIds.NetworkCard => NetworkCardTemplate,
            DashboardCardIds.BatteryCard => BatteryCardTemplate,
            DashboardCardIds.StorageDrives => StorageDrivesTemplate,
            _ => base.SelectTemplate(item, container)
        };
    }
}

