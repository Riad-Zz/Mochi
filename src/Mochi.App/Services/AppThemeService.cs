using System.Windows;
using Microsoft.Win32;
using Mochi.Core.Interfaces;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Mochi.App.Services;

/// <summary>
/// Manages Dark, Light, and Follow-Windows-System appearance switching across XAML DynamicResources,
/// WPF-UI controls/window chrome, and code-behind/chart palettes.
/// </summary>
public sealed class AppThemeService : IThemeService
{
    public const string ThemeSettingKey = "app_theme";

    private static readonly Uri DarkThemeUri = new("pack://application:,,,/Themes/Dark.xaml", UriKind.Absolute);
    private static readonly Uri LightThemeUri = new("pack://application:,,,/Themes/Light.xaml", UriKind.Absolute);

    private readonly ISettingsRepository _settingsRepository;
    private ResourceDictionary? _activePaletteDict;
    private bool _systemEventsHooked;
    private bool _disposed;

    public AppThemeService(ISettingsRepository settingsRepository)
    {
        _settingsRepository = settingsRepository;
        CurrentPreference = AppThemePreference.System;
        CurrentPalette = ResolveIsSystemDark() ? ThemePalette.Dark : ThemePalette.Light;
    }

    public event EventHandler<ThemePalette>? ThemeChanged;

    public AppThemePreference CurrentPreference { get; private set; }

    public ThemePalette CurrentPalette { get; private set; }

    public bool IsDarkTheme => CurrentPalette.IsDark;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        AppThemePreference pref = AppThemePreference.System;
        try
        {
            string? saved = await _settingsRepository.GetAsync(ThemeSettingKey, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(saved) &&
                Enum.TryParse<AppThemePreference>(saved, ignoreCase: true, out var parsed))
            {
                pref = parsed;
            }
        }
        catch
        {
            // Keep System default if settings read fails.
        }

        ApplyPreferenceOnUiThread(pref);

        if (!_systemEventsHooked)
        {
            _systemEventsHooked = true;
            SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        }
    }

    public async Task SetThemePreferenceAsync(AppThemePreference preference, CancellationToken cancellationToken = default)
    {
        CurrentPreference = preference;

        try
        {
            await _settingsRepository.SetAsync(ThemeSettingKey, preference.ToString(), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Continue applying runtime theme even if DB persistence fails.
        }

        ApplyPreferenceOnUiThread(preference);
    }

    private void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || CurrentPreference != AppThemePreference.System)
            return;

        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Color)
            ApplyPreferenceOnUiThread(AppThemePreference.System);
    }

    private void ApplyPreferenceOnUiThread(AppThemePreference preference)
    {
        CurrentPreference = preference;
        bool useDark = preference switch
        {
            AppThemePreference.Dark => true,
            AppThemePreference.Light => false,
            _ => ResolveIsSystemDark()
        };

        void Apply()
        {
            if (_disposed)
                return;

            ThemePalette nextPalette = useDark ? ThemePalette.Dark : ThemePalette.Light;
            CurrentPalette = nextPalette;

            if (Application.Current is not null)
            {
                ApplicationTheme wpfUiTheme = useDark ? ApplicationTheme.Dark : ApplicationTheme.Light;
                ApplicationThemeManager.Apply(wpfUiTheme, WindowBackdropType.None, updateAccent: false);
                ApplicationAccentColorManager.Apply(nextPalette.AccentPrimaryColor, wpfUiTheme, false, false);

                SwapApplicationPaletteDictionary(useDark);

                foreach (Window win in Application.Current.Windows)
                {
                    if (win.AllowsTransparency)
                        continue;

                    if (useDark)
                        WindowBackgroundManager.ApplyDarkThemeToWindow(win);
                    else
                        WindowBackgroundManager.RemoveDarkThemeFromWindow(win);
                }
            }
            else
            {
                SwapApplicationPaletteDictionary(useDark);
            }

            ThemeChanged?.Invoke(this, nextPalette);
        }

        if (Application.Current?.Dispatcher is { } dispatcher)
        {
            if (dispatcher.CheckAccess())
                Apply();
            else
                dispatcher.BeginInvoke(Apply);
        }
        else
        {
            CurrentPalette = useDark ? ThemePalette.Dark : ThemePalette.Light;
            ThemeChanged?.Invoke(this, CurrentPalette);
        }
    }

    private void SwapApplicationPaletteDictionary(bool useDark)
    {
        if (Application.Current is null)
            return;

        var merged = Application.Current.Resources.MergedDictionaries;
        Uri targetUri = useDark ? DarkThemeUri : LightThemeUri;
        var nextDict = new ResourceDictionary { Source = targetUri };

        int existingIndex = -1;
        for (int i = 0; i < merged.Count; i++)
        {
            var src = merged[i].Source;
            if (ReferenceEquals(merged[i], _activePaletteDict) ||
                (src is not null &&
                 (src.OriginalString.Contains("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
                  src.OriginalString.Contains("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase) ||
                  src.OriginalString.Contains("Themes/Colors.xaml", StringComparison.OrdinalIgnoreCase))))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
            merged[existingIndex] = nextDict;
        else
            merged.Add(nextDict);

        _activePaletteDict = nextDict;
    }

    private static bool ResolveIsSystemDark()
    {
        try
        {
            using RegistryKey? personalize = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (personalize?.GetValue("AppsUseLightTheme") is int appsUseLight)
                return appsUseLight == 0;
        }
        catch
        {
            // Fall back to WPF-UI detection if registry is unavailable.
        }

        try
        {
            SystemTheme sysTheme = ApplicationThemeManager.GetSystemTheme();
            return sysTheme != SystemTheme.Light;
        }
        catch
        {
            return true;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_systemEventsHooked)
        {
            _systemEventsHooked = false;
            SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
        }
    }
}
