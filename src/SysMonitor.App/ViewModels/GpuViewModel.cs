using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.App.ViewModels;

public sealed partial class GpuViewModel : ObservableObject, IDisposable
{
    private readonly IGpuMonitorService _gpuService;
    private readonly ITelemetryCoordinator _telemetry;
    private readonly Dictionary<string, ObservableCollection<ObservableValue>> _historyByLuid = new();
    private readonly ObservableCollection<ObservableValue> _activeChartValues = new();

    private bool _isViewActive;
    private int _sampling;

    [ObservableProperty] private GpuAdapterSnapshot? _selectedAdapter;
    [ObservableProperty] private string _adapterName = "Detecting GPU...";
    [ObservableProperty] private string _utilizationDisplay = "0";
    [ObservableProperty] private double _utilizationPercent;
    [ObservableProperty] private string _dedicatedUsedText = "0.0";
    [ObservableProperty] private string _dedicatedTotalText = "0.0 GB";
    [ObservableProperty] private double _dedicatedPercent;
    [ObservableProperty] private string _sharedUsedText = "0.0";
    [ObservableProperty] private string _sharedTotalText = "0.0 GB";
    [ObservableProperty] private double _sharedPercent;
    [ObservableProperty] private bool _hasAdapters;
    [ObservableProperty] private bool _hasNotice;
    [ObservableProperty] private string _noticeText = string.Empty;

    public GpuViewModel(IGpuMonitorService gpuService, ITelemetryCoordinator telemetry)
    {
        _gpuService = gpuService;
        _telemetry = telemetry;

        Series = BuildSeries();
        XAxes = BuildXAxes();
        YAxes = BuildYAxes();

        _telemetry.SnapshotReceived += OnTick;
        _ = SampleOnceAsync();
    }

    public ObservableCollection<GpuAdapterSnapshot> Adapters { get; } = new();
    public ObservableCollection<GpuEngineRowViewModel> Engines { get; } = new();

    public ISeries[] Series { get; }
    public Axis[] XAxes { get; }
    public Axis[] YAxes { get; }

    public void SetActive(bool active)
    {
        _isViewActive = active;
        if (active)
            _ = SampleOnceAsync();
    }

    partial void OnSelectedAdapterChanged(GpuAdapterSnapshot? value)
    {
        if (value is not null)
            BindAdapter(value);
    }

    private void OnTick(object? sender, SystemSnapshot e)
    {
        if (_isViewActive)
            _ = SampleOnceAsync();
    }

    public async Task SampleOnceAsync()
    {
        if (Interlocked.Exchange(ref _sampling, 1) == 1)
            return;

        try
        {
            IReadOnlyList<GpuAdapterSnapshot> list = await _gpuService.SampleAdaptersAsync();
            RunOnUi(() => ApplyAdapters(list));
        }
        catch
        {
            // Keep UI resilient.
        }
        finally
        {
            Interlocked.Exchange(ref _sampling, 0);
        }
    }

    private void ApplyAdapters(IReadOnlyList<GpuAdapterSnapshot> list)
    {
        HasAdapters = list.Count > 0;
        if (list.Count == 0)
        {
            AdapterName = "No DirectX GPU adapter detected";
            HasNotice = true;
            NoticeText = "No DXGI graphics adapter was exposed in the current Windows session.";
            return;
        }

        string? selectedLuid = SelectedAdapter?.LuidKey;
        Adapters.Clear();
        foreach (var ad in list)
        {
            Adapters.Add(ad);
            if (!_historyByLuid.TryGetValue(ad.LuidKey, out var ring))
            {
                ring = new ObservableCollection<ObservableValue>();
                for (int i = 0; i < 59; i++)
                    ring.Add(new ObservableValue(null));
                _historyByLuid[ad.LuidKey] = ring;
            }
            ring.Add(new ObservableValue(Math.Round(ad.UtilizationPercent, 1)));
            while (ring.Count > 60)
                ring.RemoveAt(0);
        }

        GpuAdapterSnapshot chosen = list.FirstOrDefault(a => a.LuidKey == selectedLuid) ?? list[0];
        SelectedAdapter = chosen;
        BindAdapter(chosen);
    }

    private void BindAdapter(GpuAdapterSnapshot adapter)
    {
        AdapterName = adapter.Name;
        UtilizationPercent = adapter.UtilizationPercent;
        UtilizationDisplay = $"{Math.Round(adapter.UtilizationPercent):0}";

        const double gb = 1024.0 * 1024.0 * 1024.0;
        DedicatedUsedText = $"{adapter.DedicatedUsedBytes / gb:0.0}";
        DedicatedTotalText = $"{adapter.DedicatedTotalBytes / gb:0.0} GB";
        DedicatedPercent = adapter.DedicatedPercent;

        SharedUsedText = $"{adapter.SharedUsedBytes / gb:0.0}";
        SharedTotalText = $"{adapter.SharedTotalBytes / gb:0.0} GB";
        SharedPercent = adapter.SharedPercent;

        HasNotice = !string.IsNullOrWhiteSpace(adapter.StatusNotice);
        NoticeText = adapter.StatusNotice ?? string.Empty;

        Engines.Clear();
        foreach (var eng in adapter.Engines)
        {
            Engines.Add(new GpuEngineRowViewModel(
                eng.EngineName,
                $"{eng.UtilizationPercent:0.0}%",
                eng.UtilizationPercent));
        }

        if (_historyByLuid.TryGetValue(adapter.LuidKey, out var pts))
        {
            _activeChartValues.Clear();
            foreach (var p in pts)
                _activeChartValues.Add(p);
        }
    }

    private ISeries[] BuildSeries() =>
    [
        new LineSeries<ObservableValue>
        {
            Name = "GPU",
            Values = _activeChartValues,
            Stroke = new SolidColorPaint(SKColor.Parse("#F97316"), 2.2f),
            Fill = new LinearGradientPaint(
                [SKColor.Parse("#38F97316"), SKColor.Parse("#03F97316")],
                new SKPoint(0.5f, 0f),
                new SKPoint(0.5f, 1f)),
            GeometrySize = 0,
            LineSmoothness = 0.25,
            AnimationsSpeed = TimeSpan.Zero
        }
    ];

    private static Axis[] BuildXAxes() =>
    [
        new Axis
        {
            MinLimit = 0,
            MaxLimit = 59,
            MinStep = 15,
            ForceStepToMin = true,
            LabelsPaint = new SolidColorPaint(SKColor.Parse("#6B7280")) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
            TextSize = 11,
            SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#1F2228"), 1) { PathEffect = new DashEffect([2, 4]) },
            Labeler = v => v >= 58 ? "now" : $"-{Math.Max(0, 59 - (int)Math.Round(v))}s"
        }
    ];

    private static Axis[] BuildYAxes() =>
    [
        new Axis
        {
            MinLimit = 0,
            MaxLimit = 100,
            CustomSeparators = [0, 25, 50, 75, 100],
            LabelsPaint = new SolidColorPaint(SKColor.Parse("#6B7280")) { SKTypeface = SKTypeface.FromFamilyName("Cascadia Mono") },
            TextSize = 11,
            SeparatorsPaint = new SolidColorPaint(SKColor.Parse("#24262B"), 1) { PathEffect = new DashEffect([2, 4]) }
        }
    ];

    private static void RunOnUi(Action action)
    {
        if (Application.Current is { Dispatcher: { } dispatcher } && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(action);
        else
            action();
    }

    public void Dispose()
        => _telemetry.SnapshotReceived -= OnTick;
}

public sealed record GpuEngineRowViewModel(string Name, string PercentText, double Percent);

