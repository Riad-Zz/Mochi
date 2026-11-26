using System.Windows.Controls;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Views;

public partial class GpuView : UserControl
{
    public GpuView(GpuViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

