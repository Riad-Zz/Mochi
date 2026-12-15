using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mochi.App.Services;

namespace Mochi.App.ViewModels;

/// <summary>
/// Unified hardware performance workspace coordinating GPU, Battery &amp; Power, and Hardware Thermals.
/// </summary>
public sealed partial class PerformanceViewModel : ObservableObject
{
    private readonly INavigationService _navigationService;
    private bool _isViewActive;

    [ObservableProperty]
    private PerformanceSection _selectedSection = PerformanceSection.Gpu;

    public PerformanceViewModel(
        GpuViewModel gpu,
        BatteryViewModel battery,
        UtilitiesViewModel utilities,
        INavigationService navigationService)
    {
        Gpu = gpu;
        Battery = battery;
        Utilities = utilities;
        _navigationService = navigationService;

        _navigationService.PerformanceSectionRequested += (_, section) => SelectSection(section);
        if (_navigationService.PendingPerformanceSection is { } pending)
        {
            SelectSection(pending);
            _navigationService.ClearPendingPerformanceSection();
        }
    }

    public GpuViewModel Gpu { get; }

    public BatteryViewModel Battery { get; }

    public UtilitiesViewModel Utilities { get; }

    public bool IsGpuSection
    {
        get => SelectedSection == PerformanceSection.Gpu;
        set { if (value) SelectSection(PerformanceSection.Gpu); }
    }

    public bool IsBatterySection
    {
        get => SelectedSection == PerformanceSection.Battery;
        set { if (value) SelectSection(PerformanceSection.Battery); }
    }

    public bool IsThermalsSection
    {
        get => SelectedSection == PerformanceSection.Thermals;
        set { if (value) SelectSection(PerformanceSection.Thermals); }
    }

    public string PeakThermalSummary
    {
        get
        {
            if (Utilities.ThermalReadings.Count == 0)
                return Utilities.ThermalsSupported ? "No readings" : "Unavailable";

            double maxC = Utilities.ThermalReadings.Max(r => r.Celsius);
            return $"{maxC.ToString("0.0", CultureInfo.InvariantCulture)} °C peak";
        }
    }

    public void SetViewActive(bool active)
    {
        _isViewActive = active;
        Gpu.SetActive(active && SelectedSection == PerformanceSection.Gpu);

        if (active && SelectedSection == PerformanceSection.Thermals)
            _ = RefreshThermalsAndSummaryAsync();
    }

    [RelayCommand]
    private void SelectSection(PerformanceSection section)
    {
        if (SelectedSection != section)
        {
            SelectedSection = section;
            OnPropertyChanged(nameof(IsGpuSection));
            OnPropertyChanged(nameof(IsBatterySection));
            OnPropertyChanged(nameof(IsThermalsSection));
        }

        Gpu.SetActive(_isViewActive && section == PerformanceSection.Gpu);

        if (section == PerformanceSection.Thermals)
            _ = RefreshThermalsAndSummaryAsync();
    }

    private async Task RefreshThermalsAndSummaryAsync()
    {
        await Utilities.RefreshThermalsCommand.ExecuteAsync(null);
        OnPropertyChanged(nameof(PeakThermalSummary));
    }
}
