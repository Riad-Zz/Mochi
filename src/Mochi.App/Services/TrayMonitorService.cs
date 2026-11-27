using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using Mochi.App.ViewModels;
using Mochi.App.Windows;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;
using Wpf.Ui.Tray.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Mochi.App.Services;

public interface ITrayMonitorService : IDisposable
{
    event EventHandler<TrayIconMode>? IconModeChanged;

    TrayIconMode IconMode { get; }

    Task InitializeAsync(Window hostWindow, CancellationToken cancellationToken = default);

    Task SetIconModeAsync(TrayIconMode mode, CancellationToken cancellationToken = default);

    void ShutdownApplication();
}

public sealed class TrayMonitorService : ITrayMonitorService
{
    private const string TrayIconModeKey = "tray_icon_mode";

    private readonly ITelemetryCoordinator _telemetry;
    private readonly IAlertEngine _alertEngine;
    private readonly ISettingsRepository _settingsRepository;
    private readonly IMiniMonitorController _miniMonitor;
    private readonly IServiceProvider _services;
    private readonly INavigationService _navigationService;

    private readonly Dictionary<(TrayIconMode Mode, int Bucket, bool Paused, bool HasAlerts), BitmapSource> _iconCache = new();

    private NotifyIcon? _trayIcon;
    private TrayPopupWindow? _popup;
    private Window? _hostWindow;
    private TrayIconMode _iconMode = TrayIconMode.Brand;
    private (TrayIconMode Mode, int Bucket, bool Paused, bool HasAlerts)? _lastIconState;
    private bool _disposed;

    public TrayMonitorService(
        ITelemetryCoordinator telemetry,
        IAlertEngine alertEngine,
        ISettingsRepository settingsRepository,
        IMiniMonitorController miniMonitor,
        INavigationService navigationService,
        IServiceProvider services)
    {
        _telemetry = telemetry;
        _alertEngine = alertEngine;
        _settingsRepository = settingsRepository;
        _miniMonitor = miniMonitor;
        _navigationService = navigationService;
        _services = services;
    }

    public event EventHandler<TrayIconMode>? IconModeChanged;

    public TrayIconMode IconMode => _iconMode;

