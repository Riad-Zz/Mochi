using System.Windows.Controls;
using System.Windows.Input;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class ProcessesView : UserControl
{
    private readonly ProcessesViewModel _viewModel;

    public ProcessesView(ProcessesViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private void ProcessList_MouseEnter(object sender, MouseEventArgs e)
        => _viewModel.SetPointerOverList(true);

    private void ProcessList_MouseLeave(object sender, MouseEventArgs e)
        => _viewModel.SetPointerOverList(false);
}

