using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SysMonitor.Core.Interfaces;
using SysMonitor.Core.Models;

namespace SysMonitor.App.ViewModels;

public sealed partial class ReportViewModel : ObservableObject
{
    private readonly IBashReportService _bashService;

    private static readonly SolidColorBrush HeaderLineBrush = new(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush OkLineBrush = new(Color.FromRgb(0xA3, 0xE6, 0x35));
    private static readonly SolidColorBrush WarnLineBrush = new(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly SolidColorBrush MutedLineBrush = new(Color.FromRgb(0x9C, 0xA3, 0xAF));
    private static readonly SolidColorBrush NormalLineBrush = new(Color.FromRgb(0xE4, 0xE4, 0xE7));

    [ObservableProperty] private BashReportSection _selectedSection = BashReportSection.FullReport;
    [ObservableProperty] private int _diskWarningThreshold = 90;
    [ObservableProperty] private string _saveFormat = ".txt";

    [ObservableProperty] private bool _isGitBashDetected;
    [ObservableProperty] private string _gitBashStatusText = "CHECKING GIT BASH...";
    [ObservableProperty] private string _detectedShellPath = "Not detected";

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _commandHeaderText = "system-report.sh --full";
    [ObservableProperty] private string _commandPromptLine = "$ bash system-report.sh --full";
    [ObservableProperty] private bool _hasResult;
    [ObservableProperty] private int _warningCount;
    [ObservableProperty] private string _warningBadgeText = "0 WARNINGS";
    [ObservableProperty] private bool _hasWarnings;
    [ObservableProperty] private string _exitCodeBadgeText = "EXIT 0";
    [ObservableProperty] private bool _isSuccessExit = true;
    [ObservableProperty] private string _statusNotice = string.Empty;
    [ObservableProperty] private bool _hasStatusNotice;

    public ReportViewModel(IBashReportService bashService)
    {
        _bashService = bashService;
        RefreshEnvironmentAndReports();
    }

    public string[] SaveFormatOptions { get; } = [".txt", ".csv"];

    public string[] BashConceptTags { get; } =
    [
        "functions", "case", "for / while", "if / else",
        "pipes", "$( )", "exit codes", "variables", "user input"
    ];

    public ObservableCollection<ReportTerminalLine> OutputLines { get; } = new();
    public ObservableCollection<SavedReportRow> SavedReports { get; } = new();

    public bool IsSysSelected
    {
        get => SelectedSection == BashReportSection.SystemInfo;
        set { if (value) SetSection(BashReportSection.SystemInfo); }
    }

    public bool IsCpuMemSelected
    {
        get => SelectedSection == BashReportSection.CpuAndMemory;
        set { if (value) SetSection(BashReportSection.CpuAndMemory); }
    }

    public bool IsDiskSelected
    {
        get => SelectedSection == BashReportSection.DiskAndWarnings;
        set { if (value) SetSection(BashReportSection.DiskAndWarnings); }
    }

    public bool IsFullSelected
    {
        get => SelectedSection == BashReportSection.FullReport;
        set { if (value) SetSection(BashReportSection.FullReport); }
    }

    private void SetSection(BashReportSection section)
    {
        SelectedSection = section;
        OnPropertyChanged(nameof(IsSysSelected));
        OnPropertyChanged(nameof(IsCpuMemSelected));
        OnPropertyChanged(nameof(IsDiskSelected));
        OnPropertyChanged(nameof(IsFullSelected));

        string flag = section switch
        {
            BashReportSection.SystemInfo => "--sys",
            BashReportSection.CpuAndMemory => "--cpu-mem",
            BashReportSection.DiskAndWarnings => "--disk",
            _ => "--full"
        };
        CommandHeaderText = $"system-report.sh {flag}";
        CommandPromptLine = $"$ bash system-report.sh {flag}";
    }

    [RelayCommand]
    private async Task GenerateReportAsync()
    {
        if (IsRunning)
            return;

        IsRunning = true;
        HasStatusNotice = false;

        try
        {
            var options = new BashReportOptions(
                SelectedSection,
                Math.Clamp(DiskWarningThreshold, 10, 99),
                SaveFormat);

            BashReportResult result = await _bashService.RunReportAsync(options);
            HasResult = true;
            if (!string.IsNullOrWhiteSpace(result.CommandLine))
            {
                CommandHeaderText = result.CommandLine.Replace("bash ", string.Empty, StringComparison.Ordinal);
                CommandPromptLine = $"$ {result.CommandLine}";
            }

            WarningCount = result.WarningCount;
            HasWarnings = result.WarningCount > 0;
            WarningBadgeText = result.WarningCount == 1 ? "1 WARNING" : $"{result.WarningCount} WARNINGS";
            IsSuccessExit = result.ExitCode == 0;
            ExitCodeBadgeText = $"EXIT {result.ExitCode}";

            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                StatusNotice = result.ErrorMessage;
                HasStatusNotice = true;
            }

            PopulateTerminalLines(result.OutputText);
            RefreshSavedReportsList();
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    private void OpenReportFile(SavedReportRow? row)
    {
        if (row is null)
            return;

        Process.Start(new ProcessStartInfo(row.FullPath) { UseShellExecute = true });
    }

    [RelayCommand]
    private void OpenReportsFolder()
    {
        Directory.CreateDirectory(_bashService.ReportsDirectory);
        Process.Start(new ProcessStartInfo(_bashService.ReportsDirectory) { UseShellExecute = true });
    }

    private void RefreshEnvironmentAndReports()
    {
        string? bashPath = _bashService.DetectGitBashPath();
        IsGitBashDetected = !string.IsNullOrWhiteSpace(bashPath);
        GitBashStatusText = IsGitBashDetected ? "GIT BASH DETECTED" : "GIT BASH NOT FOUND";
        DetectedShellPath = bashPath ?? @"Install Git for Windows (C:\Program Files\Git\bin\bash.exe)";

        RefreshSavedReportsList();
    }

    private void RefreshSavedReportsList()
    {
        SavedReports.Clear();
        foreach (var item in _bashService.ListSavedReports())
        {
            string sizeStr = item.SizeBytes >= 1024
                ? $"{item.SizeBytes / 1024.0:0.0} KB"
                : $"{item.SizeBytes} B";
            SavedReports.Add(new SavedReportRow(item.FileName, item.FullPath, sizeStr));
        }
    }

    private void PopulateTerminalLines(string output)
    {
        OutputLines.Clear();
        if (string.IsNullOrWhiteSpace(output))
            return;

        string[] lines = output.Replace("\r\n", "\n").Split('\n');
        foreach (string line in lines)
        {
            Brush brush = NormalLineBrush;
            if (line.StartsWith("===") || line.StartsWith("---"))
                brush = HeaderLineBrush;
            else if (line.Contains("[WARN]", StringComparison.Ordinal))
                brush = WarnLineBrush;
            else if (line.Contains("[ OK ]", StringComparison.Ordinal))
                brush = OkLineBrush;
            else if (line.StartsWith("Saved to ", StringComparison.Ordinal))
                brush = MutedLineBrush;

            OutputLines.Add(new ReportTerminalLine(line, brush));
        }
    }
}

public sealed record ReportTerminalLine(string Text, Brush Foreground);
public sealed record SavedReportRow(string FileName, string FullPath, string SizeDisplay);
