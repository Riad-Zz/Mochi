using System.Windows.Controls;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Views;

public partial class ProcessesView : UserControl
{
    public ProcessesView(ProcessesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

