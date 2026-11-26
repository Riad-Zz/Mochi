using System.Text.Json;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using SysMonitor.App.ViewModels;
using SysMonitor.App.Windows;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.App.Services;

public interface IMiniMonitorController : IDisposable
{
    event EventHandler<MiniMonitorConfig>? ConfigChanged;

    MiniMonitorConfig CurrentConfig { get; }

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task UpdateConfigAsync(MiniMonitorConfig config, CancellationToken cancellationToken = default);

    Task ToggleVisibleAsync();

    Task RestoreDefaultBoundsAsync();
}

public sealed class MiniMonitorController : IMiniMonitorController
{
    private const string SettingKey = "mini_monitor_config";

    private readonly ISettingsRepository _settingsRepository;
    private readonly IServiceProvider _services;
    private readonly object _gate = new();

    private MiniMonitorConfig _config = MiniMonitorConfig.CreateDefault();
    private MiniMonitorWindow? _window;
    private bool _disposed;

    public MiniMonitorController(ISettingsRepository settingsRepository, IServiceProvider services)
    {
        _settingsRepository = settingsRepository;
        _services = services;
    }

    public event EventHandler<MiniMonitorConfig>? ConfigChanged;

    public MiniMonitorConfig CurrentConfig
    {
        get { lock (_gate) return _config; }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        MiniMonitorConfig loaded = MiniMonitorConfig.CreateDefault();
        try
        {
            string? raw = await _settingsRepository.GetAsync(SettingKey, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var parsed = JsonSerializer.Deserialize<MiniMonitorConfig>(raw);
                if (parsed is not null)
                    loaded = parsed.Sanitize();
            }
        }
        catch
        {
            // Keep default configuration on malformed JSON.
        }

        lock (_gate)
            _config = loaded;

        ConfigChanged?.Invoke(this, loaded);

        if (loaded.IsEnabled)
            ApplyWindowVisibility(loaded);
    }

    public async Task UpdateConfigAsync(MiniMonitorConfig config, CancellationToken cancellationToken = default)
    {
        var sanitized = config.Sanitize();
        lock (_gate)
            _config = sanitized;

        try
        {
            string json = JsonSerializer.Serialize(sanitized);
            await _settingsRepository.SetAsync(SettingKey, json, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Continue applying runtime UI state cleanly even if DB save fails.
        }

        ConfigChanged?.Invoke(this, sanitized);
        ApplyWindowVisibility(sanitized);
    }

    public Task ToggleVisibleAsync()
    {
        var curr = CurrentConfig;
        return UpdateConfigAsync(curr with { IsEnabled = !curr.IsEnabled });
    }

    public Task RestoreDefaultBoundsAsync()
    {
        var curr = CurrentConfig;
        var def = MiniMonitorConfig.CreateDefault();
        return UpdateConfigAsync(curr with
        {
            Left = -1,
            Top = -1,
            Width = def.Width,
            Height = def.Height,
            ClickThrough = false
        });
    }

    private void ApplyWindowVisibility(MiniMonitorConfig cfg)
    {
        if (_disposed || Application.Current?.Dispatcher is not { } dispatcher)
            return;

        dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
                return;

            if (cfg.IsEnabled)
            {
                if (_window is null)
                {
                    var vm = _services.GetRequiredService<MiniMonitorViewModel>();
                    _window = new MiniMonitorWindow(vm, this);
                }

                _window.ApplyConfig(cfg);
                if (!_window.IsVisible)
                    _window.Show();
            }
            else if (_window is not null)
            {
                _window.Hide();
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (Application.Current?.Dispatcher is { } dispatcher)
        {
            dispatcher.BeginInvoke(() =>
            {
                _window?.AllowForceClose();
                _window?.Close();
                _window = null;
            });
        }
    }
}

