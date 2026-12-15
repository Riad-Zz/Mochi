using System.Windows.Controls;
using Mochi.App.Services;
using Mochi.App.ViewModels;

namespace Mochi.App.Views;

public partial class StoragePageView : UserControl
{
    private readonly INavigationService _navigationService;

    public StoragePageView(StorageAnalyzerViewModel storageAnalyzer, INavigationService navigationService)
    {
        InitializeComponent();
        StorageAnalyzer = storageAnalyzer;
        _navigationService = navigationService;
        DataContext = this;
    }

    public StorageAnalyzerViewModel StorageAnalyzer { get; }

    private void OnOpenTempCleanerClick(object sender, System.Windows.RoutedEventArgs e)
        => _navigationService.Navigate(AppRoute.Cleanup);
}
