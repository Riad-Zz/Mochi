using System.Windows.Controls;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class ReportView : UserControl
{
    public ReportView(ReportViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}