    public async Task InitializeAsync(Window hostWindow, CancellationToken cancellationToken = default)
    {
        _hostWindow = hostWindow;

        try
        {
            string? saved = await _settingsRepository.GetAsync(TrayIconModeKey, cancellationToken).ConfigureAwait(false);
            if (Enum.TryParse<TrayIconMode>(saved, ignoreCase: true, out var parsed))
                _iconMode = parsed;
        }
        catch
        {
            // Keep Brand default.
        }

        _telemetry.FrameReceived += OnFrameReceived;
        _alertEngine.StateChanged += OnAlertStateChanged;

        if (Application.Current?.Dispatcher is not { } dispatcher)
            return;

        await dispatcher.InvokeAsync(() =>
        {
            if (_trayIcon is not null || _disposed)
                return;

            var openItem = new MenuItem { Header = "Open Mochi" };
            openItem.Click += (_, _) => RestoreMainWindow();

            var miniItem = new MenuItem { Header = "Toggle Floating Mini Monitor" };
            miniItem.Click += (_, _) => _ = _miniMonitor.ToggleVisibleAsync();

            var pauseItem = new MenuItem { Header = "Pause / Resume Monitoring" };
            pauseItem.Click += (_, _) =>
            {
                _telemetry.SetPaused(!_telemetry.IsPaused);
                UpdateTrayVisuals(_telemetry.LatestFrame);
            };

            var settingsItem = new MenuItem { Header = "Settings & Utilities" };
            settingsItem.Click += (_, _) =>
            {
                _navigationService.Navigate(AppRoute.Utilities);
                RestoreMainWindow();
            };

            var exitItem = new MenuItem { Header = "Exit Mochi" };
            exitItem.Click += (_, _) => ShutdownApplication();

            var menu = new ContextMenu();
            menu.Items.Add(openItem);
            menu.Items.Add(miniItem);
            menu.Items.Add(pauseItem);
            menu.Items.Add(settingsItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon
            {
                TooltipText = "Mochi — System Monitoring Active",
                FocusOnLeftClick = false,
                MenuOnRightClick = true,
                Icon = GetOrRenderIcon(TrayIconMode.Brand, 0, _telemetry.IsPaused, _alertEngine.ActiveAlerts.Count > 0),
                Menu = menu
            };

            _trayIcon.LeftClick += OnTrayLeftClick;
            _trayIcon.LeftDoubleClick += OnTrayLeftDoubleClick;
            _trayIcon.Register();

            UpdateTrayVisuals(_telemetry.LatestFrame);
        });
    }

    private void OnTrayLeftClick([NotNull] NotifyIcon sender, RoutedEventArgs e) => TogglePopup();

    private void OnTrayLeftDoubleClick([NotNull] NotifyIcon sender, RoutedEventArgs e) => RestoreMainWindow();

    public async Task SetIconModeAsync(TrayIconMode mode, CancellationToken cancellationToken = default)
    {
        _iconMode = mode;
        IconModeChanged?.Invoke(this, mode);

        try
        {
            await _settingsRepository.SetAsync(TrayIconModeKey, mode.ToString(), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Ignore settings write failure.
        }

        Application.Current?.Dispatcher.BeginInvoke(() => UpdateTrayVisuals(_telemetry.LatestFrame));
    }

    public void ShutdownApplication()
    {
        if (_hostWindow is MainWindow mw)
            mw.AllowExit();

        Dispose();
        _miniMonitor.Dispose();
        Application.Current?.Shutdown();
    }

    private void TogglePopup()
    {
        if (_disposed)
            return;

        if (_popup is null)
        {
            var vm = _services.GetRequiredService<TrayPopupViewModel>();
            _popup = new TrayPopupWindow(vm);
        }

        if (_popup.IsVisible)
            _popup.Hide();
        else
            _popup.ShowNearTaskbar();
    }

    private void RestoreMainWindow()
    {
        if (_hostWindow is null)
            return;

        _hostWindow.Show();
        if (_hostWindow.WindowState == WindowState.Minimized)
            _hostWindow.WindowState = WindowState.Normal;
        _hostWindow.Activate();
    }

    private void OnFrameReceived(object? sender, TelemetryFrame frame)
        => Application.Current?.Dispatcher.BeginInvoke(() => UpdateTrayVisuals(frame));

    private void OnAlertStateChanged(object? sender, EventArgs e)
        => Application.Current?.Dispatcher.BeginInvoke(() => UpdateTrayVisuals(_telemetry.LatestFrame));

    private void UpdateTrayVisuals(TelemetryFrame? frame)
    {
        if (_trayIcon is null || _disposed)
            return;

        bool paused = _telemetry.IsPaused;
        bool hasAlerts = _alertEngine.ActiveAlerts.Count > 0;

        if (frame is null)
        {
            _trayIcon.TooltipText = paused ? "Mochi (Paused)" : "Mochi — System Monitoring Active";
        }
        else
        {
            double downMbps = frame.Network?.TotalDownloadMbps ?? 0.0;
            double upMbps = frame.Network?.TotalUploadMbps ?? 0.0;
            string prefix = paused ? "Mochi (Paused)" : "Mochi";
            _trayIcon.TooltipText = $"{prefix} · CPU {frame.System.CpuPercent:0}% · RAM {frame.System.RamUsedPercent:0}% · ↓{downMbps:0.0} ↑{upMbps:0.0}";
        }

        int pct = _iconMode switch
        {
            TrayIconMode.CpuPercent => frame is not null ? (int)Math.Round(frame.System.CpuPercent) : 0,
            TrayIconMode.RamPercent => frame is not null ? (int)Math.Round(frame.System.RamUsedPercent) : 0,
            _ => 0
        };

        int bucket = _iconMode == TrayIconMode.Brand ? 0 : Math.Clamp((pct / 2) * 2, 0, 99);
        var state = (_iconMode, bucket, paused, hasAlerts);
        if (_lastIconState == state)
            return;

        _lastIconState = state;
        _trayIcon.Icon = GetOrRenderIcon(_iconMode, bucket, paused, hasAlerts);
    }

    private BitmapSource GetOrRenderIcon(TrayIconMode mode, int pct, bool paused, bool hasAlerts)
    {
        var key = (mode, pct, paused, hasAlerts);
        if (_iconCache.TryGetValue(key, out var cached))
            return cached;

        BitmapSource rendered = RenderIconBitmap(mode, pct, paused, hasAlerts);
        _iconCache[key] = rendered;
        return rendered;
    }

    private static readonly Lazy<BitmapSource?> BrandIconBitmap = new(() =>
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri("pack://application:,,,/Assets/mochi-icon.png", UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    });

    private static BitmapSource RenderIconBitmap(TrayIconMode mode, int pct, bool paused, bool hasAlerts)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            Color accent = mode switch
            {
                TrayIconMode.RamPercent => Color.FromRgb(0x38, 0xBD, 0xF8),
                _ => Color.FromRgb(0xF9, 0x73, 0x16)
            };

            if (paused)
                accent = Color.FromRgb(0xF5, 0x9E, 0x0B);

            if (mode == TrayIconMode.Brand || paused)
            {
                if (BrandIconBitmap.Value is { } brandBmp)
                {
                    dc.DrawImage(brandBmp, new Rect(1, 1, 30, 30));
                }
                else
                {
                    dc.DrawRoundedRectangle(
                        new SolidColorBrush(Color.FromRgb(0x0B, 0x0C, 0x0E)),
                        new Pen(new SolidColorBrush(Color.FromRgb(0x2A, 0x2D, 0x36)), 1),
                        new Rect(0, 0, 32, 32),
                        7,
                        7);
                    dc.DrawEllipse(
                        null,
                        new Pen(new SolidColorBrush(accent), 4.2),
                        new Point(16, 16),
                        8.5,
                        8.5);
                }

                if (paused)
                {
                    dc.DrawRoundedRectangle(
                        new SolidColorBrush(Color.FromArgb(0xD8, 0x0B, 0x0C, 0x0E)),
                        new Pen(new SolidColorBrush(accent), 1),
                        new Rect(0, 17, 15, 15),
                        4,
                        4);
                    var pauseBrush = new SolidColorBrush(accent);
                    dc.DrawRectangle(pauseBrush, null, new Rect(4, 20, 2.5, 9));
                    dc.DrawRectangle(pauseBrush, null, new Rect(8.5, 20, 2.5, 9));
                }
            }
            else
            {
                dc.DrawRoundedRectangle(
                    new SolidColorBrush(Color.FromRgb(0x0B, 0x0C, 0x0E)),
                    new Pen(new SolidColorBrush(Color.FromRgb(0x2A, 0x2D, 0x36)), 1),
                    new Rect(0, 0, 32, 32),
                    7,
                    7);

                string label = pct.ToString(CultureInfo.InvariantCulture);
                var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Condensed);
                var text = new FormattedText(
                    label,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    label.Length >= 2 ? 14 : 16,
                    new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF5)),
                    1.0);

                dc.DrawText(text, new Point((32 - text.Width) / 2.0, 4.0));

                // Bottom meter bar showing percentage visually
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x24, 0x26, 0x2B)), null, new Rect(4, 24, 24, 4));
                double fillW = Math.Clamp(pct / 100.0 * 24.0, 2.0, 24.0);
                dc.DrawRectangle(new SolidColorBrush(accent), null, new Rect(4, 24, fillW, 4));
            }

            if (hasAlerts)
            {
                dc.DrawEllipse(
                    new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
                    new Pen(new SolidColorBrush(Color.FromRgb(0x0B, 0x0C, 0x0E)), 1.5),
                    new Point(26, 6),
                    4.5,
                    4.5);
            }
        }

        var rtb = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _telemetry.FrameReceived -= OnFrameReceived;
        _alertEngine.StateChanged -= OnAlertStateChanged;

        if (Application.Current?.Dispatcher is { } dispatcher)
        {
            dispatcher.BeginInvoke(() =>
            {
                _popup?.Close();
                _popup = null;
                _trayIcon?.Unregister();
                _trayIcon?.Dispose();
                _trayIcon = null;
            });
        }
    }
}

