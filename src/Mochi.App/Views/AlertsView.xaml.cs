using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class AlertsView : UserControl
{
    public AlertsView(AlertsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

