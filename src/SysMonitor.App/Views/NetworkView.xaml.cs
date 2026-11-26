using System.Windows.Controls;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Views;

public partial class NetworkView : UserControl
{
    public NetworkView(NetworkViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

