using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class BatteryView : UserControl
{
    public BatteryView()
    {
        InitializeComponent();
    }

    public BatteryView(BatteryViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }
}
