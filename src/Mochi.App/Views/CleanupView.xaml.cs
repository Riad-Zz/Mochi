using System.Windows;
using System.Windows.Controls;
using Mochi.App.Services;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class CleanupView : UserControl
{
    private readonly INavigationService _navigationService;

    public CleanupView(UtilitiesViewModel viewModel, INavigationService navigationService)
    {
        InitializeComponent();
        DataContext = viewModel;
        _navigationService = navigationService;
    }

    private void OnOpenStorageAnalyzerClick(object sender, RoutedEventArgs e)
        => _navigationService.Navigate(AppRoute.Storage);
}
