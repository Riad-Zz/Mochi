using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class GpuView : UserControl
{
    public GpuView(GpuViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

