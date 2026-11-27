using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class UtilitiesView : UserControl
{
    public UtilitiesView(UtilitiesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

