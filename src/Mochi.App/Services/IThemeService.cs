using System.Windows.Media;
using SkiaSharp;

namespace Mochi.App.Services;

public enum AppThemePreference
{
    System,
    Dark,
    Light
}

public sealed record ThemePalette(
    bool IsDark,
    Color CanvasColor,
    Color SurfaceColor,
    Color ElevatedColor,
    Color RecessedColor,
    Color BorderSubtleColor,
    Color BorderStrongColor,
    Color TextPrimaryColor,
    Color TextSecondaryColor,
    Color TextMutedColor,
    Color AccentPrimaryColor,
    Color AccentCpuColor,
    Color AccentRamColor,
    Color AccentDiskColor,
    Color AccentGpuColor,
    Color AccentNetColor,
    Color AccentSuccessColor,
    Color AccentWarningColor,
    Color AccentDangerColor,
    Color AccentInfoColor,
    Color InfoSurfaceBgColor,
    Color WarningSurfaceBgColor,
    Color DangerSurfaceBgColor,
    Color SuccessSurfaceBgColor,
    Color ChartGridColor,
    Color ChartLabelColor,
    Color NeutralBarColor)
{
    public Brush CanvasBrush { get; } = FreezeBrush(CanvasColor);
    public Brush SurfaceBrush { get; } = FreezeBrush(SurfaceColor);
    public Brush ElevatedBrush { get; } = FreezeBrush(ElevatedColor);
    public Brush RecessedBrush { get; } = FreezeBrush(RecessedColor);
    public Brush BorderSubtleBrush { get; } = FreezeBrush(BorderSubtleColor);
    public Brush BorderStrongBrush { get; } = FreezeBrush(BorderStrongColor);
    public Brush TextPrimaryBrush { get; } = FreezeBrush(TextPrimaryColor);
    public Brush TextSecondaryBrush { get; } = FreezeBrush(TextSecondaryColor);
    public Brush TextMutedBrush { get; } = FreezeBrush(TextMutedColor);
    public Brush AccentPrimaryBrush { get; } = FreezeBrush(AccentPrimaryColor);
    public Brush AccentCpuBrush { get; } = FreezeBrush(AccentCpuColor);
    public Brush AccentRamBrush { get; } = FreezeBrush(AccentRamColor);
    public Brush AccentDiskBrush { get; } = FreezeBrush(AccentDiskColor);
    public Brush AccentGpuBrush { get; } = FreezeBrush(AccentGpuColor);
    public Brush AccentNetBrush { get; } = FreezeBrush(AccentNetColor);
    public Brush AccentSuccessBrush { get; } = FreezeBrush(AccentSuccessColor);
    public Brush AccentWarningBrush { get; } = FreezeBrush(AccentWarningColor);
    public Brush AccentDangerBrush { get; } = FreezeBrush(AccentDangerColor);
    public Brush AccentInfoBrush { get; } = FreezeBrush(AccentInfoColor);
    public Brush InfoSurfaceBgBrush { get; } = FreezeBrush(InfoSurfaceBgColor);
    public Brush WarningSurfaceBgBrush { get; } = FreezeBrush(WarningSurfaceBgColor);
    public Brush DangerSurfaceBgBrush { get; } = FreezeBrush(DangerSurfaceBgColor);
    public Brush SuccessSurfaceBgBrush { get; } = FreezeBrush(SuccessSurfaceBgColor);

    public Brush[] ProcessBadgeBrushes { get; } = IsDark
        ? [
            FreezeBrush(Color.FromRgb(0x25, 0x30, 0x41)),
            FreezeBrush(Color.FromRgb(0x28, 0x35, 0x22)),
            FreezeBrush(Color.FromRgb(0x1E, 0x32, 0x44)),
            FreezeBrush(Color.FromRgb(0x36, 0x2C, 0x20)),
            FreezeBrush(Color.FromRgb(0x24, 0x28, 0x31))
        ]
        : [
            FreezeBrush(Color.FromRgb(0xE0, 0xE9, 0xF5)),
            FreezeBrush(Color.FromRgb(0xE2, 0xEE, 0xD8)),
            FreezeBrush(Color.FromRgb(0xDA, 0xEC, 0xF7)),
            FreezeBrush(Color.FromRgb(0xF5, 0xE6, 0xD6)),
            FreezeBrush(Color.FromRgb(0xE4, 0xE8, 0xF0))
        ];

    public Brush[] CategoryAccentBrushes { get; } =
    [
        FreezeBrush(AccentRamColor),
        FreezeBrush(AccentCpuColor),
        FreezeBrush(AccentDiskColor),
        FreezeBrush(AccentGpuColor),
        FreezeBrush(TextSecondaryColor),
        FreezeBrush(TextMutedColor)
    ];

    public static SKColor ToSkColor(Color c) => new(c.R, c.G, c.B, c.A);

    public static SKColor ToSkColor(Color c, byte alpha) => new(c.R, c.G, c.B, alpha);

    private static SolidColorBrush FreezeBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static ThemePalette Dark { get; } = new(
        IsDark: true,
        CanvasColor: Color.FromRgb(0x0E, 0x11, 0x16),
        SurfaceColor: Color.FromRgb(0x16, 0x1B, 0x23),
        ElevatedColor: Color.FromRgb(0x1D, 0x23, 0x2E),
        RecessedColor: Color.FromRgb(0x11, 0x15, 0x1B),
        BorderSubtleColor: Color.FromRgb(0x26, 0x2D, 0x3A),
        BorderStrongColor: Color.FromRgb(0x36, 0x40, 0x52),
        TextPrimaryColor: Color.FromRgb(0xF1, 0xF5, 0xF9),
        TextSecondaryColor: Color.FromRgb(0xA3, 0xB0, 0xC2),
        TextMutedColor: Color.FromRgb(0x6E, 0x7B, 0x8F),
        AccentPrimaryColor: Color.FromRgb(0x0F, 0x6C, 0xBD),
        AccentCpuColor: Color.FromRgb(0xF9, 0x73, 0x16),
        AccentRamColor: Color.FromRgb(0x38, 0xBD, 0xF8),
        AccentDiskColor: Color.FromRgb(0xA3, 0xE6, 0x35),
        AccentGpuColor: Color.FromRgb(0xA7, 0x8B, 0xFA),
        AccentNetColor: Color.FromRgb(0x2D, 0xD4, 0xBF),
        AccentSuccessColor: Color.FromRgb(0x22, 0xC5, 0x5E),
        AccentWarningColor: Color.FromRgb(0xF5, 0x9E, 0x0B),
        AccentDangerColor: Color.FromRgb(0xEF, 0x44, 0x44),
        AccentInfoColor: Color.FromRgb(0x38, 0xBD, 0xF8),
        InfoSurfaceBgColor: Color.FromRgb(0x13, 0x20, 0x30),
        WarningSurfaceBgColor: Color.FromRgb(0x23, 0x1B, 0x0E),
        DangerSurfaceBgColor: Color.FromRgb(0x27, 0x13, 0x17),
        SuccessSurfaceBgColor: Color.FromRgb(0x11, 0x22, 0x19),
        ChartGridColor: Color.FromRgb(0x22, 0x29, 0x36),
        ChartLabelColor: Color.FromRgb(0x7C, 0x88, 0x9B),
        NeutralBarColor: Color.FromRgb(0x2F, 0x36, 0x44));

    public static ThemePalette Light { get; } = new(
        IsDark: false,
        CanvasColor: Color.FromRgb(0xF4, 0xF6, 0xF9),
        SurfaceColor: Color.FromRgb(0xFF, 0xFF, 0xFF),
        ElevatedColor: Color.FromRgb(0xE6, 0xEA, 0xF0),
        RecessedColor: Color.FromRgb(0xEE, 0xF1, 0xF6),
        BorderSubtleColor: Color.FromRgb(0xDC, 0xE2, 0xEC),
        BorderStrongColor: Color.FromRgb(0xB8, 0xC2, 0xD1),
        TextPrimaryColor: Color.FromRgb(0x11, 0x18, 0x27),
        TextSecondaryColor: Color.FromRgb(0x4B, 0x55, 0x65),
        TextMutedColor: Color.FromRgb(0x69, 0x73, 0x86),
        AccentPrimaryColor: Color.FromRgb(0x0F, 0x6C, 0xBD),
        AccentCpuColor: Color.FromRgb(0xEA, 0x58, 0x0C),
        AccentRamColor: Color.FromRgb(0x02, 0x84, 0xC7),
        AccentDiskColor: Color.FromRgb(0x4D, 0x7C, 0x0F),
        AccentGpuColor: Color.FromRgb(0x7C, 0x3A, 0xED),
        AccentNetColor: Color.FromRgb(0x0D, 0x94, 0x88),
        AccentSuccessColor: Color.FromRgb(0x15, 0x80, 0x3D),
        AccentWarningColor: Color.FromRgb(0xB4, 0x53, 0x09),
        AccentDangerColor: Color.FromRgb(0xDC, 0x26, 0x26),
        AccentInfoColor: Color.FromRgb(0x02, 0x84, 0xC7),
        InfoSurfaceBgColor: Color.FromRgb(0xEF, 0xF6, 0xFF),
        WarningSurfaceBgColor: Color.FromRgb(0xFF, 0xFB, 0xEB),
        DangerSurfaceBgColor: Color.FromRgb(0xFE, 0xF2, 0xF2),
        SuccessSurfaceBgColor: Color.FromRgb(0xEC, 0xFD, 0xF3),
        ChartGridColor: Color.FromRgb(0xE2, 0xE8, 0xF0),
        ChartLabelColor: Color.FromRgb(0x64, 0x74, 0x8B),
        NeutralBarColor: Color.FromRgb(0xCB, 0xD5, 0xE1));
}

public interface IThemeService : IDisposable
{
    event EventHandler<ThemePalette>? ThemeChanged;

    AppThemePreference CurrentPreference { get; }

    ThemePalette CurrentPalette { get; }

    bool IsDarkTheme { get; }

    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task SetThemePreferenceAsync(AppThemePreference preference, CancellationToken cancellationToken = default);
}
