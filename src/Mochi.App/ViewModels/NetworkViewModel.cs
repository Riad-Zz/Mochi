using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using Microsoft.Win32;
using SkiaSharp;
using Mochi.App.Services;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.App.ViewModels;

public sealed partial class NetworkViewModel : ObservableObject, IDisposable
{
    private const string AllPhysicalKey = "__ALL_PHYSICAL__";
    private const int LiveWindowCapacity = 60;

    private readonly ITelemetryCoordinator _telemetry;
    private readonly INetworkMonitorService _networkService;
    private readonly INetworkRepository _networkRepository;
    private readonly IThemeService? _themeService;

    private readonly ObservableCollection<ObservableValue> _liveDownPoints = new();
    private readonly ObservableCollection<ObservableValue> _liveUpPoints = new();
    private readonly ObservableCollection<string> _histLabels = new();
    private readonly ObservableCollection<double> _histDownValues = new();
    private readonly ObservableCollection<double> _histUpValues = new();

    private readonly Dictionary<string, Queue<(double DownBps, double UpBps)>> _perAdapterBuffers = new(StringComparer.OrdinalIgnoreCase);

    private NetworkSnapshot? _latestSnapshot;
    private DateOnly _referenceDateLocal = DateOnly.FromDateTime(DateTime.Now);
    private bool _suppressSelectionSideEffects;

    [ObservableProperty] private string _selectedAdapterKey = AllPhysicalKey;
    [ObservableProperty] private AdapterOptionItem? _selectedAdapterOption;
    [ObservableProperty] private bool _includeVirtualAdapters;
    [ObservableProperty] private bool _useMbps = true;
    [ObservableProperty] private string _speedUnitLabel = "Mbps";

    // Live Hero & Selected Adapter Metadata
    [ObservableProperty] private string _activeHeaderSubtitle = "PRIMARY ADAPTER · SCANNING";
    [ObservableProperty] private string _adapterNameText = "All Physical Adapters";
    [ObservableProperty] private string _adapterDescriptionText = "Aggregated non-virtual interfaces";
    [ObservableProperty] private string _adapterStatusText = "Connected";
    [ObservableProperty] private Brush _adapterStatusBrush = ThemePalette.Dark.AccentDiskBrush;
    [ObservableProperty] private string _adapterTypeText = "Multi-Adapter";
    [ObservableProperty] private string _linkSpeedText = "—";
    [ObservableProperty] private string _ipv4Text = "—";
    [ObservableProperty] private string _ipv6Text = "—";
    [ObservableProperty] private string _gatewayText = "—";
    [ObservableProperty] private bool _isSelectedPrimary;

    [ObservableProperty] private string _downloadSpeedDisplay = "0.0";
    [ObservableProperty] private string _uploadSpeedDisplay = "0.0";
    [ObservableProperty] private string _sessionDownloadedDisplay = "0 MB";
    [ObservableProperty] private string _sessionUploadedDisplay = "0 MB";
    [ObservableProperty] private string _connectivityEventBanner = string.Empty;
    [ObservableProperty] private bool _hasConnectivityEvent;

    // Historical Summary
    [ObservableProperty] private NetworkHistoryPeriod _selectedHistoryPeriod = NetworkHistoryPeriod.Day;
    [ObservableProperty] private string _historyPeriodLabel = string.Empty;
    [ObservableProperty] private string _historyTotalDownloadedText = "0 MB";
    [ObservableProperty] private string _historyTotalUploadedText = "0 MB";
    [ObservableProperty] private string _historyTotalCombinedText = "0 MB";
    [ObservableProperty] private string _historyPeakSpeedsText = "Peak ↓ 0.0 · ↑ 0.0 Mbps";
    [ObservableProperty] private string _historyAxisUnitLabel = "MB";
    [ObservableProperty] private bool _confirmResetVisible;
    [ObservableProperty] private string _statusFeedbackMessage = string.Empty;
    [ObservableProperty] private bool _hasStatusFeedback;

