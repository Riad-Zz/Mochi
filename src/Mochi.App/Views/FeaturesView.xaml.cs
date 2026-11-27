using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class FeaturesView : UserControl
{
    public FeaturesView(FeaturesViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

