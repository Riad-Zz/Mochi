using System.Windows.Controls;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Views;

public partial class UtilitiesView : UserControl
{
    public UtilitiesView(UtilitiesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

