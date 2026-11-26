using System.Windows.Controls;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Views;

public partial class TimelineView : UserControl
{
    public TimelineView(TimelineViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

