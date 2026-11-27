using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class NetworkView : UserControl
{
    public NetworkView(NetworkViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

