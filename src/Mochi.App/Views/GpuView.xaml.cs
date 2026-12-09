using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class GpuView : UserControl
{
    public GpuView()
    {
        InitializeComponent();
    }

    public GpuView(GpuViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }
}
