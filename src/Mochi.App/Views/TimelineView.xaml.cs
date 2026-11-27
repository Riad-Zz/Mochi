using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class TimelineView : UserControl
{
    public TimelineView(TimelineViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

