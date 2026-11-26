using System.Windows.Controls;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Views;

public partial class BatteryView : UserControl
{
    public BatteryView(BatteryViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

