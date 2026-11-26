using System.Windows.Controls;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Views;

public partial class AlertsView : UserControl
{
    public AlertsView(AlertsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

