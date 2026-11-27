using System.Text.Json;
using System.Text.Json.Serialization;
using Mochi.Core.Interfaces;
using Mochi.Core.Models;

namespace Mochi.Infrastructure.Storage;

/// <summary>
/// Persists user-customized Dashboard card order, visibility, and presets in SQLite app_settings.
/// Gracefully handles malformed JSON and unknown/missing card IDs across upgrades.
/// </summary>
public sealed class DashboardLayoutService : IDashboardLayoutService
{
    public const string SettingKey = "dashboard_layout_json";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ISettingsRepository _settingsRepository;

    public DashboardLayoutService(ISettingsRepository settingsRepository)
    {
        _settingsRepository = settingsRepository;
    }

    public async Task<DashboardLayoutConfig> LoadAsync(CancellationToken cancellationToken = default)
    {
        string? rawJson = await _settingsRepository.GetAsync(SettingKey, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(rawJson))
            return DashboardLayoutConfig.CreateDefault();

        try
        {
            var parsed = JsonSerializer.Deserialize<DashboardLayoutConfig>(rawJson, JsonOpts);
            return Normalize(parsed);
        }
        catch (JsonException)
        {
            return DashboardLayoutConfig.CreateDefault();
        }
    }

    public async Task SaveAsync(DashboardLayoutConfig config, CancellationToken cancellationToken = default)
    {
        DashboardLayoutConfig normalized = Normalize(config);
        string json = JsonSerializer.Serialize(normalized, JsonOpts);
        await _settingsRepository.SetAsync(SettingKey, json, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DashboardLayoutConfig> ResetAsync(CancellationToken cancellationToken = default)
    {
        DashboardLayoutConfig defaults = DashboardLayoutConfig.CreateDefault();
        await SaveAsync(defaults, cancellationToken).ConfigureAwait(false);
        return defaults;
    }

    public DashboardLayoutConfig Normalize(DashboardLayoutConfig? raw)
    {
        DashboardLayoutPreset preset = raw is not null && Enum.IsDefined(typeof(DashboardLayoutPreset), raw.Preset)
            ? raw.Preset
            : DashboardLayoutPreset.Balanced;

        DashboardLayoutConfig baseline = DashboardLayoutConfig.CreateDefault(preset);
        if (raw?.Cards is null || raw.Cards.Count == 0)
            return baseline;

        var defaultMap = baseline.Cards.ToDictionary(c => c.CardId, StringComparer.OrdinalIgnoreCase);
        var merged = new List<DashboardCardConfig>(defaultMap.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var card in raw.Cards)
        {
            if (string.IsNullOrWhiteSpace(card.CardId) ||
                !defaultMap.TryGetValue(card.CardId, out var defCard) ||
                !seen.Add(defCard.CardId))
            {
                continue;
            }

            DashboardColumnSide col = Enum.IsDefined(typeof(DashboardColumnSide), card.Column)
                ? card.Column
                : defCard.Column;

            merged.Add(defCard with
            {
                Column = col,
                Order = card.Order,
                IsVisible = card.IsVisible
            });
        }

        foreach (var defCard in baseline.Cards)
        {
            if (seen.Add(defCard.CardId))
                merged.Add(defCard);
        }

        // Re-index clean 0-based order per column.
        var reindexed = new List<DashboardCardConfig>(merged.Count);
        foreach (DashboardColumnSide col in new[] { DashboardColumnSide.Left, DashboardColumnSide.Right })
        {
            var colCards = merged
                .Where(c => c.Column == col)
                .OrderBy(c => c.Order)
                .ToList();

            for (int i = 0; i < colCards.Count; i++)
                reindexed.Add(colCards[i] with { Order = i });
        }

        return new DashboardLayoutConfig(preset, reindexed);
    }
}

