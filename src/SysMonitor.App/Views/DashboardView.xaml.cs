using System.Windows.Controls;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Views;

public partial class DashboardView : UserControl
{
    public DashboardView(DashboardViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