    public NetworkViewModel(
        ITelemetryCoordinator telemetry,
        INetworkMonitorService networkService,
        INetworkRepository networkRepository,
        IThemeService? themeService = null)
    {
        _telemetry = telemetry;
        _networkService = networkService;
        _networkRepository = networkRepository;
        _themeService = themeService;

        LiveSeries = BuildLiveSeries();
        LiveXAxes = BuildLiveXAxes();
        LiveYAxes = BuildLiveYAxes();

        HistorySeries = BuildHistorySeries();
        HistoryXAxes = BuildHistoryXAxes();
        HistoryYAxes = BuildHistoryYAxes();

        ApplyThemeToCharts(_themeService?.CurrentPalette ?? ThemePalette.Dark);
        if (_themeService is not null)
            _themeService.ThemeChanged += OnThemeChanged;

        _telemetry.FrameReceived += OnFrameReceived;
        _networkService.AdapterConnectivityChanged += OnAdapterConnectivityChanged;

        if (_networkService.LatestSnapshot is { } initial)
            ApplySnapshot(initial, appendPoint: true);

        _ = RefreshHistoryAsync();
    }

    public ISeries[] LiveSeries { get; }
    public Axis[] LiveXAxes { get; }
    public Axis[] LiveYAxes { get; }

    public ISeries[] HistorySeries { get; }
    public Axis[] HistoryXAxes { get; }
    public Axis[] HistoryYAxes { get; }

    public ObservableCollection<AdapterOptionItem> AdapterOptions { get; } = new();
    public ObservableCollection<NetworkAdapterListRow> VisibleAdapters { get; } = new();
    public ObservableCollection<NetworkAdapterHistoryRow> AdapterHistoryRows { get; } = new();

    public bool IsDaySelected
    {
        get => SelectedHistoryPeriod == NetworkHistoryPeriod.Day;
        set { if (value) SwitchPeriod(NetworkHistoryPeriod.Day); }
    }

    public bool IsWeekSelected
    {
        get => SelectedHistoryPeriod == NetworkHistoryPeriod.Week;
        set { if (value) SwitchPeriod(NetworkHistoryPeriod.Week); }
    }

    public bool IsMonthSelected
    {
        get => SelectedHistoryPeriod == NetworkHistoryPeriod.Month;
        set { if (value) SwitchPeriod(NetworkHistoryPeriod.Month); }
    }

    public bool IsYearSelected
    {
        get => SelectedHistoryPeriod == NetworkHistoryPeriod.Year;
        set { if (value) SwitchPeriod(NetworkHistoryPeriod.Year); }
    }

    partial void OnIncludeVirtualAdaptersChanged(bool value)
    {
        if (_latestSnapshot is not null)
            ApplySnapshot(_latestSnapshot, appendPoint: false);
    }

    partial void OnUseMbpsChanged(bool value)
    {
        SpeedUnitLabel = value ? "Mbps" : "MB/s";
        RebuildLiveChart();
        if (_latestSnapshot is not null)
            ApplySnapshot(_latestSnapshot, appendPoint: false);
        _ = RefreshHistoryAsync();
    }

    partial void OnSelectedAdapterOptionChanged(AdapterOptionItem? value)
    {
        if (_suppressSelectionSideEffects || value is null)
            return;

        SelectedAdapterKey = value.AdapterId ?? AllPhysicalKey;
        RebuildLiveChart();
        if (_latestSnapshot is not null)
            ApplySnapshot(_latestSnapshot, appendPoint: false);
        _ = RefreshHistoryAsync();
    }

    [RelayCommand]
    private void SelectAdapter(string? adapterId)
    {
        SelectedAdapterKey = string.IsNullOrWhiteSpace(adapterId) ? AllPhysicalKey : adapterId;
        var opt = AdapterOptions.FirstOrDefault(a => (a.AdapterId ?? AllPhysicalKey) == SelectedAdapterKey);
        if (opt is not null)
            SelectedAdapterOption = opt;
    }

    [RelayCommand]
    private void ToggleUnit() => UseMbps = !UseMbps;

    [RelayCommand]
    private void PreviousPeriod()
    {
        _referenceDateLocal = SelectedHistoryPeriod switch
        {
            NetworkHistoryPeriod.Day => _referenceDateLocal.AddDays(-1),
            NetworkHistoryPeriod.Week => _referenceDateLocal.AddDays(-7),
            NetworkHistoryPeriod.Month => _referenceDateLocal.AddMonths(-1),
            NetworkHistoryPeriod.Year => _referenceDateLocal.AddYears(-1),
            _ => _referenceDateLocal.AddDays(-1)
        };
        _ = RefreshHistoryAsync();
    }

