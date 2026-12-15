using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class PerformanceView : UserControl
{
    public PerformanceView(PerformanceViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
