using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mochi.App.Services;

namespace Mochi.App.ViewModels;

/// <summary>
/// Application-level Settings ViewModel uniting Appearance (Dark/Light/System),
/// Floating Monitor &amp; Tray preferences, Data &amp; Privacy controls, and Diagnostics link.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly IThemeService _themeService;
    private readonly INavigationService _navigationService;

    [ObservableProperty]
    private AppThemePreference _selectedTheme;

    public SettingsViewModel(
        UtilitiesViewModel utilities,
        IThemeService themeService,
        INavigationService navigationService)
    {
        Utilities = utilities;
        _themeService = themeService;
        _navigationService = navigationService;

        _selectedTheme = _themeService.CurrentPreference;
        _themeService.ThemeChanged += OnThemeChanged;
    }

    public UtilitiesViewModel Utilities { get; }

    public bool IsSystemTheme
    {
        get => SelectedTheme == AppThemePreference.System;
        set { if (value) _ = ApplyThemeAsync(AppThemePreference.System); }
    }

    public bool IsDarkThemeSelected
    {
        get => SelectedTheme == AppThemePreference.Dark;
        set { if (value) _ = ApplyThemeAsync(AppThemePreference.Dark); }
    }

    public bool IsLightThemeSelected
    {
        get => SelectedTheme == AppThemePreference.Light;
        set { if (value) _ = ApplyThemeAsync(AppThemePreference.Light); }
    }

    public string ActiveThemeDescription => SelectedTheme switch
    {
        AppThemePreference.System => $"Following Windows ({(_themeService.IsDarkTheme ? "Dark" : "Light")} active now)",
        AppThemePreference.Dark => "Obsidian Slate dark theme active",
        AppThemePreference.Light => "Soft Alabaster light theme active",
        _ => "System default"
    };

    [RelayCommand]
    private void OpenDiagnosticsReport()
        => _navigationService.Navigate(AppRoute.Report);

    private async Task ApplyThemeAsync(AppThemePreference preference)
    {
        if (SelectedTheme == preference)
            return;

        SelectedTheme = preference;
        NotifyThemeBindings();
        await _themeService.SetThemePreferenceAsync(preference);
    }

    private void OnThemeChanged(object? sender, ThemePalette e)
    {
        SelectedTheme = _themeService.CurrentPreference;
        NotifyThemeBindings();
    }

    private void NotifyThemeBindings()
    {
        OnPropertyChanged(nameof(IsSystemTheme));
        OnPropertyChanged(nameof(IsDarkThemeSelected));
        OnPropertyChanged(nameof(IsLightThemeSelected));
        OnPropertyChanged(nameof(ActiveThemeDescription));
    }

    public void Dispose()
    {
        _themeService.ThemeChanged -= OnThemeChanged;
    }
}
