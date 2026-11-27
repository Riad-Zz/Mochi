using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class UsageView : UserControl
{
    public UsageView(UsageViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

