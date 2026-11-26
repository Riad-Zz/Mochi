using System.Windows;
using SysMonitor.App.ViewModels;

namespace SysMonitor.App.Windows;

public partial class TrayPopupWindow : Window
{
    private readonly TrayPopupViewModel _viewModel;

    public TrayPopupWindow(TrayPopupViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        _viewModel.RequestClosePopup += (_, _) => Hide();
    }

    public void ShowNearTaskbar()
    {
        _viewModel.RefreshOnPopupOpen();

        // Force measure cleanly before positioning
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
            UpdateLayout();
        }

        var work = SystemParameters.WorkArea;
        double h = ActualHeight > 10 ? ActualHeight : 340;
        Left = Math.Max(work.Left + 8, work.Right - Width - 12);
        Top = Math.Max(work.Top + 8, work.Bottom - h - 12);
        Opacity = 1;
        Activate();
    }

    private void OnPopupDeactivated(object? sender, EventArgs e)
    {
        if (IsVisible)
            Hide();
    }
}