    [RelayCommand]
    private void NextPeriod()
    {
        DateOnly candidate = SelectedHistoryPeriod switch
        {
            NetworkHistoryPeriod.Day => _referenceDateLocal.AddDays(1),
            NetworkHistoryPeriod.Week => _referenceDateLocal.AddDays(7),
            NetworkHistoryPeriod.Month => _referenceDateLocal.AddMonths(1),
            NetworkHistoryPeriod.Year => _referenceDateLocal.AddYears(1),
            _ => _referenceDateLocal.AddDays(1)
        };

        DateOnly today = DateOnly.FromDateTime(DateTime.Now);
        _referenceDateLocal = candidate > today ? today : candidate;
        _ = RefreshHistoryAsync();
    }

    [RelayCommand]
    private void JumpToday()
    {
        _referenceDateLocal = DateOnly.FromDateTime(DateTime.Now);
        _ = RefreshHistoryAsync();
    }

    [RelayCommand]
    private void RequestResetStats() => ConfirmResetVisible = true;

    [RelayCommand]
    private void CancelResetStats() => ConfirmResetVisible = false;

    [RelayCommand]
    private async Task ConfirmResetStatsAsync()
    {
        ConfirmResetVisible = false;
        string? adapterId = SelectedAdapterKey == AllPhysicalKey ? null : SelectedAdapterKey;
        await _networkService.ResetUsageStatisticsAsync(adapterId);
        await RefreshHistoryAsync();
        StatusFeedbackMessage = adapterId is null
            ? "Reset usage statistics for all network adapters."
            : $"Reset usage statistics for {AdapterNameText}.";
        HasStatusFeedback = true;
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        var dialog = new SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"mochi-network-{SelectedHistoryPeriod.ToString().ToLowerInvariant()}-{_referenceDateLocal:yyyyMMdd}.csv",
            Title = "Export Network Usage History"
        };

        if (dialog.ShowDialog() != true)
            return;

