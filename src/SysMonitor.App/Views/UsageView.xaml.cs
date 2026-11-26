using System.Windows.Controls;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Views;

public partial class UsageView : UserControl
{
    public UsageView(UsageViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

