using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class StartupView : UserControl
{
    public StartupView(UtilitiesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