        string? filter = SelectedAdapterKey == AllPhysicalKey ? null : SelectedAdapterKey;
        await _networkRepository.ExportCsvAsync(SelectedHistoryPeriod, _referenceDateLocal, filter, dialog.FileName);
        StatusFeedbackMessage = $"Exported CSV to {Path.GetFileName(dialog.FileName)}";
        HasStatusFeedback = true;
    }

    [RelayCommand]
    private void CopyIpv4()
    {
        if (!string.IsNullOrWhiteSpace(Ipv4Text) && Ipv4Text != "—")
        {
            Clipboard.SetText(Ipv4Text);
            StatusFeedbackMessage = $"Copied IPv4: {Ipv4Text}";
            HasStatusFeedback = true;
        }
    }

    [RelayCommand]
    private async Task RefreshHistoryAsync()
    {
        string? adapterFilter = SelectedAdapterKey == AllPhysicalKey ? null : SelectedAdapterKey;
        var summary = await _networkRepository.GetUsageSummaryAsync(
            SelectedHistoryPeriod,
            _referenceDateLocal,
            adapterFilter);

        void UpdateUi()
        {
            HistoryPeriodLabel = SelectedHistoryPeriod switch
            {
                NetworkHistoryPeriod.Day => _referenceDateLocal.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture),
                NetworkHistoryPeriod.Week => $"Week of {summary.Buckets.FirstOrDefault()?.Key ?? _referenceDateLocal.ToString("yyyy-MM-dd")}",
                NetworkHistoryPeriod.Month => _referenceDateLocal.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
                NetworkHistoryPeriod.Year => _referenceDateLocal.ToString("yyyy", CultureInfo.InvariantCulture),
                _ => _referenceDateLocal.ToString("yyyy-MM-dd")
            };

            HistoryTotalDownloadedText = FormatBytes(summary.TotalDownloadedBytes);
            HistoryTotalUploadedText = FormatBytes(summary.TotalUploadedBytes);
            HistoryTotalCombinedText = FormatBytes(summary.TotalDownloadedBytes + summary.TotalUploadedBytes);

            double peakDown = ConvertRate(summary.PeakDownloadBps);
            double peakUp = ConvertRate(summary.PeakUploadBps);
            HistoryPeakSpeedsText = $"Peak ↓ {peakDown:0.0} · ↑ {peakUp:0.0} {SpeedUnitLabel}";

            long maxBucketBytes = summary.Buckets.Count > 0
                ? summary.Buckets.Max(b => Math.Max(b.DownloadedBytes, b.UploadedBytes))
                : 0;
            bool useGbScale = maxBucketBytes >= 1024L * 1024L * 1024L;
            double divisor = useGbScale ? 1024.0 * 1024.0 * 1024.0 : 1024.0 * 1024.0;
            HistoryAxisUnitLabel = useGbScale ? "GB" : "MB";

            _histLabels.Clear();
            _histDownValues.Clear();
            _histUpValues.Clear();

            foreach (var b in summary.Buckets)
            {
                _histLabels.Add(b.Label);
                _histDownValues.Add(Math.Round(b.DownloadedBytes / divisor, 2));
                _histUpValues.Add(Math.Round(b.UploadedBytes / divisor, 2));
            }

            if (HistoryYAxes.Length > 0)
                HistoryYAxes[0].Name = HistoryAxisUnitLabel;

            AdapterHistoryRows.Clear();
            long grandTotal = Math.Max(1, summary.AdapterTotals.Sum(a => a.DownloadedBytes + a.UploadedBytes));
            foreach (var row in summary.AdapterTotals)
            {
                long combined = row.DownloadedBytes + row.UploadedBytes;
                AdapterHistoryRows.Add(new NetworkAdapterHistoryRow(
                    AdapterName: row.AdapterName,
                    DownloadedText: FormatBytes(row.DownloadedBytes),
                    UploadedText: FormatBytes(row.UploadedBytes),
                    TotalText: FormatBytes(combined),
                    PeakDownText: FormatRate(row.PeakDownloadBps),
                    SharePercent: Math.Round((double)combined / grandTotal * 100.0, 1)));
            }
        }

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            await dispatcher.InvokeAsync(UpdateUi);
        else
            UpdateUi();
    }

    private void SwitchPeriod(NetworkHistoryPeriod period)
    {
        if (SelectedHistoryPeriod == period)
            return;

        SelectedHistoryPeriod = period;
        OnPropertyChanged(nameof(IsDaySelected));
        OnPropertyChanged(nameof(IsWeekSelected));
        OnPropertyChanged(nameof(IsMonthSelected));
        OnPropertyChanged(nameof(IsYearSelected));
        _ = RefreshHistoryAsync();
    }

    private void OnFrameReceived(object? sender, TelemetryFrame frame)
    {
        if (frame.Network is not { } net)
            return;

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(() => ApplySnapshot(net, appendPoint: true));
        else
            ApplySnapshot(net, appendPoint: true);
    }

    private void OnAdapterConnectivityChanged(object? sender, NetworkConnectivityChangedEventArgs e)
    {
        void UpdateBanner()
        {
            ConnectivityEventBanner = $"{e.OccurredUtc.ToLocalTime():HH:mm:ss} · {e.AdapterName} transitioned {e.PreviousState} → {e.NewState}";
            HasConnectivityEvent = true;
            _ = RefreshHistoryAsync();
        }

        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(UpdateBanner);
        else
            UpdateBanner();
    }

    private void ApplySnapshot(NetworkSnapshot snapshot, bool appendPoint)
    {
        _latestSnapshot = snapshot;

        if (appendPoint)
        {
            PushBufferPoint(AllPhysicalKey, snapshot.TotalDownloadBytesPerSec, snapshot.TotalUploadBytesPerSec);
            foreach (var a in snapshot.Adapters)
                PushBufferPoint(a.AdapterId, a.DownloadBytesPerSec, a.UploadBytesPerSec);
        }

        var displayAdapters = IncludeVirtualAdapters
            ? snapshot.Adapters.ToList()
            : snapshot.Adapters.Where(a => !a.IsVirtual || string.Equals(a.AdapterId, SelectedAdapterKey, StringComparison.OrdinalIgnoreCase)).ToList();

        ActiveHeaderSubtitle = string.IsNullOrWhiteSpace(snapshot.PrimaryAdapterName)
            ? "NETWORK · NO ACTIVE INTERFACE"
            : $"ACTIVE INTERFACE · {snapshot.PrimaryAdapterName.ToUpperInvariant()}";

        SyncAdapterDropdown(displayAdapters);
        SyncVisibleAdaptersList(displayAdapters);

        NetworkAdapterSnapshot? selected = SelectedAdapterKey == AllPhysicalKey
            ? null
            : snapshot.Adapters.FirstOrDefault(a => string.Equals(a.AdapterId, SelectedAdapterKey, StringComparison.OrdinalIgnoreCase));

        if (selected is null)
        {
            NetworkAdapterSnapshot? primary = snapshot.Adapters.FirstOrDefault(a => a.IsPrimaryActive)
                ?? snapshot.Adapters.FirstOrDefault(a => a.State == AdapterConnectivityState.Connected);

            AdapterNameText = "All Physical Adapters";
            AdapterDescriptionText = primary is not null
                ? $"Primary uplink via {primary.Name} ({primary.Description})"
                : "No active physical network connection";
            AdapterStatusText = primary is not null ? "Connected" : "Disconnected";
            AdapterStatusBrush = StateBrush(primary is not null ? AdapterConnectivityState.Connected : AdapterConnectivityState.Disconnected);
            AdapterTypeText = primary?.InterfaceType ?? "None";
            LinkSpeedText = primary is not null ? FormatLinkSpeed(primary.LinkSpeedBitsPerSec) : "—";
            Ipv4Text = primary is { IPv4Addresses.Count: > 0 } ? string.Join(", ", primary.IPv4Addresses) : "—";
            Ipv6Text = primary is { IPv6Addresses.Count: > 0 } ? primary.IPv6Addresses[0] : "—";
            GatewayText = primary is { GatewayAddresses.Count: > 0 } ? string.Join(", ", primary.GatewayAddresses) : "—";
            IsSelectedPrimary = primary is not null;

            DownloadSpeedDisplay = $"{ConvertRate(snapshot.TotalDownloadBytesPerSec):0.0}";
            UploadSpeedDisplay = $"{ConvertRate(snapshot.TotalUploadBytesPerSec):0.0}";
            SessionDownloadedDisplay = FormatBytes(snapshot.SessionDownloadedBytes);
            SessionUploadedDisplay = FormatBytes(snapshot.SessionUploadedBytes);
        }
        else
        {
            AdapterNameText = selected.Name;
            AdapterDescriptionText = selected.Description;
            AdapterStatusText = selected.State.ToString();
            AdapterStatusBrush = StateBrush(selected.State);
            AdapterTypeText = selected.IsVirtual ? $"{selected.InterfaceType} (Virtual)" : selected.InterfaceType;
            LinkSpeedText = FormatLinkSpeed(selected.LinkSpeedBitsPerSec);
            Ipv4Text = selected.IPv4Addresses.Count > 0 ? string.Join(", ", selected.IPv4Addresses) : "—";
            Ipv6Text = selected.IPv6Addresses.Count > 0 ? selected.IPv6Addresses[0] : "—";
            GatewayText = selected.GatewayAddresses.Count > 0 ? string.Join(", ", selected.GatewayAddresses) : "—";
            IsSelectedPrimary = selected.IsPrimaryActive;

            DownloadSpeedDisplay = $"{ConvertRate(selected.DownloadBytesPerSec):0.0}";
            UploadSpeedDisplay = $"{ConvertRate(selected.UploadBytesPerSec):0.0}";
            SessionDownloadedDisplay = FormatBytes(selected.SessionDownloadedBytes);
            SessionUploadedDisplay = FormatBytes(selected.SessionUploadedBytes);
        }

        if (appendPoint)
        {
            string bufferKey = selected is null ? AllPhysicalKey : selected.AdapterId;
            if (_perAdapterBuffers.TryGetValue(bufferKey, out var queue) && queue.Count > 0)
            {
                var latest = queue.Last();
                AppendLivePoint(ConvertRate(latest.DownBps), ConvertRate(latest.UpBps));
            }
            else
            {
                AppendLivePoint(0.0, 0.0);
            }
        }
    }

    private void SyncAdapterDropdown(List<NetworkAdapterSnapshot> adapters)
    {
        var desired = new List<AdapterOptionItem>(adapters.Count + 1)
        {
            new(null, "All Physical Adapters (Aggregate)")
        };

        foreach (var a in adapters)
        {
            string suffix = a.IsPrimaryActive ? " [Active]" : $" [{a.State}]";
            desired.Add(new AdapterOptionItem(a.AdapterId, $"{a.Name}{suffix}"));
        }

        bool changed = AdapterOptions.Count != desired.Count ||
                       desired.Where((t, i) =>
                           AdapterOptions[i].AdapterId != t.AdapterId ||
                           AdapterOptions[i].Label != t.Label).Any();

        if (!changed && SelectedAdapterOption is not null)
            return;

        _suppressSelectionSideEffects = true;
        try
        {
            AdapterOptions.Clear();
            foreach (var d in desired)
                AdapterOptions.Add(d);

            SelectedAdapterOption = AdapterOptions.FirstOrDefault(o =>
                (o.AdapterId ?? AllPhysicalKey) == SelectedAdapterKey) ?? AdapterOptions[0];
        }
        finally
        {
            _suppressSelectionSideEffects = false;
        }
    }

    private void SyncVisibleAdaptersList(List<NetworkAdapterSnapshot> adapters)
    {
        VisibleAdapters.Clear();
        foreach (var a in adapters)
        {
            VisibleAdapters.Add(new NetworkAdapterListRow(
                AdapterId: a.AdapterId,
                Name: a.Name,
                Description: a.Description,
                InterfaceType: a.InterfaceType,
                StateText: a.State.ToString().ToUpperInvariant(),
                StateBrush: StateBrush(a.State),
                IsPrimaryActive: a.IsPrimaryActive,
                IsSelected: string.Equals(a.AdapterId, SelectedAdapterKey, StringComparison.OrdinalIgnoreCase),
                LinkSpeedText: FormatLinkSpeed(a.LinkSpeedBitsPerSec),
                PrimaryIpText: a.IPv4Addresses.FirstOrDefault() ?? a.IPv6Addresses.FirstOrDefault() ?? "No IP",
                DownloadText: FormatRate(a.DownloadBytesPerSec),
                UploadText: FormatRate(a.UploadBytesPerSec)));
        }
    }

    private void PushBufferPoint(string key, double downBps, double upBps)
    {
        if (!_perAdapterBuffers.TryGetValue(key, out var queue))
        {
            queue = new Queue<(double, double)>(LiveWindowCapacity);
            _perAdapterBuffers[key] = queue;
        }

        queue.Enqueue((downBps, upBps));
        while (queue.Count > LiveWindowCapacity)
            queue.Dequeue();
    }

    private void RebuildLiveChart()
    {
        _liveDownPoints.Clear();
        _liveUpPoints.Clear();

        if (!_perAdapterBuffers.TryGetValue(SelectedAdapterKey, out var queue))
        {
            for (int i = 0; i < LiveWindowCapacity; i++)
            {
                _liveDownPoints.Add(new ObservableValue(null));
                _liveUpPoints.Add(new ObservableValue(null));
            }
            return;
        }

        int pad = Math.Max(0, LiveWindowCapacity - queue.Count);
        for (int i = 0; i < pad; i++)
        {
            _liveDownPoints.Add(new ObservableValue(null));
            _liveUpPoints.Add(new ObservableValue(null));
        }

        foreach (var pt in queue)
        {
            _liveDownPoints.Add(new ObservableValue(Math.Round(ConvertRate(pt.DownBps), 2)));
            _liveUpPoints.Add(new ObservableValue(Math.Round(ConvertRate(pt.UpBps), 2)));
        }
    }

    private void AppendLivePoint(double downVal, double upVal)
    {
        if (_liveDownPoints.Count == 0)
        {
            for (int i = 0; i < LiveWindowCapacity - 1; i++)
            {
                _liveDownPoints.Add(new ObservableValue(null));
                _liveUpPoints.Add(new ObservableValue(null));
            }
        }

        _liveDownPoints.Add(new ObservableValue(Math.Round(downVal, 2)));
        _liveUpPoints.Add(new ObservableValue(Math.Round(upVal, 2)));

        while (_liveDownPoints.Count > LiveWindowCapacity)
            _liveDownPoints.RemoveAt(0);
        while (_liveUpPoints.Count > LiveWindowCapacity)
            _liveUpPoints.RemoveAt(0);
    }

    private double ConvertRate(double bytesPerSec)
        => UseMbps
            ? bytesPerSec * 8.0 / 1_000_000.0
            : bytesPerSec / (1024.0 * 1024.0);

    private string FormatRate(double bytesPerSec)
        => $"{ConvertRate(bytesPerSec):0.0} {SpeedUnitLabel}";

    private static string FormatLinkSpeed(long bitsPerSec)
    {
        if (bitsPerSec <= 0)
            return "—";
        if (bitsPerSec >= 1_000_000_000L)
            return $"{bitsPerSec / 1_000_000_000.0:0.##} Gbps";
        if (bitsPerSec >= 1_000_000L)
            return $"{bitsPerSec / 1_000_000.0:0} Mbps";
        return $"{bitsPerSec / 1000.0:0} Kbps";
    }

    private static string FormatBytes(long bytes)
    {
        const double kb = 1024.0;
        const double mb = kb * 1024.0;
        const double gb = mb * 1024.0;
        const double tb = gb * 1024.0;

        if (bytes >= tb) return $"{bytes / tb:0.00} TB";
        if (bytes >= gb) return $"{bytes / gb:0.00} GB";
        if (bytes >= mb) return $"{bytes / mb:0.0} MB";
        if (bytes >= kb) return $"{bytes / kb:0} KB";
        return $"{bytes} B";
    }

    private Brush StateBrush(AdapterConnectivityState state)
    {
        ThemePalette p = _themeService?.CurrentPalette ?? ThemePalette.Dark;
        return state switch
        {
            AdapterConnectivityState.Connected => p.AccentSuccessBrush,
            AdapterConnectivityState.Disconnected => p.AccentDangerBrush,
            _ => p.TextMutedBrush
        };
    }

    private void OnThemeChanged(object? sender, ThemePalette palette)
    {
        ApplyThemeToCharts(palette);
        if (_latestSnapshot is not null)
            ApplySnapshot(_latestSnapshot, appendPoint: false);
    }

    private void ApplyThemeToCharts(ThemePalette palette)
    {
        var downSk = ThemePalette.ToSkColor(palette.AccentRamColor);
        var upSk = ThemePalette.ToSkColor(palette.AccentCpuColor);
        var labelSk = ThemePalette.ToSkColor(palette.ChartLabelColor);
        var gridSk = ThemePalette.ToSkColor(palette.ChartGridColor);

        if (LiveSeries.Length >= 2)
        {
            if (LiveSeries[0] is LineSeries<ObservableValue> downLine)
            {
                downLine.Stroke = new SolidColorPaint(downSk, 2.2f);
                downLine.Fill = new LinearGradientPaint(
                    new[] { ThemePalette.ToSkColor(palette.AccentRamColor, 0x3D), ThemePalette.ToSkColor(palette.AccentRamColor, 0x03) },
                    new SKPoint(0.5f, 0f),
                    new SKPoint(0.5f, 1f));
            }
            if (LiveSeries[1] is LineSeries<ObservableValue> upLine)
                upLine.Stroke = new SolidColorPaint(upSk, 2.0f);
        }

        if (LiveXAxes.Length > 0)
        {
            LiveXAxes[0].LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") };
            LiveXAxes[0].SeparatorsPaint = new SolidColorPaint(gridSk, 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) };
        }
        if (LiveYAxes.Length > 0)
        {
            LiveYAxes[0].LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") };
            LiveYAxes[0].SeparatorsPaint = new SolidColorPaint(gridSk, 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) };
        }

        if (HistorySeries.Length >= 2)
        {
            if (HistorySeries[0] is ColumnSeries<double> hDown)
                hDown.Fill = new SolidColorPaint(downSk);
            if (HistorySeries[1] is ColumnSeries<double> hUp)
                hUp.Fill = new SolidColorPaint(upSk);
        }

        if (HistoryXAxes.Length > 0)
            HistoryXAxes[0].LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") };
        if (HistoryYAxes.Length > 0)
        {
            HistoryYAxes[0].NamePaint = new SolidColorPaint(labelSk);
            HistoryYAxes[0].LabelsPaint = new SolidColorPaint(labelSk) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") };
            HistoryYAxes[0].SeparatorsPaint = new SolidColorPaint(gridSk, 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) };
        }
    }

    private ISeries[] BuildLiveSeries()
    {
        var downFill = new LinearGradientPaint(
            new[] { SKColor.Parse("#3D38BDF8"), SKColor.Parse("#0338BDF8") },
            new SKPoint(0.5f, 0f),
            new SKPoint(0.5f, 1f));

        return new ISeries[]
        {
            new LineSeries<ObservableValue>
            {
                Name = "Download",
                Values = _liveDownPoints,
                Stroke = new SolidColorPaint(SKColor.Parse("#38BDF8"), 2.2f),
                Fill = downFill,
                GeometrySize = 0,
                LineSmoothness = 0.25,
                AnimationsSpeed = TimeSpan.Zero
            },
            new LineSeries<ObservableValue>
            {
                Name = "Upload",
                Values = _liveUpPoints,
                Stroke = new SolidColorPaint(SKColor.Parse("#F97316"), 2.0f),
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0.25,
                AnimationsSpeed = TimeSpan.Zero
            }
        };
    }

    private static Axis[] BuildLiveXAxes()
    {
        return new[]
        {
            new Axis
            {
                MinLimit = 0,
                MaxLimit = LiveWindowCapacity - 1,
                MinStep = 15,
                ForceStepToMin = true,
                LabelsPaint = new SolidColorPaint(SKColor.Parse("#6B7280")) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
                TextSize = 10.5,
                SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#1F2228"), 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) },
                Labeler = idx =>
                {
                    int rem = Math.Max(0, LiveWindowCapacity - 1 - (int)Math.Round(idx));
                    return rem <= 1 ? "now" : $"-{rem}s";
                }
            }
        };
    }

    private static Axis[] BuildLiveYAxes()
    {
        return new[]
        {
            new Axis
            {
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(SKColor.Parse("#6B7280")) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
                TextSize = 10.5,
                SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#24262B"), 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) }
            }
        };
    }

    private ISeries[] BuildHistorySeries()
    {
        return new ISeries[]
        {
            new ColumnSeries<double>
            {
                Name = "Downloaded",
                Values = _histDownValues,
                Fill = new SolidColorPaint(SKColor.Parse("#38BDF8")),
                MaxBarWidth = 18
            },
            new ColumnSeries<double>
            {
                Name = "Uploaded",
                Values = _histUpValues,
                Fill = new SolidColorPaint(SKColor.Parse("#F97316")),
                MaxBarWidth = 18
            }
        };
    }

    private Axis[] BuildHistoryXAxes()
    {
        return new[]
        {
            new Axis
            {
                Labels = _histLabels,
                LabelsPaint = new SolidColorPaint(SKColor.Parse("#6B7280")) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
                TextSize = 10.5,
                SeparatorsPaint = null
            }
        };
    }

    private static Axis[] BuildHistoryYAxes()
    {
        return new[]
        {
            new Axis
            {
                MinLimit = 0,
                Name = "MB",
                NamePaint = new SolidColorPaint(SKColor.Parse("#6B7280")),
                NameTextSize = 10.5,
                LabelsPaint = new SolidColorPaint(SKColor.Parse("#6B7280")) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
                TextSize = 10.5,
                SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#24262B"), 1) { PathEffect = new DashEffect(new float[] { 2, 4 }) }
            }
        };
    }

    public void Dispose()
    {
        _telemetry.FrameReceived -= OnFrameReceived;
        _networkService.AdapterConnectivityChanged -= OnAdapterConnectivityChanged;
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnThemeChanged;
    }
}

public sealed record AdapterOptionItem(string? AdapterId, string Label)
{
    public override string ToString() => Label;
}

public sealed record NetworkAdapterListRow(
    string AdapterId,
    string Name,
    string Description,
    string InterfaceType,
    string StateText,
    Brush StateBrush,
    bool IsPrimaryActive,
    bool IsSelected,
    string LinkSpeedText,
    string PrimaryIpText,
    string DownloadText,
    string UploadText);

public sealed record NetworkAdapterHistoryRow(
    string AdapterName,
    string DownloadedText,
    string UploadedText,
    string TotalText,
    string PeakDownText,
    double SharePercent);
